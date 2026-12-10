"use client";

import { useEffect, useRef, useState } from "react";
import { api } from "@/lib/api-client";
import { ApiError } from "@/lib/api-error";
import { createRequestId } from "@/lib/request-id";

type Channel = "push" | "sms";
type Status = { channel: Channel; state: string; errorCode: string | null; accepted: boolean; delivered: boolean; startedAt?: string | null; providerReceipt?: string | null };
type Feedback = { message: string; kind: "status" | "error" };
const endpoint = "admin/notifications/test";
const pending = (status: Status | undefined) => !status || ["pending", "sending", "retry"].includes(status.state);

function describe(status: Status): Feedback {
  if (status.errorCode === "INTERRUPTED_SEND") return { message: "پردازش ارسال در برنامه قطع شد. نتیجهٔ تحویل نامعلوم است.", kind: "error" };
  if (status.delivered) return { message: "تحویل به دستگاه تأیید شد.", kind: "status" };
  if (status.accepted && status.state !== "failed") return {
    message: status.channel === "sms"
      ? "ملی‌پیامک درخواست را پذیرفت. تحویل به گوشی هنوز تأیید نشده است."
      : "پوشفا درخواست را پذیرفت. تحویل به دستگاه هنوز تأیید نشده است.",
    kind: "status",
  };
  if (pending(status)) return { message: "آزمون در صف ارسال است.", kind: "status" };
  if (status.errorCode === "SMS_REJECTED") return { message: "ملی‌پیامک درخواست ارسال را رد کرد.", kind: "error" };
  if (status.errorCode === "SMS_CREDENTIALS_REFUSED") return { message: "ملی‌پیامک دسترسی این کلید یا حساب را نپذیرفت.", kind: "error" };
  if (status.errorCode === "SMS_PAYMENT_REQUIRED") return { message: "ملی‌پیامک وضعیت پرداخت را رد کرد. اعتبار حساب را در کنسول بررسی کنید.", kind: "error" };
  if (status.state === "unknown") return { message: "نتیجه ارسال از سرویس تأیید نشد.", kind: "error" };
  if (status.errorCode === "DAILY_LIMIT") return { message: "سقف روزانهٔ ارسال این کانال تکمیل شده است.", kind: "error" };
  if (status.errorCode === "SMS_TEST_ORDER_UNAVAILABLE") return { message: "ارسال متوقف شد. سفارش آزمایشی در این دیتابیس پیدا نشد.", kind: "error" };
  if (status.state === "failed" && status.channel === "push" && status.errorCode &&
      !["PUSH_NOT_CONFIGURED", "INVALID_TARGET"].includes(status.errorCode)) {
    return { message: "پوشفا درخواست را رد کرد (" + status.errorCode + ").", kind: "error" };
  }
  return { message: "ارسال در برنامه متوقف شد" + (status.errorCode ? " (" + status.errorCode + ")." : "."), kind: "error" };
}

export function useNotificationTest(channel: Channel) {
  const submitted = useRef(new Map<string, string>());
  const inFlight = useRef(false);
  const [busy, setBusy] = useState(false);
  const [cooldown, setCooldown] = useState({ until: 0, seconds: 0 });
  const [testId, setTestId] = useState<number>();
  const [status, setStatus] = useState<Status>();
  const [feedback, setFeedback] = useState<Feedback>();
  const [statusUnavailable, setStatusUnavailable] = useState(false);
  const [checkCount, setCheckCount] = useState(0);

  useEffect(() => {
    if (!cooldown.until) return;
    const update = () => {
      const seconds = Math.max(0, Math.ceil((cooldown.until - Date.now()) / 1000));
      setCooldown({ until: seconds ? cooldown.until : 0, seconds });
    };
    const timer = window.setInterval(update, 250);
    return () => window.clearInterval(timer);
  }, [cooldown.until]);

  useEffect(() => {
    if (!testId) return;
    let active = true;
    let timer: number | undefined;
    const end = Date.now() + 120_000;
    const check = async () => {
      try {
        const result = await api<Status>(endpoint + "/" + testId);
        if (!active) return;
        setStatus(result);
        setStatusUnavailable(false);
        if (Date.now() < end && (pending(result) || result.state === "accepted" && channel === "push")) {
          timer = window.setTimeout(check, 2000);
        }
      } catch {
        if (active) setStatusUnavailable(true);
      }
    };
    void check();
    return () => { active = false; window.clearTimeout(timer); };
  }, [channel, checkCount, testId]);

  const blocked = busy || cooldown.seconds > 0 || (testId !== undefined && pending(status));
  async function send({ deviceId, orderId }: { deviceId?: string; orderId?: string } = {}) {
    if (inFlight.current || blocked) return;
    inFlight.current = true;
    const key = deviceId ?? orderId ?? channel;
    const requestId = submitted.current.get(key) ?? createRequestId();
    submitted.current.set(key, requestId);
    setBusy(true);
    setTestId(undefined);
    setStatus(undefined);
    setFeedback(undefined);
    setStatusUnavailable(false);
    try {
      const result = await api<{ testId: number }>(endpoint, {
        method: "POST",
        body: JSON.stringify({ channel, deviceId, orderId, requestId }),
      });
      setTestId(result.testId);
      submitted.current.delete(key);
    } catch (error) {
      if (error instanceof ApiError && error.status === 429 && error.retryAfterSeconds) {
        setCooldown({ until: Date.now() + error.retryAfterSeconds * 1000, seconds: error.retryAfterSeconds });
      }
      setFeedback({ kind: "error", message: error instanceof ApiError ? error.message : "نتیجه ثبت آزمون مشخص نیست. دوباره تلاش کنید." });
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  return { send, blocked, busy, startedAt: status?.startedAt, providerReceipt: status?.providerReceipt, seconds: cooldown.seconds, feedback: feedback ?? (testId ? status ? describe(status) : { message: "آزمون در صف ارسال است.", kind: "status" } as const : undefined),
    statusUnavailable, refresh: testId ? () => setCheckCount(count => count + 1) : undefined };
}

export function NotificationTestFeedback({ test, id }: { test: ReturnType<typeof useNotificationTest>; id: string }) {
  const { busy, feedback, seconds, statusUnavailable, refresh, providerReceipt } = test;
  return <div id={id} className="notification-test-feedback">
    {busy && <p className="notice" role="status">در حال ثبت آزمون…</p>}
    {feedback && <p className={feedback.kind === "error" ? "error-message" : "notice"} role={feedback.kind === "error" ? "alert" : "status"}>{feedback.message}</p>}
    {seconds > 0 && <p className="notice" role="timer">زمان باقی‌مانده تا آزمون بعدی: {seconds.toLocaleString("fa-IR")} ثانیه</p>}
    {statusUnavailable && <p className="error-message" role="alert">خواندن وضعیت آزمون انجام نشد.</p>}
    {providerReceipt && <p>شناسهٔ رسید ملی‌پیامک <bdi>{providerReceipt}</bdi></p>}
    {refresh && <button className="button button-outline" type="button" onClick={refresh}>بازخوانی وضعیت این آزمون</button>}
  </div>;
}
