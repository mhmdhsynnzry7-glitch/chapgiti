"use client";
import PrintingIdentifier from "@/components/printing-identifier";
import {displayDigits,normalizeDigits as canonicalDigits} from "@/lib/persian-digits";
import CountInput from "./count-input";
import Pagination from "./pagination";
import { formatToman } from "@/lib/money";
import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useEffect, useState, type FormEvent } from "react";
import { Download, Save, Search, RefreshCw } from "lucide-react";
import AdminShell from "./admin-shell";
import NotificationSettings from "./notification-settings";
import AdminOverview from "./admin-overview";
import AdminOrderTable from "./admin-order-table";
import { DateSort, PageSizeControl } from "./management-table";
import AdminTickets from "./admin-tickets";
import { orderServices } from "@/lib/order-requirements";
import AdminServices from "./admin-services";
import AdminMagazine from "./admin-magazine";
import AdminPrintCatalog from "./admin-print-catalog";
import AdminBanners from "./admin-banners";
import AdminUsers from "./admin-users";
import AdministratorProfile from "./administrator-profile";
import Administrators from "./administrators";
import { ActionFilter } from "./order-attention";
import AdminOrderDetail, { type AdminOrderDetailData } from "./admin-order-detail";
import CustomerActivity from "./customer-activity";
import CutTariffEditor from "./cut-tariff-editor";
import { finishingServices } from "@/lib/book-options";
import { Empty, Status } from "./ui";
import { api } from "@/lib/api-client";
import { useApiResource as useData } from "@/hooks/use-api-resource";
import type { OverviewResult, OrderListResult, ContactMessage, SettingsResult, LogEntry } from "@/lib/api-contracts";
import { money, date, adminStatuses as statuses } from "@/lib/pricing";
function Loading() {
  return (
    <div className="loading" role="status">
      <span className="spinner" />
      در حال دریافت اطلاعات…
    </div>
  );
}
function ErrorState({ error, reload }: { error: string; reload: () => void }) {
  return (
    <div className="error-message" role="alert">
      {error}
      <button
        className="button button-sm button-outline"
        style={{ marginRight: 18 }}
        onClick={reload}
      >
        تلاش دوباره
      </button>
    </div>
  );
}
type Notify = (message: string, error?: boolean) => void;
export default function AdminApp({
  section,
  user,
  initialOrderId,
  initialOverview,
  initialOrder,
}: {
  section: string;
  user: { id: string; email: string; name: string; legacy?: boolean };
  initialOrderId?: string;
  initialOverview?: OverviewResult;
  initialOrder?: AdminOrderDetailData;
}) {
  const [toast, setToast] = useState<{ text: string; error: boolean } | null>(
    null,
  );
  useEffect(() => {
    if (!toast) return;
    const t = setTimeout(() => setToast(null), 5000);
    return () => clearTimeout(t);
  }, [toast]);
  const notify: Notify = (text, error = false) => setToast({ text, error });
  const detail = initialOrderId ? (initialOrder?.order.title || ({orders:"جزئیات سفارش",tickets:"گفتگو",services:"ویرایش خدمت",articles:"ویرایش مقاله","print-settings":"گزینهٔ چاپ"} as Record<string,string>)[section]) : undefined;
  return (
    <AdminShell section={section} detail={detail} name={user.name} onError={message => notify(message,true)}>
          {section === "overview" ? (
            <AdminOverview initialData={initialOverview} />
          ) : section === "orders" ? (
            <Orders key={initialOrderId || "list"} notify={notify} initialId={initialOrderId} initialDetail={initialOrder} />
          ) : section === "customers" ? (
            <AdminUsers userId={user.id} notify={notify} />
          ) : section === "profile" ? (
            <AdministratorProfile email={user.email} />
          ) : section === "administrators" ? (
            <Administrators />
          ) : section === "users" ? (
            <AdminUsers userId={user.id} notify={notify} />
          ) : section === "banners" ? (
            <AdminBanners notify={notify} />
          ) : section === "services" ? (
            <AdminServices initialId={initialOrderId} notify={notify} />
          ) : section === "articles" ? (
            <AdminMagazine initialId={initialOrderId} notify={notify} />
          ) : section === "print-settings" ? (
            <AdminPrintCatalog initialId={initialOrderId} notify={notify} />
          ) : section === "tickets" ? (
            <AdminTickets initialId={initialOrderId} />

          ) : section === "messages" ? (
            <Messages notify={notify} />
          ) : section === "notification-settings" ? (
            <NotificationSettings />
          ) : section === "settings" ? (
            <SettingsPage notify={notify} />
          ) : section === "sms" ? (
            <Logs type="sms" />
          ) : section === "activity" ? (
            <CustomerActivity />
          ) : section === "audit" ? (
            <Logs type="audit" />
          ) : (
            <Empty title="بخش مورد نظر پیدا نشد" />
          )}
      {toast && (
        <div role="status" className={"toast " + (toast.error ? "error" : "")}>
          {toast.text}
        </div>
      )}
    </AdminShell>
  );
}
function Orders({ notify, initialId, initialDetail }: { notify: Notify; initialId?: string; initialDetail?: AdminOrderDetailData }) {
  const router = useRouter();
  const params = useSearchParams();
  const selected = initialId;
  const query = params.get("q") ?? "";
  const status = params.get("status") ?? "";
  const service = params.get("service") ?? "";
  const attention = params.get("attention") ?? "";
  const oldestFirst = params.get("oldestFirst") === "true";
  const pageSize = Number(params.get("pageSize")) || 20;
  const page = Math.max(1, Number(params.get("page")) || 1);
  const suffix = params.size ? "?" + params.toString() : "";
  function filter(values: Record<string, string | number | boolean>) {
    const next = new URLSearchParams(params.toString());
    for (const [key,value] of Object.entries<string | number | boolean>({page:1, ...values})) {
      if (value === "" || value === false || (key === "page" && value === 1)) next.delete(key);
      else next.set(key, String(value));
    }
    router.replace("/admin/orders" + (next.size ? "?" + next : ""), {scroll:false});
  }
  const { data, error, loading, reload } = useData<OrderListResult>(
    "admin/orders?q=" +
      encodeURIComponent(query) +
      "&status=" +
      status +
      "&page=" +
      page+"&pageSize="+pageSize+"&oldestFirst="+oldestFirst+"&attention="+attention+"&service="+encodeURIComponent(service),
    true,
    undefined,
    !selected,
  );
  if (selected)
    return (
      <AdminOrderDetail
        key={selected}
        id={selected}
        initialData={selected === initialId ? initialDetail : undefined}
        notify={notify}
        back={() => router.push("/admin/orders" + suffix)}
      />
    );
  return (
    <>
      <div className="admin-heading">
        <div>
          <h2>مدیریت سفارش‌ها</h2>
          <p>جست‌وجو، بررسی فایل و پیگیری روند تولید</p>
        </div>
        <a className="button button-outline button-sm" href="/api/admin/orders/printing-report.pdf" download="printing-orders.pdf">
          <Download size={16} />
          دانلود لیست سفارش‌های در حال چاپ
        </a>
      </div>
      <section className="panel table-panel">
        <div className="order-quick-filters" role="group" aria-label="فیلتر سریع سفارش‌ها">{[["","همه"],["new","جدید"],["confirmed","قیمت تأییدشده"],["printing","در حال چاپ"],["ready","آماده تحویل"]].map(([value,label]) => <button key={value} type="button" aria-pressed={status === value && !attention} onClick={() => filter({status:value,attention:""})}>{label}</button>)}<button type="button" aria-pressed={attention === "mine"} onClick={() => filter({status:"",attention:"mine"})}>نیازمند اقدام من</button></div>
        <form
          className="filterbar"
          onSubmit={(e) => {
            e.preventDefault();
            filter({q:String(new FormData(e.currentTarget).get("q") || "").trim()});
          }}
        >
          
          <DateSort oldest={oldestFirst} change={v=>filter({oldestFirst:v})}/>
          <button type="button" className="icon-button" disabled={loading} onClick={reload} aria-label="تازه‌سازی سفارش‌ها" title="تازه‌سازی سفارش‌ها"><RefreshCw size={17}/></button>
          <input
            className="search-input"
            aria-label="جست‌وجوی سفارش"
            placeholder="عنوان، مشتری، شماره یا کد سفارش…"
            key={query} name="q" defaultValue={query}
          />
          <select aria-label="فیلتر نوع خدمت" value={service} onChange={e=>filter({service:e.target.value})}><option value="">همه خدمات</option>{Object.entries(orderServices).map(([code,name])=><option key={code} value={code}>{name}</option>)}</select>
          <ActionFilter value={attention} change={v=>filter({attention:v})}/>
          <select
            aria-label="فیلتر وضعیت"
            value={status}
            onChange={(e) => {
              filter({status:e.target.value});
            }}
          >
            <option value="">همه وضعیت‌ها</option>
            {Object.entries(statuses).map(([s, t]) => (
              <option value={s} key={s}>
                {t}
              </option>
            ))}
          </select>
          <button className="button button-sm button-dark">
            <Search size={17} />
            جست‌وجو
          </button>
        </form>
        {loading ? (
          <Loading />
        ) : error ? (
          <ErrorState error={error} reload={reload} />
        ) : data && data.orders.length ? (
          <AdminOrderTable orders={data.orders} onOpen={id=>router.push("/admin/orders/" + encodeURIComponent(id) + suffix)} />
        ) : (
          <Empty
            title="سفارشی پیدا نشد"
            text="فیلتر را تغییر دهید یا یک سفارش از سایت ثبت کنید."
          />
        )}
        {data && (<>
          <PageSizeControl value={pageSize} change={n=>filter({pageSize:n})}/>
          <Pagination className="pagination" page={page} pageSize={pageSize} total={data.total} noun="سفارش" loading={loading} onPageChange={n=>filter({page:n})} />
        </>)}
      </section>
    </>
  );
}

