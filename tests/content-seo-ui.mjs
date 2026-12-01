import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

async function crawlerPage(page, url) {
  // Next.js streams metadata for Googlebot. HTML-limited link previews need the same tags in the initial head.
  const [google, preview] = await Promise.all(["Googlebot", "Twitterbot/1.0"].map(agent =>
    page.request.get(url, { headers: { "User-Agent": agent, Cookie: "" } })));
  assert.equal(google.status(), 200);
  assert.equal(preview.status(), 200);
  const parse = async (response, headOnly) => page.evaluate(({ html, headOnly }) => {
    const doc = new DOMParser().parseFromString(html, "text/html");
    const metadata = headOnly ? doc.head : doc;
    const content = selector => metadata.querySelector(selector)?.getAttribute("content");
    const nodes = [...doc.querySelectorAll('script[type="application/ld+json"]')].flatMap(script => {
      const data = JSON.parse(script.textContent);
      return data["@graph"] || [data];
    });
    const crumbs = [...doc.querySelectorAll('nav[aria-label="مسیر صفحه"] a,nav[aria-label="مسیر صفحه"] [aria-current="page"]')]
      .map(el => ({ name: el.textContent.trim(), href: el.getAttribute("href") }));
    return {
      title: headOnly ? doc.head.querySelector("title")?.textContent : doc.title, heading: doc.querySelector("h1")?.textContent,
      description: content('meta[name="description"]'), ogTitle: content('meta[property="og:title"]'),
      ogDescription: content('meta[property="og:description"]'), ogImage: content('meta[property="og:image"]'),
      canonical: metadata.querySelector("link[rel=canonical]")?.getAttribute("href"), crumbs, nodes,
    };
  }, { html: await response.text(), headOnly });
  const [streamed, inHead] = await Promise.all([parse(google, false), parse(preview, true)]);
  for (const key of ["title", "description", "ogTitle", "ogDescription", "ogImage", "canonical"])
    assert.equal(streamed[key], inHead[key], "Googlebot and HTML-limited preview agree on " + key);
  return inHead;
}

async function editSeo(page, base, resource, id, fields) {
  const path = "/admin/" + resource + "/" + id;
  await page.goto(base + path);
  await page.locator(".search-result-editor summary").click();
  await page.getByLabel("عنوان سئو", { exact: true }).fill(fields.title);
  await page.getByLabel("توضیح سئو", { exact: true }).fill(fields.description);
  const preview = await page.locator(".search-snippet").innerText();
  if (fields.title) assert.ok(preview.includes(fields.title));
  if (fields.description) assert.ok(preview.includes(fields.description));
  const pending = page.waitForResponse(r => r.url() === base + "/api" + path && r.request().method() === "PUT");
  await page.getByRole("button", { name: resource === "articles" ? "ذخیره تغییرات" : "ذخیره خدمت", exact: true }).click();
  assert.equal((await pending).status(), 200);
}

function expectSearch(meta, title, description) {
  assert.equal(meta.title, title);
  assert.equal(meta.ogTitle, title);
  assert.equal(meta.description, description);
  assert.equal(meta.ogDescription, description);
}

function expectTrail(meta, base, names, paths) {
  const trails = meta.nodes.filter(node => node["@type"] === "BreadcrumbList");
  assert.equal(trails.length, 1);
  assert.deepEqual(trails[0].itemListElement, paths.map((path, i) => ({
    "@type": "ListItem", position: i + 1, name: names[i], item: base + path,
  })));
  assert.deepEqual(meta.crumbs, paths.map((path, i) => ({ name: names[i], href: i === paths.length - 1 ? null : path })));
  assert.equal(meta.canonical, base + paths.at(-1));
}

