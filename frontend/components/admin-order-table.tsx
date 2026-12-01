import Link from "next/link";
import ManagementTable from "./management-table";
import PrintingIdentifier from "./printing-identifier";
import { OrderAttention } from "./order-attention";
import { Status } from "./ui";
import type { OrderSummary } from "@/lib/api-contracts";
import { orderServiceLabel } from "@/lib/order-requirements";
import { formatToman } from "@/lib/money";
import { adminStatuses, date } from "@/lib/pricing";

export default function AdminOrderTable({ orders, onOpen }: { orders: OrderSummary[]; onOpen?: (id: string) => void }) {
  return <div className="admin-order-table"><ManagementTable remote title="سفارش‌ها"
    columns={["عنوان و کد پیگیری", "مشتری", "خدمت", "مبلغ", "وضعیت", "آخرین تغییر"]}
    rows={orders.map(order => {
      const amount = order.final_price ?? order.estimate;
      return {
        id: order.id, emphasis: order.attention?.required || order.attention?.unread,
        values: [order.title, order.customer, orderServiceLabel(order.service), amount ?? "—", adminStatuses[order.status], date(order.updated_at || order.created_at)],
        cells: [
          <div key="title" className="table-order-title"><strong title={order.title}>{order.title}</strong><PrintingIdentifier value={order.code}/><OrderAttention state={order.attention}/></div>,
          order.customer?.trim() || <PrintingIdentifier key="phone" value={order.phone}/>, null,
          <div key="amount" className="table-amount">{amount == null ? "در انتظار اعلام قیمت" : <><strong>{formatToman(amount)}</strong><small>{order.final_price != null ? "تأییدشده" : "برآورد"}</small></>}</div>,
          <Status key="status" value={order.status} label={adminStatuses[order.status]}/>,
        ],
        actions: onOpen ? <button onClick={() => onOpen(order.id)}>{order.attention?.required ? order.attention.label : "بررسی سفارش"}</button> :
          <Link href={"/admin/orders/" + order.id} prefetch={false}>مشاهده</Link>,
      };
    })}/></div>;
}
