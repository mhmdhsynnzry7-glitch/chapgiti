import assert from "node:assert/strict";
import { browserPort } from "../browser-port.mjs";

const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
async function until(get, predicate, label, timeout = 12000) {
  const end = Date.now() + timeout;
  let value;
  do {
    value = await get();
    if (predicate(value)) return value;
    await pause(125);
  } while (Date.now() < end);
  const diagnostic = value?.customer ? " (customer " + value.customer + ", admin " + value.admin + ")" : "";
  throw new Error(label + diagnostic);
}

async function nativeDevice(chromium, base, errors, nativeWindow) {
  const port = await browserPort();
  const server = await chromium.launchServer({ headless: !nativeWindow,
    executablePath: process.env.CHROME_PATH || "C:/Program Files/Google/Chrome/Application/chrome.exe",
    args: [...(nativeWindow ? ["--window-position=-16000,-16000"] : []), "--remote-debugging-address=127.0.0.1", "--remote-debugging-port=" + port] });
  try {
    // Default Playwright contexts emulate foreground tabs. Attach to this private Chrome profile with native visibility.
    const browser = await chromium.connectOverCDP("http://127.0.0.1:" + port, { noDefaults: true });
    const context = browser.contexts()[0];
    await context.route("**/*", route => route.request().url().startsWith(base + "/") ? route.continue() : route.abort());
    const page = await context.newPage();
    page.on("pageerror", e => errors.push(e.message));
    await page.goto(base + "/customer");
    return { page, context, browser, server };
  } catch (error) { await server.close(); throw error; }
}

async function request(page, method, path, body, expected = 200) {
  const result = await page.evaluate(async ({ method, path, body }) => {
    const res = await fetch("/api/" + path, { method, cache: "no-store",
      headers: { "Content-Type": "application/json" }, body: body === undefined ? undefined : JSON.stringify(body) });
    return { status: res.status, data: await res.json() };
  }, { method, path, body });
  assert.equal(result.status, expected, method + " " + path + " " + (result.data?.code || ""));
  return result.data;
}

