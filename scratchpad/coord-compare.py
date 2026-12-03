# Builds build/verification/coord-compare.png: the coordinates screen in real VotV, in the port before the fix and after it.
# Rows: at rest, ping stage 1 (sides), stage 2 (spokes), stage 3 (wave), quick scan. Columns: real | before | after.
#   python scratchpad/coord-compare.py [after-tag]      (after-tag defaults to "final": build/verification/coord-ours/<tag>-*.png)
import os, subprocess, sys
from PIL import Image, ImageDraw

root = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'build', 'verification')
tag = sys.argv[1] if len(sys.argv) > 1 else 'final'
ffmpeg = os.path.expandvars(r'%LOCALAPPDATA%\universal-modder\ffmpeg\bin\ffmpeg.exe')
W, H = 720, 560


def real_frame(video, seconds):
    out = os.path.join(root, 'coord-real', f'_frame_{video}_{seconds}.png')
    subprocess.run([ffmpeg, '-v', 'error', '-ss', str(seconds), '-i', os.path.join(root, 'coord-real', video + '.mkv'), '-frames:v', '1', '-y', out], check=True)
    image = Image.open(out).convert('RGB')
    os.remove(out)
    return image


def crop(image, cx, cy, half_w):
    half_h = half_w * H / W
    return image.crop((int(cx - half_w), int(cy - half_h), int(cx + half_w), int(cy + half_h))).resize((W, H), Image.LANCZOS)


# The real screen shows 0.317 px per sky unit at 1280x720 and the port 0.609 at 1600x900, so the crops differ in size.
# Real: the view cursor sits at (483, 285). Port: the screen centre is (536, 321).
def real(video, seconds, wide=False):
    return crop(real_frame(video, seconds), 483, 285, 160 if wide else 80)


def ours(path, wide=False):
    full = os.path.join(root, path)
    if not os.path.exists(full):
        return None
    image = Image.open(full).convert('RGB')
    # Measured at 1600x900; the focused screen scales with the window's height and stays centred across its width.
    k = image.height / 900
    return crop(image, image.width / 2 + (536 - 800) * k, 321 * k, (307 if wide else 154) * k)


rows = [
    ('At rest', real('real-ping', 1.0), None, ours(f'coord-ours/{tag}-idle.png')),
    ('Ping 1: sides', real('real-ping', 9.5), ours('scan-coordinate-stage-1.png'), ours(f'coord-ours/{tag}-stage1.png')),
    ('Ping 2: spokes', real('real-ping', 14.0), ours('scan-coordinate-stage-2.png'), ours(f'coord-ours/{tag}-stage2.png')),
    ('Ping 3: wave', real('real-ping', 17.5), ours('scan-coordinate-stage-3.png'), ours(f'coord-ours/{tag}-stage3.png')),
    ('Quick scan', real('real-quick', 4.5, True), ours('scan-coordinate-quick.png', True), ours(f'coord-ours/{tag}-quick.png', True)),
]
label_w, head_h = 150, 34
sheet = Image.new('RGB', (label_w + W * 3, head_h + H * len(rows)), (18, 18, 18))
draw = ImageDraw.Draw(sheet)
for i, title in enumerate(('Real VotV 0.9.0', 'Port before', 'Port after')):
    draw.text((label_w + W * i + 12, 10), title, fill=(255, 255, 255))
for r, (name, *cells) in enumerate(rows):
    draw.text((10, head_h + H * r + 12), name, fill=(255, 255, 255))
    for c, cell in enumerate(cells):
        if cell is None:
            draw.text((label_w + W * c + 12, head_h + H * r + 12), 'no capture', fill=(120, 120, 120))
        else:
            sheet.paste(cell, (label_w + W * c, head_h + H * r))
out = os.path.join(root, 'coord-compare.png')
sheet.save(out)
print(os.path.normpath(out), sheet.size)
