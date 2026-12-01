"use client";
import { displayDigits, normalizeDigits } from "@/lib/persian-digits";
export default function PrintingIdentifier({value}:{value:string}) {
  return <bdi dir="ltr" onCopy={event=>{
    const selected=window.getSelection()?.toString();
    if(selected){event.clipboardData.setData("text/plain",normalizeDigits(selected));event.preventDefault();}
  }}>{displayDigits(value)}</bdi>;
}
