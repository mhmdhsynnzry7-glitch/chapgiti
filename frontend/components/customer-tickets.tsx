"use client";
import PrintingIdentifier from "@/components/printing-identifier";
import { PageSizeControl } from "./management-table";
import { Dialog, DialogContent, DialogDescription, DialogTitle, DialogTrigger } from "./ui/dialog";
import { ticketStatuses, ticketTime } from "@/lib/tickets";
import { uploadFileRequest } from "@/lib/upload-client";
import { UploadProgress } from "./upload-progress";
import type { CustomerOrderPage } from "@/lib/api-contracts";
import Pagination from "./pagination";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { Plus, RefreshCw, ChevronLeft, Send } from "lucide-react";
import { customerApi } from "@/lib/customer-client";
import { createRequestId } from "@/lib/request-id";
import TicketAttachments from "./ticket-attachments";
import { defaultTicketLimits, type AttachmentLimits, type TicketPage } from "@/lib/tickets";
import { useApiResource } from "@/hooks/use-api-resource";
type RelatedOrder = { id: string; title: string; code: string };
function TicketComposer({ order, consultation, limits, orderLinksAvailable = false, onBusy, close }: { onBusy: (busy: boolean) => void; close: () => void; limits: AttachmentLimits; order?: RelatedOrder; consultation?: string; orderLinksAvailable?: boolean }) {
  const [busy,setBusy] = useState(false), [error,setError] = useState(""), [requestKey,setRequestKey] = useState("");
  const router=useRouter();
  const [linked,setLinked] = useState(!!order);
  const [files, setFiles] = useState<File[]>([]);
  const [progress,setProgress] = useState<number | null>(null);
  const [orderId,setOrderId] = useState(order?.id ?? "");
  const [orderPage,setOrderPage] = useState(1);
  const orders = useApiResource<CustomerOrderPage>("customer/orders?page="+orderPage+"&pageSize=20",false,undefined,linked && !order);
  const sending = useRef(false);
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (sending.current || (linked && (!orderLinksAvailable || !orderId))) return;
    const fields = new FormData(event.currentTarget);
    const idempotencyKey = requestKey || createRequestId();
    const body = {
      subject: String(fields.get("subject") ?? ""), message: String(fields.get("message") ?? ""), idempotencyKey,
      ...(consultation ? {consultation: true} : {}), ...(linked && orderId ? {orderId} : {}),
    };
    sending.current = true;
    setRequestKey(idempotencyKey);
    setBusy(true); onBusy(true);
    setError("");
    try {
      let path = "tickets";
      let payload: FormData | string = JSON.stringify(body);
      if (files.length) {
        path += "/attachments";
        const form = new FormData();
        for (const [key, value] of Object.entries(body)) form.set(key, String(value));
        for (const file of files) form.append("files", file);
        payload = form;
      }
      const result = payload instanceof FormData ? await uploadFileRequest("/api/"+path,payload,setProgress) : await customerApi(path, {method:"POST", body:payload});
      close();
      router.push("/tickets/" + result.id);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "ارسال درخواست انجام نشد. دوباره تلاش کنید.");
      sending.current = false;
      setBusy(false); onBusy(false);
    }
  }
  function changed() { setError(""); setRequestKey(""); }
  return <form id="new-ticket" className="ticket-composer" aria-busy={busy} onSubmit={submit}>
    {consultation && <p className="notice">درخواست مشاوره دربارهٔ {consultation}؛ پاسخ در همین حساب قابل پیگیری است.</p>}
    {!consultation && <label className="field">نوع درخواست<select disabled={busy} value={linked ? "order" : "general"} onChange={event=>{setLinked(event.target.value === "order"); changed();}}><option value="general">درخواست عمومی</option><option value="order" disabled={!orderLinksAvailable}>مرتبط با سفارش</option></select></label>}
    {linked && (order ? <p className="notice">{order.title} · <PrintingIdentifier value={order.code}/></p> : <>
      <label className="field">سفارش مرتبط<select required disabled={busy || orders.loading} value={orderId} onChange={e=>{setOrderId(e.target.value);changed();}}>
        <option value="">انتخاب سفارش</option>{orders.data?.items.map(o=><option key={o.id} value={o.id}>{o.title} · {o.code}</option>)}
      </select></label>
      {orders.loading && <p role="status">در حال دریافت سفارش‌ها…</p>}
      {orders.error && <p role="alert">{orders.error} <button type="button" onClick={orders.reload}>تلاش دوباره</button></p>}
      {orders.data && orders.data.total>orders.data.pageSize && <Pagination page={orderPage} pageSize={orders.data.pageSize} total={orders.data.total} noun="سفارش" onPageChange={n=>{setOrderPage(n);setOrderId("");changed();}}/>}
    </>)}
    <label className="field">موضوع تیکت<input onChange={changed} disabled={busy} name="subject" required minLength={3} maxLength={160} defaultValue={consultation ? "مشاوره: " + consultation : ""} placeholder="مثلاً راهنمای آماده‌سازی فایل چاپ" /></label>
    <label className="field">متن درخواست<textarea onChange={changed} disabled={busy} name="message" required minLength={10} maxLength={5000} rows={6} placeholder="جزئیات را بنویسید تا دقیق‌تر راهنمایی‌تان کنیم." /></label>
    <TicketAttachments label="پیوست فایل (اختیاری)" limits={limits} files={files} disabled={busy} progress={progress}
      onChange={next => {setFiles(next); changed();}} />
    {busy && (files.length ? <UploadProgress value={progress}/> : <p role="status">در حال ثبت تیکت…</p>)}
    {error && <p className="error-message" role="alert">{error}</p>}
    <div className="form-actions"><button type="button" className="button button-outline" disabled={busy} onClick={close}>انصراف</button>
    <button className="button" disabled={busy || (linked && (!orderLinksAvailable || !orderId))}><Send size={17}/>{busy ? "در حال ارسال…" : "ثبت و ارسال تیکت"}</button></div>
  </form>;
}
export default function CustomerTickets({ order, consultation }: { order?: RelatedOrder; consultation?: string }) {
  const [pageSize,setPageSize]=useState(20);
  const [page,setPage] = useState(1);
  const [query,setQuery] = useState(""), [status,setStatus] = useState("");
  const [open,setOpen] = useState(!!order || !!consultation), [busy,setBusy] = useState(false);
  useEffect(() => {
    const fromLink = () => { if (location.hash === "#new-ticket") setOpen(true); };
    fromLink(); window.addEventListener("hashchange",fromLink);
    return () => window.removeEventListener("hashchange",fromLink);
  }, []);
  const params = new URLSearchParams({page:String(page),pageSize:String(pageSize),q:query,status});
  const { data, lastSuccessfulData: policy, loading, error, reload } = useApiResource<TicketPage>("tickets?"+params, true);
  function close() {setBusy(false);setOpen(false);}
  return <section className="support-inbox" aria-label="پشتیبانی من">
    <header className="support-heading"><div><h1>پشتیبانی من</h1><p>گفتگوها و پاسخ‌های چاپخانه را اینجا پیگیری کنید.</p></div>
      <Dialog open={open && !!policy && !policy.readOnly} onOpenChange={value=>{if(!busy)setOpen(value);}}>
        <DialogTrigger asChild><button type="button" className="button" disabled={!policy || policy.readOnly}><Plus size={18}/>درج تیکت جدید</button></DialogTrigger>
        <DialogContent dir="rtl" className="giti-editor-dialog support-dialog" showCloseButton={false} onPointerDownOutside={e=>e.preventDefault()} onEscapeKeyDown={e=>{if(busy)e.preventDefault();}}>
          <DialogTitle>درج تیکت جدید</DialogTitle><DialogDescription>موضوع و متن درخواست خود را وارد کنید.</DialogDescription>
          <TicketComposer order={order} consultation={consultation} limits={policy?.attachmentLimits ?? defaultTicketLimits} orderLinksAvailable={policy?.orderLinksAvailable} onBusy={setBusy} close={close}/>
        </DialogContent>
      </Dialog>
    </header>
    <div className="inbox-filters"><label className="field">جست‌وجوی گفتگوها<input type="search" maxLength={100} value={query} onChange={e=>{setQuery(e.target.value);setPage(1);}}/></label>
      <label className="field">وضعیت گفتگو<select value={status} onChange={e=>{setStatus(e.target.value);setPage(1);}}><option value="">همه وضعیت‌ها</option>{Object.entries(ticketStatuses).map(([v,label])=><option key={v} value={v}>{label}</option>)}</select></label>
      <button type="button" className="button button-outline" onClick={reload} disabled={loading}><RefreshCw size={16}/>تازه‌سازی</button></div>
    {loading && <p role="status">در حال دریافت گفتگوها…</p>}
    {error && <p role="alert" className="error-message">{error} <button type="button" onClick={reload}>تلاش دوباره</button></p>}
    {data && <>{data.readOnly && <p role="status">ارسال پیام پس از فعال‌سازی نسخهٔ جدید پشتیبانی در دسترس است.</p>}
      {data.items.length ? <ul className="conversation-list">{data.items.map(ticket=><li key={ticket.id}>
        <Link prefetch={false} className="conversation-link" data-unread={!!ticket.unread_customer} href={"/tickets/"+ticket.id}>
          <div className="conversation-summary"><strong>{ticket.subject}</strong><p>{ticket.last_message}</p><small>{ticket.order_id ? <>مرتبط با سفارش · <PrintingIdentifier value={ticket.order_code ?? ""}/></> : "عمومی"}</small></div>
          <div className="conversation-meta"><span className={"ticket-status "+ticket.status}>{ticketStatuses[ticket.status]}</span><time dateTime={ticket.updated_at}>{ticketTime(ticket.updated_at)}</time>
          {!!ticket.unread_customer && <strong className="unread-label">{ticket.unread_customer.toLocaleString("fa-IR")} خوانده‌نشده</strong>}</div><ChevronLeft size={16} aria-hidden="true"/>
        </Link></li>)}</ul> : <p className="ticket-empty">{query || status ? "گفتگویی با این مشخصات پیدا نشد." : "هنوز گفتگویی ثبت نکرده‌اید."}</p>}
      <PageSizeControl value={pageSize} change={n=>{setPageSize(n);setPage(1);}}/>
      <Pagination page={page} pageSize={data.pageSize} total={data.total} noun="گفتگو" loading={loading} onPageChange={setPage}/>
    </>}
  </section>;
}
