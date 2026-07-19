#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""将 操作手册.md 转换为 操作手册.docx (仅用标准库, 生成合法 OOXML)。"""
import re
import zipfile
from xml.sax.saxutils import escape

SRC = "操作手册.md"
DST = "操作手册.docx"

CONTENT_W = 9026  # A4(11906) - 左右边距(1440*2)

def esc(t):
    return escape(t)

def parse_inline(text):
    """返回 run 列表 [(text, bold, code)]。支持 **bold** 与 `code`。"""
    runs = []
    # 先按 `code` 拆分
    parts = re.split(r"(`[^`]+`)", text)
    for p in parts:
        if p.startswith("`") and p.endswith("`") and len(p) >= 2:
            runs.append((p[1:-1], False, True))
        else:
            # 处理 **bold**
            for m in re.split(r"(\*\*[^*]+\*\*)", p):
                if m.startswith("**") and m.endswith("**") and len(m) >= 4:
                    runs.append((m[2:-2], True, False))
                elif m:
                    runs.append((m, False, False))
    return runs

def runs_xml(text):
    out = []
    for (t, bold, code) in parse_inline(text):
        rpr = []
        if bold:
            rpr.append("<w:b/>")
        if code:
            rpr.append('<w:rFonts w:ascii="Courier New" w:hAnsi="Courier New" w:cs="Courier New"/>')
        rpr_xml = f"<w:rPr>{''.join(rpr)}</w:rPr>" if rpr else ""
        out.append(f'<w:r>{rpr_xml}<w:t xml:space="preserve">{esc(t)}</w:t></w:r>')
    return "".join(out)

def para(text, style=None, size=None, before=0, after=120):
    ppr = []
    if style:
        ppr.append(f'<w:pStyle w:val="{style}"/>')
    spc = f'<w:spacing w:before="{before}" w:after="{after}"/>'
    ppr.append(spc)
    ppr_xml = f"<w:pPr>{''.join(ppr)}</w:pPr>" if ppr else ""
    return f'<w:p>{ppr_xml}{runs_xml(text)}</w:p>'

def heading(text, level):
    style = f"Heading{level}"
    return para(text, style=style, before=240, after=120)

def code_block(lines):
    out = []
    for ln in lines:
        ppr = '<w:pPr><w:spacing w:before="0" w:after="0"/><w:shd w:val="clear" w:color="auto" w:fill="F2F2F2"/></w:pPr>'
        rpr = '<w:rPr><w:rFonts w:ascii="Courier New" w:hAnsi="Courier New" w:cs="Courier New"/><w:sz w:val="18"/></w:rPr>'
        out.append(f'<w:p>{ppr}<w:r>{rpr}<w:t xml:space="preserve">{esc(ln)}</w:t></w:r></w:p>')
    return "".join(out)

def bullet(text):
    ppr = '<w:pPr><w:numPr><w:ilvl w:val="0"/><w:numId w:val="1"/></w:numPr><w:spacing w:after="60"/></w:pPr>'
    return f'<w:p>{ppr}{runs_xml(text)}</w:p>'

def table(headers, rows):
    n = len(headers)
    col_w = CONTENT_W // n
    borders = ('<w:tblBorders>'
               '<w:top w:val="single" w:sz="4" w:color="BBBBBB"/>'
               '<w:left w:val="single" w:sz="4" w:color="BBBBBB"/>'
               '<w:bottom w:val="single" w:sz="4" w:color="BBBBBB"/>'
               '<w:right w:val="single" w:sz="4" w:color="BBBBBB"/>'
               '<w:insideH w:val="single" w:sz="4" w:color="BBBBBB"/>'
               '<w:insideV w:val="single" w:sz="4" w:color="BBBBBB"/>'
               '</w:tblBorders>')
    tblpr = (f'<w:tblPr><w:tblW w:w="{CONTENT_W}" w:type="dxa"/>'
             f'<w:tblLayout w:type="fixed"/>{borders}</w:tblPr>')
    grid = f'<w:tblGrid>{"".join(f"<w:gridCol w:w=\"{col_w}\"/>" for _ in range(n))}</w:tblGrid>'

    def cell(text, header=False):
        shd = '<w:shd w:val="clear" w:color="auto" w:fill="D5E8F0"/>' if header else ''
        tcpr = (f'<w:tcPr><w:tcW w:w="{col_w}" w:type="dxa"/>{shd}'
                '<w:tcMar><w:top w:w="40" w:type="dxa"/><w:bottom w:w="40" w:type="dxa"/>'
                '<w:left w:w="80" w:type="dxa"/><w:right w:w="80" w:type="dxa"/></w:tcMar></w:tcPr>')
        rpr = '<w:rPr><w:b/></w:rPr>' if header else ''
        return f'<w:tc>{tcpr}<w:p><w:pPr><w:spacing w:after="0"/></w:pPr><w:r>{rpr}<w:t xml:space="preserve">{esc(text)}</w:t></w:r></w:p></w:tc>'

    trs = []
    trs.append('<w:tr>' + "".join(cell(h, header=True) for h in headers) + '</w:tr>')
    for r in rows:
        trs.append('<w:tr>' + "".join(cell(c) for c in r) + '</w:tr>')
    return f'<w:tbl>{tblpr}{grid}{"".join(trs)}</w:tbl>'

def is_sep_row(line):
    s = line.strip().strip("|").replace("|", "")
    return bool(s) and set(s) <= set("-: ")

