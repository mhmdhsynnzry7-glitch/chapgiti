"use client";

type Props = {
  title: string; description: string; path: string; titleInput: string; descriptionInput: string;
  custom?: { title: string; description: string; update: (title: string, description: string) => void };
};
export default function SearchResultEditor({ title, description, path, titleInput, descriptionInput, custom }: Props) {
  return <details className="search-result-editor"><summary>نمایش در نتایج جست‌وجو</summary>
    <div className="search-snippet"><bdi dir="ltr">{path}</bdi><strong>{custom?.title || title}</strong><p>{custom?.description || description}</p></div>
    {custom ? <div className="form-grid"><label className="field">عنوان سئو<input name="seoTitle" maxLength={100} value={custom.title} onChange={e => custom.update(e.target.value,custom.description)}/></label>
      <label className="field full">توضیح سئو<textarea name="seoDescription" maxLength={180} value={custom.description} onChange={e => custom.update(custom.title,e.target.value)}/></label></div> :
      <><p>عنوان و توضیح از اطلاعات اصلی این صفحه گرفته می‌شوند.</p><div className="heading-actions">
        <button className="button button-outline button-sm" type="button" onClick={() => document.getElementById(titleInput)?.focus()}>ویرایش عنوان نتیجه</button>
        <button className="button button-outline button-sm" type="button" onClick={() => document.getElementById(descriptionInput)?.focus()}>ویرایش توضیح نتیجه</button>
      </div></>}
  </details>;
}
