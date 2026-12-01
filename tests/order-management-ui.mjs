import fs from "node:fs/promises";
import path from "node:path";
import assert from "node:assert/strict";
import {pdfFixture} from "./pdf-fixture.mjs";
import {checkQuoteSummary} from "./customer-estimate-ui.mjs";

export async function orderManagementChecks({page,base,check}) {
  const evidence=process.env.CHAP_BROWSER_EVIDENCE || ".qa/order-management-browser";
  await fs.mkdir(evidence,{recursive:true});
  await page.goto(base+"/services/booklet-printing");
  check(await page.title()==="چاپ جزوه دانشجویی و آموزشی | چاپ گیتی","booklet page has its approved SEO title");
  check(await page.locator('link[rel="canonical"]').getAttribute("href")===base+"/services/booklet-printing","booklet has a canonical URL");
  check((await (await page.request.get(base+"/sitemap.xml")).text()).includes("/services/booklet-printing"),"booklet is in the sitemap");
  await page.getByRole("link",{name:"ثبت درخواست چاپ جزوه"}).click();
  const title=page.locator('input[name="title"]'),service=page.locator('[name="service"]'),address=page.locator('textarea[name="deliveryAddress"]');
  await title.fill("جزوهٔ نمونهٔ چاپ گیتی");await address.fill("نشانی تحویل آزمایشی");
  check(await service.inputValue()==="booklet-printing","service CTA opens a booklet request");
  const picker=page.getByLabel("فایل‌های درخواست چاپ",{exact:true});
  await picker.setInputFiles({name:"sample-01.pdf",mimeType:"application/pdf",buffer:pdfFixture()});
  await page.getByText("۱ فایل انتخاب شده").waitFor();
  await service.selectOption("page-layout");
  await page.getByRole("alert").filter({hasText:"حداقل ۲ فایل"}).waitFor();
  check(await page.locator(".ticket-file-list li").count()===1,"service change preserves a selected file and explains the new minimum");
  await service.selectOption("booklet-printing");
  for(const width of [1440,390]){
    await page.setViewportSize({width,height:width===390?844:960});
    await page.locator(".ticket-attachments").scrollIntoViewIfNeeded();
    check(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),"booklet upload fits RTL viewport "+width);
    await page.screenshot({path:path.join(evidence,"booklet-upload-"+width+".png")});
  }
  await page.getByRole("checkbox",{name:/شرایط ثبت سفارش/}).check();
  const created=page.waitForResponse(r=>r.url().endsWith("/api/orders") && r.request().method()==="POST");
  await page.getByRole("button",{name:"ارسال درخواست چاپ",exact:true}).click();
  const response=await created;assert.equal(response.status(),201);const {id}=await response.json();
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
  for(const width of [390,1440]){
    await page.setViewportSize({width,height:width===390?844:960});
    await page.locator(".calculation-result").screenshot({path:path.join(evidence,"calculator-"+width+".png")});
  }
}
