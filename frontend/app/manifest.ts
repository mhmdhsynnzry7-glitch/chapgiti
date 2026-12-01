import type { MetadataRoute } from "next";

export default function manifest(): MetadataRoute.Manifest {
  const symbol = "/brand/chap-giti-symbol.png";
  return {
    id: "/",
    name: "چاپ گیتی",
    short_name: "چاپ گیتی",
    start_url: "/",
    scope: "/",
    lang: "fa",
    dir: "rtl",
    display: "standalone",
    background_color: "#fffdf8",
    theme_color: "#183746",
    icons: [
      { src: "/_next/image?url=" + encodeURIComponent(symbol) + "&w=192&q=75", sizes: "192x192" },
      { src: symbol, sizes: "512x512", type: "image/png" },
      { src: "/apple-icon.png", sizes: "180x180", type: "image/png" },
    ],
  };
}
