"""
Draws the WriteLite installer artwork (Inno Setup wants 24-bit BMPs, one per DPI step).

    python installer/make_wizard_art.py

The large panel runs down the left of the welcome and finish pages; the small mark sits in the
header of every other page. Both are drawn at 4x and reduced, so every DPI size is anti-aliased
from the same source. The palette is the application's: near-black ground, warm off-white type,
one orange accent. Background colour must stay in step with WizardBackColor in WriteLite.iss.
"""
import os
from PIL import Image, ImageDraw, ImageFilter, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "assets")
FONTS = "C:/Windows/Fonts"

BG = (14, 14, 14)
PANEL = (24, 24, 23)
LINE = (44, 42, 40)
TEXT = (242, 239, 234)
SUB = (168, 163, 156)
MUTED = (110, 106, 101)
ORANGE = (236, 108, 8)
ORANGE_LIGHT = (255, 150, 60)

LARGE_SIZES = [(164, 314), (192, 386), (256, 459), (384, 689), (497, 892)]
SMALL_SIZES = [(55, 58), (92, 97), (110, 116), (138, 140)]


def font(name, size):
    return ImageFont.truetype(os.path.join(FONTS, name), size)


def glow(size, centre, radius, colour, strength):
    layer = Image.new("RGB", size, (0, 0, 0))
    draw = ImageDraw.Draw(layer)
    x, y = centre
    draw.ellipse((x - radius, y - radius, x + radius, y + radius), fill=tuple(int(c * strength) for c in colour))
    return layer.filter(ImageFilter.GaussianBlur(radius * 0.55))


def add(base, layer):
    from PIL import ImageChops
    return ImageChops.add(base, layer)


def logo_mark(draw, box, scale):
    x0, y0, x1, y1 = box
    r = int((x1 - x0) * 0.26)
    draw.rounded_rectangle(box, radius=r, fill=ORANGE)
    # Brighter top edge, the way the app icon is lit.
    draw.rounded_rectangle((x0, y0, x1, y0 + (y1 - y0) * 0.5), radius=r, fill=ORANGE_LIGHT)
    draw.rectangle((x0, y0 + (y1 - y0) * 0.30, x1, y0 + (y1 - y0) * 0.5), fill=ORANGE)
    w = font("seguisb.ttf", int((y1 - y0) * 0.62))
    text = "W"
    tb = draw.textbbox((0, 0), text, font=w)
    tx = x0 + ((x1 - x0) - (tb[2] - tb[0])) / 2 - tb[0]
    ty = y0 + ((y1 - y0) - (tb[3] - tb[1])) / 2 - tb[1]
    draw.text((tx, ty), text, font=w, fill=(255, 255, 255))


