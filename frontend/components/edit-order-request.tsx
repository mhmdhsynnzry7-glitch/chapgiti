"use client";
import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { api } from "@/lib/api-client";

type Props={id:string;title:string;address?:string;notes?:string;version:number;status:string;admin?:boolean;onSave?:()=>void};
export default function EditOrderRequest({id,title,address="",notes="",version,status,admin=false,onSave}:Props){
  const router=useRouter();
  const [open,setOpen]=useState(false),[busy,setBusy]=useState(false),[error,setError]=useState("");
  if(!["new","review","awaiting_customer_approval"].includes(status)) return null;
  async function submit(event:FormEvent<HTMLFormElement>){
    event.preventDefault();
    if(busy)return;
    const fields=new FormData(event.currentTarget);
    setBusy(true);setError("");
    try{
      await api((admin?"admin":"customer")+"/orders/"+id+"/request",{method:"PATCH",body:JSON.stringify({version,title:fields.get("title"),deliveryAddress:fields.get("address"),notes:fields.get("notes")})});
      setOpen(false);onSave?.();router.refresh();
    }catch(e){setError(e instanceof Error?e.message:"ذخیره مشخصات انجام نشد.");}
    finally{setBusy(false);}
  }
  if(!open)return <button type="button" className="text-link" onClick={()=>setOpen(true)}>ویرایش مشخصات درخواست</button>;
  return <form className="form-grid" aria-label="ویرایش مشخصات درخواست" onSubmit={submit}>
    <label className="field full">عنوان کتاب، جزوه یا پروژه<input name="title" defaultValue={title} required minLength={2} maxLength={160}/></label>
    <label className="field full">آدرس تحویل (اختیاری)<textarea name="address" defaultValue={address} maxLength={1000}/></label>
    <label className="field full">توضیحات درخواست<textarea name="notes" defaultValue={notes} maxLength={3000}/></label>
    {status==="awaiting_customer_approval" && <p className="notice full">با تغییر مشخصات، پیشنهاد فعلی برای بررسی مجدد به چاپخانه برمی‌گردد.</p>}
    {error && <p role="alert" className="error-message full">{error}</p>}
    <button className="button" disabled={busy}>{busy?"در حال ذخیره…":"ذخیره مشخصات"}</button>
    <button type="button" className="text-link" disabled={busy} onClick={()=>setOpen(false)}>انصراف</button>
  </form>;
}
