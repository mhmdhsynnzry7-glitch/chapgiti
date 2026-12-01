"use client";
import { normalizeDigits,displayDigits } from "@/lib/persian-digits";
import { useState, type FormEvent } from "react";
import { useApiResource } from "@/hooks/use-api-resource";
import { api } from "@/lib/api-client";
type Policy = { active: boolean; threshold: number; percentage: number };
export default function DiscountEditor() {
  const { data, error, reload } = useApiResource<Policy>(
    "admin/quantity-discount",
  );
  const [busy, setBusy] = useState(false),
    [message, setMessage] = useState("");
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const f = new FormData(event.currentTarget);
    setBusy(true);
    try {
      await api("admin/quantity-discount", {
        method: "PUT",
        body: JSON.stringify({
          active: f.has("active"),
          threshold: Number(normalizeDigits(String(f.get("threshold")))),
          percentage: Number(normalizeDigits(String(f.get("percentage")))),
        }),
      });
      reload();
      setMessage("سیاست تخفیف ذخیره شد.");
    } catch (e) {
      setMessage(e instanceof Error ? e.message : "ذخیره انجام نشد.");
    } finally {
      setBusy(false);
    }
  }
  return (
    <details className="panel">
      <summary>تخفیف تیراژ</summary>
      {error && <p role="alert">{error}</p>}
      {data && (
        <form key={JSON.stringify(data)} onSubmit={save} className="filterbar">
          <label>
            تیراژ بیشتر از
            <input
              name="threshold"
              type="text" inputMode="numeric" pattern="[0-9۰-۹٠-٩]+"
              min="0"
              max="10000"
              required
              defaultValue={displayDigits(data.threshold)} onInput={e=>{e.currentTarget.value=displayDigits(e.currentTarget.value);}}
            />
          </label>
          <label>
            درصد تخفیف
            <input
              name="percentage"
              type="text" inputMode="numeric" pattern="[0-9۰-۹٠-٩]+"
              min="0"
              max="100"
              required
              defaultValue={displayDigits(data.percentage)} onInput={e=>{e.currentTarget.value=displayDigits(e.currentTarget.value);}}
            />
          </label>
          <label>
            <input name="active" type="checkbox" defaultChecked={data.active} />{" "}
            فعال
          </label>
          <button disabled={busy}>ذخیره تخفیف</button>
        </form>
      )}
      <p role="status">{message}</p>
    </details>
  );
}
