"""Cuts the chosen takes out of build/sounds_raw and writes assets/sounds. Each starts right at its hit, so it is heard when the hand moves."""
import os, wave
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
RAW, OUT = os.path.join(HERE, "..", "build", "sounds_raw"), os.path.join(HERE, "..", "assets", "sounds")
# sound: take, from, to (seconds), level of the loudest 50 ms in dB. The game's shots reach -11, its rain and music about -20.
PICKS = {
    "pistol_take": ("take_4163", .19, .37, -17), "rifle_take": ("take_4160", .37, .54, -17),
    "pistol_eject": ("pistol_eject_4122", .08, .46, -14), "rifle_eject": ("rifle_eject_4131", .00, .36, -13),
    "pistol_insert": ("pistol_insert_4140", .06, .34, -12), "rifle_insert": ("rifle_insert_4150", .16, .52, -11),
    "pistol_back": ("pistol_rack_4103", .76, .92, -14), "pistol_forward": ("pistol_rack_4103", .97, 1.20, -12),
    "rifle_back": ("rifle_rack_4113", .00, .36, -13), "rifle_forward": ("rifle_rack_4111", 1.00, 1.40, -11),
}
os.makedirs(OUT, exist_ok=True)
for name, (take, a, b, loud) in PICKS.items():
    with wave.open(os.path.join(RAW, take + ".wav")) as w:
        rate = w.getframerate()
        x = np.frombuffer(w.readframes(w.getnframes()), "<i2").reshape(-1, w.getnchannels()).mean(1)
    x = x[int(a * rate):int(b * rate)].astype(float)
    def level(y): return 10 * np.log10(np.convolve(y ** 2, np.ones(int(.05 * rate)) / int(.05 * rate)).max() + 1e-12)
    x /= abs(x).max()
    gain = 1.
    for _ in range(40):   # rounding off the peaks costs level, so go up to it in steps
        gain *= 10 ** ((loud - level(np.tanh(x * gain) * .95)) / 40)
    x = np.tanh(x * gain) * .95
    n, m = int(.002 * rate), int(.03 * rate)
    x[:n] *= np.linspace(0, 1, n); x[-m:] *= np.linspace(1, 0, m)
    with wave.open(os.path.join(OUT, name + ".wav"), "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(rate); w.writeframes((x * 32767).astype("<i2").tobytes())
    print(f"{name}: {len(x) / rate:.2f} s, loudest at {abs(x).argmax() / rate * 1000:.0f} ms, {level(x):.0f} dB")
