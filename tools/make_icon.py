import io, struct, sys
from PIL import Image, ImageDraw

BG_TOP, BG_BOT = (44, 52, 70), (20, 23, 30)
KEY = (64, 74, 94)
BLUE, ORANGE, GREEN = (74, 158, 255), (255, 159, 67), (102, 204, 136)

def draw(size):
    S = 4  # 4배로 그려서 줄인다
    W = size * S
    img = Image.new('RGBA', (W, W), (0, 0, 0, 0))
    # 둥근 사각형 배경(세로 그라데이션)
    grad = Image.new('RGBA', (W, W))
    gd = ImageDraw.Draw(grad)
    for y in range(W):
        t = y / (W - 1)
        gd.line([(0, y), (W, y)], fill=tuple(int(BG_TOP[i] + (BG_BOT[i] - BG_TOP[i]) * t) for i in range(3)) + (255,))
    mask = Image.new('L', (W, W), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, W - 1, W - 1], radius=int(W * 0.22), fill=255)
    img.paste(grad, (0, 0), mask)
    d = ImageDraw.Draw(img)
    # 어두운 바탕에서도 모양이 보이게 옅은 테두리
    d.rounded_rectangle([S, S, W - 1 - S, W - 1 - S], radius=int(W * 0.22) - S, outline=(88, 100, 124, 255), width=max(S, W // 64))
    if size <= 24:
        cols, rows, colors = 2, 2, [BLUE, KEY, KEY, ORANGE]
        pad, gap = 0.2, 0.08
    else:
        cols, rows, colors = 3, 2, [BLUE, KEY, GREEN, KEY, ORANGE, KEY]
        pad, gap = 0.14, 0.055
    area_w = W * (1 - 2 * pad)
    k = (area_w - gap * W * (cols - 1)) / cols
    area_h = k * rows + gap * W * (rows - 1)
    x0 = W * pad
    y0 = (W - area_h) / 2
    r = k * 0.24
    for i in range(cols * rows):
        c, rr = i % cols, i // cols
        x = x0 + c * (k + gap * W)
        y = y0 + rr * (k + gap * W)
        d.rounded_rectangle([x, y, x + k, y + k], radius=r, fill=colors[i] + (255,))
        if size > 24 and colors[i] == KEY:
            # 회색 키에는 작은 점(아이콘 자리)
            cx, cy, rd = x + k / 2, y + k / 2, k * 0.13
            d.ellipse([cx - rd, cy - rd, cx + rd, cy + rd], fill=(150, 160, 180, 255))
    return img.resize((size, size), Image.LANCZOS)

def dib(im):
    """32비트 BMP(DIB) 항목: 오래된 프로그램과 System.Drawing.Icon도 읽을 수 있게(256은 PNG)."""
    w, h = im.size
    px = im.convert('RGBA').load()
    rows = []
    for y in range(h - 1, -1, -1):
        rows.append(b''.join(struct.pack('BBBB', *(px[x, y][2], px[x, y][1], px[x, y][0], px[x, y][3])) for x in range(w)))
    mask_row = ((w + 31) // 32) * 4
    head = struct.pack('<IiiHHIIiiII', 40, w, h * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    return head + b''.join(rows) + b'\x00' * (mask_row * h)

def write_ico(path, sizes):
    images = []
    for s in sizes:
        im = draw(s)
        if s >= 256:
            b = io.BytesIO(); im.save(b, 'PNG'); data = b.getvalue()
        else:
            data = dib(im)
        images.append((s, data))
    header = struct.pack('<HHH', 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries, data = b'', b''
    for s, blob in images:
        entries += struct.pack('<BBBBHHII', 0 if s >= 256 else s, 0 if s >= 256 else s, 0, 0, 1, 32, len(blob), offset + len(data))
        data += blob
    open(path, 'wb').write(header + entries + data)

write_ico(sys.argv[1], [16, 20, 24, 32, 40, 48, 64, 128, 256])
# 미리보기: 여러 크기를 밝은·어두운 바탕에
sizes = [256, 128, 64, 48, 32, 24, 16]
width = sum(sizes) + 30 * (len(sizes) + 1)
prev = Image.new('RGB', (width, 640), (245, 246, 248))
pd = ImageDraw.Draw(prev)
pd.rectangle([0, 320, width, 640], fill=(30, 32, 38))
x = 30
for s in sizes:
    im = draw(s)
    prev.paste(im, (x, 160 - s // 2), im)
    prev.paste(im, (x, 480 - s // 2), im)
    x += s + 30
prev.save(sys.argv[2])
