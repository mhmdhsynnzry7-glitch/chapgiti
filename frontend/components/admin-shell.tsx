"use client";

import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useEffect, useRef, useState, type ReactNode } from "react";
import {
  Activity, BookOpenText, ChevronLeft, ExternalLink, History, Images,
  Layers, LayoutDashboard, LogOut, Menu, MessagesSquare, PanelRightClose,
  PanelRightOpen, Printer, Settings, ShoppingBag, UserRound, Users, X,
} from "lucide-react";
import { sessionFetch } from "@/lib/session-client";
import { NavigationBadge, NotificationBell } from "./notification-center";
import { BrandSymbol } from "./ui";

const groups = [
  { title: "مرکز مدیریت", items: [{ id: "overview", title: "نمای کلی", icon: LayoutDashboard }] },
  { title: "عملیات چاپخانه", items: [
    { id: "orders", title: "سفارش‌ها", icon: ShoppingBag },
    { id: "customers", title: "مشتریان", icon: Users },
    { id: "tickets", title: "پشتیبانی", icon: MessagesSquare },
  ] },
  { title: "محتوا", items: [
    { id: "services", title: "مدیریت خدمات", icon: Layers },
    { id: "articles", title: "مجله", icon: BookOpenText },
    { id: "banners", title: "بنرهای تبلیغات", icon: Images },
  ] },
  { title: "تنظیمات", items: [
    { id: "print-settings", title: "تنظیمات چاپ", icon: Printer },
    { id: "notification-settings", title: "مدیریت اعلان‌ها", icon: MessagesSquare },
    { id: "settings", title: "تنظیمات و تعرفه‌ها", icon: Settings },
  ] },
  { title: "گزارش‌ها", items: [
    { id: "activity", title: "تاریخچه فعالیت کاربران", icon: Activity },
    { id: "audit", title: "تاریخچه مدیریت", icon: History },
  ] },
];
const profile = { id: "profile", title: "پروفایل مدیر", icon: UserRound };
const titles: Record<string,string> = {
  ...Object.fromEntries([...groups.flatMap(group => group.items), profile].map(item => [item.id,item.title])),
  messages: "پیام‌های تماس", sms: "پیامک‌ها", administrators: "حساب‌های مدیریت",
};

