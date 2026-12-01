import { BookOpen } from "lucide-react";
import { formatToman } from "@/lib/money";
import { money } from "@/lib/pricing";

export type Calculation = {
  unitBeforeDiscount: number; unit: number; discountPercent: number;
  subtotal: number; total: number; spine: number;
};
export default function EstimateSummary({ result, cut, quantity, booklet = false }: {
  result: Calculation; cut?: string; quantity: number; booklet?: boolean;
}) {
  const unit = booklet ? "جزوه" : "جلد";
  return <div className="result-values">
    <dl className="price-summary">
      <div><dt>{booklet ? "قطع جزوه" : "قطع کتاب"}</dt><dd>{cut}</dd></div>
      <div><dt>تیراژ</dt><dd>{money(quantity)} {unit}</dd></div>
      <div><dt>قیمت هر {unit} قبل از تخفیف</dt><dd>{formatToman(result.unitBeforeDiscount)}</dd></div>
      <div><dt>قیمت هر {unit} بعد از تخفیف</dt><dd>{formatToman(result.unit)}</dd></div>
      <div><dt>تخفیف تیراژ</dt><dd>{money(result.discountPercent)}٪</dd></div>
      <div><dt>جمع مبلغ مشمول تخفیف</dt><dd>{formatToman(result.subtotal)}</dd></div>
      <div><dt>مبلغ نهایی</dt><dd><strong>{formatToman(result.total)}</strong></dd></div>
    </dl>
    <div className="spine-estimate"><BookOpen size={16}/>عطف تقریبی: <b>{money(result.spine)} میلی‌متر</b></div>
  </div>;
}
