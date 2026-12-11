import fs from "node:fs/promises";
import path from "node:path";
import assert from "node:assert/strict";
import {pdfFixture} from "./pdf-fixture.mjs";
import {checkQuoteSummary} from "./customer-estimate-ui.mjs";
import {formatToman} from "../frontend/lib/money.ts";

export async function orderManagementChecks({page,base,check}) {
  const evidence=process.env.CHAP_BROWSER_EVIDENCE || ".qa/order-management-browser";
  await fs.mkdir(evidence,{recursive:true});
  await page.goto(base+"/services/booklet-printing");
  check(await page.title()==="چاپ جزوه دانشجویی و آموزشی | چاپ گیتی","booklet page has its approved SEO title");
  check(await page.locator('link[rel="canonical"]').getAttribute("href")===base+"/services/booklet-printing","booklet has a canonical URL");
  check((await (await page.request.get(base+"/sitemap.xml")).text()).includes("/services/booklet-printing"),"booklet is in the sitemap");
  await page.getByRole("link",{name:"ثبت درخواست چاپ جزوه"}).click();
  const title=page.locator('input[name="title"]'),service=page.getByLabel("خدمت مورد نیاز",{exact:true}),address=page.locator('textarea[name="deliveryAddress"]');
  await title.fill("جزوهٔ نمونهٔ چاپ گیتی");await page.getByLabel("روش تحویل").selectOption("shipping");await address.fill("نشانی تحویل آزمایشی");
  check((await service.innerText()).includes("چاپ جزوه"),"service CTA opens a booklet request");
  const picker=page.getByLabel("فایل‌های درخواست چاپ",{exact:true});
  await picker.setInputFiles({name:"sample-01.pdf",mimeType:"application/pdf",buffer:pdfFixture()});
  await page.getByText("۱ فایل انتخاب شده").waitFor();
  await service.click(); await page.getByRole("option",{name:"چاپ و صفحه‌آرایی"}).click();
  await page.getByRole("alert").filter({hasText:"حداقل ۲ فایل"}).waitFor();
  check(await page.locator(".ticket-file-list li").count()===1,"service change preserves a selected file and explains the new minimum");
  const quoted=page.waitForResponse(r=>r.url().endsWith("/api/quote") && r.request().method()==="POST");
  await service.click(); await page.getByRole("option",{name:"چاپ جزوه"}).click();
  const estimate=await (await quoted).json();
  const resultCard=page.locator(".quote-panel .price-summary");
  await resultCard.locator("strong").filter({hasText:formatToman(estimate.total)}).waitFor();
  assert.deepEqual(await resultCard.locator("dt").allTextContents(), [
    "قطع جزوه","تیراژ","قیمت هر جزوه قبل از تخفیف","قیمت هر جزوه بعد از تخفیف","تخفیف تیراژ","جمع مبلغ مشمول تخفیف","مبلغ نهایی",
  ]);
  check(!Object.hasOwn(estimate,"setup") && estimate.total===estimate.subtotal-estimate.discountAmount,
    "booklet result keeps all seven rows and the discounted total excludes setup");
  for(const width of [320,390,768,1024,1440,1920]){
    await page.setViewportSize({width,height:width===390?844:960});
    await page.locator(".ticket-attachments").scrollIntoViewIfNeeded();
    check(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),"booklet upload fits RTL viewport "+width);
    await page.screenshot({path:path.join(evidence,"booklet-upload-"+width+".png")});
  }
  await page.getByRole("checkbox",{name:/شرایط ثبت سفارش/}).check();
  const created=page.waitForResponse(r=>r.url().endsWith("/api/orders") && r.request().method()==="POST");
  await page.getByRole("button",{name:"ارسال درخواست چاپ",exact:true}).click();
  const response=await created;assert.equal(response.status(),201);const {id,estimate:storedEstimate}=await response.json();
  check(storedEstimate===estimate.total,"booklet submission retains the setup-free estimate shown to the customer");
  await page.goto(base+"/account/orders/"+id);
  await page.getByRole("button",{name:"ویرایش مشخصات درخواست"}).click();
  const edit=page.getByRole("form",{name:"ویرایش مشخصات درخواست"});
  check(await edit.locator("[name=address]").inputValue()==="نشانی تحویل آزمایشی","saved order address survives navigation");
  await edit.locator("[name=address]").fill("نشانی ویرایش‌شده");
  await edit.getByRole("button",{name:"ذخیره مشخصات"}).click();
  await edit.waitFor({state:"hidden"});await page.reload();
  await page.getByRole("button",{name:"ویرایش مشخصات درخواست"}).click();
  check(await edit.locator("[name=address]").inputValue()==="نشانی ویرایش‌شده","order address persists after edit and full refresh");
  await page.goto(base+"/calculator");
  const result=page.waitForResponse(r=>r.url().endsWith("/api/quote")&&r.request().method()==="POST");
  await page.getByRole("button",{name:"محاسبه هزینه",exact:true}).click();
  const quote=await (await result).json();await checkQuoteSummary(page,quote,check);
  const spec={ pages:120, quantity:100, size:"raghi", paper:"white", color:"bw", binding:"soft" };
  const headers={ Origin:base };
  const quoteResponse=await page.request.post(base+"/api/quote",{headers,data:spec});
  assert.equal(quoteResponse.status(),200);
  const reference=await quoteResponse.json();
  assert.equal(reference.total,(reference.print+reference.binding+reference.cover+reference.extras)*spec.quantity-reference.discountAmount);
  const bootstrap=await (await page.request.get(base+"/api/public/bootstrap")).json();
  const available=Object.keys(bootstrap.orderRequirements);
  assert.ok(available.includes("book-printing") && available.includes("booklet-printing"));
  for (const serviceCode of available) {
    const form=new FormData();
    form.set("payload",JSON.stringify({idempotencyKey:crypto.randomUUID(),title:"آزمون تعرفه خدمت",service:serviceCode,spec,termsAccepted:true}));
    for (const filename of (serviceCode==="page-layout" ? ["primary.pdf","supplement.pdf"] : ["primary.pdf"])) {
      form.append("file",new Blob([pdfFixture(filename)],{type:"application/pdf"}),filename);
    }
    const created=await page.request.post(base+"/api/orders",{headers,multipart:form});
    assert.equal(created.status(),201,serviceCode);
    const receipt=await created.json();
    const saved=await (await page.request.get(base+"/api/customer/orders/"+receipt.id)).json();
    check(receipt.estimate===reference.total && saved.order.estimate===reference.total,
      "approved request for "+serviceCode+" stores the same setup-free total as the calculator");
  }
  for(const width of [390,1440]){
    await page.setViewportSize({width,height:width===390?844:960});
    await page.locator(".calculation-result").screenshot({path:path.join(evidence,"calculator-"+width+".png")});
  }
}
