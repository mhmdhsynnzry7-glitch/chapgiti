import { workerPublicKey } from "./pushfa-worker.mjs";

// Both the OS notification link and the official worker's foreground message
// carry the same short-lived, session-bound enrollment proof.
export function enrollmentProof(link: unknown, origin: string, admin: boolean) {
  if (typeof link !== "string" || !URL.canParse(link, origin)) return null;
  const url = new URL(link, origin);
  if (url.origin !== origin || url.username || url.password || url.search ||
      url.pathname !== (admin ? "/admin/notification-settings" : "/account")) return null;
  const fragment = new URLSearchParams(url.hash.slice(1));
  const id = fragment.get("device"), value = fragment.get("proof");
  return id && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(id) &&
    value && value.length <= 3000 ? { id, value } : null;
}

export function matchesPushfaWorker(scriptUrl: string, origin: string, publicKey: string | null) {
  if (!publicKey || !URL.canParse(scriptUrl)) return false;
  const url = new URL(scriptUrl);
  return url.origin === origin && url.pathname === "/pushfa-messaging-sw.js" && !url.hash &&
    (!url.search || (Array.from(url.searchParams.keys()).length === 1 && url.searchParams.get("api_public_key") === publicKey));
}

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
      window.clearInterval(poll);
      resolve(id);
    };
    const timer = window.setTimeout(() => settle(sdk.getSubscriberId()), 10000);
    const poll = window.setInterval(finish, 250);
    window.addEventListener("pushfaSubscriberId", finish);
    finish();
  });
}

export async function consentToPush() {
  const sdk = preparedSdk;
  if (!sdk) throw new Error("ابتدا اتصال مرورگر را آماده کنید.");
  if (Notification.permission === "denied")
    throw new Error("مجوز اعلان مسدود است. در تنظیمات این سایت در مرورگر، اجازهٔ اعلان را فعال کنید.");
  // Call the SDK in the click handler's activation window, before any asynchronous browser checks.
  const token = await sdk.requestPermission();
  if (Notification.permission !== "granted")
    throw new Error("اعلان فعال نشد. اجازهٔ اعلان را در تنظیمات این سایت در مرورگر بررسی کنید.");
  if (!token) {
    const registrations = await navigator.serviceWorker.getRegistrations();
    const matching = registrations.filter(registration => registration.active &&
      matchesPushfaWorker(registration.active.scriptURL, location.origin, preparedKey ?? null));
    const subscriptions = await Promise.all(matching.map(registration => registration.pushManager.getSubscription()));
    if (!subscriptions.some(subscription => subscription &&
      (subscription.expirationTime == null || subscription.expirationTime > Date.now())))
      throw new Error("مجوز اعلان داده شده، اما اشتراک فعال این سرویس در مرورگر پیدا نشد. دوباره تلاش کنید.");
  }
  const id = await readSubscriber(sdk);
  if (!id) throw new Error("شناسهٔ دستگاه هنوز از سرویس اعلان دریافت نشده است. دوباره تلاش کنید.");
  return id;
}
