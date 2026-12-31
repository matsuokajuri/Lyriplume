"""Draws the pictures of the README into docs/images.

The windows are drawn by the UI tests (ReadmeImages.cs) with made-up songs; this puts
them onto a background. Needs Pillow. Takes about half a minute.

    python scripts/Build-ReadmeImages.py [folder with the drawn windows]
"""

import os
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
OUTPUT = ROOT / "docs" / "images"
TOP_LEFT, BOTTOM_RIGHT = (44, 52, 92), (122, 74, 112)


def background(width, height):
    """A calm diagonal gradient, like a wallpaper."""
    small = Image.new("RGB", (2, 2))
    middle = tuple((a + b) // 2 for a, b in zip(TOP_LEFT, BOTTOM_RIGHT))
    for place, color in {(0, 0): TOP_LEFT, (1, 0): middle, (0, 1): middle, (1, 1): BOTTOM_RIGHT}.items():
        small.putpixel(place, color)
    return small.resize((width, height), Image.Resampling.BICUBIC)


def placed(window, width, height, shadow=True):
    """A window in the middle of the background."""
    picture = background(width, height)
    left, top = (width - window.width) // 2, (height - window.height) // 2
    if shadow:
        layer = Image.new("L", (width, height))
        ImageDraw.Draw(layer).rounded_rectangle(
            (left, top + 10, left + window.width, top + window.height + 10), 20, fill=130)
        picture.paste((10, 10, 20), mask=layer.filter(ImageFilter.GaussianBlur(24)))
    picture.paste(window, (left, top), window)
    return picture


def animation(drawn):
    files = sorted(drawn.glob("word-*.png"))
    times = [int(file.stem.split("-")[1]) for file in files]
    frames = []
    for file in files:
        with Image.open(file) as frame:
            # Without most of the room for the buttons, which are hidden here. The light
            # on the words reaches into it.
            frame = frame.convert("RGBA").crop((0, 24, frame.width, frame.height))
            frames.append(placed(frame, frame.width, frame.height, shadow=False))
    durations = [later - earlier for earlier, later in zip(times, times[1:])] + [900]
    frames[0].save(OUTPUT / "word-by-word.webp", save_all=True, append_images=frames[1:],
                   duration=durations, loop=0, quality=82, method=4)


def rounded(image, radius):
    """Cuts off the corners, which Windows does on the screen."""
    mask = Image.new("L", (image.width * 4, image.height * 4))
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, mask.width - 1, mask.height - 1), radius * 4, fill=255)
    mask = mask.resize(image.size, Image.Resampling.LANCZOS)
    image.putalpha(ImageChops.multiply(image.getchannel("A"), mask))
    return image


def vertical(drawn):
    with Image.open(drawn / "vertical.png") as lyrics:
        placed(lyrics.convert("RGBA"), 1000, lyrics.height, shadow=False).save(
            OUTPUT / "vertical.webp", quality=90, method=6)


def window(drawn, name, output, radius=0, margin=70):
    with Image.open(drawn / f"{name}.png") as image:
        image = rounded(image.convert("RGBA"), radius) if radius else image.convert("RGBA")
        placed(image, image.width + 2 * margin, image.height + 2 * margin).save(
            OUTPUT / output, quality=90, method=6)


def main():
    with tempfile.TemporaryDirectory() as folder:
        drawn = Path(sys.argv[1] if len(sys.argv) > 1 else folder)
        if len(sys.argv) <= 1:
            subprocess.run(
                ["dotnet", "test", str(ROOT / "tests" / "Lyriplume.App.Tests"), "-c", "Release",
                 "--filter", "FullyQualifiedName~ReadmeImages"],
                env={**os.environ, "LYRIPLUME_IMAGES": folder}, check=True)
        OUTPUT.mkdir(parents=True, exist_ok=True)
        animation(drawn)
        window(drawn, "toolbar", "overlay.webp", margin=40)
        vertical(drawn)
        for language in ("en", "zh-Hans", "zh-Hant", "ja", "ko"):
            window(drawn, f"settings-{language}", f"settings.{language}.webp", radius=12)
            window(drawn, f"sources-{language}", f"sources.{language}.webp", radius=12)


if __name__ == "__main__":
    main()
