"use client";
import Link from "next/link";
import { ArrowUpLeft, ChevronLeft, CircleCheck, ClipboardList, ListChecks, Plus, Printer, ShoppingBag } from "lucide-react";
import { useApiResource } from "@/hooks/use-api-resource";
import type { OverviewResult } from "@/lib/api-contracts";
import { adminStatuses, date, money } from "@/lib/pricing";
import { formatToman } from "@/lib/money";
import AdminOrderTable from "./admin-order-table";
import { Empty } from "./ui";

const stages = ["new","review","awaiting_customer_approval","confirmed","printing","binding","ready","completed","cancelled"];

export default function AdminOverview({ initialData }: { initialData?: OverviewResult }) {
  const { data, loading, error, reload } = useApiResource<OverviewResult>("admin/overview", true, initialData);
  if (error) return <div role="alert" className="error-message">{error} <button className="button button-outline" onClick={reload}>تلاش دوباره</button></div>;
  if (loading || !data) return <div role="status" className="panel dashboard-loading"><span className="spinner"/> در حال دریافت نمای کلی…</div>;
  const counts = new Map(data.counts.map(item => [item.status, item.count]));
  const max = Math.max(1,...counts.values());
  const cards = [
    { text:"سفارش‌های ثبت‌شده", value:data.summary.total, hint:"همه سفارش‌های چاپخانه", href:"/admin/orders", icon:ShoppingBag, tone:"ink" },
    { text:"نیازمند اقدام", value:data.priority.total, hint:"در انتظار اقدام مدیریت", href:"/admin/orders?attention=mine", icon:ListChecks, tone:"brand" },
    { text:"در حال چاپ", value:counts.get("printing") ?? 0, hint:"واردشده به مرحله چاپ", href:"/admin/orders?status=printing", icon:Printer, tone:"info" },
    { text:"آماده تحویل", value:counts.get("ready") ?? 0, hint:"قابل تحویل به مشتری", href:"/admin/orders?status=ready", icon:CircleCheck, tone:"success" },
  ];
  return <>
    <div className="admin-heading"><div><h2>نمای کلی چاپخانه</h2><p>وضعیت سفارش‌ها و کارهای نیازمند اقدام را پیگیری کنید.</p></div>
      <div className="heading-actions"><Link className="button button-outline button-sm" href="/admin/orders"><ClipboardList size={17}/>مشاهده سفارش‌ها</Link>
      <Link className="button button-sm" href="/order"><Plus size={17}/>ثبت درخواست</Link></div></div>
    <div className="v2-metrics">{cards.map(card => <Link className="v2-metric" href={card.href} key={card.href}>
      <span className={"metric-icon tone-" + card.tone}><card.icon size={20}/></span>
      <span>{card.text}</span><strong>{money(card.value)}</strong><small>{card.hint}</small></Link>)}</div>
    <div className="dashboard-grid">
      <section className="panel flow-panel"><div className="panel-title"><h3>جریان سفارش‌ها</h3><small>تعداد سفارش در هر مرحله</small></div>
        {data.summary.total ? <div className="workflow-bars">{stages.map(status => {
          const count = counts.get(status) ?? 0;
          return <Link key={status} href={"/admin/orders?status=" + status} className="workflow-bar">
            <span>{adminStatuses[status]}</span><span aria-hidden="true" className="workflow-track"><i data-stage={status} style={{ width:(count / max * 100) + "%" }}/></span>
            <b>{money(count)}</b></Link>;
        })}</div> : <Empty title="هنوز سفارشی ثبت نشده" text="پس از ثبت درخواست، تعداد سفارش‌های هر مرحله اینجا نمایش داده می‌شود."/>}</section>
      <section className="panel priority-panel"><div className="panel-title"><h3>نیازمند اقدام</h3>
        <Link className="text-link" href="/admin/orders?attention=mine">همه موارد <ChevronLeft size={16}/></Link></div>
        {data.priority.orders.length ? <ul className="priority-list">{data.priority.orders.map(order => <li key={order.id}>
          <Link href={"/admin/orders/" + order.id + "?attention=mine"}><span className="metric-icon tone-brand"><ClipboardList size={18}/></span>
          <span><strong>{order.title}</strong><small>{order.attention?.label}</small></span><ChevronLeft size={16}/></Link>
        </li>)}</ul> : <Empty title="اقدامی در انتظار شما نیست" text="درخواست‌های نیازمند پیگیری در این فهرست قرار می‌گیرند."/>}
      </section>
    </div>
    <section className="panel table-panel"><div className="panel-title"><h3>جدیدترین سفارش‌ها</h3>
      <Link prefetch={false} className="text-link" href="/admin/orders">همه سفارش‌ها <ArrowUpLeft size={16}/></Link></div>
      {data.recent.length ? <AdminOrderTable orders={data.recent}/> : <Empty title="سفارشی برای نمایش وجود ندارد"/>}</section>
    <details className="panel overview-history"><summary>آمار مشتریان، ارزش سفارش‌ها و روند ثبت</summary>
      <dl><div><dt>مشتریان دارای سفارش</dt><dd>{money(data.summary.customers)}</dd></div>
      <div><dt>ارزش سفارش‌های لغونشده، شامل برآوردها</dt><dd>{formatToman(data.summary.value)}</dd></div></dl>
      <h3>روند ثبت سفارش در ۳۰ روز اخیر</h3>
      {data.trend.length ? <ul>{data.trend.map(day => <li key={day.day}>{date(day.day)} · {money(day.count)} سفارش</li>)}</ul> : <p>در این بازه سفارشی ثبت نشده است.</p>}
    </details>
  </>;
}
