# House of the Dead VR Plus

A VR mod for THE HOUSE OF THE DEAD: Remake. It starts the headset, tracks your head and hands, and gives you
guns you really aim, two ways to reload, buttons you can change, and 15 weapon models made in Blender
(three versions of each gun). You need your own copy of the game. It changes no game files and needs no other mod.

![Aiming the pistol at a zombie in the first level](docs/level.jpg)

## Install

1. Get the five Unity files the mod needs, by following [UNITY-FILES.txt](UNITY-FILES.txt). You make them once with Unity's free editor.
   Skip this if the mod already works in your game.
2. Close the game and run `HotdVrPlus-Setup-<version>.exe`. It finds the game through Steam, or you can choose the folder.
   If the Unity files are not in the game yet, it asks for the folder you made in step 1.
3. Start SteamVR (or the program your headset uses for OpenXR), then the game. Without a headset the game starts as normal on the monitor.

Another VR mod cannot be installed at the same time: setup stops if it finds `TheHouseOfTheDead_VR.dll`.
Run a newer setup file over an old one to update. To remove the mod, use Windows' list of installed apps;
your settings file and BepInEx, the mod loader, stay. The setup file is not signed, so Windows may warn about an unknown publisher.

## Menus

Point at a menu with the gun and pull the trigger to choose. Pulling the other trigger points with that hand instead.
The right stick scrolls a list. The controllers also work like a gamepad: left stick to move, A to choose, B to go back,
and the grips to change tabs. Press both sticks to put yourself back in the middle.

![Pointing at the VR options with the gun](docs/menu.jpg)

## Controls

These are the defaults. Every button can be changed in the game's options, on the new **VR** tab.
"Lower" and "upper" are A and B on the right controller, X and Y on the left.

| Action | Default |
| --- | --- |
| Fire | Gun hand trigger |
| Reload, or eject the clip | Gun hand lower button (A) |
| Pause and open the options | Gun hand upper button (B) |
| Cock the gun | Other hand upper button, or pull the slide with the other hand |
| Next / previous weapon | Gun hand stick right / left |
| Change gun version | Gun hand stick up |
| Grab (foregrip, clip, slide) | Other hand grip |
| Flashlight | Other hand lower button |
| Pick a weapon directly | Not set |

**Aim down the sights** by raising the gun to your eye. Shots then land where the sights point, the laser
hides, and the gun is steadier.

![The view along the sights of every gun](docs/sights.jpg)

## Weapons

Three versions of each gun, changed with the stick or on the VR tab: pistol, assault rifle, crossbow, grenade launcher and stake gun.

![All 15 weapon models in the game](docs/guns.jpg)

Each gun has its own muzzle flash, and the pistol and rifle throw out brass shells. The grenade launcher drops its empties
when you reload. The crossbow keeps the game's own effect.

![The muzzle flash as the shooter sees it](docs/flash.jpg)

## Reload styles

- **Arcade** (default): point the gun off screen and press the reload button. Give Reload and Fire the same
  button to reload with the trigger, like the arcade cabinet.
- **Realistic** (pistol and assault rifle): press reload to eject the clip, reach to your waist with the
  other hand and grab a new one, and push it into the gun. If you fired the last round, cock the gun before
  it fires again. A round left in the chamber can still be fired, and then no cocking is needed.
  The crossbow, grenade launcher and stake gun have no clip and always use Arcade.

If the clips are too high or low for you, change "Clip height below head". If the gun points too high or low
in your hand, change "Gun angle in hand". Settings are saved in `BepInEx\config\HotdVrPlus.cfg`.

## Frame rate

HDRP, the game's graphics system, also sends the game's own camera to the headset, so the whole scene would be drawn twice.
The mod stops that, along with other drawing that nobody sees.
Two rows on the VR tab trade looks for speed:

- **Graphics detail**: Full, Fast (leaves out reflections and other effects that are hard to see) or
  Fastest (the default: also no shadows and no light in the fog, so distant scenery looks brighter).
- **Sharpness**: the size of the headset picture, on top of the SteamVR setting.

Measured with version 0.4 on a Vive Pro 2 at 90 Hz, 1880x1880 pixels per eye, RTX 3080 and Ryzen 7 5800X, at the start of level 1:
looking at the open scene it ran at 45 fps on Full, 52 on Fast and 89 to 90 on Fastest, also while firing. Busier scenes were not timed;
if one stutters, a Sharpness of 90% saves about a tenth of the graphics card's time. A game that misses 90 is held at 45 by
SteamVR's Motion Smoothing, which is why small savings can make a big jump.

## What comes from others

The setup file includes [BepInEx](https://github.com/BepInEx/BepInEx), HarmonyX, MonoMod and Cecil (all MIT), UnityDoorstop (CC0)
and Khronos' OpenXR loader (Apache-2.0).
The licence texts are in [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt), which is installed with the mod.
The mod also needs Unity's OpenXR, XR Management and Input System packages. Unity's licences do not clearly allow those to be shared
in a mod for someone else's game, so they are not in the setup file or in this repository.

## Assets

Everything here was modelled and rendered in Blender for this mod.

**Weapons**, three versions of each:

![All 15 weapons in the studio](docs/assets-weapons.jpg)

**Muzzle flashes**: burning gas rendered as real volumes, then shown in the game as a few crossed pictures.

![The pistol, assault rifle and grenade launcher firing](docs/assets-flashes.jpg)

**Empty shells** for the pistol, assault rifle and grenade launcher:

![The empty shells](docs/assets-shells.jpg)

`assets/weapons` holds the finished weapons: the Blender file, the model the game loads (`.hvm`) and its textures.
All of them are made by `blender/build_weapons.py`. `build.ps1` uses these when `build\weapons` is empty, so you do not need Blender.
`assets/effects` holds the muzzle flashes and empty shells, made by `blender/muzzle_flash.py` and `blender/shells.py`.
The pictures in this section are made by `blender/gallery.py`; the others come from the test runs, without a headset.

## Scripts

- `preview-variants.ps1`: quick pictures of all the weapons, without baking.
- `build-weapons.ps1`: models, textures and exports the weapons with Blender (about 8 minutes for all;
  `-Only pistol` for some). It stops if anything on a gun blocks the view along its sights.
- `build-effects.ps1`: renders the muzzle flashes and makes the shells (about 4 minutes; needs Blender, ffmpeg and Python with Pillow and numpy).
- `get-runtime.ps1`: collects BepInEx and Unity's OpenXR plugin from a game folder that has them, into `build\runtime`.
- `build.ps1`: builds the plugin and the test harness.
- `test.ps1`: runs the real game with no window, sound, headset, Steam or saving, and drives it with
  simulated hands. `-Parts menu` runs only that part; `pad` tests the menus and the view. Do not bake weapons at the same time.
  `-Parts speed` measures the frame rate; `profile` and `scripts` show where the time goes. These need an idle PC.
  `-Parts vr` runs on a connected headset instead, in a window, and times real frames. `HOTD_TEST_PERF=0` compares without
  the speed changes, `HOTD_TEST_LOADS=5` loads the level that many times.
- `install.ps1`: copies the mod into the game without the setup file. `install.ps1 -Uninstall` removes it.
- `build-installer.ps1`: makes the setup file in `build\installer` (needs Inno Setup 6). `test-installer.ps1`
  tries it on a stand-in game folder.