function Messages({ notify }: { notify: Notify }) {
  const { data, error, loading, reload } = useData<ContactMessage[]>("admin/messages");
  if (error) return <ErrorState error={error} reload={reload} />;
  if (loading || !data) return <Loading />;
  return (
    <>
      <div className="admin-heading">
        <div>
          <h2>صدای مشتریان</h2>
          <p>آخرین ۲۰۰ پیام مشاوره و پشتیبانی</p>
        </div>
      </div>
      {data.length ? (
        data.map((m) => (
          <article
            className={"admin-message " + (m.read ? "read" : "")}
            key={m.id}
          >
            <div>
              <h3>{m.subject}</h3>
              <small>{date(m.created_at)}</small>
            </div>
            <p>{m.message}</p>
            <div>
              <small>
                {m.name} · <Link prefetch={false} href={"tel:" + m.phone}><PrintingIdentifier value={m.phone}/></Link>
              </small>
              {!m.read && (
                <button
                  className="button button-sm button-outline"
                  onClick={async () => {
                    try {
                      await api("admin/messages/" + m.id, {
                        method: "PATCH",
                        body: "{}",
                      });
                      notify("پیام خوانده‌شده علامت خورد.");
                      reload();
                    } catch (e) {
                      notify((e as Error).message, true);
                    }
                  }}
                >
                  خوانده شد
                </button>
              )}
            </div>
          </article>
        ))
      ) : (
        <section className="panel">
          <Empty title="پیام تازه‌ای ندارید" />
        </section>
      )}
    </>
  );
}
function SettingsPage({ notify }: { notify: Notify }) {
  const { data, error, loading, reload } = useData<SettingsResult>("admin/settings");
  if (error) return <ErrorState error={error} reload={reload} />;
  if (loading || !data) return <Loading />;
  return <SettingsEditor initial={data} notify={notify} />;
}
function SettingsEditor({ initial, notify }: { initial: SettingsResult; notify: Notify }) {
  const [site, setSite] = useState(initial.site);
  const [rates, setRates] = useState<Partial<typeof initial.rates>>(initial.rates);
  const [orderFileMinimums,setOrderFileMinimums]=useState(initial.orderFileMinimums ?? {});
  const [tab, setTab] = useState("site");
  const [cutDirty, setCutDirty] = useState(false);
  const [savedRates, setSavedRates] = useState(rates);
  const finishingDirty = Object.keys(finishingServices).some(key => rates[key as keyof typeof rates] !== savedRates[key as keyof typeof rates]);
  const unsaved = tab === "rates" && (cutDirty || finishingDirty);
  useEffect(() => {
    if (!unsaved) return;
    const warn = (event: BeforeUnloadEvent) => { event.preventDefault(); event.returnValue = ""; };
    const navigate = (event: MouseEvent) => {
      const link = event.target instanceof Element ? event.target.closest<HTMLAnchorElement>("a[href]") : null;
      if (!link || link.target === "_blank" || event.ctrlKey || event.metaKey || event.shiftKey || link.href === location.href) return;
      if (!window.confirm("تغییرات تعرفه ذخیره نشده است. از صفحه خارج می‌شوید؟")) {
        event.preventDefault(); event.stopPropagation();
      }
    };
    window.addEventListener("beforeunload", warn); document.addEventListener("click", navigate, true);
    return () => {window.removeEventListener("beforeunload", warn); document.removeEventListener("click", navigate, true);};
  }, [unsaved]);
  const [busy, setBusy] = useState(false);
  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api("admin/settings", {
        method: "PUT",
        body: JSON.stringify(tab === "rates" ? { finishingRates: Object.fromEntries(Object.keys(finishingServices).map(key=>[key,rates[key as keyof typeof rates]])) } : { site, orderFileMinimums }),
      });
      if (tab === "rates") setSavedRates({...rates});
      notify("تنظیمات ذخیره شد.");
    } catch (e) {
      notify((e as Error).message, true);
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="editor-wrap">
      <div className="admin-heading">
        <div>
          <h2>تنظیمات چاپخانه</h2>
          <p>هویت سایت، اطلاعات تماس و مبنای محاسبه قیمت</p>
        </div>
      </div>
      <div className="admin-tabs">
        {[
          ["site", "اطلاعات سایت"],
          ["rates", "تعرفه‌های چاپ"],
          ["seo", "تنظیمات سئو"],
        ].map(([k, t]) => (
          <button
            className={tab === k ? "active" : ""}
            aria-pressed={tab === k}
            onClick={() => {
              if (k === tab || (unsaved && !window.confirm("تغییرات تعرفه ذخیره نشده است. بخش دیگری باز شود؟"))) return;
              if (tab === "rates") {setCutDirty(false); setRates(savedRates);}
              setTab(k);
            }}
            key={k}
          >
            {t}
          </button>
        ))}
      </div>
      {tab === "rates" && <CutTariffEditor onDirty={setCutDirty}/>}
      <form onSubmit={save} className="panel">
        {tab === "site" ? (
          <div className="form-grid">
            {[
              ["brand", "نام چاپخانه / انتشارات"],
              ["tagline", "شعار کوتاه"],
              ["phone", "شماره تماس"],
              ["email", "ایمیل عمومی"],
              ["address", "نشانی"],
              ["hours", "ساعات پاسخ‌گویی"],
            ].map(([k, t]) => (
              <label
                className={"field " + (k === "address" ? "full" : "")}
                key={k}
              >
                {t}
                <input
                  value={k==="phone" ? displayDigits(site.phone) : site[k as keyof typeof site]}
                  required={k === "brand"}
                  type={k === "email" ? "email" : "text"}
                  maxLength={k === "address" ? 300 : 120}
                  onChange={(e) => setSite({ ...site, [k]: k==="phone" ? canonicalDigits(e.target.value) : e.target.value })}
                />
              </label>
            ))}
            {[ ["instagram", "اینستاگرام"], ["telegram", "تلگرام"], ["bale", "بله"] ].map(([key, title]) => <label className="field" key={key}><span id={"social-label-"+key}>لینک {title}</span><input type="url" dir="ltr" maxLength={500} aria-labelledby={"social-label-"+key} aria-describedby={"social-hint-"+key} value={site[key as "instagram" | "telegram" | "bale"] || ""} placeholder="https://…" onChange={event => setSite({ ...site, [key]: event.target.value })} /><small id={"social-hint-"+key}>اختیاری؛ پیوند حساب یا کانال، بدون پارامتر اضافی.</small></label>)}
            <fieldset className="full order-document-settings"><legend>مدارک لازم هنگام ثبت سفارش</legend>
              {Object.entries(orderServices).map(([id,label])=><label className="field" key={id}>{label}
                <select aria-label={"حداقل فایل "+label} value={orderFileMinimums[id] ?? (id==="page-layout"?2:1)} disabled={id==="book-printing" || id==="booklet-printing"}
                  onChange={e=>setOrderFileMinimums({...orderFileMinimums,[id]:Number(e.target.value)})}><option value={1}>حداقل یک فایل</option><option value={2}>حداقل دو فایل</option></select>
              </label>)}
            </fieldset>
          </div>
        ) : tab === "rates" ? (
          <>
            <h3 className="tariff-section-title">تعرفه خدمات تکمیلی</h3>
            <p className="settings-note">مبلغ هر خدمت به تومان برای هر جلد است. همین نرخ در تمام قطع‌ها اعمال می‌شود.</p>
            <div className="form-grid">{Object.entries(finishingServices).map(([key, service]) => {
              const tariff = key as keyof typeof rates;
              return <label className="field" key={key}>{service.label}
                <CountInput aria-label={"تعرفه " + service.label} required min={0} max={10000000} dir="ltr" value={rates[tariff] ?? Number.NaN} onValueChange={value=>setRates({...rates,[tariff]:value})}/>
                <small>{formatToman(rates[tariff])} · هر جلد</small>
                {service.hard && <small>مخصوص جلد سخت</small>}{service.matte && <small>نیازمند سلفون مات</small>}
              </label>;
            })}</div>
          </>
        ) : tab === "seo" ? (
          <>
            <div className="form-grid">
              <label className="field full">
                عنوان صفحه اصلی
                <input
                  required
                  minLength={5}
                  maxLength={100}
                  value={site.seoTitle}
                  onChange={(e) =>
                    setSite({ ...site, seoTitle: e.target.value })
                  }
                />
              </label>
              <label className="field full">
                توضیحات صفحه اصلی
                <textarea
                  required
                  minLength={20}
                  maxLength={180}
                  value={site.seoDescription}
                  onChange={(e) =>
                    setSite({ ...site, seoDescription: e.target.value })
                  }
                />
                <small>{money(site.seoDescription.length)} از ۱۸۰ نویسه</small>
              </label>
            </div>
            <div className="meta-preview">
              <h3>{site.seoTitle}</h3>
              <p>{site.seoDescription}</p>
            </div>
            <p className="notice">
              نقشه سایت، لینک canonical و داده ساختاریافته خودکار تولید می‌شوند.
              ایندکس شدن نسخه خصوصی غیرفعال است؛ روی دامنه عمومی نهایی، تنظیم
              INDEXING_ENABLED باید فعال شود.
            </p>
          </>
        ) : null}
        <button className="button" disabled={busy} style={{ marginTop: 25 }}>
          <Save size={17} />{busy ? "در حال ذخیره…" : tab === "rates" ? "ذخیره خدمات تکمیلی" : "ذخیره تنظیمات"}
        </button>
        {tab === "rates" && finishingDirty && <button type="button" disabled={busy} className="button button-outline" onClick={() => setRates(savedRates)}>لغو تغییرات خدمات تکمیلی</button>}
      </form>
    </div>
  );
}
function Logs({ type }: { type: "sms" | "audit" }) {
  const { data, error, loading, reload } = useData<LogEntry[]>("admin/" + type);
  if (error) return <ErrorState error={error} reload={reload} />;
  if (loading || !data) return <Loading />;
  const names: Record<string, string> = {
    disabled: "غیرفعال",
    accepted: "پذیرفته‌شده",
    failed: "ناموفق",
    sending: "در حال ارسال",
  };
  return (
    <>
      <div className="admin-heading">
        <div>
          <h2>
            {type === "sms" ? "گزارش پیامک‌های سفارش" : "تاریخچه فعالیت مدیر"}
          </h2>
          <p>
            {type === "sms"
              ? "آخرین ۲۰۰ پیام · پذیرش توسط سرویس به معنی تحویل قطعی نیست."
              : "آخرین ۱۰۰ تغییر مدیریتی"}
          </p>
        </div>
      </div>
      <section className="panel table-panel">
        {!data.length ? (
          <Empty title="گزارشی ثبت نشده است" />
        ) : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>تاریخ</th>
                  <th>{type === "sms" ? "شماره همراه" : "مدیر"}</th>
                  <th>{type === "sms" ? "وضعیت" : "فعالیت"}</th>
                  {type === "sms" && (
                    <>
                      <th>رسید</th>
                      <th>خطا</th>
                    </>
                  )}
                </tr>
              </thead>
              <tbody>
                {data.map((l) => (
                  <tr key={l.id}>
                    <td>{date(l.created_at)}</td>
                    <td dir="ltr">{type === "sms" && l.phone ? <PrintingIdentifier value={l.phone}/> : l.actor}</td>
                    <td>
                      {type === "sms" ? (
                        <Status
                          value={l.status || ""}
                          label={names[l.status || ""] || l.status}
                        />
                      ) : (
                        l.action
                      )}
                    </td>
                    {type === "sms" && (
                      <>
                        <td>{l.receipt || "—"}</td>
                        <td>{l.error || "—"}</td>
                      </>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </>
  );
}
