import assert from "node:assert/strict";
import http from "node:http";
import { randomUUID } from "node:crypto";
import { Readable } from "node:stream";

const fileLimit = 50 * 1024 * 1024;
const requestLimit = 3 * fileLimit + 1024 * 1024;

// Generate a bounded multipart body as it is read. Keep only one shared 64 KiB buffer.
function multipart(sizes, total) {
  const boundary = "chap-test-" + randomUUID();
  const key = randomUUID();
  const field = (name, value) => Buffer.from(`--${boundary}\r\nContent-Disposition: form-data; name="${name}"\r\n\r\n${value}\r\n`);
  const segments = [field("subject","Upload limit test"), field("message","Synthetic size check"), field("idempotencyKey",key)];
  for (const [index, size] of sizes.entries()) {
    segments.push(Buffer.from(`--${boundary}\r\nContent-Disposition: form-data; name="files"; filename="sample-${index}.pdf"\r\nContent-Type: application/pdf\r\n\r\n`));
    const header = Buffer.from("%PDF-1.4\n");
    const footer = Buffer.from("\n%%EOF");
    segments.push(header, size-header.length-footer.length, footer, Buffer.from("\r\n"));
  }
  const finish = Buffer.from(`--${boundary}--\r\n`);
  const length = parts => parts.reduce((count, part) => count + (typeof part === "number" ? part : part.length), 0);
  if (total !== undefined) {
    segments.push(Buffer.from(`--${boundary}\r\nContent-Disposition: form-data; name="padding"\r\n\r\n`));
    const pad = total-length(segments)-finish.length-2;
    assert.ok(pad >= 0);
    segments.push(pad,Buffer.from("\r\n"));
  }
  segments.push(finish);
  const zeroes = Buffer.alloc(64 * 1024);
  function* bytes() {
    for (const part of segments) {
      if (typeof part !== "number") { yield part; continue; }
      for (let left=part;left>0;left-=zeroes.length) yield zeroes.subarray(0, Math.min(left,zeroes.length));
    }
  }
  return { boundary, length:length(segments), body:Readable.from(bytes()) };
}

// Let an HTTP server reject Content-Length before streaming bytes. Some senders lose
// an early 413 when a concurrent socket write races with the server closing the body.
function post(url, headers, body) {
  return new Promise((resolve, reject) => {
    const request = http.request(url, {method:"POST",headers:{...headers,Expect:"100-continue"}}, response => {
      const parts=[];
      response.on("data",chunk=>parts.push(chunk));
      response.on("error",reject);
      response.on("end",()=>resolve({status:response.statusCode,text:Buffer.concat(parts).toString("utf8")}));
    });
    request.setTimeout(90000,()=>request.destroy(new Error("Upload response timeout")));
    request.on("error",reject);
    body.on("error",error=>request.destroy(error));
    request.once("continue",()=>body.pipe(request));
    request.flushHeaders();
  });
}

export async function uploadHttpBoundaries({ page, base, apiOrigin, check }) {
  const cookie = (await page.context().cookies(base)).map(c=>c.name+"="+c.value).join("; ");
  for (const [origin, sizes, total, code, label] of [
    [base, [fileLimit+1], undefined, "TICKET_ATTACHMENT_TOO_LARGE", "Next/API rejects one file one byte over 50 MiB"],
    [apiOrigin, [fileLimit,fileLimit,fileLimit], requestLimit+1, undefined, "Kestrel rejects a declared body one byte over 151 MiB"],
    [base, [fileLimit,fileLimit,fileLimit], requestLimit+1, undefined, "Next/API rejects a streamed multipart envelope one byte over 151 MiB"]
  ]) {
    const form = multipart(sizes,total);
    try {
      const response = await post(origin+"/api/tickets/attachments",{
        Origin:base,Cookie:cookie,"Content-Type":"multipart/form-data; boundary="+form.boundary,"Content-Length":String(form.length)
      }, form.body);
      assert.equal(response.status,413,label+" actual status="+response.status);
      if(code) assert.equal(JSON.parse(response.text).code,code);
      check(true,label);
    } finally { form.body.destroy(); }
  }
}
