"""Records the gun handling sounds with Stable Audio 3 Medium in a local ComfyUI, several takes of each.

  python audio/make_sounds.py [name ...]     writes build/sounds_raw/<name>_<seed>.wav; then run pick_sounds.py
"""
import os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "build", "sounds_raw")
SFX = os.path.expanduser("~/.claude/skills/soundfx/sfx.py")
SOUNDS = {
    "pistol_rack": (2, "semi-automatic pistol slide being racked once, slide pulled back then released and slamming forward, crisp metallic clicks, close up, dry, no gunshot"),
    "rifle_rack": (2, "assault rifle charging handle pulled back once then released, bolt slamming forward, heavy metallic clack, close up, dry, no gunshot"),
    "pistol_eject": (1.5, "pistol magazine release button clicked and the magazine sliding out of the grip, short metallic click and slide, close up, dry, no gunshot"),
    "rifle_eject": (1.5, "assault rifle magazine released and pulled out, solid click and metal scrape, close up, dry, no gunshot"),
    "pistol_insert": (1.5, "pistol magazine pushed firmly into the grip, single solid metallic click as it locks in, close up, dry, no gunshot"),
    "rifle_insert": (1.5, "assault rifle magazine slapped into the gun, single heavy solid metallic clunk as it locks in, close up, dry, no gunshot"),
    "take": (1.5, "loaded gun magazine pulled out of a nylon belt pouch, soft cloth rustle with a faint metal rattle, close up, dry"),
}
for i, (name, (seconds, prompt)) in enumerate(SOUNDS.items()):
    if len(sys.argv) > 1 and name not in sys.argv[1:]: continue
    subprocess.check_call([sys.executable, SFX, "--prompt", prompt, "--out", OUT, "--seconds", str(seconds), "--n", "4", "--seed", str(4100 + 10 * i), "--name", name])
