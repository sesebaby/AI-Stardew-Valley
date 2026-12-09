#!/usr/bin/env python3
"""开发专用：把生图工具画的图整理成 mod 用的素材。

python3 -I tools/art/pixel.py diary IN.png OUT.png          日记夹页：裁成 2:3，缩到 512x768，256 色（和 assets/diary 一样）
python3 -I tools/art/pixel.py prop IN.png OUT.png W H       事件道具：抠掉洋红底、裁边，按比例缩进 W x H 游戏像素（底边对齐），
                                                            32 色、透明度只留全透和不透；另存一张放大 8 倍的预览 OUT-preview.png
python3 -I tools/art/pixel.py icon IN.png OUT.png W H [颜色数]  物品图标、小家具：同上，但先缩进 (W-2)x(H-2)、压到较少的颜色（默认 14），
                                                            再在外面补一圈 1 像素深色描边（像原版物品那样），小尺寸下轮廓也清楚
python3 -I tools/art/pixel.py grid IN.png OUT.png W H       生图本来就画成大方块像素时用：抠底、裁边，量出一格多大，每格取中间的颜色，
                                                            还原成原来的像素（放不进 W x H 再按最近点缩），底边居中
"""
import sys
from collections import deque

from PIL import Image


def diary(src, out):
    im = Image.open(src).convert("RGB")
    w, h = im.size
    if w * 3 > h * 2:
        nw = h * 2 // 3
        im = im.crop(((w - nw) // 2, 0, (w - nw) // 2 + nw, h))
    else:
        nh = w * 3 // 2
        im = im.crop((0, (h - nh) // 2, w, (h - nh) // 2 + nh))
    im = im.resize((512, 768), Image.LANCZOS)
    im.quantize(256, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).save(out, optimize=True)


def magenta(r, g, b):
    return r > 150 and b > 150 and g < 110 and abs(r - b) < 90


def strict_magenta(r, g, b):
    return r > 200 and b > 200 and g < 80


def cut(im, is_bg=magenta):
    """从四边往里把洋红底抠掉（物体里面的洋红不动），再把贴着边的洋红晕边去掉。is_bg：怎样算底色（物体里有紫色时用严一点的）。"""
    im = im.convert("RGBA")
    w, h = im.size
    px = im.load()
    seen = bytearray(w * h)
    q = deque([(x, y) for x in range(w) for y in (0, h - 1)] + [(x, y) for y in range(h) for x in (0, w - 1)])
    while q:
        x, y = q.popleft()
        if x < 0 or y < 0 or x >= w or y >= h or seen[y * w + x]:
            continue
        seen[y * w + x] = 1
        r, g, b, _ = px[x, y]
        if not is_bg(r, g, b):
            continue
        px[x, y] = (0, 0, 0, 0)
        q.extend(((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)))
    for y in range(h):
        for x in range(w):
            r, g, b, a = px[x, y]
            if a and is_bg is magenta and r > 120 and b > 120 and g < r * 0.6 and g < b * 0.6:
                px[x, y] = (0, 0, 0, 0)
    return im


def prop(src, out, W, H):
    im = cut(Image.open(src))
    im = im.crop(im.getbbox())
    s = min(W / im.width, H / im.height)
    nw, nh = max(1, round(im.width * s)), max(1, round(im.height * s))
    small = im.resize((nw, nh), Image.BOX)
    alpha = small.getchannel("A").point(lambda v: 255 if v > 140 else 0)
    rgb = small.convert("RGB").quantize(32, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).convert("RGB")
    rgb.putalpha(alpha)
    sheet = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    sheet.paste(rgb, ((W - nw) // 2, H - nh), rgb)
    sheet.save(out)
    big = sheet.resize((W * 8, H * 8), Image.NEAREST)
    bg = Image.new("RGBA", big.size, (120, 170, 90, 255))
    bg.alpha_composite(big)
    bg.save(out.replace(".png", "-preview.png"))


def icon(src, out, W, H, colors=14):
    im = cut(Image.open(src))
    im = im.crop(im.getbbox())
    s = min((W - 2) / im.width, (H - 2) / im.height)
    nw, nh = max(1, round(im.width * s)), max(1, round(im.height * s))
    small = im.resize((nw, nh), Image.LANCZOS)
    alpha = small.getchannel("A").point(lambda v: 255 if v > 110 else 0)
    rgb = small.convert("RGB").quantize(colors, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).convert("RGB")
    rgb.putalpha(alpha)
    sheet = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    sheet.paste(rgb, ((W - nw) // 2, H - 1 - nh), rgb)
    px = sheet.load()
    solid = [(x, y) for y in range(H) for x in range(W) if px[x, y][3]]
    dark = min((px[x, y] for x, y in solid), key=lambda c: c[0] + c[1] + c[2])
    edge = (max(0, dark[0] - 20), max(0, dark[1] - 20), max(0, dark[2] - 20), 255)
    ring = set()
    for x, y in solid:
        for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            nx, ny = x + dx, y + dy
            if 0 <= nx < W and 0 <= ny < H and not px[nx, ny][3]:
                ring.add((nx, ny))
    for x, y in ring:
        px[x, y] = edge
    sheet.save(out)
    big = sheet.resize((W * 8, H * 8), Image.NEAREST)
    bg = Image.new("RGBA", big.size, (120, 170, 90, 255))
    bg.alpha_composite(big)
    bg.save(out.replace(".png", "-preview.png"))


def cell_size(im):
    """大方块像素一格多宽：试几种格子大小，取每格里颜色最一致的那个。"""
    rgb = im.convert("RGB")
    px = rgb.load()
    w, h = rgb.size
    best, best_cost = 1, None
    for n in range(12, 25):
        size = w / n
        cost, count = 0.0, 0
        for cy in range(int(h / size)):
            for cx in range(n):
                x0, y0 = int(cx * size + size * 0.25), int(cy * size + size * 0.25)
                x1, y1 = int(cx * size + size * 0.75), int(cy * size + size * 0.75)
                if x1 >= w or y1 >= h:
                    continue
                a, b = px[x0, y0], px[x1, y1]
                cost += sum(abs(a[i] - b[i]) for i in range(3))
                count += 1
        cost = cost / max(1, count) + n * 0.4
        if best_cost is None or cost < best_cost:
            best, best_cost = size, cost
    return best


def grid(src, out, W, H):
    im = cut(Image.open(src), strict_magenta)
    im = im.crop(im.getbbox())
    size = cell_size(im)
    nw, nh = max(1, round(im.width / size)), max(1, round(im.height / size))
    px = im.load()
    small = Image.new("RGBA", (nw, nh), (0, 0, 0, 0))
    sp = small.load()
    for cy in range(nh):
        for cx in range(nw):
            x = min(im.width - 1, int((cx + 0.5) * im.width / nw))
            y = min(im.height - 1, int((cy + 0.5) * im.height / nh))
            r, g, b, a = px[x, y]
            sp[cx, cy] = (r, g, b, 255 if a > 110 else 0)
    if nw > W or nh > H:
        k = min(W / nw, H / nh)
        small = small.resize((max(1, round(nw * k)), max(1, round(nh * k))), Image.NEAREST)
    sheet = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    sheet.paste(small, ((W - small.width) // 2, H - small.height), small)
    sheet.save(out)
    big = sheet.resize((W * 8, H * 8), Image.NEAREST)
    bg = Image.new("RGBA", big.size, (120, 170, 90, 255))
    bg.alpha_composite(big)
    bg.save(out.replace(".png", "-preview.png"))
    print(f"{src}: 一格约 {size:.1f} 像素，还原成 {nw}x{nh}")


if __name__ == "__main__":
    if sys.argv[1] == "diary":
        diary(sys.argv[2], sys.argv[3])
    elif sys.argv[1] == "grid":
        grid(sys.argv[2], sys.argv[3], int(sys.argv[4]), int(sys.argv[5]))
    elif sys.argv[1] == "icon":
        icon(sys.argv[2], sys.argv[3], int(sys.argv[4]), int(sys.argv[5]), int(sys.argv[6]) if len(sys.argv) > 6 else 14)
    else:
        prop(sys.argv[2], sys.argv[3], int(sys.argv[4]), int(sys.argv[5]))
