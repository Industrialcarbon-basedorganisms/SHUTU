"""TiaOpenness icon: hexagonal chip hub.

Chip/PCB-style center with pins + "T" monogram + connection network.
Clean, professional industrial automation + API connectivity aesthetic.
"""

import math
import struct
import zlib
import os
from PIL import Image, ImageDraw

SIZE = 512
C = SIZE / 2  # 256

# ─── Colors ───
BG          = (13, 15, 22)
FRAME_DEEP  = (60, 70, 90)
FRAME_MID1  = (115, 130, 155)
FRAME_MID2  = (170, 183, 200)
FRAME_LIGHT = (210, 220, 235)
ACCENT      = (60, 185, 210)       # teal
ACCENT_BRIGHT = (130, 218, 240)
ACCENT_PIN  = (52, 175, 200)
WHITE       = (230, 238, 248)
NODE_GLOW   = (100, 200, 225)
LINE_DIM    = (95, 110, 135)

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))


def hex_verts(cx, cy, r):
    return [(cx + r * math.cos(math.radians(i * 60 - 30)),
             cy + r * math.sin(math.radians(i * 60 - 30)))
            for i in range(6)]


# ─── Main ───
img = Image.new("RGBA", (SIZE, SIZE), BG + (255,))
draw = ImageDraw.Draw(img)

# ============================================================
#  Frame: layered hexagon
# ============================================================
frame_layers = [
    (232,  11, FRAME_DEEP),
    (226,  7,  FRAME_MID1),
    (216,  5,  FRAME_MID2),
    (208,  2,  FRAME_LIGHT),
]
for r, w, color in frame_layers:
    draw.polygon(hex_verts(C, C, r), outline=color, width=w)

# Inner accent ring
draw.polygon(hex_verts(C, C, 178),
             outline=(FRAME_MID2[0], FRAME_MID2[1], FRAME_MID2[2], 30), width=1)

# ============================================================
#  Center: chip module (rounded square)
# ============================================================
chip_r = 52  # half-width of chip

# Chip background fill
chip_rect = [
    (C - chip_r, C - chip_r),
    (C + chip_r, C - chip_r),
    (C + chip_r, C + chip_r),
    (C - chip_r, C + chip_r),
]
draw.polygon(chip_rect, fill=(ACCENT[0], ACCENT[1], ACCENT[2], 22))

# Chip border layers
for br, bw, bc in [
    (0,  4, ACCENT + (180,)),
    (-5, 2, ACCENT_BRIGHT + (200,)),
]:
    r2 = chip_r + br
    rect2 = [
        (C - r2, C - r2), (C + r2, C - r2),
        (C + r2, C + r2), (C - r2, C + r2),
    ]
    draw.polygon(rect2, outline=bc, width=bw)

# Corner notches on all 4 corners (PCB chip look)
notch = 6
corners = [
    (C - chip_r, C - chip_r),  # TL
    (C + chip_r, C - chip_r),  # TR
    (C + chip_r, C + chip_r),  # BR
    (C - chip_r, C + chip_r),  # BL
]
for cx_c, cy_c in corners:
    dx = 1 if cx_c > C else -1
    dy = 1 if cy_c > C else -1
    draw.line([(cx_c, cy_c), (cx_c + dx * notch, cy_c)], fill=BG + (220,), width=3)
    draw.line([(cx_c, cy_c), (cx_c, cy_c + dy * notch)], fill=BG + (220,), width=3)

# ── Chip pins (3 per side, like a real PLC CPU module) ──
pin_len = 20
pin_w = 3
for side in range(4):
    if side == 0:     # top edge, extend upward
        base_x, base_y = C - chip_r, C - chip_r
        step_x, step_y = chip_r * 2, 0
        ext_x, ext_y = 0, -1
    elif side == 1:   # right edge, extend rightward
        base_x, base_y = C + chip_r, C - chip_r
        step_x, step_y = 0, chip_r * 2
        ext_x, ext_y = 1, 0
    elif side == 2:   # bottom edge, extend downward
        base_x, base_y = C + chip_r, C + chip_r
        step_x, step_y = -chip_r * 2, 0
        ext_x, ext_y = 0, 1
    else:             # left edge, extend leftward
        base_x, base_y = C - chip_r, C + chip_r
        step_x, step_y = 0, -chip_r * 2
        ext_x, ext_y = -1, 0

    for j in range(3):
        t = (j + 1) / 4
        bx = base_x + step_x * t
        by = base_y + step_y * t
        ex_p = bx + ext_x * pin_len
        ey_p = by + ext_y * pin_len
        draw.line([(bx, by), (ex_p, ey_p)], fill=ACCENT_PIN + (200,), width=pin_w)


