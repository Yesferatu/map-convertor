# Facing Worlds for VRChat

This opt-in extension builds on Scott Langford’s map-convertor. It keeps its own converter modules under this directory so the existing CLI, importer and packaging at the root can be reviewed independently. The original MIT license and attribution are in converter/LICENSE. This development snapshot adds a Unity 2022.3.22f1 VRChat Worlds path for CTF-Face. It assumes a local game installation. No Unreal map, package, exported model, recordings, account information or live world ID is supplied.

## Run on Windows

Use a backed-up VRChat Worlds project with the SDK, UdonSharp and TMP available. Save and close Unity. Install Python 3.8+ with Tk and double-click Install Facing Worlds.cmd. Select the project folder containing Assets and choose the game folder when prompted. You can also pass --project, --game, --unity and --output to the launcher. Default cache and logs are under your home Development directory. Save the linked scene before refresh. The installer updates recognized managed files and keeps backups. It does not publish a world.

## 5.10 update

Run the launcher once with the same game installation and project. The installer reuses the existing Botpack weapon export, checks local UnrealShare.u and UnrealI.u for additional sound effects and preserves the selected scene. See [the desktop test checklist](Testing%205.10.md) for sound assignments, primary and secondary fire, casing cleanup, desktop sleeve framing and VR checks. Casing and impact pools run locally. The original game files stay on the user's computer.

## Recover from the 5.9 sniper scope error

Version 5.9.1 fixes the scope shader and validates both shaders before creating the motion and scope assets. If the previous run stopped at `Check shader Scope`, close Unity and rerun `Install Facing Worlds.cmd` against the same project. Keep the export cache and the existing `Common/Facing59` folder. The installer recognizes the 5.9 files and reuses the scope mesh and render texture.

## Review the update

The first commit carries the previous 5.8.1 conversion, including the installer, strict asset checks, prepared poses, arena, local inventory, HUD, pickups, team and bot tests. The next commit adds animation and sound, light and portal adjustments and secondary fire. The third commit fixes the scope shader and adds recovery tests. The public launcher uses a project folder picker.

- converter/unreal2unity/visuals.py writes Unity-space wedge animation data from the local package.
- converter/unity/FacingMotionImporter.cs builds motion textures, materials, local lighting, scope and audio bindings in the editor.
- converter/unity/Common/Runtime holds the UdonSharp inventory, weapons, pickups and match events.
- converter/unreal2unity/resume.py and the baseline files manage incremental upgrades.
- See Testing 5.10.md for behavior, approximations and the client checklist.

Run `python -m pytest -q` from the converter subdirectory with pytest installed. Tests use synthetic packages and a simulated Unity worker. Actual editor compilation, GPU rendering, client performance and multiplayer behavior require testing in Unity and VRChat. The included fallback WAV effects are synthesized. The development tree is intentionally isolated so reusable changes can be selected for upstream integration.
