# -*- coding: utf-8 -*-
"""Generate runtime icon/cursor assets for the Nail app.

Design assets: app.ico, tray.ico, five tool cursors and five tool icons.
Run from any directory with:  python tools/generate_assets.py
Requires Pillow and numpy (installed in the DSH bundled Python runtime).
"""
import os
import struct
from functools import lru_cache

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageChops

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSET_DIR = os.path.join(ROOT, "src", "Nail", "Assets")
os.makedirs(ASSET_DIR, exist_ok=True)

IVORY = (243, 239, 229, 255)
NAIL_SHAFT = (228, 222, 209, 255)
DARK = (10, 12, 15, 255)
BRASS = (216, 169, 86, 255)


def _composite(dst, src, xy):
    dst.alpha_composite(src, xy)


def add_shadow(img, offset_px, blur_px, opacity):
    alpha = img.getchannel("A")
    shifted = Image.new("L", img.size, 0)
    shifted.paste(alpha, (0, offset_px))
    mask = shifted.filter(ImageFilter.GaussianBlur(blur_px)).point(
        lambda value: int(value * opacity)
    )
    shadow = Image.new("RGBA", img.size, (0, 0, 0, 0))
    shadow.putalpha(mask)
    out = Image.new("RGBA", img.size, (0, 0, 0, 0))
    out.alpha_composite(shadow)
    out.alpha_composite(img)
    return out


@lru_cache(maxsize=None)
def nail_glyph(px, style="icon", shadow=True):
    px = int(px)
    K = 3
    N = px * K
    cx = cy = N / 2.0

    hx0, hx1 = cx - 0.175 * N, cx + 0.175 * N
    hy0, hy1 = cy - 0.335 * N, cy - 0.255 * N
    shaft = [
        (cx - 0.058 * N, cy - 0.25 * N),
        (cx + 0.058 * N, cy - 0.25 * N),
        (cx + 0.043 * N, cy + 0.11 * N),
        (cx, cy + 0.315 * N),
        (cx - 0.043 * N, cy + 0.11 * N),
    ]

    sil = Image.new("L", (N, N), 0)
    sd = ImageDraw.Draw(sil)
    sd.rounded_rectangle([hx0, hy0, hx1, hy1], radius=0.028 * N, fill=255)
    sd.polygon(shaft, fill=255)

    fill = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    fd = ImageDraw.Draw(fill)
    fd.rounded_rectangle([hx0, hy0, hx1, hy1], radius=0.028 * N, fill=IVORY)
    fd.polygon(shaft, fill=NAIL_SHAFT)
    fd.line(
        [(hx0 + 0.045 * N, hy1 - 0.004 * N), (hx1 - 0.045 * N, hy1 - 0.004 * N)],
        fill=(206, 199, 186, 255),
        width=max(1, int(0.007 * N)),
    )
    fill.putalpha(ImageChops.multiply(fill.getchannel("A"), sil))

    combined = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    if style == "outline":
        ow = max(2, int(0.016 * N))
        dil = sil.filter(ImageFilter.MaxFilter(2 * ow + 1))
        dark = Image.new("RGBA", (N, N), DARK)
        dark.putalpha(dil)
        combined.alpha_composite(dark)
    combined.alpha_composite(fill)

    # 45 degrees, then mirrored horizontally: head upper-right, tip lower-left.
    rot = combined.rotate(45, resample=Image.BICUBIC, expand=False)
    rot = rot.transpose(Image.Transpose.FLIP_LEFT_RIGHT)

    if shadow:
        alpha = rot.getchannel("A")
        shifted = Image.new("L", rot.size, 0)
        shifted.paste(alpha, (0, max(1, int(0.018 * N))))
        shmask = shifted.filter(ImageFilter.GaussianBlur(0.042 * N)).point(lambda v: int(v * 0.50))
        sh = Image.new("RGBA", rot.size, (0, 0, 0, 0))
        sh.putalpha(shmask)
        out = sh
        out.alpha_composite(rot)
    else:
        out = rot
    return out.resize((px, px), Image.LANCZOS)


