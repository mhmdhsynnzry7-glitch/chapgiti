"use client";
import {displayDigits,normalizeDigits} from "@/lib/persian-digits";
import { useHydrated } from "@/hooks/use-hydrated";
import { formatToman } from "@/lib/money";
import { useApiResource } from "@/hooks/use-api-resource";
import { uploadFileRequest } from "@/lib/upload-client";
import { UploadProgress } from "./upload-progress";
import FilePicker, {validateSelection} from "./ticket-attachments";
import type { ServiceFilePolicy } from "@/lib/order-requirements";
import Link from "next/link";
import { useState, useEffect, useRef, type FormEvent } from "react";
import {
  ArrowUpLeft,
  FileCheck,
  CheckCircle2,
  Search,
  Copy,
} from "lucide-react";
import { defaultSpec, type PrintSpec } from "@/lib/pricing";
import OrderTrackingDetails from "./order-tracking-details";
import { createRequestId } from "@/lib/request-id";
import { orderServices } from "@/lib/order-requirements";
import CatalogSelect from "./catalog-select";
import BookSpecFields from "./book-spec-fields";
import { detailsFromSpec, withBookDetails } from "@/lib/book-pricing";
export { api } from "@/lib/api-client";
import { api } from "@/lib/api-client";
import type { CustomerProfile } from "@/lib/customer";
import type { OrderReceipt, TrackingResult } from "@/lib/api-contracts";
import EstimateSummary, { type Calculation } from "./estimate-summary";
import { ApiError } from "@/lib/api-error";
import { readRequestSpec, storeRequestSpec, clearRequestSpec } from "@/lib/request-draft";

