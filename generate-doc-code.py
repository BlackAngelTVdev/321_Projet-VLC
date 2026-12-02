"""Render the technical PDFs of Doc/code from their JSON sources.

Usage: python3 generate-doc-code.py

Each document is a JSON file sitting next to the PDF it produces:
Doc/code/09-import-dossiers.json becomes Doc/code/09-import-dossiers.pdf.
The JSON holds the whole text, so changing a sentence never touches Python;
this script only formats the blocks with groff -ms.

Document shape:

    {
      "issue": 9,
      "title": "Documentation technique — Issue #9 (US1)",
      "subtitle": "Dossiers locaux : importer et gérer les emplacements",
      "author": "Bitruisseau — ProjetVlc",
      "stack": ".NET 8 — Avalonia 11.3.22 — branche …",
      "date": "2 décembre 2026",
      "blocks": [
        {"type": "h1", "text": "1. Objet du document"},
        {"type": "h2", "text": "5.1 Sélection des dossiers"},
        {"type": "p", "text": "…"},
        {"type": "items", "items": [["A1 — …", "…"]]},
        {"type": "bullets", "items": ["…"]},
        {"type": "code", "text": "…", "caption": "MusicLibrary.cs, Refresh"}
      ]
    }

Only "title" and "blocks" are required. The JSON sources are not tracked by
Git, like the PDFs: Doc/code/ is ignored (see AGENTS.md §7).
"""

import json
import pathlib
import subprocess
import tempfile
import textwrap

OUT = pathlib.Path(__file__).resolve().parent / "Doc" / "code"


def esc(text):
    text = text.replace("\\", "\\\\")
    lines = []
    for line in text.splitlines():
        if line[:1] in (".", "'"):
            line = "\\&" + line
        lines.append(line)
    return "\n".join(lines)


class Doc:
    def __init__(self, data):
        self.b = []
        self.b.append(".TL")
        self.b.append(esc(data["title"]))

        if data.get("subtitle"):
            self.b.append(".br")
            self.b.append("\\s-2" + esc(data["subtitle"]) + "\\s+2")

        self.b.append(".AU")
        self.b.append(esc(data.get("author", "Bitruisseau — ProjetVlc")))
        self.b.append(".AI")

        header = []
        if data.get("issue"):
            header.append("Issue #%s" % data["issue"])
        if data.get("stack"):
            header.append(esc(data["stack"]))
        if data.get("date"):
            header.append(esc(data["date"]))

        for index, line in enumerate(header):
            if index:
                self.b.append(".br")
            self.b.append(line)

        self.b.append(".AE")
        self.b.append(".nr PS 11")
        self.b.append(".nr VS 14")
        self.b.append(".nr HY 0")

    def h1(self, text):
        self.b.append(".SH")
        self.b.append(esc(text))

    def h2(self, text):
        # groff -ms does not break the running paragraph before .SS: without the
        # explicit .br the heading is glued to the previous line.
        self.b.append(".br")
        self.b.append(".SS")
        self.b.append(esc(text))

    def p(self, text):
        self.b.append(".PP")
        self.b.append(esc(text))

    def items(self, pairs, indent="14"):
        for head, body in pairs:
            # A label wider than the hanging indent would collide with its body,
            # so long labels get their own line instead.
            if len(head) > 16:
                self.b.append(".PP")
                self.b.append("\\fB" + esc(head) + "\\fP")
                self.b.append(".br")
                self.b.append(esc(body))
                continue

            self.b.append('.IP "\\fB%s\\fP" %s' % (esc(head), indent))
            self.b.append(esc(body))

    def bullets(self, lines, indent="12"):
        for line in lines:
            self.b.append('.IP "\\(bu" %s' % indent)
            self.b.append(esc(line))

    def code(self, block, caption=None):
        lines = []
        for raw in block.rstrip("\n").splitlines():
            if len(raw) <= 92:
                lines.append(raw)
                continue
            indent = raw[:len(raw) - len(raw.lstrip())]
            lines.extend(textwrap.wrap(raw, width=92, subsequent_indent=indent + "    ",
                                       break_long_words=False, break_on_hyphens=False))

        # Keep a short listing on a single page; groff would otherwise cut it anywhere.
        if len(lines) <= 26:
            self.b.append(".ne %d" % (len(lines) + 4))

        if caption:
            self.b.append('.IP "\\s-2\\fI%s\\fP\\s+2" 10' % esc(caption))
        self.b.append(".nf")
        self.b.append(".ft CW")
        self.b.append(".ps -3")
        for line in lines:
            self.b.append(esc(line))
        self.b.append(".ps +3")
        self.b.append(".ft R")
        self.b.append(".fi")
        self.b.append(".PP")

    def text(self):
        return "\n".join(self.b) + "\n"


def render(data, name):
    doc = Doc(data)

    for block in data.get("blocks", []):
        kind = block.get("type")

        if kind == "h1":
            doc.h1(block["text"])
        elif kind == "h2":
            doc.h2(block["text"])
        elif kind == "p":
            doc.p(block["text"])
        elif kind == "items":
            doc.items([tuple(pair) for pair in block["items"]])
        elif kind == "bullets":
            doc.bullets(block["items"])
        elif kind == "code":
            doc.code(block["text"], block.get("caption"))
        else:
            raise SystemExit("unknown block type %r in %s" % (kind, name))

    build(doc, name)


def build(doc, name):
    OUT.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory() as tmp:
        ms = pathlib.Path(tmp) / (name + ".ms")
        ms.write_text(doc.text(), encoding="utf-8")
        res = subprocess.run(["groff", "-Tpdf", "-ms", "-Kutf8", str(ms)],
                             capture_output=True)

    if res.returncode != 0:
        raise SystemExit("groff failed for %s: %s" % (name, res.stderr.decode("utf-8", "replace")))

    pdf = OUT / (name + ".pdf")
    pdf.write_bytes(res.stdout)
    print("wrote", pdf, len(res.stdout), "bytes")


def main():
    sources = sorted(OUT.glob("*.json"))
    if not sources:
        raise SystemExit("no JSON source in %s" % OUT)

    for source in sources:
        data = json.loads(source.read_text(encoding="utf-8"))
        render(data, source.stem)


if __name__ == "__main__":
    main()
