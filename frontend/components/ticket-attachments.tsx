"use client";
import { useEffect, useId, useState, useRef } from "react";
import { UploadCloud, FileText } from "lucide-react";
import type { AttachmentLimits } from "@/lib/tickets";

type Props = {
  files: File[];
  onChange: (files: File[]) => void;
  limits: AttachmentLimits;
  minimum?: number;
  maximumTotalBytes?: number;
  preferredExtension?: string;
  progress?: number | null;
  disabled: boolean;
  label: string;
};

function extension(name:string) {
  const dot=name.lastIndexOf(".");
  return dot>0 ? name.slice(dot).toLowerCase() : "";
}
const fallbackExtensions=[".pdf",".doc",".docx",".psd",".zip",".png",".jpg",".jpeg",".webp"];
export function validateSelection(files: File[], limits: AttachmentLimits, minimum=0, singleArchiveAllowed=false, maximumTotalBytes=limits.count * limits.bytes) {
  if(files.length < minimum && !(singleArchiveAllowed && files.length === 1 && extension(files[0].name) === ".zip")) return "حداقل "+minimum.toLocaleString("fa-IR")+" فایل انتخاب کنید.";
  if(files.length>limits.count) return "در هر ارسال می‌توانید حداکثر "+limits.count.toLocaleString("fa-IR")+" فایل بارگذاری کنید.";
  if(files.some(file=>!(limits.extensions ?? fallbackExtensions).includes(extension(file.name)))) return "فرمت فایل برای این درخواست مجاز نیست. لطفاً یک فایل سالم از فرمت‌های مجاز انتخاب کنید.";
  if (files.some(file => file.size > limits.bytes)) return "حجم فایل انتخاب‌شده بیش از حد مجاز است. حداکثر حجم هر فایل " + size(limits.bytes) + " است. لطفاً فایل را فشرده کرده و با فرمت ZIP ارسال کنید. اگر همچنان حجم آن زیاد است، با پشتیبانی تماس بگیرید.";
  if (files.reduce((sum,file) => sum + file.size, 0) > maximumTotalBytes) return "مجموع حجم فایل‌های انتخاب‌شده بیشتر از "+size(maximumTotalBytes)+" است.";
  if (files.some(file => !file.size)) return "فایل انتخاب‌شده خالی است.";

  return "";
}
function size(bytes: number) {
  if (bytes >= 1024*1024) return (bytes/(1024*1024)).toLocaleString("fa-IR",{maximumFractionDigits:1})+" مگابایت";
  return Math.ceil(bytes / 1024).toLocaleString("fa-IR") + " کیلوبایت";
}

export default function TicketAttachments({ files, onChange, limits, disabled, label, minimum=0, maximumTotalBytes=limits.bytes*limits.count, preferredExtension, progress=null }: Props) {
  const id = useId();
  const [error, setError] = useState("");
  const [over, setOver] = useState(false);
  const reading = useRef(false);
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);
  const replaceIndex = useRef<number | null>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  async function add(selection: FileList | null, replace: number | null = null) {
    if (disabled || reading.current || !selection?.length) return;
    const selected=Array.from(selection);
    const next = replace === null ? [...files, ...selected] : [...files.slice(0,replace), ...selected, ...files.slice(replace+1)];
    const issue=validateSelection(next,limits,0,false,maximumTotalBytes);
    if(issue) return setError(issue);
    reading.current=true;
    try {
      for(const file of selected.filter(f=>extension(f.name)===".pdf")){
        const [head,tail]=await Promise.all([file.slice(0,8).text(),file.slice(-1024).text()]);
        if(!head.startsWith("%PDF-") || !tail.includes("%%EOF")){setError("محتوای فایل PDF معتبر نیست.");return;}
      }
      if (mounted.current) { setError(""); onChange(next); }
    } catch {setError("خواندن فایل انجام نشد. دوباره تلاش کنید.");}
    finally {reading.current=false;}
  }
  return <div className="ticket-attachments">
    <label className="field" htmlFor={id}>{label}</label>
    <div className={"ticket-drop" + (over ? " dragging" : "")}
      onDragOver={event => { event.preventDefault(); if (!disabled) setOver(true); }}
      onDragLeave={event => { if (!(event.relatedTarget instanceof Node) || !event.currentTarget.contains(event.relatedTarget)) setOver(false); }}
      onDrop={event => { event.preventDefault(); setOver(false); add(event.dataTransfer.files); }}>
      <UploadCloud size={26} aria-hidden="true"/><span>فایل را اینجا رها کنید یا از دستگاه انتخاب کنید.</span>
      <button type="button" className="button button-outline button-sm" disabled={disabled} onClick={() => {
        replaceIndex.current = null; inputRef.current?.click();
      }}>{limits.count === 1 ? "انتخاب فایل" : "انتخاب فایل‌ها"}</button>
      <input ref={inputRef} id={id} type="file" className="sr-only" tabIndex={-1} multiple={limits.count > 1} disabled={disabled} accept={(limits.extensions ?? fallbackExtensions).join(",")}
        aria-describedby={id+"-limits"} onChange={event => {
          void add(event.target.files,replaceIndex.current); replaceIndex.current=null; event.target.value="";
        }} />
    </div>
    <small id={id+"-limits"}>{limits.count===1 ? "یک فایل" : minimum>0 ? minimum.toLocaleString("fa-IR")+" تا "+limits.count.toLocaleString("fa-IR")+" فایل" : "حداکثر "+limits.count.toLocaleString("fa-IR")+" پیوست اختیاری"} · حداکثر حجم هر فایل {size(limits.bytes)}</small>
    <small>فرمت‌های مجاز <bdi dir="ltr">{(limits.extensions ?? fallbackExtensions).map(ext=>ext.slice(1).toUpperCase()).join(" · ")}</bdi>{preferredExtension && <> · پیشنهاد چاپخانه <bdi>{preferredExtension.slice(1).toUpperCase()}</bdi></>}</small>
    {!!files.length && <small aria-live="polite">{files.length.toLocaleString("fa-IR")} فایل انتخاب شده · مجموع {size(files.reduce((sum,file) => sum + file.size, 0))}</small>}
    {error && <p role="alert" className="error-message">{error}</p>}
    {files.length > 0 && <ul className="ticket-file-list">{files.map((file, index) =>
      <li key={index}><span><FileText size={16} aria-hidden="true"/> <bdi>{file.name}</bdi> · {extension(file.name).slice(1).toUpperCase()} · {size(file.size)} · {disabled ? (progress === 100 ? "منتظر ثبت در سرور" : "در درخواست در حال ارسال") : "آمادهٔ ارسال"}</span>
        <button type="button" className="text-link" disabled={disabled} aria-label={"جایگزینی "+file.name} onClick={()=>{
          replaceIndex.current=index; inputRef.current?.click();
        }}>جایگزینی</button>
        <button type="button" className="text-link" disabled={disabled} aria-label={"حذف "+file.name} onClick={() => {
          setError(""); onChange(files.filter((_, i) => i !== index));
        }}>حذف</button>
      </li>)}</ul>}
  </div>;
}
