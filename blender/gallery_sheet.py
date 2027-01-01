"""Lays the pictures for the readme out. Needs Pillow.
From gallery.py (build/gallery): docs/assets-weapons.jpg and docs/assets-shells.jpg.
From "test.ps1 -Parts looks" (build/testout/looks): docs/guns.jpg and docs/sights.jpg."""
from PIL import Image, ImageDraw, ImageFont
import os
R = os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace("\\", "/")
G, L, D = R + "/build/gallery/", R + "/build/testout/looks/", R + "/docs/"
ROWS = [("Pistol", "Pistol", ("black", "standard", "compact", "hunter")), ("AssaultRifle", "Assault rifle", ("black", "standard", "cqb", "marksman")),
        ("GrenadeLauncher", "Grenade launcher", ("black", "standard", "sawnoff", "heavy")), ("StakeGun", "Stake gun", ("black", "standard", "silver", "industrial")),
        ("Crossbow", "Crossbow", ("standard", "scout", "tactical"))]
NAMES = {"cqb": "CQB", "sawnoff": "sawn-off"}


def sheet(file, w, h, quality, picture, part=(0, 0, 1, 1)):
    s = Image.new("RGB", (w * 4, h * len(ROWS)), (14, 14, 16)); d = ImageDraw.Draw(s); f = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 22)
    for y, (gun, label, versions) in enumerate(ROWS):
        for x, v in enumerate(versions):
            i = Image.open(picture(gun, v)).convert("RGB")
            i = i.crop([round(p * (i.width, i.height)[n % 2]) for n, p in enumerate(part)])
            s.paste(i.resize((w, h), Image.LANCZOS), (x * w, y * h))
            d.text((x * w + 14, y * h + 8), f"{label}: {NAMES.get(v, v)}", font=f, fill=(228, 228, 230), stroke_width=2, stroke_fill=(20, 20, 22))
    s.save(D + file, quality=quality)


sheet("assets-weapons.jpg", 480, 300, 88, lambda gun, v: G + gun.lower() + ("" if v == "standard" else "_" + v) + ".png")
sheet("guns.jpg", 480, 270, 88, lambda gun, v: f"{L}game_{gun}_{v}.png", (0, .17, .76, .93))
sheet("sights.jpg", 480, 270, 88, lambda gun, v: f"{L}ads_{gun}_{v}.png", (.14, .22, .86, .94))
Image.open(G + "shells.png").convert("RGB").save(D + "assets-shells.jpg", quality=90)
