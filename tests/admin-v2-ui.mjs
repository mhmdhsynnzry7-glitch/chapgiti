import assert from "node:assert/strict";
import { mkdir, writeFile, open as openFile, mkdtemp, unlink, rmdir } from "node:fs/promises";
import path from "node:path";
import { uploadHttpBoundaries } from "./upload-http-boundaries.mjs";
import { normalizeDigits } from "../frontend/lib/persian-digits.ts";

export async function adminV2Checks({ page, browser, base, apiOrigin, check, control, serverPids, uploadTemp }) {
  const out = process.env.CHAP_BROWSER_EVIDENCE || ".qa/admin-v2-browser";
  await mkdir(out, { recursive:true });
  await control({seedOrdersFor:"09000000826",orderCount:25,seedTicketsFor:"09000000826",ticketCount:25});
  const api = async url => { const r = await page.request.get(base + "/api/" + url); assert.ok(r.ok()); return r.json(); };
  const guest = await browser.newContext();
  try {
    await guest.route("**/*",route=>route.request().url().startsWith(base) ? route.continue() : route.abort());
    const login = await guest.newPage();
    await login.goto(base+"/admin/orders?status=printing&page=2");
    await login.locator("input[name=username]").waitFor();
    const returnUrl = new URL(new URL(login.url()).searchParams.get("next"),base);
    check(returnUrl.pathname==="/admin/orders" && returnUrl.searchParams.get("status")==="printing" && returnUrl.searchParams.get("page")==="2","a signed-out order deep link preserves its filters through the administrator login redirect");
    await login.goto(base+"/admin/services/new");
    await login.locator("input[name=password]").fill("Old.Test.Password@1");
    await login.getByRole("button",{name:"ورود به مدیریت",exact:true}).click();
    await login.waitForURL(url=>url.pathname==="/admin/services/new");
    await login.locator("input[name=title]").waitFor();
    check(true,"sign-in returns to the requested CMS creation form");
  } finally { await guest.close(); }
  await page.setViewportSize({width:1440,height:960});
  await page.goto(base + "/admin");
  const overview = await api("admin/overview"), cards = page.locator(".v2-metric");
  await cards.first().waitFor();
  check(await cards.count() === 4 && Number(normalizeDigits(await cards.nth(1).locator("strong").innerText()).replace(/٬/g,"")) === overview.priority.total, "four linked dashboard metrics use persisted API totals");
  check((await page.locator(".rail-group").count()) === 5 && Math.round((await page.locator(".admin-sidebar").boundingBox()).width) === 244, "desktop navigation has the approved width and five task groups");
  assert.deepEqual(await page.locator(".priority-list a").evaluateAll(els => els.map(el=>new URL(el.href).pathname.split("/").at(-1))), overview.priority.orders.map(order=>order.id));
  await page.locator(".workflow-bar[href$='status=printing']").click();
  await page.getByLabel("فیلتر وضعیت",{exact:true}).waitFor();
  check(await page.getByLabel("فیلتر وضعیت",{exact:true}).inputValue() === "printing", "workflow link opens the same server status filter");
  await page.getByRole("button",{name:"نیازمند اقدام من",exact:true}).click();
  await page.waitForURL(url => url.searchParams.get("attention") === "mine" && !url.searchParams.has("status"));
  await page.locator(".admin-order-table tbody tr").first().waitFor();
  const filtered=page.url(), first=page.locator(".admin-order-table tbody tr").first();
  await first.getByRole("button").click();
  await page.getByRole("tab",{name:"فایل‌ها",exact:true}).click();
  await page.locator("#order-files:not([hidden])").waitFor();
  await page.reload();
  const selectedFiles=page.getByRole("tab",{name:"فایل‌ها",exact:true,selected:true});
  await selectedFiles.waitFor();
  await page.locator("#order-files:not([hidden])").waitFor();
  await selectedFiles.press("ArrowLeft");
  await page.getByRole("tab",{name:"تاریخچه",exact:true,selected:true}).waitFor();
  check(new URL(page.url()).hash === "#order-history" && await page.locator("#order-history:not([hidden])").isVisible(), "RTL keyboard and hash navigation preserve the active order panel on refresh");
  await page.getByRole("button",{name:"بازگشت به سفارش‌ها",exact:true}).click();
  await page.waitForURL(filtered);
  await page.setViewportSize({width:390,height:844});
  const open=page.getByRole("button",{name:"منوی مدیریت",exact:true});
  await open.click();const drawer=page.getByRole("dialog",{name:"منوی مدیریت چاپخانه"});await drawer.waitFor();
  await page.keyboard.press("Shift+Tab");await page.keyboard.press("Tab");
  check(await drawer.evaluate(node => node.contains(document.activeElement)), "mobile modal keeps keyboard navigation inside the menu");
  await page.screenshot({path:path.join(out,"navigation-390.png")});
  await page.keyboard.press("Escape");
  check(await open.evaluate(node => node === document.activeElement) && !(await drawer.count()), "Escape restores focus to the navigation opener");
  await open.click();await page.locator(".admin-nav a[href='/admin/tickets']").click();
  await page.locator(".conversation-list tbody tr").first().waitFor();
  check(!(await drawer.count()) && !(await page.locator(".support-conversation").isVisible()), "mobile menu closes on navigation and inbox does not open any conversation automatically");
  await page.locator("table a[href^='/admin/tickets/']").first().click();await page.locator(".ticket-thread").waitFor();
  check(!(await page.locator(".support-inbox").isVisible()) && await page.getByRole("link",{name:"بازگشت به فهرست"}).isVisible(), "mobile thread exposes a working return action");
  await page.setViewportSize({width:1366,height:900});
  check(await page.locator(".support-inbox").isVisible() && await page.locator(".ticket-thread").isVisible(), "both inbox and conversation fit a desktop screen");
  await page.screenshot({path:path.join(out,"support-1366.png")});
  await page.goto(base+"/admin");
  for (const width of [1440,1366,1280,1024,768,390,360]) {
    await page.setViewportSize({width,height:width<500?844:960});await page.locator(".v2-metric").first().waitFor();
    check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), "dashboard has no viewport overflow at " + width);
    if ([1440,390].includes(width)) await page.screenshot({path:path.join(out,"dashboard-"+width+".png")});
  }
  await page.goto(base + "/tickets");
  for (const width of [320,390,768,1024,1440]) {
    await page.setViewportSize({width,height:900});
    await page.getByRole("button",{name:"درج تیکت جدید"}).waitFor();
    check(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth+1), "support inbox fits "+width);
    if (width===390 || width===1440) await page.screenshot({path:path.join(out,"support-"+width+".png")});
  }
  await page.getByRole("button",{name:"درج تیکت جدید"}).click();
  await page.getByRole("dialog").screenshot({path:path.join(out,"support-dialog.png")});
  await page.setViewportSize({width:320,height:740});
  check(await page.getByRole("dialog").evaluate(node=>node.scrollWidth<=node.clientWidth+1),"mobile ticket dialog has no horizontal clipping");
  await page.screenshot({path:path.join(out,"support-dialog-mobile.png")});
  await page.setViewportSize({width:1440,height:1000});
  const form = page.locator("#new-ticket");
  await form.locator("[name=subject]").fill("پیوست‌های آزمایشی در مرز حجم مجاز");
  await form.locator("[name=message]").fill("این پیام و سه پرونده صرفاً متعلق به میزبان ایزولهٔ آزمون هستند.");
  const picker=form.locator('input[type="file"]');
  await picker.setInputFiles({name:"draft.pdf",mimeType:"application/pdf",buffer:Buffer.from("%PDF-1.7\n%%EOF")});
  await form.locator(".ticket-file-list li").waitFor();
  await page.route("**/api/tickets/attachments",route=>route.fulfill({status:404,contentType:"text/html",body:"<h1>HTTP Error 404.13</h1>"}),{times:1});
  await form.getByRole("button",{name:"ثبت و ارسال تیکت"}).click();
  await form.getByRole("alert").filter({hasText:"سقف بارگذاری"}).waitFor();
  check(await form.locator("[name=subject]").inputValue() === "پیوست‌های آزمایشی در مرز حجم مجاز" && await form.locator(".ticket-file-list li").count() === 1,
    "IIS HTML size rejection preserves the open draft and names the upload limit in Persian");
  await form.getByRole("button",{name:"حذف draft.pdf"}).click();
  // Disk-backed selections match the native file chooser. A memory-backed Blob
  // can instead be serialized into giant base64 DevTools events by Chromium.
  const source=await mkdtemp(path.join(out,"synthetic-pdfs-"));
  const names=[];
  try {
    for(let n=1;n<=3;n++){
      const name=path.resolve(source,"UAT-"+n+".pdf");
      const handle=await openFile(name,"wx");
      names.push(name);
      try {
        const bytes=100*1024*1024;
        const header=Buffer.from("%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%");
        const tail=offset=>Buffer.from("xref\n0 2\n0000000000 65535 f \n0000000009 00000 n \ntrailer\n<< /Size 2 /Root 1 0 R >>\nstartxref\n"+offset+"\n%%EOF\n");
        const offset=bytes-tail(bytes).length;
        await handle.truncate(bytes); await handle.write(header,0,header.length,0);
        const end=Buffer.concat([Buffer.from("\n"),tail(offset)]);
        await handle.write(end,0,end.length,offset-1);
        assert.equal((await handle.stat()).size,bytes);
      } finally {await handle.close();}
    }
    await form.locator('input[type="file"]').setInputFiles(names);
  await form.locator(".ticket-file-list li").nth(2).waitFor();
  const began=performance.now();
  const pending = page.waitForResponse(response => response.url().endsWith("/api/tickets/attachments") && response.request().method()==="POST", {timeout:100000});
  await form.getByRole("button",{name:"ثبت و ارسال تیکت"}).click();
  const upload = await pending;
  const transferMs=Math.round(performance.now()-began);
  const requestId = upload.headers()["x-request-id"];
  assert.equal(upload.status(),201,"Multipart request " + requestId);
  assert.ok(requestId);
  // Chromium evicts the DevTools body cache on very large POSTs. The real UI follows
  // the receipt to the new resource, which we verify independently through its API.
  await page.waitForURL(url => /^\/tickets\/[0-9a-f-]{36}$/i.test(url.pathname));
  const persisted = await api(new URL(page.url()).pathname.slice(1));
  check(persisted.messages[0].attachments.length===3 && persisted.messages[0].attachments.every(file=>file.size===100*1024*1024),"Chrome submits three 100 MiB files through the real Next proxy into one initial support message");
  const boundaries=await uploadHttpBoundaries({page,base,apiOrigin,check,serverPids,uploadTemp});
  const rejected = await page.request.post(base + "/api/tickets/attachments", {
    headers:{Origin:base},
    multipart:{subject:"آزمون نوع پیوست", message:"آزمون رد نوع پیوست نامعتبر", idempotencyKey:crypto.randomUUID(),
      files:{name:"sample.txt",mimeType:"text/plain",buffer:Buffer.from("synthetic fixture")}},
  });
  const error = await rejected.json();
  assert.equal(rejected.status(),400);
  assert.equal(error.code,"TICKET_ATTACHMENT_INVALID_TYPE");
  assert.equal(error.requestId,rejected.headers()["x-request-id"]);
  check(Boolean(error.requestId),"a rejected initial attachment returns the structured error and its own request ID through the proxy");
  await writeFile(path.join(out,"multipart-limit.json"), JSON.stringify({
    accepted:{status:upload.status(),requestId,transferMs,fileBytes:100*1024*1024,count:3},
    boundaries, rejected:{status:rejected.status(),code:error.code,requestId:error.requestId},
  },null,2));
  } finally { await Promise.all(names.map(name=>unlink(name))); await rmdir(source); }
  await page.goto(base+"/admin/services/new");
  await page.locator("summary").filter({hasText:"نمایش در نتایج جست‌وجو"}).click();
  await page.getByRole("button",{name:"ویرایش عنوان اصلی"}).click();
  check(await page.locator("[name=title]").evaluate(node=>node === document.activeElement), "SEO editor can focus the primary title used when the override is empty");
}
