"use client";
import { useState, type InputHTMLAttributes } from "react";
import { displayDecimal, normalizeDecimal } from "@/lib/persian-digits";
type Props=Omit<InputHTMLAttributes<HTMLInputElement>,"type"|"value"|"onChange"|"min"|"max">&{value:number;min?:number;max?:number;change:(n:number)=>void};
export default function DecimalInput({value,min,max,change,...props}:Props) {
  const [draft,setDraft]=useState<string|null>(null);
  const valid=(n:number)=>Number.isFinite(n) && (min==null||n>=min) && (max==null||n<=max);
  return <input {...props} type="text" inputMode="decimal" dir="ltr" required value={displayDecimal(draft ?? (Number.isFinite(value)?String(value):""))}
    ref={node=>node?.setCustomValidity(valid(value)?"":"عدد را در بازهٔ مجاز وارد کنید.")}
    onChange={event=>{const raw=normalizeDecimal(event.target.value);if(!/^[0-9]*([.][0-9]*)?$/.test(raw))return;setDraft(raw);change(raw===""?NaN:Number(raw));}}
    onBlur={()=>setDraft(null)}/>;
}
