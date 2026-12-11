import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { createReadStream } from "node:fs";
import { mkdir, mkdtemp, rmdir, unlink } from "node:fs/promises";
import path from "node:path";
import { pdfFixture, writeSizedPdf } from "./pdf-fixture.mjs";

async function digest(stream) {
  const hash = createHash("sha256");
  for await (const chunk of stream) hash.update(chunk);
  return hash.digest("hex");
}

export async function customerIntakeChecks({page, manager, base, apiOrigin, check}) {
  assert.equal(new URL(base).hostname, "127.0.0.1");
  const evidence = process.env.CHAP_BROWSER_EVIDENCE || ".qa/customer-intake";
  await mkdir(evidence,{recursive:true});
  const dir = await mkdtemp(path.resolve(evidence, "files-"));
  const createdFiles = [];
  const samples = await (await page.request.get(apiOrigin+"/__test/intake-samples")).json();
  const zip = {name:"documents.zip",mimeType:"application/octet-stream",buffer:Buffer.from(samples.zip,"base64")};
  const word = {name:"book.docx",mimeType:"application/octet-stream",buffer:Buffer.from(samples.docx,"base64")};
  const pdf = {name:"book.pdf",mimeType:"application/pdf",buffer:pdfFixture()};
  const policy = await (await page.request.get(base+"/api/orders/file-policies")).json();
  const picker = page.getByLabel("فایل‌های درخواست چاپ",{exact:true});
  const submit = page.getByRole("button",{name:"ارسال درخواست چاپ",exact:true});
  const expectedSize = 100*1024*1024;
  const managerCookies = (await manager.context().cookies(base)).map(c=>c.name+"="+c.value).join("; ");
  async function begin(service) {
    await page.goto(base+"/order?service="+service);
    await page.locator("input[name=title]").fill("آزمون مدارک چاپ");
    await page.getByRole("checkbox",{name:/شرایط ثبت سفارش/}).check();
    const allowed = await picker.getAttribute("accept");
    assert.deepEqual(allowed.split(",").sort(),[...policy[service].allowedExtensions].sort());
    assert.equal(await picker.evaluate(el=>el.multiple),policy[service].maximumFiles>1);
  }
  async function select(files) {
    const chooser = page.waitForEvent("filechooser");
    await page.getByRole("button",{name:/^انتخاب فایل(‌ها)?$/}).click();
    await (await chooser).setFiles(files);
    await page.locator(".ticket-file-list li").last().waitFor();
  }
  async function finish(inputs) {
    const response = page.waitForResponse(r=>r.request().method()==="POST" && r.url()===base+"/api/orders",{timeout:150000});
    await submit.click();
    assert.equal((await response).status(),201);
    const link = page.getByRole("main").getByRole("link",{name:"پیگیری سفارش",exact:true});
    await link.waitFor({timeout:20000});
    const id = (await link.getAttribute("href")).split("/").pop();
    const detail = await (await manager.request.get(base+"/api/admin/orders/"+id)).json();
    assert.equal(detail.files.length,inputs.length);
    for(const input of inputs) {
      const file = detail.files.find(f=>f.name===(typeof input==="string"?path.basename(input):input.name));
      assert.ok(file);
      const downloaded = await fetch(base+"/api/admin/files/"+file.id,{headers:{Cookie:managerCookies},redirect:"error"});
      assert.equal(downloaded.status,200);
      const expected = typeof input==="string" ? await digest(createReadStream(input)) : createHash("sha256").update(input.buffer).digest("hex");
      assert.equal(await digest(downloaded.body),expected);
    }
    return id;
  }
  try {
    await begin("book-printing"); await select(pdf);
    const transfer = await page.evaluateHandle(()=>{const d=new DataTransfer();d.items.add(new File(["sample"],"second.zip"));return d;});
    try {await page.locator(".ticket-drop").dispatchEvent("drop",{dataTransfer:transfer});} finally {await transfer.dispose();}
    await page.getByRole("alert").filter({hasText:"حداکثر ۱ فایل"}).waitFor();
    assert.equal(await page.locator(".ticket-file-list li").count(),1);
    await page.route("**/api/orders",r=>r.abort("connectionreset"),{times:1});
    await submit.click(); await page.getByRole("alert").filter({hasText:"ارتباط هنگام بارگذاری"}).waitFor();
    const orderId=await finish([pdf]);
    for (const [view,route] of Object.entries({
      account:"/account", profile:"/customer/profile", orders:"/account/orders",
      detail:"/account/orders/"+orderId, support:"/tickets", notifications:"/account/notifications", calculator:"/calculator"
    })) {
      await page.goto(base+route); await page.getByRole("main").waitFor();
      await page.evaluate(()=>document.fonts.ready);
      for(const width of [320,390,768,1024,1440,1920]) {
        await page.setViewportSize({width,height:900});
        check(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),view+" RTL fits "+width);
        if(width===390 || width===1440) await page.screenshot({path:path.join(evidence,view+"-"+width+".png")});
      }
    }
    check(true,"native book file chooser, count rejection and retry preserve the small PDF through admin SHA-256 verification");
    for(const service of Object.keys(policy)) {
      await begin(service); await select(zip); await finish([zip]);
      check(true,"validated ZIP alone satisfies default "+service+" intake and downloads byte-identically");
    }
    await begin("book-printing"); await select(word); await finish([word]);
    check(true,"a book can use an actual DOCX with generic browser MIME");
    for(let i=0;i<3;i++) {
      const name=path.join(dir,"source-"+i+".pdf");
      await writeSizedPdf(name,expectedSize); createdFiles.push(name);
    }
    const oversize=path.join(dir,"oversize.pdf");
    await writeSizedPdf(oversize,expectedSize+1); createdFiles.push(oversize);
    await begin("book-printing"); await picker.setInputFiles(oversize);
    await page.getByRole("alert").filter({hasText:"حداکثر حجم هر فایل ۱۰۰ مگابایت"}).waitFor();
    assert.equal(await submit.isDisabled(),true);
    await select(createdFiles[0]); await finish([createdFiles[0]]);
    check(true,"single 100 MiB book PDF persists intact and the next byte is rejected locally");
    await begin("publishing"); await select(createdFiles.slice(0,3)); await finish(createdFiles.slice(0,3));
    check(true,"three disk-backed PDFs totaling 300 MiB submit through the publishing form and all administrator downloads match SHA-256");
  } finally {
    for(const name of createdFiles) await unlink(name);
    await rmdir(dir);
  }
}
