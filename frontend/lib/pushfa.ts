import { workerPublicKey } from "./pushfa-worker.mjs";

type PushfaSdk = {
  requestPermission(): Promise<string | null>;
  getSubscriberId(): string | null;
};
declare global {
  interface Window { Pushfa?: PushfaSdk; PushfaConfig?: { autoPrompt?: boolean }; }
}

let preparedKey: string | undefined;
let loading: Promise<PushfaSdk> | undefined;
let preparedSdk: PushfaSdk | undefined;

async function loadSdk(publicKey: string): Promise<PushfaSdk> {
  if (!window.isSecureContext || !("Notification" in window) || !("serviceWorker" in navigator))
    throw new Error("این مرورگر یا اتصال از اعلان وب پشتیبانی نمی‌کند.");

  const worker = await fetch("/pushfa-messaging-sw.js", { cache: "no-store", credentials: "omit", redirect: "error" });
  if (!worker.ok || !/javascript/i.test(worker.headers.get("content-type") ?? ""))
    throw new Error("فایل رسمی اعلان این سرویس هنوز روی سایت نصب نشده است.");
  if (!publicKey || workerPublicKey(await worker.text()) !== publicKey)
    throw new Error("فایل اعلان نصب‌شده با سرویس این سایت مطابقت ندارد.");

  window.PushfaConfig = { ...window.PushfaConfig, autoPrompt: false };
  const url = new URL("https://sdk.pushfa.com/notification-v2.js");
  url.searchParams.set("api_public_key", publicKey);
  url.searchParams.set("manual_prompt", "1");
  return new Promise<PushfaSdk>((resolve, reject) => {
    const script = document.createElement("script");
    function fail() {
      window.clearTimeout(timer);
      script.remove();
      reject(new Error("بارگیری سرویس اعلان انجام نشد."));
    }
    const timer = window.setTimeout(fail, 12000);
    script.type = "module";
    script.src = url.href;
    script.referrerPolicy = "no-referrer";
    script.onload = () => {
      const sdk = window.Pushfa;
      if (!sdk || typeof sdk.requestPermission !== "function" || typeof sdk.getSubscriberId !== "function") return fail();
      window.clearTimeout(timer);
      preparedSdk = sdk;
      resolve(sdk);
    };
    script.onerror = fail;
    document.head.append(script);
  });
}

export function preparePushfa(publicKey: string): Promise<PushfaSdk> {
  if (loading) {
    if (publicKey !== preparedKey) return Promise.reject(new Error("تنظیمات سرویس اعلان تغییر کرده است. صفحه را دوباره باز کنید."));
    return loading;
  }
  preparedKey = publicKey;
  loading = loadSdk(publicKey).catch(error => {
    preparedKey = undefined;
    loading = undefined;
    throw error;
  });
  return loading;
}

function readSubscriber(sdk: PushfaSdk): Promise<string | null> {
  const current = sdk.getSubscriberId();
  if (current) return Promise.resolve(current);
  return new Promise(resolve => {
    // The provider may persist the subscriber ID after completing the permission request.
    const finish = () => {
      const id = sdk.getSubscriberId();
      if (id) settle(id);
    };
    const settle = (id: string | null) => {
      window.removeEventListener("pushfaSubscriberId", finish);
      window.clearTimeout(timer);
      resolve(id);
    };
    const timer = window.setTimeout(() => settle(sdk.getSubscriberId()), 10000);
    window.addEventListener("pushfaSubscriberId", finish);
    finish();
  });
}

export async function consentToPush() {
  const sdk = preparedSdk;
  if (!sdk) throw new Error("ابتدا اتصال مرورگر را آماده کنید.");
  const token = await sdk.requestPermission();
  if (!token || Notification.permission !== "granted")
    throw new Error("اعلان فعال نشد. می‌توانید استفاده از سایت را ادامه دهید.");
  const id = await readSubscriber(sdk);
  if (!id) throw new Error("شناسهٔ دستگاه هنوز از سرویس اعلان دریافت نشده است. دوباره تلاش کنید.");
  return id;
}