type Props = {
  section: string; detail?: string; name: string; children: ReactNode;
  onError: (message: string) => void;
};
export default function AdminShell({ section, detail, name, children, onError }: Props) {
  const router = useRouter();
  const search = useSearchParams().toString();
  const [collapsed, setCollapsed] = useState(false);
  const [mobile, setMobile] = useState(false);
  const [signingOut, setSigningOut] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const dialog = useRef<HTMLDialogElement>(null);
  const sectionHref = (id: string) => "/admin" + (id === "overview" ? "" : "/" + id) +
    (id === section && ["orders","tickets"].includes(id) && search ? "?" + search : "");
  useEffect(() => {
    if (!mobile) return;
    const modal = dialog.current;
    const opener = trigger.current;
    const previous = document.body.style.overflow;
    modal?.showModal();
    document.body.style.overflow = "hidden";
    const desktop = window.matchMedia("(min-width: 901px)");
    function resize() { if (desktop.matches) setMobile(false); }
    desktop.addEventListener("change", resize);
    return () => {
      desktop.removeEventListener("change", resize);
      document.body.style.overflow = previous;
      modal?.close();
      opener?.focus({ preventScroll: true });
    };
  }, [mobile]);

  async function logout() {
    if (signingOut) return;
    setSigningOut(true);
    try {
      const response = await sessionFetch("/api/auth/logout", { method: "POST" });
      if (!response.ok) throw Error();
      setMobile(false);
      router.replace("/admin/login");
      router.refresh();
    } catch { onError("خروج از حساب انجام نشد. دوباره تلاش کنید."); }
    finally { setSigningOut(false); }
  }
  function navLink(item: typeof profile) {
    return <Link key={item.id} href={sectionHref(item.id)} prefetch={false}
      aria-current={section === item.id ? "page" : undefined} title={collapsed ? item.title : undefined}
      className={section === item.id ? "active" : undefined} onClick={() => setMobile(false)}>
      <item.icon aria-hidden="true"/><span className="admin-nav-title">{item.title}</span>
      {item.id === "orders" && <NavigationBadge kind="orders" label="سفارش دیده‌نشده"/>}
      {item.id === "tickets" && <NavigationBadge kind="support" label="پیام پشتیبانی خوانده‌نشده"/>}
    </Link>;
  }
  const sidebar = <>
    <div className="rail-head"><Link href="/admin" className="rail-brand" onClick={() => setMobile(false)} aria-label="چاپ گیتی، نمای کلی">
      <BrandSymbol /><span className="rail-wordmark"><strong>چاپ گیتی</strong><small>مرکز مدیریت چاپخانه</small></span>
    </Link>{mobile && <button className="rail-close" type="button" onClick={() => setMobile(false)} aria-label="بستن منو"><X/></button>}</div>
    <nav className="admin-nav" aria-label="منوی مدیریت چاپخانه">
      {groups.map(group => <div className="rail-group" key={group.title}>
        <span className="rail-label">{group.title}</span>{group.items.map(navLink)}
      </div>)}
      <div className="rail-footer">
        {navLink(profile)}
        <a href="/" target="_blank" rel="noopener" title="مشاهده وب‌سایت"><ExternalLink aria-hidden="true"/><span className="admin-nav-title">مشاهده وب‌سایت</span></a>
        <button type="button" onClick={logout} disabled={signingOut} title="خروج از حساب"><LogOut aria-hidden="true"/><span className="admin-nav-title">خروج از حساب</span></button>
      </div>
    </nav>
  </>;
  return <div className={"admin-shell" + (collapsed ? " sidebar-collapsed" : "")}>
    {mobile ? <dialog ref={dialog} className="admin-sidebar open" aria-label="منوی مدیریت چاپخانه"
      onCancel={event => { event.preventDefault(); setMobile(false); }}
      onClick={event => { if (event.target === dialog.current && event.clientX < dialog.current.getBoundingClientRect().left) setMobile(false); }}>
      {sidebar}</dialog> : <aside className="admin-sidebar">{sidebar}</aside>}
    <div className="admin-main">
      <header className="admin-topbar">
        <button type="button" ref={trigger} className="admin-mobile-toggle icon-button" aria-haspopup="dialog"
          aria-label="منوی مدیریت" aria-expanded={mobile} onClick={() => setMobile(true)}><Menu/></button>
        <button type="button" className="sidebar-collapse icon-button" aria-label={collapsed ? "گسترش نوار کناری" : "جمع‌کردن نوار کناری"}
          aria-expanded={!collapsed} onClick={() => setCollapsed(value => !value)}>{collapsed ? <PanelRightOpen/> : <PanelRightClose/>}</button>
        <nav className="admin-crumbs" aria-label="مسیر مدیریت">
          <Link href="/admin" className="admin-home-link"><BrandSymbol /><span>پنل مدیریت</span></Link><ChevronLeft aria-hidden="true"/>
          {detail ? <><Link href={sectionHref(section)}>{titles[section]}</Link><ChevronLeft aria-hidden="true"/><h1 title={detail}>{detail}</h1></> :
          <h1>{titles[section] ?? "بخش مدیریت"}</h1>}
        </nav>
        <div className="admin-profile"><NotificationBell/><Link href="/admin/profile" className="topbar-identity" aria-label={"حساب " + name}>
          <span className="avatar" aria-hidden="true">{name.trim().slice(0,1) || "م"}</span>
          <span><strong>{name}</strong><small>مدیر چاپخانه</small></span></Link></div>
      </header>
      <main className="admin-content" id="main">{children}</main>
    </div>
  </div>;
}
