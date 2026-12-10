export function UploadProgress({value}: {value: number | null}) {
  return <div className="upload-progress" role="status">
    <progress max={100} value={value ?? undefined} aria-label="پیشرفت بارگذاری" />
    {value === 100 ? "انتقال پایان یافت. در حال ثبت در سرور…" :
      value === null ? "در حال بارگذاری…" : "در حال بارگذاری · "+value.toLocaleString("fa-IR")+"٪"}
  </div>;
}
