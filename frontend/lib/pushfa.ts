type PushfaSdk = {
  requestPermission(): Promise<string | null>;
  getSubscriberId(): string | null;
};
declare global {
  interface Window { Pushfa?: PushfaSdk; PushfaConfig?: { autoPrompt?: boolean }; }
}
let loading: Promise<PushfaSdk> | undefined;
export function preparePushfa(publicKey: string): Promise<PushfaSdk> {
  if (window.Pushfa) return Promise.resolve(window.Pushfa);
  if (loading) return loading;
  loading = (async () => {
    if (!window.isSecureContext || !("Notification" in window) || !("serviceWorker" in navigator))
      throw new Error("این مرورگر یا اتصال از اعلان وب پشتیبانی نمی‌کند.");
    const worker = await fetch("/pushfa-messaging-sw.js", { method:"HEAD", cache:"no-store", credentials:"omit" });
    if (!worker.ok || !/javascript/i.test(worker.headers.get("content-type") || ""))
      throw new Error("فایل رسمی اعلان این سرویس هنوز روی سایت نصب نشده است.");
    window.PushfaConfig = { ...window.PushfaConfig, autoPrompt:false };
    const source = new URL("https://sdk.pushfa.com/notification-v2.js");
    source.searchParams.set("api_public_key",publicKey);
    source.searchParams.set("manual_prompt","1");
    return new Promise<PushfaSdk>((resolve,reject) => {
      const script=document.createElement("script");
      const timer=window.setTimeout(failed,12000);
      function failed() {clearTimeout(timer);script.remove();reject(new Error("بارگیری سرویس اعلان انجام نشد."));}
      script.type="module";script.src=source.href;script.referrerPolicy="no-referrer";
      script.onload=()=>{clearTimeout(timer);if(window.Pushfa) resolve(window.Pushfa);else failed();};
      script.onerror=failed;document.head.append(script);
    });
  })().catch(error=>{loading=undefined;throw error;});
  return loading;
}
export async function consentToPush() {
  const sdk=window.Pushfa;
  if (!sdk) throw new Error("ابتدا اتصال مرورگر را آماده کنید.");
  const token=await sdk.requestPermission();
  const id=sdk.getSubscriberId();
  if (Notification.permission!=="granted" || !token || !id) throw new Error("اعلان فعال نشد. می‌توانید استفاده از سایت را ادامه دهید.");
  return id;
}
