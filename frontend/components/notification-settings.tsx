"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { api } from "@/lib/api-client";
import { notificationTime } from "@/lib/notifications";
import NotificationDevices from "./notification-devices";
import { NotificationTestFeedback, useNotificationTest } from "./notification-test";

const smsEvents: Record<string, string> = {
  "order.created": "سفارش جدید برای مدیر",
  "quote.issued": "پیشنهاد قیمت",
  "order.information_requested": "درخواست اطلاعات",
  "order.correction_requested": "درخواست اصلاح فایل",
  "order.terms_issued": "شرایط نهایی",
  "order.request_edited": "ویرایش درخواست توسط مشتری",
  "order.information_provided": "ارسال اطلاعات تکمیلی توسط مشتری",
  "order.correction_submitted": "ارسال فایل اصلاحی توسط مشتری",
  "quote.accepted": "تأیید قیمت توسط مشتری",
  "quote.revision_requested": "درخواست اصلاح قیمت توسط مشتری",
  "order.terms_accepted": "تأیید شرایط نهایی توسط مشتری",
  "order.terms_amendment": "درخواست اصلاح شرایط نهایی توسط مشتری",
  "order.ready": "آمادهٔ تحویل",
  "order.rejected": "رد درخواست چاپ",
};
const templateNames: Record<string, string> = {
  NEW_ORDER: "سفارش جدید", QUOTE: "پیشنهاد قیمت", CORRECTION: "درخواست اصلاح",
  FINAL_TERMS: "شرایط نهایی", CUSTOMER_ACTION: "اقدام جدید مشتری",
  ORDER_READY: "آمادهٔ تحویل", ORDER_REJECTED: "رد درخواست چاپ",
};
const deliveryErrors: Record<string, string> = {
  SMS_CONTRACT_SUPERSEDED: "کار ثبت‌شده با تنظیمات یا قرارداد قبلی پیامک",
  SMS_REJECTED: "رد درخواست توسط ملی‌پیامک",
  SMS_CREDENTIALS_REFUSED: "دسترسی کلید یا حساب رد شد",
  SMS_PAYMENT_REQUIRED: "ملی‌پیامک بررسی پرداخت را لازم دانست",
  SMS_NOT_CONFIGURED: "پیکربندی داخلی ملی‌پیامک ناقص است",
  SMS_TEST_ORDER_UNAVAILABLE: "سفارش آزمایشی در این دیتابیس پیدا نشد",
  NO_VERIFIED_DESTINATION: "گیرندهٔ تأییدشده در دسترس نبود",
  CHANNEL_DISABLED: "کانال غیرفعال است",
  EVENT_DISABLED: "اعلان خارجی این بخش در سیاست مدیر غیرفعال است",
  EVENT_NOT_ELIGIBLE: "این رویداد مشمول پیامک نیست",
  NO_REGISTERED_DEVICE: "دستگاه فعال و تأییدشده‌ای ثبت نشده است",
  RECIPIENT_NOT_ALLOWED: "گیرنده برای ارسال آزمایشی مجاز نیست",
  CONVERSATION_READ: "پیام در گفتگو خوانده شده است",
  RECIPIENT_ACTIVE: "گیرنده در سایت فعال است",
  COALESCED: "پیام‌های متوالی تجمیع شدند",
  DEVICE_INACTIVE: "دستگاه دیگر فعال نیست",
  SESSION_ENDED: "نشست دستگاه پایان یافته است",
  INTERRUPTED_SEND: "پردازش ارسال در برنامه قطع شد",
  SMS_TARGET_INVALID: "شماره یا کد پیگیری نامعتبر",
  SMS_RESPONSE_UNKNOWN: "پاسخ قطعی از ملی‌پیامک دریافت نشد",
  SMS_RECEIPT_UNKNOWN: "رسید معتبر ملی‌پیامک دریافت نشد",
  ORDER_CHANGED: "وضعیت یا نسخهٔ سفارش تغییر کرده است",
  ALREADY_READ: "اعلان خوانده شده است",
  ORDER_VIEWED: "جزئیات به‌روز سفارش مشاهده شده است",
  PUSH_DELIVERED: "پوش به یکی از دستگاه‌ها تحویل شده است",
  DAILY_LIMIT: "سقف روزانهٔ ارسال تکمیل شده است",
  EXPIRED: "کار ارسال منقضی شده است",
};
const states: Record<string, string> = {
  pending: "در صف", sending: "در حال ارسال", retry: "در انتظار تلاش مجدد",
  accepted: "پذیرفته‌شده توسط سرویس", delivered: "تحویل تأییدشده", failed: "ناموفق", unknown: "نتیجه نامعلوم", cancelled: "لغوشده",
};
const toggles = [
  ["pushEnabled", "ارسال پوشفا"], ["smsEnabled", "پیامک اطلاع‌رسانی و جایگزین"],
  ["orderEnabled", "اعلان خارجی سفارش‌ها"], ["supportEnabled", "پوش پیام‌های پشتیبانی"],
] as const;
const limits = [
  ["waitMinutes", "مهلت بررسی تحویل پوش (دقیقه)", 1, 1440],
  ["dailyPushLimit", "سقف پوش در روز", 0, 100000], ["dailySmsLimit", "سقف پیامک در روز", 0, 10000],
] as const;
type Policy = {
  pushEnabled: boolean; smsEnabled: boolean; orderEnabled: boolean; supportEnabled: boolean;
  waitMinutes: number; dailyPushLimit: number; dailySmsLimit: number; adminPhone: string | null; smsEvents: string[];
};
type DeliveryRow = {
  channel: string; state: string; errorCode: string | null; count: number;
  attempted: number; accepted: number; delivered: number; read: number; estimatedCredits: number | null;
};
type TestOrder = { id: string; code: string };
type Settings = {
  policy: Policy; simulated: boolean; pushAvailable: boolean; smsAvailable: boolean;
  hasVerifiedAdminPhone: boolean; lastSmsTestAt?: string | null; smsTestAvailable: boolean; smsTemplates: Record<string, boolean> | null;
  report: DeliveryRow[]; reportToday: DeliveryRow[];
};

