"""Generates src/QwikVal/Assets/qwikval.ico: a blue rounded square with a yellow magnifier (ring + diagonal handle).
Run:  python -I tools/make_icon.py   (no dependencies; PNG images inside the .ico)."""
import math, os, struct, zlib

BG = (28, 86, 200)       # deep blue (darker than the app accent, so the yellow stands out)
FG = (255, 206, 38)      # yellow
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
SS = 4                   # supersampling per axis


def inside_rrect(x, y, x0, y0, x1, y1, r):
    if x < x0 or x > x1 or y < y0 or y > y1:
        return False
    cx = min(max(x, x0 + r), x1 - r)
    cy = min(max(y, y0 + r), y1 - r)
    return (x - cx) ** 2 + (y - cy) ** 2 <= r * r


def seg_dist(x, y, ax, ay, bx, by):
    dx, dy = bx - ax, by - ay
    t = max(0.0, min(1.0, ((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy)))
    return math.hypot(x - ax - t * dx, y - ay - t * dy)


def render(size):
    # small icons get a slightly thicker ring so the Q stays readable
    thick = 0.135 if size <= 24 else 0.12
    out = bytearray()
    for py in range(size):
        out.append(0)  # PNG filter: none
        for px in range(size):
            r = g = b = n = 0.0
            for sy in range(SS):
                for sx in range(SS):
                    x = (px + (sx + 0.5) / SS) / size
                    y = (py + (sy + 0.5) / SS) / size
                    if not inside_rrect(x, y, 0.03, 0.03, 0.97, 0.97, 0.22):
                        continue
                    d = math.hypot(x - 0.47, y - 0.46)
                    ring = 0.285 - thick <= d <= 0.285
                    tail = seg_dist(x, y, 0.64, 0.63, 0.79, 0.78) <= thick / 2 + 0.005
                    c = FG if ring or tail else BG
                    r += c[0]; g += c[1]; b += c[2]; n += 1
            if n:
                out += bytes((round(r / n), round(g / n), round(b / n), round(255 * n / (SS * SS))))
            else:
                out += b'\0\0\0\0'
    return bytes(out)


def png(size, raw):
    def chunk(kind, data):
        body = kind + data
        return struct.pack('>I', len(data)) + body + struct.pack('>I', zlib.crc32(body) & 0xFFFFFFFF)
    ihdr = struct.pack('>IIBBBBB', size, size, 8, 6, 0, 0, 0)
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', ihdr) + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b'')


def ico(sizes):
    images = [png(s, render(s)) for s in sizes]
    head = struct.pack('<HHH', 0, 1, len(sizes))
    offset = 6 + 16 * len(sizes)
    entries = b''
    for s, img in zip(sizes, images):
        d = 0 if s >= 256 else s
        entries += struct.pack('<BBBBHHII', d, d, 0, 0, 1, 32, len(img), offset)
        offset += len(img)
    return head + entries + b''.join(images)


if __name__ == '__main__':
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    dest = os.path.join(root, 'src', 'QwikVal', 'Assets', 'qwikval.ico')
    data = ico(SIZES)
    with open(dest, 'wb') as f:
        f.write(data)
    # preview for humans
    with open(os.path.join(root, 'tools', 'icon-preview.png'), 'wb') as f:
        f.write(png(256, render(256)))
    print(f'wrote {dest} ({len(data)} bytes)')
