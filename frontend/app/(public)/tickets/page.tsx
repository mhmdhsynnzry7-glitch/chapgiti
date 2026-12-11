import { requireCustomerProfile } from "@/lib/customer";
import { backendApi } from "@/lib/backend";
import type { TrackingResult } from "@/lib/api-contracts";
import CustomerTickets from "@/components/customer-tickets";
import { redirect } from "next/navigation";
export const metadata = {title:"پشتیبانی", robots:{index:false,follow:false}};
export default async function Page({searchParams}:{searchParams:Promise<{order?:string;consultation?:string}>}) {
  const {order,consultation} = await searchParams;
  const query = new URLSearchParams();
  if (order && /^[a-f0-9-]{36}$/i.test(order)) query.set("order", order);
  if (typeof consultation === "string" && consultation.trim()) query.set("consultation", consultation.trim().slice(0,100));
  await requireCustomerProfile("/tickets" + (query.size ? "?" + query : ""));
  const related = order && /^[a-f0-9-]{36}$/i.test(order) ? (await backendApi<TrackingResult>("customer/orders/"+order)) : undefined;
  if (related?.openTicketId) redirect("/tickets/"+related.openTicketId);
  return <div className="container page-body"><CustomerTickets order={related?.order} consultation={related ? undefined : query.get("consultation") ?? undefined}/></div>;
}
