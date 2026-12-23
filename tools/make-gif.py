# Turns the frames from `shot.exe DIR frames` into a looping GIF (needs Pillow: pip install pillow).
#
#   python tools/make-gif.py DIR [OUT.gif]
#
# One palette for every frame, built from several of them at once: per-frame palettes make flat areas
# shimmer from one frame to the next. No dithering, for the same reason - the overlay is flat colours.
import glob
import os
import sys

from PIL import Image

src = sys.argv[1]
out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(src, "demo.gif")
paths = sorted(glob.glob(os.path.join(src, "frame-*.png")))
frames = [Image.open(p).convert("RGB") for p in paths]
if not frames:
    sys.exit("no frames in " + src)

# A strip of every sixth frame, quantized once: the shared palette.
sample = frames[::6]
w, h = frames[0].size
strip = Image.new("RGB", (w, h * len(sample)))
for i, f in enumerate(sample):
    strip.paste(f, (0, i * h))
palette = strip.quantize(colors=255, method=Image.Quantize.MEDIANCUT)

gif = [f.quantize(palette=palette, dither=Image.Dither.NONE) for f in frames]
gif[0].save(out, save_all=True, append_images=gif[1:], duration=125, loop=0, optimize=True, disposal=1)
print("%s: %d frames, %dx%d, %.1f MB" % (out, len(gif), w, h, os.path.getsize(out) / 1e6))