export async function contentSeoChecks({ page, base, check, article }) {
  const client = page.request;
  const headers = { Origin: base };
  for (const [path, title] of [["/blog", "مجله چاپ گیتی"], ["/contact", "ارتباط با چاپ گیتی"]]) {
    const meta = await crawlerPage(page, base + path);
    assert.equal(meta.title, title);
    assert.equal(meta.crumbs.at(-1).name, meta.heading);
    expectTrail(meta, base, ["خانه", meta.heading], ["/", path]);
    check(true, "existing brand and visible breadcrumb agree with crawler metadata at " + path);
  }

  const itemPath = "/blog/" + article.slug;
  const before = await crawlerPage(page, base + itemPath);
  const original = before.nodes.find(node => node["@type"] === "Article");
  assert.ok(original && !("author" in original) && !("image" in original));
  check(true, "Article omits a missing author and cover");

  const assetResponse = await client.post(base + "/api/admin/banner-assets", {
    headers: { ...headers, "Content-Type": "image/png" }, data: await readFile("frontend/app/apple-icon.png"),
  });
  assert.equal(assetResponse.status(), 201);
  const assetPath = (await assetResponse.json()).url;
  const apiUrl = base + "/api/admin/articles/" + article.id;
  const current = await (await client.get(apiUrl)).json();
  const author = "نویسنده آزمایشی";
  const update = await client.put(apiUrl, { headers, data: {
    ...current, authorName: author, coverAssetId: assetPath.split("/").at(-1), coverAlt: "جلد آزمایشی",
  } });
  assert.equal(update.status(), 200);

  const custom = { title: "عنوان ویژه برای نتایج جست‌وجو", description: "توضیح اختصاصی همان مقاله در نتایج جست‌وجو." };
  await editSeo(page, base, "articles", article.id, custom);
  const published = await (await client.get(base + "/api/public/articles/" + article.slug)).json();
  const meta = await crawlerPage(page, base + itemPath);
  expectSearch(meta, custom.title, custom.description);
  assert.equal(meta.heading, article.title);
  expectTrail(meta, base, ["خانه", "مجله چاپ گیتی", article.title], ["/", "/blog", itemPath]);
  const schema = meta.nodes.find(node => node["@type"] === "Article");
  assert.equal(schema.headline, article.title);
  assert.equal(schema.description, article.excerpt);
  assert.equal(schema.mainEntityOfPage, meta.canonical);
  assert.equal(schema.author.name, author);
  assert.equal(schema.datePublished, published.article.publishedAt);
  assert.equal(schema.dateModified, published.article.updatedAt);
  assert.equal(schema.publisher["@id"], base + "/#organization");
  assert.equal(schema.isPartOf["@id"], base + "/#website");
  assert.equal(schema.articleSection, published.article.category);
  check(true, "stored article overrides reach crawler HTML and Open Graph while Article describes the visible publication");

  const image = new URL(schema.image);
  assert.equal(image.href, meta.ogImage);
  assert.equal(image.origin, base);
  assert.equal(image.pathname, "/_next/image");
  assert.equal(image.searchParams.get("url"), assetPath);
  const cover = await client.get(image.href, { headers: { Accept: "image/webp", "User-Agent": "Googlebot-Image" } });
  assert.equal(cover.status(), 200);
  assert.match(cover.headers()["content-type"], /^image\//);
  const robots = await (await client.get(base + "/robots.txt")).text();
  const exclusions = [...robots.matchAll(/^Disallow:\s*(\S+)/gim)].map(m => m[1]);
  assert.ok(!exclusions.some(path => image.pathname.startsWith(path)));
  check(true, "published article cover is fetchable by an image crawler while API paths stay excluded");

  await editSeo(page, base, "articles", article.id, { title: "", description: "" });
  expectSearch(await crawlerPage(page, base + itemPath), article.title + " | چاپ گیتی", article.excerpt);
  check(true, "clearing both custom article fields restores its headline and excerpt in metadata");

  const renamedSlug = "browser-renamed-print-guide";
  const updatedArticle = await (await client.get(apiUrl)).json();
  const rename = await client.put(apiUrl, { headers, data: { ...updatedArticle, slug: renamedSlug } });
  assert.equal(rename.status(), 200);
  await page.goto(base + itemPath);
  await page.waitForURL(base + "/blog/" + renamedSlug);
  const renamed = await crawlerPage(page, base + "/blog/" + renamedSlug);
  assert.equal(renamed.canonical, base + "/blog/" + renamedSlug);
  const sitemap = await (await client.get(base + "/sitemap.xml")).text();
  assert.ok(sitemap.includes("<loc>" + renamed.canonical + "</loc>") && !sitemap.includes("<loc>" + base + itemPath + "</loc>"));
  check(true, "previous article URL opens its renamed publication and only the canonical slug appears in the sitemap");

  const { services } = await (await client.get(base + "/api/public/bootstrap")).json();
  const booklet = services.find(s => s.slug === "booklet-printing");
  const ordinary = services.find(s => s.slug !== "booklet-printing");
  for (const service of [ordinary, booklet]) {
    const path = "/services/" + service.slug;
    const updated = { title: "راهنمای " + service.title, description: "توضیح ویژه برای " + service.title };
    await editSeo(page, base, "services", service.id, updated);
    const meta = await crawlerPage(page, base + path);
    expectSearch(meta, updated.title, updated.description);
    assert.equal(meta.heading, service.title);
    expectTrail(meta, base, ["خانه", "خدمات چاپ و نشر", service.title], ["/", "/services", path]);
    assert.ok(!meta.nodes.some(node => node["@type"] === "Article"));
    check(true, "service editor overrides drive public metadata with accurate breadcrumbs at " + path);
    await editSeo(page, base, "services", service.id, { title: "", description: "" });
    expectSearch(await crawlerPage(page, base + path), service.title + " | چاپ گیتی", service.description || service.subtitle);
    check(true, "service fields can be cleared independently of primary content at " + path);
  }
}
