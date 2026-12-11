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
  let declinedReads = 0;
  const ended = route => { declinedReads++; return route.fulfill({status:401,json:{}}); };
  await customer.route("**/api/customer/notifications/devices", ended);
  await customer.goto(base+"/contact");
  await customer.getByRole("main").waitFor();
  // SignalR stays connected on this page. Wait for the specific reconciliation requests.
  for (let attempt = 0; declinedReads < 2 && attempt < 75; attempt++)
    await new Promise(resolve => setTimeout(resolve, 200));
  assert.equal(declinedReads, 2, "expected two unauthorized device reads on " + new URL(customer.url()).pathname);
  check(declinedReads === 2 && new URL(customer.url()).pathname === "/contact",
    "a background device lookup that remains unauthorized after session reconciliation keeps the public page accessible");
  await customer.unroute("**/api/customer/notifications/devices",ended);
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
          return window.fixtureExisting ? null : "fixture-token";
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
  await customer.evaluate(()=>{
    window.fixtureExisting=true;
    Object.defineProperty(navigator.serviceWorker,"getRegistrations",{configurable:true,value:async()=>[
      {active:{scriptURL:location.origin+"/pushfa-messaging-sw.js?api_public_key=browser-fixture-public"},
       pushManager:{getSubscription:async()=>window.fixtureSubscribed?{expirationTime:null}:null}}
    ]});
  });
  await button(customer,"فعال‌سازی اعلان‌ها").click();
  await customer.getByText("اشتراک فعال این سرویس",{exact:false}).waitFor();
  check(enrollments===0,"a saved subscriber ID and browser permission without an active subscription cannot enroll");
  await customer.evaluate(()=>{window.fixtureSubscribed=true;});
  await button(customer,"فعال‌سازی اعلان‌ها").click();
  await customer.getByText("درخواست ثبت شد.", {exact:false}).waitFor();
  await customer.getByText(device.slice(0,12), {exact:true}).waitFor();
  const dialog=customer.getByRole("dialog",{name:"از سفارش‌هایتان باخبر بمانید"});
  const legacyState = [...state.devices];
  state.devices=[]; state.ownerApprovalRequired=false;
  await customer.evaluate(()=>{for(const key of Object.keys(localStorage)) if(key.startsWith("chap:push-invitation:")) localStorage.removeItem(key);});
  await customer.reload(); await dialog.waitFor();
  check(permissionCalls===3,"ordinary customer invitation opens after SDK preparation without requesting native permission");
  for(const width of [320,390,768,1024,1440,1920]) {
    await customer.setViewportSize({width,height:900});
    check(await dialog.evaluate(el=>el.clientWidth>=el.scrollWidth-1 && el.getBoundingClientRect().right<=innerWidth+1),"consent modal fits viewport "+width);
    if(process.env.CHAP_BROWSER_EVIDENCE) await customer.screenshot({path:process.env.CHAP_BROWSER_EVIDENCE+"/invitation-"+width+".png"});
  }
  state.devices=legacyState; state.ownerApprovalRequired=true;
  await button(customer,"فعلاً نه").click(); await customer.reload();
  await button(customer,"فعال‌سازی اعلان روی گوشی و مرورگر").waitFor();
  check(!await dialog.isVisible(),"dismissed invitation stays closed after refresh");
  let approvals = 0, testDeviceReady = false, smsReady = false;
  await admin.route("**/api/admin/notifications/devices", route => route.fulfill({ json:{
    available:false, ownerApprovalRequired:true, testAllowed:testDeviceReady,
    devices:testDeviceReady?[{id:device,createdAt:new Date().toISOString(),active:true,current:true}]:[], pendingApprovals:approvals?[]:[{id:device,createdAt:new Date().toISOString()}]
  }}));
  await admin.route("**/api/admin/notifications/devices/"+device+"/approve", route => {
    assert.equal(route.request().method(),"POST"); approvals++; return route.fulfill({json:{ok:true}});
  });
  check(enrollments===1 && permissionCalls===3,"granted consent waits for the SDK subscriber and sends only that ID for server-side proof");
  const policy={pushEnabled:false,smsEnabled:false,orderEnabled:true,supportEnabled:true,waitMinutes:15,dailyPushLimit:500,dailySmsLimit:30,adminPhone:null,smsEvents:[]};
  await admin.route("**/api/admin/notifications/settings", route=>{
    if(route.request().method()==="PUT") saved=route.request().postDataJSON();
    return route.fulfill({json:route.request().method()==="PUT"?{ok:true}:{policy:saved??policy,simulated:true,pushAvailable:true,smsAvailable:true,hasVerifiedAdminPhone:smsReady,smsTestAvailable:smsReady,smsTemplates:{NEW_ORDER:true},reportToday:[],report:[]}});
  });
  await admin.goto(base+"/admin/notification-settings");
  await admin.getByRole("heading",{name:"مدیریت اعلان‌ها"}).waitFor();
  await admin.getByText("وضعیت الگوهای پیامک", {exact:true}).click();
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
  await customer.goto(base+"/account?acceptance-test=1");
  await button(customer,"فعال‌سازی اعلان روی گوشی و مرورگر").waitFor();
  await customer.evaluate(device => navigator.serviceWorker.dispatchEvent(new MessageEvent("message", {
    data:{type:"pushfaMessage",url:"/account#device="+device+"&proof=fixture-device-proof"}
  })), device);
  check(!await button(customer,"تأیید اتصال این دستگاه به حساب من").isVisible(),
    "a fabricated foreground message cannot display a confirmation action");
  await customer.evaluate(device => { location.hash="device="+device+"&proof=fixture-device-proof"; }, device);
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
  check(saved?.pushEnabled && saved.waitMinutes===25 && saved.smsEvents.includes('quote.accepted') && saved.smsEvents.includes('order.rejected') && await button(admin,"ارسال پیامک آزمایشی").isDisabled(),"admin policy persists and self-test requires a verified configured destination");

  const testOrder = { id:"b4a2bbcc-f375-4a2a-a287-c5dfa3f789c4", code:"UAT-SMS-001" };
  await admin.route("**/api/admin/notifications/test-orders", route => route.fulfill({ json:[testOrder] }));
  smsReady = true;
  testDeviceReady = true;
  saved = { ...saved, smsEnabled:true, adminPhone:"09120000000" };
  await button(admin, "بازخوانی وضعیت و گزارش").click();
  await button(admin, "تازه‌سازی درخواست‌ها").click();
  const sms = button(admin, "ارسال پیامک آزمایشی");
  const push = button(admin, "آزمون پوش این دستگاه");
  await push.waitFor();
  const selector = admin.getByRole("combobox", {name:"سفارش آزمایشی", exact:true});
  await selector.locator("option").filter({hasText:testOrder.code}).waitFor({state:"attached"});
  check(await sms.isDisabled(), "SMS test requires selecting a valid order in the admin panel");
  await selector.selectOption(testOrder.id);
  await admin.getByText("کد پیگیری " + testOrder.code, {exact:true}).waitFor();
  let requests = 0, pushRequests = 0;
  let smsStatus = {channel:"sms",state:"accepted",accepted:true,delivered:false,errorCode:null,providerReceipt:"1234567",startedAt:new Date().toISOString()};
  await admin.route("**/api/admin/notifications/test", async route => {
    const body = route.request().postDataJSON();
    assert.match(body.requestId, /^[0-9a-f-]{36}$/);
    if (body.channel === "push") {
      pushRequests++;
      assert.equal(body.deviceId, device);
      return route.fulfill({ json:{testId:43} });
    }
    assert.equal(body.orderId,testOrder.id);
    requests++;
    if (requests === 1) {
      await new Promise(resolve => setTimeout(resolve,150));
      return route.fulfill({ status:429, headers:{ "Retry-After":"2" }, json:{code:"RATE_LIMITED",error:"دوباره تلاش کنید."} });
    }
    assert.equal(body.deviceId, undefined);
    return route.fulfill({ json:{testId:42} });
  });
  await admin.route("**/api/admin/notifications/test/42", route => route.fulfill({json:smsStatus}));
  await admin.route("**/api/admin/notifications/test/43", route => route.fulfill({json:{channel:"push",state:"delivered",accepted:true,delivered:true,errorCode:null}}));
  await sms.evaluate(element => { element.click(); element.click(); });
  const timer = admin.getByRole("timer");
  await timer.waitFor();
  check(requests === 1 && await sms.isDisabled() && !await push.isDisabled() && /[۱۲]/.test(await timer.innerText()),
    "double-click queues one HTTP request and Retry-After countdown disables SMS independently");
  await push.click();
  await admin.getByText("تحویل به دستگاه تأیید شد.",{exact:true}).waitFor();
  await timer.waitFor({state:"hidden"});
  await sms.click();
  await admin.getByText("ملی‌پیامک درخواست را پذیرفت. تحویل به گوشی هنوز تأیید نشده است.",{exact:true}).waitFor();
  await admin.getByText("شناسهٔ رسید ملی‌پیامک 1234567", {exact:true}).waitFor();
  check(requests === 2 && pushRequests === 1, "Push continues during the SMS cooldown and acceptance is not displayed as handset delivery");
  const smsSection = admin.getByRole("region", {name:"ارسال آزمایشی ملی‌پیامک"});
  smsStatus = {channel:"sms",state:"failed",accepted:false,delivered:false,errorCode:"SMS_REJECTED"};
  await button(smsSection, "بازخوانی وضعیت این آزمون").click();
  await smsSection.getByRole("alert").filter({hasText:"ملی‌پیامک درخواست ارسال را رد کرد."}).waitFor();
  smsStatus = {channel:"sms",state:"cancelled",accepted:false,delivered:false,errorCode:"SMS_TEST_ORDER_UNAVAILABLE"};
  await button(smsSection, "بازخوانی وضعیت این آزمون").click();
  await smsSection.getByRole("alert").filter({hasText:"سفارش آزمایشی در این دیتابیس پیدا نشد."}).waitFor();
  check(true, "the accessible alert distinguishes provider rejection from an internal test-order failure");
  await admin.setViewportSize({width:390,height:844});
  const responsive = await admin.getByRole("region", {name:"سیاست و گزارش اعلان‌ها"}).evaluate(el =>
    el.scrollWidth <= el.clientWidth + 1 && el.querySelector("label.check-field input").getBoundingClientRect().width > 12);
  check(responsive, "Admin V2 notification cards stay within the mobile RTL viewport with normal checkbox controls");
}
