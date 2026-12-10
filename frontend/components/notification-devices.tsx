"use client";

import { useCallback, useEffect, useState } from "react";
import Image from "next/image";
import { api } from "@/lib/api-client";
import { consentToPush, enrollmentProof, matchesPushfaWorker, preparePushfa } from "@/lib/pushfa";
import { NotificationTestFeedback, useNotificationTest } from "./notification-test";

type Device = { id: string; createdAt: string; active: boolean; current: boolean };
type Preferences = { devices: Device[]; ownerApprovalRequired?: boolean; pendingApprovals?: Pick<Device, "id" | "createdAt">[]; available: boolean; simulated: boolean; testAllowed?: boolean; publicKey: string | null };
type DeviceProof = { id: string; value: string };

export default function NotificationDevices({ admin = false }: { admin?: boolean }) {
  const root = (admin ? "admin" : "customer") + "/notifications/devices";
  const [open, setOpen] = useState(false);
  const [data, setData] = useState<Preferences>();
  const [sdkState, setSdkState] = useState<"loading" | "ready" | "error">("loading");
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const pushTest = useNotificationTest("push");
  const primary = admin ? "button" : "btn btn-primary";
  const secondary = admin ? "button button-outline" : "btn btn-outline";
  const [busy, setBusy] = useState(false);
  const [proof, setProof] = useState<DeviceProof | null>(null);
  const reload = useCallback(async () => setData(await api<Preferences>(root)), [root]);

  useEffect(() => {
    let active = true;
    function present(link: unknown) {
      const received = enrollmentProof(link, location.origin, admin);
      if (!received || !active) return false;
      setProof(received);
      setOpen(true);
      return true;
    }
    function fromLocation() {
      if (present(location.origin + location.pathname + location.hash))
        history.replaceState(history.state, "", location.pathname + location.search);
    }
    async function fromWorker(event: MessageEvent) {
      const worker = event.source;
      if (!event.isTrusted || event.data?.type !== "pushfaMessage" || !(worker instanceof ServiceWorker) ||
          !enrollmentProof(event.data.url, location.origin, admin)) return;
      // The SDK installs the same-origin script under a dedicated push scope.
      const registrations = await navigator.serviceWorker.getRegistrations().catch(() => []);
      if (!registrations.some(registration => registration.active === worker)) return;
      const prefs = await api<Preferences>(root).catch(() => null);
      if (prefs?.available && matchesPushfaWorker(worker.scriptURL, location.origin, prefs.publicKey)) present(event.data.url);
    }
    queueMicrotask(fromLocation);
    window.addEventListener("hashchange", fromLocation);
    navigator.serviceWorker?.addEventListener("message", fromWorker);
    return () => {
      active = false;
      window.removeEventListener("hashchange", fromLocation);
      navigator.serviceWorker?.removeEventListener("message", fromWorker);
    };
  }, [admin, root]);

  useEffect(() => {
    if (!open) return;
    let active = true;
    api<Preferences>(root).then(async value => {
      if (!active) return;
      setData(value);
      if (value.available && !value.simulated && value.publicKey) {
        setSdkState("loading");
        try {
          await preparePushfa(value.publicKey);
          if (active) setSdkState("ready");
        } catch (error) {
          if (active) { setSdkState("error"); setError(error instanceof Error ? error.message : "آماده‌سازی مرورگر انجام نشد."); }
        }
      }
    })
      .catch(() => { if (active) setError("وضعیت دستگاه‌ها دریافت نشد."); });
    return () => { active = false; };
  }, [open, root]);

  async function act(operation: () => Promise<void>) {
    if (busy) return;
    setBusy(true);
    setMessage("");
    setError("");
    try { await operation(); }
    catch (cause) { setError(cause instanceof Error ? cause.message : "درخواست انجام نشد."); }
    finally { setBusy(false); }
  }

  const post = (path: string, body: unknown) =>
    api(path, { method: "POST", body: JSON.stringify(body) });

  async function enroll() {
    if (!data?.publicKey) return;
    if (sdkState === "error") {
      await preparePushfa(data.publicKey);
      setSdkState("ready");
      return;
    }
    const subscriberId = await consentToPush();
    await post(root, { subscriberId });
    await reload();
    if (data.ownerApprovalRequired) { setMessage("درخواست ثبت شد. مدیر کد درخواست این مرورگر را تأیید می‌کند. این صفحه را باز نگه دارید. پس از دریافت پوش، دکمهٔ تأیید اینجا ظاهر می‌شود. می‌توانید اعلان دستگاه را هم باز کنید."); return; }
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

  return (
    <section className={(admin ? "panel" : "portal-card") + " notification-device-settings"} aria-label="دستگاه‌های اعلان">
      {admin && <div className="panel-title"><h2>مدیریت دستگاه‌ها</h2></div>}
      <button className={admin ? secondary : "text-link"} type="button" aria-expanded={open} onClick={() => setOpen(!open)}>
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
              <button className={primary} type="button" disabled={busy || sdkState === "loading"} onClick={() => void act(enroll)}>
                {sdkState === "error" ? "تلاش مجدد برای اتصال" : "فعال‌سازی اعلان‌ها"}
              </button>
              <button className={secondary} type="button" disabled={busy} onClick={() => setOpen(false)}>فعلاً نه</button>
            </div>
          </div>
        )}
        {data?.simulated && <p>حالت آزمایشی فعال است. این دستگاه پیام خارجی دریافت نمی‌کند.</p>}
        {proof && <button className={primary} type="button" disabled={busy} onClick={() => void act(confirm)}>
          تأیید اتصال این دستگاه به حساب من
        </button>}
        {data?.devices.map(device => (
          <div className="quote-row" key={device.id}>
            <span>{device.current ? "این مرورگر" : "دستگاه دیگر"} · {device.active ? "فعال" : "در انتظار تأیید یا ورود مجدد"} · {new Date(device.createdAt).toLocaleDateString("fa-IR")}</span>
            {data.ownerApprovalRequired && device.current && !device.active && <span>کد درخواست این مرورگر <bdi>{device.id.slice(0, 12)}</bdi></span>}
            <button type="button" className="text-link" disabled={busy} onClick={() => void act(() => revoke(device.id))}>قطع اتصال</button>
            {admin && data.testAllowed && device.active && <button type="button" className={secondary} aria-describedby="notification-push-test-feedback"
              disabled={busy || pushTest.blocked} onClick={() => void pushTest.send({ deviceId: device.id })}>آزمون پوش این دستگاه</button>}
          </div>
        ))}
        {admin && data?.ownerApprovalRequired && <div className="form-grid">
          <h3>تأیید دستگاه آزمایشی</h3>
          <p>کد درخواست را با کدی که در مرورگر آزمایشی می‌بینید تطبیق دهید.</p>
          <button type="button" className="text-link" disabled={busy} onClick={() => void act(reload)}>تازه‌سازی درخواست‌ها</button>
          {data.pendingApprovals?.map(candidate => <div className="quote-row" key={candidate.id}>
            <bdi>{candidate.id.slice(0, 12)}</bdi>
            <button type="button" className={secondary} disabled={busy} onClick={() => void act(async () => {
              await post(root + "/" + candidate.id + "/approve", {});
              await reload();
              setMessage("درخواست تأیید شد. اعلان اتصال را روی دستگاه آزمایشی باز کنید.");
            })}>تأیید این درخواست</button>
          </div>)}
        </div>}
        {data?.devices.length === 0 && <p>دستگاهی به این حساب متصل نیست.</p>}
        {admin && <NotificationTestFeedback id="notification-push-test-feedback" test={pushTest} />}
        {message && <p className={admin ? "notice" : undefined} role="status">{message}</p>}
        {error && <p className="error-message" role="alert">{error}</p>}
      </div>}
    </section>
  );
}