export default function NotificationSettings() {
  const path = "admin/notifications/settings";
  const [result, setResult] = useState<Settings>();
  const [policy, setPolicy] = useState<Policy>();
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [testOrders, setTestOrders] = useState<TestOrder[]>();
  const [selectedId, setSelectedId] = useState("");
  const [orderError, setOrderError] = useState(false);
  const [orderLoad, setOrderLoad] = useState(0);
  const saving = useRef(false);
  const smsTest = useNotificationTest("sms");
  const apply = useCallback((value: Settings) => { setResult(value); setPolicy(value.policy); }, []);
  const reload = async () => apply(await api<Settings>(path));

  useEffect(() => {
    let active = true;
    api<Settings>(path).then(value => { if (active) apply(value); })
      .catch(() => { if (active) setError("اطلاعات مدیریت اعلان دریافت نشد."); });
    return () => { active = false; };
  }, [apply]);

  const smsTestAvailable = result?.smsTestAvailable;
  useEffect(() => {
    if (!smsTestAvailable) return;
    let active = true;
    api<TestOrder[]>("admin/notifications/test-orders").then(orders => {
      if (!active) return;
      setTestOrders(orders);
      setOrderError(false);
      setSelectedId(id => orders.some(order => order.id === id) ? id : "");
    }).catch(() => { if (active) setOrderError(true); });
    return () => { active = false; };
  }, [orderLoad, smsTestAvailable]);

  const selectedOrder = testOrders?.find(order => order.id === selectedId);
  const lastSmsTestAt = smsTest.startedAt ?? result?.lastSmsTestAt;

  async function act(operation: () => Promise<void>) {
    if (saving.current) return;
    saving.current = true;
    setBusy(true);
    setError("");
    setMessage("");
    try { await operation(); }
    catch (cause) { setError(cause instanceof Error ? cause.message : "عملیات انجام نشد."); }
    finally { saving.current = false; setBusy(false); }
  }

  async function save() {
    await api(path, { method: "PUT", body: JSON.stringify(policy) });
    await reload();
    setMessage("سیاست اعلان‌ها ذخیره شد.");
  }

  return (
    <section className="notification-settings" aria-label="سیاست و گزارش اعلان‌ها">
      {message && <p className="notice" role="status">{message}</p>}
      {error && <p className="error-message" role="alert">{error}</p>}
      {result && policy && <>
        <section className="panel" aria-labelledby="notification-services-heading">
          <div className="panel-title"><h2 id="notification-services-heading">وضعیت سرویس‌ها</h2>
            {result.simulated && <small>محیط شبیه‌سازی‌شده</small>}
          </div>
          <dl className="notification-service-status">
            <div><dt>ملی‌پیامک</dt><dd>{result.smsAvailable ? "پیکربندی آماده" : "غیرفعال یا پیکربندی ناقص"}</dd></div>
            <div><dt>پوشفا</dt><dd>{result.pushAvailable ? "پیکربندی آماده" : "غیرفعال یا پیکربندی ناقص"}</dd></div>
            <div><dt>شمارهٔ تأییدشدهٔ مدیر</dt><dd>{result.hasVerifiedAdminPhone ? "تنظیم شده" : "تنظیم نشده"}</dd></div>
          </dl>
        </section>

        <form id="notification-policy-form" onSubmit={event => { event.preventDefault(); void act(save); }}>
          <section className="panel" aria-labelledby="notification-channels-heading">
            <div className="panel-title"><h2 id="notification-channels-heading">تنظیمات کانال‌ها</h2></div>
            <div className="notification-checks">
              {toggles.slice(0, 2).map(([key, label]) => (
                <label key={key} className="check-field"><input type="checkbox" checked={policy[key]} onChange={event => setPolicy({ ...policy, [key]: event.target.checked })} />{label}</label>
              ))}
            </div>
            <label className="field">شمارهٔ تأییدشدهٔ مدیر مسئول
              <input type="password" inputMode="tel" autoComplete="off" dir="ltr" value={policy.adminPhone ?? ""} onChange={event => setPolicy({ ...policy, adminPhone: event.target.value || null })} />
            </label>
          </section>
        </form>

        <section className="panel" aria-labelledby="notification-templates-heading">
          <div className="panel-title"><h2 id="notification-templates-heading">الگوهای پیامکی</h2></div>
          <details>
            <summary>وضعیت الگوهای پیامک</summary>
            <ul>{Object.entries(templateNames).map(([key, label]) => (
              <li key={key}>{label} · {result.smsTemplates?.[key] ? "شناسه تنظیم شده" : "شناسه تنظیم نشده"}</li>
            ))}</ul>
          </details>
        </section>

        <section className="panel" aria-labelledby="notification-policy-heading">
          <div className="panel-title"><h2 id="notification-policy-heading">سیاست ارسال اعلان</h2></div>
          <div className="notification-checks">
            {toggles.slice(2).map(([key, label]) => (
              <label key={key} className="check-field"><input type="checkbox" form="notification-policy-form" checked={policy[key]} onChange={event => setPolicy({ ...policy, [key]: event.target.checked })} />{label}</label>
            ))}
          </div>
          <div className="form-grid">
            {limits.map(([key, label, min, max]) => (
              <label className="field" key={key}>{label}<input type="number" form="notification-policy-form" min={min} max={max} required value={policy[key]}
                onChange={event => setPolicy({ ...policy, [key]: Number(event.target.value) })} /></label>
            ))}
          </div>
          <fieldset>
            <legend>رویدادهای مشمول پیامک</legend>
            <div className="notification-checks">
              {Object.entries(smsEvents).map(([code, label]) => (
                <label key={code} className="check-field"><input type="checkbox" form="notification-policy-form" checked={policy.smsEvents.includes(code)} onChange={event =>
                  setPolicy({ ...policy, smsEvents: event.target.checked ? [...policy.smsEvents, code] : policy.smsEvents.filter(value => value !== code) })} />{label}</label>
              ))}
            </div>
          </fieldset>
          <button type="submit" form="notification-policy-form" className="button" disabled={busy}>ذخیرهٔ سیاست اعلان</button>
        </section>

        <NotificationDevices admin />

        <section className="panel" aria-labelledby="notification-sms-test-heading">
          <div className="panel-title"><h2 id="notification-sms-test-heading">ارسال آزمایشی ملی‌پیامک</h2></div>
          <p>مقصد آزمون شمارهٔ تأییدشدهٔ مدیر است.</p>
          {!smsTestAvailable && <p className="notice">مجوز آزمون، پیکربندی ملی‌پیامک و شمارهٔ تأییدشده را بررسی کنید.</p>}
          {smsTestAvailable && (!result.policy.smsEnabled || !result.policy.adminPhone) && <p className="notice">سیاست پیامک و شمارهٔ آزمایشی تأییدشده را ذخیره کنید.</p>}
          {smsTestAvailable && <>
            <label className="field" htmlFor="notification-test-order">
              <span id="notification-test-order-label">سفارش آزمایشی</span>
              <select id="notification-test-order" aria-labelledby="notification-test-order-label" value={selectedId}
                disabled={!testOrders?.length || smsTest.blocked || orderError} onChange={event => setSelectedId(event.target.value)}>
                <option value="">انتخاب کد پیگیری سفارش</option>
                {testOrders?.map(order => <option key={order.id} value={order.id}>{order.code}</option>)}
              </select>
            </label>
            {orderError ? <p className="error-message" role="alert">خواندن سفارش‌های آزمایشی انجام نشد. <button className="text-link" type="button" onClick={() => setOrderLoad(value => value + 1)}>تلاش دوباره</button></p>
              : !testOrders ? <p role="status">در حال دریافت سفارش‌های آزمایشی…</p>
                : !testOrders.length ? <p className="notice">سفارش دارای عنوان آزمایشی در این دیتابیس پیدا نشد.</p> : null}
            {selectedOrder && <p>کد پیگیری <bdi>{selectedOrder.code}</bdi></p>}
          </>}
          <button type="button" className="button" aria-describedby="notification-sms-test-feedback"
            disabled={busy || smsTest.blocked || !smsTestAvailable || !result.policy.smsEnabled || !result.policy.adminPhone || !selectedOrder || orderError}
            onClick={() => selectedOrder && void smsTest.send({ orderId: selectedOrder.id })}>ارسال پیامک آزمایشی</button>
          <NotificationTestFeedback id="notification-sms-test-feedback" test={smsTest} />
          <p className="notification-last-test">آخرین تلاش ارسال {lastSmsTestAt ? notificationTime(lastSmsTestAt) : "ثبت نشده"}</p>
        </section>

        <section className="panel" aria-labelledby="notification-report-heading">
          <div className="panel-title">
            <h2 id="notification-report-heading">ارسال‌های امروز و ۳۰ روز گذشته</h2>
            <button type="button" className="button button-outline" disabled={busy} onClick={() => void act(reload)}>بازخوانی وضعیت و گزارش</button>
          </div>
          <p>روز گزارش از نیمه‌شب UTC شروع می‌شود.</p>
        <ul>{["push", "sms"].map(channel => {
          const attempts = (rows: DeliveryRow[]) => rows.filter(row => row.channel === channel)
            .reduce((sum, row) => sum + row.attempted, 0).toLocaleString("fa-IR");
          return <li key={channel}>{channel === "push" ? "پوش" : "پیامک"} · امروز {attempts(result.reportToday ?? [])} · ۳۰ روز {attempts(result.report)}</li>;
        })}</ul>
        <p>برآورد اعتبار از تعداد ارسال‌های پذیرفته‌شده و نرخ تنظیم‌شدهٔ هر ارسال به دست می‌آید. مبلغ قطعی در پنل سرویس ثبت می‌شود.</p>
        {result.report.length === 0 ? <p>ارسالی ثبت نشده است.</p> : (
          <div className="table-wrap"><table>
            <thead><tr>{["کانال", "وضعیت", "تعداد", "تلاش ارسال", "پذیرش سرویس", "تحویل تأییدشده", "خوانده", "اعتبار تقریبی", "کد خطا"].map(label => <th key={label}>{label}</th>)}</tr></thead>
            <tbody>{result.report.map(row => (
              <tr key={row.channel + row.state + row.errorCode}>
                <td>{row.channel === "push" ? "پوش" : "پیامک"}</td><td>{states[row.state]}</td>
                {[row.count, row.attempted, row.accepted, row.delivered, row.read].map((n, i) => <td key={i}>{n.toLocaleString("fa-IR")}</td>)}
                <td>{row.estimatedCredits?.toLocaleString("fa-IR") ?? "نامشخص"}</td><td>{row.errorCode ? deliveryErrors[row.errorCode] ?? row.errorCode : "—"}</td>
              </tr>
            ))}</tbody>
          </table></div>
        )}
        </section>
      </>}
      {!result && <button type="button" className="button button-outline" disabled={busy} onClick={() => void act(reload)}>بازخوانی وضعیت و گزارش</button>}
    </section>
  );
}
