import Link from "next/link";
import Image, { getImageProps } from "next/image";
import { notFound, permanentRedirect } from "next/navigation";
import { magazineDetail } from "@/lib/magazine-server";
import { BackendError } from "@/lib/backend";
import { seo } from "@/lib/seo";
import { origin, siteSettings } from "@/lib/server";
import { officialLogo } from "@/lib/brand";
import PublicBreadcrumbs from "@/components/public-breadcrumbs";
import StructuredData from "@/components/structured-data";
import { date } from "@/lib/pricing";
import ArticleContent from "@/components/article-content";
import ArticleCard from "@/components/magazine-card";
export const dynamic = "force-dynamic";
type Props = { params: Promise<{ slug: string }> };
// The public image optimizer serves the published cover at a crawlable URL.
function articleCoverUrl(id: string) {
  const { props } = getImageProps({ src: "/api/banner-assets/" + id, alt: "", width: 600, height: 350 });
  return new URL(props.src, origin()).href;
}

export async function generateMetadata({ params }: Props) {
  try {
    const { article: a } = await magazineDetail((await params).slug);
    const meta = seo(a.title, a.excerpt, "/blog/" + a.slug, a);
    return {
      ...meta,
      openGraph: {
        ...meta.openGraph,
        type: "article",
        ...(a.publishedAt ? { publishedTime: a.publishedAt } : {}),
        ...(a.authorName ? { authors: [a.authorName] } : {}),
        ...(a.coverAssetId
          ? { images: [articleCoverUrl(a.coverAssetId)] }
          : {}),
      },
    };
  } catch {
    return {
      title: "مقاله در دسترس نیست",
      robots: { index: false, follow: false },
    };
  }
}
export default async function Page({ params }: Props) {
  const { slug } = await params;
  let result;
  try {
    result = await magazineDetail(slug);
  } catch (error) {
    if (error instanceof BackendError && error.status === 404) notFound();
    throw error;
  }
  const a = result.article;
  if (result.isAlias) permanentRedirect("/blog/" + a.slug);
  const site = await siteSettings();
  const base = origin();
  const path = "/blog/" + a.slug;
  const canonical = new URL(path, base).href;
  const structured = {
    "@context": "https://schema.org",
    "@type": "Article",
    "@id": canonical + "#article",
    headline: a.title,
    description: a.excerpt || a.seoDescription || a.title,
    url: canonical,
    mainEntityOfPage: canonical,
    inLanguage: "fa-IR",
    isPartOf: { "@id": base + "/#website" },
    publisher: { "@type": "Organization", "@id": base + "/#organization", name: site.brand, logo: new URL(officialLogo.src, base).href },
    ...(a.category ? { articleSection: a.category } : {}),
    ...(a.publishedAt ? { datePublished: a.publishedAt } : {}),
    ...(a.updatedAt ? { dateModified: a.updatedAt } : {}),
    ...(a.authorName
      ? { author: { "@type": "Person", name: a.authorName } }
      : {}),
    ...(a.coverAssetId
      ? { image: articleCoverUrl(a.coverAssetId) }
      : {}),
  };
  return (
    <div className="container magazine-detail">
      <PublicBreadcrumbs className="article-breadcrumbs" items={[{ name: "مجله چاپ گیتی", path: "/blog" }, { name: a.title, path }]} />
      <article className="magazine-article">
        <header>
          <span className="magazine-category">{a.category}</span>
          <h1>{a.title}</h1>
          <p className="article-lead">{a.excerpt}</p>
          <div className="article-meta">
            {a.publishedAt && (
              <time dateTime={a.publishedAt}>{date(a.publishedAt)}</time>
            )}
            {a.authorName && <span>{a.authorName}</span>}
          </div>
        </header>
        {a.coverAssetId && (
          <Image
            className="article-cover"
            sizes="(max-width: 860px) 100vw, 840px"
            src={"/api/banner-assets/" + a.coverAssetId}
            alt={a.coverAlt}
            width={1200}
            height={700}
          />
        )}
        <ArticleContent content={a.content} />
        <footer className="article-back">
          <Link prefetch={false} className="text-link" href="/blog">
            بازگشت به مجله
          </Link>
        </footer>
      </article>
      {result.related.length > 0 && (
        <section className="related-articles">
          <h2>خواندنی‌های مرتبط</h2>
          <div className="magazine-grid">
            {result.related.map((article) => (
              <ArticleCard key={article.id} article={article} />
            ))}
          </div>
        </section>
      )}
      <StructuredData data={structured} />
    </div>
  );
}
