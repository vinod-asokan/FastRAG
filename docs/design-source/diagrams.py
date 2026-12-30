"""Draws the diagrams in diagrams/. Run by build.py."""
from html import escape
from pathlib import Path

BLUE, INK, GREY, LINE = "#0b5cad", "#1b2430", "#5b6675", "#9aa6b5"
FILL = {"app": "#e8f1fb", "ext": "#f1f3f6", "stop": "#fdf0e6", "good": "#e7f5ec"}
EDGE = {"app": BLUE, "ext": LINE, "stop": "#c4651a", "good": "#2b8a4b"}


class Drawing:
    def __init__(self, width, height, label):
        self.size, self.label, self.parts = (width, height), label, []

    def box(self, x, y, w, h, title, lines=(), kind="app"):
        self.parts.append(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="7" fill="{FILL[kind]}" stroke="{EDGE[kind]}" stroke-width="1.3"/>')
        top = y + h / 2 - (len(lines) * 15) / 2 + 5
        self.text(x + w / 2, top, title, bold=True)
        for i, line in enumerate(lines):
            self.text(x + w / 2, top + 16 + i * 15, line, size=11, colour=GREY)

    def text(self, x, y, text, size=13, bold=False, colour=INK, anchor="middle"):
        self.parts.append(f'<text x="{x}" y="{y}" font-size="{size}" font-weight="{600 if bold else 400}" fill="{colour}" text-anchor="{anchor}">{escape(text)}</text>')

    def arrow(self, *points, both=False, dashed=False):
        path = "M" + " L".join(f"{x},{y}" for x, y in points)
        self.parts.append(f'<path d="{path}" fill="none" stroke="{GREY}" stroke-width="1.4" marker-end="url(#a)"'
                          + (' marker-start="url(#b)"' if both else "") + (' stroke-dasharray="4 3"' if dashed else "") + "/>")

    def line(self, *points):
        self.parts.append(f'<path d="M{" L".join(f"{x},{y}" for x, y in points)}" fill="none" stroke="{GREY}" stroke-width="1.4"/>')

    def frame(self, x, y, w, h, title):
        self.parts.append(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="10" fill="none" stroke="{LINE}" stroke-dasharray="5 4"/>')
        self.text(x + 12, y + 19, title, size=11, colour=GREY, anchor="start")

    def save(self, name):
        w, h = self.size
        Path(__file__).with_name("diagrams").joinpath(name + ".svg").write_text(
            f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" role="img" aria-label="{escape(self.label)}" font-family="Liberation Sans, Arial, sans-serif">'
            '<defs><marker id="a" viewBox="0 0 8 8" refX="7" refY="4" markerWidth="7" markerHeight="7" orient="auto"><path d="M0,0 L8,4 L0,8 z" fill="#5b6675"/></marker>'
            '<marker id="b" viewBox="0 0 8 8" refX="1" refY="4" markerWidth="7" markerHeight="7" orient="auto"><path d="M8,0 L0,4 L8,8 z" fill="#5b6675"/></marker></defs>'
            + "".join(self.parts) + "</svg>", encoding="utf-8")


def overview():
    d = Drawing(720, 380, "The browser talks to the FastRAG app, which talks to Ollama, to Qdrant and to files on disk")
    d.frame(8, 8, 704, 364, "Your computer")
    d.box(24, 150, 104, 70, "Browser", ["the web page"], "ext")
    d.frame(158, 40, 352, 316, "FastRAG app (.NET 10), port 5246")
    d.box(174, 72, 320, 46, "Blazor components", ["Home, DocumentPanel, ChatPanel, AgentPanel"])
    d.box(174, 156, 150, 60, "DocumentService", ["adds PDFs, with", "the Reading code"])
    d.box(344, 156, 150, 60, "AgentTeam", ["Sentry, Scout,", "Scribe, Arbiter"])
    d.box(174, 270, 98, 54, "Store", ["text, words"])
    d.box(285, 270, 98, 54, "QdrantIndex", ["vectors"])
    d.box(396, 270, 98, 54, "OllamaService", ["models"])
    d.box(552, 72, 148, 72, "Data folder", ["fastrag.db (SQLite)", "pdfs folder"], "ext")
    d.box(552, 170, 148, 72, "Qdrant", ["vector database", "port chosen at start"], "ext")
    d.box(552, 266, 148, 80, "Ollama, port 11434", ["Qwen3.5 2B or 4B", "nomic-embed-text"], "ext")
    d.arrow((128, 185), (143, 185), (143, 95), (174, 95), both=True)
    d.arrow((249, 118), (249, 156)); d.arrow((419, 118), (419, 156))
    d.line((249, 216), (249, 243)); d.line((419, 216), (419, 243)); d.line((223, 243), (445, 243))
    for x in (223, 334, 445): d.arrow((x, 243), (x, 270))
    d.arrow((494, 306), (552, 306))
    d.arrow((334, 324), (334, 334), (524, 334), (524, 206), (552, 206))
    d.arrow((223, 324), (223, 344), (537, 344), (537, 108), (552, 108))
    d.save("overview")


def adding():
    d = Drawing(720, 120, "Five steps from a PDF file to searchable passages")
    steps = [("1 Read", ["text, tables, scans", "and pictures"]), ("2 Clean", ["drop repeated", "headers, footers"]), ("3 Split", ["passages of up to", "900 characters"]),
             ("4 Embed", ["768 numbers", "per passage"]), ("5 Store", ["text in SQLite,", "vectors in Qdrant"])]
    for i, (title, lines) in enumerate(steps):
        d.box(6 + i * 144, 20, 124, 80, title, lines)
        if i: d.arrow((6 + i * 144 - 20, 60), (6 + i * 144, 60))
    d.save("adding")


def answering():
    d = Drawing(720, 350, "A question passes through Sentry, Scout, Scribe and Arbiter, and can stop at each of them")
    d.box(6, 40, 96, 66, "Question", ["as typed"], "ext")
    agents = [("Sentry", ["rules, then model"], "clear question"), ("Scout", ["plan, search, judge"], "passages, quotes"), ("Scribe", ["model writes"], "claims"), ("Arbiter", ["code, then model"], None)]
    for i, (name, lines, out) in enumerate(agents):
        x = 136 + i * 148
        d.box(x, 40, 116, 66, name, lines)
        d.arrow((x - 32 if i else 102, 73), (x, 73))
        if out: d.text(x + 132, 30, out, size=11, colour=GREY)
        d.arrow((x + 58, 106), (x + 58, 178))
    stops = [("Blocked", ["attack, no text", "or too long"]), ("Not found", ["no passage", "at all"]), ("Not found", ["passages don't", "answer it"]), ("Not found", ["no claim was", "confirmed"])]
    for i, (name, lines) in enumerate(stops): d.box(136 + i * 148, 178, 116, 66, name, lines, "stop")
    d.arrow((696, 73), (708, 73), (708, 303), (696, 303))
    d.box(136, 276, 560, 56, "Answer", ["confirmed claims with file and page, conclusions shown apart"], "good")
    d.save("answering")


def scout():
    d = Drawing(720, 180, "Scout plans, searches, judges, and then stops or acts again")
    d.box(6, 10, 100, 66, "Plan", ["model lists", "up to 4 facts"])
    d.box(134, 10, 108, 66, "Search", ["by meaning", "and by words"])
    d.box(270, 10, 132, 66, "Judge", ["model quotes", "each fact"])
    d.box(430, 10, 132, 66, "All quotes real?", ["code looks for them", "in the passages"])
    d.box(604, 10, 110, 66, "Done", ["passages and", "lines to Scribe"], "good")
    d.box(270, 120, 292, 48, "Act: search in other words, or open a page", ["chosen by the model"])
    d.arrow((106, 43), (134, 43)); d.arrow((242, 43), (270, 43)); d.arrow((402, 43), (430, 43)); d.arrow((562, 43), (604, 43)); d.text(582, 35, "yes", 11, colour=GREY)
    d.arrow((496, 76), (496, 120)); d.text(504, 102, "no", 11, colour=GREY, anchor="start")
    d.arrow((336, 120), (336, 76)); d.text(328, 102, "new passages", 11, colour=GREY, anchor="end")
    d.arrow((562, 144), (636, 144), (636, 76)); d.text(644, 116, "nothing new,",11, colour=GREY, anchor="start"); d.text(644, 130, "or round 3", 11, colour=GREY, anchor="start")
    d.save("scout")


def arbiter():
    d = Drawing(720, 300, "Arbiter runs three code checks and then asks the model about a fact or a conclusion")
    checks = [(10, 128, "1 Has a source?", ["code"]), (164, 128, "2 Numbers known?", ["code"]), (318, 128, "3 Mostly a quote?", ["code"]), (472, 238, "4 Supported?", ["fact: is it on the page? (model)", "conclusion: does it follow? (model)"])]
    for i, (x, w, title, lines) in enumerate(checks):
        d.box(x, 108, w, 68, title, lines)
        if i: d.arrow((x - 26, 142), (x, 142)); d.text(x - 14, 134, "no" if i == 3 else "yes", 10, colour=GREY)
    d.box(164, 16, 546, 44, "Claim kept", kind="good")
    d.box(10, 230, 700, 44, "Claim removed, and the sidebar says why", kind="stop")
    for x, t in ((74, "no"), (228, "no"), (382, "number swapped"), (591, "no or unclear")):
        d.arrow((x, 176), (x, 230)); d.text(x + 8, 206, t, 11, colour=GREY, anchor="start")
    for x in (382, 591):
        d.arrow((x, 108), (x, 60)); d.text(x + 8, 88, "yes", 11, colour=GREY, anchor="start")
    d.save("arbiter")


def tables():
    d = Drawing(720, 230, "Four SQLite tables and one Qdrant collection")
    def table(x, y, w, name, rows, kind="app"):
        h = 30 + 16 * len(rows)
        d.parts.append(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="6" fill="{FILL[kind]}" stroke="{EDGE[kind]}" stroke-width="1.3"/>')
        d.text(x + 12, y + 19, name, bold=True, anchor="start")
        for i, row in enumerate(rows): d.text(x + 12, y + 37 + 16 * i, row, size=11, colour=GREY, anchor="start")
    table(6, 20, 190, "documents", ["id", "name", "hash (unique)", "pages, selected", "reader (version)"])
    table(262, 20, 200, "passages", ["id", "document_id", "page", "text"])
    table(528, 20, 186, "passage_words (FTS5)", ["rowid = passages.id", "text, as an index of words"])
    table(6, 158, 190, "settings", ["key, value"], "ext")
    d.arrow((262, 76), (196, 76)); d.text(229, 68, "belongs to", 10, colour=GREY)
    d.arrow((462, 52), (528, 52)); d.text(495, 44, "triggers", 10, colour=GREY)
    table(262, 158, 452, "passages-nomic-embed-text (a Qdrant collection)", ["id = passages.id", "vector: 768 numbers", ], "good")
    d.text(500, 195, "document = documents.id", 11, colour=GREY, anchor="start")
    d.arrow((362, 158), (362, 114)); d.text(372, 140, "same id", 10, colour=GREY, anchor="start")
    d.save("tables")


def draw_all():
    for draw in (overview, adding, answering, scout, arbiter, tables): draw()
