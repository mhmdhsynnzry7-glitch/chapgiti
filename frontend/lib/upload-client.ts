import { sessionFetch } from "./session-client";
import { ApiError, responseData } from "./api-error";

function confirmLeaving(event: BeforeUnloadEvent) { event.preventDefault(); event.returnValue = ""; }
let transfers = 0;

export async function uploadFileRequest(url: string, body: File | FormData, progress: (value: number | null) => void, headers?: Record<string, string>) {
  async function send() {
    progress(null);
    return new Promise<Response>((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open("POST", url);
      for (const [key, value] of Object.entries(headers ?? {})) xhr.setRequestHeader(key, value);
      xhr.upload.onprogress = event => {
        if (event.lengthComputable && event.total > 0) progress(Math.floor(event.loaded * 100 / event.total));
      };
      xhr.onerror = xhr.onabort = () => reject(new Error("ارتباط هنگام بارگذاری فایل قطع شد. لطفاً دوباره تلاش کنید."));
      xhr.onload = () => resolve(new Response(xhr.status === 204 ? null : xhr.responseText, {status: xhr.status,
        headers: {"Content-Type": xhr.getResponseHeader("Content-Type") ?? "text/plain"}}));
      xhr.send(body);
    });
  }
  if (++transfers === 1) window.addEventListener("beforeunload",confirmLeaving);
  try {
    let response: Response;
    try { response = await sessionFetch(url, {method: "POST"}, send); }
    catch { throw new Error("ارتباط هنگام بارگذاری فایل قطع شد. لطفاً دوباره تلاش کنید."); }
    if (!response.ok && !response.headers.get("Content-Type")?.includes("json")) {
      if (response.status === 404 && /\b404\.13\b/.test(await response.clone().text())) {
        throw new ApiError(413, "UPLOAD_PROXY_LIMIT", "حجم درخواست از سقف بارگذاری عبور کرده است. فایل‌ها را کوچک‌تر کنید یا در چند ارسال مجاز بفرستید.");
      }
      if ([408, 502, 504].includes(response.status)) {
        throw new ApiError(response.status, "UPLOAD_INTERRUPTED", "ارتباط هنگام بارگذاری فایل قطع شد. لطفاً دوباره تلاش کنید.");
      }
    }
    return await responseData(response);
  } finally { if (--transfers === 0) window.removeEventListener("beforeunload",confirmLeaving); }
}
