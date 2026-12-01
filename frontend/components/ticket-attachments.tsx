"use client";
import { useId, useState, useRef } from "react";
import type { AttachmentLimits } from "@/lib/tickets";

type Props = {
  files: File[];
  onChange: (files: File[]) => void;
  limits: AttachmentLimits;
  minimum?: number;
  disabled: boolean;
  label: string;
};

function extension(name:string) {
  const dot=name.lastIndexOf(".");
  return dot>0 ? name.slice(dot).toLowerCase() : "";
}
const fallbackExtensions=[".pdf",".doc",".docx",".psd",".zip",".png",".jpg",".jpeg",".webp"];
export function validateSelection(files: File[], limits: AttachmentLimits, minimum=0) {
  if(files.length < minimum) return "حداقل "+minimum.toLocaleString("fa-IR")+" فایل انتخاب کنید.";
  if(files.length>limits.count) return "تعداد پیوست‌ها بیش از حد مجاز است.";
  if(files.some(file=>!(limits.extensions ?? fallbackExtensions).includes(extension(file.name)))) return "فرمت فایل برای این درخواست مجاز نیست.";
  if(files.some(file=>!file.size || file.size>limits.bytes)) return "حجم پیوست معتبر نیست.";
  return "";
}
function size(bytes: number) {
  if (bytes >= 1024*1024) return (bytes/(1024*1024)).toLocaleString("fa-IR",{maximumFractionDigits:1})+" مگابایت";
  return Math.ceil(bytes / 1024).toLocaleString("fa-IR") + " کیلوبایت";
}

export default function TicketAttachments({ files, onChange, limits, disabled, label, minimum=0 }: Props) {
  const id = useId();
  const [error, setError] = useState("");
  const [over, setOver] = useState(false);
  const reading = useRef(false);
  async function add(selection: FileList | null) {
    if (disabled || reading.current || !selection?.length) return;
    const selected=Array.from(selection);
    const next = [...files, ...Array.from(selection)];
    const issue=validateSelection(next,limits);
    if(issue) return setError(issue);
    reading.current=true;
    try {
      for(const file of selected.filter(f=>extension(f.name)===".pdf")){
        const [head,tail]=await Promise.all([file.slice(0,8).text(),file.slice(-1024).text()]);
        if(!head.startsWith("%PDF-") || !tail.includes("%%EOF")){setError("محتوای فایل PDF معتبر نیست.");return;}
      }
      setError("");onChange(next);
    } catch {setError("خواندن فایل انجام نشد. دوباره تلاش کنید.");}
    finally {reading.current=false;}
  }
  return <div className="ticket-attachments">
    <label className="field" htmlFor={id}>{label}</label>
    <div className={"ticket-drop" + (over ? " dragging" : "")}
      onDragOver={event => { event.preventDefault(); if (!disabled) setOver(true); }}
      onDragLeave={event => { if (!(event.relatedTarget instanceof Node) || !event.currentTarget.contains(event.relatedTarget)) setOver(false); }}
      onDrop={event => { event.preventDefault(); setOver(false); add(event.dataTransfer.files); }}>
      <span>فایل‌ها را اینجا رها کنید.</span>
      <span className="ticket-picker">
        <span aria-hidden="true">انتخاب فایل‌ها</span>
        <input id={id} type="file" multiple disabled={disabled} accept={(limits.extensions ?? fallbackExtensions).join(",")}
          aria-describedby={id+"-limits"} onChange={event => { add(event.target.files); event.target.value = ""; }} />
      </span>
    </div>
    <small id={id+"-limits"}>{(limits.extensions ?? fallbackExtensions).map(ext=>ext.slice(1).toUpperCase()).join("، ")} · {minimum>0 && <>حداقل {minimum.toLocaleString("fa-IR")} و </>}حداکثر {limits.count.toLocaleString("fa-IR")} فایل، هر فایل تا {size(limits.bytes)}</small>
    {!!files.length && <small aria-live="polite">{files.length.toLocaleString("fa-IR")} فایل انتخاب شده</small>}
    {error && <p role="alert" className="error-message">{error}</p>}
    {files.length > 0 && <ul className="ticket-file-list">{files.map((file, index) =>
      <li key={index}><span><bdi>{file.name}</bdi> · {extension(file.name).slice(1).toUpperCase()} · {size(file.size)}</span>
        <button type="button" disabled={disabled} aria-label={"حذف "+file.name} onClick={() => {
          setError(""); onChange(files.filter((_, i) => i !== index));
        }}>حذف</button>
      </li>)}</ul>}
  </div>;
}
