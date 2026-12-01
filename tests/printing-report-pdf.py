"""Verify the synthetic printing-report PDFs emitted by ChapGiti.AuthenticationTests.

Set CHAP_ORDER_EVIDENCE to an existing private test-output directory for the .NET
test run. Run this script against that directory with pypdf installed in the QA
environment. It reads PDFs locally and does not require a server or database.
"""
import re
import sys
import unicodedata
from pathlib import Path
from pypdf import PdfReader


def normalized_text(page):
    digits = str.maketrans("۰۱۲۳۴۵۶۷۸۹", "0123456789")
    return unicodedata.normalize("NFKC", page.extract_text()).translate(digits)


def embedded_font(page):
    for reference in page["/Resources"]["/Font"].get_object().values():
        font = reference.get_object()
        if font.get("/Subtype") == "/Type3" and "Vazirmatn" in str(font.get("/FontDescriptor", {}).get("/FontName", "")):
            glyphs = font.get("/CharProcs", {})
            if glyphs and font.get("/ToUnicode") and any(entry.get_object().get_data() for entry in glyphs.values()):
                return True
        for descendant in font.get("/DescendantFonts", []):
            descriptor = descendant.get_object()["/FontDescriptor"].get_object()
            if "Vazirmatn" in str(descriptor.get("/FontName", "")) and any(key in descriptor for key in ("/FontFile", "/FontFile2", "/FontFile3")):
                return True
    return False


def verify(folder):
    for filename, printing_orders in [("printing-empty.pdf", 0), ("printing-orders-sample.pdf", 72)]:
        reader = PdfReader(folder / filename)
        texts = [normalized_text(page) for page in reader.pages]
        assert all(abs(float(p.mediabox.width)-842) < 3 and abs(float(p.mediabox.height)-595) < 3 for p in reader.pages)
        assert all(embedded_font(page) for page in reader.pages)
        assert all("صفحه" in text for text in texts)
        codes = [int(code) for text in texts for code in re.findall(r"GITI-([0-9]{5})", text)]
        assert len(codes) == printing_orders and set(codes) == set(range(21000, 21000+printing_orders))
        if printing_orders:
            assert len(texts) > 1 and all("GITI-" in text for text in texts)
            # PDF extractors may return visual ordering for a Persian numeral in an RTL run.
            assert "1800" in texts[0] or "0081" in texts[0]
        else:
            assert len(texts) == 1
        print(f"PASS {filename}: {len(texts)} numbered A4 landscape pages, embedded font, {len(codes)} printing orders")


if __name__ == "__main__":
    verify(Path(sys.argv[1]).resolve(strict=True))
