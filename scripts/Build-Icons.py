"""Draws the app's icon: black quotation marks on a white tile. Needs Pillow.

    python scripts/Build-Icons.py

Writes Assets/AppIcon.ico (the program), Assets/AppTile.png (inside the app), and the
marks alone, which stay readable at 16 pixels, for the notification area: white in
Assets/TrayIconOnDark.ico and black in Assets/TrayIconOnLight.ico.
"""

from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter

ASSETS = Path(__file__).resolve().parent.parent / "src" / "AppleMusicDesktopLyrics.App" / "Assets"
SCALE = 4


def curve(start, first, second, end, steps=40):
    for step in range(1, steps + 1):
        t = step / steps
        u = 1 - t
        yield tuple(u**3 * a + 3 * u * u * t * b + 3 * u * t * t * c + t**3 * d
                    for a, b, c, d in zip(start, first, second, end))


def mark():
    """One mark in a box 338 wide and 602 high."""
    k = 0.5523
    radius = 68
    points = [(radius, 0), (338 - radius, 0)]
    points += curve((338 - radius, 0), (338 - radius + radius * k, 0), (338, radius - radius * k), (338, radius))
    points += [(338, 290)]
    points += curve((338, 290), (338, 452), (232, 586), (88, 602))
    points += curve((88, 602), (66, 604), (53, 592), (53, 566))
    points += [(53, 552)]
    points += curve((53, 552), (53, 530), (58, 520), (74, 513))
    points += curve((74, 513), (140, 484), (183, 416), (183, 336))
    points += [(radius, 336)]
    points += curve((radius, 336), (radius - radius * k, 336), (0, 336 - radius + radius * k), (0, 336 - radius))
    points += [(0, radius)]
    points += curve((0, radius), (0, radius - radius * k), (radius - radius * k, 0), (radius, 0))
    return points


def marks(size, width):
    """A mask with both marks in the middle, so many pixels wide."""
    size, width = size * SCALE, width * SCALE
    factor = width / 744
    left, top = (size - width) / 2, (size - 602 * factor) / 2
    mask = Image.new("L", (size, size))
    draw = ImageDraw.Draw(mask)
    for offset in (0, 406):
        draw.polygon([(left + (x + offset) * factor, top + y * factor) for x, y in mark()], fill=255)
    return mask


def tile(size, extent):
    """A mask of the tile: a square whose sides flow into its corners."""
    size, half = size * SCALE, extent * SCALE / 2
    center = size / 2
    points = []
    for step in range(720):
        from math import cos, pi, sin
        angle = step / 360 * pi
        c, s = cos(angle), sin(angle)
        points.append((center + half * abs(c) ** 0.4 * (1 if c >= 0 else -1),
                       center + half * abs(s) ** 0.4 * (1 if s >= 0 else -1)))
    mask = Image.new("L", (size, size))
    ImageDraw.Draw(mask).polygon(points, fill=255)
    return mask


def gradient(size, top, bottom):
    column = Image.new("RGB", (1, 256))
    for y in range(256):
        column.putpixel((0, y), tuple(round(a + (b - a) * y / 255) for a, b in zip(top, bottom)))
    return column.resize((size, size), Image.Resampling.BICUBIC)


def app_icon(size):
    big = size * SCALE
    small = size <= 32
    extent = size if small else size * 0.94
    shape = tile(size, extent)
    picture = Image.new("RGBA", (big, big))
    picture.paste(gradient(big, (255, 255, 255), (232, 233, 238)), mask=shape)
    # A thin darker edge, so that it stands out on white.
    inner = shape.filter(ImageFilter.MinFilter(3 if small else 2 * max(1, big // 512) + 1))
    edge = ImageChops.subtract(shape, inner).point(lambda value: value * 0.16)
    picture.paste((40, 40, 60), mask=edge)
    letters = marks(size, size * (0.62 if small else 0.5))
    if not small:
        shadow = Image.new("L", (big, big))
        shadow.paste(letters, (0, big // 90))
        shadow = shadow.filter(ImageFilter.GaussianBlur(big / 60)).point(lambda value: value * 0.22)
        picture.paste((0, 0, 0), mask=ImageChops.multiply(shadow, shape))
    picture.paste(gradient(big, (58, 58, 62), (12, 12, 14)), mask=letters)
    return picture.resize((size, size), Image.Resampling.LANCZOS)


def tray_icon(color):
    def draw(size):
        # The same color everywhere, so that the edges do not get darker or lighter.
        picture = Image.new("RGBA", (size, size), color)
        picture.putalpha(marks(size, size * 0.96).resize((size, size), Image.Resampling.LANCZOS))
        return picture
    return draw


def save(name, draw, sizes):
    pictures = [draw(size) for size in sizes]
    pictures[-1].save(ASSETS / name, format="ICO", sizes=[(size, size) for size in sizes],
                      append_images=pictures[:-1])


if __name__ == "__main__":
    save("AppIcon.ico", app_icon, (16, 20, 24, 32, 40, 48, 64, 128, 256))
    for name, color in (("TrayIconOnDark.ico", (255, 255, 255)), ("TrayIconOnLight.ico", (26, 26, 28))):
        save(name, tray_icon(color), (16, 20, 24, 32, 40, 48, 64))
    app_icon(512).save(ASSETS / "AppTile.png", optimize=True)