export async function presenceBrowser({ chromium, api, base, check }) {
  assert.equal(new URL(api).hostname, "127.0.0.1");
  assert.ok(process.env.CHAP_PRESENCE_FIXTURE);
  const devices = [], errors = [], hints = [];
  async function device(role, nativeWindow = false) {
    const d = await nativeDevice(chromium, base, errors, nativeWindow); devices.push(d);
    const credentials = role === "admin" ? { username: "admin" } : { phone: "09100000001" };
    await request(d.page, "POST", role === "admin" ? "auth/login" : "customer/login",
      { ...credentials, password: "Isolated.Sql@2026" });
    await d.page.goto(base + (role === "admin" ? "/admin" : "/account"));
    return d;
  }
  try {
    const operator = await device("admin"), primary = await device("customer", true);
    const a = operator.page, c = primary.page;
    c.on("websocket", ws => { if (ws.url().includes("/support")) ws.on("framereceived", f => {
      if (String(f.payload).includes('"Changed"')) hints.push(true);
    }); });
    const { id: ticket } = await request(c, "POST", "tickets", { subject: "Smart presence Chrome fixture",
      message: "Synthetic SQL and Chrome presence acceptance.", idempotencyKey: crypto.randomUUID() }, 201);
    const path = "tickets/" + ticket, adminPath = "admin/" + path;
    async function probe(message, drain = false) {
      const res = await fetch(api + "/__fixture/support-presence", { method: "POST",
        headers: { "Content-Type": "application/json", "X-Fixture-Key": process.env.CHAP_PRESENCE_FIXTURE },
        body: JSON.stringify({ ticket, message, drain }) });
      assert.equal(res.status, 200); return res.json();
    }
    const status = (role, state) => until(() => probe(), p => p[role] === state, role + " presence " + state);
    const send = async (target, key = crypto.randomUUID(), admin = true) => {
      await request(target, "POST", (admin ? adminPath : path) + "/messages", {
        message: "Chrome fixture " + key, idempotencyKey: key }, 201);
      return key;
    };
    const seen = (id, admin = false) => until(() => request(a, "GET", adminPath),
      result => !!result.messages.find(m => m.id === id && m.actor === (admin ? "customer" : "admin"))?.read_at, "exact SQL receipt");
    const inboxCount = async () => (await request(c, "GET", "customer/notifications?pageSize=50")).items
      .filter(n => n.entityId === ticket && n.eventType === "ticket.message").length;
    const show = async (p, target) => {
      await p.goto(base + "/" + target); await p.locator(".ticket-messages").waitFor();
      await p.locator(".ticket-messages").scrollIntoViewIfNeeded();
    };
    async function resumeAccount() {
      await c.bringToFront();
      // Closing a native window/tab can leave focus on browser chrome on Windows.
      // Give focus back through an actual user click, then verify both DOM signals and the hub state.
      await c.getByRole("heading", {level:1}).first().click();
      await until(() => c.evaluate(() => document.visibilityState === "visible" && document.hasFocus()), Boolean, "account tab has native focus");
      await status("customer", "Elsewhere");
    }
    const hide = async d => {
      const tab = await d.context.newPage(); await tab.bringToFront();
      await until(() => d.page.evaluate(() => [document.visibilityState, document.hasFocus()]),
        ([v, f]) => v === "hidden" && !f, "Chrome switches the authenticated tab to the background");
      return tab;
    };

    await show(a, adminPath); await show(c, path);
    await status("admin", "InConversation"); await status("customer", "InConversation");
    // Observe transient toasts too; polling the final DOM could miss one.
    for (const page of [a, c]) await page.evaluate(() => {
      window.presenceTestToasts = [];
      new MutationObserver(records => records.forEach(record => record.addedNodes.forEach(node => {
        if (node instanceof Element && (node.matches(".toast,[data-sonner-toast]") || node.querySelector(".toast,[data-sonner-toast]")))
          window.presenceTestToasts.push(true);
      }))).observe(document.body, { childList: true, subtree: true });
    });
    const before = await inboxCount(), live = await send(a);
    await c.locator('[data-message-id="' + live + '"]').scrollIntoViewIfNeeded();
    await seen(live);
    let p = await probe(live, true);
    check(hints.length > 0 && p.jobs.seen === 2 && p.jobs.sent === 0 && p.jobs.sms === 0 && before === await inboxCount(),
      "real WebSocket renders the live message once, exact SQL read suppresses both device pushes, inbox duplicate and SMS");
    const reverse = await send(c, crypto.randomUUID(), false);
    await a.locator('[data-message-id="' + reverse + '"]').scrollIntoViewIfNeeded();
    await seen(reverse, true);
    check((await probe(reverse, true)).jobs.seen === 1, "same-conversation customer reply suppresses the administrator device too");

    check((await Promise.all([a, c].map(page => page.evaluate(() => window.presenceTestToasts.length)))).every(n => n === 0),
      "incoming live replies never create a transient toast in either role");
    const order = process.env.CHAP_PRESENCE_ORDER;
    assert.match(order, /^[a-f0-9-]{36}$/i);
    await request(a, "POST", "admin/orders/" + order + "/open", {});
    const detail = await request(a, "GET", "admin/orders/" + order);
    await request(a, "POST", "admin/orders/" + order + "/quotes", { idempotencyKey:crypto.randomUUID(),
      expectedVersion:detail.order.version,amountToman:220000,scopeText:"Presence order fixture",deliveryTerms:"",exclusionsText:"" });
    const orders = (await request(c, "GET", "customer/notifications?pageSize=50")).items;
    check(orders.some(n => n.eventType === "quote.issued" && n.entityId === order),
      "both parties viewing support does not suppress a different order's quote");

    await c.goto(base + "/account"); await status("customer", "Elsewhere");
    const elsewhere = await send(a);
    const summary = await request(c, "GET", "customer/notifications/unread-count");
    const suppressed = (await probe(elsewhere, true)).jobs;
    check(suppressed.active === 1 && suppressed.sent === 0 && suppressed.pending === 0 && suppressed.sms === 0 && await inboxCount() === before + 1 &&
        summary.unreadSupportCount > 0, "active elsewhere receives only an inbox entry and unread support count");
    const browserCdp = await primary.browser.newBrowserCDPSession();
    const windowOpened = primary.context.waitForEvent("page");
    await browserCdp.send("Target.createTarget", { url: "about:blank", newWindow: true });
    const otherWindow = await windowOpened;
    await otherWindow.bringToFront();
    await until(() => c.evaluate(() => [document.visibilityState, document.hasFocus()]),
      ([v, f]) => v === "visible" && !f, "a second native Chrome window removes focus while leaving the first page visible");
    await status("customer", "Inactive");
    const blurred = await send(a);
    check((await probe(blurred, true)).jobs.sent === 2, "visible but unfocused native window does not suppress offline delivery");
    await otherWindow.close(); await resumeAccount();
    const hidden = await hide(primary); await status("customer", "Offline");
    const offline = await send(a);
    p = await probe(offline, true);
    check(p.jobs.sent === 2 && p.jobs.sms === 0, "a genuinely hidden Chrome tab receives mock Pushfa on both verified devices and no support SMS");

    for(let round=0; round<4; round++) {
      const sentBefore=(await probe()).sends;
      const concurrent = await Promise.all([send(a), send(a), send(a)]);
      const jobs = await Promise.all(concurrent.map(id => probe(id)));
      assert.equal(jobs.filter(x => x.jobs.pending === 2).length, 1);
      const last = concurrent[jobs.findIndex(x => x.jobs.pending === 2)];
      const combined = await probe(last, true);
      check(jobs.reduce((sum, x) => sum + x.jobs.coalesced, 0) === 4 && combined.jobs.sent === 2 && combined.sends === sentBefore + 2,
        "concurrent persisted replies coalesce to exactly one external push per enrolled device");
    }

    const pending = await send(a);
    await hidden.close(); await resumeAccount();
    p = await probe(pending, true);
    check(p.jobs.active === 2 && p.jobs.sent === 0, "worker rechecks arrival on another page before dispatching an offline-enqueued message");

    const second = await device("customer");
    await show(second.page, path); await status("customer", "InConversation");
    const multi = await send(a);
    await second.page.locator('[data-message-id="' + multi + '"]').scrollIntoViewIfNeeded();
    await seen(multi);
    const background = await hide(primary);
    p = await probe(multi, true);
    check(p.jobs.seen === 2 && p.jobs.sent === 0 && await second.page.locator('[data-message-id="' + multi + '"]').count() === 1,
      "one active device reading the message suppresses delivery to every device of the same identity");

    // A focused window and an authorized group still cannot acknowledge content outside the viewport.
    const viewport = await second.page.context().newCDPSession(second.page);
    await viewport.send("Emulation.setDeviceMetricsOverride", { width: 900, height: 220, deviceScaleFactor: 1, mobile: false });
    await second.page.evaluate(() => scrollTo({top:0,behavior:"instant"}));
    const offscreen = await send(a);
    await second.page.locator('[data-message-id="' + offscreen + '"]').waitFor({ state: "attached" });
    const rect = await second.page.locator('[data-message-id="' + offscreen + '"]').boundingBox();
    assert.ok(rect && rect.y >= 220, "test message really is outside the viewport");
    p = await probe(offscreen, true);
    check(p.jobs.pending === 2 && !((await request(a,"GET",adminPath)).messages.find(m=>m.id===offscreen).read_at),
      "joined focused tab without a rendered visible message retains unread state and pending work");
    await until(() => request(second.page, "GET", "customer/notifications?pageSize=50"),
      result => result.items.some(item => item.id === p.noticeId && item.eventType === "ticket.message"),
      "unseen live notice becomes a normal durable inbox item after the receipt window");
    check(true, "a missed live message becomes visible in the SQL-backed inbox even while push waits for a receipt");
    // Closing a CDP attachment alone leaves the native Chrome process and its sockets alive.
    await second.page.close();
    await second.server.close();
    await status("customer", "Offline");
    p = await probe(offscreen, true);
    check(p.jobs.sent === 2 && p.jobs.sms === 0, "disconnect without a receipt recovers the missed message through mock Pushfa");
    await background.close(); await c.bringToFront();
    await show(c, path); await status("customer", "InConversation");
    await c.locator('[data-message-id="' + offscreen + '"]').scrollIntoViewIfNeeded(); await seen(offscreen);
    check(await c.locator('[data-message-id="' + offscreen + '"]').count() === 1, "reconnected browser reconciles the missed SQL message once");

    // Freeze Chromium's renderer without a graceful disconnect so the server must expire the heartbeat lease.
    const session = await primary.context.newCDPSession(c);
    await session.send("Page.setWebLifecycleState", { state: "frozen" });
    try {
      await until(() => probe(), x => x.customer === "Offline", "frozen renderer heartbeat expires", 42000);
      const lost = await send(a);
      check((await probe(lost, true)).jobs.sent === 2, "stale heartbeat cannot prevent external delivery while Chrome is frozen");
    } finally { await session.send("Page.setWebLifecycleState", { state: "active" }); }
    check(errors.length === 0, "smart presence scenarios complete without an uncaught Chrome error");
  } finally {
    for (const d of devices.reverse()) { await d.browser.close().catch(()=>{}); await d.server.close(); }
  }
}
