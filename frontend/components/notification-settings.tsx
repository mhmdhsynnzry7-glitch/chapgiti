"use client";

import { useCallback, useEffect, useState } from "react";
import { api } from "@/lib/api-client";
import NotificationDevices from "./notification-devices";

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
  "quote.declined": "انصراف مشتری",
  "order.terms_accepted": "تأیید شرایط نهایی توسط مشتری",
  "order.terms_amendment": "درخواست اصلاح شرایط نهایی توسط مشتری",
  "order.ready": "آمادهٔ تحویل",
  "order.rejected": "رد درخواست چاپ",
};
const states: Record<string, string> = {
  pending: "در صف", sending: "در حال ارسال", retry: "در انتظار تلاش مجدد",
  accepted: "پذیرفته‌شده", delivered: "تحویل‌شده", failed: "ناموفق", unknown: "نتیجه نامعلوم", cancelled: "لغوشده",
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
  accepted: number; delivered: number; read: number; estimatedCredits: number | null;
};
type Settings = {
  policy: Policy; simulated: boolean; pushAvailable: boolean; smsAvailable: boolean;
  hasVerifiedAdminPhone: boolean; smsTestAvailable: boolean; report: DeliveryRow[];
};

export default function NotificationSettings() {
  const path = "admin/notifications/settings";
  const [result, setResult] = useState<Settings>();
  const [policy, setPolicy] = useState<Policy>();
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const apply = useCallback((value: Settings) => { setResult(value); setPolicy(value.policy); }, []);
  const reload = async () => apply(await api<Settings>(path));

  useEffect(() => {
    let active = true;
    api<Settings>(path).then(value => { if (active) apply(value); })
      .catch(() => { if (active) setMessage("اطلاعات مدیریت اعلان دریافت نشد."); });
    return () => { active = false; };
  }, [apply]);

  async function act(operation: () => Promise<void>) {
    if (busy) return;
    setBusy(true);
    try { await operation(); }
    catch (error) { setMessage(error instanceof Error ? error.message : "عملیات انجام نشد."); }
    finally { setBusy(false); }
  }

  async function save() {
    await api(path, { method: "PUT", body: JSON.stringify(policy) });
    await reload();
    setMessage("سیاست اعلان‌ها ذخیره شد.");
  }

  async function testSms() {
    await api("admin/notifications/test", { method: "POST", body: JSON.stringify({ channel: "sms" }) });
    setMessage("آزمون شمارهٔ تأییدشده در صف ثبت شد.");
  }

  return (
    <section className="portal-card" aria-label="سیاست و گزارش اعلان‌ها">
      <p role="status">{message}</p>
      {result && policy && <>
        <p>{result.simulated ? "محیط شبیه‌سازی‌شده" : "وضعیت پیکربندی سرور"} · پوشفا {result.pushAvailable ? "آماده" : "غیرفعال"} · ملی‌پیامک {result.smsAvailable ? "آماده" : "غیرفعال"}</p>
        <form className="form-grid" onSubmit={event => { event.preventDefault(); void act(save); }}>
          {toggles.map(([key, label]) => (
            <label key={key}><input type="checkbox" checked={policy[key]} onChange={event => setPolicy({ ...policy, [key]: event.target.checked })} /> {label}</label>
          ))}
          {limits.map(([key, label, min, max]) => (
            <label key={key}>{label}<input type="number" min={min} max={max} required value={policy[key]}
              onChange={event => setPolicy({ ...policy, [key]: Number(event.target.value) })} /></label>
          ))}
          <label>شمارهٔ تأییدشدهٔ مدیر مسئول
            <input type="tel" dir="ltr" value={policy.adminPhone ?? ""} onChange={event => setPolicy({ ...policy, adminPhone: event.target.value || null })} />
          </label>
          {!result.hasVerifiedAdminPhone && <p>شمارهٔ تأییدشده هنوز در پیکربندی خصوصی سرور ثبت نشده است.</p>}
          <fieldset>
            <legend>رویدادهای مشمول پیامک</legend>
            {Object.entries(smsEvents).map(([code, label]) => (
              <label key={code}><input type="checkbox" checked={policy.smsEvents.includes(code)} onChange={event =>
                setPolicy({ ...policy, smsEvents: event.target.checked ? [...policy.smsEvents, code] : policy.smsEvents.filter(value => value !== code) })} /> {label}</label>
            ))}
          </fieldset>
          <button className="btn btn-primary" disabled={busy}>ذخیرهٔ سیاست اعلان</button>
        </form>
        <NotificationDevices admin />
        {result.smsAvailable && result.hasVerifiedAdminPhone && !result.smsTestAvailable && <p>برای آزمون پیامک، کد پیگیری سفارش آزمایشی را در پیکربندی خصوصی ثبت کنید.</p>}
        <button type="button" className="btn btn-outline" disabled={busy || !result.smsTestAvailable || !result.policy.smsEnabled || !result.policy.adminPhone} onClick={() => void act(testSms)}>
          آزمون پیامک مدیر
        </button>
        <h2>گزارش ۳۰ روز گذشته</h2>
        <p>برآورد اعتبار از تعداد ارسال‌های پذیرفته‌شده و نرخ تنظیم‌شدهٔ هر ارسال به دست می‌آید. مبلغ قطعی در پنل سرویس ثبت می‌شود.</p>
        {result.report.length === 0 ? <p>ارسالی ثبت نشده است.</p> : (
          <div className="table-scroll"><table>
            <thead><tr>{["کانال", "وضعیت", "تعداد", "پذیرفته", "تحویل", "خوانده", "اعتبار تقریبی", "کد خطا"].map(label => <th key={label}>{label}</th>)}</tr></thead>
            <tbody>{result.report.map(row => (
              <tr key={row.channel + row.state + row.errorCode}>
                <td>{row.channel === "push" ? "پوش" : "پیامک"}</td><td>{states[row.state]}</td>
                {[row.count, row.accepted, row.delivered, row.read].map((n, i) => <td key={i}>{n.toLocaleString("fa-IR")}</td>)}
                <td>{row.estimatedCredits?.toLocaleString("fa-IR") ?? "نامشخص"}</td><td>{row.errorCode || "—"}</td>
              </tr>
            ))}</tbody>
          </table></div>
        )}
      </>}
      <button type="button" className="text-link" disabled={busy} onClick={() => void act(reload)}>بازخوانی وضعیت و گزارش</button>
    </section>
  );
}
