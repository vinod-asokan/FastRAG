"""Builds ../technical-design.pdf from technical-design.md.

Needs Python 3, pypdf, pandoc and Google Chrome. Set CHROME if Chrome isn't on the PATH as google-chrome.
"""
import os, re, subprocess, tempfile
from pathlib import Path
from pypdf import PdfReader
from diagrams import draw_all

here = Path(__file__).resolve().parent
output = here.parent / "technical-design.pdf"


def pages_of(pdf):
    """The page of every heading, by its anchor."""
    reader = PdfReader(pdf)
    return {name.lstrip("/"): reader.get_destination_page_number(target) + 1 for name, target in reader.named_destinations.items()}


def print_pdf(html):
    page = here / ".build.html"
    page.write_text(html, encoding="utf-8")
    try:
        with tempfile.TemporaryDirectory() as profile:
            subprocess.run([os.environ.get("CHROME", "google-chrome"), "--headless", "--no-sandbox", "--disable-gpu", f"--user-data-dir={profile}",
                            "--no-pdf-header-footer", "--generate-pdf-document-outline", f"--print-to-pdf={output}", page.as_uri()],
                           check=True, capture_output=True)
    finally:
        page.unlink()


draw_all()
html = subprocess.run(["pandoc", here / "technical-design.md", "--from", "markdown-smart", "--to", "html5", "--toc", "--toc-depth=2", "--no-highlight",
                       "--template", here / "template.html"], check=True, capture_output=True, text=True, encoding="utf-8").stdout
html = re.sub(r"<colgroup>.*?</colgroup>", "", html, flags=re.S)  # Columns fit their contents instead.
print_pdf(html)  # The first pass finds the page numbers for the contents list.
numbers = pages_of(output)
contents = re.search(r"<nav>.*?</nav>", html, re.S).group()
numbered = re.sub(r'(<a href="#([^"]+)"[^>]*>)(.*?)</a>', lambda m: f'{m[1]}<span>{m[3]}</span><span class="page">{numbers[m[2]]}</span></a>', contents, flags=re.S)
print_pdf(html.replace(contents, numbered))
assert pages_of(output) == numbers, "The page numbers moved. Give the contents list a fixed length."
print(f"{output}: {len(PdfReader(output).pages)} pages")
