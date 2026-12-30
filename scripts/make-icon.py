"""Draws the icon of OmniTestEngine and writes src/LoadTestingTool.UI/Assets/OmniTestEngine.ico (needs rsvg-convert and Pillow).
Six dots (the step types) around one run. Small sizes get bigger dots, so they stay dots in the title bar."""
import io, math, struct, subprocess
from pathlib import Path

ASSETS = Path(__file__).resolve().parent.parent / "src/LoadTestingTool.UI/Assets"

def svg(ring, dot, play, corner):
    dots = "".join(f'<circle cx="{32 + ring * math.sin(math.radians(a)):.2f}" cy="{32 - ring * math.cos(math.radians(a)):.2f}" r="{dot}"/>' for a in range(0, 360, 60))
    x, y = play * 0.62, play
    return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><rect width="64" height="64" rx="{corner}" fill="#12305E"/><g fill="#6FB0FF">{dots}</g>'
            f'<path d="M{33 - x:.2f} {32 - y}v{2 * y}l{2.65 * x:.2f} {-y}z" fill="#5FE3A9" stroke="#5FE3A9" stroke-width="3" stroke-linejoin="round"/></svg>')

large, small = svg(20, 5, 8.5, 14), svg(22.5, 6.3, 8.5, 11)
(ASSETS / "OmniTestEngine.svg").write_text(large)
images = []
for size in (16, 20, 24, 32, 40, 48, 64, 128, 256):
    png = subprocess.run(["rsvg-convert", "-w", str(size), "-h", str(size)], input=(small if size <= 32 else large).encode(), stdout=subprocess.PIPE, check=True).stdout
    images.append((size, png))
head, body, at = struct.pack("<HHH", 0, 1, len(images)), b"", 6 + 16 * len(images)
from PIL import Image
for size, png in images:
    if size < 256:  # classic bitmap entries: every part of Windows reads them
        im = Image.open(io.BytesIO(png)).convert("RGBA").transpose(Image.FLIP_TOP_BOTTOM)
        mask = b"\0" * (((size + 31) // 32 * 4) * size)
        data = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, 0, 0, 0, 0, 0) + im.tobytes("raw", "BGRA") + mask
    else: data = png
    head += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), at + len(body)); body += data
(ASSETS / "OmniTestEngine.ico").write_bytes(head + body)
