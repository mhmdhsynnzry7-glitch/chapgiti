import Link from "next/link";
export default function PageIntro({
  title,
  description,
  eyebrow,
  breadcrumbs,
}: {
  title: string;
  description: string;
  eyebrow?: string;
  breadcrumbs?: React.ReactNode;
}) {
  return (
    <div className="page-intro">
      {breadcrumbs ?? <div className="breadcrumb">
        <Link prefetch={false} href="/">خانه</Link>
        <span>/</span>
        <span>{title}</span>
      </div>}
      {eyebrow && <span className="eyebrow">{eyebrow}</span>}
      <h1>{title}</h1>
      <p>{description}</p>
    </div>
  );
}
