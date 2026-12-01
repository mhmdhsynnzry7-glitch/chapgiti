"use client";
import { searchText } from "@/lib/search-text";

type Props = {
  title: string; description: string; path: string; titleInput: string; descriptionInput: string;
  custom: { title: string; description: string; update: (title: string, description: string) => void };
};

export default function SearchResultEditor({ title, description, path, titleInput, descriptionInput, custom }: Props) {
  const preview = searchText(title, description, { seoTitle: custom.title, seoDescription: custom.description });
  return <details className="search-result-editor">
    <summary>نمایش در نتایج جست‌وجو</summary>
    <div className="search-snippet"><bdi dir="ltr">{path}</bdi><strong>{preview.title}</strong><p>{preview.description}</p></div>
    <p>با خالی گذاشتن هر فیلد، عنوان یا توضیح اصلی صفحه برای آن استفاده می‌شود.</p>
    <div className="form-grid">
      <div className="field">
        <label htmlFor={titleInput + "-seo"}>عنوان سئو</label>
        <input id={titleInput + "-seo"} name="seoTitle" maxLength={100} value={custom.title} onChange={e => custom.update(e.target.value, custom.description)} />
      </div>
      <div className="field full">
        <label htmlFor={descriptionInput + "-seo"}>توضیح سئو</label>
        <textarea id={descriptionInput + "-seo"} name="seoDescription" maxLength={180} value={custom.description} onChange={e => custom.update(custom.title, e.target.value)} />
      </div>
    </div>
    <div className="heading-actions">
      <button className="button button-outline button-sm" type="button" onClick={() => document.getElementById(titleInput)?.focus()}>ویرایش عنوان اصلی</button>
      <button className="button button-outline button-sm" type="button" onClick={() => document.getElementById(descriptionInput)?.focus()}>ویرایش توضیح اصلی</button>
    </div>
  </details>;
}
