"""Генерация app.ico для OpsViz Rework (Pillow). Запуск: python tools/make_icon.py"""
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "src" / "OpsVizRework.App" / "Assets"
OUT.mkdir(parents=True, exist_ok=True)

S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)

# Тёмная скруглённая подложка
d.rounded_rectangle((36, 36, S - 36, S - 36), radius=232, fill=(12, 27, 41, 255))
# Тонкая бирюзовая рамка
d.rounded_rectangle((36, 36, S - 36, S - 36), radius=232, outline=(22, 136, 143, 255), width=18)

# Три узла: резервуар (слева), узел-установка (центр), приёмник (справа)
teal = (43, 210, 200, 255)
teal_dark = (11, 138, 143, 255)
gold = (242, 180, 65, 255)
white = (241, 247, 251, 255)


def bezier(p0, p1, p2, p3, steps=80):
    pts = []
    for i in range(steps + 1):
        t = i / steps
        u = 1 - t
        x = u**3 * p0[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t**3 * p3[0]
        y = u**3 * p0[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t**3 * p3[1]
        pts.append((x, y))
    return pts


# Верхняя дуга слева направо (гладкая)
d.arc((220, 246, 804, 812), start=200, end=340, fill=teal, width=56)
# Нижняя обратная дуга (пунктиром, гладкие сегменты)
for start in range(20, 160, 22):
    d.arc((220, 246, 804, 812), start=start, end=min(start + 12, 160), fill=gold, width=30)

# Левый узел — «резервуар»: скруглённый прямоугольник
d.rounded_rectangle((128, 368, 332, 664), radius=72, fill=white)
d.rounded_rectangle((168, 420, 292, 612), radius=44, fill=teal_dark)
d.ellipse((204, 456, 256, 508), fill=teal)
# Центр — ромб/установка
cx, cy, r = 512, 512, 132
d.polygon([(cx, cy - r), (cx + r, cy), (cx, cy + r), (cx - r, cy)], fill=white)
d.polygon([(cx, cy - r + 46), (cx + r - 46, cy), (cx, cy + r - 46), (cx - r + 46, cy)], fill=teal)
d.ellipse((cx - 24, cy - 24, cx + 24, cy + 24), fill=(12, 27, 41, 255))
# Правый узел — приёмник
d.rounded_rectangle((692, 368, 896, 664), radius=72, fill=white)
d.rounded_rectangle((732, 420, 856, 612), radius=44, fill=gold)
d.ellipse((768, 540, 820, 592), fill=(12, 27, 41, 255))

# Индикатор проблемы — маленькая красная точка у правого нижнего угла
d.ellipse((804, 750, 900, 846), fill=(12, 27, 41, 255))
d.ellipse((820, 766, 884, 830), fill=(230, 76, 76, 255))

img.save(OUT / "app.png")
sizes = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)]
img.save(OUT / "app.ico", format="ICO", sizes=sizes)
print("saved", OUT / "app.ico")