def parse(md):
    lines = md.split("\n")
    body = []
    i = 0
    n = len(lines)
    in_code = False
    code_buf = []
    while i < n:
        line = lines[i]
        if line.lstrip().startswith("```"):
            if in_code:
                body.append(code_block(code_buf))
                code_buf = []
                in_code = False
            else:
                in_code = True
            i += 1
            continue
        if in_code:
            code_buf.append(line)
            i += 1
            continue
        stripped = line.strip()
        if stripped == "":
            i += 1
            continue
        # heading
        m = re.match(r"^(#{1,4})\s+(.*)$", line)
        if m:
            lvl = min(len(m.group(1)), 4)
            body.append(heading(m.group(2).strip(), lvl))
            i += 1
            continue
        # table
        if "|" in line and i + 1 < n and is_sep_row(lines[i + 1]):
            headers = [c.strip() for c in line.strip().strip("|").split("|")]
            i += 2
            rows = []
            while i < n and lines[i].strip().startswith("|") and lines[i].strip() != "":
                if is_sep_row(lines[i]):
                    i += 1
                    continue
                cells = [c.strip() for c in lines[i].strip().strip("|").split("|")]
                rows.append(cells)
                i += 1
            body.append(table(headers, rows))
            continue
        # bullet
        if re.match(r"^[-*]\s+", stripped):
            body.append(bullet(stripped[2:].strip()))
            i += 1
            continue
        # horizontal rule (standalone --- not a table sep)
        if re.match(r"^---+$", stripped):
            i += 1
            continue
        # normal paragraph
        body.append(para(line.strip()))
        i += 1
    sect = ('<w:sectPr><w:pgSz w:w="11906" w:h="16838"/>'
            '<w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440"/></w:sectPr>')
    return "".join(body) + sect

STYLES = '''<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Microsoft YaHei" w:hAnsi="Microsoft YaHei" w:eastAsia="Microsoft YaHei"/><w:sz w:val="21"/></w:rPr></w:rPrDefault></w:docDefaults>
<w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style>
<w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:pPr><w:spacing w:before="280" w:after="140"/><w:outlineLvl w:val="0"/></w:pPr><w:rPr><w:b/><w:sz w:val="32"/><w:color w:val="1F4E79"/></w:rPr></w:style>
<w:style w:type="paragraph" w:styleId="Heading2"><w:name w:val="heading 2"/><w:basedOn w:val="Normal"/><w:pPr><w:spacing w:before="200" w:after="100"/><w:outlineLvl w:val="1"/></w:pPr><w:rPr><w:b/><w:sz w:val="26"/><w:color w:val="2E75B6"/></w:rPr></w:style>
<w:style w:type="paragraph" w:styleId="Heading3"><w:name w:val="heading 3"/><w:basedOn w:val="Normal"/><w:pPr><w:spacing w:before="160" w:after="80"/><w:outlineLvl w:val="2"/></w:pPr><w:rPr><w:b/><w:sz w:val="23"/><w:color w:val="2E75B6"/></w:rPr></w:style>
<w:style w:type="paragraph" w:styleId="Heading4"><w:name w:val="heading 4"/><w:basedOn w:val="Normal"/><w:pPr><w:spacing w:before="120" w:after="60"/><w:outlineLvl w:val="3"/></w:pPr><w:rPr><w:b/><w:sz w:val="21"/></w:rPr></w:style>
</w:styles>'''

NUMBERING = '''<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:numbering xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
<w:abstractNum w:abstractNumId="0"><w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="bullet"/><w:lvlText w:val="&#8226;"/><w:lvlJc w:val="left"/><w:pPr><w:ind w:left="420" w:hanging="240"/></w:pPr></w:lvl></w:abstractNum>
<w:num w:numId="1"><w:abstractNumId w:val="0"/></w:num>
</w:numbering>'''

CONTENT_TYPES = '''<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
<Default Extension="xml" ContentType="application/xml"/>
<Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
<Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>
<Override PartName="/word/numbering.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml"/>
<Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>
<Override PartName="/docProps/app.xml" ContentType="application/vnd.openxmlformats-officedocument.extended-properties+xml"/>
</Types>'''

RELS = '''<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>
<Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties" Target="docProps/app.xml"/>
</Relationships>'''

DOC_RELS = '''<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering" Target="numbering.xml"/>
</Relationships>'''

CORE = '''<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
<dc:title>枢途 — TIA Portal 自动化生成台 操作手册</dc:title>
<dc:creator>枢途</dc:creator>
</cp:coreProperties>'''

APP = '''<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties">
<Application>枢途</Application>
</Properties>'''

def main():
    with open(SRC, "r", encoding="utf-8") as f:
        md = f.read()
    body_xml = parse(md)
    document = ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n'
                '<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">'
                f'<w:body>{body_xml}</w:body></w:document>')
    with zipfile.ZipFile(DST, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("[Content_Types].xml", CONTENT_TYPES)
        z.writestr("_rels/.rels", RELS)
        z.writestr("word/document.xml", document)
        z.writestr("word/styles.xml", STYLES)
        z.writestr("word/numbering.xml", NUMBERING)
        z.writestr("word/_rels/document.xml.rels", DOC_RELS)
        z.writestr("docProps/core.xml", CORE)
        z.writestr("docProps/app.xml", APP)
    print("OK ->", DST)

if __name__ == "__main__":
    main()
