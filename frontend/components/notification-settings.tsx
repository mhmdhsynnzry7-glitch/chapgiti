"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { api } from "@/lib/api-client";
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
  SMS_NOT_CONFIGURED: "پیکربندی داخلی ملی‌پیامک ناقص است",
  SMS_TEST_ORDER_UNAVAILABLE: "سفارش آزمایشی در این دیتابیس پیدا نشد",
  NO_VERIFIED_DESTINATION: "گیرندهٔ تأییدشده در دسترس نبود",
  CHANNEL_DISABLED: "کانال پیش از ارسال غیرفعال شد",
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
type Settings = {
  policy: Policy; simulated: boolean; pushAvailable: boolean; smsAvailable: boolean;
  hasVerifiedAdminPhone: boolean; smsTestAvailable: boolean; smsTemplates: Record<string, boolean> | null;
  report: DeliveryRow[]; reportToday: DeliveryRow[];
};

export default function NotificationSettings() {
  const path = "admin/notifications/settings";
  const [result, setResult] = useState<Settings>();
  const [policy, setPolicy] = useState<Policy>();
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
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
        <section className="panel" aria-labelledby="notification-policy-heading">
          <div className="panel-title">
            <h2 id="notification-policy-heading">سیاست ارسال اعلان</h2>
            <small>{result.simulated ? "محیط شبیه‌سازی‌شده" : "پیکربندی سرور"} · پوشفا {result.pushAvailable ? "آماده" : "غیرفعال"} · ملی‌پیامک {result.smsAvailable ? "آماده" : "غیرفعال"}</small>
          </div>
          <form onSubmit={event => { event.preventDefault(); void act(save); }}>
            <div className="notification-checks">
              {toggles.map(([key, label]) => (
                <label key={key} className="check-field"><input type="checkbox" checked={policy[key]} onChange={event => setPolicy({ ...policy, [key]: event.target.checked })} />{label}</label>
              ))}
            </div>
            <div className="form-grid">
              {limits.map(([key, label, min, max]) => (
                <label className="field" key={key}>{label}<input type="number" min={min} max={max} required value={policy[key]}
                  onChange={event => setPolicy({ ...policy, [key]: Number(event.target.value) })} /></label>
              ))}
              <label className="field">شمارهٔ تأییدشدهٔ مدیر مسئول
                <input type="tel" dir="ltr" value={policy.adminPhone ?? ""} onChange={event => setPolicy({ ...policy, adminPhone: event.target.value || null })} />
              </label>
            </div>
            {!result.hasVerifiedAdminPhone && <p className="notice">شمارهٔ تأییدشده هنوز در پیکربندی خصوصی سرور ثبت نشده است.</p>}
            <fieldset>
              <legend>رویدادهای مشمول پیامک</legend>
              <div className="notification-checks">
                {Object.entries(smsEvents).map(([code, label]) => (
                  <label key={code} className="check-field"><input type="checkbox" checked={policy.smsEvents.includes(code)} onChange={event =>
                    setPolicy({ ...policy, smsEvents: event.target.checked ? [...policy.smsEvents, code] : policy.smsEvents.filter(value => value !== code) })} />{label}</label>
                ))}
              </div>
            </fieldset>
            <button type="submit" className="button" disabled={busy}>ذخیرهٔ سیاست اعلان</button>
          </form>
        </section>

        <NotificationDevices admin />

        <section className="panel" aria-labelledby="notification-sms-test-heading">
          <div className="panel-title"><h2 id="notification-sms-test-heading">آزمون ملی‌پیامک</h2></div>
          {result.smsAvailable && result.hasVerifiedAdminPhone && !result.smsTestAvailable && <p className="notice">برای آزمون پیامک، مجوز آزمون و کد پیگیری سفارش آزمایشی را بررسی کنید.</p>}
          {result.smsTestAvailable && (!result.policy.smsEnabled || !result.policy.adminPhone) && <p className="notice">سیاست پیامک و شمارهٔ آزمایشی تأییدشده را ذخیره کنید.</p>}
          <button type="button" className="button" aria-describedby="notification-sms-test-feedback"
            disabled={busy || smsTest.blocked || !result.smsTestAvailable || !result.policy.smsEnabled || !result.policy.adminPhone}
            onClick={() => void smsTest.send()}>آزمون پیامک مدیر</button>
          <NotificationTestFeedback id="notification-sms-test-feedback" test={smsTest} />
          <details>
            <summary>وضعیت الگوهای پیامک</summary>
            <ul>{Object.entries(templateNames).map(([key, label]) => (
              <li key={key}>{label} · {result.smsTemplates?.[key] ? "شناسه تنظیم شده" : "شناسه تنظیم نشده"}</li>
            ))}</ul>
          </details>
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
            <thead><tr>{["کانال", "وضعیت", "تعداد", "پذیرش سرویس", "تحویل تأییدشده", "خوانده", "اعتبار تقریبی", "کد خطا"].map(label => <th key={label}>{label}</th>)}</tr></thead>
            <tbody>{result.report.map(row => (
              <tr key={row.channel + row.state + row.errorCode}>
                <td>{row.channel === "push" ? "پوش" : "پیامک"}</td><td>{states[row.state]}</td>
                {[row.count, row.accepted, row.delivered, row.read].map((n, i) => <td key={i}>{n.toLocaleString("fa-IR")}</td>)}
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
