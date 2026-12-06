"use client";

import { useCallback, useEffect, useState } from "react";
import Image from "next/image";
import { api } from "@/lib/api-client";
import { consentToPush, preparePushfa } from "@/lib/pushfa";

type Device = { id: string; createdAt: string; active: boolean; current: boolean };
type Preferences = { devices: Device[]; available: boolean; simulated: boolean; testAllowed?: boolean; publicKey: string | null };
type DeviceProof = { id: string; value: string };

export default function NotificationDevices({ admin = false }: { admin?: boolean }) {
  const root = (admin ? "admin" : "customer") + "/notifications/devices";
  const [open, setOpen] = useState(false);
  const [data, setData] = useState<Preferences>();
  const [sdkReady, setSdkReady] = useState(false);
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const [proof, setProof] = useState<DeviceProof | null>(null);
  const reload = useCallback(async () => setData(await api<Preferences>(root)), [root]);

  useEffect(() => {
    const fragment = new URLSearchParams(location.hash.slice(1));
    const id = fragment.get("device");
    const value = fragment.get("proof");
    if (!id || !value) return;
    history.replaceState(null, "", location.pathname + location.search);
    queueMicrotask(() => { setProof({ id, value }); setOpen(true); });
  }, []);

  useEffect(() => {
    if (!open) return;
    let active = true;
    api<Preferences>(root).then(value => { if (active) setData(value); })
      .catch(() => { if (active) setMessage("وضعیت دستگاه‌ها دریافت نشد."); });
    return () => { active = false; };
  }, [open, root]);

  async function act(operation: () => Promise<void>) {
    if (busy) return;
    setBusy(true);
    setMessage("");
    try { await operation(); }
    catch (error) { setMessage(error instanceof Error ? error.message : "درخواست انجام نشد."); }
    finally { setBusy(false); }
  }

  const post = (path: string, body: unknown) =>
    api(path, { method: "POST", body: JSON.stringify(body) });

  async function enroll() {
    if (!data?.publicKey) return;
    if (!sdkReady) {
      await preparePushfa(data.publicKey);
      setSdkReady(true);
      return;
    }
    const subscriberId = await consentToPush();
    await post(root, { subscriberId });
    await reload();
    setMessage("برای اتصال حساب، اعلان تأیید را روی همین دستگاه باز کنید.");
  }

  async function confirm() {
    if (!proof) return;
    await post(root + "/" + encodeURIComponent(proof.id) + "/confirm", { proof: proof.value });
    setProof(null);
    await reload();
    setMessage("این دستگاه تأیید شد.");
  }

  async function revoke(id: string) {
    await api(root + "/" + id, { method: "DELETE" });
    await reload();
    setMessage("ارسال به این دستگاه قطع شد.");
  }

  async function test(id: string) {
    await post("admin/notifications/test", { channel: "push", deviceId: id });
    setMessage("آزمون پوش در صف ثبت شد.");
  }

  return (
    <section className="portal-card notification-device-settings" aria-label="دستگاه‌های اعلان">
      <button className="text-link" type="button" aria-expanded={open} onClick={() => setOpen(!open)}>
        فعال‌سازی اعلان روی گوشی و مرورگر
      </button>
      {open && <div className="form-grid">
        <p>در آیفون و آیپد، از منوی اشتراک‌گذاری Safari گزینهٔ «افزودن به صفحهٔ اصلی» را بزنید و سایت را از همان آیکن باز کنید.</p>
        {data && !data.available && <p>دریافت پوش برای این سایت فعلاً غیرفعال است.</p>}
        {data?.available && !data.simulated && data.publicKey && (
          <div className="form-grid">
            <Image src="/brand/chap-giti-symbol.png" width={40} height={40} alt="چاپ گیتی" />
            <p>می‌خواهید از وضعیت سفارش‌ها و پیام‌های جدید چاپ گیتی مطلع شوید؟</p>
            <div className="form-actions">
              <button className="btn btn-primary" type="button" disabled={busy} onClick={() => void act(enroll)}>
                {sdkReady ? "فعال‌سازی اعلان‌ها" : "آماده‌سازی این مرورگر"}
              </button>
              <button className="btn btn-outline" type="button" disabled={busy} onClick={() => setOpen(false)}>فعلاً نه</button>
            </div>
          </div>
        )}
        {data?.simulated && <p>حالت آزمایشی فعال است. این دستگاه پیام خارجی دریافت نمی‌کند.</p>}
        {proof && <button className="btn btn-primary" type="button" disabled={busy} onClick={() => void act(confirm)}>
          تأیید اتصال این دستگاه به حساب من
        </button>}
        {data?.devices.map(device => (
          <div className="quote-row" key={device.id}>
            <span>{device.current ? "این مرورگر" : "دستگاه دیگر"} · {device.active ? "فعال" : "در انتظار تأیید یا ورود مجدد"} · {new Date(device.createdAt).toLocaleDateString("fa-IR")}</span>
            <button type="button" className="text-link" disabled={busy} onClick={() => void act(() => revoke(device.id))}>قطع اتصال</button>
            {admin && data.testAllowed && device.active && <button type="button" className="text-link" disabled={busy} onClick={() => void act(() => test(device.id))}>آزمون پوش این دستگاه</button>}
          </div>
        ))}
        {data?.devices.length === 0 && <p>دستگاهی به این حساب متصل نیست.</p>}
        <p role="status">{message}</p>
      </div>}
    </section>
  );
}