def large_master():
    W, H = 497 * 4, 892 * 4
    s = 4
    img = Image.new("RGB", (W, H), BG)
    img = add(img, glow((W, H), (int(W * 0.15), int(H * 0.08)), int(W * 0.75), ORANGE, 0.2))
    img = add(img, glow((W, H), (int(W * 1.0), int(H * 0.62)), int(W * 0.5), ORANGE, 0.07))
    draw = ImageDraw.Draw(img)

    # Faint ruled lines, like a notebook page.

    # Mark and wordmark.
    m = 86 * s
    left = 46 * s
    top = 112 * s
    logo_mark(draw, (left, top, left + m, top + m), s)
    draw.text((left, top + m + 30 * s), "WriteLite", font=font("segoeuil.ttf", 54 * s), fill=TEXT)
    draw.text((left, top + m + 102 * s), "Пишите без ошибок.\nПрямо на своём компьютере.",
              font=font("segoeui.ttf", 18 * s), fill=SUB, spacing=8 * s)

    # A correction card, as the app shows one.
    cx0, cy0 = left, int(H * 0.48)
    cx1, cy1 = W - left, cy0 + 168 * s
    mask = Image.new("L", (W, H), 0)
    ImageDraw.Draw(mask).rounded_rectangle((cx0, cy0 + 16 * s, cx1, cy1 + 16 * s), radius=18 * s, fill=170)
    mask = mask.filter(ImageFilter.GaussianBlur(18 * s))
    img = Image.composite(Image.new("RGB", (W, H), (0, 0, 0)), img, mask)
    draw = ImageDraw.Draw(img)
    draw.rounded_rectangle((cx0, cy0, cx1, cy1), radius=18 * s, fill=PANEL, outline=LINE, width=2 * s)

    serif = font("georgia.ttf", 23 * s)
    phrase_left = "Мне "
    phrase_err = "кажеться"
    phrase_right = ", что"
    tx, ty = cx0 + 24 * s, cy0 + 26 * s
    draw.text((tx, ty), phrase_left, font=serif, fill=TEXT)
    ex = tx + draw.textlength(phrase_left, font=serif)
    draw.text((ex, ty), phrase_err, font=serif, fill=TEXT)
    ew = draw.textlength(phrase_err, font=serif)
    draw.text((ex + ew, ty), phrase_right, font=serif, fill=TEXT)
    # Wavy underline under the mistake.
    base = ty + 34 * s
    points = []
    step = 5 * s
    x = ex
    up = True
    while x <= ex + ew:
        points.append((x, base + (-3 * s if up else 3 * s)))
        x += step
        up = not up
    draw.line(points, fill=ORANGE, width=3 * s, joint="curve")

    mono = font("consola.ttf", 15 * s)
    chip_y = cy0 + 90 * s
    draw.text((tx, chip_y + 8 * s), "кажеться", font=mono, fill=MUTED)
    arrow_x = tx + draw.textlength("кажеться", font=mono) + 12 * s
    draw.text((arrow_x, chip_y + 6 * s), "→", font=font("segoeui.ttf", 17 * s), fill=ORANGE)
    chip_x = arrow_x + 28 * s
    label = "кажется"
    lw = draw.textlength(label, font=font("seguisb.ttf", 16 * s))
    draw.rounded_rectangle((chip_x, chip_y, chip_x + lw + 26 * s, chip_y + 38 * s), radius=10 * s, fill=ORANGE)
    draw.text((chip_x + 13 * s, chip_y + 7 * s), label, font=font("seguisb.ttf", 16 * s), fill=(255, 255, 255))

    # What is inside, as a quiet list.
    items = ["Орфография, пунктуация и стиль", "Переводчик и словарь", "Читалка с классикой и заметки", "Без интернета и регистрации"]
    ly = int(H * 0.73)
    body = font("segoeui.ttf", 16 * s)
    for item in items:
        draw.ellipse((left, ly + 9 * s, left + 8 * s, ly + 17 * s), fill=ORANGE)
        draw.text((left + 22 * s, ly), item, font=body, fill=SUB)
        ly += 34 * s

    draw.text((left, H - 46 * s), "© 2026 Сергей Ставицкий", font=font("segoeui.ttf", 12 * s), fill=MUTED)
    return img


def small_master():
    S = 138 * 4
    img = Image.new("RGB", (S, int(140 * 4)), BG)
    draw = ImageDraw.Draw(img)
    pad = int(S * 0.14)
    logo_mark(draw, (pad, pad, S - pad, S - pad), 4)
    return img


def main():
    os.makedirs(OUT, exist_ok=True)
    large = large_master()
    for w, h in LARGE_SIZES:
        large.resize((w, h), Image.LANCZOS).save(os.path.join(OUT, f"wizard-{w}x{h}.bmp"))
    small = small_master()
    for w, h in SMALL_SIZES:
        small.resize((w, h), Image.LANCZOS).save(os.path.join(OUT, f"wizard-small-{w}x{h}.bmp"))
    print("wizard art written to", OUT)


if __name__ == "__main__":
    main()
