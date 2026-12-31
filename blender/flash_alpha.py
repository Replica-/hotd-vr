"""Turns a flash on black into one with transparency: python flash_alpha.py <picture>... Needs Pillow and numpy.

The brightest channel becomes how solid the fire is, so it can be laid over the scene without a black edge.
"""
import sys

import numpy as np
from PIL import Image

for path in sys.argv[1:]:
    rgb = np.asarray(Image.open(path).convert("RGB"), np.float32) / 255
    top = rgb.max(2, keepdims=True)
    colour = np.where(top > 0, rgb / np.maximum(top, 1 / 255), 0)
    solid = np.where(top <= .04045, top / 12.92, ((top + .055) / 1.055) ** 2.4)   # the game mixes in linear light
    Image.fromarray((np.concatenate([colour, solid], 2) * 255 + .5).astype(np.uint8), "RGBA").save(path, optimize=True)
