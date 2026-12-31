# House of the Dead VR Plus

An add-on for the `TheHouseOfTheDead_VR` BepInEx mod for THE HOUSE OF THE DEAD: Remake.
It adds better weapon handling and five new weapon models made in Blender. It needs that mod and your
own copy of the game, changes no game files, and contains nothing taken from either.

## Controls

| Action | How |
| --- | --- |
| Aim | Point the gun. A red dot shows where the shot lands. |
| Reload | Point the gun at the floor, or bring your other hand to the magazine and squeeze its grip. The old reload button still works. |
| Change weapon | Flick the gun hand's stick left or right. |
| Steady with two hands | Hold the foregrip with the other hand's grip button. |

Settings are in `BepInEx\config\HotdVrPlus.cfg` after the first start. If the gun points too high or low
in your hand, change `GripAngle`.

## Scripts

- `build-weapons.ps1`: models, textures and exports the weapons with Blender. Preview pictures land in `build\weapons`.
- `build.ps1`: builds the plugin and the test harness.
- `test.ps1`: runs the real game with no window, sound, headset, Steam or saving, and drives it with simulated hands.
- `install.ps1`: copies the add-on into the game. `install.ps1 -Uninstall` removes it.