import { usePrintCatalog, CatalogStatus } from "./print-catalog-provider";
import { catalogInitialSpec, attachCatalogIds } from "@/lib/print-catalog";
import { validatePrintSpec } from "@/lib/print-spec";
export function PrintFields({
  spec,
  setSpec,
  service,
}: {
  spec: PrintSpec;
  setSpec: (spec: PrintSpec) => void;
  service?: string;
}) {
  return <BookSpecFields spec={spec} onChange={setSpec} order service={service} />;
}
function QuotePanel({ spec, service }: { spec: PrintSpec; service: string }) {
  const catalog = usePrintCatalog();
  const [quoted, setQuoted] = useState<{ key: string; result?: Calculation; error?: string }>();
  const [retry, setRetry] = useState(0);
  const key = JSON.stringify(spec);
  useEffect(() => {
    const abort = new AbortController();
    const timer = window.setTimeout(async () => {
      try {
        if (!catalog.options || catalog.error) return;
        const payload = attachCatalogIds(validatePrintSpec(JSON.parse(key), catalog.options), catalog.items);
        const result = await api<Calculation>("quote", {method:"POST", body:JSON.stringify(payload), signal:abort.signal});
        if (!abort.signal.aborted) setQuoted({key, result});
      } catch (cause) {
        if (abort.signal.aborted) return;
        const manual = service === "booklet-printing" && cause instanceof ApiError &&
          ["CUT_TARIFF_NOT_CONFIGURED","CUT_TARIFF_APPROVAL_REQUIRED","FINISHING_TARIFF_NOT_CONFIGURED"].includes(cause.code);
        setQuoted({key, error:manual ? "تعرفهٔ تأییدشده برای این مشخصات موجود نیست. درخواست جزوه ثبت می‌شود و چاپخانه قیمت را اعلام می‌کند." :
          cause instanceof Error ? cause.message : "دریافت برآورد انجام نشد."});
      }
    }, 500);
    return () => { clearTimeout(timer); abort.abort(); };
  }, [catalog.options, catalog.error, catalog.items, key, service, retry]);
  const current = quoted?.key === key ? quoted : undefined;
  return <aside className="panel quote-panel calculation-result" aria-live="polite">
    <div className="result-heading"><div><h2>برآورد سفارش شما</h2><span>مبالغ به تومان</span></div></div>
    {current?.result ? <EstimateSummary result={current.result} cut={catalog.options?.bookSizes[spec.size]?.label} quantity={spec.quantity} booklet={service === "booklet-printing"}/> :
      current?.error ? <p role="status">{current.error} <button className="button button-outline button-sm" type="button" onClick={() => setRetry(value => value + 1)}>تلاش دوباره</button></p> :
      <p role="status">در حال بررسی مشخصات برای برآورد…</p>}
    <p className="estimate-note">قیمت نهایی پس از بررسی فایل و تأیید مشخصات اعلام می‌شود. طراحی، خدمات نشر و ارسال جداگانه محاسبه می‌شوند.</p>
  </aside>;
}
export function OrderForm(props: Parameters<typeof OrderFormFields>[0]) {
  const hydrated = useHydrated();
  const catalog = usePrintCatalog();
  if (!hydrated)
    return <p role="status">در حال بازیابی مشخصات محاسبه‌شده…</p>;
  if (!catalog.options) return <CatalogStatus />;
  let saved:PrintSpec | null = null;
  if (props.restoreDraft || (!props.initialSpec && Object.keys(props.initialOverrides ?? {}).length === 0)) {
    try { saved=readRequestSpec(sessionStorage); } catch { /* Storage may be disabled by the browser. */ }
  }
  return (
    <>
      {props.restoreDraft && !saved && (
        <p className="notice">
          مشخصات موقت در دسترس نیست؛ پیش از ارسال، مشخصات زیر را بررسی کنید.
        </p>
      )}
      <OrderFormFields
        {...props}
        initialSpec={catalogInitialSpec(
          catalog.items,
          catalog.options,
          saved ?? props.initialSpec ?? props.initialOverrides,
        )}
      />
    </>
  );
}
function OrderFormFields({
  initialSpec = defaultSpec, initialService = "book-printing",
}: {
  initialService?: string;
  initialSpec?: PrintSpec;
  initialOverrides?: Partial<PrintSpec>;
  restoreDraft?: boolean;
}) {
  const catalog = usePrintCatalog(),
    options = catalog.options!;
  const requestKey = useRef<string | null>(null);
  const [spec, setSpec] = useState<PrintSpec>(() =>
    withBookDetails(
      initialSpec,
      detailsFromSpec(initialSpec, options),
      options,
    ),
  );
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");
  const [result, setResult] = useState<OrderReceipt | null>(null);
  const [files, setFiles] = useState<File[]>([]);
  const [uploaded, setUploaded] = useState<string[]>([]);
  const [progress,setProgress] = useState<number | null>(null);
  const [copied, setCopied] = useState(false);
  const [delivery,setDelivery] = useState("pickup");
  const [deliveryAddress,setDeliveryAddress] = useState("");
  const [service, setService] = useState(initialService);
  const policies = useApiResource<Record<string,ServiceFilePolicy>>("orders/file-policies",true);
  const policy=policies.data?.[service];
  const selectionError = policy ? validateSelection(files, {count:policy.maximumFiles,bytes:policy.maximumFileBytes,extensions:policy.allowedExtensions},policy.minimumFiles,policy.singleArchiveAllowed,policy.maximumTotalBytes) : "قوانین فایل در حال دریافت است.";
  const sending = useRef(false);
  const [title, setTitle] = useState("");
  const [termsAccepted, setTermsAccepted] = useState(false);

  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (sending.current) return;
    sending.current = true;
    setPending(true);
    setError("");
    const f = new FormData(e.currentTarget);
    try {
      if (selectionError) throw new Error(selectionError);
      const payload = {
        termsAccepted,
        deliveryAddress: delivery==="shipping" ? deliveryAddress.trim() : "",
        title: f.get("title"),
        notes: f.get("notes") || "",
        service,
        deliveryMethod: delivery,
        spec: attachCatalogIds(validatePrintSpec(spec, options), catalog.items),
        idempotencyKey: (requestKey.current ??= createRequestId()),
      };
      const multipart = new FormData();
      multipart.set("payload", JSON.stringify(payload));
      for(const file of files) multipart.append("file",file);
      const data = await uploadFileRequest("/api/orders", multipart, setProgress) as OrderReceipt;
      setResult(data);
      try {
        clearRequestSpec(sessionStorage);
      } catch {}
      setUploaded(files.map(file=>file.name));
      setFiles([]);
    } catch (e) {
      setError((e as Error).message);
    } finally {
      sending.current = false;
      setPending(false);
    }
  }
  if (result)
    return (
      <div className="two-col">
        <section className="panel">
          <span className="service-icon">
            <CheckCircle2 />
          </span>
          <h2>درخواست شما ثبت شد.</h2>
          <p style={{ margin: "12px 0", fontSize: 13 }}>
            درخواست برای بررسی چاپخانه ارسال شد. پیشنهاد قیمت را در حساب خود
            می‌بینید؛ تا تأیید شما چاپ شروع نمی‌شود.
          </p>
          <code className="tracking-code">{displayDigits(result.code)}</code>
          <div className="form-actions">
            <button
              className="button button-outline"
              onClick={async () => {
                try {
                  await navigator.clipboard.writeText(result.code);
                  setCopied(true);
                } catch {
                  setCopied(false);
                }
              }}
            >
              <Copy size={16} />
              {copied ? "کپی شد" : "کپی کد پیگیری"}
            </button>
            <Link
              prefetch={false}
              className="button"
              href={"/account/orders/" + result.id}
            >
              پیگیری سفارش
            </Link>
            <Link prefetch={false} className="text-link" href="/account/orders">
              سفارش‌های من
            </Link>
          </div>
          <div className="notice">
            برآورد سفارش: {result.estimate==null ? "نیازمند اعلام قیمت چاپخانه" : formatToman(result.estimate)} · در انتظار بررسی
            کارشناس
          </div>
          {uploaded.map((name, i) => (
            <div className="file-row" key={i}>
              <FileCheck size={18} />
              {name}
              <span>بارگذاری شد</span>
            </div>
          ))}
        </section>
        <aside className="help-card">
          <h3>قدم بعدی چیست؟</h3>
          <p>
            فایل و مشخصات درخواست بررسی می‌شود. برای نهایی‌سازی قیمت و برنامه
            تولید با شما هماهنگ می‌کنیم.
          </p>
          <ul>
            <li>کد پیگیری را ذخیره کنید.</li>
            <li>نیازی به ثبت دوباره سفارش نیست.</li>
            <li>روند سفارش را از صفحه پیگیری ببینید.</li>
          </ul>
        </aside>
      </div>
    );
  return (
    <form onSubmit={submit} onChange={() => {if(!sending.current) requestKey.current=null;}} aria-busy={pending} className="calculator-layout">
      <div className="panel">
        {pending && <UploadProgress value={progress}/>}
        <div className="panel-title">
          <h2>درخواست چاپ و نشر</h2>
          <span>ثبت سفارش اولیه</span>
        </div>
        <div className="form-section-label"><span>۱</span> مشخصات درخواست</div>
        <div className="form-grid" style={{ marginBottom: 20 }}>
          <CatalogSelect label="خدمت مورد نیاز" value={service} disabled={pending}
            options={Object.entries(policies.data ?? orderServices).map(([value, item]) =>
              ({value, label: typeof item === "string" ? item : item.label}))}
            onChange={value => { setService(value); requestKey.current = null; }} />
          <label className="field">
            {service==="booklet-printing" ? "عنوان جزوه" : "عنوان کتاب یا پروژه"}
            <input
              name="title"
              value={title}
              onChange={e=>setTitle(e.target.value)}
              required
              minLength={2}
              maxLength={160}
              placeholder="مثلاً: مجموعه داستان من"
            />
          </label>


        </div>
        <hr className="form-divider" />
        <details className="optional-order-notes"><summary>توضیحات سفارش (اختیاری)</summary>
        <div className="form-grid">
          <label className="field full">
            توضیحات و خدمات مورد نیاز
            <textarea
              name="notes"
              maxLength={3000}
              placeholder="اگر طراحی، ویرایش یا خدمات دیگری نیاز دارید، اینجا بنویسید."
            />
          </label>
        </div>
        </details>
        <hr className="form-divider" />
        <div className="form-section-label">
          <span>۲</span> فایل‌های درخواست
        </div>
        {policy && <p className="upload-hint">{policy.maximumFiles===1
          ? "فایل "+(service==="booklet-printing" ? "جزوه" : "کتاب")+" خود را بارگذاری کنید. فرمت پیشنهادی PDF است. در صورت نیاز می‌توانید از سایر فرمت‌های مجاز یا فایل فشرده ZIP استفاده کنید."
          : "مدارک موردنیاز این خدمت را بارگذاری کنید: "+policy.requiredDocumentRoles.join("، ")+". "+(policy.singleArchiveAllowed ? "می‌توانید همهٔ مدارک را در یک ZIP بفرستید." : "فایل‌های مرتبط را می‌توانید به‌صورت ZIP ارسال کنید.")}</p>}
        {policy ? <FilePicker key={service} label="فایل‌های درخواست چاپ" disabled={pending} progress={progress}
          limits={{count:policy.maximumFiles,bytes:policy.maximumFileBytes,extensions:policy.allowedExtensions}}
          minimum={policy.minimumFiles} maximumTotalBytes={policy.maximumTotalBytes} preferredExtension={policy.preferredExtension}
          files={files} onChange={next=>{setFiles(next);requestKey.current=null;setError("");}}/> : <p role="status">{policies.error || "در حال دریافت قوانین بارگذاری…"} {policies.error && <button type="button" onClick={policies.reload}>تلاش دوباره</button>}</p>}
        {files.length>0 && selectionError && policy && <p role="alert">{selectionError}</p>}
        <div className="form-section-label">
          <span>۳</span> مشخصات چاپ
        </div>
        <PrintFields spec={spec} service={service} setSpec={next=>{
          setSpec(next);
          try {storeRequestSpec(sessionStorage,next);} catch { /* Keep unfinished fields in the form until valid. */ }
        }}/>
        <div className="form-section-label"><span>۴</span> تحویل و ثبت درخواست</div>
        <div className="form-grid">
          <label className="field">روش تحویل<select value={delivery} onChange={event=>setDelivery(event.target.value)}>
            <option value="pickup">تحویل حضوری</option><option value="shipping">ارسال به نشانی</option>
          </select></label>
          {delivery==="shipping" && <label className="field full">آدرس تحویل (اختیاری)<textarea name="deliveryAddress" value={deliveryAddress} onChange={event=>setDeliveryAddress(event.target.value)} maxLength={1000} rows={2}/></label>}
        </div>
        <label className="check-field" style={{ marginTop: 20 }}>
          <input type="checkbox" required checked={termsAccepted} onChange={event => setTermsAccepted(event.target.checked)} />
          <span>
            با{" "}
            <a href="/privacy" target="_blank" className="text-link">
              شرایط ثبت سفارش و حریم خصوصی
            </a>{" "}
            موافقم.
          </span>
        </label>
        {error && (
          <div className="error-message" role="alert">
            {error}
          </div>
        )}
        <div className="form-actions">
          <button
            disabled={pending || title.trim().length<2 || !termsAccepted || !!selectionError || !!catalog.error || catalog.loading}
            className="button"
          >
            {pending ? "در حال ثبت درخواست…" : "ارسال درخواست چاپ"}
            <ArrowUpLeft size={19} />
          </button>
          <small>بدون پرداخت آنلاین</small>
        </div>
      </div>
      <QuotePanel key={service} spec={spec} service={service}/>
    </form>
  );
}
export function TrackingForm() {
  const [code,setCode]=useState("");
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");
  const [result, setResult] = useState<TrackingResult | null>(null);
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    setPending(true);
    setError("");
    setResult(null);
    const data = new FormData(e.currentTarget);
    try {
      setResult(
        await api<TrackingResult>("track", {
          method: "POST",
          body: JSON.stringify({...Object.fromEntries(data),code:normalizeDigits(code)}),
        }),
      );
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setPending(false);
    }
  }
  return (
    <div className="two-col">
      <section className="panel">
        <form onSubmit={submit}>
          <div className="panel-title">
            <h2>سفارش من کجاست؟</h2>
            <Search size={20} />
          </div>
          <div className="form-grid">
            <label className="field full">
              کد پیگیری
              <input
                name="code" value={displayDigits(code)} onChange={event=>setCode(normalizeDigits(event.target.value))}
                dir="ltr"
                required
                minLength={8}
                maxLength={30}
                placeholder="کد دریافت‌شده هنگام ثبت سفارش"
              />
            </label>

          </div>
          {error && (
            <div role="alert" className="error-message">
              {error}
            </div>
          )}
          <button
            className="button button-full"
            style={{ marginTop: 22 }}
            disabled={pending}
          >
            {pending ? "در حال بررسی…" : "مشاهده وضعیت سفارش"}
            <ArrowUpLeft size={18} />
          </button>
        </form>
        {result && (
          <div className="tracking-result">
            <OrderTrackingDetails result={result} />
          </div>
        )}
      </section>
      <aside className="help-card">
        <h3>هر مرحله، شفاف و قابل پیگیری</h3>
        <p>
          از بررسی فایل تا چاپ، صحافی و آماده تحویل شدن؛ آخرین وضعیت و یادداشت
          کارشناس اینجا نمایش داده می‌شود.
        </p>
        <ul>
          <li>کد پیگیری به حروف بزرگ یا کوچک حساس نیست.</li>
          <li>شماره همراه باید همان شماره ثبت سفارش باشد.</li>
          <li>
            در صورت گم شدن کد، سفارش‌های حساب خود را بررسی کنید یا با چاپخانه
            تماس بگیرید.
          </li>
        </ul>
        <Link prefetch={false} href="/contact" className="text-link">
          ارتباط با پشتیبانی <ArrowUpLeft size={18} />
        </Link>
      </aside>
    </div>
  );
}
export function ContactForm({ customer }: { customer: CustomerProfile }) {
  return (
    <div>
      <p>
        {customer.firstName} {customer.lastName}، از بخش پشتیبانی می‌توانید درخواست ثبت کنید.
       <Link href="/tickets">ورود به پشتیبانی</Link>
      </p>
      <Link prefetch={false} href="/contact">
        راه‌های ارتباط با چاپخانه
      </Link>
    </div>
  );
}
