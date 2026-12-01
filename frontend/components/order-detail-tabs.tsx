"use client";

import { useSyncExternalStore, type ReactNode } from "react";
const tabs = [
  { id: "order-spec", label: "مشخصات" }, { id: "order-files", label: "فایل‌ها" },
  { id: "order-history", label: "تاریخچه" }, { id: "order-notes", label: "یادداشت داخلی" },
] as const;
type Key = typeof tabs[number]["id"];
function subscribe(change: () => void) {
  window.addEventListener("hashchange", change);
  return () => window.removeEventListener("hashchange", change);
}
function selected(): Key {
  return tabs.find(tab => "#" + tab.id === window.location.hash)?.id ?? "order-spec";
}
export default function OrderDetailTabs({ panels }: { panels: Record<Key, ReactNode> }) {
  const active = useSyncExternalStore<Key | null>(subscribe, selected, () => null);
  return <section className="panel order-data-panels">
    <div className="order-tabs" role="tablist" aria-label="اطلاعات سفارش">
      {tabs.map((tab, index) => <a key={tab.id} role="tab" id={"tab-" + tab.id} href={"#" + tab.id}
        aria-controls={tab.id} aria-selected={tab.id === (active ?? "order-spec")}
        tabIndex={tab.id === (active ?? "order-spec") ? 0 : -1}
        onKeyDown={event => {
          const offset = event.key === "ArrowLeft" ? 1 : event.key === "ArrowRight" ? -1 : 0;
          if (!offset && event.key !== "Home" && event.key !== "End") return;
          event.preventDefault();
          const next = event.key === "Home" ? 0 : event.key === "End" ? tabs.length - 1 : (index + offset + tabs.length) % tabs.length;
          const anchor = document.getElementById("tab-" + tabs[next].id);
          anchor?.focus(); anchor?.click();
        }}>{tab.label}</a>)}
    </div>
    {tabs.map(tab => <div key={tab.id} role="tabpanel" id={tab.id} aria-labelledby={"tab-" + tab.id}
      hidden={active !== null && active !== tab.id} tabIndex={0}>{panels[tab.id]}</div>)}
  </section>;
}