# ============================================================
#  "T" monogram inside chip center
# ============================================================
# Vertical bar
draw.line([(C, C - 20), (C, C + 16)], fill=WHITE + (255,), width=5)
# Horizontal top bar (slightly arched)
draw.line([(C - 16, C - 18), (C + 16, C - 18)], fill=WHITE + (255,), width=5)
# Center accent dot
draw.ellipse([(C - 4, C - 2), (C + 4, C + 2)], fill=ACCENT_BRIGHT + (255,))

# ============================================================
#  Connection beams: chip → hexagon
# ============================================================
inner_r = 172
targets = hex_verts(C, C, inner_r)

# Sources: 4 diagonal connections from chip corners + 2 from chip top/bottom
sources = [
    (C + chip_r, C - chip_r),   # TR → hex[1] upper-right
    (C + chip_r, C + chip_r),   # BR → hex[3] lower-right
    (C - chip_r, C + chip_r),   # BL → hex[4] lower-left
    (C - chip_r, C - chip_r),   # TL → hex[0] upper-left
    (C, C - chip_r),             # Top → hex[2]
    (C, C + chip_r),             # Bottom → hex[5]
]
tgt_order = [1, 3, 4, 0, 2, 5]

for src, ti in zip(sources, tgt_order):
    tx, ty = targets[ti]

    # Connection line
    draw.line([src, (tx, ty)], fill=LINE_DIM + (130,), width=2)

    # Source node (on chip edge)
    draw.ellipse([(src[0] - 3, src[1] - 3), (src[0] + 3, src[1] + 3)],
                 fill=WHITE + (80,))

    # Target node (at hexagon)
    draw.ellipse([(tx - 5, ty - 5), (tx + 5, ty + 5)],
                 fill=ACCENT + (160,))
    # Bright inner dot
    draw.ellipse([(tx - 2, ty - 2), (tx + 2, ty + 2)],
                 fill=ACCENT_BRIGHT + (240,))

# ============================================================
#  Decorative: vertex markers on outer hexagon
# ============================================================
for sx, sy in hex_verts(C, C, 208):
    draw.ellipse([(sx - 3, sy - 3), (sx + 3, sy + 3)],
                 fill=FRAME_LIGHT + (140,))

# ============================================================
#  Save PNG and ICO
# ============================================================
def write_png_bytes(im):
    w, h = im.size
    raw = bytearray()
    for y in range(h):
        raw.append(0)
        for x in range(w):
            r, g, b, a = im.getpixel((x, y))
            raw.extend([r, g, b, a])
    compressed = zlib.compress(bytes(raw), level=9)

    def chunk(tn, data):
        c = tn.encode("ascii") + data
        return struct.pack(">I", len(data)) + c + struct.pack(">I", zlib.crc32(c) & 0xFFFFFFFF)

    hdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk("IHDR", hdr) + chunk("IDAT", compressed) + chunk("IEND", b"")


def write_ico(images, sizes, path):
    n = len(images)
    header = struct.pack("<HHH", 0, 1, n)
    directory, data = bytearray(), bytearray()
    offset = 6 + 16 * n
    for im, sz in zip(images, sizes):
        png = write_png_bytes(im.convert("RGBA"))
        s = sz if sz < 256 else 0
        directory.extend(struct.pack("<BBBBHHII", s, s, 0, 0, 1, 32, len(png), offset))
        data.extend(png)
        offset += len(png)
    with open(path, "wb") as f:
        f.write(header + directory + data)


png_path = os.path.join(SCRIPT_DIR, "Icon", "app_icon.png")
ico_path = os.path.join(SCRIPT_DIR, "Icon", "app_icon.ico")

png = img.resize((256, 256), Image.LANCZOS)
png.save(png_path, "PNG")
print(f"Saved: {png_path}")

sizes = [16, 24, 32, 48, 64, 96, 128, 256]
write_ico([img.resize((s, s), Image.LANCZOS) for s in sizes], sizes, ico_path)
print(f"Saved: {ico_path}")
print("Done: chip/PCB style hexagonal hub with T monogram + 6-way network")
