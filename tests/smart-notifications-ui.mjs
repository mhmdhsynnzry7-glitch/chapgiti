import assert from "node:assert/strict";

// Provider/management API contracts are covered separately on disposable SQL. These browser
// fixtures exercise consent and rendering without ever reaching a vendor domain.
export async function smartNotificationUi(customer, admin, base, check) {
  const manifest = await (await customer.request.get(base + "/manifest.webmanifest")).json();
  for (const size of [192, 512]) {
    const icon = manifest.icons.find(icon => icon.sizes === size + "x" + size);
    assert.ok(icon);
    const response = await customer.request.get(new URL(icon.src, base).href, {headers: {Accept:"image/png"}});
    assert.equal(response.status(), 200);
    const bytes = await response.body();
    assert.equal(bytes.toString("ascii", 1, 4), "PNG");
    assert.equal(bytes.readUInt32BE(16), size);
    assert.equal(bytes.readUInt32BE(20), size);
  }
  check(manifest.dir==="rtl" && manifest.display==="standalone", "installable RTL manifest serves both real launcher icon dimensions");
  const button = (page, name) => page.getByRole("button", { name, exact: true });
  let permissionCalls = 0, enrollments = 0, loads = 0, saved = null;
  const device = "54c99a66-1321-497f-be9d-36434b153f0a";
  const state = { available:true, simulated:false, publicKey:"browser-fixture-public", devices:[] };
  await customer.route("**/api/customer/notifications/devices", route => {
    if (route.request().method() === "POST") { enrollments++; assert.equal(route.request().postDataJSON().subscriberId,device); }
    return route.fulfill({ json:route.request().method()==="POST"?{id:device}:state });
  });
  let workerMode = "html";
  await customer.route("**/pushfa-messaging-sw.js", route => {
    assert.equal(route.request().method(), "GET");
    if (workerMode === "html") return route.fulfill({ contentType: "text/html", body: "<html></html>" });
    const key = workerMode === "ready" ? state.publicKey : "different-fixture-service";
    return route.fulfill({ contentType: "application/javascript", body: `importScripts("https://sdk.pushfa.com/dynamic-v2.js?api_public_key=${key}");` });
  });
  await customer.exposeFunction("recordFixtureConsent", () => { permissionCalls++; });
  await customer.route("https://sdk.pushfa.com/**", route => {
    const url = new URL(route.request().url());
    assert.equal(url.pathname, "/notification-v2.js");
    assert.equal(url.searchParams.get("api_public_key"), state.publicKey);
    assert.equal(url.searchParams.get("manual_prompt"), "1");
    loads++;
    return route.fulfill({ headers:{"Access-Control-Allow-Origin":"*"},contentType:"application/javascript",
      body: `window.Pushfa = {
        requestPermission: async () => {
          await window.recordFixtureConsent();
          if (!window.fixtureAllowed) return null;
          setTimeout(() => {
            window.fixtureSubscriber = "${device}";
            window.dispatchEvent(new CustomEvent("pushfaSubscriberId"));
          }, 75);
          return "fixture-token";
        },
        getSubscriberId: () => window.fixtureSubscriber || null
      };` });
  });
  await customer.goto(base+"/account");
  await button(customer,"فعال‌سازی اعلان روی گوشی و مرورگر").click();
  await button(customer,"آماده‌سازی این مرورگر").waitFor();
  check(loads===0 && permissionCalls===0,"opening device preferences requests neither SDK nor permission");
  await button(customer,"فعلاً نه").click();
  check(loads===0 && permissionCalls===0 && !await button(customer,"آماده‌سازی این مرورگر").isVisible(), "declining the invitation closes preferences without permission or enrollment");
  await button(customer,"فعال‌سازی اعلان روی گوشی و مرورگر").click();
  await button(customer,"آماده‌سازی این مرورگر").click();
  await customer.getByText("فایل رسمی اعلان این سرویس هنوز روی سایت نصب نشده است.").waitFor();
  check(loads === 0 && permissionCalls === 0, "missing worker blocks SDK and browser permission");
  workerMode = "wrong-service";
  await button(customer,"آماده‌سازی این مرورگر").click();
  await customer.getByText("فایل اعلان نصب‌شده با سرویس این سایت مطابقت ندارد.").waitFor();
  check(loads === 0 && enrollments === 0, "worker for another Pushfa service cannot bind a customer device");
  workerMode = "ready";
  await button(customer,"آماده‌سازی این مرورگر").click();
  await button(customer,"فعال‌سازی اعلان‌ها").waitFor();
  check(loads===1 && permissionCalls===0,"explicit SDK preparation does not prompt for permission");
  await button(customer,"فعال‌سازی اعلان‌ها").click();
  await customer.getByText("اعلان فعال نشد.",{exact:false}).waitFor();
  check(enrollments===0 && permissionCalls===1,"denied notification consent creates no browser binding");
  await customer.evaluate(()=>{
    window.fixtureAllowed=true;
    Object.defineProperty(Notification,"permission",{configurable:true,get:()=>"granted"});
  });
  await button(customer,"فعال‌سازی اعلان‌ها").click();
  await customer.getByText("برای اتصال حساب، اعلان تأیید را روی همین دستگاه باز کنید.").waitFor();
  check(enrollments===1 && permissionCalls===2,"granted consent waits for the SDK subscriber and sends only that ID for server-side proof");
  const policy={pushEnabled:false,smsEnabled:false,orderEnabled:true,supportEnabled:true,waitMinutes:15,dailyPushLimit:500,dailySmsLimit:30,adminPhone:null,smsEvents:[]};
  await admin.route("**/api/admin/notifications/settings", route=>{
    if(route.request().method()==="PUT") saved=route.request().postDataJSON();
    return route.fulfill({json:route.request().method()==="PUT"?{ok:true}:{policy:saved??policy,simulated:true,pushAvailable:true,smsAvailable:true,hasVerifiedAdminPhone:false,smsTestAvailable:false,smsTemplates:{NEW_ORDER:true},reportToday:[],report:[]}});
  });
  await admin.goto(base+"/admin/notification-settings");
  await admin.getByRole("heading",{name:"مدیریت اعلان‌ها"}).waitFor();
  await admin.getByText("سفارش جدید · شناسه تنظیم شده", {exact:true}).waitFor();
  await admin.getByRole("heading", {name:"ارسال‌های امروز و ۳۰ روز گذشته"}).waitFor();
  await admin.getByLabel("ارسال پوشفا").check();
  await admin.getByLabel("تأیید قیمت توسط مشتری", {exact:true}).check();
  await admin.getByLabel("رد درخواست چاپ", {exact:true}).check();
  await admin.getByLabel("مهلت بررسی تحویل پوش (دقیقه)").fill("25");
  await button(admin,"ذخیرهٔ سیاست اعلان").click();
  await admin.getByText("سیاست اعلان‌ها ذخیره شد.").waitFor();
  check(saved?.pushEnabled && saved.waitMinutes===25 && saved.smsEvents.includes('quote.accepted') && saved.smsEvents.includes('order.rejected') && await button(admin,"آزمون پیامک مدیر").isDisabled(),"admin policy persists and self-test requires a verified configured destination");
}
