"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { ArrowRight, Inbox, MessageSquare, RotateCw } from "lucide-react";
import { DateSort, PageSizeControl } from "./management-table";
import Pagination from "./pagination";
import TicketThread from "./ticket-thread";
import { useApiResource } from "@/hooks/use-api-resource";
import { useNotificationRevision } from "./notification-center";
import { ticketStatuses, ticketTime, type TicketPage } from "@/lib/tickets";
import type { TicketThreadResult } from "@/lib/api-contracts";
import { displayDigits } from "@/lib/persian-digits";

function Conversation({ id, changed }: { id: string; changed: () => void }) {
  const { data, loading, error, reload } = useApiResource<TicketThreadResult>("admin/tickets/" + id);
  if (error) return <p role="alert" className="error-message">{error} <button onClick={reload}>تلاش دوباره</button></p>;
  if (loading || !data) return <p className="panel" role="status">در حال دریافت گفتگو…</p>;
  return <TicketThread key={id} initial={data} admin onChanged={changed}/>;
}
export default function AdminTickets({ initialId }: { initialId?: string }) {
  const router = useRouter();
  const params = useSearchParams();
  const q = params.get("q") || "", status = params.get("status") || "";
  const oldestFirst = params.get("oldestFirst") === "true";
  const pageSize = Number(params.get("pageSize")) || 20, page = Math.max(1, Number(params.get("page")) || 1);
  const suffix = params.size ? "?" + params.toString() : "";
  const revision = useNotificationRevision();
  const { data, loading, error, reload } = useApiResource<TicketPage>("admin/tickets?" + new URLSearchParams({
    q, status, page: String(page), pageSize: String(pageSize), oldestFirst: String(oldestFirst),
  }), true, undefined, true, revision);
  function filter(changes: Record<string,string | number | boolean>) {
    const result = new URLSearchParams(params);
    for (const [key,value] of Object.entries({ page:1, ...changes })) {
      if (!value || (key === "page" && value === 1)) result.delete(key);
      else result.set(key,String(value));
    }
    router.replace("/admin/tickets" + (result.size ? "?" + result : ""), { scroll:false });
  }
  return <>
    <div className="admin-heading"><div><h2>تیکت و پشتیبانی</h2><p>گفتگوهای مشتریان و پیگیری سفارش‌ها</p></div>
      {initialId && <Link className="button button-outline" href={"/admin/tickets" + suffix}><ArrowRight size={16}/>بازگشت به فهرست</Link>}
    </div>
    <div className="support-workspace" data-open={!!initialId}>
      <section className="panel support-inbox" aria-label="فهرست گفتگوها">
        <div className="panel-title"><h3>گفتگوها</h3><button className="icon-button" onClick={reload} disabled={loading} aria-label="تازه‌سازی درخواست‌های پشتیبانی"><RotateCw size={17}/></button></div>
        <form className="support-filters" onSubmit={event => { event.preventDefault(); filter({q:String(new FormData(event.currentTarget).get("q") || "").trim()}); }}>
          <label className="field">جست‌وجوی مشتری یا موضوع<input name="q" key={q} defaultValue={q} maxLength={100}/></label>
          <button className="button button-outline button-sm">جست‌وجو</button>
          <label>وضعیت گفتگو<select value={status} onChange={event => filter({status:event.target.value})}><option value="">همه گفتگوها</option>{Object.entries(ticketStatuses).map(([value,label]) => <option key={value} value={value}>{label}</option>)}</select></label>
          <DateSort oldest={oldestFirst} change={value => filter({oldestFirst:value})}/>
        </form>
        {loading && <p role="status">در حال دریافت گفتگوها…</p>}
        {error && <p role="alert" className="error-message">{error} <button onClick={reload}>تلاش دوباره</button></p>}
        {data && <>
          <table className="conversation-list" aria-label="درخواست‌های پشتیبانی">
            <thead className="visually-hidden"><tr><th>گفتگو و آخرین پیام</th><th>وضعیت</th></tr></thead>
            <tbody>{data.items.map(ticket => <tr key={ticket.id} data-selected={initialId === ticket.id} data-attention={!!ticket.unread_admin || undefined}>
              <td><Link href={"/admin/tickets/" + ticket.id + suffix} prefetch={false} aria-current={ticket.id === initialId ? "page" : undefined}>
                <strong>{ticket.subject}</strong><small>{ticket.name || displayDigits(ticket.phone || "")} · {ticket.order_id ? "مرتبط با سفارش" : "عمومی"}</small>
                {ticket.last_message && <span className="last-message">{ticket.last_message}</span>}
              </Link></td><td><span className={"ticket-status " + ticket.status}>{ticketStatuses[ticket.status]}</span>
                <time dateTime={ticket.updated_at}>{ticketTime(ticket.updated_at)}</time>
                {!!ticket.unread_admin && <small className="unread-label">{displayDigits(ticket.unread_admin)} خوانده‌نشده</small>}</td>
            </tr>)}</tbody>
          </table>
          {!data.items.length && <p className="inbox-empty" role="status">گفتگویی پیدا نشد.</p>}
          <PageSizeControl value={pageSize} change={value => filter({pageSize:value})}/>
          <Pagination className="user-pagination" page={page} pageSize={data.pageSize} total={data.total} noun="گفتگو" loading={loading} onPageChange={value => filter({page:value})}/>
        </>}
      </section>
      <div className="support-conversation">{initialId ? <Conversation key={initialId} id={initialId} changed={reload}/> :
        <div className="panel conversation-prompt"><Inbox size={34}/><h3>انتخاب گفتگو</h3><p>برای خواندن پیام‌ها و ارسال پاسخ، یک گفتگو را انتخاب کنید.</p><MessageSquare size={18} aria-hidden="true"/></div>}</div>
    </div>
  </>;
}
