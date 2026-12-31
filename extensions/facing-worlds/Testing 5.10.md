# Facing Worlds 5.10 • desktop test pass

This is a test build for the existing CTF-Face scene. Run the 5.10 launcher once to install the new importer, runtime, shader and audio files and extract the animation frames. The Unity refresh menu alone cannot install the update. Keep the original game available.

## 5.10 checks

1. After setup, search BuildBatch.unity.log for [Face5.10]. Confirm flagtaken, ReturnSound, CaptureSound2 for red, CaptureSound3 for blue, E_Shot and Shell2. The summary counts native and generated cues. Verify the paths, especially if a game installation has custom sounds.
2. In a two-player test take an enemy flag. Respawn while carrying it and check for the return sound without a score. Take it again and bring it to your base with your own flag home. Only the scoring team's capture cue should play. Repeat on the other team. This version retains automatic return on carrier loss.
3. Fire the Enforcer at the sky and a nearby wall. Each shot spends one round, flashes at the barrel, ejects one brass case and has no yellow line. A wall hit adds brief sparks, dust and a temporary mark. Look for a bounce, a light clink and cleanup after three seconds. Switch weapons during a burst and check that cases finish normally.
4. Hold right mouse, then release. Check the sideways transition, recoil, return to upright and aim at the crosshair. At rest and while running, confirm the bottom of the arm remains outside the frame. Repeat at 4:3 and 16:9. Verify the VR hand grip and the other player's view are unchanged.
5. Check the shock beam, pulse beam and sniper scope. Run Refresh world twice. Confirm one pool of 20 Enforcer cases and 12 impact sets. No additional game packages or assets are needed in the repository.

## General regression pass

## What to check

1. Open the setup report. Find the frame total, torch count and cue counts in the Flames entry. Check BuildBatch.unity.log for the clip chosen per event. A zero torch count needs investigation. Verify the saved world ID and spawn before using SDK Build & Test.
2. Stand by each flag for five seconds. Look for folding at the free edge, a rigid staff and the correct emblem. Take and return a flag. Its base light should stay home. Check both flags with a second client.
3. Check warm torch pools, darker stone and red or blue spill at the stands. Enter each portal. Look for the compact white spark, colored haze, horizontal light on nearby walls, a brief arrival flash and a single teleport.
4. Walk, jump, land, take damage, respawn and collect health, ammo, armor and weapons. Check that rejected pickups stay silent. Listen for travel, flag and impact sounds. Some events use generated sounds when an imported clip is unavailable. Effects play locally. Music keeps its previous setup.
5. Enter Play mode and use Tools > Facing Worlds > Give all weapons (Play Mode). Check the actions below and the ammunition count. Switch weapons mid-shot. Confirm the old round continues and leaving the scope restores normal view. Repeat in a desktop client with map pickups.
6. Verify sky rotation, lower-right rest positions, hand and mirror views, HUD, Tab scoreboard, team spawns, bot and ammo. Refresh twice and check for duplicate objects and changes to the world link.

| Control | Primary | Right mouse |
| --- | --- | --- |
| 1 • Impact Hammer | Hold and release for a charged strike | Quick strike |
| 2 • Enforcer | Aimed shot | Faster sideways fire with spread |
| 3 • Bio Rifle | Lob gel | Hold to charge, release to spend up to eight rounds |
| 4 • Shock Rifle | Beam, including detonation of your own moving orb | Launch an orb |
| 5 • Pulse Gun | Plasma rounds | Hold a short-range beam |
| 6 • Ripper | Bouncing blades | Explosive blade |
| 7 • Minigun | Controlled fire | Faster fire with more spread |
| 8 • Flak Cannon | Seven fragments | Arcing explosive shell |
| 9 • Rocket Launcher | Hold to load, release to launch. Add right mouse to tighten the group | Hold and release bouncing grenades |
| 0 • Sniper Rifle | Rifle shot | Hold for a desktop camera scope |
| R • Redeemer | Straight missile | Guide by aiming. Click again to detonate |
| Q • Translocator | Throw or recall beacon | Travel when a clear landing is available |

## Limits of this build

Desktop weapon and flag motion uses frames from the installed game. Frame timing, lighting and gameplay values are tuned approximations. VR retains the hand model and uses right-hand Use and left-hand Grab. The scope is desktop only. Guided fire uses your aim direction without a missile camera. The hammer uses a quick strike, gel explodes on impact and the flak shell uses radial damage. Flag status and hits use the existing match system. The local effects do not add remote sound or projectile synchronization. Check performance, sight alignment, multiplayer damage, controller bindings and Udon compilation in the actual client before publishing.
