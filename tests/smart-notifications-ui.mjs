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
  await customer.route("**/pushfa-messaging-sw.js", route => route.fulfill({ contentType:"application/javascript",body:"// binder for isolated UI test" }));
  await customer.exposeFunction("recordFixtureConsent", () => { permissionCalls++; });
  await customer.route("https://sdk.pushfa.com/**", route => {
    loads++;
    return route.fulfill({ headers:{"Access-Control-Allow-Origin":"*"},contentType:"application/javascript",
      body:`window.Pushfa={requestPermission:async()=>{await window.recordFixtureConsent();return window.fixtureAllowed?"fixture-token":null},getSubscriberId:()=>"${device}"};` });
  });
  await customer.goto(base+"/account");
  await button(customer,"فعال‌سازی اعلان روی گوشی و مرورگر").click();
  await button(customer,"آماده‌سازی این مرورگر").waitFor();
  check(loads===0 && permissionCalls===0,"opening device preferences requests neither SDK nor permission");
  await button(customer,"آماده‌سازی این مرورگر").click();
  await button(customer,"اجازهٔ دریافت اعلان در این دستگاه").waitFor();
  check(loads===1 && permissionCalls===0,"explicit SDK preparation does not prompt for permission");
  await button(customer,"اجازهٔ دریافت اعلان در این دستگاه").click();
  await customer.getByText("اعلان فعال نشد.",{exact:false}).waitFor();
  check(enrollments===0 && permissionCalls===1,"denied notification consent creates no browser binding");
  await customer.evaluate(()=>{
    window.fixtureAllowed=true;
    Object.defineProperty(Notification,"permission",{configurable:true,get:()=>"granted"});
  });
  await button(customer,"اجازهٔ دریافت اعلان در این دستگاه").click();
  await customer.getByText("برای اتصال حساب، اعلان تأیید را روی همین دستگاه باز کنید.").waitFor();
  check(enrollments===1 && permissionCalls===2,"granted consent sends only the targeted SDK subscriber for server-side proof");
  const policy={pushEnabled:false,smsEnabled:false,orderEnabled:true,supportEnabled:true,waitMinutes:15,dailyPushLimit:500,dailySmsLimit:30,adminPhone:null,smsEvents:[]};
  await admin.route("**/api/admin/notifications/settings", route=>{
    if(route.request().method()==="PUT") saved=route.request().postDataJSON();
    return route.fulfill({json:route.request().method()==="PUT"?{ok:true}:{policy:saved??policy,simulated:true,pushAvailable:true,smsAvailable:true,hasVerifiedAdminPhone:false,report:[]}});
  });
  await admin.goto(base+"/admin/notification-settings");
  await admin.getByRole("heading",{name:"مدیریت اعلان‌ها"}).waitFor();
  await admin.getByLabel("ارسال پوشفا").check();
  await admin.getByLabel("مهلت بررسی تحویل پوش (دقیقه)").fill("25");
  await button(admin,"ذخیرهٔ سیاست اعلان").click();
  await admin.getByText("سیاست اعلان‌ها ذخیره شد.").waitFor();
  check(saved?.pushEnabled && saved.waitMinutes===25 && await button(admin,"آزمون پیامک مدیر").isDisabled(),"admin policy persists and self-test requires a verified configured destination");
}
