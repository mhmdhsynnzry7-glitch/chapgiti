import assert from "node:assert/strict";
import http from "node:http";
import { randomUUID } from "node:crypto";
import { readdir, stat } from "node:fs/promises";
import path from "node:path";
import { execFile } from "node:child_process";
import { promisify } from "node:util";
import { Readable } from "node:stream";

const fileLimit = 100 * 1024 * 1024;
const requestLimit = 3 * fileLimit + 1024 * 1024;

// Generate a bounded multipart body as it is read. Keep only one shared 64 KiB buffer.
function multipart(sizes, total, key = randomUUID()) {
  const boundary = "chap-test-" + randomUUID();
  const field = (name, value) => Buffer.from(`--${boundary}\r\nContent-Disposition: form-data; name="${name}"\r\n\r\n${value}\r\n`);
  const segments = [field("subject","Upload limit test"), field("message","Synthetic size check"), field("idempotencyKey",key)];
  for (const [index, size] of sizes.entries()) {
    segments.push(Buffer.from(`--${boundary}\r\nContent-Disposition: form-data; name="files"; filename="sample-${index}.pdf"\r\nContent-Type: application/pdf\r\n\r\n`));
    const header = Buffer.from("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%");
    const tail = offset => Buffer.from("xref\n0 2\n0000000000 65535 f \n0000000009 00000 n \ntrailer\n<< /Size 2 /Root 1 0 R >>\nstartxref\n"+offset+"\n%%EOF\n");
    let offset=size-tail(size).length;
    offset=size-tail(offset).length;
    const footer=tail(offset);
    segments.push(header,offset-header.length-1,Buffer.from("\n"),footer,Buffer.from("\r\n"));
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
  const zeroes = Buffer.alloc(64 * 1024,32);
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
      response.on("end",()=>resolve({status:response.statusCode,headers:response.headers,text:Buffer.concat(parts).toString("utf8")}));
    });
    request.setTimeout(90000,()=>request.destroy(new Error("Upload response timeout")));
    request.on("error",reject);
    body.on("error",error=>request.destroy(error));
    request.once("continue",()=>body.pipe(request));
    request.flushHeaders();
  });
}

