# Makes Comic POS's icons: app.ico (the exe, shortcuts) and wwwroot/img/tab-icon-*.png
# (the browser tab and the app window's taskbar button). Run from this folder:
#     python make-icons.py
#
# Why drawn here and not from tab-icon.svg (2026-12-08): the taskbar shows icons at
# 24x24 (100% scaling) and gets a 32x32 one from Edge, so "POS" in the old wide
# Arial Black was a smear. This draws big, then shrinks to each size: tall narrow
# Impact letters filling the bubble stay readable at 24.
from PIL import Image, ImageDraw, ImageFont

S = 512                     # drawn at this size, then shrunk
YELLOW, INK = '#f5c518', '#111111'


def draw():
    im = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    k = S / 64
    ow = round(2.2 * k)                                  # outline width
    body = (ow, ow, S - ow - 1, round(50 * k))           # bubble: whole width, top 80%
    d.rounded_rectangle(body, radius=round(9 * k), fill=YELLOW, outline=INK, width=ow)
    tail = [(round(14 * k), round(48 * k)), (round(14 * k), S - ow - 1), (round(28 * k), round(48 * k))]
    d.polygon(tail, fill=YELLOW)
    d.line(tail, fill=INK, width=ow, joint='curve')
    d.line([(tail[0][0] + ow, tail[0][1] - ow + 1), (tail[2][0] - ow, tail[2][1] - ow + 1)], fill=YELLOW, width=ow + 1)
    font = ImageFont.truetype('C:/Windows/Fonts/impact.ttf', round(34 * k))
    d.text((S / 2, (body[1] + body[3]) / 2 + k), 'POS', font=font, fill=INK, anchor='mm')
    return im


def sized(im, s):
    return im.resize((s, s), Image.LANCZOS)


if __name__ == '__main__':
    big = draw()
    big.save('app.ico', sizes=[(s, s) for s in (16, 24, 32, 48, 64, 128, 256)])
    for s in (32, 48, 256):
        sized(big, s).save(f'wwwroot/img/tab-icon-{s}.png')
    print('app.ico and wwwroot/img/tab-icon-{32,48,256}.png written')
