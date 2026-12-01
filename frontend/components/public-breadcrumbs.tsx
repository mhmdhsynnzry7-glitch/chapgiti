import { Fragment } from "react";
import Link from "next/link";
import { origin } from "@/lib/server";
import StructuredData from "./structured-data";

type Crumb = { name: string; path: string };

export default function PublicBreadcrumbs({ items, className = "breadcrumb" }: {
  items: Crumb[]; className?: string;
}) {
  const trail = [{ name: "خانه", path: "/" }, ...items];
  const base = origin();
  return <>
    <nav className={className} aria-label="مسیر صفحه">
      {trail.map(({ name, path }, index) => <Fragment key={path}>
        {index > 0 && <span aria-hidden="true">/</span>}
        {index === trail.length - 1
          ? <span aria-current="page">{name}</span>
          : <Link prefetch={false} href={path}>{name}</Link>}
      </Fragment>)}
    </nav>
    <StructuredData data={{
      "@context": "https://schema.org",
      "@type": "BreadcrumbList",
      itemListElement: trail.map(({ name, path }, index) => ({
        "@type": "ListItem", position: index + 1, name, item: new URL(path, base).href,
      })),
    }} />
  </>;
}
