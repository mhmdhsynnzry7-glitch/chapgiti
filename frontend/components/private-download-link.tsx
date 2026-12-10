"use client";
import { useRef, useState, type ComponentPropsWithoutRef, type MouseEvent } from "react";
import { sessionFetch } from "@/lib/session-client";

type DownloadProps = Omit<ComponentPropsWithoutRef<"a">, "href" | "onClick"> & {href: string};

export default function PrivateDownloadLink({href, children, ...props}: DownloadProps) {
  const checking = useRef(false);
  const [error, setError] = useState("");
  async function download(event: MouseEvent<HTMLAnchorElement>) {
    if (event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
    event.preventDefault();
    if (checking.current) return;
    checking.current = true;
    setError("");
    try {
      // Verify access and disk availability without buffering a private file in the browser.
      const response = await sessionFetch(href, {method: "HEAD", cache: "no-store"});
      if (!response.ok || !response.headers.get("content-disposition")?.startsWith("attachment")) {
        setError(response.status === 401 ? "برای دانلود دوباره وارد حساب شوید." :
          response.status === 403 ? "دسترسی به این فایل مجاز نیست." :
          "فایل موردنظر در حال حاضر در دسترس نیست. لطفاً با پشتیبانی تماس بگیرید.");
        return;
      }
      const link = document.createElement("a");
      link.href = href;
      link.download = "";
      document.body.append(link);
      try { link.click(); } finally { link.remove(); }
    } catch { setError("ارتباط هنگام دریافت فایل قطع شد. لطفاً دوباره تلاش کنید."); }
    finally { checking.current = false; }
  }
  return <><a {...props} href={href} download onClick={download}>{children}</a>
    {error && <span role="alert" className="error-message">{error}</span>}</>;
}
