import { origin, indexed } from "./server";
import { searchText, type SearchOverrides } from "./search-text";

export function seo(title: string, description: string, path: string, overrides?: SearchOverrides) {
  const text = searchText(title, description, overrides);
  const url = new URL(path, origin()).href;
  return {
    title: { absolute: text.title },
    description: text.description,
    alternates: { canonical: url },
    robots: { index: indexed(), follow: indexed() },
    openGraph: {
      ...text,
      url,
      locale: "fa_IR",
      type: "website",
      images: [origin() + "/og.png"],
    },
  };
}