@lru_cache(maxsize=None)
def app_icon(px, tray=False):
    px = int(px)
    K = 2
    N = px * K
    yy, xx = np.mgrid[0:N, 0:N].astype(np.float32) / max(N - 1, 1)
    top = np.array([37, 42, 49], dtype=np.float32)
    bot = np.array([16, 19, 23], dtype=np.float32)
    base = top[None, None, :] * (1 - yy[..., None]) + bot[None, None, :] * yy[..., None]
    d = np.sqrt((xx - 0.28) ** 2 + (yy - 0.18) ** 2)
    glow = np.clip(1 - d / 0.82, 0, 1) ** 2
    base += glow[..., None] * np.array([18, 21, 25], dtype=np.float32)
    tile = Image.fromarray(np.uint8(np.clip(base, 0, 255)), "RGB").convert("RGBA")

    mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, N - 1, N - 1], radius=int(N * 0.235), fill=255)
    tile.putalpha(mask)

    ns = int(N * (0.97 if tray else 0.90))
    nail = nail_glyph(ns, "icon", not tray)
    tile.alpha_composite(nail, ((N - nail.width) // 2, (N - nail.height) // 2))

    border = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    bd = ImageDraw.Draw(border)
    ins = max(1, int(N * 0.004))
    bd.rounded_rectangle(
        [ins, ins, N - 1 - ins, N - 1 - ins],
        radius=int(N * 0.235),
        outline=(88, 99, 112, 215),
        width=max(1, int(N * 0.006)),
    )
    tile.alpha_composite(border)
    return tile.resize((px, px), Image.LANCZOS)


@lru_cache(maxsize=None)
def scissors_glyph(px, style="outline", shadow=True):
    px = int(px)
    N = max(160, px * 4)
    mask = Image.new("L", (N, N), 0)
    d = ImageDraw.Draw(mask)
    pivot = (N * 0.5, N * 0.47)

    for tip_x in (0.30, 0.70):
        tip = (N * tip_x, N * 0.055)
        vx = tip[0] - pivot[0]
        vy = tip[1] - pivot[1]
        length = (vx * vx + vy * vy) ** 0.5
        nx, ny = -vy / length, vx / length
        half = N * 0.068
        d.polygon(
            [
                tip,
                (pivot[0] + nx * half, pivot[1] + ny * half),
                (pivot[0] - nx * half, pivot[1] - ny * half),
            ],
            fill=255,
        )

    hub = N * 0.055
    d.ellipse(
        [pivot[0] - hub, pivot[1] - hub, pivot[0] + hub, pivot[1] + hub],
        fill=255,
    )

    rings = [(N * 0.33, N * 0.79), (N * 0.67, N * 0.79)]
    for center in rings:
        d.line([pivot, center], fill=255, width=int(N * 0.070))

    outer = N * 0.155
    inner = N * 0.088
    for center in rings:
        d.ellipse(
            [center[0] - outer, center[1] - outer, center[0] + outer, center[1] + outer],
            fill=255,
        )
    for center in rings:
        d.ellipse(
            [center[0] - inner, center[1] - inner, center[0] + inner, center[1] + inner],
            fill=0,
        )

    ow = max(2, int(N * 0.018))
    dilated = mask.filter(ImageFilter.MaxFilter(2 * ow + 1))
    outline = Image.new("RGBA", (N, N), DARK)
    outline.putalpha(dilated)
    fill = Image.new("RGBA", (N, N), IVORY)
    fill.putalpha(mask)
    out = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    out.alpha_composite(outline)
    out.alpha_composite(fill)
    out = out.resize((px, px), Image.LANCZOS)
    if shadow:
        out = add_shadow(out, max(1, int(px * 0.025)), max(0.6, px * 0.035), 0.5)
    return out


@lru_cache(maxsize=None)
def eraser_glyph(px, style="outline", shadow=True):
    px = int(px)
    H = max(192, px * 4)
    W = H * 2
    body_w = H * 1.15
    body_h = H * 0.44
    left = (W - body_w) / 2
    top = (W - body_h) / 2
    right = left + body_w
    bottom = top + body_h
    radius = int(H * 0.10)

    mask = Image.new("L", (W, W), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        [left, top, right, bottom],
        radius=radius,
        fill=255,
    )
    fill = Image.new("RGBA", (W, W), IVORY)
    fill.putalpha(mask)

    split_x = left + body_w * 0.40
    sleeve_region = Image.new("L", (W, W), 0)
    ImageDraw.Draw(sleeve_region).rectangle(
        [0, 0, int(split_x), W],
        fill=255,
    )
    sleeve_mask = ImageChops.multiply(mask, sleeve_region)
    sleeve = Image.new("RGBA", (W, W), BRASS)
    sleeve.putalpha(sleeve_mask)
    fill.alpha_composite(sleeve)

    ow = max(2, int(H * 0.022))
    dilated = mask.filter(ImageFilter.MaxFilter(2 * ow + 1))
    outline = Image.new("RGBA", (W, W), DARK)
    outline.putalpha(dilated)
    glyph = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    glyph.alpha_composite(outline)
    glyph.alpha_composite(fill)

    rotated = glyph.rotate(-35, resample=Image.BICUBIC, expand=True)
    bbox = rotated.getchannel("A").getbbox()
    if bbox:
        rotated = rotated.crop(bbox)
    inner = max(1, int(px * 0.86))
    scale = min(inner / rotated.width, inner / rotated.height)
    nw = max(1, int(rotated.width * scale))
    nh = max(1, int(rotated.height * scale))
    rotated = rotated.resize((nw, nh), Image.LANCZOS)
    out = Image.new("RGBA", (px, px), (0, 0, 0, 0))
    out.alpha_composite(rotated, ((px - nw) // 2, (px - nh) // 2))
    if shadow:
        out = add_shadow(out, max(1, int(px * 0.03)), max(0.6, px * 0.035), 0.5)
    return out


@lru_cache(maxsize=None)
def marker_glyph_data(px, style="outline", shadow=True):
    """Highlighter marker, with a yellow chisel nib pointing lower-left."""
    px = int(px)
    N = max(192, px * 4)

    nib_poly = [
        (0.065 * N, 0.598 * N),
        (0.098 * N, 0.488 * N),
        (0.335 * N, 0.428 * N),
        (0.335 * N, 0.592 * N),
        (0.076 * N, 0.660 * N),
    ]
    body_box = [0.375 * N, 0.330 * N, 0.945 * N, 0.670 * N]
    body_radius = int(0.075 * N)
    collar_box = [0.318 * N, 0.385 * N, 0.412 * N, 0.615 * N]
    collar_radius = int(0.024 * N)

    body_mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(body_mask).rounded_rectangle(body_box, radius=body_radius, fill=255)
    nib_mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(nib_mask).polygon(nib_poly, fill=255)
    collar_mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(collar_mask).rounded_rectangle(collar_box, radius=collar_radius, fill=255)
    silhouette = ImageChops.lighter(ImageChops.lighter(body_mask, nib_mask), collar_mask)

    fill = Image.new("RGBA", (N, N), (0, 0, 0, 0))

    body_fill = Image.new("RGBA", (N, N), IVORY)
    body_fill.putalpha(body_mask)
    fill.alpha_composite(body_fill)

    band_mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(band_mask).rectangle(
        [0.510 * N, 0.330 * N, 0.705 * N, 0.670 * N],
        fill=255,
    )
    band_mask = ImageChops.multiply(band_mask, body_mask)
    band_fill = Image.new("RGBA", (N, N), (245, 203, 86, 255))
    band_fill.putalpha(band_mask)
    fill.alpha_composite(band_fill)

    cap_mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(cap_mask).rectangle(
        [0.865 * N, 0.330 * N, 0.945 * N, 0.670 * N],
        fill=255,
    )
    cap_mask = ImageChops.multiply(cap_mask, body_mask)
    cap_fill = Image.new("RGBA", (N, N), (183, 143, 75, 255))
    cap_fill.putalpha(cap_mask)
    fill.alpha_composite(cap_fill)

    nib_fill = Image.new("RGBA", (N, N), (250, 217, 97, 255))
    nib_fill.putalpha(nib_mask)
    fill.alpha_composite(nib_fill)

    collar_fill = Image.new("RGBA", (N, N), BRASS)
    collar_fill.putalpha(collar_mask)
    fill.alpha_composite(collar_fill)

    ow = max(2, int(N * 0.021))
    dilated = silhouette.filter(ImageFilter.MaxFilter(2 * ow + 1))
    outline = Image.new("RGBA", (N, N), DARK)
    outline.putalpha(dilated)
    glyph = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    glyph.alpha_composite(outline)
    glyph.alpha_composite(fill)

    detail = ImageDraw.Draw(glyph)
    inner_line = max(2, ow // 2)
    detail.line(nib_poly + [nib_poly[0]], fill=DARK, width=inner_line)
    detail.rounded_rectangle(collar_box, radius=collar_radius, outline=DARK, width=inner_line)
    detail.line(
        [(0.410 * N, 0.365 * N), (0.845 * N, 0.365 * N)],
        fill=(255, 255, 255, 150),
        width=max(1, int(N * 0.010)),
    )
    detail.line(
        [(0.545 * N, 0.405 * N), (0.670 * N, 0.405 * N)],
        fill=(83, 63, 22, 190),
        width=max(2, int(N * 0.015)),
    )
    detail.line(
        [(0.545 * N, 0.452 * N), (0.620 * N, 0.452 * N)],
        fill=(83, 63, 22, 160),
        width=max(2, int(N * 0.012)),
    )

    # Rotate the horizontal pen so the chisel nib points lower-left.
    angle = 35
    rotated = glyph.rotate(angle, resample=Image.BICUBIC, expand=True)
    bbox = rotated.getchannel("A").getbbox()
    if bbox:
        rotated = rotated.crop(bbox)

    # Carry a marker at the nib through the same rotation/crop/scale to
    # derive an accurate cursor hotspot.
    tip = Image.new("L", (N, N), 0)
    ImageDraw.Draw(tip).ellipse(
        [0.076 * N - N * 0.004, 0.625 * N - N * 0.004,
         0.076 * N + N * 0.004, 0.625 * N + N * 0.004],
        fill=255,
    )
    tip_rotated = tip.rotate(angle, resample=Image.BICUBIC, expand=True)
    tip_rotated = tip_rotated.crop(bbox)
    tip_box = tip_rotated.getbbox()
    if tip_box:
        tip_x = (tip_box[0] + tip_box[2]) / 2.0
        tip_y = (tip_box[1] + tip_box[3]) / 2.0
    else:
        tip_x, tip_y = rotated.width * 0.2, rotated.height * 0.75

    inner = max(1, int(px * 0.86))
    scale = min(inner / rotated.width, inner / rotated.height)
    nw = max(1, int(rotated.width * scale))
    nh = max(1, int(rotated.height * scale))
    rotated = rotated.resize((nw, nh), Image.LANCZOS)
    offset_x = (px - nw) // 2
    offset_y = (px - nh) // 2
    out = Image.new("RGBA", (px, px), (0, 0, 0, 0))
    out.alpha_composite(rotated, (offset_x, offset_y))
    hotspot = (
        offset_x + tip_x * scale,
        offset_y + tip_y * scale,
    )
    if shadow:
        out = add_shadow(out, max(1, int(px * 0.03)), max(0.6, px * 0.035), 0.5)
    return out, hotspot


def marker_glyph(px, style="outline", shadow=True):
    return marker_glyph_data(px, style, shadow)[0]


@lru_cache(maxsize=None)
def deform_glyph(px, style="outline", shadow=True):
    """A bowed ivory tile with a brass control-point mesh."""
    px = int(px)
    N = max(192, px * 4)
    coords = [
        (0.20, 0.28), (0.48, 0.20), (0.78, 0.27),
        (0.17, 0.49), (0.47, 0.44), (0.82, 0.51),
        (0.23, 0.72), (0.51, 0.79), (0.79, 0.68),
    ]
    pts = [(x * N, y * N) for x, y in coords]
    boundary = [pts[0], pts[1], pts[2], pts[5], pts[8], pts[7], pts[6], pts[3]]

    mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(mask).polygon(boundary, fill=255)
    fill = Image.new("RGBA", (N, N), IVORY)
    fill.putalpha(mask)

    ow = max(2, int(N * 0.030))
    dilated = mask.filter(ImageFilter.GaussianBlur(0.05 * ow)).point(lambda v: 255 if v > 100 else 0)
    outline = Image.new("RGBA", (N, N), DARK)
    outline.putalpha(dilated)
    glyph = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    glyph.alpha_composite(outline)
    glyph.alpha_composite(fill)

    draw = ImageDraw.Draw(glyph)
    line_dark = max(2, int(N * 0.023))
    line_brass = max(1, int(N * 0.011))
    for row in range(3):
        row_pts = pts[row * 3:row * 3 + 3]
        if row == 0 or row == 2:
            continue
        draw.line(row_pts, fill=DARK, width=line_dark + 4)
        draw.line(row_pts, fill=BRASS, width=line_brass)
    for col in range(3):
        col_pts = [pts[row * 3 + col] for row in range(3)]
        if col == 0 or col == 2:
            continue
        draw.line(col_pts, fill=DARK, width=line_dark + 4)
        draw.line(col_pts, fill=BRASS, width=line_brass)

    node_outer = N * 0.052
    node_inner = N * 0.033
    for x, y in pts:
        draw.ellipse(
            [x - node_outer, y - node_outer, x + node_outer, y + node_outer],
            fill=DARK,
        )
        draw.ellipse(
            [x - node_inner, y - node_inner, x + node_inner, y + node_inner],
            fill=BRASS,
        )
    draw.ellipse(
        [N * 0.455, N * 0.455, N * 0.545, N * 0.545],
        outline=DARK,
        width=max(2, int(N * 0.014)),
    )

    out = glyph.resize((px, px), Image.LANCZOS)
    if shadow:
        out = add_shadow(out, max(1, int(px * 0.03)), max(0.6, px * 0.035), 0.5)
    return out


def _dib_bytes(img):
    """32-bit DIB image data (XOR bitmap + AND mask) used by ICO and CUR."""
    w, h = img.size
    if w > 256 or h > 256:
        raise ValueError("DIB entries are limited to 256x256")
    rgba = img.convert("RGBA")
    px = rgba.load()
    # XOR bitmap: bottom-up BGRA
    rows = []
    for y in range(h - 1, -1, -1):
        row = bytearray()
        for x in range(w):
            r, g, b, a = px[x, y]
            row += bytes((b, g, r, a))
        rows.append(bytes(row))
    xor = b"".join(rows)
    # AND mask: bottom-up, 1 bit per pixel, 1 = transparent; rows padded to 4 bytes
    stride = ((w + 31) // 32) * 4
    mask_rows = []
    for y in range(h - 1, -1, -1):
        row = bytearray(stride)
        for x in range(w):
            if px[x, y][3] < 128:
                row[x // 8] |= 1 << (7 - (x % 8))
        mask_rows.append(bytes(row))
    and_mask = b"".join(mask_rows)
    header = struct.pack(
        "<IiiHHIIiiII",
        40, w, h * 2, 1, 32, 0, len(xor) + len(and_mask), 0, 0, 0, 0,
    )
    return header + xor + and_mask


def write_ico(path, images):
    """images: list of (size, RGBA image)."""
    payloads = []
    for _, img in images:
        payloads.append(_dib_bytes(img))
    count = len(payloads)
    header = struct.pack("<HHH", 0, 1, count)
    dir_entries = []
    offset = 6 + 16 * count
    for (size, _), payload in zip(images, payloads):
        w = h = 0 if size >= 256 else size
        dir_entries.append(struct.pack(
            "<BBBBHHII", w, h, 0, 0, 1, 32, len(payload), offset,
        ))
        offset += len(payload)
    with open(path, "wb") as fp:
        fp.write(header)
        for entry in dir_entries:
            fp.write(entry)
        for payload in payloads:
            fp.write(payload)


def write_cur(path, images_with_hotspot):
    """images_with_hotspot: list of (size, RGBA image, (hotspot_x, hotspot_y))."""
    payloads = []
    for _, img, _ in images_with_hotspot:
        payloads.append(_dib_bytes(img))
    count = len(payloads)
    header = struct.pack("<HHH", 0, 2, count)
    dir_entries = []
    offset = 6 + 16 * count
    for (size, _, (hx, hy)), payload in zip(images_with_hotspot, payloads):
        w = h = 0 if size >= 256 else size
        dir_entries.append(struct.pack(
            "<BBBBHHII", w, h, 0, 0, hx, hy, len(payload), offset,
        ))
        offset += len(payload)
    with open(path, "wb") as fp:
        fp.write(header)
        for entry in dir_entries:
            fp.write(entry)
        for payload in payloads:
            fp.write(payload)


def main():
    app_sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    write_ico(
        os.path.join(ASSET_DIR, "app.ico"),
        [(s, app_icon(s, tray=False)) for s in app_sizes],
    )
    tray_sizes = [16, 20, 24, 32, 40, 48, 64]
    write_ico(
        os.path.join(ASSET_DIR, "tray.ico"),
        [(s, app_icon(s, tray=True)) for s in tray_sizes],
    )
    # Cursor hotspot is the nail tip: (0.2772, 0.7228) of the glyph square.
    cursor_sizes = [32, 48, 64]
    cursor_entries = []
    for s in cursor_sizes:
        img = nail_glyph(s, "outline", shadow=True)
        cursor_entries.append((s, img, (round(0.2772 * s), round(0.7228 * s))))
    write_cur(os.path.join(ASSET_DIR, "nail.cur"), cursor_entries)

    scissors_cursor = []
    eraser_cursor = []
    marker_cursor = []
    deform_cursor = []
    for s in cursor_sizes:
        scissors_cursor.append(
            (s, scissors_glyph(s, "outline", shadow=True), (round(0.50 * s), round(0.47 * s)))
        )
        eraser_cursor.append(
            (s, eraser_glyph(s, "outline", shadow=True), (round(0.72 * s), round(0.72 * s)))
        )
        marker_image, marker_hotspot = marker_glyph_data(
            s, "outline", shadow=True
        )
        marker_cursor.append(
            (
                s,
                marker_image,
                (
                    max(0, min(s - 1, round(marker_hotspot[0]))),
                    max(0, min(s - 1, round(marker_hotspot[1]))),
                ),
            )
        )
        deform_cursor.append(
            (s, deform_glyph(s, "outline", shadow=True), (round(0.5 * s), round(0.5 * s)))
        )
    write_cur(os.path.join(ASSET_DIR, "scissors.cur"), scissors_cursor)
    write_cur(os.path.join(ASSET_DIR, "eraser.cur"), eraser_cursor)
    write_cur(os.path.join(ASSET_DIR, "marker.cur"), marker_cursor)
    write_cur(os.path.join(ASSET_DIR, "deform.cur"), deform_cursor)

    # Transparent tool icon for the panel rows / tray menu.
    tool = nail_glyph(128, "outline", shadow=True)
    tool.save(os.path.join(ASSET_DIR, "nail_tool.png"), "PNG")
    scissors_glyph(128, "outline", shadow=True).save(
        os.path.join(ASSET_DIR, "scissors_tool.png"),
        "PNG",
    )
    eraser_glyph(128, "outline", shadow=True).save(
        os.path.join(ASSET_DIR, "eraser_tool.png"),
        "PNG",
    )
    marker_glyph(128, "outline", shadow=True).save(
        os.path.join(ASSET_DIR, "marker_tool.png"),
        "PNG",
    )
    deform_glyph(128, "outline", shadow=True).save(
        os.path.join(ASSET_DIR, "deform_tool.png"),
        "PNG",
    )

    # A small preview sheet to make visual verification easy outside the app.
    prev = Image.new("RGB", (1180, 300), (28, 33, 39))
    d = ImageDraw.Draw(prev)
    d.rounded_rectangle([20, 20, 260, 280], radius=24, fill=(30, 34, 39))
    prev.paste(app_icon(192, tray=False), (44, 34), app_icon(192, tray=False))
    x = 300
    for s in [16, 20, 24, 32, 48, 64]:
        ico = app_icon(s, tray=True)
        prev.paste(ico, (x, 40), ico)
        d.text((x, 120), str(s), fill=(170, 178, 190))
        x += max(32, s + 14)
    tools = [
        ("NAIL", nail_glyph(128, "outline", shadow=True), 310),
        ("SCISSORS", scissors_glyph(128, "outline", shadow=True), 450),
        ("ERASER", eraser_glyph(128, "outline", shadow=True), 590),
        ("MARKER", marker_glyph(128, "outline", shadow=True), 730),
        ("DEFORM", deform_glyph(128, "outline", shadow=True), 870),
    ]
    for label, icon, px in tools:
        prev.paste(icon, (px, 150), icon)
        d.text((px + 44, 286), label, fill=(200, 205, 214))
    prev.save(os.path.join(ROOT, "design", "钉子-应用资源预览.png"), "PNG")
    print("assets written to", ASSET_DIR)


if __name__ == "__main__":
    main()
