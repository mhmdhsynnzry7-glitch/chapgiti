import assert from "node:assert/strict";

// Provider/management API contracts are covered separately on disposable SQL. These browser
// fixtures exercise consent and rendering without ever reaching a vendor domain.
export async function smartNotificationUi(customer, admin, base, check) {
  const sampleDevice = "54c99a66-1321-497f-be9d-36434b153f0a";
  const guest = await customer.context().browser().newContext();
  try {
    for (const role of ["customer","admin"]) {
      const revoked = await guest.request.delete(base + "/api/" + role + "/notifications/devices/" + sampleDevice, {headers:{ Origin:base }});
      assert.equal(revoked.status(), 401);
    }
    const invalid = await guest.request.delete(base + "/api/customer/notifications/devices/invalid");
    assert.equal(invalid.status(), 405);
    check(true, "device revocation through Next reaches both authenticated routes and rejects unrelated paths");
  } finally { await guest.close(); }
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
  const state = { available:true, simulated:false, publicKey:"browser-fixture-public", ownerApprovalRequired:true, devices:[] };
  await customer.route("**/api/customer/notifications/devices", route => {
    if (route.request().method() === "POST") { state.devices=[{id:device,createdAt:new Date().toISOString(),active:false,current:true}]; enrollments++; assert.equal(route.request().postDataJSON().subscriberId,device); }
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
  await button(customer,"تلاش مجدد برای اتصال").waitFor();
  check(loads===0 && permissionCalls===0,"opening device preferences requests neither SDK nor permission");
  await button(customer,"فعلاً نه").click();
  check(loads===0 && permissionCalls===0 && !await button(customer,"تلاش مجدد برای اتصال").isVisible(), "declining the invitation closes preferences without permission or enrollment");
  await button(customer,"فعال‌سازی اعلان روی گوشی و مرورگر").click();
  await customer.getByText("فایل رسمی اعلان این سرویس هنوز روی سایت نصب نشده است.").waitFor();
  check(loads === 0 && permissionCalls === 0, "missing worker blocks SDK and browser permission");
  workerMode = "wrong-service";
  await button(customer,"تلاش مجدد برای اتصال").click();
  await customer.getByText("فایل اعلان نصب‌شده با سرویس این سایت مطابقت ندارد.").waitFor();
  check(loads === 0 && enrollments === 0, "worker for another Pushfa service cannot bind a customer device");
  workerMode = "ready";
  await button(customer,"تلاش مجدد برای اتصال").click();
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
  await customer.getByText("درخواست ثبت شد.", {exact:false}).waitFor();
  await customer.getByText(device.slice(0,12), {exact:true}).waitFor();
  let approvals = 0;
  await admin.route("**/api/admin/notifications/devices", route => route.fulfill({ json:{
    available:false, ownerApprovalRequired:true, devices:[], pendingApprovals:approvals?[]:[{id:device,createdAt:new Date().toISOString()}]
  }}));
  await admin.route("**/api/admin/notifications/devices/"+device+"/approve", route => {
    assert.equal(route.request().method(),"POST"); approvals++; return route.fulfill({json:{ok:true}});
  });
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
  await button(admin,"فعال‌سازی اعلان روی گوشی و مرورگر").click();
  await admin.getByText(device.slice(0,12), {exact:true}).waitFor();
  await button(admin,"تأیید این درخواست").click();
  await admin.getByText("درخواست تأیید شد.",{exact:false}).waitFor();
  await customer.route("**/api/customer/notifications/devices/"+device+"/confirm", route => {
    assert.equal(route.request().postDataJSON().proof,"fixture-device-proof");
    assert.equal(approvals,1);
    state.devices[0].active=true;
    return route.fulfill({json:{ok:true}});
  });
  await customer.goto(base+"/account?acceptance-test=1#device="+device+"&proof=fixture-device-proof");
  await button(customer,"تأیید اتصال این دستگاه به حساب من").click();
  await customer.getByText("این دستگاه تأیید شد.",{exact:true}).waitFor();
  check(state.devices[0].active && !customer.url().includes("proof="), "proof link activates the enrolled browser and removes the proof fragment");
  check(approvals===1 && !await button(admin,"تأیید این درخواست").isVisible(), "owner approves first pending device without typing a subscriber ID");
  await admin.getByLabel("ارسال پوشفا").check();
  await admin.getByLabel("تأیید قیمت توسط مشتری", {exact:true}).check();
  await admin.getByLabel("رد درخواست چاپ", {exact:true}).check();
  await admin.getByLabel("مهلت بررسی تحویل پوش (دقیقه)").fill("25");
  await button(admin,"ذخیرهٔ سیاست اعلان").click();
  await admin.getByText("سیاست اعلان‌ها ذخیره شد.").waitFor();
  check(saved?.pushEnabled && saved.waitMinutes===25 && saved.smsEvents.includes('quote.accepted') && saved.smsEvents.includes('order.rejected') && await button(admin,"آزمون پیامک مدیر").isDisabled(),"admin policy persists and self-test requires a verified configured destination");
}
