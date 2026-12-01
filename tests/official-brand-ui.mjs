import assert from "node:assert/strict";
import { mkdir, readFile } from "node:fs/promises";
import path from "node:path";

const logo = "/brand/chap-giti-logo.png";
const symbol = "/brand/chap-giti-symbol.png";

async function renderedImage(locator, source, ratio) {
  await locator.scrollIntoViewIfNeeded();
  const result = await locator.evaluate(async image => {
    await image.decode();
    const url = new URL(image.currentSrc);
    const box = image.getBoundingClientRect();
    return {
      url: url.href,
      source: url.pathname === "/_next/image" ? url.searchParams.get("url") : url.pathname,
      ratio: box.width / box.height,
      fit: getComputedStyle(image).objectFit,
      visible: image.naturalWidth > 0 && box.width >= 24 && box.left >= -1 && box.right <= innerWidth + 1,
    };
  });
  assert.equal(result.source, source);
  assert.equal(result.fit, "contain");
  assert.ok(result.visible && Math.abs(result.ratio - ratio) < 0.02);
  return result.url;
}

export async function officialBrandChecks({ browser, page: member, base, check }) {
  const evidence = process.env.CHAP_BROWSER_EVIDENCE || ".qa/official-brand";
  await mkdir(evidence, { recursive: true });
  const guest = await browser.newContext({ deviceScaleFactor: 2 });
  await guest.route("**/*", route => new URL(route.request().url()).origin === base ? route.continue() : route.abort());
  try {
    const page = await guest.newPage();
    await page.goto(base);
    const response = await guest.request.get(base, { headers: { "User-Agent": "Googlebot" } });
    assert.equal(response.status(), 200);
    const head = await page.evaluate(html => {
      const doc = new DOMParser().parseFromString(html, "text/html");
      const links = rel => [...doc.head.querySelectorAll('link[rel="' + rel + '"]')].map(link => link.getAttribute("href"));
      const nodes = [...doc.querySelectorAll('script[type="application/ld+json"]')].flatMap(script => {
        const data = JSON.parse(script.textContent);
        return data["@graph"] || [data];
      });
      return { icons: links("icon"), apple: links("apple-touch-icon"), canonical: links("canonical"), nodes };
    }, await response.text());
    assert.equal(head.icons.length, 1);
    assert.equal(new URL(head.icons[0], base).pathname, "/favicon.ico");
    assert.equal(head.apple.length, 1);
    assert.equal(new URL(head.apple[0], base).pathname, "/apple-icon.png");
    assert.deepEqual(head.canonical.map(url => new URL(url).href), [base + "/"]);
    check(true, "Googlebot receives one official favicon, one Apple icon and the original homepage canonical in HTML");
    const organization = head.nodes.find(node => node["@type"] === "Organization");
    const website = head.nodes.find(node => node["@type"] === "WebSite");
    assert.equal(organization.logo, base + logo);
    assert.equal(website.image, organization.logo);
    assert.equal(website.publisher["@id"], organization["@id"]);
    assert.equal(website.name, organization.name);
    assert.equal(new URL(website.url).origin, base);
    check(true, "Organization and WebSite identify the same official logo and publisher on the canonical origin");

    const redirects = await guest.request.get(base + "/favicon.svg", { maxRedirects: 0 });
    assert.equal(redirects.status(), 308);
    assert.equal(new URL(redirects.headers().location, base).href, base + "/favicon.ico");
    check(true, "the previous favicon URL permanently redirects to the official icon");
    const files = [
      [head.icons[0], "frontend/app/favicon.ico", /^image\/(x-icon|vnd\.microsoft\.icon)/],
      [head.apple[0], "frontend/app/apple-icon.png", /^image\/png/],
      [logo, "frontend/public" + logo, /^image\/png/],
      [symbol, "frontend/public" + symbol, /^image\/png/],
    ];
    for (const agent of ["Googlebot", "Googlebot-Image"]) {
      const headers = { "User-Agent": agent };
      const robots = await (await guest.request.get(base + "/robots.txt", { headers })).text();
      assert.deepEqual([...robots.matchAll(/^User-agent:\s*(.+)$/gim)].map(match => match[1].trim()), ["*"]);
      assert.match(robots, /^Allow:\s*\/$/m);
      const exclusions = [...robots.matchAll(/^Disallow:\s*(\S+)/gim)].map(match => match[1]);
      for (const [url, file, mime] of files) {
        const asset = new URL(url, base);
        assert.equal(asset.origin, base);
        assert.ok(!exclusions.some(prefix => asset.pathname.startsWith(prefix)), asset.pathname + " allowed by robots");
        const result = await guest.request.get(asset.href, { headers, maxRedirects: 0 });
        assert.equal(result.status(), 200);
        assert.match(result.headers()["content-type"], mime);
        assert.doesNotMatch(result.headers()["x-robots-tag"] || "", /noindex|noimageindex|none/i);
        assert.ok((await result.body()).equals(await readFile(file)), "asset content matches " + asset.pathname);
      }
      check(true, agent + " can anonymously fetch every official asset byte-for-byte under the production indexing policy");
    }

    const originalBytes = (await readFile("frontend/public" + logo)).length;
    for (const width of [1440, 768, 390, 320]) {
      await page.setViewportSize({ width, height: width > 800 ? 1000 : 844 });
      await page.emulateMedia({ colorScheme: width >= 768 ? "light" : "dark" });
      for (const surface of ["header", "footer"]) {
        const brand = page.locator(surface + " .brand");
        const source = await renderedImage(brand.locator(".brand-logo"), logo, 4 / 3);
        assert.match(await brand.getAttribute("aria-label"), /صفحه اصلی/);
        if (width === 1440 || width === 390) {
          const url = new URL(source);
          assert.equal(url.origin, base);
          assert.equal(url.pathname, "/_next/image");
          const response = await guest.request.get(source, { headers: { Accept: "image/webp" } });
          assert.equal(response.status(), 200);
          assert.match(response.headers()["content-type"], /^image\/webp/);
          const bytes = (await response.body()).length;
          check(bytes > 0 && bytes < originalBytes,
            surface + " at " + width + "px receives an optimized logo (" + bytes + " bytes)");
          await brand.screenshot({ path: path.join(evidence, "brand-" + surface + "-" + width + ".png") });
        }
      }
      check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1),
        "header and footer render the complete logo at its native ratio without overflow at " + width + "px");
    }
    for (const [route, selector] of [
      ["/customer", ".entry-visual"], ["/customer?mode=register", ".entry-visual"],
      ["/customer/forgot-password", ".entry-visual"], ["/admin/login", ".admin-login"],
    ]) {
      await page.goto(base + route);
      await renderedImage(page.locator(selector + " .brand-symbol"), symbol, 1);
      check(true, "official symbol renders in the unauthenticated form " + route);
    }
    for (const width of [1440, 390]) {
      await member.setViewportSize({ width, height: 900 });
      await member.goto(base + "/account");
      await renderedImage(member.locator(".account-welcome .brand-symbol"), symbol, 1);
      await member.goto(base + "/admin");
      if (width === 390) {
        await renderedImage(member.locator(".admin-topbar .brand-symbol"), symbol, 1);
        await member.getByRole("button", { name: "منوی مدیریت", exact: true }).click();
      }
      const rail = member.locator(".admin-sidebar:visible .rail-brand");
      await renderedImage(rail.locator(".brand-symbol"), symbol, 1);
      await rail.screenshot({ path: path.join(evidence, "brand-admin-" + width + ".png") });
      check(true, "independent customer and admin panels show the official symbol at " + width + "px");
    }
  } finally {
    await guest.close();
  }
}
