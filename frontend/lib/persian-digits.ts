/** Localize display text only. Keep IDs, file names and clipboard payloads intact. */
export function displayDigits(value: string | number) {
  return String(value).replace(/[0-9٠-٩]/g, digit =>
    String.fromCharCode(0x6f0 + (digit.charCodeAt(0) & 15)));
}
export function normalizeDigits(value: string) {
  return value.replace(/[۰-۹٠-٩]/g, digit => String(digit.charCodeAt(0) & 15));
}

export const displayDecimal=(value: string | number)=>displayDigits(value).replace(".", "٫");
export const normalizeDecimal=(value:string)=>normalizeDigits(value).replace("٫",".");
