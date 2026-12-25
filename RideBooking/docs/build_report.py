"""Build the Word report from BAO-CAO.md. Requires python-docx and Pillow."""
from io import BytesIO
from pathlib import Path
import re

from docx import Document
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Inches, Pt, RGBColor
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent


def diagram():
    image = Image.new("RGB", (1240, 630), "white")
    draw = ImageDraw.Draw(image)
    font_dir = Path("C:/Windows/Fonts")
    font = ImageFont.truetype(str(font_dir / "arial.ttf"), 24)
    small = ImageFont.truetype(str(font_dir / "arial.ttf"), 19)

    def box(bounds, label, fill):
        draw.rounded_rectangle(bounds, radius=12, fill=fill, outline="#426579", width=3)
        x1, y1, x2, y2 = bounds
        draw.multiline_text(((x1 + x2) / 2, (y1 + y2) / 2), label,
                            font=font, fill="#172e3a", anchor="mm", align="center", spacing=4)

    def arrow(points):
        draw.line(points, fill="#426579", width=4, joint="curve")
        (x0, y0), (x, y) = points[-2:]
        if abs(x - x0) >= abs(y - y0):
            direction = 1 if x > x0 else -1
            tip = [(x, y), (x - direction * 15, y - 8), (x - direction * 15, y + 8)]
        else:
            direction = 1 if y > y0 else -1
            tip = [(x, y), (x - 8, y - direction * 15), (x + 8, y - direction * 15)]
        draw.polygon(tip, fill="#426579")

    box((45, 45, 325, 135), "Passenger Web", "#e9f3f7")
    box((45, 265, 325, 355), "Operations Web", "#e9f3f7")
    box((470, 45, 750, 135), "Trip API", "#d9ebf4")
    box((905, 45, 1205, 135), "SQLite / outbox", "#edf3e3")
    box((470, 265, 750, 355), "RabbitMQ", "#f8ecd5")
    box((905, 265, 1205, 355), "Matching Worker", "#d9ebf4")
    box((470, 490, 750, 580), "Notification Service", "#d9ebf4")
    arrow([(325, 90), (470, 90)])
    arrow([(325, 310), (385, 310), (385, 155), (450, 155), (450, 110), (470, 110)])
    arrow([(750, 90), (905, 90)])
    arrow([(610, 135), (610, 265)])
    arrow([(750, 310), (905, 310)])
    arrow([(1055, 265), (1055, 135)])
    arrow([(610, 355), (610, 490)])
    arrow([(470, 535), (20, 535), (20, 90), (45, 90)])
    arrow([(20, 310), (45, 310)])
    draw.text((625, 181), "outbox", font=small, fill="#334b58")
    draw.text((621, 411), "trip.status", font=small, fill="#334b58")
    draw.text((235, 548), "SignalR", font=small, fill="#334b58")
    stream = BytesIO()
    image.save(stream, format="PNG")
    stream.seek(0)
    return stream


doc = Document()
section = doc.sections[0]
section.top_margin = section.bottom_margin = Inches(1)
section.left_margin = section.right_margin = Inches(1)
for style in doc.styles:
    if style.type == 1:
        style.font.name = "Times New Roman"
        style.font.color.rgb = RGBColor.from_string("000000")
        fonts = style.element.get_or_add_rPr().rFonts
        if fonts is not None:
            for attr in ("asciiTheme", "hAnsiTheme", "eastAsiaTheme", "cstheme"):
                fonts.attrib.pop(qn("w:" + attr), None)
normal = doc.styles["Normal"]
normal.font.size = Pt(12)
normal.paragraph_format.space_after = Pt(6)
normal.paragraph_format.line_spacing = 1.1
doc.styles["Title"].font.size = Pt(19)
doc.styles["Heading 1"].font.size = Pt(15)
doc.styles["Heading 2"].font.size = Pt(13)
for border in doc.styles["Title"].element.xpath("./w:pPr/w:pBdr/w:bottom"):
    border.set(qn("w:val"), "nil")

footer = section.footer.paragraphs[0]
footer.alignment = WD_ALIGN_PARAGRAPH.CENTER
field = OxmlElement("w:fldSimple")
field.set(qn("w:instr"), "PAGE")
footer._p.append(field)

for text, style in [
    ("BÁO CÁO BÀI TẬP LỚN", "Title"),
    ("Hệ thống đặt chuyến xe và phân phối tài xế", "Heading 1"),
    ("Học phần Phát triển ứng dụng phân tán", "Normal"),
    ("Đề tài 17 · RideBooking", "Normal"),
]:
    paragraph = doc.add_paragraph(text, style)
    paragraph.alignment = WD_ALIGN_PARAGRAPH.CENTER
doc.add_page_break()

lines = (ROOT / "BAO-CAO.md").read_text(encoding="utf-8").splitlines()
i = 0
while i < len(lines):
    line = lines[i].strip()
    i += 1
    if not line or line.startswith(("# Báo cáo", "## Hệ thống", "Học phần Phát triển")):
        continue
    if line.startswith("```"):
        while i < len(lines) and not lines[i].strip().startswith("```"):
            i += 1
        i += 1
        doc.add_picture(diagram(), width=Inches(6.3))
        caption = doc.add_paragraph("Hình 1. Luồng trao đổi giữa các dịch vụ")
        caption.alignment = WD_ALIGN_PARAGRAPH.CENTER
        continue
    if line.startswith("!["):
        match = re.fullmatch(r"!\[(.*?)\]\((.*?)\)", line)
        if match:
            width = 4.5 if match.group(2).endswith("passenger.png") else 6.3
            doc.add_picture(str(ROOT / match.group(2)), width=Inches(width))
            caption = doc.add_paragraph(match.group(1))
            caption.alignment = WD_ALIGN_PARAGRAPH.CENTER
        continue
    if line.startswith("|"):
        rows = [line]
        while i < len(lines) and lines[i].strip().startswith("|"):
            rows.append(lines[i].strip())
            i += 1
        values = [[part.strip() for part in row.strip("|").split("|")] for row in rows]
        values = [row for row in values if not all(re.fullmatch(r"[-: ]+", cell) for cell in row)]
        table = doc.add_table(rows=0, cols=len(values[0]))
        table.style = "Table Grid"
        for n, row in enumerate(values):
            cells = table.add_row().cells
            for cell, value in zip(cells, row):
                cell.text = value.replace("`", "")
                for run in cell.paragraphs[0].runs:
                    run.font.size = Pt(11)
                    run.bold = n == 0
            if n == 0:
                table.rows[0]._tr.get_or_add_trPr().append(OxmlElement("w:tblHeader"))
        continue
    if line.startswith("### "):
        doc.add_heading(line[4:], level=1)
    elif line.startswith("#"):
        doc.add_heading(line.lstrip("# ").strip(), level=2)
    else:
        doc.add_paragraph(line.replace("`", ""))

results = ROOT / "KET-QUA-KIEM-TRA.md"
if results.exists():
    doc.add_heading("Phụ lục. Kết quả kiểm tra thực tế", level=1)
    for line in results.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if line and not line.startswith("#"):
            doc.add_paragraph(line.replace("`", ""))

doc.save(ROOT / "Bao-cao-RideBooking.docx")
