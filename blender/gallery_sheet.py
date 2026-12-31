"""Lays the pictures from gallery.py out for the readme. Needs Pillow."""
from PIL import Image, ImageDraw, ImageFont
import os, sys
R = os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace("\\", "/")
G, D = R + "/build/gallery/", R + "/docs/"
rows=[("pistol","Pistol",("standard","compact","hunter")),("assaultrifle","Assault rifle",("standard","cqb","marksman")),("crossbow","Crossbow",("standard","scout","tactical")),("grenadelauncher","Grenade launcher",("standard","sawnoff","heavy")),("stakegun","Stake gun",("standard","silver","industrial"))]
s=Image.new("RGB",(1920,2000)); d=ImageDraw.Draw(s); f=ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf",26)
for y,(w,label,vs) in enumerate(rows):
    for x,v in enumerate(vs):
        s.paste(Image.open(G+w+("" if v=="standard" else "_"+v)+".png").convert("RGB"),(x*640,y*400))
        d.text((x*640+18,y*400+12),f"{label}: {v.replace('cqb','CQB')}",font=f,fill=(225,225,228))
s.save(D+"assets-weapons.jpg",quality=88)
Image.open(G+"shells.png").convert("RGB").save(D+"assets-shells.jpg",quality=90)
