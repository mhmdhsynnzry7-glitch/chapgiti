"use client";
import { signOut } from "@/lib/session-client";
import { useState } from "react";
import { LogOut } from "lucide-react";
export default function CustomerLogout() {
  const [busy,setBusy] = useState(false), [error,setError] = useState("");
  return <div><button className="button button-outline button-sm" disabled={busy} onClick={async()=>{
    setBusy(true); setError("");
    try {
      await signOut("customer");
    } catch (cause) { setError(cause instanceof Error ? cause.message : "ارتباط برقرار نشد."); setBusy(false); }
  }}><LogOut size={16}/>{busy ? "در حال خروج…" : "خروج از حساب"}</button>
  {error && <p className="error-message" role="alert">{error}</p>}</div>;
}
