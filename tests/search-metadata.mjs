import assert from "node:assert/strict";
import { test } from "node:test";
import { searchText } from "../frontend/lib/search-text.ts";

const cases = [
  ["ordinary content gets one brand suffix", "انتخاب کاغذ", "راهنمای کاغذ", {}, "انتخاب کاغذ | چاپ گیتی", "راهنمای کاغذ"],
  ["existing brand in page wording is sufficient", "ارتباط با چاپ گیتی", "تماس", {}, "ارتباط با چاپ گیتی", "تماس"],
  ["a repeated suffix is stripped even with mixed separators", "مجله چاپ گیتی | چاپ گیتی — چاپ گیتی", "مجله", {}, "مجله چاپ گیتی", "مجله"],
  ["an intentional single brand suffix survives", "خدمات | چاپ گیتی", "خدمات ما", {}, "خدمات | چاپ گیتی", "خدمات ما"],
  ["Arabic yeh and a half-space are recognized", "مجله چاپ‌گيتي", "خبر", {}, "مجله چاپ‌گيتي", "خبر"],
  ["custom title is complete and independent of description", "چاپ جزوه", "توضیح خدمت", { seoTitle: "  چاپ جزوه برای کلاس  " }, "چاپ جزوه برای کلاس", "توضیح خدمت"],
  ["custom description is independent of title", "چاپ جزوه", "توضیح", { seoDescription: "  مشخصات چاپ جزوه  " }, "چاپ جزوه | چاپ گیتی", "مشخصات چاپ جزوه"],
  ["duplicate legacy branding in custom titles is fixed", "نام", "خلاصه", { seoTitle: "راهنمای چاپ گیتی – چاپ گیتی" }, "راهنمای چاپ گیتی", "خلاصه"],
  ["blank overrides fall back to content", "عنوان", " خلاصه ", { seoTitle: " ", seoDescription: "  " }, "عنوان | چاپ گیتی", "خلاصه"],
  ["empty description falls back to actual title", "عنوان", null, { seoTitle: null }, "عنوان | چاپ گیتی", "عنوان"],
  ["empty site defaults still produce useful metadata", " ", " ", {}, "چاپ گیتی", "چاپ گیتی"],
];
for (const [label, title, description, custom, expectedTitle, expectedDescription] of cases) {
  test(label, () => {
    assert.deepEqual(searchText(title, description, custom), { title: expectedTitle, description: expectedDescription });
  });
}
