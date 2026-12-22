"""
Draws the Blazor Studio Mac icon and saves it as BlazorStudio.icns.

    python3 installer/mac/make-icon.py installer/mac/BlazorStudio.icns

Needs Pillow (pip install pillow). The colours match the gradient of the logo inside the app.
An .icns file is just a list of PNG pictures at different sizes, so we write it by hand.
"""
import io
import struct
import sys

from PIL import Image, ImageDraw
S = 1024
SS = 4  # draw big then shrink, for smooth edges
big = S * SS
img = Image.new("RGBA", (big, big), (0, 0, 0, 0))

# Gradient matching the in-app mark: #7867e8 (top-left) -> #3884db (bottom-right)
a, b = (0x78, 0x67, 0xe8), (0x38, 0x84, 0xdb)
grad = Image.new("RGBA", (big, big))
px = grad.load()
step = 8
for y in range(0, big, step):
    for x in range(0, big, step):
        t = (x + y) / (2 * big)
        c = tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3)) + (255,)
        for yy in range(y, min(y + step, big)):
            for xx in range(x, min(x + step, big)):
                px[xx, yy] = c

# macOS icon grid: 824px body with ~185px corner radius, centred on 1024
m = 100 * SS
mask = Image.new("L", (big, big), 0)
ImageDraw.Draw(mask).rounded_rectangle([m, m, big - m, big - m], radius=185 * SS, fill=255)
img.paste(grad, (0, 0), mask)

# Glyph: a little designer layout (header bar, sidebar, content block) in white
overlay = Image.new("RGBA", (big, big), (0, 0, 0, 0))
d = ImageDraw.Draw(overlay)
white = (255, 255, 255, 255)
soft = (255, 255, 255, 170)
u = SS
d.rounded_rectangle([262*u, 282*u, 762*u, 372*u], radius=28*u, fill=white)   # header
d.rounded_rectangle([262*u, 412*u, 422*u, 742*u], radius=28*u, fill=soft)    # sidebar
d.rounded_rectangle([462*u, 412*u, 762*u, 742*u], radius=28*u, fill=white)   # canvas
img = Image.alpha_composite(img, overlay).resize((S, S), Image.LANCZOS)

def png(size):
    """One size of the icon as PNG bytes."""
    buf = io.BytesIO()
    img.resize((size, size), Image.LANCZOS).save(buf, "PNG")
    return buf.getvalue()

# Each entry is (Apple's code for that size, size in pixels).
chunks = [(b"icp4", 16), (b"icp5", 32), (b"icp6", 64), (b"ic07", 128), (b"ic08", 256),
          (b"ic09", 512), (b"ic10", 1024), (b"ic11", 32), (b"ic12", 64), (b"ic13", 256), (b"ic14", 512)]
body = b"".join(t + struct.pack(">I", 8 + len(p)) + p for t, p in ((t, png(s)) for t, s in chunks))
open(sys.argv[1], "wb").write(b"icns" + struct.pack(">I", 8 + len(body)) + body)
