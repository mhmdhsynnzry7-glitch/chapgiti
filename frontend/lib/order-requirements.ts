export const orderServices = {
  "book-printing":"چاپ کتاب", "booklet-printing":"چاپ جزوه", "publishing":"چاپ و خدمات نشر", "cover-design":"چاپ و طراحی جلد",
  "page-layout":"چاپ و صفحه‌آرایی", "catalog-printing":"کاتالوگ و نشریه",
} as const;
export const optionalOrderPdfs = Object.fromEntries(Object.keys(orderServices).map(key=>[key,false]));

export function orderServiceLabel(code?: string) {
  return code && Object.hasOwn(orderServices, code)
    ? orderServices[code as keyof typeof orderServices] : "خدمت ثبت‌شده ناشناخته است";
}

export type ServiceFilePolicy = {
  serviceCode: string;
  label: string;
  allowedExtensions: string[];
  preferredExtension: string;
  minimumFiles: number;
  maximumFiles: number;
  maximumFileBytes: number;
  maximumTotalBytes: number;
  requiredDocumentRoles: string[];
  singleArchiveAllowed: boolean;
  finalProductionRequirements: string[];
};