export async function uploadHttpBoundaries({ page, base, apiOrigin, check,serverPids,uploadTemp }) {
  const cookie = (await page.context().cookies(base)).map(c=>c.name+"="+c.value).join("; ");
  const samples = [];
  let stopSampling = false;
  const sample = async () => {
    while (!stopSampling) {
      const entries=await readdir(uploadTemp);
      const sizes=await Promise.all(entries.map(name=>stat(path.join(uploadTemp,name)).then(f=>f.size,()=>0)));
      const {stdout}=await promisify(execFile)("powershell.exe",["-NoProfile","-Command",
        "Get-Process -Id "+serverPids.map(Number).join(",")+" | ForEach-Object {$_.WorkingSet64}"],{windowsHide:true});
      samples.push({tempBytes:sizes.reduce((a,b)=>a+b,0),workingSetBytes:stdout.trim().split(/\s+/).reduce((a,b)=>a+Number(b),0)});
      await new Promise(resolve=>setTimeout(resolve,200));
    }
  };
  const measuring=sample();
  const results=[];
  async function send(origin,sizes,total,key) {
    const form=multipart(sizes,total,key);
    const begin=performance.now();
    try {
      const response=await post(origin+"/api/tickets/attachments",{Origin:base,Cookie:cookie,
        "Content-Type":"multipart/form-data; boundary="+form.boundary,"Content-Length":String(form.length)},form.body);
      let data; try {data=JSON.parse(response.text);} catch {data={};}
      results.push({sizes,bytes:form.length,status:response.status,code:data.code,requestId:response.headers["x-request-id"],durationMs:Math.round(performance.now()-begin)});
      return {status:response.status,data};
    } finally {form.body.destroy();}
  }
  try {
    const interruptedKey=randomUUID(), interruptedSize=16*1024*1024;
    const partial=multipart([interruptedSize],undefined,interruptedKey);
    const socket=http.request(base+"/api/tickets/attachments",{method:"POST",headers:{Origin:base,Cookie:cookie,
      "Content-Type":"multipart/form-data; boundary="+partial.boundary,"Content-Length":partial.length}});
    const closed=new Promise(resolve=>{socket.on("error",()=>{});socket.once("close",resolve);});
    try {
      let sent=0;
      for await(const part of partial.body){
        await new Promise((resolve,reject)=>socket.write(part,error=>error?reject(error):resolve()));
        sent+=part.length;
        if(sent>1024*1024)break;
      }
      for(let attempt=0;attempt<50 && (await readdir(uploadTemp)).length===0;attempt++) await new Promise(resolve=>setTimeout(resolve,30));
      assert.ok((await readdir(uploadTemp)).length>0,"server staged part of the unfinished multipart body");
    } finally {socket.destroy();partial.body.destroy();await closed;}
    for(let attempt=0;attempt<100 && (await readdir(uploadTemp)).length;attempt++)await new Promise(resolve=>setTimeout(resolve,40));
    check((await readdir(uploadTemp)).length===0,"disconnect releases the unfinished staged upload");
    const retry=await send(base,[interruptedSize],undefined,interruptedKey);
    const replay=await send(base,[interruptedSize],undefined,interruptedKey);
    check(retry.status===201 && replay.status===200 && retry.data.id===replay.data.id,
      "interrupted request creates no ticket and a retry/replay returns the same committed ticket");
    const concurrent=await Promise.all([[50*1024*1024],[4096]].map(sizes=>send(base,sizes)));
    check(concurrent.every(r=>r.status===201),"parallel 50 MiB and small PDF uploads commit independently");
    check((await send(base,[fileLimit])).status===201,"an individual PDF exactly at 100 MiB is accepted");
    for (const [origin, sizes, total, code, label] of [
    [base, [fileLimit,fileLimit,fileLimit+1], undefined, "UPLOAD_TOTAL_TOO_LARGE", "file content one byte over 300 MiB is rejected inside the 301 MiB envelope"],
    [base, [fileLimit+1], undefined, "TICKET_ATTACHMENT_TOO_LARGE", "Next/API rejects one file one byte over 100 MiB"],
    [apiOrigin, [fileLimit,fileLimit,fileLimit], requestLimit+1, undefined, "Kestrel rejects a declared body one byte over 301 MiB"],
    [base, [fileLimit,fileLimit,fileLimit], requestLimit+1, undefined, "Next/API rejects a streamed multipart envelope one byte over 301 MiB"]
  ]) {
    const response = await send(origin,sizes,total);
    assert.equal(response.status,413,label+" actual status="+response.status);
    if(code) assert.equal(response.data.code,code);
    check(true,label);
  }
  } finally { stopSampling=true; await measuring; }
  assert.ok(samples.length && samples.every(s=>Number.isFinite(s.workingSetBytes) && s.workingSetBytes>0));
  // ASP.NET disposes multipart streams after response completion; the client may
  // have already received a proxy rejection while the backend still unwinds.
  const cleanupStart=performance.now();
  let remnants=await readdir(uploadTemp);
  while (remnants.length && performance.now()-cleanupStart<10000) {
    await new Promise(resolve=>setTimeout(resolve,100));
    remnants=await readdir(uploadTemp);
  }
  check(remnants.length===0,"multipart staging files released after accepted and rejected requests");
  return {results,remainingTempFiles:remnants.length,cleanupWaitMs:Math.round(performance.now()-cleanupStart),sampledPeakTempBytes:Math.max(...samples.map(s=>s.tempBytes)),
    sampledPeakBackendAndNextWorkingSetBytes:Math.max(...samples.map(s=>s.workingSetBytes))};
}
