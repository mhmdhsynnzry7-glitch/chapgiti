const brandName = "چاپ گیتی";
const brandInTitle = /چاپ[\s\u200c]+گ[یي]ت[یي]/u;
const brandSuffix = /\s*[|｜–—·•-]\s*چاپ[\s\u200c]+گ[یي]ت[یي]\s*$/u;

export type SearchOverrides = { seoTitle?: string | null; seoDescription?: string | null };

export function searchText(title: string, description?: string | null, overrides?: SearchOverrides) {
  const customTitle = overrides?.seoTitle?.trim();
  const fallbackTitle = title.trim() || brandName;
  let resolvedTitle = customTitle || fallbackTitle;
  // Remove only redundant branding suffixes. A brand mention in the editorial wording is meaningful.
  while (brandSuffix.test(resolvedTitle)) {
    const withoutSuffix = resolvedTitle.replace(brandSuffix, "").trimEnd();
    if (!brandInTitle.test(withoutSuffix)) break;
    resolvedTitle = withoutSuffix;
  }
  if (!customTitle && !brandInTitle.test(resolvedTitle)) resolvedTitle += " | " + brandName;
  return {
    title: resolvedTitle,
    description: overrides?.seoDescription?.trim() || description?.trim() || fallbackTitle,
  };
}
