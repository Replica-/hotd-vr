# House of the Dead VR Plus

An add-on for the `TheHouseOfTheDead_VR` BepInEx mod for THE HOUSE OF THE DEAD: Remake.
It adds better weapon handling, two ways to reload, buttons you can change, and 15 new weapon models
made in Blender (three versions of each gun). It needs that mod and your own copy of the game, changes
no game files, and contains nothing taken from either.

## Controls

These are the defaults. Every button can be changed in the game's options, on the new **VR** tab.
"Lower" and "upper" are A and B on the right controller, X and Y on the left.

| Action | Default |
| --- | --- |
| Fire | Gun hand trigger |
| Reload, or eject the clip | Gun hand lower button |
| Cock the gun | Gun hand upper button, or pull the slide with the other hand |
| Next / previous weapon | Gun hand stick right / left |
| Change gun version | Gun hand stick up |
| Grab (foregrip, clip, slide) | Other hand grip |
| Flashlight | Other hand lower button |
| Pause | Other hand upper button |
| Pick a weapon directly | Not set |

**Aim down the sights** by raising the gun to your eye. Shots then land where the sights point, the laser
hides, and the gun is steadier.

## Reload styles

- **Arcade** (default): point the gun off screen and press the reload button. Give Reload and Fire the same
  button to reload with the trigger, like the arcade cabinet.
- **Realistic** (pistol and assault rifle): press reload to eject the clip, reach to your waist with the
  other hand and grab a new one, and push it into the gun. If you fired the last round, cock the gun before
  it fires again. A round left in the chamber can still be fired, and then no cocking is needed.
  The crossbow, grenade launcher and stake gun have no clip and always use Arcade.

If the clips are too high or low for you, change "Clip height below head". If the gun points too high or low
in your hand, change "Gun angle in hand". Settings are saved in `BepInEx\config\HotdVrPlus.cfg`.

## Scripts

- `preview-variants.ps1`: quick pictures of all the weapons, without baking.
- `build-weapons.ps1`: models, textures and exports the weapons with Blender (about 8 minutes for all;
  `-Only pistol` for some). It stops if anything on a gun blocks the view along its sights.
- `build.ps1`: builds the plugin and the test harness.
- `test.ps1`: runs the real game with no window, sound, headset, Steam or saving, and drives it with
  simulated hands. `-Parts menu` runs only that part. Do not bake weapons at the same time.
- `install.ps1`: copies the add-on into the game. `install.ps1 -Uninstall` removes it.
