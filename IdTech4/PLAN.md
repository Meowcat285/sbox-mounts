# Doom 3 mount: plan for playable maps in Sandbox

Written 2026-12-03 for future sessions. It covers making the campaign maps playable inside the existing Sandbox game, in the way Half-Life 2 could be played in Garry's Mod. The script VM comes first, and the weapons get redone on top of it, mainly for feel. Weapons, NPCs and likely other entities also have to work outside the maps. Update this file as phases land, and record what was verified, what was assumed and what was skipped.

## Goals and boundaries

- **Target:** the 28 single-player maps in `base/maps/game/` and Resurrection of Evil's 12 (see "Resurrection of Evil" below), played in Sandbox (`facepunch.sandbox`, the mount's `ParentPackage`), solo first and multiplayer later.
- **Resurrection of Evil is in scope (user, 2026-12-03).** Since id merged its Steam listings in August 2022, every Steam owner of Doom 3 or BFG Edition also owns RoE (app 9070), so it can be treated as always available.
- **BFG Edition is out of scope (user, 2026-12-03):** it's less well documented and understood. That includes The Lost Mission, which only ships with BFG.
- **Upstream:** the mount is meant to go to Facepunch/sbox-mounts eventually. Their GoldSrc mount is the model to follow: Half-Life playable in Sandbox, built on the engine's own gameplay types. See "Precedent" below.
- **Stays in the mount:** whatever makes Doom 3 content work in any host game: entities, movers, GUIs, weapons, monsters (AI included), map scripts, level changes.
- **Out of scope for now (possible separate game later):** Doom 3's own player rules (stamina, flashlight rules), HUD, main menu, difficulty. (In scope since 2026-12-05: the PDA, as a weapon, see Phase 2; and, on Doom 3 maps, the parts of the HUD that map content drives: objectives, the radio (comms) window, audio logs, tips, pickup notices, location; see Phase 4. Health, armor, ammo and weapon readouts stay Sandbox's.) The question to ask of each feature is "would the map look broken in Sandbox without it?"
- **Works outside the maps (user, 2026-12-03):** weapons, NPCs and likely other entities must work on their own too: spawned from Sandbox's spawn menu, placed in any scene, or used in another mount's map. A Doom 3 map is one place they appear, not something they depend on. Concretely:
  - Each spawnable thing is a mount prefab (as weapons and ammo already are), built from its entityDef, with everything it needs on it.
  - Nothing reaches for a map-only object (`MapInstance`, the map's script namespace, `Doom3Entity` names) without working when it's missing.
  - Anything shared (the script runtime, entity name lookup) belongs to the scene, not the map.
- **Clean-room rule:** never read or reference id's GPL Doom 3 source (or source ports' source). Work only from the shipped game files and from disassembly of `Doom3.exe` / `gamex86.dll`. Running dhewm3 as a black box for reference shots is fine (skills `doom3-reference-shots`, `doom3-gui-reference`).
- **Check, don't assume:** every behaviour taken from the game names where it was confirmed (file, or exe/dll address). Anything else is listed as an assumption.

## Precedent: upstream GoldSrc (`upstream/main`, `GoldSrc/Code/`)

- **Player:** the engine's `PlayerController`, so it works with whatever the host spawns.
- **Health:** `MapState.PlayerVitals( player )` finds the host's vitals through `Component.IDamageable` with `MaxHealth > 0`. The mount never references Sandbox's player class.
- **Weapons and ammo:** `BaseInventoryComponent` / `BaseInventoryItem`, with touch pickup through the holder's inventory. Ammo items are the mount's own `Doom3Ammo` component, which gives into the inventory's reserve, as Sandbox's inventory takes only weapons from the world.
- **Monsters:** `Sandbox.Npcs.BaseNpc` subclasses.
- **Level changes** (`ChangeLevel.cs`):
  - Solo (`MapState.SoloCampaign`, meaning host, one connection, not dedicated): swaps `MapInstance.MapName` in place and carries the player and NPCs over.
  - Multiplayer: `LaunchArguments.Map = …; Game.Load( Game.Ident, keepClients: true )`.
- **Checkpoints:** found Sandbox's `Sandbox.SaveSystem` by name through `TypeLibrary` and saved a per-entity snapshot (`MapState.Checkpoint.cs`). This is the way to reach the host game without referencing it.

How a game or host can reach mount code: mount assemblies' exposed types go into the game's TypeLibrary without a package dependency (`sbox-public/engine/Sandbox.Engine/Game/Mount/Directory.cs`, `AddAssembly` / `AddTypeAssembly`). Libraries (`Project.Libraries`) are deprecated, so don't build on them.

## What's there now (2026-12-03)

- **Maps:** `MapLoader` builds scenes from `.proc` / `.cm` / `.map`. `info_player_start` and `info_player_deathmatch` already become `SpawnPoint`s (`MapLoader.cs`, `spawnClasses`).
- **Entities:**
  - `Doom3Door`, `Doom3Rotating`, `Doom3Trigger`, `Doom3CountTrigger`, `Doom3DoorTrigger`
  - `Doom3Entity` (names and targets), bind
  - `Doom3Gui` (GUIs, RoQ video)
  - `Doom3Projectile`, particles
- **Weapons:** `Doom3Weapon : BaseCombatWeapon`, with each `weapon_*.script` translated by hand into C# iterators in `Doom3Weapon.Scripts.cs`. See "Weapons" below.
- **Missing:**
  - no script execution: most locked doors stay locked, and movers, elevators and cinematics don't run
  - no `func_mover`, `idSound`, `idTarget_*` or emitters with logic
  - no level changes
  - no health or armor items
  - monsters idle

### What the maps use

Spawn classes over the 28 single-player maps, resolved through entityDef `inherit` (counted 2026-12-03):

| Spawn class | Count | | Spawn class | Count |
|---|---|---|---|---|
| idStaticEntity | 13,981 | | idTarget_Remove | 308 |
| idLight | 12,816 | | idAFEntity_Generic | 258 |
| idSound | 5,227 | | idTarget_FadeEntity | 253 |
| idItem | 3,133 | | idExplodingBarrel | 227 |
| idTrigger_Multi | 1,613 | | idAnimated | 189 |
| idDoor | 1,317 | | idSpawnableEntity | 181 |
| idMover | 1,252 | | idTrigger_Hurt | 177 |
| idMoveable | 1,221 | | idPDAItem | 151 |
| idFuncEmitter | 1,065 | | idAI (plus ~1,869 `monster_*` that didn't resolve) | 125 |
| idPathCorner | 673 | | idCameraAnim / idCameraView | 103 / 52 |
| idLocationEntity | 601 | | idTrigger_Count | 103 |
| idEntityFx | 515 | | idPlayerStart | 75 |

`target_endLevel` (spawn class `idTarget_EndLevel`, keys `nextMap`, `guiName`, `endOfGame`; `def/target.def`) appears 30 times. The `?trigger` / `?monster` rows of the count didn't resolve a spawn class; check how their defs inherit before relying on these numbers.

### The game's scripts

The game ships about 103 `.script` files in the `.pk4`s, under `script/`:

- `doom_main.script` includes everything else, starting with `doom_defs`, `doom_events`, `doom_util`, `weapon_base` and `ai_base`.
- `doom_events.script` declares **410 native events** (`scriptEvent <type> <name>( … )`). The game's scripts call about 396 of them; this count was matched by name and may include a few false positives. Weapons use 59, maps 93 and AI 210.
- **28 `map_*.script`** (about 630 KB, 833 functions), each in its own `namespace map_<name>`.
  - The natives they use most are `trigger`, `time`, `waitFor`, `rotateOnce`, `wait` and `move`, then `decelTime`, `accelTime`, `bind`, `startSoundShader`, `moveTo` and `getEntity`.
  - After those come `setShaderParm`, `setGuiParm`, `getColor`/`setColor`, `hide`/`show`, `fadeSound`, `remove` and `killthread`.
- **36 `ai_*.script`** (about 480 KB). Objects such as `monster_base : ai` and `monster_demon_imp : monster_base`.
- **13 `weapon_*.script`**: `object weapon_base` declares the fields the game sets (`WEAPON_ATTACK`, `WEAPON_RELOAD`, `WEAPON_RAISEWEAPON`, `WEAPON_LOWERWEAPON`, the `WEAPON_NET*` flags) and the functions it calls (`EnterCinematic`, `OwnerDied`, `UpdateSkin`, `GetFireAnim`, …).
- **Constructs, counted with rough grep:**
  - about 678 `#define`, with no `#if`
  - `#include`, `namespace` (32), `::` scoping (about 1,450)
  - `$name` entity references (about 8,800)
  - `thread` (about 745), `eachFrame` (92), `switch` (13)
  - `object` declarations with single inheritance
  - types `float`, `vector`, `string`, `entity`, `boolean`, `void` and object types

### Resurrection of Evil (checked 2026-12-03)

- **Install:** `Doom 3/d3xp/` in the same install (the app 9070 manifest's `installdir` is "Doom 3"). Six pk4s (`pak000`–`pak001`, `game00`–`game03`), 5,211 files, 67 of which replace a base file. It's a mod over `base`: load base, then d3xp on top.
- **The mount today:** `Doom3Mount` mounts only `base` and says RoE "is another game". `Formats/Ase.cs` already looks under `/d3xp/` for one thing. Decide between a second mount (ident `d3xp`, folders `base` then `d3xp`) and one mount that serves both; the GoldSrc and Source mounts' per-game mounts are the precedent for the first.
- **Its own game code:** `d3xp/gamex86.dll` (2.3 MB, against base's 2.2 MB). Every behaviour checked in base's dll has to be checked again in RoE's before it's assumed to be the same.
- **Maps:** 12 single-player maps (`erebus1`–`erebus6`, `phobos1`–`phobos4`, `deltax`, `hell`) and 8 multiplayer maps (`d3ctf1`–`4`, `d3xpdm1`–`4`).
  - Spawn classes the base maps don't use: `idAFEntity_Harvest` (146), `idShockwave` (16), `idPortalSky` (6).
  - Many `monster_*` / `trigger_*` / `func_*` classnames didn't resolve in this count either, so check how their defs inherit.
- **Scripts:** 51 `.script` files (about 630 KB). `d3xp_main.script` includes 40 files, starting with `d3xp_events.script`.
  - **New weapons:** `weapon_shotgun_double`, `weapon_grabber`, `weapon_bloodstone_passive`, `weapon_bloodstone_active1`–`3` (the Artifact).
  - **New AI:** the hunters (helltime, berserk, invul), Maledict, bruiser, sentry, forgotten one, the RoE vulgar, trite jump, ancient turret and others.
  - **New map scripts:** 16 `map_*.script`.
- **Natives:** `d3xp_events.script` declares 52 events, 51 of them new. The rest come from base's `doom_events.script`.
  - **Gameplay:** helltime / powerups (`isPowerupActive`, `setPowerupTime`, `stopHelltime`), the grabber (`grabberGrabDistance`).
  - **Weapon effects:** `startWeaponLight` / `Particle` / `Smoke`, `ejectBrass`, `launchProjectilesEllipse`.
  - **Emitters:** `startEmitter` / `stopEmitter`.
  - **GUIs:** `getGuiParm`, `setGui`, `guiNamedEvent`.
  - **Physics:** `setGravity`, `setVelocity`, `setTorque`.
  - **Rendering and inventory:** bloom, `startWarp`, inventory items.
  - **Maths:** `randomInt`, `asin`, `acos`, `rotateVector`.
- **How RoE's scripts are put together (found 2026-12-04, d3xp/gamex86.dll 0x10042b3e and 0x100fcf96):** it compiles `script/doom_main.script` (base's, with d3xp's 67 replaced files layered over it), then `script/<fs_game_base>_main.script` and `script/<fs_game>_main.script` if they exist, which for RoE is `script/d3xp_main.script`. `#define`s carry over from one to the next (d3xp_main uses `true` without including doom_defs).
- **Order:** build the VM against base first, then run RoE's scripts through the same compiler as the first test that it isn't overfitted to base. Done 2026-12-04: RoE compiled with no changes beyond what base needed.

## Phase 1: script VM (first)

**Done (user, 2026-12-06), with these known gaps carried forward** (detail in packages 5c to 5e below):
- Doors run one frame ahead of the game for the whole move (same duration); cause not found.
- Dormancy: the game seems to freeze far-away movers (Mars City 1's scan_anchor and security_cannon never advance in dhewm3); the mount runs every mover. Undecided; it changes script timing.
- Two ~20 ms `Doom3Scripts` spikes on alphalabs4, not looked at.
- Riding, untested: a client slow for long, two clients riding at once, a host stall during a client's ride, sideways or turning movers and doors on clients under the game-clock playback; bandwidth of the per-update message with many clients.
- ~~A client that joined before the host's first Doom 3 map doesn't follow it; script `setKey` isn't synced.~~ Fixed in package 6c (2026-12-06).
- After a same-map reload, one connected client came out 3 to 5 of 61 network props short (package 6c; cause not found, not shown to be new).
- ~~Never run: door `player_only`; erebus3, phobos3, erebus4's elevator `setGui`.~~ Run in package 6b (2026-12-06).
- Never run: a heavy-map trace diff; a sound-driven light against dhewm3; delta1's red light; dedicated server; the user's listening pass.
- ~~Fog and blend lights aren't drawn.~~ Drawn since package 6a (2026-12-06).
- Engine side, worth reporting upstream: the editor startup hang on 26.12.06 (`+script_warmup_startup 0`), and `MapInstance` network-spawning before properties are set.
- By decision: the camera trails a lift by ~2.7 u at very high frame rates (Sandbox's eye easing; the base game isn't edited).

The VM unblocks map progression, lets the weapons run their real scripts, and gives AI a home. It also replaces the hand-translated id code in the repo, which matters for upstreaming.

### Status (2026-12-04)

**Done, engine-free, in `Code/Script/`** (namespace `IdTech4.Scripting`):
- `ScriptLexer`, `ScriptPreprocessor` (`#include`, `#define` with parameters, `#undef`, `#if`/`#ifdef`/`#ifndef`/`#else`/`#endif`; `TakeTokens()` keeps defines for the next compile), `ScriptCompiler` (single pass, declare before use, as the game), `ScriptOperators` (the dll's operator table), `ScriptProgram` (functions, objects, events, globals, constants), `ScriptRuntime` + `ScriptThread` (stack VM, scheduler, built-in natives), `ScriptEntity` (name, script object fields, event handler), `ScriptMath`.
- **Compiles everything:** base `doom_main` (1,713 functions, 51 objects, 396 events, 74,668 instructions, about 300 ms), RoE `doom_main` + `d3xp_main` (2,578 functions, 70 objects, 449 events), and every multiplayer map's `maps/game/mp/*.script` on top of each.
- **Matches the game's compiler on 160 of 161 test scripts** (ok or error). The one difference: the game rejects a `scriptEvent` its C++ code doesn't have ("Unknown event"); we can't know that list beyond `doom_events.script`.
- **Matches the game at run time:** three probe scripts (about 230 printed lines: operators, formatting, vectors, booleans, strings, threads, waits, `killthread`, method dispatch, constructors and destructors, null entities) print exactly what dhewm3 prints, tic by tic and thread by thread. Only thread numbers differ (the game also runs player and weapon threads).
- **In the editor (2026-12-04, play mode, Mars City 1):** the mount compiles the scripts in about 230 ms on first use; 1,906 entities get a `Doom3Entity`; worldspawn starts `map_marscity1::main`, which does exactly what its source says (three `cacheSoundShader`, one `sys.trigger`). Firing the map's 5 entities with `call` keys ran their functions with waits, `waitFor`, `sys.trigger` and door `open`/`close`/`lock`, and no script warnings. Of the 18 events they called, 8 are implemented; the other 10 are movers (`rotateOnce`, `time`, `accelTime`, `decelTime`, `move`, `startSpline`), `setShaderParm`, `startSoundShader`/`stopSound` and `setGuiParm`. Not tried: Admin's locked doors, an elevator, multiplayer, a heavy map's per-frame cost.
- **Engine side:** `Doom3ScriptSystem` (a `GameObjectSystem`, one runtime per mount per scene, made on first use, ticked at 60 Hz on the host, `$name` lookup that prefers the asker's own map), `Doom3Entity` now on every map entity with its keys, `Mount` and a lazily made `ScriptEntity`; worldspawn's `call`/`callN` keys start the map script; triggers run their `call` key after their targets; `IDoom3ScriptEvents` lets components answer events (doors: `open`, `close`, `lock`, `isOpen`, `isLocked`, and `waitFor` while moving); `Doom3EntityEvents` has origin/angles, hide/show, remove, activate, keys, targets, bind; `sys.trigger`. Console commands `doom3_script_coverage` and `doom3_script_threads`. `IdTech4Mount.Scripts` compiles once per mount (`ScriptFiles` is virtual for RoE).
- **Coverage, offline:** base scripts call 290 distinct events (42 `sys.`), RoE 344. The runtime answers 32 / 36 of them by itself (threads, time, printing, maths, strings); the engine side adds about 25 more.

**Movers (2026-12-04, "Map natives" item 2, done):**
- **Code:** `Code/Physics/MoverMotion.cs` (engine-free idMover + parametric physics: `Extrapolate`, stages, every mover event), `Code/Physics/SplineMotion.cs` (`curve_Nurbs` paths), `Code/Components/Doom3Mover.cs` (puts it on the GameObject in local space, answers the events). `MapLoader.AddMover` handles spawn classes `idMover`, `idBobber` (func_bobbing), `idPendulum` (func_pendulum). `Doom3ScriptSystem` runs movers' physics each 60 Hz frame before the scripts, even in scenes with no script runtime, and `GameTime` is its millisecond clock. `restorePosition` is in `Doom3EntityEvents`. `sys.waitFor` now asks `IScriptEventHandler.StartWaiting()` (movers follow the game's callback; everything else keeps `IsBusy`).
- **Events:** `time`, `speed`, `accelTime`, `decelTime`, `move`, `moveTo`, `moveToPos`, `rotateOnce`, `rotate`, `rotateTo`, `rotateUpTo`, `rotateDownTo`, `stopMoving`, `stopRotating`, `isMoving`, `isRotating`, `bob`, `sway`, `startSpline`, `stopSpline`, `enable`/`disableSplineAngles`, `removeInitialSplineAngles`, `restorePosition`, `activate` (starts the mover's own curve). `accelSound`/`decelSound`/`moveSound` do nothing, as in idMover (0x100f39a0). `openPortal`/`closePortal` do nothing (no area portals in the mount).
- **Facts from base gamex86.dll** (more in the code's comments): event table 0x101e3330; vtable 0x101b8fbc (DoneMoving 0x1005adc0, DoneRotating 0x1005ae60, BeginMove 0x1005cb80, BeginRotation 0x1005d090).
  - `time`/`accelTime`/`decelTime` store whole ms rounded to nearest (fistp). `time` clears the speed and `speed` the time. Spawn keys `move_time` (1), `accel_time`, `decel_time`, `move_speed` (0x1005c200).
  - BeginMove rounds the accel and decel times up to 16 ms frames (0x100f39b0), lengthens the move by what they grew, and, with a speed, sets the time to (distance - speed·(a+d)/2)/speed + a + d (or a + d if the ramps alone cover it), rounded up to a frame. If a + d is more than the time, accel becomes round16(time·a/(a+d)) and decel the rest. Velocity = delta·1000/(time - (a+d)/2). Stages: accel-linear, linear, decel-linear extrapolations, each starting at the frame the last ended (RunPhysics 0x100246c0 fires reachedpos when previous < end ≤ now), then it snaps to the destination. Rotations do the same but ignore the speed (a zero time becomes 1 ms).
  - Extrapolation formulas (0x1011ac2a): accel-linear ½f²d, decel-linear (f - ½f²)d, accel-sine (1 - cos(fπ/2))·d·0.70710677, decel-sine sin(fπ/2)·d·0.70710677. The constant is the dll's, not 2/π.
  - `move` directions (0x1005c600): UP/DOWN and REL_UP/REL_DOWN are straight up/down; LEFT/RIGHT/FORWARD/BACK use the mover's own yaw only; REL_LEFT/RIGHT/FORWARD/BACK use all its angles; any other angle is a world yaw made local to the bind master. `moveTo`/`moveToPos` take world points made local.
  - `rotate` (continuous) sets the destination to rate·(time - (a+d)/2) and never stops without a decel. `rotateUpTo`/`DownTo` only change one axis of the last destination and go ±360 the right way. Finished rotations normalise to [0, 360).
  - `sys.waitFor` on a mover (0x1005ad10) waits for its last command's kind only (rotate, or move/spline), once: the command is then forgotten, so a second waitFor returns at once. BeginMove/BeginRotation drop a waiting thread; the game would leave it waiting for ever, the mount wakes it.
  - Bobbers (0x10060100): decel-sine NOSTOP from game time phase·1000 ms, duration speed·500, speed 2·height on z (or x_axis/y_axis), defaults speed 4 / height 32. So the swing is height·speed·0.707 and the period 2·speed s, not what def/func.def's text says. Pendulums (0x100603e0): roll decel-sine, duration 500/freq, speed 2·speed, freq default sqrt(1066/(3·length))/2π with length = |model mins z| ≥ 8. `bob`/`sway` events similar (sway swings exactly by depth).
  - Splines (0x100612c0, 0x1002f8e0, 0x1002c200, 0x1011ca30): `curve_Nurbs` points are world; order-4 NURBS over knot times spread evenly over the move time; the mover moves along the arc length with the accel/decel profile (Romberg order 5 per knot pair, Newton ≤ 32 steps to 0.01); spline angles on by default (constructor 0x10060b19).
  - Game time: vanilla adds 16 ms per tic (0x1003c0aa), dhewm3 16/17. The mount's mover clock is real time like dhewm3's (and like the script clock), so it's 4% faster than vanilla Doom3.exe.
- **Verified against dhewm3** (`doom3-entity-trace`, Mars City 1, the map script and the intro camera off): the harness replays the trace's events on `MoverMotion` and diffs per tic over 720 tics. windshutter1_1 (rotateOnce 180 with accel 1 s / decel 0.5 s), scan_anchor (move UP, rotateOnce roll, move SOUTH), scan_thing_1 (rotating while bound to the moving anchor), security_cannon (rotateOnce with decel, continuous rotate, stopRotating), hanger_fog_mover (speed with ramps, then time with oversized ramps), mc_mouse1 (startSpline, accel/decel 1 s). Largest error: 0.0011 units and 0.044°, except windshutter's first moving tic at 0.034° (dhewm3 reported 0 there). Bobbers and pendulums: start, duration and speed match the trace on site3/recycling1/recycling2, but those entities went dormant in dhewm3 (outside the player's PVS), so only the first tics' positions could be compared (they match).
- **In the editor** (play mode, Mars City 1, 9 func_movers): firing the 5 `call` entities and starting `turret_loop`, `windshutter1_open` and `move_hangar_fog` by hand (GUIs start them in the game): the turret sweeps -75° to -105° and back for ever, the shutters flip, the mouse runs its path and turns at the corner, the bioscan anchor goes up, rolls, slides and comes back with its eyes riding along, and every `waitFor` returned. No mover event is missing in coverage: 14 of 20 events called are implemented, and the 6 left are lights, sounds and GUI parms.
- **Assumptions / not done:** dormancy (game entities stop thinking outside the player's PVS) isn't copied; blocking and pushing aren't done (movers go through players, no `damage`/crush); mover sounds (`snd_accel`/`snd_move`/`snd_decel`/`snd_open`…) wait for sounds; `s&box Rotation.Angles()` is assumed to equal idMat3::ToAngles; SetAxis/SetOrigin while moving rebases the curve (SetOrigin checked at 0x1011abf0, angles assumed the same); `restorePosition` on a bound entity uses the world; spline derivative is the exact derivative computed numerically (the dll's derivative function wasn't decoded; the trace matched); splines on bound movers would be wrong (points are world); `accelTo`/`decelTo` (unused by scripts) aren't done; multiplayer: func_movers run on the host only and `Doom3EntitySync` sends their place to clients; bobbers and pendulums run on every machine on the host's frame count, so script calls that change a bobber's or pendulum's motion (`bob`, `sway`, moves) aren't seen on clients. RoE's dll not checked for mover differences.

**GUI interaction (2026-12-04, done):** in-world GUIs are usable as in Doom 3 and drive the script VM. Addresses below; more in the code comments.
- **Code:** `Gui/GuiWindow.cs` (`RouteMouse`, `MouseButton`, `Activate`, `Trigger`, `IsSimple`, `ScreenRect`/`Contains`, `set "cmd"`/`runScript`/`showCursor`), `Gui/GuiInstance.cs` (cursor, `MoveMouse`/`MoveCursorTo`/`MouseButton`/`Activate`/`Trigger`/`NamedEvent`, `IsInteractive`, `ShowsCursor`, command string), `Components/Doom3Gui.cs` (events through the host, game commands, GUI natives, cursor panel, `Slot`, `Key`), `Components/Doom3GuiFocus.cs` (a `GameObjectSystem`: the local player's focus and clicks), `Doom3Entity` (its `Guis`, `TriggerGuis`, `ActivateTargets` triggers targets' GUIs), `sys.trigger` triggers GUIs, `Doom3ScriptSystem.RunScript` (no self). `GuiResources` lost its primary constructor (its captured mount came back null after a hotload and every GUI threw each frame).
- **Host-agnostic:** the local `PlayerController`'s `EyePosition`/`EyeAngles`; no `MapInstance`; a GUI without a `Doom3Entity` still works (its key is its object's id; `activate` without a name and `setGuiParm` need an entity). Clicks: Sandbox's `use` only, since 2026-12-09 (user: in line with Sandbox, where world panels are used with use; the game clicked with attack and had no use key). While a GUI is focused `use` is cleared each frame (`Input.Clear`); attack is left to the weapon, which now fires while a GUI is focused.
- **Facts (base gamex86.dll):** focus = idPlayer::UpdateFocus 0x100715a0: eye + view forward × 80 (0x101B0A98); an entity qualifies if its gui[0] is interactive and `inv_item` is 0; focus lingers 500 ms after the view leaves (0x10071f33); every focused frame the cursor is moved by (-2000, -2000) then (x·640, y·480); a new focus gets `inv_count`, `player_health`, `player_stamina` "%i%%", `player_armor` "%i%%" and the entity's `gui_parm*` keys, then Activate(true) (onActivate everywhere); losing focus does Activate(false); going straight from one GUI to another never deactivates the first. Clicks = Weapon_GUI 0x1007a2d0: StopFiring + LowerWeapon every frame; attack press and release each send mouse1 down/up. Commands = idEntity::HandleGuiCommands 0x10024910: `activate [name]`, `runScript` (new thread, no self, "::" joined), `play` (sound on the GUI entity), `setkeyval`, `setshaderparm`, `close`, `print`, arcade scores; the rest go to the player's, the GUI entity's and its targets' HandleSingleGuiCommand (`addhealth` 0x1007c96d: up to 10 from `gui_parm1`, health capped at 100). ActivateTargets 0x1001f100 and sys.trigger 0x101419b0 trigger GUIs (onTrigger). setGuiParm 0x1001cb40 sets all 3 GUIs' state and, for `gui_*` keys, the spawnArg; setGuiFloat "%f". RoE (d3xp dll): getGuiParm/getGuiParmFloat/guiNamedEvent take a 1-based GUI number; setGui swaps the GUI file.
- **Facts (Doom3.exe):** interactive = a window has onAction and `noninteractive` (from `gui_noninteractive`) isn't set (0x53f260, 0x543050). Mouse moves add to the cursor, clamped at 0 (0x53ea60); RouteMouseCoords 0x548060 ignores ±2000 moves, picks the topmost child under the cursor, exits the old one / enters the new one and stops, or recurses into the same one (so nested windows are entered one move later). Mouse1 0x54f520: topmost children first, recursively; the first onAction (onActionRelease on release) runs, a child that gave a command ends it. Simple windows (0x542ff0: no children, scripts, timeline or expressions) never take events: the full-screen overlays most GUIs end with would otherwise swallow the cursor. runScript appends "runScript <value>", `set "cmd"` appends its words. The cursor is drawn while the GUI is active and not `nocursor`/`showCursor 0`, 64 units, corner at the cursor, arrow or hand (the hand over a window with onAction, from PostParse 0x541c40; no `cursor` key is read, see "Package G1").
- **Multiplayer (user, 2026-12-04: one GUI shared by everyone):** every event (cursor, button, focus, trigger, named event, state) goes to the host (`[Rpc.Host]` static, by `Doom3Gui.Key` = entity number/object name, since object ids differ now that every machine builds the map), which runs it on its copy, carries out the commands (scripts run on the host) and broadcasts it; clients run the same event on their copy, so the copies stay the same (GUIs are deterministic given their events). Focus is counted per connection: active while anyone has it focused. `play` sounds are broadcast; `localSound` plays only for the player whose event it was. The host keeps each GUI's last state values and its other events (no bare cursor moves, at most 256), which a client that joins replays with the rest of `Doom3EntitySync`'s full state; approximate, as GUI time only runs while a machine draws the GUI. The event kind goes over the network as an `int`: the mount's `Doom3GuiEvent` enum isn't in the TypeLibrary, and editor play mode in Sandbox is always networked, so as an RPC argument it threw "Unhandled type" every frame even when playing alone.
- **Verified:** dhewm3 trace (`doom3-script-trace`, Mars City 1, player at the shutter panel, attack pressed): the click plays `guisounds_connect3` on `windshutter1_gui` and starts `map_marscity1::windshutter1_close` in the same tic, self null, cause `gui runScript`; focus set `inv_count 0, player_health 100, player_stamina 100%, player_armor 0%`; the "open" button only comes back 5.1 s after a click (the GUI's timeline). In the editor (play mode, Mars City 1, Sandbox player placed in front): the panel focuses at 42 units, the cursor is drawn where the player looks, a click starts the same thread with the same cause and the shutters turn 180° in 3 s; `cabinet.gui` keypad: hover sets the button's matcolor `1 0.7 0.2 0.3`/forecolor alpha 0.6 on the second move, as dhewm3 (`doom3-gui-reference`, cursor=109,260); a click enters a digit. The user then tried it with the real mouse in play mode and it works. `bioscan_opendoor`'s `setGuiParm("gui_parm3", 1)` sets both of func_door_9's GUIs and its key, as the dhewm3 trace shows; `doom3_script_coverage` lists setGuiParm as implemented.
- **Not verified / not done:** multiplayer with a real client (only the host's own events, through the networked path, were run); late joiners don't get earlier GUI events; two players on one GUI share one cursor; the weapon isn't lowered while focused (only kept from firing); `snd_guienter`/`snd_guiexit` (player def sounds) not played; `setshaderparm` (no shader parms on entities yet) and HandleSingleGuiCommand handlers other than `addhealth` (`changefloor` of elevators, PDA commands) log once; `setGui` (RoE) not done; window `hover`/`hovercolor` (used by list/choice windows only); SetFocus/BringToTop/capture flags (0x40, 0x200) of windows not copied; the game takes the first entity in its clip list, the mount the nearest GUI; the trace is taken against the GUI's rect from its front only (the game traces the surface's triangles, sides not checked); no occlusion check (the game has none either within 80 units); the GUI's material-named GUIs (slot 0) can't be focused (assumed: not an entity GUI); addhealth caps at the host player's MaxHealth.

**Package 6c: clients that joined before the first Doom 3 map, run-time keys, thin fog, heat haze after fog (2026-12-06, done; diff read and built offline):**
- **Causes:**
  - Pre-joined client: its `Doom3EntitySync` gets the host's messages before any map (load 0, then record 14), but `Follow` returned when this machine had no worldspawn and only found a MapInstance through one. The host also kept sending the last map's record 14 after leaving it, so once worldless clients followed they'd have loaded a map the host had left.
  - Thin fog: the output is the sRGB encode of the frame (probe: a linear grey cleared at AfterTransparent reads back 0.001 → 3, 0.003 → 10, 0.01 → 25, 0.1 → 89, 0.5 → 188, as sRGB; no tonemap or exposure on a plain camera). The pass blended in pow-2.2 space, where its alpha was the game's (6a's shots taken back to that space: alphalabs4 q25/50/75 0.025/0.288/0.695 vs the game's 0.031/0.288/0.695), but sRGB's linear toe shows dark values far darker than 2.2 does (0.03 shows as 0.006), so the step on a dark pixel came out about half, or nothing at 8 bits.
  - Heat haze: post-process surfaces drew in the translucent pass, before the fog pass at AfterTransparent.
  - `setKey`: nothing on a client reads a key set at run time. Writers (shipped files): 130 script `setKey` lines, `target_setkeyval` (color_demonic, gui, gui2, gui_parm5, locked, nonsolid, wait), GUI `setkeyval` (cameraTarget, gui_parm1/3/4); in the mount also `setGuiParm`'s `gui_` keys, idElevator's inner-door `snd_` keys, `target_setshaderparm`'s toggle. Readers are all host-side: mover sounds, sound parms (clients get them in the sound state), door lock, light `KeysChanged` (then record 8), GUI `gui_parm` keys on focus (sent as GUI state), script `getKey`. `color_demonic` has no reader (no `target_setinfluence`); phobos3's `texture` setKey is followed only by a speaker trigger, so by reading it changes nothing in the game either (setKey is spawnArgs.Set only, 0x1001cc30; not traced). The lazy spawn readers (`Doom3Light.Initialize`, `Doom3ShaderParms.Stored`: `_color`, `shaderParmN`) can't see a run-time key from the shipped content. Synced anyway, so a later client-side reader finds them.
- **Code:**
  - `Doom3EntitySync`: record 14 carries the host MapInstance object's id; a client finds its MapInstance by its own map, else that id, else the scene's only one; the same-map reload branch only for a map built for an earlier load. When the host's map goes and its MapInstance now loads something that isn't an idTech 4 mount scene (or nothing), a new load with an empty map name and that path: clients load it (dropping the Doom 3 map), joiners aren't sent the old map. A Doom 3 map next sends nothing extra (the old timing for map-to-map changes kept; announcing those too left one client 5 props short after a same-map reload). Record 15 (`SetKey`): a key set at run time, kept per entity (last value) for joiners, after the entity's place; clients only set the key; a value equal to the last sent isn't sent again (added in review, built only). All six writers go through it.
  - `foglight.shader`: blends on the frame's sRGB values. The surface shader's pow 2.2 has the same dark crush on every map (not changed; undecided).
  - `Doom3FogLights`: post-process objects are tagged `doom3_drawn_last` (`MapBatches.BuildPostProcess`, `MapLoader.AddLastChild`); while the pass is on a camera, the camera excludes the tag and the pass's list draws them after its blit (`DrawRenderer`) over a new `Doom3FrameCopy` grab. Pass off or no fog lights: drawn as before.
- **Verified:**
  - Fog against 6a's dhewm3 shots: erebus3 a-d medians 0.045/0.045/0.053/0.090 (game 0.038/0.045/0.057/0.090; before 0.023/0.035/0.023/0.050), median abs diff 0.002-0.006 (before 0.014-0.038); alphalabs4 a q25 0.027 (game 0.031, before 0.011), median diff 0.012 → 0.001 on both views; comm1 glare adds (3.4, 35.3, 34.9) where the game adds (0, 35.7, 35.0) (before (-4.3, 32.5, 32.8)).
  - Heat haze, in the mount (enpro, cyan fog shaft with `rod_shimmer` and glass; old order emulated by removing the tag): the glass's own colour is no longer fogged and what it bends is (tube green 28 off → 46 new, 52 old order); the haze reads the list's copy. The dhewm3 shot of the spot doesn't discriminate (the game's tube draws otherwise there), so the order matches the game by construction (RB_STD_DrawView 0x4be5e4), not by a pixel comparison. admin (no fog lights): pass on/off identical pixels.
  - Multiplayer (packaged mount, mounttestingmap host starting on its Sandbox map, scripted clients): a client that joined before any Doom 3 map followed mars_city1 (entities, hidden, movers and doors, GUI files and states: 0 differences), then comm1, then the host's Sandbox map (its MapInstance dropped the Doom 3 map), then mars_city1 again, with late joiners on mars_city1 and comm1 (0 differences besides things in motion and a run-time pipe spawned between samples); base → RoE (comm1 → erebus1) followed by both clients (first package only, before the last `Doom3EntitySync` change, which only affects leaving a map); one load per change per client and no sync read warnings. comm1's `oval_movement` keys on `oval_main` (7, none in the `.map`) and `lcarrier`'s `snd_move` equal on host, connected clients and late joiners. 6a's fog records equal on host, client and late joiner.
  - Mars City 1 17/17, 0 error models (IdTech4 editor).
- **Found, not fixed:** after a same-map reload (mars_city1) a client connected throughout was 3 of 61 network props short (in the first package's run, 5; the other client 61/61 both times). Seen with and without announcing the map's going; HEAD's package not run through the same reload, so not shown to be older (5d's pass was comm1); cause not found.
- **Not done / not verified:** the fog fix measured on a plain camera only (Sandbox's player camera with tonemap, exposure or bloom not probed); Doom 3 → empty MapInstance, and a joiner while the host sits on another map after leaving Doom 3's (by reading only); a camera that outlives a fog map should lose the exclusion in the pass's `OnDisabled` (by reading); drawn-last objects draw in `FindAllWithTag` order, and one made at run time is excluded but undrawn for up to 0.5 s; the scan's cost not measured; phobos1 glares not re-shot; other screen-reading surfaces that aren't drawn last (deformed ones other than sprite/tube) still draw before the fog; the editor's own scene view keeps the old order; dedicated server.
- **Harness** (scratch `pkg6c`): `cs/transfer.cs`, `alpha_model.py`, `haze_fog.py`, `setkey_grep.py`, `keyval_grep.py`, `cs/tags.cs` (old order), `mp/seq.sh` with `mp/cs/state.cs`, `sync.cs`, `props.cs`, `setmap.cs`, `reload.cs`, `mp/cmpstate.py`.

**Package 6b: RoE door `player_only` and `setGui` on erebus3, phobos3, erebus4 (2026-12-06, done; diff read and built offline):**
- **Game facts (d3xp gamex86.dll):**
  - `player_only` is on erebus5's `cloud_start_door2` and erebus6's `func_door_1651` and `waste_door1` (`locked 1`) only (every pk4 counted). The door's touch (0x1006dbc0) tests no_touch, locked, opening, then 0x1006a200 (called from 0x1006dc19 only): with the key, a toucher that isn't an idPlayer or subclass (type info 0x1064C5E8) doesn't use the door. Targets, `sys.trigger` and script `open`/`close` don't go through it.
  - The key's other use looks like monster navigation, not done: Spawn (0x1006cc8b, unless `start_open`), `closePortal` (0x10069880) and `openPortal` (0x10069820) call 0x1003bea0 with the door's bounds, 4 and closed/open on each AAS (presumably an area flag over the shut door; inferred).
  - `setGuiStates` is d3xp's only: idElevator handler 0x10069430 calls SetGuiStates (0x10067b00) with "1" if the current floor (+0x8B4, inferred) is 1, else "2"; the state is `movestate` (string 0x101D72F8).
- **Code:** `Doom3Elevator` answers `setGuiStates` (erebus4's `powercellInsExitLift` calls it right after swapping `lift` to `liftmove.gui`, whose buttons have empty rects until `movestate` is 1 to 4; without it the swapped GUI couldn't call the lift, by reading, the old package wasn't run to see it fail). `MapBuilder.AddDoor` sets `PlayerOnly` on the RoE mount only (base's dll has no such string; no base map carries the key). `Doom3Door` comment corrected.
- **Verified on host, client and late joiner** (one RoE map per editor session):
  - erebus3: `powercellDelMedLab` swaps all 14 medlab GUIs to `malfunction.gui`; `powercellInsMedLab` swaps them back; `powercellInsStorage` gives `storage_control_gui` `vent_storage2.gui`, noninteractive 0.
  - phobos3: `trigger_relay_226`, then about 23.5 s later the bridge panel has `reactor_bridgecontrol2.gui`, noninteractive 0.
  - erebus4: `lift` becomes `liftmove.gui`, noninteractive 0, `movestate` 1; the lift rode both ways from clicks on its own GUI by host, client and late joiner, and came down from the client clicking `exit_lift_base`.
  - `gui_parm` resend (harness-set values, as no swapped entity has `gui_parm` keys of its own): a value set before a swap reaches clients' new GUIs; values set after land on the new GUI everywhere.
  - No setGui, precacheGui, setGuiStates or other GUI event unanswered.
  - erebus6: the flag is on exactly the two doors; a player in `func_door_1651`'s trigger opens it from host, client and late joiner. By direct calls on the host: `Touched` by an object without a player controller leaves it shut and `Activate` opens it; locked `waste_door1` ignores the touch and `Activate` unlocks and opens it; a door without the key opens on the same `Touched`.
  - Mars City 1 17/17, 0 error models.
- **Not done:** erebus5's door (same code); a real non-player touch (monsters can't touch triggers yet: `Doom3DoorTrigger` must pass them on for the check to matter, Phase 5); the AAS use of `player_only` (Phase 5); `excavation_elev_gui`'s setGui on a client (swapped at map start, removed ~1.5 s later); clicking phobos3's new bridge GUI; no dhewm3 trace (expected states follow from the scripts).

**Package 6a: fog and blend lights drawn (2026-12-06, done in part; reviewed by an offline build, its results and one side-by-side shot, not a line-by-line read):**
- **Sized:** base 58 fog / 109 blend lights (27 campaign + 5 mp maps), d3xp 49 / 116 (12 + 8). All point lights, all classname `light`. Materials: `fogs/glare` (additive) 193, `basicfog` 85, `glare2` 28, `pitfog_to_black` 20, a few `glare_snd`, `delta1_fog`, `sentest`. Scripts toggle them on erebus3, phobos2 (`pstation_fog`, with a colour cross-fade) and phobos3 (`tunnel_fog`); targets fade, recolour or `setinfluence` them on comm1, cpuboss, enpro, hell1, recycling1/2, site3, erebus1/2/3/5, phobos2/3; four are bound to movers (mars_city1, hellhole, erebus3, phobos2).
- **Game facts (Doom3.exe):**
  - Order: RB_STD_DrawView (0x4be5e4) runs RB_STD_FogAllLights (0x4be220) after every shader pass but the post-process ones; the surfaces in the light are redrawn with depth EQUAL, no depth write (GL_State 0x20165).
  - Fog (RB_FogPass 0x4bdef0, texgen 0x4bdde0): colour = the first stage's raw registers (no ×2 light scale); distance = stage alpha if over 1, else 500 (for `colored`, alpha is parm3 = `shaderParm3`); `_fog` (generator 0x479C30) at s = 0.5 + 0.5·depth/distance, times `_fogEnter` (0x479F60 / 0x479DB0) by height against the box's top face (lightDef+0x1D0 = frustum[5], 0x4cadc0); blended SRC_ALPHA / ONE_MINUS_SRC_ALPHA; then the light's frustum triangles, so geometry past the box is fogged at the box's far side. The stage image and falloff image are ignored.
  - Blend (RB_BlendLight 0x4bdbd0, texgen 0x4bdad0): per stage whose condition isn't 0: colour × stage image × falloff image, by the stage's own blend.
  - R_AddLightSurfaces 0x4c9999 doesn't drop a black fog or blend light: an Off fog light draws black fog (dhewm3 shots of Mars City 1's start_off hangar fog).
  - idLight's box is about `light_origin`, turned by `light_rotation` (gamex86.dll 0x1004d276, 0x1004d404). Fades write parm3, so they change a fog's distance (dhewm3 entity trace, recycling2 `level_fog`).
- **Path (why):** a screen-space pass of the mount's own after the translucent pass, not a term in the surface shader: the game's pass is per pixel already, and only a pass over the depth buffer reaches Sandbox's player, weapons and props too. It draws through a CommandList, not a ModelRenderer, so the translucent-draw bug can't hit it. Engine fog volumes are lit and have no `_fogEnter` or blend images. No engine change.
- **Code:**
  - `Doom3FogLights` (new, on worldspawn): each frame writes a 6-texel record per `IsVolume` `Doom3Light` into one RGBA32F texture (count in its last row: per-frame `CommandList.Attributes.Set` calls are recorded into the list and never reach the draw), and gives every camera a CommandList at `Stage.AfterTransparent` (frame grab + one blit). None on a map without such lights. `FogImages` builds `_fog` and `_fogEnter` byte for byte from the generators.
  - `shaders/idtech4/foglight.shader` (new): world position from depth; lights in entity order in gamma space; fog at the surface if it's in the box, else where the view leaves the box; blend lights inside the box only, images bindless.
  - `MapLoader`'s `AddVolumeLight`: fog and blend point lights get a `Doom3Light` (`IsVolume`, `Radius`) with no engine light, at `light_origin` / `light_rotation`. `Doom3Light.DrawVolume` / `WriteVolume`. On/Off, fades, colour, parms, hide, binds, sync and late join are `Doom3Light`'s as for any light. 5d's `On`/`Off` stub in `Doom3EntityEvents` removed.
- **Verified** (scratch `fog/out`, dhewm3 shots in `fog/ref`):
  - alphalabs4 fog from outside and inside: per-pixel alpha against the game's, median difference 0.012 on both views; the box's hard edges match.
  - Blend: comm1 glare adds (−4, 33, 33) where the game adds (0, 36, 35); phobos1 (32, 38, 40) vs (34, 39, 41) and (26, 31, 33) vs (29, 33, 35).
  - erebus3 fog in a dark corridor: alpha 0.01–0.04 lower than the game's.
  - admin (none of these lights): identical pixels with the pass on and off; no command list.
  - Multiplayer (host + client + late joiner, Mars City 1): fadeInLight, setColor and Off on three fog lights; records equal on all three; client and late joiner pixel-identical.
  - recycling2's target fades follow the dhewm3 trace's parm3 and colour to one tic. erebus3's script On (3×) and Off (4×) answered.
  - Mars City 1 17/17, 0 error models.
- **Cost:** component CPU 0.007 ms a frame on alphalabs4. **Frame time not measured** (the editor's view stays at its 90 fps cap either way; a GPU-timing loop ran out of device memory).
- **Not run:** a bound fog following its mover, `setRadius`, `setShader`, hide, target colour sets/influence, phobos2's colour cross-fade.
- **Assumptions:** the frustum triangles cull back-sided (fits the alphalabs4 edges); texture env modulate; GL clamps the colour; hidden = black fog; lights drawn in entity order.
- **Open:** ~~thin fog reads low; heat haze gets fogged~~ (both fixed in package 6c); the game fogs whole triangles touching the box, the mount only pixels in it; heat haze gets fogged here (drawn after the fog in the game); Mars City 1's light_5254 stopped its fadeInLight at the last mix in dhewm3 (distance 96.98) where the mount settles on 500 (dormancy suspected); normal lights still ignore `light_origin` / `light_rotation`; the editor's own scene view gets no pass.

**Package 5e: clients riding lifts behind slow hosts; map list and string checks (2026-12-06, done in part; diff reviewed by an offline build and reading the smaller change, the sync rewrite by its results):**
- **Bar under lag (user, 2026-12-06, restated):** a ride needn't be smooth with a poorly performing host or client; the player, host or client, must never fall or clip out of the lift.
- **Code:**
  - `Doom3EntitySync`: every message carries, after the scene stamp, the game time the host placed its movers at (`GameTimeAt`). The host sends a message every fixed update even when nothing changed (22 bytes): playback never passes the newest message, and on a quiet map a move starting between once-a-second clocks played up to 923 ms late without it. Clients keep snapshots by game time and play them back by their own game-time clock (`playback`), which moves on by frame time × `playRate`: the host's game rate (`gameRate`, over 1 s; 1 from 0.97 up), up to 10% faster or down to half to stay `PlaybackLead` behind the newest message, braking toward a stop when the lead runs low, capped at 1.1. It never steps back and doesn't jump while anything is played back. `PlaybackLead` is `gameRate` × the longest wait between frames that got messages (2 s window, this frame's excess over a usual frame taken off, so a client's own hitch isn't a late message), plus a message spacing and a frame. After a single client hitch playback also leaves out the scene time its physics never ran (`SkippedTime`), so the lift doesn't catch up under the rider; not while the client is slow for long. Carrying on past the newest snapshot is capped at two message spacings. Replaces 5d's `arrivalGap`/`heldGap`/`PlaybackDelay`.
  - `IdTech4Mount.ReadStrings`: every `strings/english*.lang` in name order (Doom3.exe lists `strings` for `.lang`, sorted, 0x422588, against `sys_lang`, 0x420c50, read in part; `english%.3i.lang` is only localizeGuis's). RoE's CTF map titles (`englishctf.lang`) were shown raw.
- **Riding, final package** (comm1 translift, one client):
  - Irregular slow host (frames to 293–399 ms, game time 14% of scene time): host 4/4, **client 4/4**, on each of three packages (12/12); every moving step grounded, height within 0.17 u; client's lift ≤ 63 u/s, changing ≤ 5.2 u/s per step (5d: 196–260 u/s, 0/4).
  - Client hitches of 60/100/200 ms mid-ride: 6/6 grounded; lead 53–125 ms (5d: ~400 ms). Before `SkippedTime` the 200 ms rides failed 2/2.
  - Host steadily at 10 fps: host 4/4, client 4/4. Normal frame rates: host 10/10, client 10/10; lift p95 0.029 / 0.038 u, body vs lift -9.97..-9.74 / -9.93..-9.76.
  - Late joiner while the lift ran: its lift against the host's at the same game time, 2,148 frames: p95 0.015 u, max 0.054.
- **Regressions:** Mars City 1 17/17, 0 error models.
- **Map list** (5d's fix, first run): doom3 lists 32 of 36; d3xp lists 52 of 56 (base's 24 campaign and 5 deathmatch maps alongside RoE's 23); both hide `pdas` and the 3 test maps; no duplicates; every listed map titled.
- **setGui resend:** erebus2: host's `gui_parm1` 57 reaches the client's new `e2_healthstation.gui`.
- **Entity counts:** host and client identical when sampled together (comm1 2,248; erebus2 1,750); 5d's differences were sampling time (the map removes `intro_clip` and `trigger_once_43`).
- **Doors 1 tic early (looked into, not fixed):** in dhewm3 door 172's position at tic k is speed × (ms(k) − ms(trigger) − 16): a one-frame phase from the start, same 624 ms duration. The dll's open (0x100623a0 → 0x1005b4c0 → 0x1005b220) starts the extrapolation at the frame's time; why positions read 16 ms behind wasn't found, and idMover's traces were equal in 5c.
- **Not verified:** a client slow for long (the lift can outrun its rider's physics); two clients riding at once; a client riding while the host also hitches; sideways or turning movers and doors on clients under the new clock; RoE maps other than erebus2 since the strings change; bandwidth of the per-update message with many clients.
- **Open:** doors' one-frame phase; dormancy; the two ~20 ms `Doom3Scripts` spikes.
- **Harness** (scratch `pkg5e`): `sim_clock.py`, `liftv.py`, `lj.cs`/`lj.py`, `stopgo.cs`, `entlist.cs`; `run.sh` passes `--request-timeout 1500`.

**Package 5d: finishing Phase 1's open items (2026-12-06, done in part; diff reviewed by reading and an offline build):**
- **Decided (user, 2026-12-06):** the camera trailing a lift at very high frame rates stays (Sandbox's eye-height easing; the base game isn't edited). Base's campaign maps are listed under `d3xp` too.
- **Editor startup on 26.12.06 (engine side):** the editor hangs inside `LoadGamePackageAsync` (one core busy, nothing logged after "Command kick already exists"), with or without the mount's packages. Start it as `sbox-dev.exe -mcp -project <sbproj> +script_warmup_startup 0` (past it in 4 s). By reading sbox-public, which may not match the Steam build: `ScriptSystem.PrepareStartupMethodsAsync` retries `while (true)` without logging. 5c's "editor exits" was `sbox-cli --project` killing its editor at its 180 s `--startup-timeout`; it can't pass the convar, so editors are started directly. Worth reporting upstream.
- **Code:**
  - `Doom3EntitySync`: the host stamps each message with its game clock plus the time game time left out, added back smoothly (`Stamp`, `Doom3ScriptSystem.DroppedTime`): even from step to step while the host is slow, scene time otherwise. Clients play back behind the host by an adaptive `PlaybackDelay` (`arrivalGap` over 2 s between messages stamped about a step apart; `heldGap` rises at once, falls 20 ms/s; 40 ms to 1 s). While something is played back the playback time doesn't jump unless over 1 s off: it falls back at half speed and catches up at 5%. A moving entity stays in playback for `PlaybackDelay` after its last snapshot (was one fixed update); running past the last snapshot is capped at 40 ms. A mover setting off starts one message spacing (`stampStep`) before its first snapshot.
  - `Doom3SoundEmitter`: a sound may run ahead of the game time's offset by real time less game time since its last seek (`Skew`), so a slow game time doesn't seek every sound back several times a second. Test hooks `LetSoundsRunAhead`, `Seeks`.
  - `Doom3Gui`: `setGui` (d3xp 0x10022b30) goes through the host (`Doom3GuiEvent.File`, `Replace`); late joiners get the file before the states (`replacedPath`); the host then re-sends the entity's `gui_parm` keys as states (never run). `precacheGui` (0x100202a0) reads the file into the GUI cache.
  - `Doom3EntityEvents`: `On`/`Off` answered on idLights whose material is a fog or blend light (the mount makes no light for those: fog and blend lights aren't drawn at all). `Doom3Door.PlayerOnly` from RoE's `player_only` (Spawn 0x1006c8b0, checked by 0x1006a200 from the touch only); never exercised, only players touch door triggers so far.
  - Map list (review fix, not run in the editor): d3xp's `def/maps.def` replaces base's, so base's maps had no mapDef there and stayed `DeveloperOnly` after 33d4035d. `GameFiles.ReplacedTexts` keeps replaced files and `Decls` reads mapDefs (nothing else) from them.
- **Regressions:** Mars City 1 17/17, 0 error models; comm1 32/32; host rides 10/10; lift drawing p95 0.027 u, max 0.082; body vs lift -9.99..-9.73. doom3 lists 32 maps, hides 4.
- **Riding, final package:** host 10/10, client 10/10 (playback delay 40–62 ms); smoothness at ~90 fps host / client: lift p95 0.028 / 0.039 u, body vs lift -9.94..-9.76 / -9.90..-9.78. **Host held at a steady 10 fps with a client aboard: host 4/4, client 4/4** (height range within a ride ≤ 0.3 u; `hostRate` 0.36–0.42, delay ~125 ms). **Not met:** a host with irregular frames (up to ~410 ms, game time 10–16% of scene time): host 4/4, client 0/4, rider 18.8 u below to 21.6 u above its place (stamps spread unevenly against game time; lift plays at ~7 u/s then bursts over 100 u/s). Suggested fix: key mover snapshots by the game clock with their own playback clock. **Client hitches** (60/100/200 ms once mid-ride): rider stayed on every time (-2.5..+2.7 u), 4/6 by the strict grounded rule; the client's own hitch counts as a late message, so the delay grows to ~400 ms (a fix was written, not tested, left out).
- **Sound while slow:** host at 10 fps: 477 seeks in 6 s without run-ahead, 0 with it, 0 at normal speed. Counted on the host only, not listened to.
- **Same-map reload** with a client, then a late joiner: entities 2,249/2,249, hidden 32/32, spawned 7/7, loops and movers equal but those restarting or in motion.
- **RoE:** erebus2 `powercellInsExitLift`: `top_healthstation` becomes `e2_healthstation.gui` (noninteractive 0) and `top_compscreen` cpu_one/cpu_six/cpu_six on host, client and late joiner. phobos2, all call keys: 0 unanswered pairs; its 11 idLights without a light are fog (3) or blend (8).
- **Doors:** still 1 tic early against dhewm3 (door 172 fully open on tic 488 vs 489; door 171 136 vs 137); start tic equal. Not looked into.
- **Dormancy:** in dhewm3, scan_anchor's move and security_cannon's rotate start but never advance from tic 0 to 894 (player far away), which accounts for 5c's 36 mount-only records; consistent with dormancy, not proven. Whether to copy it is open (it changes script timing).
- **Not run:** the map list fix; `gui_parm` resend after `setGui`; `PlayerOnly`; erebus3, phobos3, erebus4's elevator; sound run-ahead on a client.
- **Open:** irregular slow hosts with a client riding; client hitch inflating the delay; doors 1 tic early; dormancy; the two ~20 ms `Doom3Scripts` spikes; host vs client entity counts differing by 1–2 on erebus2 and comm1.
- **Harness** (scratch `pkg5d/mp`): `rides.cs` sleeps once per engine frame the whole time (`rides_old.cs` keeps the irregular pattern); every client needs the host's port 55333.

**Package 5c: verification sweep (2026-12-05, done in part; diff reviewed by reading and an offline build, not re-run after the last change because the editor stopped starting):**
- **Code:**
  - `Doom3ScriptSystem`: movers are drawn at the time their riders are drawn (`DrawTime`: between the game times of the last two physics steps, by the frame's fraction past the last step, which is how the engine draws a fixed-update body), put back at the frame's place right after each physics step (`RestoreAfterPhysics`) and before each update's frames run (scripts and posted events read the frame's place). Game time leaves out scene time the engine's fixed update drops (`MaxFixedUpdates`) while that's sustained (drop share over 0.2 across ~0.5 s, `slowPhysics`); single hitches aren't taken out (they stamped the host's messages unevenly: a 40 ms host step gap matched a client's lift playing back at half speed). `GameTimeAt`/`frameAt` use that clock; the clock record still carries scene time; clients extrapolate the host's frame count at its measured game rate (`hostRate`, 1 from 0.97 up).
  - `Doom3Mover`: `PlaceForDrawing`, `RestoreFramePlace`. `Doom3EntitySync`: clients draw playback at `DrawPlayback` (same rule, from their own physics steps). `MoverMotion`: `priorLinear`/`priorAngular`, so a time before the current stage began (drawing is up to two steps behind) is on the stage before it, carried on (it was held at the stage start: comm1's lift drawn 6 u ahead then still for a frame at the decel). `ScriptRecorder`: `WriteJson` writes the `doom3-script-trace` schema. `MapBatches`: `RenderType` instead of the obsolete `CastShadows` (68 warnings).
  - Harnesses: a mover's `WorldPosition` read between frames is now the drawn place; read `Motion.Origin`.
- **Riding, bar 1 (good frame rate):** comm1 translift, render-frame samples. Before: the lift stood still in 117 of 362 moving frames at 89 fps and the rider's body was drawn 2.1 u (host) / 3.7 u (client) behind it while moving (the user's "player lags behind the lift"); 5b also flipped between frame and step places (up to 5.2 u back after a 200 ms hitch). After: host 208–227 fps, lift deviation from even motion p95 0.013–0.018 u, max 0.085; body vs lift -10.08..-9.69 (rest -9.90); host + client (two instances, host ~105 fps, client ~70): lift p95 0.03–0.07 u, body within ±0.2 u. Rides 10/10 on the host (204/204 grounded); client 9/10. **Camera, not met:** still 2.6–2.8 u behind the lift while it moves at 227 fps (0 at ≤50 fps): Sandbox's `PlayerController.Camera.cs` 81-82 eases the eye height (`Time.Delta * 50`). The fix belongs in the player (user decision). No dhewm3 trace of the same ride taken.
- **Riding, bar 2 (lag):** 200 ms hitches 3/3; host held at 10 fps: game time 41% of scene time, physics 40%, 5/5 carried. Client's lost ride: one 40 ms client step gap where its `PlaceForPhysics` took the early return, the body went to the drawn place (0.5 u back) then -168 u/s; the rider ended on the platform. **Fails:** a client riding while the host runs at 10 fps: 0/3, rider down to 8.7 u below the platform top and thrown 23 u up (the host's messages come two per host frame and the lift plays back in bursts).
- **Mars City 1** 17/17, no script warnings; clock 60.05 frames per scene second, nothing dropped; mc_mouse1 sideways and 90° turn carried, 5 airborne samples at an abrupt 64 u/s down start.
- **All campaign maps** (39: 27 base, 12 RoE): 0 error models, 0 exceptions; build+load 0.5–9.2 s. RoE needs one map per editor session (bindless 4096). Unanswered that Phase 1 should have: RoE `precacheGui` (14 calls on 4 maps) and `setGui` (erebus2, erebus4's elevator); `On`/`Off` on idLight in the d3xp runtime (erebus3, phobos3; not looked into). The rest belong to later phases (AI, player/weapon events, `enableDamage`, sys `fadeIn`/`fadeOut`, claw `setFingerAngle`) or can't be answered (the game ignores `setLightParm` on a func_static; names missing from the `.map` on cpu, cpuboss, delta1, delta2a). Script warnings: harness firing `call` keys of target_callobjectfunction, admin's door `call`, delta4's missing `d4_fadesounds`, erebus2/hell `callFunction` on AI objects.
- **Per-frame cost** (alphalabs4: 2,432 entities, 202 movers, ~89 fps): `Doom3Scripts` p50 0.264 ms, p95 0.458, max 21.9 (two spikes, not analysed); host `Doom3EntitySync` p50 0.62.
- **Trace diff** (Mars City 1, five call entities at 1.0 s): 69 of 69 overlapping map-script records equal in content and order on the same tics (the recorder stamps `thread_start` one tic early); 36 more in the mount only, after dhewm3's `waitFor` on scan_anchor and security_cannon didn't return within 15 s (dormancy suspected, not checked).
- **Multiplayer:** alphalabs4 host + client + late joiner: hidden 118/118, loops 144/144, movers equal but those in motion (≤6 u). Base → RoE (alphalabs4 → phobos1) with both clients, first run ever: both followed, 2,014 entities, hidden 45/45, loops 262/262, equal after 9 call keys once settled.
- **RoE dll** (d3xp gamex86.dll against base's, field offsets +0xE8): idElevator 8/8 the same; idMover BeginMove 0x10067cd0 and callees, reachedpos/reachedang the same; idDoor open/close/lock/isOpen the same, Spawn 0x1006c790 reads a new `player_only` key and touch 0x1006dbc0 checks it (not in the mount); trigger_multi and idThread Wait/DelayedStart/waitFor/terminate/killthread/trigger/spawn the same; `waitFrame` 0x1015b970 adds the time group's frame msec (base: +16), `getFrameTime` from integer msec; idEntity::RunPhysics 0x100326e0 differs (a flag test and a time-group range check). Execute not compared.
- **Open:** client riding a slow host (bar 2 fail); client step-gap fallback (keep placing when playback runs out mid-move); camera easing (player); d3xp lights' `On`/`Off`; RoE `precacheGui`/`setGui`; door `player_only`; sound emitters re-seeking while game time runs slow (not measured); `hostRate` untested with a slow host; the two 20 ms script spikes.
- **Not reached:** doors replay after these changes; same-map reload (`pkg5c/mp/reload.cs` ready); doors' 1-tic-early (by reading, `Doom3Door.StartMoving` stamps the move and its sound with the same `EventTime`, so the earlier hypothesis doesn't hold); a sound-driven light against dhewm3; delta1's red light; heavy-map trace diff. The editor stopped starting at about 21:43 when Steam updated s&box while it ran (26.12.05-3eea071 → 26.12.06-90199d8; the user says the update didn't apply cleanly): let Steam finish, rebuild the package, re-run Mars City 1 and the 10-ride check first.

**Riding movers, what counts as done (user, 2026-12-05):** with good performance on host and client a ride is smooth, as in Doom 3 itself (the lift drawn evenly, the rider not bouncing on it). When the host or a client lags, some jerking is fine as long as the rider never falls out of or through the lift.

**Package 5b: RoE lists its own content; riding lifts (2026-12-05, done; reviewed):**
- **Maps (user, 2026-12-06, settled):** `d3xp` lists only RoE's maps; base's are `DeveloperOnly` there and listed under `doom3` alone. A same-day change that listed base's maps under `d3xp` too (33d4035d, f86a5b5c's `ReplacedTexts`) was a misreading and is reverted; notes about it in packages 5d and 5e are superseded.
- **Code:**
  - `IdTech4Mount.Add`/`IsOwn`/`MakeHidden`/`AddHiddenFolders` and `Resource/HiddenFolderLoader`: resources from an earlier folder (RoE's base content) aren't registered; they resolve by path through one parent loader per top-level folder and come back `DeveloperOnly`. Prefabs that aren't the game's own carry no tags. A mount with one folder (base) lists everything as before. `Decls.MaterialSources`/`ModelSources`/`EntitySources`/`SoundSources` record the file each kept definition is from. Own means: a texture with either file own; materials, sound shaders, weapon and ammo prefabs by their definition's file; models by file (md5mesh also if one of its model decls is own); sound files by file; ammo types if `player_doommarine` is.
  - `SteppedClock` (in `Doom3ScriptSystem.cs`): the time movers are placed at for physics steps goes on by a step's time times a rate steered toward the step's game time (rate changes by at most 0.1 a step, within 0.25 to 4, jumps when over 250 ms off), on the host (`Doom3ScriptSystem.PlaceForPhysics`) and on clients (`Doom3EntitySync.PlaceForPhysics`, which also carries on at the last speed past a late message for up to `PlaybackDelay`). `MoverMotion.Continue` spreads the up-to-16 ms wait for the next stage over the 100 ms before it (`Doom3ScriptSystem.NextFrameTime`). Test hooks `EvenPhysicsSteps`, `PhysicsTrace`, `PlaybackTrace`.
- **Facts (sbox-public):** `GetByPath` resolves an unregistered path through the nearest registered loader up the path (`ResolveChild`, BaseGameMount.cs 338-384), once the mount is Ready; resolved children are in `GetAll` but not the folder tree, and the asset browser lists only what's registered at mount. `DeveloperOnly` is read only by MapsPage and the spawn menu's model grid; `MountedPrefabs` goes by tag. Sandbox's `Physics.config` has `MaxFixedUpdates` 2 at 50 Hz; its PlayerController leaves the ground above 140 u/s upward against it (`PlayerController.Ground.cs` 133-145). After a slow frame the next physics step's scene time was 120 to 300 ms on while `GameTimeAt` stops 5 frames past the last frame, so a mover took one huge step and then none (5a's lost rides, reproduced only by induced hitches). Textures are created when materials are built, so what's registered doesn't touch bindless slots; each mount still builds its own copies of what it uses.
- **Verified:**
  - doom3: 26,228 resources, list identical. d3xp: 31,622 → 6,263 (textures 9,955 → 1,217, materials 6,972 → 1,788, models 1,396 → 368, sounds 10,288 → 2,112, game resources 2,928 → 702, prefabs 27 → 3, scenes 56). Spawn-menu prefabs from d3xp: `weapon_pistol` (d3xp replaces its def) and the two bloodstone ammo items.
  - erebus1 through d3xp: same counts and log as before (1,413 entities, 366 models, 0 errors, 18/20 events); 33 hidden resources resolved on the way. Mars City 1 through doom3 with both mounted: 17/17 (before the riding edits). Host and client on erebus1: 0 differences, no error models.
  - comm1's translift: host 10/10 carried, every moving step on the ground, ±0.34 units against the platform; with 200 ms hitches 3/3; with a client aboard 11/11. A client riding: 9/10 on the final build (22/25 over three series).
- **Open:**
  - **A host below about 25 fps for long can't carry riders** (0/3 at 5 to 12 fps): physics gets 2 steps (40 ms) a frame while game time runs up to 83 ms, so in physics time the lift is twice as fast and its deceleration about four times as strong, over gravity. Decided (user, 2026-12-05): slow the game's frames to the physics time that ran, so a struggling host runs the map slower than real time but consistently; being built in package 5c.
  - 1 in 10 client rides lost: once the client's playback data stepped back one step at full speed (cause not found); on an earlier build the rider was pushed up 16 units (the host's proxy suspected, not shown).
  - After a hitch the collider lags the drawn lift by up to about 80 ms (15 units on comm1's lift) while the clock catches up.
  - The pistol and RoE's 10 ammo types are listed by both mounts; 63 top-level resources of base stay listed in d3xp. RoE's own weapons (double-barrel shotgun, grabber, bloodstone) have no prefab: `WeaponDecls` doesn't do them (Phase 2). An NPC-weapon preference saved as a base weapon under a `mount://d3xp/` path isn't pickable any more.
- **Not verified:** how movers look: they're also placed at physics steps, by a clock that can be behind the frame's place, so above 60 fps or after a hitch a mover may be drawn at the step's place for a frame (nobody has looked); sideways and turning movers, doors and a client's turning playback after the clock and `Continue` changes; Mars City 1 after the riding edits; a client with hitches; the asset browser itself (resources were counted, not looked at); positions at game frames against dhewm3 again (unchanged by construction).

**Package 5a: network props and leftovers across map changes (2026-12-05, done; reviewed):**
- **Code:** `Doom3Entity.RefreshNetworkObjects` (a worldspawn starting on the host under a MapInstance calls `Network.Refresh()` on the map's network objects) and `Doom3Entity.OnRefresh` (a client registers the refreshed entity with the script and sync systems again, keys case-insensitive, start-hidden applied); `Doom3EntitySync` registers network props again when a client's new worldspawn registers (the old map's going had forgotten them) and sets `Never` on a snapshot object it unbinds to the map's parent; `MapBuilder.SetNetworkModes` sets `Never` on every Snapshot descendant of the map's roots; `Doom3MapSource` under a MapInstance sets itself to `Never`.
- **Facts (engine, sbox-public):** `MapInstance.LoadMapSceneGameObjects` deserializes each map object inside a `CallbackBatch` and network-spawns it straight away (MapInstance.cs:370/382/393); property values are only set when the batch ends (GameObject.Serialize.cs:684-687) and the create message is written at once (SceneNetworkSystem.cs:254-268), so clients connected during a load get network objects with every property at its default; joiners get them right from the snapshot. That was 4b's "empty props" defect: an engine bug on the host, not the client's own copies (one object per Guid on the client, Guids equal the host's). The real fix is in the engine (spawn after the batch); the mount works around it. A client's `UnloadMap` keeps Snapshot children of the MapInstance (MapInstance.cs:170), which is how erebus1's `zombie1` (a child left at the default Snapshot mode, unbound to the map's parent by a sync record) and the previous map's `Doom3MapSource` object outlived their map on clients.
- **Verified:** host, a client connected throughout and a late joiner, mars_city1 → comm1 → mars_city1 and erebus1 → mars_city1: 0 entity and 0 network-object differences (mars_city1: 1,930 entities, 102 network objects, 61 numbered, 99 with a model), nothing left of the previous map; a host-side hide of a network prop reaches the connected client; a prop the host kicks rests at the same place on the client and a client trace hits it; single player Mars City 1: 17/17, 61 physical props; offline build 0 errors, 69 warnings. The first series ran on the package from before the `Doom3MapSource` change. The create message's payload wasn't captured: the cause rests on the source chain, the Guids and `Network.Refresh()` curing a live session.
- **Open:**
  - **Riding isn't reliable:** comm1's translift from the saved test scene (Static flag off): 4 of 7 runs carried the player (ground velocity within 1 u/s, height against the platform -1.6 to +9.9), 3 didn't (on the ground for 22 of 213 and 51 of 229 samples; once left at the top). On a hidden-desktop host; cause not analysed.
  - A client that joined while the host's MapInstance held a map that isn't Doom 3's doesn't follow the host's first Doom 3 map (`Follow` needs a Doom 3 world on the client).
  - Script `setKey` values aren't sent to clients.
  - The engine bug itself (worth reporting upstream).
- **Not verified:** start-hidden network props after a refresh; the same-map reload; base → RoE; a client on a directly played mount scene after the `SetNetworkModes` change; zombie1 wasn't reproduced on the old package in the same run, only shown gone.

**RoE mount, `d3xp` (2026-12-05, done; reviewed):**
- **Code:** `ResurrectionOfEvilMount` (ident `d3xp`, app 9070, read from Doom 3's install through `InstallAppId` 9050 as app 9070's manifest has installdir "Doom 3"; folders `base` then `d3xp`; scripts `doom_main` then `d3xp_main`). `IdTech4Mount`: `InstallAppId`; `OwnFolder` (a mount is installed only if its own folder has pk4s, so base is as before without RoE); maps whose `.proc` is from an earlier folder are DeveloperOnly (base's maps aren't listed twice, but load by path); `english%03d.lang` read after `english.lang`; `CompiledScripts` (no forced compile). `GameFiles.ArchiveOf`/`ArchiveCount`. `Doom3EntitySync.Follow` matches a client's map with the host's by name and mount (the d3xp mount has base's map names too). `Doom3Spawner`'s fallback no longer compiles the other mount's scripts.
- **Shared state (by reading):** resources are named by ident; decl, material, texture and brush-model caches and the script program are per mount; script runtimes are per mount per scene; nothing static collides. Global shader parms go to every IdTech4 mount's materials (right for one scene).
- **Facts:** 43 decl names (30 entityDefs, 13 materials) are in both a d3xp-only file and base. The game takes d3xp's `item_medkit_small` (dhewm3 with d3xp: `inv_name` "Med Kit", #str_02917 of `d3xp-items.def`; in base "Armor Shard", #str_02919, base's own mistake), which the mount's rule (first definition by path) gives. "The game folder's files first" would fit as well; the two differ only on `models/characters/player/arm2_invis`, unchecked. Doom3.exe has the string `strings/english%.3i.lang`; RoE's `english001.lang` has 1,051 names, none in base's 4,966. A joining client mounted d3xp by itself though mounttestingmap's `.sbproj` lists only `doom3` (how isn't known).
- **Verified:**
  - Editor, both mounted: doom3 26,228 resources and 32 maps; d3xp 31,622 resources, 20 maps listed, mounted in 651 ms. d3xp's `Scripts`: 2,578 functions, 70 objects, 449 events, about 360 ms, no errors.
  - erebus1 through d3xp in play mode: built in 16.4 s, 1,413 entities, 366 models with no errors; `main` ran (4 `cacheSoundShader`); 7 `call` keys fired; 18 of 20 events answered (missing `toggleBloom` on `$player1`, `selectWeapon`), no script warnings.
  - Mars City 1 through doom3 with d3xp mounted: 17/17, no warnings. Replaced files give each mount its own version (hashes of `def/weapon_pistol.def`, `materials/lights.mtr`, `script/ai_monster_base.script`; models tablecart1 and planet2 differ per mount).
  - Host, client and late joiner on erebus1: 0 differences, also after the call keys. Host RoE → base (mars_city1): both clients followed and non-network entities match. These ran on a package that differed from the final source only in the order of d3xp's decl files (a rule tried and reverted); not re-run.
- **Open defects:** erebus1's `zombie1` (`env_ragdoll_maint`, bound to `zombieholder`) stays on clients after the map change, under the MapInstance object with NetworkMode Snapshot, where the host has none (probably `unbind` moving it out of the map's parent); 4b's empty network props again (61 on Mars City 1).
- **Not verified:** no pictures of erebus1 against dhewm3; base → RoE change; `IsOfMount` (the two maps' names differed); the base mount with RoE absent (read only); pk4 order within `d3xp`; which classes on RoE maps build as plain entities (idAI ×54, idForceField ×6, idEarthQuake ×11, idFuncRadioChatter ×13 on erebus1); the other 11 maps and d3xp's dll (package 5).
- **To decide (user):** the d3xp mount registers all of base's content again (base's weapon and ammo prefabs twice in the spawn menu, both mounts' textures against the bindless limit): keep, or list only d3xp's own; whether `IdTech4/.sbproj` and the test project list `d3xp` in `Mounts`.

**Package 4b: map changes in multiplayer, riding movers, idElevator (2026-12-05, done; reviewed):**
- **Code:**
  - `Doom3EntitySync`: the host counts its map loads and every message says which it's of; record 14 (map name and MapInstance path) goes first in a whole state, in the first message after a worldspawn starts, and with every game clock. A client applies records only of the load its own map was built for and reads past the rest. When the host's load changes it forgets what it holds, holds GUI events back, and has its own MapInstance load the host's path (`UnloadMap()` for the same map again); the new worldspawn asks for the whole state as on a join. Without a MapInstance (`Doom3MapSource`) it warns once.
  - Riding: before each physics step movers are put where their motion has them at that step's time (`Doom3ScriptSystem` at StartFixedUpdate, `Doom3Mover.PlaceForPhysics`, `MoverMotion.OriginAt`/`AnglesAt`, which carry a stage on at its end speed when another follows); clients do the same from snapshot playback (`Doom3EntitySync.PlaceForPhysics`). Those objects get `GameObjectFlags.NoInterpolation`. `GameTimeAt` may go one frame back.
  - `Doom3Elevator` (idElevator) beside `Doom3Mover`, its Think inside the mover's frame before the physics; `MoverMotion.MoveDone`; `IDoom3GuiCommands` (a GUI command nobody else takes goes to the GUI's entity, then its targets); `Doom3Door` `Open`/`Close`/`BindTo`/`TeamMaster`/`IsClosed`; a client's door takes its closed place from where the map built it (comm1's start_open `func_door_1745` was 128 units off on clients that rebuilt while connected); a GUI that isn't drawn is run up to now before a cursor or button event (a client's click on the lift screen missed on a host that didn't see it).
- **Facts:**
  - Engine: a MapInstance is in the scene snapshot, sent once; `MapName` isn't synced and only the machine whose `MapName` changes reloads; `Networking.MapName` is lobby metadata. A keyframed body reads the object's transform at the 50 Hz physics steps, so a mover placed only in 60 Hz frames gave its rider 0, 54 or 108 u/s on a 64 u/s move. A transform set in a fixed update is interpolated and reads back differently until it gets there.
  - Base gamex86.dll, idElevator: type info 0x101a3000, Spawn 0x10063130, event table 0x101e3470, vtable 0x101b91b4 (Think 0x10065450, HandleSingleGuiCommand 0x10064ec0, DoneMoving 0x10063770, BeginMove 0x10065110); events activate 0x100655c0, gotoFloor 0x10065070, postArrival 0x100636b0, touch 0x1005e140, teamblocked 0x10065630; keys `floorPos_N` (any case), `floorDoor_N`, `innerdoor`, `floor` (1), `returnTime`/`returnFloor`, `pauseOnFloor` (-1)/`pauseTime`, `statusGui*`; `movestate` 1 at floor 1, 2 at another, 4 going to floor 1, 3 going elsewhere (0x101e3320, SetGuiStates 0x1005c9b0); HandleGuiCommands' order at 0x1002510f: player, GUI entity, its targets. Behaviour as in `Doom3Elevator`'s comments.
- **Verified:**
  - Host and two clients, mars_city1 → comm1 → mars_city1, then a late joiner on each, and the `Doom3MapSource` path: every entity that isn't a network object is the same on all machines (worldspawn and spawn time, hidden lists, run-time entities with models, looping sounds, movers and doors).
  - dhewm3 entity traces on comm1: translift (accel 512 / linear 1008 / decel 512 ms, 189.4737 u/s, arrival at the same game ms, positions exact) and delta_elevator_01 (its ride to floor 1 at map start, door tics, enabled flags, `movestate` 1 → 4 → 1 → 3, sounds and channels).
  - Riding comm1's translift, host and client: ground velocity equals the platform's; height against the platform stays within about 2 units going up and 3.4 going down; carried sideways and round a turn; a client's GUI click calls the lift and both players ride; a late joiner mid-cycle sees the elevator within 1 unit.
  - Mars City 1 still 17/17 events, no script warnings; offline build 0 errors, 69 warnings.
- **Open defects:**
  - **Network props made while clients are connected arrive empty on them** (`NetworkMode.Object`: 15 on comm1, 61 on mars_city1): no model, no entity number, no keys, though the engine still moves them. Fresh joiners get them right from the snapshot. Cause not found, and not shown to be older than 4b: 4b is the first build where a connected client builds the new map itself, so the host's create messages may be meeting the client's own copies of the same props. To check: whether they arrive whole when the client doesn't follow the map, and what keeps a fresh joiner from having both copies. Possible mount-side repair: refill them from the scene file by Guid when the client's map is built. To settle before Phase 3's level changes.
  - mounttestingmap's MapInstance object has the Static flag, which makes every mover's collider a static body (nothing can be ridden). The tests cleared it at run time; the scene wasn't saved.
  - A playback hitch on a client can bounce a rider (10 units once, on a slow hidden-desktop client); 1 of 6 client-called rides left the host's player below the platform top, not seen again in 5 tries; a proxy player shows up to 24 units behind a moving lift.
- **Not verified / assumptions:** the same-map reload branch was never run (by the engine's source it reloads: `UnloadMap` clears the loaded name and `MapInstance.OnUpdate` loads again when it differs from `MapName`); elevators outside comm1; doors and pause on a client-called delta ride; whether movers look smooth above 60 fps now that they're also placed at physics steps (a step can put one up to a step's time behind the last frame); a mid-ride `gotoFloor` differs from the trace by 1 to 4 input frames (harness injection, not pinned); run-time spawned or bound doors on clients after the built-place change (`OnAwake` is before they're reparented; a client's door only uses that place for a start_open door's first position, as the host moves it); mount doors never report "blocked" to gotoFloor; the floor door's companion pointer is assumed to do nothing but hide/show; elevator touch isn't done (no base map sets `trigger`); movers still don't block or crush; RoE.

**Package 4a: entities made or scripted at run time (2026-12-05, done; reviewed):**
- **Code:** `Script/`: per-thread spawn args (`setSpawnArg`, `SpawnString`/`Float`/`Vector`, `copySpawnArgs`); `ScriptRuntime.Construct`/`Destruct`/`Signal`/`RunLater`/`Fail`; signal lists on `ScriptEntity`; `onSignal`/`clearSignalThread`; the scheduler runs threads by the millisecond they're due, then in the order they were scheduled; `ScriptRecorder` and `IScriptTracer.Printed` for test tools. `Doom3Spawner` (`sys.spawn` through `MapBuilder.BuildAtRunTime`, the same code as a map's entities; numbers past the map's, never reused; default names `class_classname_number`; `setModel`; the map's brush models kept from its build in `IdTech4Mount.KeepBrushModels`). `Doom3Trace` (`trace`, `tracePoint`, `getTrace*`). `Doom3Signal`, raised by `sys.trigger`, ActivateTargets, a GUI's `activate`, removal, door states, and touches of triggers and doors. Script objects are constructed on non-actor entities at spawn (map entities after `StartMap`, in entity order), with threads owned by their map. `getSize`/`getMins`/`getMaxs`; `bindToJoint` as a plain bind. Sync records 12 (spawn: number and keys, sent first to joiners) and 13 (model).
- **Changed from earlier packages:** a script's `remove` is deferred to later in the frame (the game posts it for 0 ms), and the destructor runs at once then, followed by `SIG_REMOVED`; threads running a removed entity's methods carry on with its fields at 0; a removed entity reads as null to `!` but isn't `== $null_entity`; `callFunction` only finds methods of the entity's object (no fallback to a global function), and a missing one ends the thread.
- **Facts (base gamex86.dll; more in the code comments and scratch `pkg4a/NOTES.md`):** idThread's table 0x101e8a48: spawn 0x101411a0 uses the calling thread's own dict (+0x1B40) and clears it; onSignal 0x10141240. idEntity::Signal 0x1001ef40 copies and clears the signal's list, then each thread that asked and still exists drops what it was doing and runs its function at once with `self` the entity; one entry per thread, at most 16 (0x10024720). ConstructScriptObject 0x1001ed40 starts `init` in a thread named after the entity, later in the frame; actors, AI, players, weapons and test models don't construct at spawn (vtable slot 45). ~idEntity 0x1002f0d0. The default name is "%s_%s_%d" (0x10023e62; the number is the entity slot, which the mount can't match). SetModel 0x100241d0 changes what's drawn, not what's collided with. Traces share one result; normal and entity only when the fraction is below 1; a trace stops 0.25 units short; one that starts inside something gives 1. Threads: a wait posts the thread's next run for when it ends (`sys.wait`: now + seconds in whole ms, 0x10140fe0; `waitFrame`: now + 16 ms, 0x10141040), so a frame runs the earliest due first; a thread woken by another's end runs in the same frame after what was already due. `SIG_USE` and `SIG_DAMAGE` are never raised by the game; `SIG_BLOCKED` can't fire in the mount (movers don't block).
- **Survey:** no base map entity outside AI has a script object (all 2,054 with one are monsters or characters), so the mechanism is checked by probes. Map script events implemented: 71 of 91 before, 80 after.
- **Verified:** probes against dhewm3 line for line: spawn and signals 57/57, thread order 22/22, the first phase's a_expr 102/102 and c_obj 31/31 (b_more 82/88: thread numbers and `getFrameTime`, still open); trace probes with 8 start-inside cases. alphalabs3's crane: 2,986 traces, worst fraction difference 0.0041, no entity mismatch, the sequence completes. comm1's pipes spawn, take the map pipes' models, move at dhewm3's rate to its end points and are removed, with no script warnings. commoutside's `onSignal` is answered. Door, touch, ActivateTargets and GUI signals fire on Mars City 1 in the dll's order. A spawned light, speaker, door, trigger and brush-model static build, work, reach a client and a late joiner, and go everywhere when removed; comm1's pipes likewise (client motion within 1.1 units at the 95th percentile). Unanswered (event, class) pairs after firing every `call` key: comm1 0; alphalabs3 only the claw's `setFingerAngle`; commoutside only `time` on a func_static and delta1 only `setLightParm` on one (unanswered in the game too); Mars City 1 and alphalabs1 0. Regressions: Mars City 1 17/17 and its sound trace (131 matched, 130 before), the alphalabs1 replay, a second map ending the first's threads. A first `setModel` of a brush model costs 1.4 ms (the parsed files are kept; re-reading comm1's 27 + 15 MB would take 580 to 800 ms).
- **Open defect, multiplayer:** when the host changes its MapInstance to another map with clients connected, the clients keep the old worldspawn (and take the new map's spawn time on it, both being entity 0) and the new map's spawned entities get no models. A client that joins straight into the map is fine. Probably older than this package (a client not rebuilding on a map change); first thing to look at in the next run.
- **Not done / assumptions:** players aren't script entities (`$player1` and a traced player give null; 5 script sites use it; Phase 4); joints and bodies aren't reported by traces; a null pass entity isn't an error; constructor order for map-placed entities is from the dll and a probe spawning at tic 0; some callers of the signal function are identified from context (marked in `Doom3Signal`); spawning pickups and characters not tried; the scheduler's cost on a heavy map and the memory of the kept brush models aren't measured (package 5); `getFrameTime` still open. Left for later phases: `setFingerAngle`/`stopFingers` (the claw), `setSkin`/`setBoneMod`/`setTalkState`/`kill` (Phase 5), `enableDamage`/`setHealth` (Phases 4 and 6), screen `fadeIn`/`fadeOut` (Phase 6).

**Package 3: sounds (2026-12-05, done; reviewed):**
- **Code:** `Sounds/SoundEmitterState` (engine-free: an emitter's eight slots and the game's rules for starting, stopping and fading them) and `Formats/SoundLength` (lengths and channel counts from wav/ogg headers, so scripts get lengths without audio). `Doom3SoundEmitter`, one per entity, made on first use or at map build for `s_shader`: the host decides what plays and every machine plays from that state at the offset the game time gives; spawn sounds start from the map's spawn time on the host (`Doom3Entity.SpawnTime`, sync record 11), with the file picked from the entity number; an engine sound exists only for what's within earshot (the engine mixes the newest 64 whatever their distance), with the game's falloff curve, occlusion and reverb off; far emitters update one frame in eight; `Amplitude` for the material `sound` term from the file's decoded peaks at the game-time offset, the same on every machine. `Doom3Speaker` (idSound: timer, activate, `On`/`Off`). Mover sounds, door sounds (`snd_open`, `snd_close`, `snd_opened`, `snd_unlocked`, `snd_locked` when a player enters a half-size sound trigger), light sounds (`On`/`Off` restart and stop `s_shader`, `altSound` or `snd_broken` when broken), GUI `play` through the GUI entity's emitter. Lights whose stage reads `sound` follow their own emitter or their light parent's. Doors run on game frames (`IDoom3Physics`, shared with movers) with the dll's distance and duration. `SoundShaderDecl` reads every keyword with the exe's defaults; `FindSoundShader` makes a shader from a file name and falls back to the default sound; sound events are clamped to full scale unless `unclamped`. Sync record 10 (an emitter's whole state, sent on change and to late joiners). `doom3_sounds`. Coverage is counted by (event, spawn class), so a speaker's `On` isn't hidden by a light's.
- **Facts (Doom3.exe unless noted; addresses in the code comments and scratch `pkg3/NOTES.md`):** shader parser 0x4efc20 (defaults min 1 m, max 10 m, volume 1 dB; up to 32 files; the nth lead-in pairs with the nth file); an entity's non-zero `s_*` values replace the shader's and flags are OR'd (0x4edb40), so `s_volume 0` can't override; gain is 2^(dB/6), silent at -60 dB (0x4f1740); distances are metres (positions x 0.0254); attenuation is full inside min, (1 - (d-min)/(max-min))^2 beyond, none at max; global, omni and stereo sounds aren't placed and get x0.8; StartSound 0x4eef80 takes effect 4096 samples (93 ms) later, picks file int(count x diversity), a channel other than 0 replaces that channel's slot and channel 0 takes a free one of 8, and returns the chosen file's length in ms; StopSound on channel 0 stops every slot; fades are linear in dB; amplitude (0x4eec80, 0x4f51f0) is atan(peak-to-peak / 32767) / (pi/4) over the 512 samples at the current offset, without volume or distance, 0 with no reference sound or nothing playing. gamex86.dll: every class plays `s_shader` at spawn unless `s_waitfortrigger` (0x10023fbd); `startSoundShader`/`startSound` return the length in seconds; idSound activate toggles (a timer speaker its timer); hide doesn't touch the sound; movers play `snd_accel` on channel 4 and `snd_move` on 3, stop 3 and play `snd_decel` on 4, and the `accelSound`/`decelSound`/`moveSound` events do nothing; door sounds are on the team master, channel 0; a light's reference sound is its light parent's emitter if it has one (a light that already has an emitter makes itself the parent of the lights it targets, 0x1004ee20, 0x1004e953); idDoor::Spawn 0x10061590: distance is the absolute bounds' size along the direction minus `lip` (8), duration is `time` (rounded to nearest ms) or distance/speed (truncated), then rounded up to 16 ms, and the return is posted `wait` seconds after the frame the open position is reached.
- **Verified:** dhewm3 traces with sound on Mars City 1: script return values exact; starts and stops on the same tic (turret, bioscan, speakers toggled, doors, `On`/`Off`); lengths and shader dB 156 of 157. A `start_off` light's sound (alphalabs2), locked and unlocked door sounds on the same tics as dhewm3. Timer speakers within wait +/- random. A lead-in then its loop with continuous offsets. A second map's spawn sounds start from its own spawn time. A bound speaker's engine sound follows its master. Door travel on three doors (52.08, 126.0, 122.0 units) equals dhewm3's. The falloff curve equals the game's attenuation at every distance tested (as evaluated, not measured at the mixer). Coverage 17/17 (Mars City 1), 21/21 (alphalabs1), 6/6 (caverns2), no unanswered (event, class) pairs. Host + client + late joiner identical: a loop, a script sound, a door, a timer speaker, a client-touched trigger, fades (one still running at the join), spawn time, a loop after its lead-in, a removed speaker.
- **Cost:** alphalabs1: 3 to 5 engine sounds instead of 205; the emitters' share of the update is about 0.03 ms (profiler).
- **What changed for what was there before:** weapon, projectile and pickup sound events are clamped to full scale (weapon fire was played at 4 to 5 times that) and shaders without distance keys now end at 10 m, as in the game. Lights whose material reads `sound` now follow it (1,368 lights with their own looping sound pulse between 0 and 1.41 instead of a constant 1); 27 lights with no sound source or a sound that waits for a trigger are dark where they were lit (most in enpro: 8).
- **Not done / assumptions:** doors reach fully open and start closing 1 tic before dhewm3 (their first events match; cause not found, possibly a one-frame difference between the clocks or the replay harness). The absolute bounds being the model box grown by 1 unit a side fits three doors but wasn't found in the dll. That lights with no sound source are dark is from the disassembly (the picture taken was inconclusive). Surface materials read `sound` as 0 (2 world surfaces and GUI videos). `shakes`, portal and door occlusion, private/antiPrivate, sound classes, EAX reverb (off by default in the game). The default sound's length (185 ms) is assumed. A fade doesn't carry over into a reused slot (the game's does). An emitter that isn't a map entity's plays on the host only and logs it (nothing reaches that today; weapons and NPCs outside maps will need it synced). idSound doesn't re-read its keys after SetKeyVal. `snd_radiochatter`, `snd_bounce`. Not checked: a dedicated host; RoE's dll.
- **Listening pass (user, to do):** Mars City 1, positions as `x y z yaw`. Ambient loop: `-2720 -1300 150 270` (fridge hum). Door: walk from `40 -1344 140 0` toward the door ahead (open, then close about 2.5 s later). Triggered speaker: `-2416 -1174 150 270` (a flush after 2 s, repeating every 10). Script-driven: `-3274 -1290 150 90`, click the shutter panel (a beep, then the shutters). Locked door: walk from `-768 -1480 130 270` to `-768 -1524 130 270` (an error beep, once per entry). Sound-driven light: `-2848 -2300 200 270` (a buzzing light whose brightness follows the buzz).

**Package 2: shader parms, colour and lights (2026-12-05, done; reviewed):**
- **Code:** `Doom3ShaderParms` (an entity's 12 parms, made on first change; each material of its own renderers that reads parms becomes a per-entity `LiveMaterial` put in place by index, whose numbers texture and plain values are updated on the same material unless its features, images or stage count change; live materials read game time and those that read the time are kept in step with it each frame, so late joiners and hitches stay right; overrides are cleared and textures freed when replaced or destroyed; nothing acts before OnStart, as the engine saves the scene a mount map is built in). `Doom3Light` on every map light (levels, On/Off, fades, setLightParm(s), setRadius(XYZ), setShader, its own setColor/getColor, activation with count/levels/break, hide gives level 0 and show gives On, breaking; the engine light's colour is the material's first image stage worked out with the light's parms, the global parms and game time, every frame for the 14% of lights whose material reads the time; MapLoader uses the same code so the editor view agrees; the model's parms 0 to 3 follow the light). Global shader parms (`sys.setShaderParm`; the scene keeps them, cleared when the map goes; global-reading lights are worked out again once per update when they change, and the mount's materials that read them get their numbers rewritten). Targets SetShaderParm/SetShaderTime/FadeEntity/LightFadeIn/LightFadeOut, the GUI `setshaderparm`, idStaticEntity activation parms 4/5/7, lights re-reading keys after SetKeyVal. Sync records 7 (parms), 8 (light) and 9 (globals), sent whole on change, fades as from/to/start/end. Console commands `doom3_lights` and `doom3_shader_parms`.
- **Facts (base gamex86.dll unless noted; more in the code comments):** idLight event table 0x101e2ce8, vtable 0x101b5c6c (SetLightLevel 0x1004dec0: parms 0 to 2 of light and model = base colour x level/levels; On 0x1004e2d0 also sets parm 4 = -time; Hide = level 0, Show = On; Activate 0x1004eda0 counts to `count`, then breaks, or turns on, or goes down a level; Fade 0x1004e390, Think 0x1004e9d0; fadeOutLight fades to black and leaves the level). `setShaderParm` 0x10024040 changes only the entity's own parms (on a light, its model's); `setLightParm` the light's only. idStaticEntity::Activate 0x10052fd0: parm 4 = -time, parm 5 toggles, parm 7 flips. FadeEntity 0x10097b10/0x10097c00 fades from its first target's colour and shows the start colour in the starting frame. Entity `fadeIn`/`fadeOut` don't exist (only sys screen fades). `sys.setShaderParm` 0x10141350 writes gameLocal's 12 globals at 0x101f6b50, cleared at map setup and shutdown (0x1003bcda, 0x1003e40f); Doom3.exe 0x485ae0 puts time in register 0, the entity's parms in 1 to 12 and 8 globals in 13 to 20. A light stage without a colour term ignores `_color` (dhewm3 picture, delta1's da_light_393).
- **Verified:** dhewm3 entity traces on Mars City 1 (fades, FadeEntity, setShaderParm, setColor on light and model, toggles, setLightParms) and mc_underground (LightFadeIn/Out, break) within 0.002 per field, parm 4 within 16 ms. A material going live without change is pixel-identical; Mars City 1's door frame indicators go red to green as in dhewm3; a 3 s fade makes no new materials; translucent live materials draw with `Doom3TranslucentDraws`. No light on Mars City 1 or alphalabs1 changed colour at spawn against the old `_color` formula. delta1's global lights are dark at load and lit by `power_level_2`, as in dhewm3 with map logic on (the earlier code lit them from `_color`, which was wrong). Host + client + late joiners identical: fades (also joined mid-fade), a client-touched trigger, a client GUI click, time-reading live materials (0.009 s), global parms mid-ramp. Mars City 1 coverage 16/17 (only `startSoundShader` missing).
- **Cost:** about 2 us per time-reading light per frame (alphalabs1: 134 lights, the Doom3Scripts update 0.27 ms median); a global ramp over delta1's 156 lights 0.22 ms per frame; six fades at once on Mars City 1 0.19 ms.
- **Engine light animation (user's question, 2026-12-04):** `Light.AnimationEnabled` with a custom curve/gradient was built, measured and dropped. Of 12,816 campaign lights 1,781 read the time and about 1,300 could be a loop (the rest take their rate from a parm, or go negative); fidelity was fine (0.0009) and cost the same, but it runs on scene time (phase drifts from game time after hitches and on late joiners, and On restarting a table needs translating) and would be a second path. Its one gain is flicker in the editor view without play.
- **Fixed on the way:** entity keys lost their case-insensitive comparer after a scene reload (a target's `fadeTime` was missed); the record of a bound light that started off; live materials saved into the map's scene (the `@live1.vmat` load errors).
- **Not done / assumptions:** per-entity live materials were built with globals at 0 (fixed 2026-12-18, code review group 1); a second scene with other globals would share the mount's materials; `deform flare` isn't drawn (delta1's `flare_global` glows); light colour driven by `sound` is taken at full loudness (package 3); one fade per entity; the first light stage only; break damage and sounds; light parents (sound); `setShader`/`setRadius` work but only AI scripts use them, untested; entities batched into the world can't change parms; `light_origin` ignored (existing defect); parm 4 is 16 ms off dhewm3 (its game time inside a frame is one frame ahead); a material's time animation jumps phase once when it goes live; overrides would be serialised if a scene is saved during play; in the delta1 comparison the mount shows red light on the upper walls that dhewm3 doesn't (flickering red lights under the floor: phase or a shadow leak, not looked into); where Doom3.exe reads the light stage's colour and copies the globals into the view wasn't found (pictures are the evidence); RoE's dll not checked.

**Package 1: entities and activation (2026-12-04, done; committed 5b214ed9):**
- **Code:** `Doom3Target.cs` (idTarget family, `Doom3Activator`); `Doom3Trigger.cs` (`Doom3TriggerBase` with enable/disable; Multi/EntityName, Count, Timer, Touch, unfinished Hurt/Fade); a posted-event queue on game time in `Doom3ScriptSystem` (`Post`, `CancelPosted`, `EventTime`: the frame being run, or between frames the next one) and per-map thread ownership (`ScriptThread.Owner`, `WorldOf`, `MapGone` ends a map's threads when its worldspawn goes); `Doom3Entity` (`SpawnClass`, `StartHidden` applied on every enable, `IsHidden`, `SimulatesHere`, `ResolvedTargets`, `Remove`, class activation); rule-based `Doom3EntityEvents.SetHidden` (nothing remembered, so saved or reloaded scenes are fine); door team hide in `Doom3EntitySync.Hide`; `Doom3BindPosition`; `unbind` keeps the entity under the map's parent and `NetworkMode.Never`; `Doom3Mover.CatchUp` after rebinding; `MapLoader` builds `hide` entities and doesn't batch func_statics that are hidden or named by a script string constant or a target key.
- **Facts (base gamex86.dll; addresses in the code comments):** hiding only clears collision for idStaticEntity (and emitters), idMoveable/idBarrel, idMover/idElevator and idDoor (whole team, triggers off); everything else, triggers included, stays solid or touchable. A trigger's action is its targets, then `call` (a new thread, DelayedStart 0), then the wait; wait < 0 removes the trigger; `delay` posts the action, `random_delay` only pushes the next trigger time. Trigger `enable`/`disable` only change whether it can be touched; activation still works. Door `enable` and `disable` share one handler (0x1005b520) that clears enabled on the team, so both disable a door; only spawn and idElevator's inner-door logic set it (dhewm3 behaves the same; scripts only ever call `disable` on doors). `lock` closes the door; `isOpen` is true while moving; a door's lock is its `locked` spawnArg, so `setKey`/SetKeyVal change it. An idStaticEntity with a `hide` key toggles hidden on activate; an idMoveable is shown and woken with `init_velocity`. `getAngles` is world; `bindPosition` doesn't turn with the master. Targets are the keys with prefix `target`, resolved once at spawn. `sys.trigger`'s activator is the local player. idTrigger_Touch passes the toucher as a plain function's first parameter. idTrigger_Timer activates its targets with itself as activator and never runs `call`.
- **Verified:** `doom3-entity-trace` on alphalabs1 (trigger with targets + call, target_lock, func_remove, a 10 s delayed relay): every change on the same tic as dhewm3 (60, 120, 180, 210, 660). mc_underground's unbound bridge piece ends within 0.2 units of dhewm3. Admin's locked-2 office door opens only after its PDA relay, which also shows a hidden func_static. Timers fire within their wait ± random bounds (monorail, delta2a); trigger_touch removes what enters it (alphalabs3); monorail's activator opens the tunnel doors; SetKeyVal sets GUI parms (delta2a); target_show shows cpuboss's BFG. Mars City 1 has no script warnings; loading a second map ends the first map's threads. Host + client: alphalabs1 (client-touched trigger, hide/show/remove, door lock, two late joiners) and mc_underground (shown hidden moveables, late joiner, 2508 entities on both).
- **Multiplayer rules chosen:** every player is `player1` to name filters (`onName`, `entityname`); `sys.trigger`'s activator is the host's own player, else the first; every touching player is considered and the first sets a trigger off.
- **Not done / assumptions:** required items (`requires`, `removeItem`: players are taken to have them); monsters and moveables don't touch triggers, so EntityName triggers never fire yet; brush moveables are built without physics (all 10 hidden moveables in base are brush ones, so mc_underground's `pi_cave_rail` isn't launched); door sounds and portals; shader-parm effects of activation; `init_avelocity`; UpdateChangeableSpawnArgs after SetKeyVal beyond `locked`; `remove` removes at once (the game posts it for 0 ms); events posted from inside a script frame run next frame; script globals are kept across map changes; func_statics named only by names scripts build at run time are still batched; not re-run with a client: the mover catch-up fix and the `locked` key change; RoE's dll not checked.
- **Found, for Phase 3:** after 3 to 4 map loads in one editor session the engine reports "bindless table is out of storage texture slots (4096)" and the game time stops advancing until a restart; something of a map (textures, light records) isn't freed when it goes.

**Not done yet:**
- What's left of "Finishing Phase 1": packages 4 and 5.
- ~~Script objects, `sys.spawn`, `onSignal`, `sys.setSpawnArg`~~ (package 4a).
- MP maps' own `maps/<map>.script` (global `main`) isn't compiled or run in the mount yet (the harness compiles them).
- A recorder that writes the trace schema from the VM (`IScriptTracer` is there to hang it on) to diff map runs against `doom3-script-trace`.
- Checkpoint serialisation of runtime state (threads are plain data except entity references).

**Language facts found (beyond the list in "Facts to take from the dll"), from probes in dhewm3 and gamex86.dll:**
- Operator priorities from the dll's opcode table (0x101e7c98): 1 `++ -- .`, 2 calls, 3 `* / % & |`, 4 `+ -`, 5 comparisons, 6 assignments (right-assoc), 7 `&& ||`. So `&` binds tighter than `+` and `==`, and assignment tighter than `&&`.
- Unary `! - ~` parse their operand at priority 5 (0x10134650): `!0 + 1` is 0, `-y + 3` is `-(y+3)`, `-y < 3` is `-(y<3)`. A minus right before a number literal makes a negative constant instead.
- `x++` gives the new value (pre-increment). `v++` on a vector adds 1 to x. No prefix `++`, no unary `+`, no `?:`, `switch`, `<<`, `>>`, `^` (the compiler's punctuation table at 0x101e7c00 hasn't got them).
- `%`, `&`, `|`, `~`, `int()` truncate to int (x87 style: out of range gives INT_MIN). `/` or `%` by a variable zero warns and gives 1e30; by a constant zero it's a compile error (constants are folded).
- Number to string: whole numbers that fit in an int without decimals, others `%f`. Vector to string: each component `%.2f` with trailing zeros trimmed. Integer literals wrap as unsigned 32-bit (`10000000000` is 1410065408).
- `boolean` doesn't mix with float in `+` or `==`; storing a float in one gives 0 or 1. String + boolean/entity doesn't compile.
- Conditions: a vector is true when its x isn't 0 (`'0 0 1'` is false) but `!v` tests all three; a string when it isn't empty.
- Strings: `\n`, `\t`, `\\` escape; `\"` doesn't. Adjacent strings concatenate.
- Locals are function-wide, zeroed on every call (not per block). A variable can't reuse a name visible from where it's declared (globals, outer namespaces), but a method's local can shadow a field. Globals only take literal initialisers. Every declared function must be defined. A method can be defined outside its object without being declared there, declared twice, or defined inline in the object.
- `thread f()` runs the new thread at once until it waits; its value is the thread number. Threads that the game starts (constructors, `call` keys) run later in the same frame. Threads run in the order they last started waiting. `sys.wait( 0 )` never returns. The runaway limit is 5,000,000 instructions per run (0x1013875d).
- Methods are virtual. A derived `init` calls the base `init` first and a derived `destroy` the base one last (compiler, 0x10136589 / 0x10136678). Assigning an entity to an object variable checks its script object's type at run time and gives null if it doesn't match. Fields of null objects read 0 and ignore writes; methods and events on null do nothing.
- Events are global names, so events on `self` can be called unqualified only inside methods ("Built-in functions cannot be called without an object" elsewhere).
- RoE: see "Resurrection of Evil" above.

**Assumptions still open:** `%` by zero behaves like `/`; string `==` is case-sensitive; `getFrameTime` (the runtime gives 1/60; doom_defs says 16 ms, dhewm3 17 ms); `VecToAngles` and `angTo*` follow the Quake convention; the order of a trigger's targets and `call`; door event semantics are from `doom_events.script` comments.

**Tools:** the offline harness (net10 console in the session scratchpad, not kept) compiles `Code/Script` and `Formats/GameFiles.cs` against `Sandbox.System.dll`; modes `compile` (everything, plus a per-file events report), `compileprobes <dirs>` (compares with the game's `compile.json`), `probe <script>` (runs a probe with a stand-in host and prints in the probe skill's format). A Doom 3 disassembler (Iced) did the dll work: `ops <va> <n>` dumps 7-dword tables.

### Finishing Phase 1 (plan, 2026-12-04)

**How it's run (user, 2026-12-04):** the main session plans and reviews; an Opus subagent writes and debugs each package. One package at a time (shared checkout and editor). A package lands when its diff is reviewed, its checks pass and its section here is written.

**Multiplayer is part of every package (user, 2026-12-04):** the campaign has to be fully playable in multiplayer as well as alone. So each package's checks are run with a host and a client too, not left to package 5: whatever a script, trigger or target changes is the same on both machines, either player can set it off (touch, GUI, use), and a client that joins afterwards sees the state as it is. Anything that only works for the host, or only for the first player found (`Doom3EntityEvents.Player` takes the first `PlayerController`), is listed as a defect, not an assumption.

**What the survey found** (scratchpad `survey.py`, events matched by name over the pk4s): base map scripts call 93 events, 59 implemented. The 34 missing, by number of call sites: `startSoundShader` 419, `setShaderParm` 189, `Off` 148, `On` 138, `setColor` 95, `fadeSound` 87, `getColor` 75, `disable` 59, `fadeInLight` 31, `fadeOutLight` 23, `enable` 18, `stopSound` 15, `setModel` 14, `startSound` 13, `spawn` 12, `enableDamage` 9, `bindToJoint` 7, `onSignal` 6, `kill` 5, `clearSignalThread` 5, `trace` 3 (+ `getTraceEntity`/`Joint`/`Body`), `fadeIn`/`fadeOut` 3 each, then AI/character ones (`setFingerAngle`, `respawn`, `launchMissiles`, `setBoneMod`, `setSkin`, `setTalkState`, `setHealth`). RoE's maps add `setGui` 43, `precacheGui` 21, `setSpawnArg` 12, inventory/weapon/powerup/bloom events and AI ones. Entities with `hide` in base maps: 211 idStaticEntity, 71 idAnimated, 26 idAFEntity_Generic, 10 idMoveable, 7 emitters, 5 movers, 4 lights, 3 doors and about 900 monsters. Non-AI `scriptobject`s on map entities are rare (nearly all are characters and monsters). `sys.spawn` is only comm1's pipes (`func_mover` + `setModel`); `onSignal` only commoutside's lift (SIG_BLOCKED); `sys.trace` only alphalabs3's crane.

**Packages, in order:**

1. **Entities and activation.**
   - Entities with `hide` are built, hidden, on every machine, and `show`/`hide` work on them (late joiners included).
   - `enable`/`disable` on triggers; the trigger classes still missing: `idTrigger_EntityName`, `idTrigger_Timer`, `idTrigger_Touch` (and `idTrigger_Fade`, `idTrigger_Hurt` at least as named, activatable entities that log once; their effects are Phases 4/6).
   - `idTarget` family without lights or sounds: `idTarget` (null), `idTarget_Remove`, `_Show`, `_LockDoor`, `_SetKeyVal`, `_CallObjectFunction`, `idActivator`; `idTarget_EnableLevelWeapons`, `_RemoveWeapons`, `_Tip`, `_GiveEmail`, `_GiveSecurity`, objectives and the like exist and do nothing, quietly.
   - Open assumptions to settle in the dll: the order of a trigger's targets and its `call`; door events (`open`, `close`, `lock`, `isOpen`, `isLocked`); `Doom3EntityEvents`' events (none checked yet).
   - Check: Admin's script-unlocked doors open; an entity trace of a few targets/triggers matches.
2. **Shader parms, colour and lights.**
   - Entities: `setShaderParm`, `setShaderParms`, `getShaderParm`, `setColor`, `getColor`, changing what the materials draw at run time; the GUI command `setshaderparm`.
   - Lights: `On`, `Off`, `fadeInLight`, `fadeOutLight`, `setLightParm(s)`, `setRadius(XYZ)`, `setShader`, a light's own activation (toggle), `start_off`, light colour and parms through the mount's light records; entity `fadeIn`/`fadeOut`.
   - `idTarget_SetShaderParm`, `idTarget_FadeEntity`, `idTarget_LightFadeIn`/`Out`.
   - Sync: the host sends parms, colour and light state by entity number; late joiners get them.
   - Check: `doom3-entity-trace` light colour/parms per tic on a fade; screenshots against `doom3-reference-shots` before and after.
3. **Sounds.**
   - `idSound` speakers: `s_shader`, `s_waitfortrigger`, `s_looping`, `wait`/`random`, volume/distance overrides, activation and `On`/`Off`.
   - Events: `startSoundShader`, `startSound` (`snd_*` keys), `stopSound`, `fadeSound`, `cacheSoundShader`; the game's channels (a start on a channel replaces what plays there).
   - Mover and door sounds (`snd_accel`, `snd_move`, `snd_decel`, `snd_open`, `snd_close`, `snd_locked`…), the GUI `play` command through the same path.
   - Sync: starts, stops and fades broadcast by entity number; looping sounds reach late joiners.
   - Check: `doom3-entity-trace` sound starts/stops (shader, channel) for a map script sequence.
4. **Script objects, spawning and the rest.** Split in two runs (2026-12-05), as each themed package needed two or three review rounds.
   - **4a, entities made or scripted at run time:** `scriptobject` on map entities that aren't AI (constructor threads owned by their map's world, `self`), `sys.spawn` + `sys.setSpawnArg` + `setModel` (comm1's pipes), `onSignal`/`clearSignalThread` (every `SIG_*` listed with which the mount raises; SIG_BLOCKED never fires while movers don't block), `sys.trace`/`tracePoint` + `getTrace*` (alphalabs3's crane). Spawned entities have no map number: the host gives them numbers past the map's, a spawn record carries classname and spawnArgs, every machine builds them, late joiners get them. The same path should serve emitters and anything else on entities that aren't the map's.
   - **4b, `idElevator`** (32; floors, its GUI's `changefloor`, its inner door's enabled flag) and whether a player rides a mover at all, on the host and on a client. `idTarget_EndLevel` stays Phase 3.
   - **Then, if small:** multiplayer maps' own `maps/<map>.script`; RoE's `setGui`, `precacheGui`, `setGuiStates` (these need RoE mounted, see "Open questions").
   - Events left for later phases log once and are listed here by phase.
5. **Verification sweep.**
   - A recorder on `IScriptTracer` that writes the `doom3-script-trace` schema, and a diff against dhewm3 for Mars City 1 and one heavy map.
   - Every base and RoE campaign map: load, run `main`, fire every `call` key, no script warnings, coverage by (event, spawn class) recorded here. RoE's maps need a mount for `d3xp` first.
   - Per-frame VM cost on a heavy map; a host + client pass over what packages 1 to 4 sync.
   - RoE's `gamex86.dll` checked for differences in what Phase 1 took from base's.
   - Carried over from packages 1 to 3: the 1,368 lights that now pulse with their sound were never compared against dhewm3 (one light's colour over a few seconds), and the 27 that went dark rest on the disassembly alone; doors reach open and start closing 1 tic early (check whether a move's start is stamped with the last frame's time while its sound uses the event time); the offline build's warnings went from 68 to 69 after the engine update of 2026-12-05 (an obsolete `AggregateRenderer.CastShadows` in MapBatches among them); delta1's red light on the upper walls that dhewm3 doesn't show; the mover catch-up fix and the `locked` key change were never re-run with a client. From 4b: network props arriving empty on clients connected across a map load (find the engine-side cause or refill from the scene file), the same-map reload, an elevator on another map, mover smoothness above 60 fps.

**Moved out of Phase 1:** checkpoint serialisation of the runtime (to Phase 3's checkpoints; the state stays plain data); player effects of `idTarget_SetInfluence`, `idTrigger_Fade`, `idEarthQuake`, `idTrigger_Hurt` (Phases 4/6); cameras, emitters, fx (Phase 6); AI and character events (Phase 5); movers blocking and crushing.

### Design

- **Pipeline:** preprocessor (`#include`, `#define`) → lexer (reuse `Formats/Lexer.cs` if it fits) → parser → type-checked program → **bytecode**, run by a stack VM.
  - Use a VM rather than C# closures or iterators for three reasons. Threads suspend inside nested calls (`wait`, `waitFor`, `waitFrame`), and a VM with an explicit stack per thread makes that trivial. A thread's state can be serialized for checkpoints. And no codegen is needed (Reflection.Emit and expression compilation aren't available to game code anyway).
  - Compile once per mount, at mount time or lazily on first use, and cache it on `IdTech4Mount`. The compiled program is shared and read-only.
- **Runtime per scene, not per map:** a `GameObjectSystem` (or an equivalent) owns the threads, globals and object instances for one scene. It's created on demand by whatever needs it first: a map loading, a weapon being equipped, an NPC spawning. So a Doom 3 weapon in Sandbox's own map or a Doom 3 imp in another mount's map runs exactly as it would in a Doom 3 map.
  - Map scripts are just one user of it: a map's `main` (if that's what the game calls) starts when the map loads, in that map's namespace.
  - When several Doom 3 maps are loaded into one scene, each map's `$name` lookups resolve within its own map instance first. Entities spawned outside any map (from the spawn menu, say) resolve scene-wide.
- **Program model:**
  - globals and namespaces
  - functions, with typed parameters and locals
  - `object` types with fields, methods and single inheritance, where a method on a derived object replaces the base one (check how calls dispatch in the dll)
  - `scriptEvent` declarations become a native table keyed by name
- **Threads:** a scheduler on the host, ticked once per game frame.
  - Features: `thread f()`, `sys.wait`, `sys.waitFor( entity )` (until the entity's mover or animation is done), `waitFrame`, `killthread`, `sys.terminate`, `eachFrame`.
  - Bound each tick by an instruction budget so a broken script can't hang the editor.
  - Assumption to check: the game runs scripts at its 60 Hz frame (`GAME_FPS` in `doom_defs.script`), not per render frame.
- **Entities:**
  - `$name` resolves through `Doom3Entity` names in the map instance.
  - An entity whose def has a `scriptobject` key gets an instance of that object, with `self` set to it (weapons, AI, some map entities).
  - Map functions are named by `call` keys on triggers and by script-related keys on entities. Find every key that names a function in the defs before wiring them.
- **Natives:**
  - An internal `IScriptEntity` interface on mount components handles events by name. `sys.` events go to a system object.
  - An unknown event logs once per name and returns a default value, so maps degrade without crashing.
  - Track coverage as a counter: events implemented / events called by scripts.
- **Networking:**
  - Every machine builds the map itself: `MapBuilder` makes every root `NetworkMode.Never` (models, light records and their bindless indices only exist on the machine that made them), except item pickups that aren't bound and loose physics props that aren't bound and have nothing bound to them, which are network objects as the engine's `prop_physics` are. Each built entity has `Doom3Entity.Number` (its index in the `.map`), the key for replication.
  - Map and AI scripts, triggers, doors, activation and GUI commands run on the host only (`Doom3EntitySync.IsAuthority`). `Doom3EntitySync` sends clients, by entity number, what moved or was rebound, hidden/shown/removed entities and rotater on/off (with the frame it was at). Each changes message carries the host's scene time; clients play transforms back by snapshot interpolation about two host fixed updates behind, going by the shortest arrival delay over 2 s, measured on real time (a client's scene time lags the host's and gets stepped after hitches). func_movers are sampled on the host at the message's time, as they move in 60 Hz script frames.
  - Whether an entity is "networked" (moved by the engine as, or inside, a network prop) is decided once, when it spawns; one bound under a network prop later is sent like any other, with the prop as master.
  - A client asks for the full state whenever its worldspawn registers (in practice twice per join: the client builds the map once, destroys it and builds it again). The answer carries the host's frame count and GUI histories. The tracked state is only cleared when the worldspawn is destroyed, not when it's disabled.
  - Bobbers, pendulums and rotaters run on every machine from the shared game frame count (rotaters turn by frame count, not by adding frame time). About once a second the host sends its frame count and the scene time it reached it at; clients steer to it, taking up to 10 frames of difference over a few updates and jumping beyond that.
  - When the host plays a mount map scene directly (no MapInstance), clients build the map from the scene file through `Doom3MapSource`: only the objects the host left out (`NetworkMode.Never`).
  - Bound physics props are driven from the host with their motion off on clients. Not covered: AI.
  - Item pickups bound to an entity (cpu, mc_underground, delta2a, alphalabs3) are map entities like the rest: `NetworkMode.Never`, a `Doom3Entity` with their number, motion off on every machine (set in `Doom3Entity.OnStart`: the saved scene drops `MotionEnabled` on a prefab's copy), riding their master. Touch pickup runs on the host for every player, so it finds the host's copy; when a `Doom3Weapon` is taken there, `Doom3Weapon.LeaveMap` sends `Removed`, drops its `Doom3Entity` and network-spawns the host's copy before the inventory reparents it (a duplicate that only donates ammo is just removed). Verified on cpu in both host modes: one copy each per machine, within 0.15 units while the bobber moves, taken by either player (host and client inventories agree), gone for late joiners. Ammo items are `Doom3Ammo`, not a `BaseInventoryItem` (Sandbox's inventory takes only weapons from the world): on the host, each fixed update, a player whose inventory is within its `PickupRadius` of the item's box and below the ammo's cap gets `GiveAmmo` (a partial fill takes it, as in the game); the sound (`snd_acquire`, shader or file) goes to everyone by value through a static RPC, and a bound one sends `Removed` before it's destroyed. Verified on cpu in both host modes: loose items taken by either player gone on both machines with only the taker's reserve changed; the bound belt (1564) taken by the client or the host, gone everywhere and for late joiners; at the cap it stays, and a player standing on it takes it the moment they drop below. Sandbox's HUD ammo notice doesn't show for these (`PlayerInventory.GiveAmmo` hides the base one). Use-mode pickup of a bound item from a client would name a local object over RPC; untested (Sandbox uses Touch).
  - Weapons: see Phase 2.
- **Save state:** keep the VM state (globals, object fields, thread stacks, wait conditions) plain data, so it can go into a GoldSrc-style checkpoint later.

### Facts to take from the dll, not guess

The script compiler and interpreter are in `gamex86.dll`. Use string xrefs from the compiler's error messages to find it. Check:

- number semantics (float only? integer division?)
- `vector` ops and component access (`v_x`)
- string + float formatting
- whether `&&` / `||` short-circuit
- how `boolean` converts
- operator precedence and associativity
- how a method call on an object is dispatched, and what happens when a field is read on a null entity
- whether `$name` is resolved at compile time or run time
- `eachFrame` semantics
- what `sys.wait( 0 )` does
- the order threads run in within a frame

### Verification

- An offline harness (net10 console referencing `Code/Formats`, like the one used for the format parsers) compiles every `.script` with no errors and prints, per file, the natives it uses that aren't implemented yet.
- In the editor:
  - Mars City 1 runs its script without errors.
  - Admin's locked doors that scripts unlock do open.
  - An elevator (`func_mover` with `moveTo`) completes and its `waitFor` returns.
- Measure the per-frame VM cost on a heavy map.

### Map natives, in priority order

1. Threads and time: `wait`, `waitFor`, `waitFrame`, `thread`, `killthread`, `time`, `random`, `getEntity`, `print`.
2. ~~Movers~~ (done 2026-12-04, see "Movers" above): `move`, `moveTo`, `rotateOnce`, `rotate`, `rotateUpTo`, `time`, `speed`, `accelTime`, `decelTime`, `restorePosition`, splines, func_bobbing / func_pendulum.
3. Activation: `trigger`, `activate`, `On`/`Off`, `enable`/`disable`, doors' `open`, `close` and `lock`, plus the `idTarget_*` classes (Remove, FadeEntity, SetShaderParm, LockDoor, SetInfluence).
4. Presentation: `startSoundShader`, `fadeSound` and `idSound` speakers (5,227); `setShaderParm`; ~~`setGuiParm`~~ (done, see "GUI interaction"); `setColor`/`getColor`; `fadeInLight`; `hide`, `show`, `remove`; `bind`/`unbind`; `setKey`/`getFloatKey`.
5. Later: `idCameraView` / `idCameraAnim` cinematics, `idFuncEmitter`, `idEntityFx`.

## Phase 2: weapons rework, on the VM

### Status (2026-12-06)

**Scope (user, 2026-12-14): Phase 2 is weapons only.** The environment-fidelity work written into this section between weapon packages (F1-F8, V/S2/D1/G, the camera mirror and its tooling: the rows marked "fidelity track" in Docs/phase2-closeout-inventory.md) is its own track and doesn't hold Phase 2 open. The user also said (2026-12-14) fidelity "is already close enough": the track is parked, not scheduled. **Phase 2 decisions (user, 2026-12-14, "All of that sounds good"):** every USER item in the inventory takes its recommended option (U7: single-player rules in multiplayer, grabber beam and jitter for everyone; U5: ammo shared by name across base and d3xp; the rest keep the current behaviour); particle and beam brightness stays approximate (the 2026-12-07 decision), so items whose only open part is brightness are closed.

**How it's run:** as Phase 1's packages: the main session plans and reviews, an Opus subagent writes and tests each package, and review findings go back to the same agent to fix (user, 2026-12-06: cheaper than the main session fixing them).

**Packages:**
- **2a, weapons on the VM** (done, below): the 11 base weapons on their own scripts at 60 Hz, lowering and switching, the hand translation deleted.
- **2b, feel: skipped (user, 2026-12-11: "it actually already feels right").** Was: the view weapon's bob, lag and sway, landing dip, idle drift, muzzle kick, camera recoil, `hide_distance`; what of Sandbox's own camera bob and punch stays on while a Doom 3 weapon is held. Measured against `doom3-weapon-capture`'s `parts` and `view_kick`.
- **2c, the PDA** as a weapon, with its screen.
- **Order (user, 2026-12-06/07):** the particle package comes next, before 2b. The third-person hold package (2e) comes after particles.
- **P1, particles** (in, not finished, 2026-12-07: brightness of added particles and the plasma haze are open, see "Package P1: particles, state after two rounds" below): the `particle` decls drawn as the game draws them; weapon muzzle smoke, projectile trails and detonations; the maps' emitters. **P2, `fx` decls** (`func_fx`, `idEntityFx`) follows: the 56 `.fx` files are mostly lights, models, shake and decals, with particles as one action among them. Monster effects wait for Phase 5.
- **2e, third-person holds from Doom 3's own animations (planned 2026-12-07, user's idea; not started):** the s&box body holds, fires and reloads each weapon with the marine's weapon animations, retargeted bone to bone, instead of one of the engine's generic `holdtype` stances with a guessed turn of the gun (`HandTurn`). Detail under "Package 2e (planned)" below.
- **2d, the rest:**
  - **Weapon GUIs (user, 2026-12-06):** every weapon whose def has a `gui` key gets its screen drawn on the view model and fed by its script's `setGuiParm`, not only the BFG's. Take the list from the defs.
  - The soul cube (needs `idSoulCubeMissile` and FireWeapon's soul cube branch), RoE's weapons, `sys.spawn` for weapon scripts (the BFG overcharge's and the grenade-in-hand's explosion entities), brass, the BFG's beams (its muzzle-flash surfaces and `setColor`/`setShaderParm` glow landed 2026-12-07, see "After 2a: see-through squares"), the world model's joints and animation on proxies, the third-person model, `EnterCinematic`/`OwnerDied` hooks, the spawn-menu check of every prefab, the user's feel sign-off.

**Package 2a: weapons on the VM (2026-12-06, done; reviewed, see "How it was reviewed" at its end):**

The 11 base weapons (fists, flashlight, chainsaw, pistol, shotgun, machinegun, chaingun, handgrenade, plasmagun, rocketlauncher, bfg) run their own `weapon_scriptobject` on the script VM at a fixed 60 Hz, raise, lower and switching included. `Doom3Weapon.Scripts.cs` (the hand translation) is deleted; no per-weapon state code is left. Per-weapon data comes from the def and the script.

**What was built and where**

- `Code/Weapons/WeaponScript.cs` (engine-free, namespace `IdTech4.Weapons`): one weapon's script object and the player's side of it. It owns a `ScriptEntity` (itself the `IScriptEventHandler`), a host-driven thread, the `WEAPON_*` fields, status, state, ideal state, blend frames, the animation clock (start, end, frame commands) and the ammo rules. It implements the weapon event table's natives and calls an `IWeaponWorld` for anything in the world. `Tick( time, input, first )` is one game frame in the game's order: reload impulse, the player's weapon update (lower, holstered → switch, re-raise), fire/end-attack, UpdateScript, frame commands, hum stop.
  - Also `WeaponAnim`, `WeaponFrameCommand`, `WeaponStatus`, `SoundChannel`, `WeaponInput`.
- `Code/Weapons/WeaponTrace.cs` (engine-free): `WeaponTrace` parses a `doom3-weapon-capture` trace file (`at`/`hold`/`press`/`set duration`), and `WeaponTimeline` writes the capture schema (`weapon`, `weapon_state`, `projectile`, `sound_start`, `sound_stop`, `input`).
- `Code/Script/ScriptRuntime.cs`: host-driven threads (`CreateHostThread`, `SetFunction` = CallFunction with the stack cleared, `RunHostThread` = Execute with manual control, `Halt` = DoneProcessing). These are added methods; nothing existing changed. `ScriptThread.HostDriven`.
- `Code/Components/Doom3Weapon.cs` (rewritten): models, skins (`UseGroup` kept), ammo mapping, sounds by channel number, projectiles, melee, flash, flashlight, NPC `PrimaryAttack`.
- `Code/Components/Doom3Weapon.Script.cs` (new): hosting `WeaponScript`, `IWeaponWorld` explicitly implemented, input latching, switching through Sandbox's inventory, NextBestWeapon, the trace hooks.
- `Code/Components/Doom3ScriptSystem.cs`: weapon runtimes, the weapon clock (`TickWeapons` at `Stage.FinishUpdate`), weapon coverage in `doom3_script_coverage`.
- `Code/Components/Doom3WeaponTrace.cs` (new, debugging only): the trace player and recorder.
  - Console command `doom3_weapon_trace <trace> <outdir>`, with paths in `FileSystem.Data`.
  - `Doom3WeaponTrace.Begin( text, TextWriter, label )` for `run_csharp`.
  - Only active while a trace runs.
- `Formats/WeaponDecls.cs`: `WeaponDescription.PowerAmmo`. `IdTech4Mount.AmmoTypes()`.

**Structural choices**

- **The weapon owns its script entity.** `Doom3Weapon` makes a `WeaponScript` for its own `ScriptEntity`. It needs no `Doom3Entity` and no map: the runtime comes from the scene's `Doom3ScriptSystem.WeaponRuntimeFor( mount )`, made on demand. All traces ran on Sandbox's flatgrass, a non-Doom map, with prefabs picked up through the inventory.
- **Separate weapon runtime per mount**: the same compiled `ScriptProgram`, with its own globals and threads, kept out of `runtimes` (so `RunScript`, `MapGone`, the host-only frame loop and `Coverage` don't see it).
  - Checked before choosing: weapon scripts share only `sys.` events and one global with map-side scripts. That global is `global_flashlight_intensity`, which `ai_alphalabs2_scientist1.script` writes to dim the flashlight during alphalabs2's plasma discharges. No `maps/*.script` writes it.
  - So `Doom3ScriptSystem.CopySharedGlobals` copies it from the mount's map runtime to its weapon runtime at each weapon frame on the host (indices looked up once per mount). The host also sends it to clients when it changes (`SendSharedGlobals` → static `Doom3Weapon.BroadcastSharedGlobal`, host-only RPC), and a client's weapon runtime takes the received value. A client that joins after the last change doesn't get it until it changes again. Not run on alphalabs2 itself.
  - Its `sys.` natives are the builtins (with the corrected shared `getTime`, below) plus `radiusDamage` (to a host RPC). `sys.spawn`, `trigger` and the global `setShaderParm` are left out, so a client's weapon script can't spawn or trigger map things. Weapon-script `$name` lookups would still go through the scene's names; no weapon script uses one but `$null_entity`.
- **Who runs it**: the owner (`!IsProxy`, held by a `PlayerController`). Host-authoritative through RPCs:
  - Ammo: the clip goes through `TakePrimaryAmmo`/`HostLoadClip`, the reserve through the inventory's `TakeAmmo` mirror.
  - Projectiles: `HostLaunch`.
  - Radius damage: `HostRadiusDamage`.
  - Sounds, the muzzle flash and the flashlight are broadcast.
  - Proxies don't run the script.
- **Net fields**: not emulated. `isMultiplayer`/`isClient` answer 0, so the owner's script takes the single-player path. `WEAPON_NET*` stay 0, and `netReload`/`netEndReload` do nothing (in the dll they only send an event from a server: 0x1009fb50/0x1009fb70). `WEAPON_NETFIRING` is only used to drive a client's copy, which nothing runs here.
- **Clock**: `Doom3ScriptSystem` keeps a weapon clock of its own. It counts 60 Hz frames from this machine's scene time (`Time.Delta`), at most 5 frames an update, and isn't steered by the host's frame count. `WeaponTimeMs` = floor(frame·1000/60) (16, 33, 50, …, as dhewm3). The weapon frames run at `FinishUpdate`, after the inventory has pumped `OnControl`. Each weapon runtime's `RunFrame` comes first (normal threads, such as `delayRemove`'s), then each weapon's `Tick`. A weapon taken out during a frame runs in that frame. View models are drawn from `WeaponDrawMs` (the clock between frames), so the drawn animation doesn't step at 60 Hz.
- **Input**: `OnControl` latches `attack1` down/pressed and `reload` pressed every render frame. The next weapon frame takes them: attack = down or pressed since the last frame, so a tap under 16 ms isn't lost; reload is an impulse for one frame.
- **Switching**:
  - `OnHolstering( next )` refuses a voluntary switch while the script runs here, and remembers the target (the game's ideal weapon). The weapon frame then sets `WEAPON_LOWERWEAPON` while the weapon is ready, as PutAway does every frame.
  - Once the script reports `weaponHolstered`, the next frame calls `CompleteSwitch`: the owner sends `HostCompleteSwitch` (allow + switch on the host), then switches locally with `allowHolster`.
  - On the host, a client's weapon (a proxy there) refuses too and asks its owner to lower it (`OwnerRequestSwitch`), so the host's `ActiveItem` doesn't flip mid-lower.
  - A new target while lowering replaces the old.
  - Forced switches (death, drop, removal) skip `OnHolstering`. `OnHolstered`/`OnDisabled`/`OnDestroy` end the script, which runs its `destroy` (the chainsaw's putaway sound, the chaingun's body3 stop).
  - The next weapon makes its script object and is raised on its first frame.
  - The empty grenade's `nextWeapon` goes onto Sandbox's inventory through NextBestWeapon (below).
  - After a completed switch the weapon does nothing for up to 60 frames until the inventory takes it out of the hands. On a client the `ActiveItem` change lands a frame or two later, and the holstered weapon was raised again for one frame before this.

**Facts from base gamex86.dll** (disassembly; addresses are the functions)

- idWeapon fields: `WEAPON_ATTACK` … `WEAPON_LOWERWEAPON` are field pointers at +0x658…+0x670, found by name in GetWeaponDef (0x100a4aa4…0x100a4c4c, "Missing '%s' field in script object '%s'").
  - Thread +0x678, status +0x674, state +0x67C, idealState +0x69C, animBlendFrames +0x6BC, animDoneTime +0x6C0, isLinked +0x6C4.
  - Status values: ready 0, outofammo 1, reload 2, holstered 3, rising 4, lowering 5.
- One persistent thread per weapon, with manual control. Execute (0x10141730) skips a thread whose timed wait hasn't come; for such a thread waitFrame (0x10141040) sets no time, so it just yields to the next UpdateScript; wait (0x10140fe0) is time + fistp(s·1000).
- UpdateScript (0x100a2470), only on a new game frame:
  1. If an ideal state is set, SetState.
  2. `while ( (Execute() || idealState) && count-- )` with count 10, SetState again whenever an ideal state is set.
  3. `WEAPON_RELOAD = 0`.

  So a state change starts the new state function in the same frame, up to 10 times.
- weaponState (0x100a2a40): checks the function exists, sets idealState and blend frames, sets isFiring if the state is "Fire", and DoneProcessing (+0x1B3C) on the thread. SetState (0x100a19c0): CallFunction(clear stack), state = name, blend frames kept, idealState cleared; it prints "%d: weapon state : %s".
- Status events:
  - weaponReady 0x100a2ac0: ready, RAISE = 0, starts the hum.
  - weaponOutOfAmmo 0x100a2b00: RAISE = 0.
  - weaponReloading 0x1009f9b0.
  - weaponHolstered 0x100a2b30: LOWER = 0.
  - weaponRising 0x100a2b60: LOWER = 0, owner callback.
  - weaponLowering 0x100a2b90: RAISE = 0, owner callback.
- Flag setters:
  - Raise 0x100a13d0 sets RAISE.
  - PutAway 0x100a13f0 sets LOWER.
  - Reload 0x100a1420 sets RELOAD (from idPlayer::Reload 0x10070cf0, the reload impulse).
  - BeginAttack 0x100a1580: attack time unless out of ammo; the hum stops if ATTACK wasn't set; ATTACK = 1.
  - EndAttack 0x100a15e0: ATTACK = 0, the hum restarts.
- Game-called script functions:
  - ConstructScriptObject 0x100a2390: `init` runs at once on the weapon thread.
  - DeconstructScriptObject 0x100a2400: `destroy` at once, then the object freed. Called from Clear (0x100a3460) at the start of GetWeaponDef 0x100a3a40.
  - GetWeaponDef starts `snd_hum` on channel body, links, constructs, then UpdateSkin (0x1009f600). UpdateSkin runs on a shared thread (pointer at 0x10422c34) with CallFunction + Execute, leaving the weapon's own thread as it was; the mount uses a thread of its own (`ScriptRuntime.Call`).
  - EnterCinematic 0x100a2510 (also clears every WEAPON_ field), ExitCinematic 0x100a25d0, NetCatchup 0x100a2610, OwnerDied 0x100a4ce0, WeaponStolen 0x100a4d70.
  - These are only reachable through `WeaponScript.CallScript`; nothing in the mount calls them yet (no cinematics, no owner death hook).
- idPlayer::UpdateWeapon (0x10079ce0):
  - If ideal ≠ current: PutAway while IsReady (0x1009f7d0: ready, outofammo or reload). If IsHolstered (0x1009f820): current = ideal, GetWeaponDef, Raise, in the same frame.
  - Else if holstered: NextBestWeapon if AmmoAvailable (0x1009f920) is 0, else Raise.
  - Then FireWeapon (0x10079120) while the attack button is down: only if IsReady. If ammoInClip = 0 and no ammo available, NextBestWeapon; else BeginAttack.
  - On release (old buttons), EndAttack.
- PresentWeapon (0x100a62b0): view placement, then UpdateScript (0x100a6468), lights (0x100a0d70), UpdateAnimation (0x100230c0, frame commands), and at the end (0x100a685d) StopSound(body) every frame the status isn't ready, while the weapon has a hum.
- NextBestWeapon (0x10070d40): from weapon 15 down, the first that's owned, has ammo and has `weapon%d_best` set; else weapon 0 (fists). Sets idealWeapon; weapon switch time +150 ms.
- Ammo (idInventory::HasAmmo 0x1006d350, UseAmmo 0x1006d380):
  - HasAmmo(type, n) is −1 with no type or no n, else count/n. The count includes the clip.
  - useAmmo 0x1009f9c0 takes powerAmmo ? n : n·required from the inventory (unless there isn't that much) and the same from the clip if the weapon has one, clamped at 0.
  - addToClip 0x1009fa40: min(clip + n, clipSize, available).
  - ammoAvailable 0x1009fac0, totalAmmoCount 0x1009fb00 (HasAmmo(type, 1)), clipSize 0x1009fb30.
  - launchProjectiles 0x100a68c0: nothing without available ammo or with an empty clip; powerAmmo spends (int)dmgPower + 1, capped at the clip (dmgPower takes that value too), else ammoRequired; the clip loses the same (1 for normal weapons).
  - The mount was spending ammoRequired for the BFG; now fixed.
- Animation:
  - playAnim/playCycle (0x100a2c30/0x100a2df0): blend = animBlendFrames·1000/24 (integer), then blend frames cleared; done time = the channel's anim end time (GetEndTime 0x100cb7c0), −1 for a cycle; an unknown anim warns, clears the anims and counts as done.
  - animDone (0x100a2fb0): `doneTime − blendFrames·1000/24 ≤ time`.
  - md5anim length (0x100cafc9): ((frames − 1)·1000 + rate − 1) / rate ms.
- getTime (idThread 0x10141a70): `(float)( ms × 0.001f )`. That isn't the nearest float to ms/1000, and the difference shows: the pistol fired a tic later in dhewm3 than "4.816 + 0.4" predicted.
  - Round two: the shared builtin (`ScriptRuntime.Natives.cs`) now does this for every runtime, maps included; it used `(float)(ms/1000.0)` before.
  - Probe `probe\gettime.script`: a map script printing `getTime()·1000` and `(getTime() − 4)·100000` each tic for 300 tics, with three threads counting frames for `getTime() + 0.4 / 0.1 / 1.333` waits, 40 each.
    - dhewm3 (`run_probe.ps1`): 420 printed lines.
    - The VM offline (harness `-probe`, the same compile order and tic times) with the new rounding: identical, line for line.
    - The same probe with the old rounding (`HARNESS_OLDTIME=1`): 245 of the 420 lines differ.
    - Both also reject a local named `start` (a scriptEvent name).
- object_call frame command (0x100372f0): the entity's script-object function run at once on the game's frame-command thread.
- The event table: idWeapon's at 0x101e41f8 (handler addresses noted in `WeaponScript.TryCall`). autoReload (0x100a2bc0) reads the owner's `ui_autoReload`. It returns 0 early when byte 0x1043F422 is set, the same byte that makes useAmmo, addToClip, createProjectile and launchProjectiles skip their ammo work (presumably "is a client"). netReload/netEndReload test 0x1043F421 (presumably "is a server"). The mount's `AutoReload` is true.

**From the dhewm3 traces** (no disassembly behind them)

- Frame commands: a command on frame F ((F−1)/rate s in) runs in the first frame after the anim's start frame whose time is that far in or more, and never in the start frame. Fitted to the pistol: its frame-1 fire sound came one tic after Fire, its frame-7 raise sound 250 ms in exactly. Every weapon's sounds then matched.
- The record's anim name is the name the script asked for ("fire", although the pistol's anim is "fire1").
- A new weapon given is switched to (the shotgun given at tic 6 was lowered to as soon as the fists were ready). `give` of an item gives its ammo twice (dhewm3's give calls the pickup twice: 10 grenades). The trace player emulates both; they aren't mount behaviour.
- The melee miss sound is on the weapon, channel body2.
- The flashlight's "flash" field is its light (on from its raise).
- The empty grenade switches straight to the pistol with no lower anim (Fire → `weaponHolstered` → `nextWeapon` → next frame's switch). Holstered → next weapon's Raise is one frame.

**Results** (dhewm3 `run_trace.ps1 -TestMap` vs mount, both projected on weapon, state, status, anim name and frames, flash, clip, reserve, `weapon_state`, `projectile` def, weapon sounds; diffed with the skill's `diff_timeline.ps1`)

| weapon | offline harness | mount, flatgrass (host, solo) | mount, alphalabs1 |
|---|---|---|---|
| pistol | exact | exact | exact |
| shotgun | exact | exact | exact |
| machinegun | exact | exact (also at ~20 fps) | exact |
| chaingun | exact | exact (also at ~20 fps) | exact |
| plasmagun | exact | exact | exact |
| rocketlauncher | exact | exact | exact |
| bfg | exact | exact | exact |
| handgrenade | exact | exact | stopped at tic 841: the player died to his own grenade in the start room |
| fists | exact | exact | exact |
| chainsaw | exact | exact | exact |
| flashlight | exact with dhewm3's random swings replayed (`HARNESS_PICK=2,2,1,1`) | differs only after the first random fire1/fire2 choice: the mount picked differently; that its tics then follow the anim chosen is inferred from the harness replay, not shown in the mount | differs the same way |

- "Exact" means every compared field on every tic and every event at the same tic.
- Code state of each column:
  - Harness: the final `WeaponScript`.
  - Flatgrass and alphalabs1 columns: the tree before the last three engine-side changes (the post-switch hold, `OnEnabled`, the shared-global copy, the sound-stop order).
  - Final tree: re-run on flatgrass for pistol, chainsaw, handgrenade and machinegun, all exact (`mount_final`). The multiplayer host's machinegun timeline, after the post-switch hold, also matched the machinegun reference over the tics where the inputs are the same (0 to 149).
- No constant offsets remained. The two that showed up had causes and were fixed:
  - the `getTime` float rounding (1 tic on some pistol shots);
  - the weapon clock's origin. The mount's clock had run ~100 s before a trace, which changes float rounding of `getTime + rate`. The trace player now starts the weapon clock at 0 as dhewm3's map does. That's trace-only; in play the same rounding drift exists in the game after long play.
- Each trace covers: raise from the fists, one shot, sustained fire, reload, fire the clip empty with auto-reload, and switch to the fists and back. The machinegun's and plasmagun's also choose the weapon again while lowering. The grenade's throws all 10 and switches away when empty, then is given and raised again.

**Verified**

- Offline harness (scratch `pkg2a\harness`: net10 console compiling `Code/Formats`, `Code/Script`, `Code/Weapons` against Sandbox.System.dll, reading the pk4s) replays each trace file: all 11 as above.
- Editor (IdTech4 project, host, solo), Sandbox's flatgrass (`scenes/sandbox.scene`), traces via `run_csharp` → `Doom3WeaponTrace.Begin`: all 11 as above. The prefabs were picked up through `BaseInventoryComponent.Pickup`; no Doom 3 map was loaded (item 5).
- Frame-rate independence: the machinegun and chaingun traces with a 45 ms busy-wait hook every frame (mean ~20 fps, frames down to 5 fps), identical to the 90 fps runs and to dhewm3.
- alphalabs1 played directly, all 11 traces: no script warnings or exceptions. Weapon coverage was 40/40 events called implemented. BFG overcharge and grenade-in-hand were run separately: 47/49 (sys.spawn and a `setOrigin` on the null explosion it returns).
- Map scripts after the `Doom3ScriptSystem`/`ScriptRuntime` changes: Mars City 1 played directly. Main and all 6 `call` keys fired (bioscan door scripts: `open` ×1, `lock` ×5, `close` ×3, movers, splines). 18/18 events answered, 0 unanswered, no warnings.
- Multiplayer: package built with SboxBuild into `<engine>/mounts`. Host = editor on mounttestingmap `scenes/main.scene`; one client `sbox.exe -joinlocal … -mcp`; both on the hidden desktop. The host played `mp_host.trace.txt` (machinegun: sustained fire, reload, pistol, back) while the client played `mp_client.trace.txt` on what the host gave it (pistol, reload, shotgun, machinegun) at the same time.
  - Clip and reserve of both players' four weapons agree on host and client.
  - `ActiveItem` agrees (machinegun on both, for both players).
  - Projectiles spawned on the host only: 50 = 23 (host timeline) + 27 (client timeline); the client launched 0 itself.
  - The host heard 30 of the client's sounds and saw 15 flashes; the client heard 48 and saw 23 of the host's.
  - The client's switches went pistol → shotgun → machinegun through the lowering path (no `ActiveItem` flip mid-lower) after the fix above.
- Late joiner: a second client joined after those switches (`+net_local_port` is the host's port: 55333 again, `+instanceid 3`). It saw both players' `ActiveItem` as the machinegun with a world model, and every weapon's clip and reserve as the host does.
- Real input (not `DebugInput`), final tree, flatgrass: attack1 held through `Input.SetAction` in a StartUpdate hook for 1.5 s with the machinegun fired 15 rounds (clip 60 → 45). A reload press then ran Reload (clip 60, reserve 459 → 444). This went through `OnControl`'s latch.
- Offline build `dotnet build IdTech4/Code/idtech4.csproj`: 0 errors, 66 warnings (was 68 at the package's start; two new CS1573s were fixed). The editor's compile passed (no prohibited APIs, no primary-constructor parameters).

Second round (after the review):
- The pistol and machinegun traces on flatgrass, editor, after the round's code changes: exact. The client-mode clock change came later; the trace player's host path only had its clock reset moved after the gives.
- `doom3_weapon_trace` console command: it was never registered. A mount's assembly only lists exposed types, so ConCmds on the plain `Doom3WeaponTrace` class weren't found ("Unknown Command"), and `[Expose]` isn't available to game code. The two commands are now declared on `Doom3Weapon`. Run with `doom3_weapon_trace doom3_weapon_trace_test/pistol.trace.txt doom3_weapon_trace_test/out` (data folder), it wrote a timeline identical to dhewm3's pistol trace. The test folder was removed afterwards.
- Drop mid-lower (flatgrass, host, solo): machinegun raised, then pistol chosen.
  - While the machinegun's Lower state ran, `inventory.Drop( machinegun )`: no exception or warning.
  - The dropped weapon's script ended (not in the inventory). Sandbox switched to its best item (the flashlight), whose script raised to Idle.
  - Choosing the pistol afterwards raised it to Idle.
  - The weapon runtime had 0 threads before and after; one weapon was ticking (the active one) throughout.
- Holder killed mid-lower: the same setup, then `IDamageable.OnDamage( 10000 )` on Sandbox's `Player` during Lower.
  - No exception or warning. The old player and its weapons were destroyed; 0 runtime threads; the ticking list held only the new active weapon (invalid ones are dropped).
  - After the respawn, a fresh trace raised the pistol and fired (clip 12 → 11).
- NPC `PrimaryAttack`: a `Sandbox.Npcs.BaseCombatNpc` armed by `ArmWith` with the Doom 3 machinegun, and another with the fists, each called 3 times.
  - Machinegun: 3 projectiles launched by the host, clip 60 → 57 (one round a shot); `BaseNpcInventory`'s bottomless reserve is untouched.
  - Fists: no projectile, no exception.
  - Neither made a script (`script=none`).
- A client's shotgun reload in multiplayer: host = mounttestingmap editor, one client. The client-owned shotgun's clip and reserve were sampled every 50 ms on both machines while the client played the input.
  - Plain reload: 5 → 7 (reserve 312 → 310) → 8 (309, the second `addToClip` capped at 1).
  - Interrupted reload: 3 → 5 (308 → 306) → 7 (304), then the attack broke the reload loop into Fire, clip 6.
  - Each machine went through the same sequence; the host ran about 0.1–0.15 s behind. Totals add up (clip + reserve 315 → 310 after 5 shots), so nothing was counted twice.
- Flashlight dimming on a client: the client held the flashlight; on the host, `global_flashlight_intensity` was set in the map runtime (0.3, then 1).
  - The client's flashlight intensity followed (light parm 3 at 0.3, then 1), through the client's own weapon script (`updateLightIntensity`).
  - The host's copy of the client's flashlight showed 0.3 too (the flashlight broadcast).
- Mars City 1 after the `getTime` change: main + all 6 call keys, same coverage as before (18 events), no warnings.

**Not verified**

- A re-enabled active weapon (`OnEnabled`).
- The flashlight dimming driven by alphalabs2's own scientist script (set by hand on the host instead).
- `doom3_weapon_trace_stop`.

- Damage from the client's projectiles on another player or an NPC. Projectiles are the host's `Doom3Projectile` as before; only their launch count was checked.
- Proxies' view models and animation: proxies still show only the world model, unanimated, as before.
- A client holding a weapon at 20 fps; a client trace against dhewm3 (the client trace wasn't diffed; its states were read).
- The grenade's in-hand explosion and the BFG overcharge damage amounts. They ran (the player died); damage numbers weren't compared.
- `EnterCinematic`/`ExitCinematic`/`OwnerDied`/`WeaponStolen`: implemented through `CallScript` but not called by anything.
- RoE maps and the d3xp mount's weapons (RoE's own weapons are out of scope; the base weapons in d3xp weren't run).

**Assumptions**

- Each Sandbox weapon has its own script entity and starts holstered. The game reuses one idWeapon whose status persists (holstered) across defs, which this matches. `WEAPON_*` fields start cleared.
- The frame-command rule above, fitted and matched on all 11, not disassembled.
- An animation chosen at random among numbered variants: uniform, with C#'s RNG. The game uses its own RNG, so random choices differ (the flashlight).
- `WeaponDrawMs` interpolation and the view model's blend (render-time linear, frozen old pose) are as before.
- NextBestWeapon onto Sandbox's inventory:
  - Among Doom 3 weapons by `def_weaponN` index.
  - With none, the fists; with no fists, Sandbox's `GetBestItem` other than this one.
  - `weaponN_allowempty` isn't used (the dll's loop only reads `_best`).
- A switch to a non-Doom item (or to nothing) still lowers first.
- The hum (`snd_hum`) is the plasmagun's only. Its start at construct and its per-frame stop match dhewm3.
- Sounds on channel 0 (`SND_CHANNEL_ANY`) stop nothing; other channels replace what's on them. Not checked beyond the traces.
- `setShaderParm`/`setColor`/`setGuiParm` on the weapon are taken and dropped (the BFG's glow and GUI are later packages). `setLightParm( 3 )` dims the flashlight's light.
- `setJointAngle`: the roll turns the view joint about its forward axis (the chaingun barrels), as before. The world model's joint isn't turned.
- The clip of a weapon given in the game is full (dhewm3's machinegun had 60 with 10 bullets given). The mount still loads the clip from what's carried when a weapon is picked up. The trace player fills clips at `give ammo` to match. Whether the game clamps a given weapon's clip to what's carried wasn't checked.

**Left out, with call counts** (alphalabs1 run plus the specials trace)

The "40/40 implemented" headline counts handlers that answer but do nothing. These don't log:
- `setColor` 451 and `setShaderParm` 2 (the BFG's glow, the flashlight's skin parm).
- `setGuiParm` 201 (the BFG's GUI).
- `setJointAngle` 1534 calls: the view half works, the world-model half does nothing.
- `setLightParm` 2: parm 3 dims the flashlight; others do nothing.
- `netReload` 13 and `netEndReload` 2 (do nothing by design).
- `isInvisible` 83 (always 0).
- `allowDrop` (stored, unused).
- `getPreviousWeapon` (always "").

Unanswered:

- `sys.spawn` (1 call: the BFG's overcharge explosion entity; the grenade's would be another). It answers null, so the explosion's `setOrigin`/`setShaderParm` go to nothing (1 call each).
- Brass (`ejectBrass`, no script call), muzzle-flash sprites, the BFG's beams, view feel (bob, sway, kick, recoil, `hide_distance`): later packages.
- Weapon GUIs, for every weapon whose def has a `gui` key, not only the BFG's (`setGuiParm` is taken and dropped now): a later Phase 2 package.
- The soul cube: not included. Its `def_projectile` is `projectile_soulblast` with spawnclass `idSoulCubeMissile` (weapon_soulcube.def), which the mount's projectiles don't cover. Its `Fire` sets `WEAPON_START_FIRING` for the player script, and FireWeapon has a soul-cube branch (0x10079259: "soulCubeNotReady", back to the previous weapon). Listed for later.
- The PDA (Phase 2's later package).

**Known defects / differences**

- **Choosing the active weapon again while it's lowered** for another doesn't call off the switch in play: Sandbox's inventory returns before asking the weapon when the target is the active item (`SwitchInternal`; `PlayerInventory.SwitchWeapon`). `Doom3Weapon.Reselect()` does it; only the trace player calls it. Checked in round two for a host-game-agnostic way to see it from the weapon: there isn't one. The engine's inventory reads no slot input; Sandbox's slot selection lives in its own hotbar UI with its own input names, so catching it in `OnControl` would tie the mount to Sandbox's input names. Left as is.
- **Raise one frame later on clients**: on a client the next weapon raises one frame later than on the host (holstered + 2 frames instead of + 1), because the `ActiveItem` change callback lands later there.
- **Reload during a non-reloadable state is lost.** A reload pressed while the shotgun fires is dropped, as in the game (`WEAPON_RELOAD` lasts one script run).
- **Late joiners and the shared global**: a client that joins after `global_flashlight_intensity` last changed isn't sent it until the next change.
- **Hotload during play stops the weapons** (and prefab pickup fails) until doom3 is remounted and play restarted. The cause wasn't traced; it's a test trap rather than a gameplay one.
- **Lowering can't be refused.** Forced holsters (Sandbox's seat holster, death) skip lowering, as designed.

**Notes on the code**

- Test hooks (round two):
  - `Doom3Weapon.DebugInput` and `DebugState` are internal.
  - The always-counting static counters are gone: counting lives in `Doom3WeaponTrace.Counting`, null (nothing counted) until a test calls `Doom3WeaponTrace.StartCounting()`.
  - Public for `run_csharp` tests: `Doom3WeaponTrace.Begin`, `IsRunning`, `StartCounting`, `Counting`, `CountsText`, `Describe( inventory )`.
  - `Reselect` is internal.
- Trace tool fix (round two): starting a trace on a client no longer resets the weapon clock. It had left a carried shotgun's `next_attack` 16 s in the future, so a client trace didn't fire. The host path still resets it, after the trace has replaced every Doom 3 weapon.
- Still keyed by script object, but not states: `HoldTypes` and `UsableByNpcs` in `Doom3Weapon.Configure`.
- `<engine>/mounts/IdTech4` was rebuilt from the final tree of round two.

**Re-running**

- Trace files: `scratchpad\pkg2a\traces\<weapon>.trace.txt` (and `specials`, `mp_host`, `mp_client`).
- dhewm3: `tools\ref_trace.ps1 -Names pistol,…` (run through hidden-desktop-launch's `Start-OnDesktop.ps1` with `powershell.exe`) → `ref\<weapon>\timeline.jsonl`.
- Harness: `dotnet harness\out\harness.dll traces\<w>.trace.txt mine\<w>.jsonl`.
- Mount: in play mode, `run_csharp` `cs\trace_start.cs` (reads `cs\current.txt`, optional `cs\outdir.txt`; calls `IdTech4.Doom3WeaponTrace.Begin`) → `mount\<w>.jsonl`. `tools\mount_traces.sh <editor pid> <outdir> <names…>` does a batch, and `cs\trace_slow.cs` does the frame-rate run. In game, `doom3_weapon_trace <trace> <outdir>` does the same with data-folder paths.
- Diff: `sh tools/compare.sh <w> mine|mount|mount_al1|mount_slow`. It projects both with `tools\project.py`, then runs `diff_timeline.ps1 -Types weapon,weapon_state,projectile,sound_start,sound_stop`.
- Multiplayer: `tools\mp_up.sh`, `cs\mp_give.cs`, `cs\mp_state.cs`; round two `cs\mp_sample.cs` (clip/reserve sampler), `traces\mp_shotgun*.trace.txt`, `traces\mp_flash.trace.txt`, `cs\mp_flash_host.cs`.
- Round two editor checks: `cs\midlower.cs` (drop/kill mid-lower), `cs\npc.cs` (NPC `PrimaryAttack`).
- `getTime` probe: `probe\gettime.script`. dhewm3 through `tools\ref_probe.ps1 -Name gettime` → `probe\gettime_ref`. The VM: `dotnet harness\out\harness.dll -probe probe\gettime.script out.txt 3600` (`HARNESS_OLDTIME=1` for the old rounding).

**How it was reviewed (main session)**
- Read: the whole diff of round one and the new files (`WeaponScript.cs`, `Doom3Weapon.Script.cs`, the `Doom3ScriptSystem` and `ScriptRuntime` changes, `Doom3Weapon.cs`'s changed lines); round two's changes to the shared globals, `getTime` and the test hooks. `WeaponTrace.cs` and `Doom3WeaponTrace.cs` were not read line by line.
- Run by the main session: the offline build (0 errors, 66 warnings) after each round; the offline harness rebuilt on round one's tree, 10 weapons exact against dhewm3; the editor on round one's tree, shotgun and handgrenade traces on flatgrass, exact, no unanswered weapon events.
- The agent's word only: everything in multiplayer, alphalabs1, Mars City 1, the frame-rate run, the `getTime` probe, and all of round two's runs.

**After 2a: muzzle-flash quads hidden on view models (2026-12-06; user's report of a see-through square at every weapon's muzzle):**
- Cause: the view models' muzzle-flash surfaces (`*_mflash*`, the rocket launcher's `rocketlauncher_fx*`; `deform sprite`/`tube`, sort `nearest`) were drawn always. The game shows them only while `( time + parm4 ) * N < 1`, just after a shot sets parm4; the mount doesn't set the view model's parms. `ApplySkin` counted on a `GroupWithoutLast` group to leave them out, which models only have for screen-reading surfaces drawn last, so view models have none. Older than 2a by the code (same `ApplySkin` at e834dea7); not run there.
- Fix: `Doom3Weapon.HideFlashes` (after `UseGroup` in `ApplySkin`, and on the world model) overrides, per index, every surface whose material as declared (`Decls.FindDeclaredMaterial`; the bound copy has the parm folded away) has all its stages behind a condition that reads a shader parm, with the mount's invisible material. No material group is chosen by name.
- Verified (agent, flatgrass, the engine's `screenshot` command; MCP `camera_screenshot` doesn't show the square): the square on the chaingun before; none on any of the 11 weapons after; pistol trace still exact. Main session: read the diff, built, looked at the before and after shots.
- Not verified: the world model's flashes; a Doom 3 map. The flashes still never show when firing (parm4 isn't driven): with 2d's muzzle-flash sprites.

**After 2a: Doom 3 shader, smooth shadows and ambient light outside Doom 3 maps (2026-12-06) (the user's report; done by a second Opus agent beside the weapons work):**

The user played Doom 3 content on Sandbox's flatgrass (`scenes/sandbox.scene`) and saw (1) view weapons' hands cut into black triangles where the sun's shadow crossed them, and (2) everything drawn with the Doom 3 shader far darker than its surroundings.

**Bug 2, too dark (cause found and fixed).** `surface.shader`'s `LightLayers` adds up direct lights only: the binned lights and the engine's sun. Nothing in `MainPs` adds the indirect light that s&box's own shading takes in `lighting.slangh`'s `CalculateIndirectLighting`: the light probe volume, the cube map probes' diffuse, the scene's ambient colour and DDGI. A Doom 3 prop in shade on flatgrass was therefore black, while a Sandbox prop beside it was lit by the cubes. Measured over the shaded barrel in `before/after_fg_shade_cam.png`: every pixel was 0 before; the mean is 44 and the maximum 127 out of 255 after.
- Fix: `SceneAmbient()` copies the engine's path for surfaces without lightmaps. It uses the probe volume when `ProbeLight::UsesProbes()`. Otherwise it walks the cluster's cube maps the way `AmbientLight::FromEnvMapProbe` does, blended with `AmbientLightColor` by its alpha. DDGI goes over either. The result is irradiance in linear space, sampled along the first layer's bumped normal.
- How it's added: on lit (opaque) surfaces it is multiplied by the lit layers' diffuse colour (both layers when there are two) and added in linear space after the direct light, as `ToGamma( ToLinear( direct ) + ambient * albedo )`, saturated. When the ambient is zero, `A.rgb` is left exactly as it was.
- Unchanged: unlit stages, translucent and multiply surfaces, specular. No indirect specular is added; the user turned probe reflections down before.

**How Doom 3 maps stay the same.** A Doom 3 map has no probe volume, no DDGI, no AmbientLight and the sky's indirect light off (`MapLoader.AddSky`), so all of that is zero by itself. Its only cube maps are the realtime probes the mount adds per `.proc` area for engine-shaded things.
- `MapLoader.AddReflections` now gives every one of them `Priority = -10000` (`Doom3ProbePriority`). The engine packs that into the probe's `Attributes.z` as 10000 + 10000 − priority = 30000. The shader skips cubes with that key (`DOOM3_PROBE_PRIORITY_KEY`).
- All mount probes share the one value, so they still sort among themselves by box size, as they did at 0. Engine shading of players and Sandbox props in Doom 3 maps should therefore be unchanged; that is inferred, not measured.
- This is a per-probe tag, not a per-map flag: any non-mount probe placed in a Doom 3 map would light Doom 3 surfaces.
- Positive control, run on the committed build in Mars City 1 (`ctrl_mc_*`):
  - All 54 probes set back to priority 0 by `run_csharp`: the whole view brightened (mean |Δ| 10.8/255; 39% of pixels changed by more than 8).
  - Restored to −10000: the shot matched the tagged one exactly.
  - So the tag is what keeps the map dark. The installed `light_binner.slangh` comments `Attributes.z` as unused, but it does carry the priority.

**Bug 1, faceted shadows (fixed as seen; the mechanism is partly inferred).**
- Cause in the shader: shadow maps were read with the receiver offset along the triangle's own normal, `ComputeShadowReceiverNormal()` from `ddx`/`ddy` (surface.shader `LightLayers`, old line 554). That offset was used for the local lights (old line 625) and the sun (old line 642), so each triangle moved its lookup a different way. The engine's own shading uses the interpolated vertex normal (`lighting.slangh` `ShadowReceiverNormal`).
- Fix: the shader now uses the interpolated vertex normal too, flipped to the triangle's side for the backs of two-sided surfaces. It falls back to the face normal if the vertex normal is zero.
- Measured: in play on flatgrass the view weapons sit inside the player's own s&box body, which casts the sun's shadow. With the body's renderers set to `ShadowRenderType.Off` the hands were lit (`before_fg_pistol_nobodyshadow_10_68.png`).
- Before (original shader, game view, `before_fg_grenade_10_68` and `35_68`): the hands were black silhouettes with straight polygon outlines.
- After, same views and positions: the hands are lit by the sun with smooth shading, and the forearm's shadow edge is soft (`sheet_gren_zoom.png`).
  - Ambient alone can't explain that. The receiver-offset change is what moved them out of the black.
  - Why the face-normal offset put whole hands into the shadow was not pinned down.
  - The idle animation frame differs a little between the before and after shots.
- The triangle pattern itself, `camera_screenshot` of the player camera at spawn:
  - The weapons agent's `pkg2a\viewbugs\pistol_before_down.png` (same shader as fb1cb43a) shows orange/dark triangles on the hand.
  - My `after_spawncam_pistol_35/55.png` show the hand smooth and ambient-lit (`compare_spawncam_pistol_hand_before_pkg2a_vs_after.png`).
  - Not the identical camera: the spawn position and yaw differ a little. I took no before of my own through `camera_screenshot` there; my game-view befores at spawn are fully black hands (`before_spawn_*`).
- Mesh normals: md5 normals are welded by position (`Geometry.BuildFrames`) and were smooth in `mat_toolsvis 21`. They play no part.
- LWO normals do, on one prop. `exp_barrel.lwo` gets a crease at its texture seam (u 0/1), because `Lwo.cs` splits normals at UV seams. In my flatgrass camera the sun's terminator happened to lie on that seam, which made a hard vertical cut.
  - dhewm3 shots of the same barrel (admin, `game\out\admin_barrel_*.png`) shade it smoothly round.
  - `shipping_crates.lwo` keeps hard 90° corners on shared points (100 points, none duplicated, 60 shared by faces more than 60° apart), so welding by position alone would round them. Its dhewm3 shot (`game\out2\admin_crate_b.png`) shows flat faces.
  - A change was tried (angle-weighted, welded by position) and pulled again: one barrel isn't enough evidence for a rule that changes every LWO prop. Left as an open defect.

**Cost.** Lit opaque pixels:
- Receiver normal: a few ALU ops.
- Ambient, outside a probe volume: one cluster query plus one buffer read per cube in the cluster, and one cube sample per cube that reaches the pixel (usually 1–2).
- Ambient, inside a probe volume: three 3D texture samples instead of the cube walk.
- DDGI's evaluation where DDGI is on.
- Two `pow`s when the ambient is non-zero.
- In Doom 3 maps: the cluster query and a buffer read per mount probe in the cluster, no texture samples, no `pow`.
- Frame time was not measured.

**Verified** (own editor on the worktree's project, hidden desktop, editor restarted after each shader edit):
- Offline `dotnet build IdTech4/Code/idtech4.csproj`: 0 errors, 66 warnings. Editor compile succeeded. `surface.shader: Compiled` with no warning or error lines in `sbox-dev.log`.
- Flatgrass props, `camera_screenshot`, same cameras before/after (Doom 3 exp_barrel and labcoat zombie beside the Sandbox citizen and sphere):
  - in sun: `before/after_fg_sun_cam.png`
  - in the shadow of a wall: `before/after_fg_shade_cam.png`. Before, the Doom 3 props were pure black; after, they are lit comparably to the citizen.
  - inside the light probe volume: `before/after_fg_vol_cam.png`
- View weapons in play, engine `screenshot` command (the game view):
  - at a sunny spot: `before/after_fg_grenade_*` and `before/after_fg_pistol_*`
  - at the player spawn on the roof inside the probe volume: `before/after_spawn_*`
  - Before, the shadowed hands and pistol were pure black; after, they have ambient fill. The shadow edges across the forearms are smooth in both.
- Mars City 1 (editor `camera_screenshot`, eight cameras, each taken twice for a noise floor; run-to-run difference 0 except the fog camera):
  - Before against after: mean |Δ| ≤ 0.2/255 per camera. The view-model play shots outside the weapon and HUD differ by a mean of 0.0 to 0.1. Differences are confined to one-pixel lines along shadow edges at creases, from the receiver-offset change (`diff_mc_*.png`). No ambient was added anywhere.
  - Glass windows (`mc_start_270`, `mc_gui`), the small fog lights (`mc_fog`), the GUI text panels (`mc_gui2`, identical) and a skinned two-layer character (`mc_gui3`) look the same.
- View model in Mars City 1 play mode (`before/after_mc_play_pistol_*`): still lit only by the map's lights, looks the same.

**Not verified:**
- The muzzle flash's light on the view model: the fire shots caught the recoil pose, not the flash, before and after.
- A same-camera `camera_screenshot` before of the spawn view (see above).
- Why the face-normal offset blacked out whole hands.
- A map with DDGI or an AmbientLight component.
- Multiplayer.
- Translucent view-model parts.
- Frame cost.
- alphalabs1.
- The user's live viewport.

**Assumptions:**
- The engine keeps passing `EnvmapProbe.Priority` through to `BinnedEnvMap.Attributes.z` as `10000 + 10000 − clamp(priority, ±10000)` (`LightBinnerFeature.EnvMaps.cs` in sbox-public, matched against the installed `light_binner.slangh`).
- Ambient on Doom 3 surfaces is the diffuse colour times irradiance, added in linear space like the engine's `( diffuse + indirect ) × albedo`. Doom 3 itself has no such term, so nothing in the game decides this.
- No ambient specular.

**Known defects / open:**
- View weapons sit inside the s&box player body and can still receive its sun shadow. Doom 3 has no player body shadow. One shot of Sandbox's crowbar at the same spot looked lit, but that is a thin object reaching past the body, so it settles little. If this is wanted, it belongs in the weapon or player code (e.g. where the view model is placed, or the body's shadow in first person), not in the shader.
- `exp_barrel.lwo`'s UV-seam crease (above).
- The blue square behind the pistol at the spawn is in the before-shots too: it is the muzzle-flash quad the weapons agent hid in `Doom3Weapon.cs`.

**Re-taking the shots** (scratch `shaderfix\`): start the editor with `restart.sh`, which also runs `setup.cs` (the test props and cameras on flatgrass). Then run:
- `flatgrass_shots.sh <prefix>`
- `spawn_shots.sh <prefix>`
- `d3_shots.sh <prefix>`, which opens Mars City 1 through `d3cams.cs` and takes play-mode shots.
- `spawn_cam.sh <prefix>` for the player camera through `camera_screenshot`.
- `python diff.py` for the Mars City 1 numbers. For the probe control, set `prio.txt` and run `probeprio.cs` with Mars City 1 open.
- For a before set: check out fb1cb43a's `surface.shader` and `MapLoader.cs`, wait for `surface.shader: Compiled` and restart.

**How it was reviewed (main session):**
- Read the whole diff. Checked against sbox-public that the priority key is `10000 + (10000 - clamp(priority))` (`LightBinnerFeature.EnvMaps.cs`), that the ambient blend is the one in `lighting.slangh` (lines 773 and 897) and that the engine's `ShadowReceiverNormal` takes the geometric vertex normal.
- Offline build on `idtech4` with the change: 0 errors.
- Looked at the agent's sheets: flatgrass props before/after (sun, shade, probe volume), the grenade hands before/after, the spawn view, the pistol hand against the weapons agent's faceted shot, three Mars City 1 cameras with their difference images (thin lines at shadow edges only).
- The agent's word only: the shader compiling in the editor, the numbers, the probe-priority control, the other Mars City 1 cameras and the play-mode shots there.
- Changed in review: one comment in the shader.

**Open after 2a (the user's reports, 2026-12-06, on a build with cdb86260; nothing done yet):**
- Next package, by the user's choice: particles, before 2b. Before it, a small weapons fix round for the two defects below.
- See-through square still on the plasma gun (always) and on the BFG (while firing); the other weapons are clean. `HideFlashes` only hides surfaces whose every stage has a parm condition, so it misses these. Candidates from the game's files, not confirmed:
  - The GUI screen quads: `textures/common/entityGui` on `viewplasmagun.md5mesh`, and `models/weapons/bfg/bfg_screen` (`guiSurf entity`, no stages) on `viewbfg.md5mesh`. The mount puts no GUI on view models yet (2d).
  - On the BFG, the additive 4-vertex quads `models/weapons/bfg/bfg_flare1` and `bfgblast2`, which have no parm condition.
  - The user says the BFG's is its muzzle flash, not the GUI, which points at `bfg_flare1` / `bfgblast2` there. The plasma gun's is still open.
  - This also means the agent's "no square on any of the 11 weapons" was wrong for these two.
- Third person: the weapon's world model floats in the air some metres ahead of the player instead of sitting in the hand (flatgrass). Its lighting is fine. Whether 2a changed this is unknown; the third-person view was already broken before it.

**After 2a: see-through squares on view models and the floating world model (2026-12-07; an Opus agent; settles the square and third-person items of "Open after 2a" except where listed as not verified):**

The user's two reports (Open after 2a): a square on the plasma gun (always) and on the BFG (while charging/firing) that showed the sky or terrain as if the gun were a window, and the third-person world model floating ahead of the player.

**Defect 1, cause (found, shown by experiment).** Every blended Doom 3 draw was sorted by the engine as opaque.
- The engine (26.12.07-8f92082) takes whether a draw blends from its model's material: native's draw-call flags (`SceneObject.GetDraws`; for a model built at run time they say opaque) or `BackendMaterial.IsTranslucent`, which reads only the features `F_TRANSLUCENT`/`F_ADDITIVE_BLEND` or a `translucent` attribute of the compiled material or of its shader's compiled combos (`Borealis.Backend/BackendResources.cs:1254`, `Attribute()` at 1400). A material made in code has neither: surface.shader's feature is `F_BLEND`, and the `translucent` attribute MaterialBuilder sets goes to the native material, which that path doesn't read.
  - Seen in the editor (`cs\draws.cs`, reflection on the view model's Borealis `MeshObject`): every plasma-gun draw `translucent=False`, `blend lod0 = Opaque`; `cs\gpumat.cs`: pl_can_blue has `F_BLEND=1` in code and native `translucent=1`, yet `IsTranslucent=False` and `Attribute(translucent)=False` (the shader's programs report 0 compiled combos to that lookup).
- Why that cuts a window (read from sbox-public's Borealis source, not traced in the running engine): opaque draws of an overlay (view-model) object go into `Depth Prepass (Overlay)` (`MeshRuns.OverlayPrepass`, `DepthPrepassLayer.cs`, `MeshRenderFeature.Lists.cs:135`), which writes their depth and the overlay stencil before the world; the world's prepass tests that stencil, so the world leaves those pixels out. The sky shows there, and terrain (a custom object, whose prepass apparently doesn't test the stencil: the user's observation, not checked in source) still draws; the blended surface then adds its glow over that. Seen: each blended quad showed sky/terrain where the roof should be (`shots\before_plasmagun_roof_35_180.png`, `before_bfg_roof_charge.png`).
- Which surfaces (hiding sets of them on a fresh view model, `shots\sheet_hideset_plasma.png`, `sheet_hideset_bfg.png`): on the plasma gun the nozzle strips `p1/p1x`, `p2/p2x`, `p3/p3x` (deform tube, coincident pairs: hiding any one left its twin, hiding all six removed the square); on the BFG `bfg_flare1` is the large square and `bfgblast2`/`bfgblast1` the round patch inside it.
- In Doom 3 maps the same draws were already fixed up by `Doom3TranslucentDraws` (on worldspawn), which sets and clears a whole-model override on every renderer with a blended mount material. That gives every draw draw data of its own, whose flags are then read from the material's native `translucent` attribute. Flatgrass has no worldspawn, so view models there never got it. Doing the same by hand on the plasma view model made its blended draws `translucent=True`, `Partial`, and the square went (`shots\cmp_toggle_plasma.png`).
- The pistol-type flashes looked the same before `HideFlashes` for the same reason: their quads went through the overlay prepass. `HideFlashes` worked only because the invisible material alpha-tests everything away in the depth pass too.

**Fix.**
- `Doom3TranslucentDraws.Reclassify( renderer )` (the override set and cleared, now shared); `Doom3Weapon` calls it for its view model and world model once per scene object (`UpdateModelParms`, every frame, cheap after the first). Blended draws then go to the translucent passes (`GameOverlay Translucent` for the view model) and draw as additive glows over the world, as in the game.
- `HideFlashes` is gone. No surface is hidden any more. The muzzle flashes are invisible between shots by their own conditions (`if ( time + parm4 ) * N < 1`), now that the parms are driven.
- Not done: renaming `F_BLEND` to a feature named `F_TRANSLUCENT` (with the static combo following it) would make `BackendMaterial.IsTranslucent` true by itself for every Doom 3 material, everywhere (maps, props spawned on other maps, view models) and make `Doom3TranslucentDraws` unneeded. That's a shared shader change needing an editor restart and a Mars City 1 round; left as an option. Pickup props and other mount models spawned on non-Doom maps still have the opaque-sorting problem (not looked at).

**Shader parms of the weapon models (new, `Doom3Weapon.Parms.cs`).** Each model's materials that read parms get `LiveMaterial`s, rewritten when the parms change. Game facts (base gamex86.dll from game03.pk4, and the dhewm3 trace `ref\parms` with `record entity name:player1_weapon*`, which shows the view model `player1_weapon` and `player1_weapon_worldmodel`):
- Clear (0x100a3460, in GetWeaponDef): parms 0–3 set to 1, 4–7 to 0 (0x100a357f..0x100a35a3). The trace: a weapon switch resets the view model's parms to `[1,1,1,1,0,0,0,0,…]`.
- launchProjectiles (0x100a68c0): parm 5 = idRandom `( (seed·0x10DCD+1) & 0x7FFF ) / 32768 − 0.5`, doubled (−1..1), parm 4 = −time·0.001 (0x100a6a4e..0x100a6a8e), then the same two through idEntity::SetShaderParm (0x10024040) on the world model entity (+0x6D0) (0x100a6ae2..0x100a6b20). The trace: every shot sets 4 and 5 on both models (pistol, plasma gun, BFG, machinegun).
- Nozzle (0x100a1a70, called from PresentWeapon at 0x100a65ea, after its script): only with `nozzleFx` (+0xB78, GetWeaponDef 0x100a451d) set; `t = time − lastAttack + 1`, `fade = nozzleFxFade` (+0xB7C, default "1500", plasma gun 100); parm 5 = `t < fade ? t/fade : 1`, parm 6 = `1 − parm5` (else 0). lastAttack (+0xB80) is set by BeginAttack (0x100a1591) every frame the button is held unless out of ammo, 0 in Clear (0x100a39b0). The trace: plasma gun 0.01/0.99 while firing, ramping to 1/0 over 6 tics after release; 1/0 at rest (the idle strips `p1–p3` are `rgb parm5`, the firing strips `p1x–p3x` `rgb parm6`). The nozzle's glow light (`nozzleGlow*`, light handle +0xB1C) isn't made.
- Script `setShaderParm`/`setColor`: the view model's only. The trace: the BFG's `setColor( 0, 0, 0 )` at raise, the charge ramp `powerLevel` (0.0085 a tic) and the fade after the shot are on the view model; the world model's 0–2 stay 1.
- In the mount: the owner's shot sets the view model's 4 and 5 and broadcasts the diversity; every machine sets its world model's 4 and 5 with its own clock (`BroadcastShotParms`). The materials' time is the scene's (offset 0) and parm 4 is minus the scene time where it's drawn, so `time + parm4` is the time since the shot there. The nozzle runs on the owner's weapon frame (`WeaponScript.AttackTime`, new).

**Defect 2, cause and fix.** The world model was drawn in its md5mesh bind pose: worldpistol's body joint is (11.9, −17.0, 50.5) from its origin, turned a quarter (the mocap scene it was cut from); its `idle` animation's base frame has it at (6.2, 1.7, −0.3) from the origin, which is the attach joint (ATTACHER renamed origin, `-clearorigin`, in the defs' export lines). `CreateWorldModel` never played an animation. Now the world model plays its decl's `idle` animation (or the sequence the model loader named for the same file: worldmodel_plasmagun's, BFG's, machinegun's and flashlight's idle file is registered under "raise", which comes first in their decls). 2a didn't change this: `CreateWorldModel` isn't in fb1cb43a's diff; its last changes were dbd211e8 (HideFlashes) and b298c202.
- Orientation: with the idle pose alone the guns pointed every which way from the hand (chaingun and rocket launcher straight up, shotgun at the floor, plasma gun into the chest: `shots\sheet_after_side.png`), because their origin frames differ (in the idle base frames, origin→muzzle is +X for pistol and machinegun, +Z for plasma gun, chaingun and rocket launcher, −Z for the shotgun). The game turns each by the player's own weapon animations moving its attach joint; in the marine's bind pose (spplayer.md5mesh, `model_sp_marine`) the pistol's, shotgun's, machinegun's, plasma gun's, grenade's, chainsaw's and flashlight's joints are identical, so nothing static in the game says how. `AlignWorldModel` (Doom3Weapon.Parms.cs) turns each model, once its idle pose is posed, by the shortest rotation that puts origin→muzzle (`flash`, else `barrel` joint) on the hand bone's +X, which is where Sandbox's own world models (m4a1, shotgun) point in the same NPC's hand (`shots\sheet_cmp_npc.png`: the Doom 3 machinegun points the same way). Roll about the barrel is whatever that shortest turn gives: an assumption. Models without such a joint or with it under 8 units from the grip (BFG, chainsaw, flashlight, grenade) aren't turned; the BFG is held at the hip, sideways. A first try that turned each by its joint relative to the pistol's in player.md5mesh was dropped (that isn't the player's mesh in game; spplayer's chaingun/BFG joints sit near the model origin).

**Verified (agent, own editor on the hidden desktop, flatgrass `scenes/sandbox.scene`, engine `screenshot`):**
- Offline build: 0 errors, 66 warnings. Editor compile passed.
- Before (`shots\before_*`, sheets `sheet_before_a/b.png`, on the spawn roof so non-terrain geometry is behind the gun): squares on the plasma gun (idle and firing, against the roof) and the BFG (charging, `sheet_before_bfg.png`); no flash at all on the other weapons when firing (hidden by HideFlashes). After (`shots\after_*`, `sheet_after_a/b.png`, `sheet_t1_bfg.png`, `sheet_after_bfg_sky.png`): no square on any of the 11, idle or firing, against roof or sky; the pistol, shotgun, machinegun, chaingun, rocket launcher and plasma gun show their muzzle flash as an additive glow on the firing frame and none at rest; the plasma gun's blue nozzle glow at rest; the BFG's green swirl over the roof while charging and its flare on release. Fists, flashlight, chainsaw and grenade have no flash surfaces; their shots look as before.
- Parms sampled each weapon frame in the editor (`cs\parms_sample.cs`): plasma gun parm 5/6 0.01/0.99 while firing, 0.51/0.49 50 ms after release, 1/0 from 100 ms; parm 4 = −time at each shot every 133 ms; the world model's 4 and 5 set at the same frames with its own random 5. BFG: 0, 0.025, 0.05 … 0.5 over the 1 s charge (0.025 per 50 ms, the game's 0.0085 a tic), then 0.932 … fading 0.1 per 50 ms after the shot, parm 4/5 on both models at the shot: the same as the dhewm3 trace.
- Weapon traces against dhewm3 after the change (pkg2a's `compare.sh`, flatgrass, editor): pistol, plasma gun, BFG: no differences.
- Mars City 1 in play after the change (`cs\mc_check.cs`): 314 renderers with blended materials, 583 blended draws, all 583 sorted translucent by the renderer (Doom3TranslucentDraws still does its job after the refactor).
- dhewm3 reference pictures (alphalabs1, `ref\look3`, `ref\sheet_dhewm3_look3.png`): plasma gun's blue nozzle glow at rest and the blast at its muzzle when firing, the BFG's green swirl growing while it charges, the pistol's flash only on the shot frames: the mount after the fix shows the same kinds of glow.
- Third person, final build (`shots\sheet_final_third.png`: a camera beside the player through `camera_screenshot`, and the game view): pistol, shotgun, plasma gun, chaingun, rocket launcher in the right hand pointing forward, BFG at the hand turned sideways; the float is gone (before: `sheet_before_third.png`).
- Another body holding them, as the closest stand-in for another player (not a proxy): Sandbox's `combat_npc_friendly` armed through `ArmWith`, `PrimaryAttack` from `run_csharp`, engine screenshots (`shots\sheet_final_npc.png`, `cs\npc_world.cs`): all ten in the hand; the world model's flash draws are `translucent=True` with live materials; flashes show on the firing frame (pistol, shotgun, machinegun, chaingun, plasma gun, rocket launcher) and not at rest; no window cut.
- LiveMaterial lifetime (`cs\live_count.cs`): 5 s of plasma fire made no new live material (updated in place); 10 weapon swaps made 70 (10 per plasma take-out, 4 per pistol) and the retired list was empty afterwards (the old ones' textures freed).

**Not verified:**
- Multiplayer: not run. Clients and the mounttestingmap host load the package from `<engine>/mounts`, which this round wasn't allowed to rebuild, so they can't run this code.
- Whether blended view-model draws are drawn twice (the engine puts an overlay object's translucent draws in both the world's `Translucent` list and `OverlayTranslucent`, `MeshRenderFeature.Lists.cs:137-138`): brightness against the game not measured.
- Lit translucent surfaces (pl_can_blue/green: `translucent` with diffuse/specular stages) are drawn unlit (surface.shader skips the light loop for blended materials); the game adds their light interactions. Not changed.
- Mars City 1 pictures before/after: not taken; only `Doom3TranslucentDraws` was refactored (same behaviour, checked by the draw count above), no shader or material code changed.
- The world model's flashes on proxies: `BroadcastShotParms` is there; only an NPC's (host-local) world model was seen.
- World models of the fists (none) and grenade throw, and the world model's animations other than idle (the game plays fire/reload on it; still not done).

**Known defects / open:**
- World models' roll about the barrel, and the BFG/chainsaw/flashlight/grenade not turned (above); the holder's hold poses are Sandbox's, not Doom 3's.
- The nozzle glow light, the BFG's GUI (2d).

**How it was reviewed (main session):**
- Read the whole diff, `Doom3Weapon.Parms.cs` in full. `LaunchProjectiles` runs on the weapon's owner, so the view model's parms are set where the view model is, and the world model's by broadcast.
- Offline build: 0 errors, 66 warnings.
- Looked at the agent's sheets: all 11 weapons after (idle and firing, against the roof and the sky; the BFG's firing-at-sky tile is missing from the sheet, its own three-frame sheet stands in), and third person after for six weapons.
- The agent's word only: the cause as measured in the editor (draw flags, the override toggle), the gamex86.dll addresses and the dhewm3 parm trace, the weapon traces, the NPC test, the Mars City 1 count.
- Open after review: multiplayer not tested at all; the world model is turned to the hand 0.25 s after it is made, so it may show wrongly turned for that moment (not looked at); mount models other than weapons on s&box maps keep the opaque-sorted blended draws (only Doom 3 maps and weapons are reclassified), for which naming the shader's feature `F_TRANSLUCENT` is the untried fix at the source.

**After 2a: multiplayer round for 74ac6f7a, and the world model posed from its first frame (2026-12-07; a second Opus agent, taking over from one cut off mid-way):**

Shots: scratch `weaponfix2\shots\`. Scripts: `weaponfix2\cs\` (`fire2.cs` any machine: switch, face, hold attack, screenshot at a time; `observe.cs` the other player's weapon as this machine has it, screenshot at rest or on the frame its shot broadcast lands; `late.cs`; `align_sample.cs`; `create_shot.cs`; `mp_give.cs`), `mp_round.sh <host> <client> <weapon> [hold ms]`, `play.sh`, `cshot.sh`, `gshot.sh`, `sheet.py`.

**Changes**
- Kept and finished the previous agent's uncommitted edit: `AlignWorldModel` (turned the world model 0.25 s after it was made, from the renderer's bones) is replaced by `HandTurn( weapon )` (`Doom3Weapon.Parms.cs`), which works out the same shortest turn from frame 0 of the world model's `idle` md5anim (read once per mount and file, cached in a static dictionary) and is put in `CreateWorldModel`'s local transform, so the model is turned from the frame it's made. One fix to it: the muzzle direction is now taken in the model's space (`pose[muzzle] − pose[origin]`), as `AlignWorldModel` measured it from the world model's object, rather than in the origin joint's frame (`pose[0].PointToLocal`), which differs if the idle's origin joint is rotated.
- New: `CreateWorldModel` calls `renderer.SceneModel.Update( 0 )` right after setting the idle sequence. Without it the bones were still in the md5mesh bind pose at the first sample after creation (bounds centre 27.7 units from the hand for the pistol, 29.6 for the plasma gun, against 7.0 / 10.6 one frame later; `align_sample.txt`); a switch frame also hitches 90–320 ms, so a bind-pose frame there would be on screen for that long. With it: posed at the first sample for all seven (`align_sample_after.txt`). `SceneModel.Update( float )` is public (sbox-public `SceneModel.Update.cs`); `SkinnedModelRenderer.UpdateObject` only does `UpdateTransform` (no animation evaluation) when a model is set.
- Files are LF in the index and on disk (`git ls-files --eol`: i/lf w/lf), not CRLF; left as LF.
- `dotnet build IdTech4/Code/idtech4.csproj`: 0 errors, 66 warnings. Package rebuilt into `<engine>/mounts/IdTech4` (11:44) with these changes; the editor's loaded mount was checked to have `HandTurn` and no `AlignWorldModel`.

**Verified (seen by me)**
- Single player after the changes (IdTech4 editor, flatgrass roof, engine `screenshot`; `sheet_sp.png`): no square on the plasma gun (idle, firing) or the BFG (idle, charging) against the roof; pistol and machine gun flash on firing, none at rest; plasma nozzle glow; BFG green charge glow.
- Hand alignment, numbers (`align_sample_after.txt`): for pistol, shotgun, machinegun, chaingun, plasma gun, rocket launcher the origin→muzzle direction lies on the hand bone's +X (WorldModelAngles is 0) to 0.0°, from the first frame; BFG has no flash/barrel joint and isn't turned (as documented).
- Multiplayer: host = mounttestingmap editor on `scenes/sandbox.scene` (flatgrass; not main.scene), one client (`sbox.exe -joinlocal … +instanceid 2 -mcp`), later a late joiner (`+instanceid 3`), all on the hidden desktop; host gives through `mp_give.cs`. Players 80 units apart on the roof, facing each other, pitch 18 so the roof is behind the guns.
  1. Each machine sees the other's weapon in the right hand (`parent=hold_R`), muzzle along the hand's +X (measured on each observer), for pistol, shotgun, plasma gun, rocket launcher, BFG, each after a switch from the previous weapon (`sheet_mp_<weapon>.png`, top rows). The pistol points at the viewer; the side view `mp_late_sees_both.png` shows the rocket launcher and plasma gun along their holders' facing. At rest, seen face-on, the rifles hang in a lowered hold and the BFG sits sideways at the hip (not turned, as documented); that the lowered look is just Sandbox's rest hold is inferred, not compared against a Sandbox weapon on a player.
  2. The other player's world-model flash, screenshot triggered on the observer by parm 4 changing (the broadcast landing; `shot seen=True` for every weapon both ways). Per tile: pistol, flash visible both ways; shotgun and rocket launcher, flash visible as the host sees the client, muzzle out of frame in the client's shots; plasma gun, glow at the muzzle both ways, faint; BFG, nothing visible either way. Nothing at rest in any rest tile. Draws: flash materials `translucent=True`, gun body `False`, for the pistol on host and client and for the rocket launcher and plasma gun on the late joiner (other weapons' draw lists weren't kept). No see-through window on either machine in first person, view models included (plasma, BFG against roof). Third person on both (`sheet_mp_third.png`): no window, but the own gun is mostly hidden behind the body from that camera, so this is weak evidence for the own world model.
  3. On the client, its own view model (`sheet_mp_client_own.png`): plasma nozzle glow at rest, plasma muzzle blast firing, BFG charge glow, pistol and machine gun flashes on firing, nothing on the idle pistol.
  4. Late joiner (`mp_late_sees_both.png`): sees the host's rocket launcher and the client's plasma gun in their right hands, pointing along their facing; their flash draws translucent there too.
  6. Proxies never have a view model: `viewModelHere=False`, `anyProxyViewModels=0` on host, client and late joiner for every weapon. The floating gun with arms in the previous agent's side-camera sheet is the local player's view model: reproduced with my own side camera (`before_side_plasmagun_f1.png`, gun with arms floating in front of the head). It's tagged `firstperson`/`viewmodel` (`Doom3Weapon.CreateViewModel`) and the engine's comment on `BaseCombatWeapon.WeaponModel` (sbox-public) says the view model "still exists in third person, it's just not drawn" (the player camera excludes `firstperson`). In the third-person game views (`before_create_plasmagun_f1/f5.png`) it isn't seen.

**Inferred / not verified**
- Item 5: that the bind pose was actually drawn on screen before the fix wasn't seen in a picture: the engine screenshot requested on the creation frame shows neither the gun nor the new HUD ammo (`before_side_plasmagun_f0.png`), so it captures a frame before; the defect is inferred from the bone/bounds numbers and the engine code, and the fix shown by the numbers.
- The 0.25 s misturn itself is gone by construction (the turn is in the transform from creation); not looked at in pictures frame by frame.
- Machinegun/chaingun not run in multiplayer (pistol, shotgun, plasma gun, rocket launcher, BFG were). The BFG world model's charge glow isn't driven on other machines (the game drives the script parms on the view model only).
- Late joiner seeing a shot's flash: not run. A Doom 3 map in multiplayer: not run.
- The creation-frame pose was sampled on the owner only, not on a proxy or a late joiner (their world models are made by the same `CreateWorldModel`). The NPC-held path wasn't re-run after `SceneModel.Update( 0 )`. The BFG's release flare wasn't re-shot.
- The two players killed each other once each: my own third-person test shots aimed straight at the other player (and the first pistol round's shots hit before `fire2.cs` held the aim for 0.3 s before attacking). After respawn and re-give the weapons came back with world models in hand. Not a defect.

**Known defects / open (unchanged)**
- Rest pose: rifles held in Sandbox's lowered hold, BFG sideways; roll about the barrel is the shortest turn's.
- `HandTurn` and `IdleSequence` both look up the decl's `idle`; a world model whose idle file is missing gets no turn (identity), not retried.

**How it was reviewed (main session):** read the diff (`HandTurn`, the `SceneModel.Update( 0 )` call), built offline (0 errors, 66 warnings), and looked at the pistol sheet (host and client each see the other's pistol in the hand, flash on firing, none at rest) and the late joiner's shot. Everything else here is the agent's word. Still open from the first round: mount models other than weapons on s&box maps keep opaque-sorted blended draws (the `F_TRANSLUCENT` idea, deferred by the user); a possible double draw of translucent view-model surfaces. Idea from the user for third-person holds (not planned yet, a feasibility study is running): Doom 3's own player weapon animations retargeted bone to bone onto the s&box body, played through the player graph's `hold_pose` external graph slot.

**Package P1 (planned): particles (2026-12-07; an Opus agent started on it):**

No Doom 3 particle is drawn anywhere today; an earlier attempt (2026-12-03) was never committed and is gone. The user noticed nothing shows when firing.

- **Order of work, each a clean stopping point:**
  1. The system: `particle` decls from `particles/*.prt` parsed (all 31 files, every stage key; unknown keys reported, not skipped silently), and a component that draws one as the game does, proven on two or three static emitters against dhewm3 shots.
  2. Weapon effects: muzzle smoke, projectile trails that follow the projectile and end with it, and what a projectile shows where it detonates or hits (the game's choice by surface, not one fixed effect).
  3. The maps' emitters: `func_emitter` (72 in Mars City 1, 49 in Alpha Labs 1 by a rough count) and other entities whose model is a `.prt`, with how the game switches them on and off.
- **Rough survey of the game's files (a grep, not a spec; the agent's harness replaces it):** stages use `distribution` rect/sphere/cylinder, `direction` cone/outward, `orientation` view/aimed/x/y/z, `customPath` flies/helix, `animationFrames` in a few; defs name effects by keys such as `smoke_muzzle`, `smoke_fly`, `smoke_trail`, `model_detonate`, `model_smokespark`, `model_ricochet`, `smoke_wound_*`, `smoke_bounce`, `smoke_strike`.
- **Facts found earlier in Doom3.exe (disassembly; the code that used them was lost, so re-check cheaply):** the stage parser is `FUN_0043bc90`, the motion `FUN_0043a330`: origin and axes taken at spawn, t = age/life, displacement = dir × ((min + (max − min) × 0.5 × t) × t) × life, gravity subtracts gravity × age² in world z; the random sequence is seed × 0x10dcd + 1 with r = (seed & 0x7fff) / 32768; orientation tokens view = 0, aimed = 1, x = 2, y = 3, z = 4.
- **To settle from the exe or dhewm3, not to guess:** the cone angle's unit, how particles in a cycle are spread in time, the fade, size and spin curves, `bunching`, `deadTime`, `timeOffset`, `entityColor`, the animation frames, and whether live particles finish or vanish when an emitter is switched off.
- **Traps the package must show it avoided:**
  - Every particle draw blends, and the engine sorts the mount's code-made materials as opaque (today's root cause of the see-through squares). The draws must be shown sorted translucent on flatgrass (no worldspawn) and on a Doom 3 map.
  - Muzzle smoke against the view model, which is drawn in the overlay pass: where the smoke is drawn has to be decided and shown in game-view shots against ground and sky (the engine's `screenshot`; `camera_screenshot` missed this kind of defect twice).
  - Cost: frame time in Mars City 1 before and after, and emitters that aren't visible not being built.
- **Multiplayer (landing condition):** every machine builds emitters itself; their on/off state follows the host by entity number, and a late joiner sees an emitter a script already switched; weapon effects go by broadcast.
- **Draw path (user, 2026-12-07):** ideally s&box's native particle system. The agent evaluates it first, feature by feature against what Doom 3's particles need, uses it wherever it reproduces the game's look, and reports what can't be done natively; if it is unsuitable overall it stops and reports before building an alternative.
- **Left for later:** `fx` decls (P2), monster effects (Phase 5), brass.

**Package P1: particles, state after two rounds (2026-12-07; committed, NOT finished; two Opus agents, reviewed by the main session):**

Where it stands:
- In and working: the particle system (one evaluator from Doom3.exe, drawn by the engine's own particles where they can, the mount's quads elsewhere), weapon muzzle smoke, projectile trails, detonation effects by surface, wound smoke, map emitters with switching, func_explosion hidden until triggered. Multiplayer was run (host, client, late joiner, Alpha Labs 1).
- Open, blocking "done":
  1. **Added particles' brightness doesn't match the game and no single setting can.** The game adds in gamma space; the engine blends linear. Exponent 1.5 (tuned on one vent) leaves the exhaust and hall smoke too dim and the plasma trail too bright. An exact match needs gamma-space adding (for example an offscreen accumulation pass), which takes added stages off the native particle path. **Decided by the user (2026-12-07): keep the native path and accept the approximate brightness.** The exponent stays 1.5; don't retune it per effect, and this no longer blocks P1.
  2. **Plasma gun haze**: smaller than in round 1, still about 1.5 to 2 times dhewm3's frame change. Causes found: the trail's first particle is nearer the eye than in the game (the mount launches nearer; not pinned down), and item 1.
  3. **Plasma blast** (`plasmaimpact`) is drawn now but barely visible against dhewm3's bright ball; the rocket's dark smoke column can't be told apart. Alpha Labs 1 is lit brighter in the mount than in dhewm3 at the same spot, which hides both; that's a lighting difference, not particles, and unexplained.
  4. Muzzle smoke against a bright background: no usable comparison yet.
  5. See-through check on clients not done properly (one unexplained straight edge in a close-up of a fire).
  6. Not run or seen: rocket trail and detonation on the other machine (particle counts only), muzzle smoke on the other machine (counts only), hand grenade / fists / chainsaw / flashlight sheets, the plasma gun and BFG see-through re-shoot, ricochet surfaces, that non-particle surfaces are unchanged by the shader's new attribute (same expression when unset; no valid pixel pair).

How it was reviewed (main session): read all the code of both rounds; built it (0 errors, 66 warnings, both times); looked at `sheet_al_cmp`, `sheet_exp`, `sheet_ref1`, `sheet_weapons_a` (round 1) and `haze_before_after`, `mc_cmp`, `mp_emit`, `mp1_client_sees_host_pistol_60`, `mp5_host_sees_wound_100` (round 2). Round 1's report said five Mars City cameras matched dhewm3; its own sheet showed only the exhaust did, which is what round 2 was sent back for. Everything else below is the agents' word: the disassembly addresses, the emitter traces, the multiplayer numbers, the cost figures.

Side findings, not particles: rocket splash throws the player 118 units back and 80 up against dhewm3's 38 and 0; players now count as flesh (impact and melee sounds on players changed with it); quad-drawn particles are missing from reflection-probe captures.

The two agents' sections follow as written (round 2 supersedes round 1 where they differ).

**Package P1: particles (2026-12-07; an Opus agent; step 1 done, step 2 done in part, step 3 drawn but its logic untested, multiplayer not run)**

Scratch: `particles\` (harness `harness\`, editor scripts `cs\`, shell helpers `*.sh`, sheets `shots\`, dhewm3 references `ref\` and `wref\`, survey `survey.txt`, disassembly slices `parse.asm`, `prt_rest.asm`, `model.asm`, `prtmodel.asm`, `smoke.asm`, `explode.asm`).

**Design (user's preference, 2026-12-07: the engine's own particles wherever they reproduce the game)**
- One evaluator, two drawers. `Formats/ParticleSim.cs` (engine-free) is the game's per-particle maths: a particle is a pure function of its stage, its age fraction and a random seed. Both drawers take its output.
- Native drawer (`Doom3ParticleDraw`, engine `ParticleEffect` + `ParticleSpriteRenderer`): the mount emits one engine particle per game particle and writes its position, size, roll and colour every frame; the effect moves nothing (velocity 0, all Apply* off, life 1e9). Used for stages that face the camera, without animation frames, whose material is one plain unlit stage added (`gl_one, gl_one`) or alpha-blended, no texture matrix, no program, no alpha test, constant colours. That is most stages (the survey: ~640 + ~240 added, ~230 blended of 1,330).
- Quad drawer (`Doom3ParticleMesh`, a `SceneCustomObject` with `Flags.IsTranslucent`, `Graphics.Draw` of the mount's material through `surface.shader`, quads built per view in `RenderSceneObject` from the camera drawing): everything the sprites can't do. Native gaps, each verified in sbox-public source:
  - blends: `sprite_ps` has only `SRC_ALPHA,ONE` and `SRC_ALPHA,INV_SRC_ALPHA`; `gl_zero, gl_one_minus_src_color` (21 stages, incl. the pistol's `muzzleSmokePuff`), filter, `gl_dst_alpha` stages go to quads (the mount's multiply path is exact in linear space for them).
  - aimed (244 stages): the exe draws trails+1 pieces along the past path (0x43cb4a); `VelocityStretch` is one quad with `scaleX = min(scaleX, scaleY)`.
  - x/y/z orientations (155), animation frames (9; per-renderer sprite animation, sheets possible but not tried), texture matrices (scroll/rotate, ~40), multi-stage, heat haze (`_currentRender` programs, 46), lit materials (~55), deform sprite.
- `Doom3Particles` (component): a `.prt` model as idRenderModelPrt draws it, from the view time and parms 4 (time offset), 5 (diversity), 8 (stop time), 0-3 (entityColor). Map entities read `Doom3ShaderParms` (synced by entity number) or their spawn parms.
- `Doom3ParticleSystem` (GameObjectSystem, `FinishUpdate` -5, before the engine's particle step at 0 and sprite gather at 1): updates every `Doom3Particles` (frustum + 8192-unit cull; decl/box read on the first frame, draws made only when first in view, native holders disabled while empty), and owns the game's smoke systems (`ParticleSmoke` per decl, gamex86 idSmokeParticles).
- Batching: sprite renderers with the same flags/tags/layer share one engine batch object, kept for good once made (`SceneSpriteSystem`); a tag per stage material and 1024-unit cell keeps batches local and bounded (a tag per draw leaked one batch per detonation).

**Game facts (Doom3.exe unless noted; addresses are the functions or instructions)**
- Stage parser 0x43bc90, field offsets in `ParticleDecl.cs`; defaults 0x43a180 (count 100, time 1.5, speed 150, size 4, distribution rect 8 8 8, cone 90, fadeIn 0.1, fadeOut 0.25, gravity 1, randomDistribution 1, cycles 0). Parm parser 0x4397d0: number [`to` number], else a table name. Line parms 0x439700. Unknown keys print "unknown token" and parsing goes on. Top level: `depthHack`, `{`.
- Path tokens: standard 0, helix 1, flies 2, spherical 3; ParticleOrigin's jump table 0x43b3a4 has a 4th case (drip) that no token selects.
- ParticleOrigin 0x43a330: rect `crandom*parm` (or parm if not random); sphere by rejection in the unit ball, cylinder `sin/cos(crandom*2pi)`, both with a shell for parm 3 (`(1-p)*len + p^2` below p); + offset; cone: `angle1 = crandom * parm0 * pi/180` (0x2b20cd8 = pi*0.0055555557, 0x748390: **degrees**), `angle2 = crandom*pi`, dir `(sin1 cos2, sin1 sin2, cos1)`; outward: normalized origin, z += parm0; distance = `((to-from)*frac*0.5 + from)*frac * time` (speed is a ramp over the life, **not random**); helix/flies/orbit as in the code; then into the emitter axes; gravity `-g*age^2` (no half) along entity -z, or world -z with `gravity world`.
- ParticleColors 0x43b480: fade = frac/fadeIn below fadeIn, × (1-frac)/fadeOut, × ((count-index)/count)/fadeIndex below fadeIndex; colour = base*fade + fadeColor*(1-fade); bytes by `fistp`. A particle with all-zero colour isn't drawn (0x43d7a7).
- ParticleTexCoords 0x43b3c0: frame = age*rate (or frames*frac), not wrapped; two quads crossfaded by the fraction.
- ParticleVerts 0x43cab0: size and aspect are linear in frac (**not random**); angle = `angle` or random*360, plus/minus `rotation` integrated × time for odd/even index; view orientation `left = L c + U s`, `up = U c - L s`; corners O-left+up (s 0), O+left+up, O-left-up, O+left-up: **s runs from the view's right to its left**. x/y/z formulas in the code. Aimed 0x43cb4a: trails+1 pieces, trailTime 0.5 if 0.
- Model instantiation 0x4a7ae0: stageAge = time + parm4*1000 - timeOffset*1000; cycle seeds `((cycle&31)<<10) ^ (int)(parm5*32767)`; bunchOffset = index*time*bunching*1000/count; skip cycle >= cycles; skip particles let go at or after parm8 (those already let go finish their life); frac in 0..1.
- `depthHack` (0x4c8bc6): `modelDepthHack = depthHack*(1-z)`; with the infinite far plane that draws a model ≈ depthHack units nearer (factor d/(d+depthHack)). Done by moving particles toward the camera and shrinking them by that factor.
- gamex86.dll smoke system EmitSmoke 0x10095720: seeds `diversity*65535`, lets particle i go at `start + i*cycleMsec*bunching/count` with the origin/axes of that moment; drawn until frac >= 1 (0x10095b80).
- Weapon smoke (gamex86): `smoke_muzzle`, `continuousSmoke` (GetWeaponDef 0x100a3dee..0x100a3e8a); started at the end of launchProjectiles (0x100a74c1); PresentWeapon (0x100a65f7) emits at the barrel joint (view model for the local view) with a new random diversity each frame, and on done clears or (continuous) restarts. `smoke_strike` at 0x100a66c5 (not done).
- Projectiles (gamex86): Launch starts `smoke_fly` (0x1008a46d); Think (0x1008a5ab) emits unless hidden, axes = (-velocity).ToMat3, restarts when done (0x1008a700); Explode clears it (0x1008ac7c). Explode's effect (0x1008fb9e): `model_detonate`, else by material surface type: none/metal/stone `model_smokespark`, ricochet `model_ricochet`, else `model_smoke`; it becomes the projectile's model with colour 1, parm4 = -time, parm5 = crandom; origin endpos + 2*normal; axis `detonation_axis.ToMat3()` if given else unchanged; removed after max(`remove_time` (1500), 3000) ms. (The `smoke_fly` handler at 0x10089600 that never restarts is another class, apparently debris: `debris_*` defs.)
- func_emitter (idFuncEmitter, gamex86): Spawn 0x10053160: `start_off` → parm8 = 0.001; Activate 0x100531c0: on and not `cycleTrigger` → parm8 = time*0.001 (particles finish); else parm8 = 0, parm4 = -time*0.001. NetworkSync 0x10053250: hidden flag, parm8, parm4. Map entities spawn with parms 4-11 from `shaderParmN`, default 0 (0x10020a30).

**Survey (harness, all 31 .prt files):** 611 decls, 1,330 stages; 4 decl errors, none in .prt; unknown keys: 2 (`bfg_wallmark`: `depthHack` and `10` inside a stage). Key counts, feature counts and the material combinations: `survey.txt`. 123 distinct materials, 3 missing (`textures/particles/drop`, `duffybolt2`, `drip_d`). Map entities with a `.prt` model over maps/game: func_emitter 1,088, func_explosion 62, func_fx 19, func_static 12, func_splat 10; `smoke` key 5 (func_smoke). Def keys naming particles (filtered to keys the dll reads): `smoke_wound_*`, `smokeParticleSystem*`, `smoke_burnParticleSystem`, `model_detonate` 17, `smoke_fly` 15, `smoke_trail` 9, `smoke_muzzle` 7, `model_smokespark` 4, `model_ricochet` 4, `model_burn` 3, `model_explode` 2, `smoke_strike`, `smoke_bounce`, `smoke_kill`, `model_death`, `model_dissolve`; the table's `editor_copy`, `bone_*`, `sound_bone`, `drop*Joint`, `ik_foot*` rows are name collisions.

**Verified (seen by the agent)**
- Offline build: 0 errors, 66 warnings (baseline 66).
- Native vs quads on the same particles at a fixed time (calibration, `shots\cal_crops*.png`, `sheet_cal10.png`): after mirroring the native textures left-right, angles 45° and 135°, aspect 3: mean RGB difference 2-4 of 255, equal means. Size = 2 × the game's size.
- Mars City 1 against dhewm3 at five cameras (`ref\probe\`, `shots\sheet_ref1.png`, `sheet_exp.png`, `sheet_gamma.png`): cameras line up; exhaust vent and hall smoke in the same places with matching shape. Additive brightness: the shader's transfer (power 2.2) all but hid them; 1.5 matched dhewm3's exhaust (chosen, empirical).
- Weapons in Alpha Labs 1 against `doom3-weapon-capture` frames at the same spot (`shots\sheet_al_cmp.png`): muzzle flashes, shotgun smoke cloud, bullet impact puffs, rocket fire all present where the game has them.
- Muzzle smoke drawn in the world layer at the view model's barrel joint: starts at the barrel on screen, gun covers it (`shots\w_pistol_smoke_zoom.png`, `sheet_weapons_a.png` sky and ground tiles).
- Draw classes (`cs\translucency.cs`): flatgrass 35/35 then 4/4 sprite batches translucent, quad objects translucent, none opaque; Mars City 1 8/8 batches, 5/5 quad objects translucent. No window cut seen in any sky/ground shot.
- Weapon traces after the change (pkg2a `compare.sh`, flatgrass): pistol, plasma gun, rocket launcher: no differences.
- CPU (Mars City 1, five cameras, `cs\perf.cs`): the mount's update 0.07-0.32 ms (smoothed), engine particle step 0.01-0.03 ms, 15-131 engine particles alive; with particles off 0.03-0.06 ms and 0. Frame time is capped at 90 fps in the editor (11.11 ms both ways), so frame time itself showed no difference; GPU cost not measured.

**Not verified / known defects**
- Multiplayer: not run (no package build, no host/client/late joiner). Weapon smoke start rides `BroadcastShotParms`; detonations and wounds are broadcast RPCs (`BroadcastExplode` gained arguments, `BroadcastDetonation`, `BroadcastWound`, static, string/vector/rotation/float args); map emitters follow `Doom3ShaderParms` by entity number. All untested on clients.
- Plasma gun: a cyan haze fills the screen for ~1 s after shots; dhewm3's frame changes by +2-3 levels, the mount's by +56-67 (`al_plasmagun_after`). Cause not found (trail particles near the camera, size up to 57 units; not the transfer alone).
- Quad-drawn added stages still use the shader's 2.2 transfer: dimmer than native ones in the same effect.
- Map emitter logic: drawing on Mars City 1 seen; activation, `start_off`, `cycleTrigger` and scripted parms not exercised. func_explosion (idExplodable), func_splat decals, func_smoke (`smoke` key), func_fx (P2) not done.
- Ricochet surfaces get `model_smokespark` (the mount's surfaces fold ricochet into metal). `smoke_wound_flesh` only for hits on bleeding targets; other `smoke_wound_*`, `smoke_bounce`, `smoke_strike`, `model_burn` etc. not done.
- `detonation_axis` taken as `Rotation.LookAt` (the other two axes are an assumption).
- dhewm3's frozen shot time unknown, so no particle-for-particle match was made.
- Handgrenade, fists, chainsaw, flashlight sheets incomplete (the player died/was thrown during the run; 45 of 55 tiles).
- Test hooks left in: `Doom3ParticleDraw.DebugWay/DebugHide/GammaAdd/AddExponent`, `Doom3Particles.FixedTimeMs`, `Doom3ParticleSystem.Disabled/UpdateMs`.
- `Doom3ParticleDraw.cs` was once edited by a PowerShell string replace (against the task's rule); its current content was then edited with Edit only.

**Re-running**
- Survey: `dotnet harness\out\harness.dll survey survey.txt` (build `harness.csproj`).
- Editor: `play.sh <pid>` (flatgrass), `playmap.sh <pid> <map>`, `cs.sh <pid> <script.cs>`; `abshot.sh` (native vs quads), `calshot.sh` (orientation), `camshot.sh` (dhewm3 cameras), `fire.sh` (weapons, `cs\fire2.cs`), `cs\perf.cs`, `cs\translucency.cs`, `cs\near.cs`, `cs\smokeprobe.cs`.
- dhewm3: `ref\probe.txt` with run_shots.ps1; `wref\weapons.trace.txt` with run_trace.ps1 (Alpha Labs 1).

**Package P1: particles, round 2 (2026-12-07, a second Opus agent after the review; not committed)**

Scratch: `particles\round2\` (editor scripts `cs\`, multiplayer scripts `mp\`, shell helpers `*.sh`, harness `harness2\` (`dump`, `bounds`, `maxstages`, `paths`), dhewm3 captures `d3plasma\` (plasma 1 and 3 shots, Alpha Labs 1), `d3test\` (plasma on the empty test map), `d3w\` (pistol, shotgun, rocket, Alpha Labs 1), `d3ref\` (delta2a func_fx shots), `d3emit\` (entity traces: emitters, func_explosion, func_fx, the plasma bolt), sheets and shots `shots\` and the folder itself, extracted game text `x\`).

**Changes**
- `ParticleSmoke.Emit` is EmitSmoke as the dll does it (0x10095720): nothing kept per (stage, start) (two emitters of a decl started in the same millisecond shared it before); per stage the particles from `floor(prevDelta / final * count) + 1` (at least 0) to `floor(delta / final * count)` (at most count - 1), final = cycleMsec * bunching. The dll takes prevDelta as delta - 16 (one tic, 0x10095835); the mount uses the time of this system's last call, kept by the caller (`ref previousMs`; a new system starts at start - 16). `final == 0` lets everything go only at the start (0x100957e1: only when time == start; the old code let `Count` go every frame once the caller restarted it). A restart at the current time (projectile 0x1008a700, continuous weapon smoke 0x100a66ae) doesn't let go particle 0, as in the game. Skipped stages (cycleMsec 0, time <= 0) don't count toward "more". The weapon moves `previousMs` on in frames it lets nothing go.
- Projectile trails: the game's Think moves the projectile before it lets go, already on the launch tic (dhewm3 entity trace: the bolt is 11.0 units past its launch record on that tic), so particle 0 starts one tic of flight out; the mount adds a tic of velocity when the first frame comes before the first move. Its effect wasn't confirmed (see open items).
- Wounds: `Doom3ParticleSystem.AddWound` keeps the system and lets it go every frame on what was hit until done, diversity crandom (UpdateDamageEffects 0x1001ff90, gated by g_bloodEffects 0x1001ffc6, diversity 0x100201c8..0x100201e6; AddDamageEffect 0x10023523 stores smoke_wound_%s (0x101B2660), joint, local origin and normal, time). `BroadcastWound` carries the hit object; where a machine doesn't know it, the smoke stays where it was made. Follows the hit object, not a joint.
- Players are flesh: their capsule's surface is the engine's "default", which `Doom3Surfaces.TypeOf` took to be stone, and `Bleeds` ruled players out for their controller's rigidbody. Both fixed (impact and melee hit sounds on players change too, as in the game).
- `plasmaimpact` (the plasma gun's `model_detonate`) is declared in `def/weapon_plasmagun.def`; the mount read particles only from `particles/*.prt`. Particles in def files are read now (after those of particles/). `materials/shaderDemo.mtr`'s `heatHazeWithMaskAndVertex` still isn't.
- Both drawers add with one exponent: the quads' shader takes `Doom3AddExponent` (default 2.2), set per draw by particle quads whose material only adds, to `Doom3ParticleDraw.AddExponent` (still 1.5), and set back after the draw.
- idStaticEntity::Spawn (0x10052d4a..0x10052d87; func_static, func_emitter, func_splat run it): a model name containing ".prt" (case-sensitive) sets parm 4 to `(rand & 0x7fff) % 32767` seconds, over any shaderParm4 (dhewm3 traced 22169, 19430, 14422 on alphalabs1's emitters, 15899 on caverns1's; func_fx and func_explosion 0). The mount gives a fixed function of the entity number (the game's generator stepped twice), equal on every machine; the game's values aren't reproduced.
- func_explosion (idExplodable): hidden at spawn (Spawn 0x1004fe00 tail-calls vtable slot 0x48, read as Hide; the dhewm3 trace confirms `hidden` true at load), activation (0x10051530) sets parms 0-3 to 1, parm 4 to -time, parm 5 to 0, shows it, and the mount hides it 2 s later where the game removes it (trace: removed at +2.0 s). Before, all 62 played their explosion at map load. Damage, snd_explode and targets aren't done.
- func_splat: start_off applies (idFuncSplat's type info 0x101a2500 names idFuncEmitter as superclass; its own Spawn 0x100f3a90 is a `ret`); its Activate (0x10053460) is the emitter's followed by splat decals after splatDelay and snd_spurt (not done).
- func_fx keeps drawing its .prt model from load: dhewm3's trace has func_fx_48/49 not hidden with parms 0 (and the delta2a firejet shots show flame there; that spot also has other .prt entities, so the pictures alone don't single out func_fx). Its fx file isn't done.
- Hooks: GammaAdd removed; DebugWay, DebugHide, AddExponent, FixedTimeMs, Disabled, UpdateMs, SmokeCount internal (scripts reach them by reflection). MaxParticles unbounded (only emitter components read it; ParticleEffect.Emit always adds unless a start delay puts it aside, now set to 0) and the fill loop bounded. perStage grows to the largest stage count (12: soulcubedamage3). depthHack comment moved.

**Verified (seen)**
- Offline build 0 errors, 66 warnings. Package built twice with SboxBuild (the second after the players-are-flesh fix; the trail one-tic change is in neither package).
- Native against quads on the same particles at a fixed time with the new shader (`ab2.png`): exhaust, mcsmoke, plasmaimpact mean frame difference ≤1.2 levels.
- Emitter switching against dhewm3 entity traces (`d3emit\`): alphalabs1 func_emitter_31 (start_off) on: parm 8 0, parm 4 -time; off: parm 8 = time, particles out finish (mount drawn 17 → 0 over ~1.2 s); func_emitter_15 off: parm 8 = time; caverns1 func_emitter_22 (cycleTrigger): every trigger parm 8 0 and parm 4 -time. The values follow dhewm3's pattern (event time = tic end, +16 ms). func_explosion_1 in the mount: hidden and drawing nothing at load, shown with parm 4 -time on trigger, 17-18 particles, hidden again 2.0 s later (dhewm3: same, removed at +2.0 s).
- Multiplayer, mounttestingmap host (editor) + one client + a late joiner, Alpha Labs 1:
  - Seen in pictures: on the client, the host's pistol flash and its impact puff at the wall (`shots\mp1_client_sees_host_pistol_60.png`, 5 particles); on the host, the client's shotgun impacts (13 detonations) and flash (`mp2_*`); on the host, the blood spray of a wound the client's pistol made on the host's back (`shots\mp5_host_sees_wound_100.png`, burstysquirt); a map emitter's fire on host, client and late joiner (`mp_emit.png`).
  - Counts only, not seen: on the client the host's rocket trail (2 → 4 particles at +60 ms) and its detonation (22 particles at +1.25 s; the shots straddle the 0.15 s fireball and the smoke isn't distinguishable on the lit wall, `mp3_*`); muzzle smoke on the observing machine (pistol 8-16, shotgun 10).
  - Sync: an emitter toggled on the host: the client gets parm 4 -442.200 then parm 8 443.700, the same numbers, and its drawn counts follow; the late joiner gets -458.067 / 0 on one emitter and 24107 / 458.250 on another, identical to host and client. No RPC errors in the client and host logs.
  - See-through check not done properly: no square seen, but the only close-up (a fire right at the camera, `mp_emit_onoff.png`) has an unexplained straight edge; round 1's `translucency.cs` wasn't run on the clients.

**Five effects against dhewm3 (exponent 1.5 unless said)**
- exhaust (Mars City 1, `mc_cmp.png`): dhewm3's white puff is clearer than the mount's at 1.5; fainter still at 1.8. Doesn't match (too dim).
- hotgrate flame: present at the grate in both cameras at 1.5 and 1.8, about as bright as dhewm3's (the earlier "no flame" tile was another camera). Roughly matches; times differ (dhewm3's shot time unknown).
- mcsmoke: dhewm3 shows a faint column by the door light; the mount shows little at 1.5 or 1.8. Doesn't match (too dim).
- rocket explosion: fireball at +0.1 s present in both, the mount's brighter; dhewm3's dark red smoke column at +0.3..+0.8 s isn't distinguishable in the mount (brighter lit room). Doesn't match.
- plasma blast: drawn now (plasmaimpact); dhewm3's bright cyan ball at +0.6 s is barely visible in the mount on its brighter wall (`haze_before_after.png`, `rocket_e15b.png`). Doesn't match (too dim).
- Mars City shots were taken before the random parm 4 change, so map emitters' phases have changed since.

**Plasma haze (not fixed)**
- After one shot 3 trail particles live (one per 75 ms) and 1 muzzle-smoke particle, as count, life and cycle predict; sizes as the decl. Two contributors: particle 0 of each trail sits 21-29 units from the eye in the mount (removing it halved the three-shot change, 8.8/12.5 → 4.4/5.1 G/B, and the top-centre cell then equalled dhewm3's, 6.8/7.7 against 7.3/8.2); dhewm3 lets it go too, but about 37 units out (launch record 26 units + one tic 11). The mount's launch point is nearer the eye (weapon code, Phase 2) and the one-tic change didn't move the measured distances, cause not pinned. And brightness: with 1.5 a faint added particle on a dark background shows as p^(1.5/2.2): plasmablast.tga peaks at 88/255, so at full colour p ≈ 0.095: about 24 levels in the game against about 51 in the mount.
- Three shots, whole-frame change at +0.8 s (G/B levels): dhewm3 7.4/8.7; mount 1.5 13.4/18.3 (new Emit, plasmaimpact not yet drawn), 12.6/17.5 (plasmaimpact drawn, trail one-tic change); 1.8 3.7/6.1 and 2.2 0.9/1.8 (plasmaimpact drawn). Sheet: `haze_before_after.png`.
- No single exponent matches: the plasma scene wants about 1.6-1.8, the exhaust and mcsmoke want less than 1.5, and on the mount's brighter walls added effects need lower still. An exact match needs the game's gamma-space adding (for example an offscreen accumulation pass), which would take added stages off the native path: the user's call.

**Other findings, not fixed**
- Alpha Labs 1 is lit brighter in the mount than in dhewm3 at the same spot; that hides added and dark smoke there.
- Rocket splash pushes the player 118 units back and 80 up in the mount, 38 back and none up in dhewm3 (weapon capture timeline): the explosion leaves the view. Not particles.
- A client logged once that a `Doom3ParticleMesh` drew nothing in a view its drawing wasn't recorded for (a cube face): quad-drawn particles are missing from reflection captures.

**Not done**
- Bright-background smoke: pistol/shotgun captured on Alpha Labs 1's lit wall in both (`d3w\out`, `shots\e15_*`, `wcmp_e15.png`); dhewm3's shotgun smoke is a grey cloud at the top right at +0.5 s, in the mount the gun covers that area. Not resolved.
- Non-particle surfaces under the shader change: the same expression when the attribute isn't set, and particle quads set it back after drawing; the before/after pair taken was invalid (the old editor's mount was broken after hotloads), so not shown by pixels.
- Wounds follow the hit object, not a joint; other smoke_wound_* types, smoke_bounce, smoke_strike, model_burn not done. Item 6 (missing weapon tiles, plasma/BFG see-through re-shoot, ricochet) not done.
- Round 1 scripts that set the hooks directly (`cs\ab.cs`, `cs\smokeprobe.cs`, `cs\perf.cs` if it uses Disabled/UpdateMs) no longer compile; `cs\cam.cs` was changed to reflection; round 2's `cs\ab2.cs` replaces ab.cs.

**P1 after round 3 (2026-12-07, a third Opus agent; committed): P1 is closed as far as it goes.** Projectiles now start where the game starts them (barrel joint without the view model's squash, +2 units along the view, short of walls), so the plasma trail's first particle is 37.7 units from the eye against the game's ~38. Seen on the machine that didn't fire: rocket trail, fireball, shotgun smoke. Every particle draw translucent on host and client; no window cut on the plasma gun or BFG. Main session's review: read the diff, built it (0 errors, 66 warnings), looked at `round3\shots\mp\sheet_fg_rocket_trail.png`, `sheet_roof_seethrough.png`, `sheet_fire31_exponent.png`; the rest is the agent's word. Left open: the plasma haze wasn't re-measured after the fix; big fires (Alpha Labs 1 `hh_fire1`) read as smooth orange fog at exponent 1.5 where dhewm3 shows flames (2.2 looks closer there but hides faint vents; the cost of the accepted approximation); grenade and other curved projectiles' trails lag on clients; `FlashOrigin` still uses the squashed bone; `smoke_bounce`, `smoke_strike`, other wound types; bright-background smoke comparison; no dhewm3 grenade comparison.

**Package P1: particles, round 3 (2026-12-07, a third Opus agent; verification and one fix; not committed)**

Scratch: `particles\round3\` (editor scripts `cs\`, shell helper `cs.sh`, `d3run.ps1` (runs a dhewm3 trace runner, started on the hidden desktop), dhewm3 captures `d3fire\` (func_emitter_31 lit, alphalabs1) and `d3w5\` (grenade, chainsaw, fists, flashlight, alphalabs1), pictures `shots\` and `shots\mp\`, logs `plasma0_*.txt`). Weapon traces in pkg2a's scratch `mount_p1r3\`, `mount_p1r3b\`; multiplayer argument files `round2\mp\r3_*.txt`.

**Changes (item 4: where projectiles start, and the trail's first particles)**
- Root cause of the plasma trail's near particle 0, two parts. (1) The launch point: the mount took the view model's `barrel` bone as drawn, which `Doom3WeaponView` squashes across the view (y and z by tan(vfov/2)/tan(36.87°), 0.75 in the editor), and left out the game's 2 units along the view. gamex86.dll: with `launchFromBarrel` and a barrel joint the muzzle origin is the view weapon's joint in the world (0x100a6b2e..0x100a6b71; GetGlobalJointTransform 0x100a0f60: viewWeaponOrigin + joint × viewWeaponAxis, no squash), else the eye (0x100a6b78); the projectile starts at muzzle origin + 2 × view forward (0x100a7204..0x100a724a), traced short of what's in the way (0x100a7304..0x100a7433; the game sweeps the projectile's clip model from where the view ray leaves the player's box). dhewm3 confirms the +2: pistol, shotgun and machine gun launch records are exactly eye + 2 forward. (2) The trail: the old one-tic offset only applied when the first trail frame came before any move; in the one logged run the first move (1.1 units, a partial step) always came first, so particle 0 went where the bolt was then.
- `Doom3Weapon.GameBarrel` takes the squash out of the bone; `LaunchOrigin` adds the 2 units and sweeps a sphere of the projectile's trace radius (min(radius, 4), as `Doom3Projectile` sweeps) from the eye, stopping a unit short of a hit (a plain ray put the bolt on the wall's surface and it flew through, seen). `Doom3Projectile` syncs `LaunchOrigin`/`LaunchVelocity` from the host; particle 0 goes one tic (16 ms) of flight from the launch point on every machine (dhewm3: the bolt is 11.2 units past its launch record on the launch tic); and on proxies of straight-flying projectiles (no gravity, no friction, detonating on what they hit) later particles go along the synced launch path, because a proxy sits at its launch point for about 0.1 s (interpolation) and the firing client let particle 1 go 26 units from its eye. The old offset code is gone.
- Seen (logs `plasma0_before_fix.txt`, `plasma0_after_fix.txt`, `plasma0_wall*.txt`, `plasma0_client*.txt`): host, before: launch 24.3 units from the eye (forward 23.2, right 3.4, down 6.3), particle 0 at 25.4. After: launch 27.0 (25.24, 4.50, 8.49) against dhewm3's 27.05 (25.22, 4.21, 8.84); particle 0 at 37.7 (forward 36.4) against the game's ≈ 38. Firing client: before the proxy change particles 0, 1 at 36.7, 25.9; after, 36.7, 94.2, 156.4, 198.4 (host-equivalent path 37, 90, 142, 195 plus the frame's lateness). Wall 20 units ahead: launch at 15.0, the bolt detonates (`plasmaimpact`); with the plain ray it started at 20.0 and flew on through the wall. Weapon traces (pkg2a `compare.sh`, flatgrass) after the sweep change: pistol, plasma gun, rocket launcher "No differences"; launch origins pistol (2, 0, 0) = dhewm3, plasma (25.24, 4.35, 8.73) vs (25.22, 4.21, 8.84), rocket (29.42, 2.79, 8.26) vs (29.39, 2.64, 8.39). The proxy-path change came after those traces (it touches only trail emission, not the host's launch).
- Not done: haze not re-measured; `FlashOrigin` still uses the squashed bone; particle 0 of a bolt launched into a wall goes a tic out regardless (behind the wall); grenades and other curved/bouncing projectiles still emit from the proxy's lagged position on clients.

**Verified (seen)**
- Item 1, the straight edge: func_emitter_31 is `hh_fire1.prt` (depthHack 1): stage 1 camera-facing sprites of size 128 to 95 (256 units across), stage 2 flat z quads of size 250 to 60, in a corridor with its floor at z 160 (emitter 177, offset −20). The edges are those big quads cut by walls and floor (depth test), not culling or a missing draw: hiding sprites or quads (`DebugHide`) shows each edge belongs to its own stage. dhewm3 at the same camera (eye 228, pitch 32.5; mount eye 224–227, the mount's view squeezed to its narrower field: dhewm3 cropped to the central 75%) shows the same kind of edge at the wall corner and the z-plane line. What differs is brightness: at exponent 1.5 the sprites' faint outer texels tint the far wall orange and outline the quads; a test at 2.2 (set by reflection, put back to 1.5) removes the tint and the wall looks as in dhewm3. That's the accepted approximation; nothing changed. The mount's fire also reads as smooth fog where dhewm3 shows flames with the floor grate through them, same cause.
- Draw classes (`cs\translucency.cs`), all translucent, none opaque: Alpha Labs 1 single player 36/36 sprite batches, 26/26 quad objects (not run on flatgrass single player this round); multiplayer Alpha Labs 1 host 41→52 batches and 27→28 quads, client 36→47 and 27→28; multiplayer flatgrass host and client 9/9 batches, 1/1 quad.
- See-through: plasma gun idle and firing, BFG idle and charging against the flatgrass roof: no square. Single player plasma and rocket at the sky, shotgun at the ground: no cut. Client (flatgrass) plasma firing at the sky and at the roof, rocket at the sky: no cut. The Alpha Labs 1 client shots don't count (fired into the host's back, the screen full of spray).
- Item 2, non-particle surfaces: Alpha Labs 1 start, eye (−668, 800, 160), angles (−24.9, 105), HEAD shader against 74ac6f7a's (checked out alone, editor restarted; restored with `git checkout HEAD --`, `git diff HEAD` empty; the package was built after the restore). Positive control that the old shader was live: func_emitter_31's quads alone, mean frame level 59.8 HEAD (added at 1.5) against 38.2 old (2.2). flare_8 glow fixtures (F_BLEND 1): across shaders 0.05–0.58 levels in the glow region with particles off, 0.05–0.60 with particles on; within one shader 0.16–0.65. Pistol flash on the view model, frozen 40 ms after the round is spent: 11.5–22 levels across shaders, 15.7–19 within one (the frame differs); not shown pixel-identical, within the spread of one shader against itself.
- Item 3, multiplayer (packages built with this round's code; mounttestingmap host editor + one client), pictures on the client of the host's effects:
  - Rocket trail on flatgrass: a long grey smoke trail behind the rocket in flight, seen side-on (`shots\mp\sheet_fg_rocket_trail.png`); the host's own view down its trail shows the dense column (`r3_fg_host_own_rocket_trail_500.png`). In Alpha Labs 1 the corridor is too short (flight ~150 ms) to see it.
  - Detonation (Alpha Labs 1), timed from the detonation object appearing on the client: fireball at the first shot (requested +20 ms), none in later shots. The script waits for each screenshot file plus 150 ms before the next offset, so the "+80 ms" shot was really ≈ +195 ms or later, past the fireball's 0.15 s life: no defect shown. The host's own rocket looks the same. Not a multiplayer difference.
  - Shotgun muzzle smoke (Alpha Labs 1): dark grey cloud above the barrel at +300/+600 ms against the lit wall.
  - Pistol muzzle smoke: at ~110 units not visible against a dark or the lit wall (stage size 2–6.5, colour 0.25, darkening; 9–16 counted and drawn at the world model's barrel); on flatgrass at 35 units side-on against the sky, visible wisps rising from the barrel at +150/+400 ms.
- Item 5 (single player): chainsaw `chainsaw_smoke` lets go continuously while held (20 alive, idle and attacking), as GetWeaponDef starts it for `continuousSmoke` (0x100a3e79..0x100a3e8a) and the chainsaw script only calls melee(); neither the mount nor dhewm3 shows visible smoke at the Alpha Labs 1 start. Fists and flashlight: no particles in either. Hand grenade on flatgrass: trail (`grenadetrail`, 20 alive) and the explosion's dark cloud seen; the explosion fireball not caught; the player was hurt and thrown by the blasts, so the sheet's framing jumps. No grenade comparison with dhewm3 (its grenade flew out of view in Alpha Labs 1; `agenttest` not tried). `smoke_bounce` isn't done.

**Not done / open**
- Item 6 (bright-background muzzle smoke against dhewm3) not run.
- Grenade against dhewm3; trails of curved projectiles on clients (lagged); `FlashOrigin` squash.
- Under the fire corridor, from z 153, the mount shows sky where dhewm3 shows a dark room: a map difference, not particles.

**Reported by the user after P1 (2026-12-07), not fixed: no tracers, and no plasma or BFG bolt seen in flight.** Checked by the main session in the game's files only (nothing run):
- Tracers aren't implemented at all (no code reads `tracers` / `model_tracer` / `snd_tracer`). In the defs: `projectile_chaingunbullet` has `"tracers" "1"` and `model_tracer models/particles/tracer/tracer.lwo` (material `models/particles/tracer/tracer1`: `deform tube`, `blend add`); `projectile_bullet_machinegun` has `model_tracer` but no `tracers` key; the turret, sentry, chaingun commando and machinegun zsec projectiles have `tracers 1`; `mp.def` sets `tracers 0` ("no tracers in MP"). When and how often a tracer is drawn, and whether the machinegun's shows, must come from gamex86.dll, not be guessed.
- The bolts are the projectiles' models: `projectile_plasmablast` `model models/particles/plasma_bolt/plasma_bolt.lwo` (surfaces `textures\particles\plasma` and `plasma2`, with backslashes; both `deform sprite`, `blend add`), `projectile_bfg` `model .../bfg_bolt.lwo` plus `model_two .../bfg_bolt2.lwo` (`textures/particles/bfgballsac*`, `deform sprite`, rotating added stages, and `textures/sfx/vppinch_bfgbolt`), with `beam_WidthFly`, `skin_beam skins/duffybolt` for the BFG's arcs. The mount does load `model` for a projectile (`Doom3Projectile.Create`), normalizes backslashes (`Lwo.cs`) and builds sprite/tube deforms for models (`ModelLoader`), so why nothing shows isn't known: candidates to check in the editor are the deform on a moving, rotated object, the blended draws being sorted opaque (`Doom3TranslucentDraws.Reclassify` isn't called for projectiles), and the shader parms the materials read. `model_two` and the BFG's beams aren't read at all.
- The user (2026-12-07): it isn't only the plasma gun and BFG; every weapon whose projectile is drawn as sprites is affected. So look for one cause in how sprite-deformed projectile models are drawn, not per weapon. Waiting for the new dhewm3 tools before starting.

**After P1: sprite projectiles and tracers (2026-12-07, an Opus agent; committed).** Fixes the user's report above. Root cause of the missing bolts: the engine draws nothing of a new object whose run-time model only blends until its materials change ([engine translucent draw bug]); every sprite/tube projectile model is such a model and only maps' worldspawn ran the workaround. Projectiles now apply it per scene object. Also: sprite surfaces get the game's own triangles (a quarter of each sprite was missing), the BFG's `model_two` and spins, `random_shader_spin`, and tracers (one launch in two when the def has `tracers`, so the chaingun, not the machinegun). Main session's review: read the diff, built it (0 errors, 66 warnings), looked at the client's three shots of the host's plasma bolts, BFG ball and chaingun tracers (all visible, no window). The rest is the agent's word. Open: dhewm3 shows sharp green streaks around the BFG ball close up that the mount doesn't; BFG beams and grenade angular velocity not done; shots fired by the client and a ball launched before a late joiner arrived not run; trail particles from the second on are 15-20 units nearer the eye than dhewm3's; the BFG's spin phase differs per machine.

**Sprite projectiles and tracers (2026-12-07, an Opus agent; not committed): plasma bolts, BFG balls and chaingun tracers drawn in flight, on every machine.**

Scratch: `bolts2\` (survey `survey.py` / `survey.txt`, LWO reader `lwopts.py`, gamex86.dll from game03.pk4 and its disassembly `dll\`, Doom3.exe sprite deform `dll\sprite.asm`, editor scripts `cs\`, multiplayer scripts `mp\`, dhewm3 traces and output `d3\` (`out\` test map, `tr\` tracer side shots, `al\` Alpha Labs 1, `haze\` plasma trail), crops `shots\`).

**Survey (all paks, `survey.txt`):** 44 projectile/debris defs. Drawn with `deform sprite`/`tube` and only blended surfaces: `projectile_plasmablast(_mp)` (plasma, plasma2: sprites, add), `projectile_bfg(_cinematic, _mp)` and `projectile_sabaoth_bfg` (bfgballsac, bfgballsacglo: sprites; 8 arcs: tubes; vppinch_bfgbolt: sprite, haze; `model_two` bfg_bolt2: 8 tube arcs), and every `model_tracer` (tracer1: tube, add). Partly: the rocket and cyber rocket (`zoom`/`cyberzoom` deform particle2, plus opaque surfaces), `textures/sfx/vp1` sprite on the cyber rocket. Monster fireballs are `.prt` models (imp, hellknight, mancubus, cacodemon, guardian); `plasmatracer.lwo` (sentry) and `impfireball2.lwo` (vulgar) don't exist in the paks. Tracers: chaingun, turret, zsec machinegun, sentry, commando chaingun have `tracers 1`; the machinegun has `model_tracer` without `tracers`; every `_mp` bullet `tracers 0`.

**Cause (one, shown on flatgrass):** the engine draws nothing of a new object whose run-time model only blends until its materials change (memory "engine-translucent-draw-bug"); every sprite/tube projectile model is such a model. Only worldspawn's `Doom3TranslucentDraws` ran the fix, every 0.5 s, and flatgrass has none. Seen: flatgrass plasma shot at +150 ms, nothing (`<engine>\screenshots\sbox.2026.12.07.18.00.52.png`, copy `shots\before_plasma_150.png`; scene object present and rendering enabled, model loaded, bounds right; its `IsTranslucent` flag already read true, so that flag says nothing); the same shot with the override toggle applied by a script: the bolt (`sbox.2026.12.07.18.01.08.png`, crop `shots\toggle_plasma_150_crop.png`). In Doom 3 maps it's inferred, not seen before the fix: a bolt there should have appeared after up to 0.5 s, and a BFG ball (which outlives the poll) should already have shown, with the missing quarter below.
**Second defect found on the way:** that picture's bolt has a quarter missing. Doom3.exe writes its own triangles for a sprite surface, (0,1,2)(0,2,3) per four vertices (0x4C27B8..0x4C27F1); the mount kept the model's ((0,1,2)(0,3,1) for the plasma bolt). Tubes keep the model's (0x4C3032..0x4C3047 copies them).

**Changes**
- `Deform.SpriteIndices`; `MeshBuilder.FacingIndices` uses it for sprite surfaces (models and map batches alike).
- `Doom3Projectile`: its models are made on every machine in `OnStart` on child objects (`model`, BFG `model_two`), `Doom3TranslucentDraws.Reclassify` once per scene object (also sorts them translucent), and hidden together on explode. The host no longer adds the renderer before `NetworkSpawn`; it syncs `Tracer` and `ShaderSpin`.
- Orientation: the game's projectile axis has its Z along the flight (dhewm3 entity trace: angles (90,0,0) for a bolt along +X; (89.51, −1.66, 0) for a bullet pitched −0.49°, yawed −1.66°); the models are built that way (tracer quad 67 units along Z; rocket, grenade long axis Z). The model child is pitched 90° under the projectile, whose own rotation (trail, detonation) is unchanged.
- `random_shader_spin` (plasma, mancubus): parm 5 = random·0.5 at launch (gamex86 0x1008a4b6..0x1008a4e9; trace: 0.468, 0.3976), drawn through `Doom3ModelParms` (the weapon's `ModelParms` moved out unchanged into `Components/Doom3ModelParms.cs`); plasma's stage reads `rotate parm5 * time`.
- BFG (idBFGProjectile::Think 0x1008c2d0): ball angles (a, a, 0), a = −(time & 4095)·0.087890625 (0x1008c7e1..0x1008c812); `model_two` axis (b, b, 0), b = −(time & 2047)·0.17578125, kept at the ball (0x1008c79c..0x1008c899); `model_two` made with parms 0–3 = 1 (Launch 0x10090d4b..0x10090e9b). Trace agrees: −10.5469, −12.041, −13.5352 a tic apart. Scene clock per machine, so phases differ between machines.
- Tracers (idProjectile::Launch): `tracers` and gameLocal.random > 0.5 → SetModel(model_tracer), flag 8 (0x1008a09a..0x1008a125); flag 8 picks `snd_tracer` over `snd_fly` (0x1008a439..0x1008a456); no other `+0x280` bit-8 test in the dll. In Launch, so any launcher: `IdTech4Mount.FindProjectile` reads any def, and `Doom3Projectile.Launch` called by reflection with `projectile_bullet_turret` (no weapon names it) gave 12 tracers of 20, tracer model, pitched 90°, networked. A tracer bullet is networked (seen); others stay host-only.
- Proxies of straight-flying projectiles draw their models along the synced launch path (as the trail already did), stopped at the first thing hit, until the host's detonation arrives. A proxy's launch time is set back by how far its first snapshot has it along (for late joiners); this also moves round 3's proxy trail emission, which wasn't re-measured, and the branch was never seen to fire.
- `ProjectileDescription`: `ModelTwo`, `Tracers`, `TracerModel`, `RandomShaderSpin`, `SpawnClass`.

**Multiplayer rule:** `tracers 0` comes from the `_mp` defs, which gameLocal's def lookup substitutes only when the game is in its MP mode (0x10036260: `isMultiplayer` → "%s_mp" first). Only that one of the five references to "%s_mp" was read. The mount's campaign in s&box multiplayer isn't Doom 3 MP and uses the single-player defs everywhere else, so single player's tracers apply.

**Verified (seen)**
- Build 0 errors, 66 warnings. Package built with the final code (a one-space formatting fix came after).
- Flatgrass, single player: plasma bolt whole and spinning (`shots\fix2_plasma_150_crop.png`); BFG ball against a dark wall vs dhewm3 test map at about the same distance (`shots\fg_mount_bfg_side_467_zoom.png` vs `shots\d3_bfg_side_280_zoom.png`): same sphere, dark spots, spikes, halo, about the same size (37 vs 40 px at 640 wide; distances 260 vs 246); the mount's rim is brighter. Chaingun tracer side-on (`shots\fg_mount_tracer_side.png` vs dhewm3 `d3\tr\cgs_430.png`): thin orange streak ~65 px vs ~75 px. Rocket lies along its flight, nose forward (`shots\fg_mount_rocket_side_zoom.png`); grenade drawn (`shots\fg_mount_grenade_side.png`).
- Alpha Labs 1, (−668, 800, 96) yaw 90: plasma bolt at +100 ms (`shots\al_mount_plasma_100.png` vs `d3\al\pl_e126.png`): same kind of blue-white star; not a size match (93 vs ~107 units from the eye, vertical FOV 58.7° vs 73.7°, no size measured). The bolt hits the door at y≈946 in both (dhewm3 tic 130). The BFG pixel sizes above were read off crops by eye.
- dhewm3: tracers on 4 of 10 chaingun bullets (`bullet_flight` started), none of 10 machinegun bullets, no streak in machinegun side shots. Mount host: 43 of 78 chaingun bullets were tracers over five bursts.
- Multiplayer, final package, mounttestingmap host (editor) + client + late joiner, flatgrass; host fires, pictures on the client: plasma bolts (`sbox.2026.12.07.18.42.21.png`), BFG ball (`18.42.42`), chaingun tracers as orange streaks over the roof (`18.42.59`); late joiner: BFG balls in flight within about 2 s of joining (`18.43.54`). Launched before it arrived is not shown (the logged ball had flown about 0.5 s; the joiner was found by polling). All screenshots in `<engine>\screenshots`. No window cut seen in any picture (the translucent flag isn't evidence, see above). The client's proxy root sat at the launch point while its tracer model was drawn 174 units out (the prediction).
- Live materials: 5 s of plasma fire (50 bolts) made 76 (`LiveMaterial.Made` 13 → 89); once all bolts were gone the retired list was empty and nothing more was made (release then collection, not told apart). Frame mean 11.4 ms, one 99 ms frame.

**Not verified / differs from dhewm3**
- BFG beams (Launch 0x10090ea1..0x100911b8: every damageable actor within `damageRadius` 2048 in sight gets a beam render entity, model "_beam", `skin_beam`, width `beam_WidthFly`, parms 0–3 = 1 and 5 random; `snd_beam` if any; Think refreshes them and damages every 333 ms): not done.
- Close up, dhewm3 shows sharp straight green streaks around the ball even on the empty test map (`d3\out\bfg_eye_256.png`, ~55 units; also Alpha Labs `d3\al\bfg_e288.png`), so they are the ball's own tube arcs, not beams. The mount close up (`shots\fg_mount_bfg_eye_67.png`, 37 units; `shots\al_mount_bfg_100.png`) shows the swirl and glow but no sharp streaks. The arcs' colour is `mgtable[time]` (a flicker), so one frame each doesn't prove a difference; the arc geometry the mount builds (`cs\surf2.cs`) looks right (ends on the short edges, 13 units wide, ~56 long). Open.
- Angular velocity (Launch reads `angular_velocity` at 0x10089bea; only the grenade has one among player weapons): not done.
- The BFG ball's rim is brighter than dhewm3's; against the sky additive surfaces look washed out (the accepted gamma approximation, not tuned).
- `textures/sfx/vppinch_bfgbolt` (haze sprite on the ball): drawn by the model as a normal surface; not compared.
- Detonations still use the projectile's own rotation (look-along); the game's "unchanged" axis is the Z-forward one: not compared.
- Monster projectiles against dhewm3: not attempted (only the reflection launch above). Client-fired shots: not run.
- Item D (numbers only): plasma trail particles from the eye, one shot level along +X. dhewm3 test map 37.4, 95.5, 141.5, 200.2, 246.4, 305.2 (particle 0 at the bolt's launch-tic position; muzzle smoke 24.7). Mount, MP host editor on flatgrass: 36.7, 75.9, 130.2, 184.5, 231.2, 285.6 (muzzle smoke 23.4; launch 25.9 from the eye). Particles 1+ are 15–20 units nearer than the game's. The frame-change haze metric wasn't re-measured.

**Package P2: fx decls, state after two rounds (2026-12-07; committed, NOT finished)**

Review (main session). Round 1 is commit bc9d3404, round 2 the commit after it. Stopped for the night at the user's wish with round 2 partway; nothing below is pushed.

- Seen by me: both rounds' diffs read; build 0 errors, 66 warnings after each; `fx\shots\sheet_look600_al1.png` (sparks at the same place as dhewm3's, no warm light patch in the mount's frame); the client's teleporter shot `sbox.2026.12.07.21.13.59.png` (bolt and ring, no see-through square, broad diagonal stripes over the room); the chaingun's flash round after round 2 (`sbox.2026.12.07.21.59.54.png`), with a black smoke blob over it.
- The agent's word: everything else, including all dll/exe addresses, the timeline diffs, the multiplayer snapshots, the sparks light analysis and the cost numbers.
- Round 2 outcome: the sparks light is reported as no defect (the game has the same 93 ms sound lead; dhewm3's earlier light came from its trace running at 54% of real time while its sound clock ran in real time; the light is off at ages 87 to 144 ms in both by the material's table). The aimed strips now follow the exe (the view's forward axis, the exe's corner order), replacing round 1's winding swap. Muzzle flashes: skinned sprite and tube surfaces keep their own vertices and triangles, because the engine's compute skinning drops what the deform reads.
- **Owed before P2 lands** (round 2 items not done): multiplayer for sparks (the sound-driven light colour and the sound on a client and a late joiner); the regression diffs for the shared changes (`Doom3Entity.Activate` filter, `RunFx` before the posted events) on alphalabs1's doors and movers; the teleporter's stripes against a dhewm3 pair; two other aimed effects from both sides and whether particle materials are two-sided in the exe; an editor timeline with the final code; a package build with round 2's code (the last package is round 1's); the pistol's flash, the sprite projectiles again and a world weapon's flash on a client.
- **Smoke darkness: open, and the agent's finding disagrees with the user's.** The agent: the particle colours and alpha match the game within 0.012, the game's own particles layer is black at the core on a 0.8 background (stacked impact smoke), and a linear blend comes out lighter than the game's, not darker. The user: smoke is too dark and not transparent enough against the game, on Doom 3 maps too. No same-camera, same-background pair of the mount exists yet, so neither is shown. The agent stopped before the last two messages about this (particles in general; Doom 3 maps too) could be acted on.
- `Doom3Fx.LightLog` is a debugging hook left in (null unless set by reflection).
- Rules broken by the agent in both rounds: shell redirects, sed/cat/cp and inline Python for scratch files, two dhewm3 instances at once in round 1, a dhewm3 run overlapping one that wasn't its own in round 2. No project file was affected.

The agent's section, as written (round 1 with round 2's additions):

**Package P2: fx decls, func_fx and idEntityFx (2026-12-07, an Opus agent; round 1 committed as work in progress bc9d3404, round 2's changes not committed)**

Round 2 changed: `Formats/ParticleSim.cs` (aimed strips as Doom3.exe builds them), `Resource/ModelLoader.cs` (skinned sprite/tube
surfaces keep their own geometry), `Components/Doom3Fx.cs` (a debugging log hook, `Doom3Fx.LightLog`, null unless set by
reflection). Round 2 scratch: `fx\round2\` (dhewm3 traces `d3\l1..l4`, `s1`, `s2`; the mount's light logs `mount\lightlog_*.txt`;
`lightcurve.py`, `wavamp.py`; `cmp_look*.txt`, `cmp_cg2500.txt` from `harness cmpdump`).

Scratch: `fx\` (survey `survey.txt`, `survey_raw.txt`, `survey_parser.txt`, `survey.py`; offline harness `harness\`; dhewm3 traces
`d3\t1..t7*.trace.txt` and outputs `d3\*_out\`; the mount's timelines `mine\` (offline harness) and `mount\` (editor); editor
scripts `cs\` (`fxtrace.cs`, `fxshot.cs`, `lookfg.cs`, `probe*.cs`, `kick.cs`, `cost.cs`); multiplayer `mp\` (`mprec.cs`,
`snap.cs`, `hostload.cs`, traces, timelines, `snap_*.txt`); tools `events.py` (readable fx events), `mpcmp.py` (two machines'
timelines by game time), `rename.py`, `sheet.py`, `strs.py`/`dwords.py` (PE strings and data); pictures `shots\`).

What it is
- `Formats/FxDecl.cs`: the decl parser, as Doom3.exe's (idDeclFX::Parse 0x431a00, ParseSingleFXAction 0x4308a0). Every key and
  default, the types (light 0 incl. uselight, particle 1, decal 2, model 3 incl. useModel, sound 4, shake 5, attachlight 6,
  attachentity 7, launch 8, shockwave 9), siblings (last earlier action of that name; uselight copies colour and radius),
  `random` clearing the delay, `axis`/`angle` to axes. Decls registered in `Decls.Fxs`/`FindFx` from fx/** (RoE's subfolders),
  names without their extension on both sides (dhewm3: `fx/sparks.fx` is the decl `fx/sparks`).
- `Formats/FxRun.cs`: idEntityFx's Setup/Start/Run/CleanUp (gamex86.dll 0x10031b80, 0x10030200, 0x100306c0, 0x100301a0) and
  the fade (0x1002fe30), engine-free, driving an `IFxWorld`. Single-precision timing as dhewm3 (0.2 s delays start on the
  200 ms frame there; the original's x87 code would carry more precision).
- `Formats/FxEntity.cs`: the entity around it: Spawn (0x10031da0), Activate (0x10031ee0), the kill and what follows it
  (0x100302d0), as posted events; client-side Follow/ServiceClient.
- `Formats/FxTimeline.cs`: the doom3-fx-trace schema writer (fx_start, fx_action start/end/free, fx_stop, fx samples).
- `Components/Doom3Fx.cs`: the component (MapLoader gives it to idEntityFx and idTeleporter entities; StartFx spawns
  func_fx through `Doom3Spawner.SpawnKeys`). Lights: PointLight + Doom3LightRecord, colour from the material's light stage
  with parms (colour, 1, −time) and the fx entity's sound amplitude (lights/sparks_sound reads `sound`). Models: `.prt` by
  Doom3Particles (parm 4 −time, fades on parms 0..2 via EntityColor), other files by ModelRenderer + Doom3ModelParms +
  Reclassify. Sound on the entity's emitter (host). Shake: `Doom3ViewKick` (ICameraModifier). Launch: Doom3Projectile.Launch.
- `Components/Doom3ScriptSystem.cs`: fx run in every game frame on every machine, before the frame's posted events and
  scripts (`RunFx`: all thinks, then the fx entities' own events), `FrameTrace` hook, `FxTicks`/`FxFrames` counters.
- `Components/Doom3EntitySync.cs`: record 16, an fx entity's state (start, kill time, delays) by number, kept for joiners.
- `Doom3EntityEvents`: script event `startFx` (idEntity::Event_StartFx 0x1001ce00).
- `Components/Doom3FxTrace.cs` (debugging): plays a trace file's spawn/trigger/startFx lines and writes the mount's
  timeline; run from run_csharp by reflection (`fx\cs\fxtrace.cs`).

Game facts (base gamex86.dll unless Doom3.exe is said)
- Parser defaults (Doom3.exe 0x4308e8..0x430a50): all numbers 0, name/fire/data "<none>", axis identity, type and sibling −1.
  Shake: time, amplitude, distance, falloff (bool), impulse; ignoreMaster; offset is a vector; light: material, r, g, b,
  radius. A bad token prints "FX File: bad token" and goes on. Top level: `bindto` and `{`; anything else skipped.
- Run, per action: skipped until start + delay·1000 ≤ time; ends when (time − actual start)/(duration·1000) ≥ 1 (start −1;
  nothing freed); a non-zero restart starts it again from that time with a new (random if `random`) delay, keeping what it
  made. While it runs, every action named as its `fire` loses its delay; both default to "<none>", so any action without
  `fire` clears the delay of every unnamed action (dhewm3: fx/plasma's second action, delay 0.2, started at age 17).
- Slot: the sibling's state for uselight/useModel. Light/attachlight: a light made only for type light (attachlight makes
  nothing, dhewm3 fx/dimlights: start/end events, no light); at origin + offset (offset not turned: 0x10030963), entity axis,
  radius each way, parms (colour, 1, −time·0.001), reference sound the entity's, noshadows also marks the fx's models
  no-shadow. Sound, decal, shake once per Start. Particle/model/attachentity: model made (origin + offset, explicit axis or
  the entity's, parms 1,1,1,1,−time,0), moved only with trackorigin. Launch on the server only. Shockwave isn't in the switch
  (0x100311fc covers types 0..8).
- Fade: fadeIn wins over fadeOut; frac from the action's actual start, at most 1; model parms 0..2 = frac or 1−frac, light
  colour = that × the action's colour.
- CleanUp frees each action's own light and model (not a sibling's, not attachlight's/attachentity's) and stops them.
- Duration = max (delay + duration)·1000 truncated; Activate posts the kill after it; a second activation posts another
  kill without cancelling the first (dhewm3: triggered at 2.0 and 3.0, stopped at 2.0 + 2.5).
- func_fx: `triggered` spawns idle; else Setup, and `test`/`start`/non-zero `restart` post an activate for now (first Run a
  frame later, age 17). An activation before the frame's think (a trigger) runs the same frame (age 0). Kill: test →
  activate now; restart → activate after round(1000 · random × restart) ms (PostEventSec 0x100dd1a0 rounds); else, not
  triggered, EV_ImmediateRemove (0x104dda08 "<immediateremove>") after 0.1 s. So a func_fx with no keys plays once when
  targeted and is removed (dhewm3: removed at +0.1 s); triggered ones stay; restart ones loop forever. `fxActionDelay`
  limits re-activation; EV_Fx_Action (handled only by idTeleporter, 0x100304c0) isn't done. No `fx` key: activation does
  nothing (alphalabs1 func_fx_48 keeps its model).
- StartFx (0x100313a0): spawns idEntityFx with `start 1` and `fx`, at the bindto joint (bound, origin 0) or the entity's
  origin/axis, bound to it unless the world; it plays once and is removed after its kill.
- Shake (0x10030ba6): every client nearer than shake_distance (strict, squares) gets idPlayerView::DamageImpulse (0x10087b10)
  with kick_time/kick_amplitude and the offset as direction: pitch = x + z, yaw = 0.5 y, roll = y, × amplitude (if not 0),
  over g_kickTime × time ms; AngleOffset (0x10088070) = angles × (end − now)² × g_kickAmplitude, clamped ±70°. dhewm3:
  teleporter −3.9062, −2.916, −2.0703, −1.4062, −0.841, −0.4202, −0.1562, −0.016; earthquake and hkwalk (distance 0) kick
  nobody. Then RadiusPush with the impulse (not done).
- Networking in the game: decl index + started in the snapshot (0x10030450); a client skips an fx older than effect_lapse
  (1000 ms default, 0x10032010).

Verified (seen)
- Offline harness (`fx\harness`, replaying the trace files): fx/sparks once, plasma, explosion1, dimlights, triggered twice,
  untriggered-then-targeted, teleporter, earthquake, hkwalk: "No differences" against dhewm3 in the skill's diff
  (fx_start/fx_action/fx_stop and every fx sample). fx_loop and smallsparks differ only by their random delays (the game's
  shared generator can't be matched).
- Editor, flatgrass (`fx\mount\t1.jsonl`, `t2.jsonl`): the same nine runs, every event at the same tic; only parm 4 and ages
  before activation differ (the absolute game clock).
- Editor, alphalabs1: triggered func_fx_50 (no differences but parm 4); startFx on func_door_161 then the door opening: same
  events and ages; the fx's origin follows the door as in dhewm3 (z 183.62 ... 248.78 at the same tics), 0.0326 off on the
  first tics (the door's first move a tic apart). alphalabs2 func_fx_52 (bound to a swing light, joint bone2): no differences
  but absolute times.
- Offsets: dhewm3 t8 (fx/plasma on a func_fx turned 90°): the second action's offset (0, 32, 32) put its model at
  (300, 32, 32), not turned, as the dll reads.
- Look: alphalabs1 sparks at the same age as dhewm3's shot, at the same place on screen (`fx\shots\sheet_look600_al1.png`).
  Round 2: sparks.prt worked out by ParticleSim against dhewm3's particle dumps (`harness cmpdump`, `round2\cmp_look600.txt`,
  `cmp_look1200.txt`): 45/45 and 64/64 particles, position within 0.16 / 0.50, size 0.0015, colour 0.02. "Larger": the
  player's camera is 58.7° vertical at 1138x630, 90.9° horizontal; dhewm3's player view is 106.3° horizontal at 16:9 (its
  dumps' fov_x), so everything is about 1.3 times larger on the mount's player view. With a 90° camera on both, the sparks
  cluster is the same fraction of the picture (`sbox.2026.12.07.22.06.54.png` against `d3\t7_out\look600_particles.png`).
  "Paler": the colours are the same numbers, so it's the additive exponent 1.5 (the user's decision).
- Sparks light (round 2). The game's facts: a light's `sound` is the emitter's CurrentAmplitude (Doom3.exe 0x4eec80): the sound
  clock (0x4f1320) and 0x4f51f0, which sums the slots' 512 samples at (clock − slot start), with no volume or distance when
  called this way, and gives atan(peak to peak / 32767) / (π/4). A sound starts at the sound clock + 0x1000 samples
  (0x4ef0a8/0x4ef0be), 93 ms: the mount's `MixAhead`. So its amplitude is 0 for the first 93 ms of the light, in the game as
  in the mount. The peaks path (0x4f54ba..0x4f54d2) doesn't test for a negative offset; the decode path (0x4eda20) fills
  zeros before the start. What the exe gives during the lead on a file with a peaks table isn't established.
  dhewm3 (`round2\d3\l3`: a fresh one-shot fx/sparks every 2.5 s, one light dump each at another age; `lightcurve.py`):
  the colours and the sample each fx played give the amplitude the game used. It fits the sample's peaks at
  (1.86 × age − 93 ms) at all 11 ages where the light shows or is off with a non-zero table (e.g. age 133: 1.035 against
  1.073; 200: 0.056 against 0.052; 450: 0.0075 against 0.0075). The factor is the trace running at 54% of real time (dump
  files 4.66 s apart for 2.5 s of game) while the sound clock runs in real time. So the light dhewm3 shows at 67-83 ms is its
  sound clock running ahead, not a shorter lead: the 93 ms lead is in dhewm3 too.
  The mount (`round2\mount\lightlog_before3.txt`, `lightlog_cold.txt`; every DrawLight logged): MakeLight and Animate get
  the same clock (t equals the game time in every row; SetLightColor wasn't exercised: sparks has no fade). Amplitude 0 up to
  age 93, then the sample's peaks (spark_02 at offset 7 ms: 1.4097, the same as the exe's formula on the file). Colour 0 with
  amplitude 1.2-1.4 at ages 87-144: spark_neontable1 is 0 at entries 6-9 (the mount's age 100: amplitude 1.395, colour 0;
  dhewm3 at 100 and 116 off too). On after the light action's end at 0.5 s until its free at 2.5 s: so is dhewm3's
  (`round2\d3\l4`: at age 700 with spark_01, colour 0.0051). Decoding: after a remount, the first cycle's sample was decoded
  within the 93 ms lead (`lightlog_cold.txt`); not guaranteed for slower decodes. Conclusion: no defect found; no change.
- Sparks light, mount curve (spark_01, host, flatgrass), age ms: amplitude / colour r: 0-83: 0 / 0; 100: 1.395 / 0; 150:
  1.273 / 2.152; 200: 0.603 / 0.338; 250: 1.058 / 2.752; 300: 0.578 / 1.013; 350: 0.551 / 0.916; 400: 0.490 / 0.392;
  450: 0.032 / 0.018; 483: 0.074 / 0. dhewm3 curve (one fx per age, the sample named), age: colour r (implied amplitude):
  0 spark_02 off (0); 17-50 off (table 0); 67 spark_08 1.060 (0.654); 83 spark_04 0.203 (0.285); 100-117 off (table 0); 133
  spark_08 0.476 (1.035); 150 spark_04 off (0, sample over); 200 spark_02 0.032 (0.056); 250 spark_02 0.050 (0.019); 300
  spark_01 0.740 (0.422); 350 spark_08 off; 400 spark_02 off; 450 spark_03 0.0043 (0.0075); 483 off (table 0).
- View kick: the mount's offsets for the teleporter equal dhewm3's view_kick to 4 decimals (`fx\cs\kick.cs`). The camera turn
  itself wasn't looked at.
- Multiplayer, all with packages of this package's code (the last, 21:11, is the final code; the timeline comparisons are from
  the 20:51 package, which lacks the light-image, spectrum and client catch-up changes): mounttestingmap host editor + client
  (+ late joiner), alphalabs1. Every func_fx run (7 entities, 6-9 runs each) has the same start times on host and client, and
  samples at equal (start, age) are equal; the startFx teleporter: 25 events at the same ages, 598 samples equal
  (`fx\mp\host_final.jsonl`, `client_final.jsonl`, `fx\mpcmp.py`). Snapshots of what each machine made (`fx\mp\snap_*.txt`,
  final package): host, client and a joiner hold the same lights and models for the same runs, with the same parm 4 (the
  frame each was made at); fades consistent with each one's time; the spectrum light kept off on the joiner. Before the last
  change a joiner made the running sparks' models at its join time and missed their 0.5 s lights (`snap_47508.txt`): fixed by
  running the frames it missed at its first think (`Doom3Fx.CatchUp`); seen fixed on the final package (`snap_39736.txt`
  against `snap_44644.txt`): three sparks runs that had started 0.7-1.2 s before the joiner synced have their lights and
  models with the host's parm 4. Final-package timelines (`hostg.jsonl`, `clientg.jsonl`): same starts for every run; the
  only differing sample per run is the client's first frame at age 0 where the host's is at 17 (and kills a frame early at
  times): the client can't tell an activation at the end of a frame from one before its think. Pictures on a client, no see-through square:
  `sbox.2026.12.07.21.13.59.png` (teleporter bolt and ring in the open), `20.45.49.png` (teleporter at a door). The joiner's
  pictures caught nothing running.
- Cost (editor, flatgrass): 200 looping fx/sparks: fx frames 0.43 ms per game frame; 50 teleporters: 0.04 ms; particle
  update (smoothed) ~0.57 ms; frame 19.9 ms with the 200 sparks (200 shadowed point lights) against 11.2 ms.
- Found and fixed on the way: (1) sparks.prt (aimed) drew nothing: 64 particles and 256 vertices worked out, nothing on screen.
  Round 1 swapped the winding; round 2 read Doom3.exe instead (0x43cb4a, corners 0x43ce29..0x43cf56): right = cross(n, V)
  with V the view axis forward (renderView viewaxis[0], in entity space) and n the strip's direction with its V part taken
  out, normalised; corners previous − right, previous + right, point − right, point + right. ParticleSim used the direction
  to the eye the other way round, so its strips faced away and were culled. Now as the exe (the round 1 swap is gone); the
  quad mesh's index order and culling aren't changed (its view quads already draw right). Seen: sparks draw on flatgrass with
  this code (`sbox.2026.12.07.22.06.54.png`). Not done: the two other aimed effects from both sides against dhewm3, whether
  particle materials are two-sided in the exe, and whether the BFG's close-up streaks are aimed (inferred not: model
  tubes). (2) Activating an entity activated everything bound under it
  (Components.GetAll looks in descendants): triggering a door activated a script's fx bound to it. (3) Spectrum: a light only
  lights surfaces of its spectrum (dhewm3's dump: lights/spectrumlight lit 0 surfaces); MaterialDecl reads `spectrum`, fx
  lights of a non-zero spectrum stay off (they lit the whole room in stripes before).

- (4, round 2) Muzzle flashes drew as two lobes with a wedge missing. Doom3.exe's sprite deform (0x4C2460) writes each
  corner's st: (0,0), (1,0), (1,1), (0,1) at 0x4c26ee..0x4c27b5 (positions middle + left + up, − left + up, − left − up,
  + left − up; nothing else of the vertex), which the shader's SpriteCorner already gives. The cause is elsewhere: a skinned
  model goes through the engine's compute skinning, which packs normals and tangents as octahedral unit directions
  (`core/shaders/passes/frame/skinning_cs.shader`, EncodeTangentSpace), and the surface shader skips its deform under
  D_CS_VERTEX_ANIMATION. So a view weapon's flash was drawn with its own unturned corners, which don't go around
  ((0,1), (0,0), (1,1), (1,0) for the chaingun's), and the game's triangles (0,1,2)(0,2,3): the bow tie. Now a skinned
  sprite or tube surface keeps its own vertices, frames and triangles (ModelLoader). Seen: chaingun and shotgun flashes round
  on flatgrass (`sbox.2026.12.07.21.59.54.png`, `21.59.56.png`, `22.06.24.png`; dhewm3 `round2\d3\s1_out\cg2500.png`),
  machinegun partly hidden by the gun (`22.06.20.png`). Left: a skinned sprite doesn't turn to face the viewer (a view
  weapon's flash is modelled facing the eye); a skinned tube is drawn as modelled. Not seen: pistol, plasma bolt and BFG ball
  again (static models, path unchanged), a world weapon's flash on a client.
- (5, round 2, not fixed) Smoke too dark. cgmuzzlesmoke and cgsmokeandspark stage 0 are textures/particles/barrelpoof,
  `blend blend` (src alpha, 1 − src alpha), vertexColor; the image has alpha (mean 84/255, rgb mean 59). ParticleSim against
  dhewm3's dump at the same tic (`round2\cmp_cg2500.txt`): cgsmokeandspark colour and alpha within 0.012 (positions up to
  1.46 units off on the oldest). dhewm3's muzzle smoke particles: rgb 0.02-0.06, alpha 0.15-0.35 (all four channels fade);
  its impact smoke: rgb 0.15-0.18, alpha up to 1.0. Both stages take the native sprite path: rgb raised to 2.2, alpha as is,
  texture sampled sRGB, blended in linear light. For black smoke the linear blend makes the mount lighter, not darker, than the
  game's gamma-space blend (background 0.8, alpha 0.5: game 0.40, mount 0.59 before tonemapping). dhewm3's own particles layer
  on a 0.8 background (`round2\d3\s1_out\cg2500_particles.png`) shows the chaingun's smoke black at the core (the impact smoke,
  about 15 bullets × 3 particles at alpha up to 1), much as the mount on flatgrass (`sbox.2026.12.07.21.59.56.png`). Not
  established: a same-camera, same-background comparison of the mount; the effect of s&box's tonemapping and exposure on dark
  translucent tones; the additive and quad-path effects the coordinator listed; the shotgun's large dark smoke
  (`22.06.25.png`) wasn't looked into. No change made.

Not done (draws/does nothing)
- Decals (assumed not to show on the mount's surface shader with the engine's Decal; not tried; teleporters and RoE only),
  RadiusPush of shakes, idTeleporter's teleport (hell1), shockwave (RoE's dll not read), fx_collide on moveables (22
  entities), anim frame command `fx` (monsters, cinematics, two map defs), monster fx keys (fx_teleport*, fx_spawn: Phase 5,
  through the startFx native), surfaces with a spectrum (map lights with one not changed), binding to joints of a map's
  animated entities (the whole entity is taken), the DamageImpulse 150 ms throttle, the light radius as a box (a sphere
  here), models named .particle/.ips (not in the paks; what dhewm3 draws for them not looked at).
- attachlight makes no light (as the game); attachentity goes through the model case as in the game and draws nothing (its data
  names an entity). The ModelRenderer path for non-.prt models (Reclassify, model parms) is reached by no fx in base or RoE
  (every such model named is missing from the paks): never run.

Open / differs
- A client's start events can come a frame late or early by its clock (seen: ±17 ms on some runs; samples match).
- Round 2 items not done: multiplayer for sparks (emitter, amplitude, light on a client and a joiner); the regression diffs
  for the shared changes (alphalabs1 doors/movers entity and script traces); the teleporter stripes (dhewm3 pair, whether the
  Doom3LightRecord stays enabled while only the PointLight is off); one editor timeline with the final code; the package
  wasn't rebuilt with round 2's code. Offline harness replays t1-t3 with the final code: byte-identical to round 1's.
- x87: whether the original's extended precision would start 0.2 s delays a frame later than dhewm3 isn't determined.
- Not verified: an fx sound heard or synced on a client; the camera turning from the kick; smallsparks' per-action random
  restarts on clients (each machine rolls its own); RoE behaviour; the shared changes (Doom3Entity.Activate filter, aimed order,
  the frame loop's fx step) against other maps' content beyond what's above.

**Next, first thing (set by the user 2026-12-07 night): environment and GUIs near pixel-identical to Doom 3.**

- **Goal:** a screenshot taken at the exact same position is near identical to the game's, for the environment and for GUIs. It comes before finishing P2, because it belongs to earlier packages (lighting, the surface shader, GUIs).
- **Constraint to balance:** don't re-create what s&box already has in a slightly different form (shaders, code); the more of that, the less likely the mount is accepted upstream.
- **How (proposed, not yet agreed in detail):** same-camera pairs first (doom3-reference-shots and doom3-gui-reference against the mount, lit and fullbright), compared by numbers per region. Each difference is then sorted: a mount defect, fixed; something the engine already provides, configured or used as it is (post-processing, exposure, probes) instead of a parallel implementation; or something only mount-specific code could match, brought to the user as a trade-off before it's built. Starting points: the user's three pairs and the GUI pair in the list below (light reaching surfaces the game leaves dark, colour casts on metal, saturation and contrast, glass haze, GUI layers drawn too strongly, the hand cursor).

- **Benchmark idea (user, same night):** get the plumbing for cutscenes in, alongside a new cutscene tool in the dhewm3 build; cutscenes are largely deterministic and make a good comparison. What the mount would need (to be surveyed, not assumed): the cutscene camera (`.md5camera` through its camera entity: origin, axis and field of view per frame), the script calls that start and end one, the animated entities and their frame commands, and the cuts between cameras. What the dhewm3 tool would need to give: frames at exact game times with a fixed step, the camera's origin, axis and field of view for each, lit and fullbright layers, and the animation and frame of each entity in view. Static same-camera pairs stay the first step, since they need no new plumbing; cutscenes add a moving camera and lit characters.

- **The ideal, per the user (same night): play back Doom 3 demos in the mount and compare**, in the original format or a custom one made for this. Proposed (not agreed): a custom format written by a dhewm3 tool, one record per frame with what the game hands its renderer: the view (origin, axis, field of view, time), every entity drawn (model, origin, axis, joints for animated ones, shader parms, skin, GUI state) and every light (origin, axes or frustum, material, parms), plus the frame's image, lit and fullbright. The mount plays it on the same map by setting exactly that state, so a difference in the picture is the mount's drawing and not its game logic, which cutscenes and live play can't separate. The original demo files, per the user, are a recording of the player's input per tic, with fixed seeds so the game's result is deterministic. So playing one in the mount gives the same pictures only if the mount's whole game (player movement, physics, AI, random numbers) matches the game's tic for tic, which it's far from; the first small difference moves the camera and every later frame stops being comparable. Proposed use of both: the user records a demo by playing; dhewm3 plays it back (deterministic there) and the tool writes the per-frame render-state trace from that playback; the mount plays the trace. Later, playing the input itself in the mount against the same trace becomes the test of game-logic fidelity (first tic where an entity's state parts from the game's). The player belongs with the debugging tools (as `Doom3FxTrace`), not in what goes upstream.

- **What the user settled on instead (same night): the mount mirrors dhewm3 live.** The mount follows things like the camera position from a running dhewm3 in real time; a hotkey takes a screenshot of both at the same moment, with a note from the user on what differs and on what differs only because it's missing or incomplete in the mount (anything with NPCs, for one). Proposed shape (not agreed in detail):
  - dhewm3 side (a tool for the user's dhewm3 agent): each frame it sends the map's name, the game time, and the view's origin, axis and field of view to the local machine; on the hotkey it saves its own frame under a pair number and sends that number.
  - Mount side (a debugging component, not for upstream): on the same map it puts its camera where dhewm3's is each frame, with the player's own view and HUD out of the way; on a pair number it saves its frame under the same number. How the mount receives it (a local socket, a WebSocket, or a file it polls) depends on what s&box lets mount code open: to be checked, not assumed; an editor-side tool is the fallback.
  - **Priority (user, same night): this camera mirror and the notes come first tomorrow**, before the fidelity work it serves and before finishing P2.
  - Transport, read in sbox-public (`engine/Sandbox.Engine/Utility/Web/Http.cs`, `Http.IsAllowed`; not run): `ws`/`wss` are allowed schemes; an address that resolves to loopback is allowed on ports 80, 443, 8080 and 8443 only; a direct IP that isn't loopback and any name resolving to a private range are refused; the editor started with `-allowlocalhttp` allows everything. So with dhewm3 on the same machine a WebSocket server on `ws://localhost:8080` (or 8443) should be reachable from mount code with no switch, and another machine on the LAN is not, short of the switch in the editor. To confirm tomorrow: that `Sandbox.WebSocket` goes through this same check, and that nothing else already uses the port.
  - **The note is a form (user, same night):** it appears on the hotkey, with fields such as summary, description and known deficiencies, "and whatever else might be useful". Proposed further fields: what kind of difference (lighting, colour, geometry, material, GUI, particles, missing content), how bad, and the things filled in by the tool (pair number, map, camera, game time, both image paths). Known deficiencies as tick boxes fed from the reference below plus free text, so a pair can be marked "differs only by what's listed".
  - **A quick reference of current known deficiencies (user):** a short document, all on one page or screen, that the user can look at while judging a pair (NPCs absent, decals, glass on s&box maps, and so on). One line each, grouped; kept current by whoever lands or finds something; the form's tick boxes read the same list, so there's one source.
  - **Further parts, agreed by the user to go in the plan (2026-12-07 night). The first three are built with the mirror itself, the rest as the notes show the need:**
    1. Freeze and time sync: dhewm3 sends its game time and the mount evaluates flickering lights and animated materials at that time; a hotkey freezes both. Without it a flickering lamp makes two correct pictures differ.
    2. Matched view settings: the mirror sets the mount's field of view, resolution and aspect to dhewm3's, hides the HUD and weapon and holds exposure fixed (the agent measured the mount's player camera at about 91° horizontal against dhewm3's 106°).
    3. Saved spots that can be re-shot: every pair keeps its camera, so after a fix the mount re-shoots all of them without dhewm3 running, against the stored Doom 3 images, before and after. The notes become a regression set.
    4. Synced layers: one key switches both sides to unlit, no particles or no GUIs (the dhewm3 tools have these layers), to tell lighting from textures.
    5. What's under the crosshair: on capture both sides report the surface's material and the lights touching it, with colour and radius.
    6. Numbers and a difference image at capture: brightness and saturation per region, a difference picture, and a warning when the two frames aren't aligned.
    7. Mark the spot: a rectangle dragged on the screenshot in the form.
    8. A page to browse pairs: side by side with a slider or flip, filtered by kind and by status (open, fixed, accepted as a known deficiency).
    9. Later, over the same link: world state (doors, light switches, GUI screens) and following map changes.
  - **What the dhewm3 build needs (for the user to hand to the dhewm3 agent).** A proposal: the transport line is unconfirmed until the mount side has connected once, so the port must be a setting.
    - **First version (needed before the mount side can be tested):**
      - A WebSocket server inside dhewm3, listening on loopback only, port from a cvar (default 8080, 8443 as the other candidate; s&box reaches only 80, 443, 8080 and 8443 on localhost), plain `ws`, one text message per event, each a JSON object with a `type`. Several clients may connect; none connected costs nothing. A cvar or command to switch it on and off.
      - `hello` on connect and on every map load: a protocol version, the game (base or d3xp), the map's name as the game names it, the window's width and height, the player view's horizontal and vertical field of view.
      - `view` once per rendered frame while a map runs: the game time in ms, the frame number, the view's origin and its three axes (forward, left, up) in Doom units exactly as the renderer gets them (the eye, after bob and kick, not the player's origin), both fields of view, and whether the view is the player's or a camera's (cutscene, GUI camera). Numbers at full float precision.
      - A capture command bound to a key (and callable by name): it saves the current frame as a PNG at the window's size without HUD, view weapon or crosshair, at that exact game time, under a pair number that goes up by one each time and survives restarts, into a folder set by a cvar; then sends `capture` with the pair number, the image's full path, and the same fields as `view` for that frame. The frame saved must be the frame whose `view` was sent.
      - A freeze command bound to a key: stops game time (entities, materials' time, lights) while the player can still look and move the view, and sends `freeze` with on or off and the frozen game time; every `view` carries the frozen time while it's on.
    - **Second version (after pairs work):**
      - Layers by command and key, each sent as `layer` so the mount follows: lit (normal), unlit (fullbright), no particles, no GUIs. A capture option to save the unlit frame beside the lit one under the same pair number.
      - Under the crosshair, in `capture` (and on request): the surface hit (material name, the entity's name and class or the world, the point and its distance), and every light touching that point: name or number, material, origin, radius or frustum, colour after its material's stages, shader parms, whether it casts shadows.
      - Game settings that change the picture, in `hello`: the light scale, gamma and brightness, the picture's detail settings (specular, bump, shadows), so a pair says under what settings the game's frame was made.
    - **Later:** world state per frame or on change (doors' and movers' positions by entity name, lights on or off with their colour, the page and variables of a GUI the player uses), so the mount's scene can be lined up; a message taken from the mount ("go to this origin and angles on this map") so saved spots can be re-shot in dhewm3 too.
    - What to tell that agent besides: this is for comparing the mount's picture against the game's at the same camera; the mount's side is written here against these messages, so the field names and units it picks should come back as a short document (the skill's text will do).
  - A pair: both images, the camera, the map and time, and the user's note with two lists: differs, and differs because not done in the mount. Notes typed after the capture (a text file beside the pair, or a console command with the text), so the hotkey itself stays instant.
  - Later the same link can carry more than the camera (door and mover positions, light states, GUI state) so that scenes line up further; the demo and trace ideas above stay as notes.

**Package M1, stage 1: the camera mirror, mount side (2026-12-08; committed). Connects, follows and saves pairs; no form yet.**

- **Reviewed by the main session:** both source files read; `dotnet build` 0 errors on net11.0; `landmarks.md`, the sheets of pairs 2 and 4 (packaged) and the marked image of pair 20 looked at: edges of lit surfaces coincide. Everything else below is the agent's word. `Sandbox.WebSocket` raises `OnMessageReceived` from its receive loop without leaving the caller's context (no `ConfigureAwait`/`Task.Run` in `Utility/WebSocket.cs`), so the unguarded queue is taken to be main-thread only; not tested under load.
- **Not tested:** a capture while the camera moves (every measured spot had a still camera; by the engine's code it is right: `CameraComponent.UpdateCameraProjection` draws from the camera's own values once they differ from what was composed, and `SaveCapture` sets them to the capture's view); port 8080; a map change inside one dhewm3 process; the user's F8/F4 keys end to end; the live window's picture (hidden desktop); whether the off-screen render's exposure equals the live window's; multiplayer (the mirror moves only the local camera).
- **What's there.** `IdTech4/Code/Mirror/` only: `Doom3Mirror.cs` (a GameObjectSystem: connection, map check, follow state, captures, plus `Doom3MirrorCamera`, the camera modifier it makes) and `MirrorMessages.cs` (`hello`, `view`/`capture` parsed). No hook in shared code: the engine makes the system for every scene, and the system makes its own NotSaved, NotNetworked object for the modifier. Removing the folder removes it.
- **Switches.**
  - `doom3_mirror 1` turns it on; `doom3_mirror_port` sets the port (default 8080, the user's dhewm3; tests used 8443). Default off: seen as False in a fresh editor session.
  - In a fresh editor session both ConVars are "Unknown Command", like the mount's ConCmds. They worked only after a hotload in that session, and from the packaged game's console. Set them by reflection in the editor otherwise.
  - Off, the system does nothing and creates no object.
  - Losing dhewm3 puts back the camera's exclude tags and ScreenPanels and returns the camera to the player (seen). The inert helper object stays until the mirror is switched off; switching off destroys it.
- **Connection.** `Sandbox.WebSocket` to `ws://localhost:<port>/`, a new instance per attempt, retried every second. Verified with no switch in the editor's play mode and in a packaged game (standalone `sbox.exe`, the Sandbox game, `mount://doom3/maps/game/mars_city1.scene` through a MapInstance): loopback on 8443 connects. Reconnects across dhewm3 kills and restarts and before the port is open.
- **Drain.** The socket callback keeps only the newest `view` string and queues `capture`s; parsing happens once per frame. Seen: 325 to 328 views per 10 s received and applied with no gaps; after a stall of about 2 s, 82 views arrived in one frame and only the newest was used. s&box was never focused and kept receiving at dhewm3's rate.
- **Follow.** A camera modifier ordered last (`int.MaxValue`) sets the composed view to dhewm3's eye: origin and axes put through the worldspawn's world transform (the map's frame under a MapInstance), rotation by `MapEntity.FromAxes` as map entities use, `FovAxis` vertical, vertical FOV `fov_y`. It writes the view back onto the camera component as PlayerController does, because mount code culls and orients by the camera's own transform (`Doom3Gui.IsShown`, particles, sound listener); without that, GUIs near dhewm3's eye were culled. While following it excludes the `viewmodel`, `firstperson`, `player` and `ui` tags (`ui` stops BaseCombatWeapon's crosshair, which is painted onto the camera) and disables every enabled ScreenPanel. A `hello` whose game and map don't match the scene's worldspawn (`Doom3Entity.Mount`/`MapName`) logs a warning, and the camera isn't moved.
- **Capture.** On `capture`, the main camera is set to the capture message's own view, rendered twice with `RenderToBitmap` at `hello`'s size (post-processing on, then off), and put back. Saved in `FileSystem.Data/doom3_mirror/` as `pair_<n>_sbox.png`, `pair_<n>_sbox_nopost.png` and `pair_<n>.json` (raw capture and hello, both maps, image paths, the camera's components, the s&box camera, and whether the mount could read dhewm3's PNG). In Sandbox the post-processing is Tonemapping, DefaultTonemapping, Bloom, Vignette, AmbientOcclusion, Highlight and ScreenSpaceReflections; `_nopost` has none, no tonemapping either.
- **Disk, decided: mount code, with dhewm3 writing into the s&box data folder.** Game code reaches only `FileSystem.Data` / `OrganizationData`; `System.IO.File`/`Directory` gives SB500 "Prohibited API". With dhewm3's `mirror_dir` at `<engine>/data/facepunch/sandbox/doom3_mirror_dhewm3`, the mount read dhewm3's PNG in the editor and in the packaged game. The data root is the game's (`facepunch/sandbox` for Sandbox, in the editor too). Keep dhewm3's folder separate from `doom3_mirror`: dhewm3 numbers from the highest `pair_<n>*.png` in its own folder. If the user keeps dhewm3's default folder, the record still holds dhewm3's path and the offline tools combine the two. An editor-side tool could reach any path but exists only in the editor; not built.
- **Alignment, measured.** Landmarks found in one image (Shi-Tomasi corners) and in the other by normalized cross-correlation of log-gradient patches, sub-pixel, NCC at least 0.80 and a clear peak. Mars City 1, frozen, player view, 1280x720:
  - spot 1, level, toward a far door: 4 landmarks, at most 0.12 px (all on the door; the mount draws the rest of that room black);
  - spot 2, 30° up: 9 across the frame, at most 0.26 px;
  - spot 3, 62° down: 8, at most 0.12 px;
  - spot 4, another eye position: 10 across the frame, at most 0.22 px;
  - similarity fits: scale within 0.0003 of 1, rotation under 0.05°;
  - packaged game, MapInstance offset (1500,-700,120): 4, at most 0.16 px. MapInstance resets its rotation, so a turned map was tested by a parent turned (7,35,-4) and a replayed pair: the same 9 landmarks;
  - intro camera (fov 86 x 55), near pillar against far tower: at most 0.17 px;
  - GUI text on the intro's monitor: up to 2 px, mostly upward: GUI text layout, not the camera; not chased.
- **Seen in the pairs, not chased:** the mount draws much of Mars City 1's start room black where the game lights it; a door slab beside the reception window is in another position; with the MapInstance moved after load the lighting fell apart (guess: light records hold world positions) and in the packaged, offset run most surfaces were black; GUIs run on the mount's own clock.
- **Traps.**
  - Systems are made at scene creation, so new system code needs a new play session.
  - `firstperson` added to the camera's exclude tags is removed again by something else each frame (`viewmodel` and `player` hold).
  - The ConVar's console default reads True after a hotload.
  - Pair numbers are dhewm3's: a dhewm3 folder whose counter restarts silently overwrites the mount's older pairs.
  - dhewm3 writes `dhewm.cfg`, `dhewm3log.txt`, `imgui.ini` and the key files in the user's folder even with `fs_savepath` elsewhere: copy the configs before a run and put them back after.
- **dhewm3 side, for its agent.** Two `mirror_capture`s in one tic give one capture. `g_skipMapLogic 1` / `maplogic 0` don't stop Mars City 1's intro cameras; the player view comes back at 92.8 s. `mirror_freeze` stops the trace clock, so one frozen spot per run. `setviewpos` z is the eye height.

**Package M1, stage 2: the note form and the pair record (2026-12-08; committed). dhewm3's picture over the socket (its protocol 2), pair folders, the form with the user's region boxes. The user asked for a development tool, not a polished one.**

- **Reviewed by the main session:** build 0 errors; `MirrorPairs.cs` read; the socket size, the chunk copy and `Input.Suppressed` checked in `Doom3Mirror.cs`; the editor screenshot of the form with two boxes looked at (layout, tick boxes from the list, boxes on both pictures). The rest is the agent's word. Nobody has used the form with a real mouse and keyboard: the agent drove it by calling its methods.
- **What's there.** Still only `IdTech4/Code/Mirror/`:
  - `Doom3Mirror.cs`: one ordered queue for everything but views (`capture`, `image`, binary chunks, `image_end`, `error`, disconnects); pictures put together per capture; pair folders; the form's object; F7 and `doom3_mirror_notes` open the list; `doom3_mirror_form 0` stops the form opening on each capture; a connect attempt unfinished after 15 s is given up (attempts hung after hotloads; cause not found).
  - `MirrorMessages.cs`: `hello.send_image`, `image`.
  - `MirrorPairs.cs`: pair folders and records.
  - `KnownDeficiencies.cs`: reads the list.
  - `Doom3MirrorForm.razor` + `Doom3MirrorForm.cs`: the form; its styles are inline in the dll (a packaged mount ships no `.scss`).
  - `MirrorRegions.cs`: the boxes (`MirrorRegion`, `MirrorPictureView`) and the annotated copies.
  - `KNOWN_DEFICIENCIES.md`, moved here from `IdTech4/` (see the list, below).
- **dhewm3's picture.** The socket takes messages up to 2 MiB; 1 MiB chunks would fill a 1 MiB buffer exactly, and the engine's receive loop throws on a full buffer. Chunks are copied out of the socket's pooled buffer at once, put together in order on the main thread, checked against `image`'s byte and chunk counts, and written as `dhewm3.png` in the pair's folder.
  - A capture is rendered and its record written at once with the picture "waiting"; the record is finished on `image_end`, on `error` `what: image` (then the path is tried), on a disconnect or when the mirror stops.
  - With `send_image` false or protocol 1, the picture is copied from `capture`'s path when that's inside the data folder, else the record keeps the path ("path only").
- **Pair names.** `FileSystem.Data/doom3_mirror/pairs/<NNNN>_<yyyyMMdd-HHmmss>/` holds `pair.json`, `dhewm3.png`, `sbox.png`, `sbox_nopost.png`, and `*_annotated.png` when there are boxes. The number is one more than the highest folder on disk at save time. The editor and a packaged Sandbox game share the folder and kept counting (0013 from the editor, 0014 from the packaged game). dhewm3's pair number and path are fields (`dhewm3_pair`, `dhewm3_image_path`). Stage 1's flat `pair_<n>*` files are left alone and not listed.
- **The record** (`pair.json`, version 2) holds stage 1's fields plus `id`, `number`, `folder`, `time_ms`, `player_view`, `frozen`; `dhewm3_image` (status `received`, `waiting`, `incomplete`, `never arrived`, `copied`, `path only` or `refused`, with counts); and `note`, null until saved: `summary`, `verdict` (`same`, `only known`, `new`), `known_deficiencies` (heading, label and the line's text, so an old note still reads right after the list changes), `new_differences`, `kinds`, `severity`, `areas` (3x3), `description`, `regions`, `known_list`, `annotated_images`.
- **The form.** A ScreenPanel on the mirror's own NotSaved, NotNetworked object; the panel hiding skips it. Captures render without UI; with the form open the saved pictures had no form in them (seen).
  - **Opening.** On each capture. Once something has been typed, a new capture only adds to the "without a note" list. F7 or `doom3_mirror_notes` opens the oldest pair without a note, or the list. The list can also show noted pairs, to edit them.
  - **Pictures.** Side by side, above each other, or flipped one at a time, with or without post-processing.
  - **Input.** While open, the panel takes keyboard focus and `Input.Suppressed` is set every frame at StartUpdate. Seen as state only.
  - **Closing.** Closing without saving leaves the pair in the list.
- **Boxes (asked for by the user during the stage).** Drag on either picture to draw a box; drag a box to move it, or its lower right corner to resize it. Each box shows numbered on both pictures at the same place and has a comment, "about" (dhewm3, mount, both), an optional known-deficiency label, and Delete. Stored in `note.regions` in the picture's own pixels with `image_width`/`image_height`; reopening a pair shows them. On save, `dhewm3_annotated.png` and `sbox_annotated.png` are written with the boxes burned in; the saved pictures stay untouched.
- **The deficiency list: one markdown file, in the mirror's folder.** A packaged mount ships only its dll and compiled assets, so the markdown can't ship. In the editor the project's `Code` folder is mounted at the root of `FileSystem.Mounted` (the repo root isn't), so `Mirror/KNOWN_DEFICIENCIES.md` is read there, fresh each time the form opens. The editor then leaves a verbatim copy in `data/doom3_mirror/known_deficiencies.md`, which the packaged game reads (seen). Not handled: a packaged game on a machine where the editor never ran shows no tick boxes.
- **Moving camera, measured.** Mars City 1, 1920x1080, each picture 6,222,923 bytes in 6 chunks; all 11 `received` pictures byte-identical to dhewm3's files (SHA-256). Turning pairs (rate = angle between successive forward vectors):

  | pair | turn rate | landmarks | worst | fit |
  |---|---|---|---|---|
  | 0009, 62° down, editor | 28.3°/s | 8 | 0.18 px | scale 0.99976, rotation −0.0007° |
  | 0014, same spot, packaged | same trace input | 7 | 0.18 px | scale 0.99977, rotation −0.001° |
  | 0007, 30° up | 26.1°/s | 3 | 0.65 px | |
  | 0008 | 26.1°/s | 3 | 1.33 px | 2 others at 0.01 |
  | 0004 | 59.6°/s | 1 | 0.16 px | |

  No frame lag visible while turning; 0007 and 0008 weren't looked into. Walking gave 0 landmarks, so translation is untested. The intro camera was still at 6, 25 and 45 s.
- **Other tests, seen.** `mirror_sendImage 0` gives "path only" (capture folder in scratch; the copy branch didn't run). dhewm3 quitting one tic after a capture with 1 KiB chunks: 255 of 6078 chunks arrived, the pair saved as `incomplete`, the mirror reconnected. Form filled, saved, save-and-next, closed without saving, reopened, in editor and packaged game. Boxes drawn, moved, resized, deleted.
- **Not tested.** Real mouse and keyboard; F7 itself; `error` `what: image`; protocol 1; the 15 s give-up; port 8080; map changes; multiplayer; the user's own workflow. A capture and a disconnect in the same frame use the screen's size (`hello` already null). The "Pairs without a note" button throws away a note being typed, with no warning.
- **Shortcuts.** Resize from the lower right corner only; a box's deficiency chips show only while it's selected; Delete also selects the row; the Boxes section is low in the scrolling column; side-by-side pictures about 650 px wide at 1080p (840 above each other); no undo.
- **Traps.**
  - An inline stylesheet is cached by its key: the key carries the CSS's hash, or a hotload keeps the old styles.
  - Opening a pair swaps its textures; the picture views take the new ones only at the next rebuild.
  - The editor's play scene can run an older hotload copy of the system than the newest loaded assembly, so setting ConVars by reflection on the newest assembly does nothing. Take the type from the scene's systems.
- **Left behind by the tests.** 14 test pairs in the live `data/facepunch/sandbox/doom3_mirror/pairs/`.
- **For the user to decide:** where `KNOWN_DEFICIENCIES.md` lives (here, read live in the editor, or back in `IdTech4/` with no live read); whether the form opens on every capture by default; side by side or above each other as the default.

**Package M1, stage 3 (next):** time sync from `time_ms` (GUIs, particles, materials), freeze, re-shooting saved spots (hold the camera a frame before rendering; own names). Re-shooting without dhewm3 now exists (`doom3_mirror_reshoot`, package F1).

**Fidelity work from the user's first notes (2026-12-08, 22 pairs on Mars City 1), in order:** F1 scene darkness; F2 brightness of the same lights (start room) and faceted shading (0003, 0006, 0018, 0019, 0022); GUI animations running backwards (0009, 0012, 0020) and cursor blink (0011); light shape (0013 ceiling lit, 0002 fan shadow), light-image scrolling, `parallel` lights; GUI outlines, cut-off and misplaced text (0004, 0007, 0016, 0023); the video disk's missing disk (0010). Added by the user after F1: 0001's fog lacks the game's slight orange tint (hangar fog light_5254 is `start_off`, black in the mount; F2 traced it: the intro cinematic camera turns it on at 51.5 s with colour (0.1, 0.03, 0), and the mount has no cinematic cameras, so this waits for Phase 6). **Scope set by the user during F3 (2026-12-08):** finish F3 (shadows), the backwards GUI animations and cursor blink (0009, 0011, 0012, 0020), and the GUI layout items (0004 white outline, 0005 dots, 0007 cut-off text, 0016/0023 text position and squish), the video disk missing its disk (0010), light shape (0013's lit ceiling, 0002's rotating fan shadow, light-stage texture matrices), `parallel` lights and the LightWave normal rule, then go back to Phase 2. Nothing from the notes is parked. Added by the user during F6, package F8 (queued): the sky's seams show and it doesn't join up. The user's screenshots (`...\images\21.png`, `22.png` in this session's folder) show a hard vertical edge between two different views of the Mars landscape, and a straight-edged colour jump in the plain haze; old screenshots show it too. Suspects: the cube faces' order, turns or flips as the mount builds them (`cameraCubeMap` / `_px`…`_nz` names versus s&box's cube face order), or per-face colour. Compare with dhewm3 looking along each axis and across each edge. Added by the user during F6: an airlock's light doesn't change colour, red on both sides (Mars City Underground, `game/mc_underground`; given to F6). Added by the user during F3: some surfaces let light through from behind (through the backface) where the game shadows them; no locations given; passed to F3.

**Package F1: scenes far darker (and in places brighter) than Doom 3 (2026-12-08; committed). Root cause: point lights lit from their origin instead of origin + `light_center`. Plus `doom3_mirror_reshoot`.**

- **Reviewed by the main session:** the diff of `Doom3LightRecord.cs` and `MapLoader.cs` read (the shader takes its light direction from the point the engine light sits at); build 0 errors; sheets of 0001 and 0014 looked at (0014's panel now close to the game; 0001's floor and stairs lit, still darker than the game). The rest is the agent's word.
- **Cause.** Since 75e6b1e5 (2026-12-03) the light record's last texel, which the surface shader takes the light direction from, held the entity's `origin`; the engine light (shadows) sat at `origin + rotation * light_center`. The game lights from the moved point too: dhewm3's light dump (`doom3-reference-shots`, `lights=1`, pair 0001's camera) gives every point light's `global_light_origin` as `origin + center`, turned by the light's rotation (light_5258, yaw 90: center (-84,0,124) → offset (0,-84,124)); parallel lights get `origin + center * 100000`. Mars City 1's hangar fill light_5253 has its origin at z −172, under the walkway, and its centre at z 696: lit from the origin, every up-facing surface was black. Elsewhere the same mistake lit faces the game leaves dark (0014's panel hotspot, 0015's and 0021's walls). The older note "lighting comes from the origin; light_center doesn't move it" (2026-12-02, from Doom3.exe) was wrong; the disassembly wasn't redone.
- **Not the fog lights.** The origin texel predates the fog pass by three days. The pass does darken 0001 a little (hangar fog light_5254 is `start_off`: black fog, distance 6000, as in dhewm3's dump): mean 7.3 → 9.0 with it off after the fix, game 14.9. Whether the game's fog had faded in by the capture time wasn't traced.
- **Code.** `Doom3LightRecord.cs`: `Data(…, lightOrigin)` writes the point the light lights from; `WorldData` passes the object's `WorldPosition` (origin + turned centre for point lights, the origin for projected ones); the planes stay about the entity's origin. `MapLoader.AddLight`: static records get `go.WorldPosition`. `surface.shader`: comment only. `Mirror/MirrorReshoot.cs` (new): `doom3_mirror_reshoot <pair number or folder> [label]` checks the scene's map against the record, holds the main camera at the capture's view for 3 frames, hides the player's tags and ScreenPanels, renders with and without post-processing at the record's size, and writes `data/doom3_mirror/reshoots/<pair>_<label>.png`, `_nopost.png` and `.json`; never touches the pair folder. Game time isn't synced. Re-shooting 0001 reproduced the saved `sbox_nopost.png` to 0.1 per grid cell.
- **Before/after** (no post-processing, mean luminance; "cell" = mean |mount − game| over a 4x3 grid; each set in a fresh editor session):

  | pair | game | before | after | cell before | cell after |
  |---|---|---|---|---|---|
  | 0001 hangar | 14.9 | 5.9 | 7.3 | 9.1 | 7.6 |
  | 0014 panel | 32.4 | 51.3 | 29.2 | 23.0 | 3.3 |
  | 0015 | 44.2 | 57.1 | 48.2 | 14.6 | 8.8 |
  | 0021 lounge | 22.7 | 37.8 | 23.7 | 16.7 | 4.4 |
  | 0005 | 50.1 | 64.6 | 57.8 | 15.1 | 10.2 |
  | 0012 | 70.6 | 75.4 | 68.4 | 20.5 | 9.4 |

  0001's floor cells went from 0.8/1.3 to 11.4/15.3 (game 16.1/33.4 at 97.7 s; 10.6/21.6 in a scriptless dhewm3 shot at 1.45 s, when the light image's scroll has barely moved).
- **Worse after the fix, a separate cause (next package):** start-room and other pairs, game / saved / after: 0002 17.5 / 11.9 / 8.5; 0003 28.8 / 17.6 / 13.8; 0017 20.7 / 16.3 / 16.0; 0019 6.0 / 2.4 / 2.3; 0022 25.0 / 21.6 / 19.9. dhewm3's dump at 0003's camera lists the same lights as the mount, at the same points: nothing is missing, so the same lights come out too dim: the shading maths (colour as pow(2c, 2.2), the shader's gamma handling, the falloff images).
- **Still different, not fixed:** light-stage texture matrices ignored (`lights/cloudscroll2`'s scroll doesn't move); light_5262 and light_5351 are `parallel` in the game, point lights in the mount; normal lights ignore `light_origin`/`light_rotation` (known); 0021's shadow shapes differ; Sandbox's post-processing halves dark scenes (0001: 5.9 without, 2.8 with), for the user to decide.
- **Seen, unexplained:** one contaminated shot of 0001 (after a hotload, lights toggled, an older engine build) came out at mean 15.1, close to the game; not reproduced.
- **Regression checks:** 0005 and 0012 moved toward the game. Bound lights' records read (origin + centre, planes about the origin); not rendered on a swinging lamp. Flatgrass not run (the change only touches Doom 3 light records). Fog pass unchanged.
- **Untested:** the reshoot command typed in a console, in a packaged game, and whether the 3-frame hold brings GUIs and particles along.
- **Traps.** `run_csharp` must take the reshoot type from the play scene's own assembly after a hotload. `GetAllComponents` skips disabled components; walk `GetAllObjects(false)` with `FindMode.EverythingInSelf` to toggle them. After a shader edit the editor may log "Resource header version 7, expected 12"; combos still compiled at run time.

**Package F2: the same lights too dim, and faceted models (2026-12-08; committed). Partly solved.**

- **Fixed:** ASE models without vertex normals now get smooth normals, as the game draws them (the cones in 0006 and the toilets in 0018/0019).
- **Found, not fixed:**
  - 0003's dark bioscanner: its LightWave vertex normals differ from the game's. No smoothing rule found fits all the models tested, so `Lwo.cs` is unchanged.
  - 0001's missing orange fog: script state, because the mount has no cinematic cameras.
  - `noselfshadow` isn't honoured.
- **Not diagnosed:** Part A on 0002, 0017, 0019's floor, 0022 and 0003's left half. The light maths is unproven either way: it was cleared only for the one light on the bioscanner.
- **Reviewed by the main session:** the diff of `Ase.cs` and `Geometry.cs` read; the 0019 sheet looked at (toilet smoother, bowl still dark). The zero normal reaching `MapLoader`'s area probe only makes that last-resort probe test the vertex itself. Every other number below is the agent's.

- **Method: one light at a time, on both sides.**
  - dhewm3: `+set r_singleLight <light_def> +set r_shadows 0` (and `r_skipBump 1` for flat bump maps), passed on the command line. These are the engine's own cvars. Light_def numbers come from the `lights=1` dump.
  - Mount: every other engine light off, and the kept light's shadows off.
  - Pair 0003, light_4767 (`squareishlight`) alone: game 15.0, mount 9.5 mean.
  - The loss sat in sharp-edged black bands. Hiding func_static_5105 showed every band is on `bioscanner.lwo`: its pole and ribbed panel are model texture, not wall.
  - With the bump map flattened on both sides, the game still lit the pole and the mount didn't. So the vertex normals differ. The light, its images and the colour maths are not the cause on this model.
  - `r_showTangentSpace` works in the capture build. Its colours carry the texture, so it wasn't used for numbers.

- **LightWave normals: the open question.** Offline ray casts of the LWO at its entity's origin and rotation, against the game's flat-bump single-light picture (`tools/lworay.py` in the F2 scratch: correlation of N·L × projection × falloff with game lit/fullbright).

  | model (pair, SMAN) | mount's rule (split at texture seams) | smoothed by position across seams | other results |
  |---|---|---|---|
  | bioscanner (0003, 0) | 0.47 | 0.69 | flat 0.46; creases at 30-89° 0.47-0.57; crease at 120° 0.69 |
  | comrack (0022, 80; light_4959 alone) | 0.96 | 0.77-0.88 | flat and every crease up to 89° also 0.96 |
  | compcart (0012, 89.5; light_4791) | 0.677 | 0.680 | crease at SMAN+1° 0.681; flat 0.45 |

  - The bioscanner needs smoothing across texture seams and creases of over 90°. The comrack must keep its 90° box edges.
  - Tried in the mount, then reverted:
    - Smoothing every LWO by position: fixed 0003 (cell 15.6 → 13.5), broke 0022's comrack (5.1 → 8.8).
    - A crease at SMAN: flattened 0012's rail.
    - Smoothing only SMAN-0 surfaces across seams: fixed 0003 (→ 13.3), but darkened the door frames, which are also SMAN 0. In the pixels it changed, the error went from 21.9 to 37.4 on 0015 and from 8.4 to 18.5 on 0001.
  - Cross-seam smoothing also helped in places: 0017's changed pixels went from 16.0 to 7.5, and 0012's cell from 9.5 to 5.2 with every LWO smoothed. The door frames were judged from bump-mapped pictures only, so tangents are confounded there. Only the bioscanner and the comrack had flat-bump tests.
  - Both the bioscanner and mcdoor2frame have UVs only in `VMAD` maps named per surface; the comrack and compcart also have a `VMAP`. That doesn't separate the bioscanner from the door frames either.
  - Real seams, not float noise: 206 of the bioscanner's positions keep several UVs even at a 0.05 tolerance.
  - The method is weak on the bioscanner itself: the mount's own normals predict the mount's picture at only 0.39.
  - Next: the same flat-bump test on `mcdoor2frame.lwo`, plus the tangent frames. The bioscanner is renderbumped, so its look depends on the game's tangents too. Or read Doom3.exe's LWO-to-surface code (allowed) instead of fitting rules.
  - 340 of the game's 716 LWO files have a SMAN-0 surface. Don't change the rule on three samples.
- **ASE (the fix).**
  - cone.ASE, toilet.ase, tippy_toilet.ase, turinal.ASE and urinal2.ase are among the 22 of 168 ASE files with no `*MESH_VERTEXNORMAL`.
  - The mount gave each triangle its own normal (faceted). Now their normals come from the triangles, smoothed by position (the path `Surface3D.BuildFrames` already had).
  - Seen: the cones (0006) now look like the game's. The toilet (0019) is far smoother; its bowl is still dark (not looked into), and the game keeps a crease at the toilet's front that the mount now smooths. Smoothing groups aren't read.
  - Code: `Formats/Ase.cs` gives a corner without a file normal zero; `Formats/Geometry.cs` `BuildFrames` uses the position-welded normal where the normal is zero.
- **Before/after** (no post-processing; mean luminance; cell = mean |mount − game| over 4x3). Before is a fresh play session on the old code (engine 26.12.08-36070c4); after is a fresh editor on the ASE-only code. Steam updated the engine to 26.12.08-ace0d88 in between. The pairs the change can't touch moved by 0.1 at most.

  | pair | game | before | after | cell before | cell after | changed pixels: error to game before → after |
  |---|---|---|---|---|---|---|
  | 0001 | 14.9 | 7.3 | 7.3 | 7.7 | 7.7 | 284 px, 17.3 → 8.9 |
  | 0002 | 17.5 | 8.2 | 8.5 | 9.4 | 9.1 | GUI screens and fan (time), not ASE |
  | 0003 | 28.8 | 14.0 | 14.0 | 15.6 | 15.6 | 438 px |
  | 0005 | 50.1 | 57.9 | 58.0 | 10.4 | 10.3 | 13851 px, 23.2 → 29.9 (not attributed; GUIs and particles run on the mount's clock) |
  | 0006 | 20.2 | 16.6 | 16.9 | 4.8 | 4.5 | cones: 36.3 → 14.3 |
  | 0012 | 70.6 | 68.6 | 68.6 | 9.5 | 9.5 | 38.5 → 37.0 |
  | 0014 | 32.4 | 29.0 | 29.3 | 3.5 | 3.2 | 5.7 → 5.0 |
  | 0015 | 44.2 | 48.2 | 48.2 | 8.8 | 8.8 | 42 px |
  | 0017 | 20.7 | 16.0 | 16.0 | 4.7 | 4.7 | none |
  | 0018 | 18.6 | 12.8 | 13.3 | 5.9 | 5.3 | washroom models: 33.6 → 5.4 |
  | 0019 | 6.0 | 2.3 | 2.6 | 3.7 | 3.5 | toilets: 18.2 → 6.8 |
  | 0021 | 22.7 | 23.7 | 23.7 | 4.4 | 4.4 | 222 px |
  | 0022 | 25.0 | 19.9 | 19.9 | 5.1 | 5.1 | 1423 px, 24.3 → 13.1 |

  F1's gains on 0014 and 0021 hold. The 22 ASE files without normals: washroom bsink, clamp, dryer, soap, tippy_bsink, tippy_toilet, toilet, tp, trashcan01, turinal, urinal2; filler cone, monitor, pc1, phone; base/misc emerlight, fireext; camera01, cannister, morgue/mlight; seneca reactorspinner and reactortube. The boxy ones (monitor, pc1, phone, dryer, soap, emerlight, camera01) may now be over-smoothed if the game reads smoothing groups. Only the cones and toilets were compared.
- **Shadows: the largest Part A lead, sized, not diagnosed.** All engine lights' shadows off:

  | pair | game | after | no shadows | cell after | cell no shadows |
  |---|---|---|---|---|---|
  | 0002 | 17.5 | 8.5 | 17.1 | 9.1 | 7.8 |
  | 0003 | 28.8 | 14.0 | 24.3 | 15.6 | 11.0 |
  | 0017 | 20.7 | 16.0 | 17.0 | 4.7 | 3.7 |
  | 0019 | 6.0 | 2.6 | 2.6 | 3.5 | 3.4 |
  | 0022 | 25.0 | 19.9 | 20.9 | 5.1 | 5.1 |

  - In 0002 and 0003, the mount casts far more shadow than the game. Some of 0002 overshoots without shadows: the fan corner goes to 19.7 against the game's 3.0, because the game's fan shadow is the light's rotating image.
  - Next: compare per light the dhewm3 dump's `shadow`/`shadow_local` casters with what casts in the mount: `noshadows` / `noselfshadow` materials, the entity key `noshadows`, models around their own light.
- **Measured, not fixed:**
  - **0001's orange fog: script state.** doom3-entity-trace (maplogic 1): hangar fog light_5254 goes on at 51.5 s with colour (0.1, 0.03, 0), distance 6000; its mover lifts it from z −1072 to −752 between 93 and 98 s. It is `target2` of the intro camera `marscity_cinematic_cam_6`. The mount has no cinematic cameras (Phase 6), so the fog stays black. With `Doom3Light.On()` called by hand, 0001 went from 7.3 to 10.8 mean, cell 7.7 to 4.3: the largest share of 0001's gap measured.
  - **`noselfshadow`** (the bioscanner's material) isn't read, so the model shadows itself. With the bioscanner casting no shadows (on the smoothed-normals build), 0003's cell went from 13.3 to 11.3. The engine's shadow maps can't exclude a model's own shadow: turning the model's shadows off loses its shadow on the wall; the other way is a parallel shadow path. For the user.
  - **0019's floor** is black in the mount and visibly lit in the game. Its only light, light_5364, hangs on a swinging lamp's joint, and re-shoots aren't synced in time, so this may be the lamp's phase. Not looked into.
  - **Light-stage texture matrices:** not implemented, not measured.
- **Not done:** a Doom 3 model on flatgrass under an s&box light (the user's original report; the "specular highlights show triangles" item below is unchanged); tangent frames against the game's.
- **Traps:**
  - `r_singleLight` takes the `light_def` index from the dump.
  - Model caches may survive a play restart (untested: the editor was restarted every time after loader changes).
  - Every `+set` of an archived cvar ends up in the user's `dhewm.cfg`. Restore it after each run, not after a batch.
  - Bioscanner texture looks like wall: hide the models before blaming a wall.

**Package P2, the rocket explosion (2026-12-10; committed). The haze draws and bends as the game's; the particles already matched particle for particle. P2 is done apart from burn decals.**

- **Reviewed by the main session:** the diff read (`Doom3ParticleMesh` grabs the frame for a stage that reads the screen, bounds include the depth-hacked place, `Doom3DepthScale`; the shader divides the haze depth by it); built offline (0 errors); `p2f\sheets\rocket_lit_game_before_after.png` looked at. My reading: the haze now shows, but the mount's cloud is still visibly larger and paler (pinker, less saturated) than the game's compact red fireball at 33–133 ms; the agent puts that on the settled 1.5 exponent (its 2.2 diagnostic, `exponent_diag.png`, brings size and saturation close). Everything else is the agent's; scratch `p2f\`.
- **Particles match:** dhewm3 dumps at 33/83/133/233/433 ms after the detonation against the mount's `ParticleSim` at each dump's time, parms and seed (offline harness `p2f\prt\`): all 5 stages, every particle, position and size 0.000, colour within 1/255, angle 0; a fireball particle within 1 px in the editor. Trap: the dump prints parm 5 to 4 decimals, so the seed must be searched (`(k+0.5f)/32767` sits on the truncation boundary).
- **Heat haze never drew, fixed:** stage 4 is `textures/sfx/vpring3` (`heatHazeWithMaskAndVertex`, magnitude 10, size 1→400 over 0.4 s; grenadeexplosion has it too). `Doom3FrameCopy` grabs into the camera command list's attributes, which a `SceneCustomObject`'s `Graphics.Draw` doesn't see, so the copy-size check failed and the stage drew nothing. A quad stage whose material reads the screen now grabs the frame itself just before drawing (`Graphics.GrabFrameTexture`, scope `Doom3ParticleMesh.Grab`).
- **Haze ~1.6× too strong, fixed:** the depth hack pulls the quads toward the eye and the haze measured that depth; the shader now divides by `g_flDoom3DepthScale` (set per draw). Frames with the depth hack at 100 and 300 are the same.
- **Streak lines:** the fireball sprites (stages 0 and 3): hard cuts against the floor trim and door, the image's faint rays lifted by the exponent, and the explosion light on the trim; dhewm3's particles-only frames show the same straight cuts; the 16 aimed smoke strips are ≤34/255 alpha at these ages.
- **Tried and reverted:** haze x from the normal map's alpha (a dark hole where dhewm3 shows a bright disc); sRGB-exact sprite encoding (dims faint added edges everywhere, reopening the exponent).
- **Also changed:** rocket and grenade explosions gain the haze; the plasma ring bends slightly. Any particle stage that reads the screen does one full-view copy per draw while visible (cost not measured); the bounds change applies to every quad stage of a depth-hacked decl.
- **Open:** the haze's draw order is the engine's (here the fireball does get bent, as in the game); on maps with fog lights the particle haze draws before the fog pass; vpsphere/vppinch's x channel unsettled; no multiplayer run (nothing networked changed). **For the user:** the sprite path encodes for a 2.2 power where the engine decodes sRGB (a sprite covers ~11% more pixels than the same particle as a quad); exact encoding would dim faint added edges (5/255 alone on black: ~9 instead of 18). The collision size (the 7-unit deeper detonation) is still open.

**Package P2 close-out, round 3 (2026-12-10; committed, P2 not finished: specular triangles and the rocket explosion's look are left, burn decals later).** Multiplayer passes on the new package; explosion lights fixed at their detonation point on clients; a joiner no longer keeps a dropped weapon's world model; the rocket launch point follows the holder's eye; idle allocations in mount code down to ~1.5 KiB/frame.

- **Reviewed by the main session:** the diff skimmed (15 files, +559/−107); built offline (0 errors). Everything else is the agent's; scratch `p2e\` (`sheets\`). Packaged mount built from 875cdfe1 plus this diff.
- **Incident:** a GPU device loss (TDR, "The GPU didn't reach Graphics … in 20 s", 17:35:26) came from the agent running three s&box instances on the hidden desktop at once (host editor on its third map load, client, late joiner). After it: at most two instances, the client closed before a joiner starts, a fresh host per map sequence.
- **Multiplayer (17:11 package and later):** a client's own muzzle flash and light pass; tone mapping on a client matches the host (13.7/2.3 vs 13.6/2.6, the map's Linear volume on every machine); no teleporter stripes on a client; a host rocket passes on a client (on a joiner once failed, once passed); the locked door team stays shut on both (the client's `Locked` never changes but only the host reads it); smoke after a map change on both (33 particles each). **Fixed:** the explosion light was a component on the networked projectile, so a client drew it along the last 90 units of flight during its brightest 0.2 s; it's now on its own child at the detonation point. **Fixed:** a late joiner kept the host's dropped weapon's world model (`Doom3Weapon.OnDestroy` removes it). The scripted map reload left the client without a player (the test project's spawn path).
- **Rocket launch point, fixed:** first person already matched the game (eye + (2.77, 28.52, −10.45) vs dhewm3's (2.89, 28.53, −10.34)); round 2's offset came from `GameBarrel` following the view model, which follows a held or third-person camera; it now builds from the holder's eye. **Explosion look, not fixed:** a larger, paler cloud with visible light streak lines (inferred: the 16 aimed smoke strips) and no heat-haze ripples (`item3_rocket_streaks_game_mount.png`).
- **Allocations, fixed:** idle main thread p50 25–27 → 1.5 KiB/frame. `Doom3LightCull.Shape` 2.8–3.0 MiB/2 s → none (lights bound to movers were rebuilt from scratch every frame; their areas not re-checked); `Doom3Light.Draw` (a closure in `Initialize` before its early return) → none; `Doom3Projectile.OnStart` under plasma fire 2.8 MiB → none (bolts share one material per decl and carry their parms on the renderer; live materials in 2.5 s 48 → 10); the 191 bound-path materials whose conditions read parms alone bind only those conditions and rebuild only when a condition flips (`epd_emlight` had rebuilt ~40×/s idle); the 26 whose conditions read parms plus time stay fully bound (unbinding broke the chaingun flash); `LiveMaterial.Update` idle 0.3–0.5 MiB → none, plasma 0.73 → 0.42. Also removed per-frame allocations in `Doom3TranslucentDraws.Look`, `MoverPhysics`, `RunFx`, `Doom3Ammo`, `FxEntity.NextKill`, `Doom3ShaderParms.Draw`, `MaterialDecl.HasParms`, the particle delegate. Plasma fire p50 45.5 → 12.5 KiB/frame (left: ~0.3–0.7 MiB of strings in the weapon tick). The weapon sound RPC's allocation isn't in mount code. New scopes `Doom3LightCull.Keys`, `Doom3Weapon.Sound`.
- **Shadows:** muzzle-light shadows can't be seen from the eye in either game (the light is at the eye); explosion-light shadows cost nothing measurable (GPU busy 1.471/1.496/1.493 ms off/on/off after a first-load stall), so kept.
- **Left:** specular triangles: **the user reports it no longer shows after the recent rounds (2026-12-10); closed, cause not identified**; the rocket explosion's look per particle at equal ages; the moved lights' areas after the Shape rewrite; a joiner tone shot without the physgun in view; burn decals (later). **Decided by the user (2026-12-10):** muzzle-light shadows stay. On the incident: the user was also playing heavily modded Skyrim at the time; rather than a hard limit on instances, test instances turn their graphics down as more are open.

**Package P2 close-out, round 2 (2026-12-10; committed, P2 not finished). Doom 3 maps get linear tone mapping (the user likes it) and exact sRGB conversion, so smoke and dark rooms are as bright as the game's; explosion lights; parms as material attributes for most materials; team locks; muzzle shadows.**

- **Reviewed by the main session:** the diff read in part (`MapLoader.AddTonemapping`); built offline (0 errors); `p2d\sheets\item1_smoke.png` looked at (game | before | now on Alpha Labs 1, then flatgrass before | now: the room and the smoke now read like the game's; flatgrass unchanged in look). Everything else is the agent's; scratch `p2d\`. No package built; multiplayer not run.
- **Smoke barely visible, fixed:** not lighting (barrelpoof is drawn by the native sprite path, unlit and unfogged; the flatgrass blue is the sky through dark translucent smoke). Cause: Sandbox's default tone mapping (`DefaultTonemapping`: AgX, auto exposure 1–3) maps linear 0.003 → 1/255 and 0.01 → 7/255 where sRGB gives 10 and 26; the game's smoke core is 15/255, so the mount showed 0–2 and the room was half the game's brightness (11 vs 33). Second cause: the shader converted with pow 2.2 where the engine encodes piecewise sRGB. Fix: `MapLoader.AddTonemapping` gives each Doom 3 map an infinite `PostProcessVolume` with `Tonemapping` (Linear, auto exposure off), which a game's default tone mapping steps aside for; `surface.shader` `ToLinear`/`ToGamma` are the exact sRGB pair (lights keep the 2.2 power through `LightToGamma`); `Doom3ParticleDraw.Linear` decodes sRGB. Numbers (game | before | now): sg570 smoke core 15 | 0 | 13; frame means cg360 33.4 | 11.6 | 31.6, sg570 24.3 | 10.4 | 22.4, sg600 20.9 | 8.4 | 20.4. s&box maps keep s&box's tone mapping. **Accepted by the user (2026-12-10):** "I like that tonemapping change" (reverses the earlier "accept s&box post-processing" for Doom 3 maps only).
- **Rocket explosion:** the game's red glow is the burn decal (`mtr_detonate textures/decals/ballburn01`, additive `_fx` stage flickered by `fireballtable`; also in dhewm3's no-particle frames): decals aren't done, so it isn't a missing fireball. Explosion light fixed from gamex86 (Explode 0x1008fd03..fe75: only with `mtr_explode_light_shader`, point light, shadows on, parms 0–2 colour, 3 = 1, 4 = −time, until `explode_light_fadetime`; Think 0x1008a851 lerps parms 0–2 to black; `muzzleflash` clamps to 0 after 0.25 s): `Doom3Projectile.DrawExplodeLight` (scope `Doom3Projectile.ExplodeLight`), room at rl750 37.4 → 21.8 (game 19.0). The mount's rocket launches ~21 units behind the game's point (found, not fixed); streaks not compared.
- **Specular triangles, narrowed:** the tools view on the tram roof shows flat triangle facets in tangent U/V and the world normal on the curved ends, where the lit frame breaks: the model's vertex frame, not the shader's sun path. No dhewm3 comparison yet.
- **Material rebuild per parm change, partly fixed:** the shader program gained a parm instruction (code 19) reading `Doom3Parms0..2`, and time adds `Doom3TimeOffset`; 1,243 of 1,460 parm-reading decls (no parm in a stage condition) build once unbound and take parms as material attributes (`LiveMaterial.Update` sets 4 attributes); the other 217 keep the bound path (unbound they'd change features, images or stages). Checked over all 1,460 with several parm sets: only `textures/decals/sdirt1` differs, by one image. Chaingun flash works through it. Allocations (2 s plasma fire): `Doom3Projectile.OnStart` 3.0 MiB (still a live material per bolt), `LiveMaterial.Update` 0.94 MiB, `Doom3Weapons` 0.53 MiB; main thread p50 42 KiB/frame (idle 26). Found: `Doom3LightCull.Shape` allocates 1.2–3.3 MiB per 2 s even idle; `Doom3Light.Draw` ~0.6 MiB per 2 s.
- **Team-locked door, fixed:** idDoor spawn (0x10061a73..ab4) posts Lock(own locked) when non-zero, Lock (0x10062630) gives every team member that value, activate (0x10062a60) reads its own key; `Doom3Door.Init` spreads a non-zero lock to the team. tim_func_door_177: triggering it unlocks both and neither moves, as dhewm3.
- **Muzzle light shadows: on** (chaingun A/B: GPU busy 0.68 → 0.81 and 0.94 → 2.16 ms; frame p50 7.46 → 7.67, 8.13 → 8.50); the look not judged.
- **Fixed on the way:** smoke never drew again after a map change (`Doom3ParticleSystem` survives the scene load but its cached draws' holders don't); `FindSmoke` remakes stale entries.
- **Left for P2:** multiplayer and a package build (a client's muzzle flash with the new parm instruction, tone mapping on a client, teleporter stripes, a host rocket on a client); specular triangles vs dhewm3; the rocket launch point and streaks; per-bolt and bound-material allocations, `Doom3LightCull.Shape`'s idle allocations; the sound RPC allocation; burn decals; the muzzle shadows' look; explosion light shadows' cost.

**Package P2 close-out (2026-12-10; committed, P2 not finished).** Sparks in multiplayer and P2's shared changes pass; the teleporter's light no longer floods through a shut door; muzzle lights fade through their material as the game's; some per-frame allocations removed; smoke goes back to the user with pictures.

- **Reviewed by the main session:** the diff read in part (`MapLoader`: moving brush and model entities cast two-sided; muzzle light changes in outline); built offline (0 errors); `sheets\item5_smoke_decision.png` looked at (my reading below). Everything else is the agent's; scratch `p2c\` (`sheets\`, `cs\`, `d3\`, `tools\`). Packaged mount built from 9b44759a plus this diff (multiplayer ran on an earlier package without the model-shadow line).
- **Sparks in multiplayer: pass.** Host, client and late joiner started the same sounds (shader, file, start time) and every logged light/amplitude sample matched (33 and 69); the client starts some runs 16 ms early (the known end-of-frame case).
- **Regression of P2's shared changes: pass** (dhewm3 entity trace vs the mount, same triggers on the same tic): Alpha Labs 1's gate doors, door_21, func_door_161/171, door 216 through a delayed relay (+4.017 s in both), two toggled statics, statics riding doors; positions within 0.5–2.1 units while accelerating. No lift on that map. **Found, older than P2:** triggering tim_func_door_177 opens its team in the mount; the game only plays "unlocked" because its team mate has `locked 2` (the mount reads the activated door's own lock, not the team's).
- **Teleporter flood, fixed:** at 0.717 s the teleporter's light sits inside the shut func_door_161 (a model); seen from inside every face looks away from the light, so its light passed through and lit the room bright orange where dhewm3 leaves it dark. Non-static brush entities and non-static, non-skinned, non-physics model entities now cast from both faces (plain models, not aggregates, so S2's memo churn doesn't apply; cost not measured). The client's diagonal stripes weren't reproduced (this flood is the likely cause).
- **Aimed strips:** the teleporter's bolt has the game's shape from front and behind. The rocket explosion seen from the side: the mount's fireball comes ≥3 tics later with its streaks not clearly visible; firejets not compared.
- **Muzzle lights, fixed:** in dhewm3 the muzzle light gets `flashColor`, 1 and minus the fire time as parms, and its `muzzleflash` material flickers it for 250 ms (0.458, 0.963, 0.654 … 0.262). The mount now works the light's colour out from its material each frame (with a light record for its image), on the scene clock; colour matches dhewm3's 15 values to 4 decimals. Now as bright as map and fx lights ((2c)^2.2, ~4.2 at peak where it was 2), engine radius r·√3. Not done: the game's muzzle light casts shadows; projectile and explosion lights still fade linearly; a watching client on an s&box map not tested.
- **Allocations, partly fixed** (main-thread KiB/frame before: pistol 8.3, shotgun 13.2, machinegun 23.1, chaingun 29.5, plasma 44.6, rocket 17.8; after not recorded; the before session was hotloaded): removed the view model's per-frame bone arrays, a smoke delegate per system per frame, a tag array per trace per frame, the smoke-name strings every tic. Left: every shader-parm change rebuilds the material (`LiveMaterial.Update`; per shot, and every frame of the plasma nozzle's 1.5 s fade, ~3 MiB), ~150–170 KiB per plasma bolt in `Doom3Projectile.OnStart` (unattributed), 20–30 KiB per shot in the weapon sound RPC; BFG, chainsaw, grenade, fists not measured.
- **Glass on s&box maps:** the flat blue is gone (the tram from inside shows sky and grass through every window); the tram's far wall seen through its glass from outside not checked.
- **Specular triangles: not fixed** (reproduced on the tram roof under the sun; normalizing the tangent frame per pixel changed nothing and was taken out; next: the tools view's normal/tangent modes, dhewm3 under a bright light).
- **Vibrancy:** at dhewm3's camera on Alpha Labs 1 the mount is darker, not more vibrant (also with post-processing off); only the green lamps are more saturated.
- **Smoke (decision, `item5_smoke_decision.png`; columns: game on Alpha Labs 1 | mount, same camera and tic | game's particles alone over 0.8 grey | mount on flatgrass):** the agent: in the room the mount's smoke is fainter, not darker (its room is darker too); on bright backgrounds the game's smoke is black at the core as the mount's is on flatgrass. My reading of the sheet: agreed for the chaingun; but on flatgrass the shotgun's smoke takes a clear **blue tint** from the sky, where the game's smoke is neutral grey, and the rocket's explosion (rl780) shows a bright red fireball in the game and **nothing** in the mount at the same tic. Unresolved too: a red glow on the door for over a second after a rocket hit in the game (burn decal, not done in the mount, or the explosion light).
- **The user's verdict on the sheet (2026-12-10):** on Doom 3 maps the mount's smoke can barely be seen; on s&box maps it's good. My lead: the mount's smoke may be lit by the scene (near black in Doom 3's dark rooms, sky-blue on flatgrass) where the game draws it unlit from its own colour; to be checked.
- **Left for P2:** the smoke's visibility on Doom 3 maps; specular triangles; the material rebuild per parm change and the other allocations; the client stripes; the rocket explosion's timing, streaks and missing fireball; the shotgun smoke's sky tint; the team-lock door; the muzzle light's shadows.

**Package P1, final round (2026-12-10; committed). P1 is done apart from flesh hits (with NPCs).** Player clip no longer stops shots or projectiles (the x −857 explosions); the chainsaw's strike smoke is in; another player's world-model flash faces the viewer; the pistol cloud's 1.85× was a field-of-view mismatch; multiplayer passed.

- **Reviewed by the main session:** the diff read in part (`MapLoader` player-clip split and `AddTaggedCollision`); built offline (0 errors). Everything else is the agent's; sheets (game left, mount right) in scratch `p1f\sheets\`. Packaged mount built from 7b4c06e4 plus this diff.
- **Player clip, fixed:** `textures/common/clip` polygons (nonsolid + playerclip) were inside worldspawn's solid collision; a rocket from behind passed them (sweeps ignore back faces), then started its next step within its 4-unit radius on the front side, a hit; anything fired from the front hit the invisible clip outright. dhewm3's pistol passes the clip at x −856 and ricochets off the wall at −898.4. Clip-only polygons now go into a child "player clip collision" tagged `playerclip`, which weapon and projectile traces leave out; players still collide with it. After: the slowed rocket flew 14 s without exploding; the pistol goes off at −912.7 behind the clip; a player-body trace stops at −847.97 on it. Not covered: clip inside brush entities, other maps.
- **Pistol cloud ~1.85×: a comparison artefact:** dhewm3 renders at fov_x 106.26, the mount's picture used 90° ((tan 53.13°/tan 45°)² = 1.78); at dhewm3's field the cloud is 1.06–1.09× dhewm3's. The single-particle width check wasn't done.
- **Chaingun smoke from the eye: passes** from tic 180 (same place, size, fade); at tic 150 dhewm3 already shows smoke and the mount none (first-particle timing not compared).
- **Plasma/BFG see-through:** no square seen, but no real roof-edge hit (both flew over the parapet). Found: the mount caps the projectile's collision sphere at 4 units where the game uses the def's size, so the BFG (dhewm3: 16 units above the floor) and plasma (5.4) go off later and further away.
- **Chainsaw, fixed:** `smoke_strike` was read but never used. From gamex86 (~0x100a5941–0x100a5b02, 0x100a66c5): every melee hit on something that doesn't bleed restarts the strike smoke at the contact point with axes the identity negated (a mirror), so `EmitSmoke` gained an overload taking axes. First particle at −855.75 with dhewm3's axes, restarted every 100 ms, matching sparks. Open: 261 particles vs dhewm3's 195 (~18 per restart vs 13). Scope `Doom3Weapon.Strike`.
- **Another player's world-model flash, fixed:** for weapon world models only, the skinned mesh leaves out its `deform sprite`/`tube` surfaces; each joint carrying them gets its own unskinned model on the world renderer's bone object, with the world model's parms each frame and the translucent-draw workaround; in first person they carry the `viewer` tag the camera excludes. Checked: the machinegun from dhewm3's three cameras, and a client watching the host fire. Other weapons' flashes not seen in pictures. Scope `Doom3Weapon.WorldSprites` 0.001 ms median. (`IdTech4Mount.IsWeaponWorldMesh`/`FacesViewer`/`SpriteJoints`, `SkinnedModelLoader`, `Doom3Weapon.Sprites.cs`.)
- **Multiplayer, passed:** the host's pistol ricochet seen on the client; fists and chainsaw on binplug B with the game's sounds and the strike smoke on the client; client-fired pistol, shotgun, chaingun, plasma gun and BFG: the same 20 explosions at the same places and axes and the same smoke counts on both machines.
- **Moveable hit:** dhewm3's laptop gave smoke-and-spark and the metal sound, but its material declares no type, so whether moveables take their material's type is unsettled. Props stay unmarked.
- **Left (not blocking):** clip inside brush entities; the strike particle count; a real roof-edge re-shoot; other weapons' flashes in pictures; the chaingun's first-particle timing; flesh hits (NPCs).
- **For later (user, 2026-12-10):** the different kinds of clip (player, monster, moveable, projectile clip and the rest) need a proper look of their own; only playerclip-only is split so far.
- **For the user:** the projectile collision size (4-unit cap vs the def's size); whether moveables pass player clip in the game (props still collide with it); earlier defaults kept (`snd_ricochet` on ricochet surfaces; `fabric`, `slippy_wheels` as stone).

**Package P1, last round (2026-12-10; committed, P1 still not finished). Ricochet surfaces give the game's ricochet effect and sound (by tagging, the user's choice); the chaingun smoke clock needed no change; a late joiner draws projectiles in flight at the right place.**

- **Reviewed by the main session:** the diff read in part (`MapLoader` ricochet split for the world, brush and model entities; `Doom3Surfaces.cs`); built offline (0 errors). Everything else is the agent's; scratch `p1e\` (dhewm3 pictures in `d3\rico_out\`, `d3\angled_out\`; no side-by-side sheets this round).
- **Ricochet, the game's rule (gamex86):** the effect comes from the hit material's surface type (flags `+0x64 & 0xF`, 0x1008FBC0): none/metal/stone give `model_smokespark`, ricochet (9) gives `model_ricochet`, anything else `model_smoke`; no chance, angle or speed test. The impact sound (0x1008A910) and melee sound (0x100A5962) use the same type through the name table at 0x101E2908: `snd_<type>`, else `snd_metal`. (A second `snd_ricochet` use at 0x1008D60A is an entity-class rule, not read further.)
- **How:** a collider gives its shapes its object's tags (and children inherit them), so the ricochet part of the world's, a brush entity's or a model entity's collision is a leaf child "ricochet collision" tagged `doom3_ricochet` with its own collider; its surface stays metal; a hit reads `SceneTraceResult.HasTag` (`Doom3Surfaces.TypeOf`). The drawn brush model keeps all its collision, so door and mover bounds don't change; `Doom3EntityEvents.LocalBounds` includes the child. `Doom3Surfaces.Types` is now the one explicit table from s&box surface to Doom 3 type for s&box maps (same results as the old name rules; flatgrass: `default` stone, `wood` wood, `grass` stone, `metal.sheet` metal; nothing ricochets).
- **Matched against dhewm3 on Alpha Labs 1:** binplug A (`tim_func_static_2378`) and B (`func_static_5653`): `bulletricochet` with the same axis and `bullet_ricochet` sound; glass: no particle, `bullet_impact_glass`, both. Detonation points ~2 units off (as before). A client builds the same 18 ricochet objects and its traces read the tag. Not run: stone (same effect as metal), flesh (needs monsters), a ricochet effect seen on a client, a client-fired bullet or melee on one. Not covered: physics props (one hull each), skins for collision materials, ~20 of the 68 materials on monsters and weapon world models (no model collider), other maps, d3xp, a moving mover with a ricochet part.
- **Chaingun smoke clock: the mount is right.** The game clock is advanced in gamex86 by an immediate 16 per frame (`add eax,10h` at 0x1004333B, stored at 0x1004334D; gameLocal 0x101EDBA0, time 0x1043F414); every store to it is listed (two +16 advances, three resets, one setting previous = time − 16), so the smoke rule's look-back (0x10095835) never leaves a gap. A steady 16 ms clock predicts the mount's 15; dhewm3's 16/17/17 clock predicts its 5.
- **Multiplayer:** a client-fired rocket flew on the host and both showed `rocketExplosion.prt` at the same point and axis. **Fixed:** a projectile in flight when a player joins was drawn 25 units from launch while 142 out: `Doom3Projectile.CatchUp` (every frame on remote copies, in the `Doom3Projectile.Path` scope) moves the launch time earlier when the synced position is further along (after: model 105.1, object 105.1, trail 105.2; tested with a slowed rocket). Host plasma on a client after it: trail 37.0/96.1/147.9 from the eye. **Open:** two slowed rockets fired near binplug B went off at x −857.0, ~13 units out, against nothing a later trace found (a normal-speed one flew on; the new ricochet colliders are 80 units away; not compared with the old package).
- **Passed:** the grenade's axis (0,1,0) is the game's too (idVec3::ToMat3 0x1014A610 on `detonation_axis 0 0 1`); an angled (44°) wall hit's axis matches dhewm3 within 0.005.
- **Found, not fixed:** another player's world-model muzzle flash is `deform sprite`/`tube` on the skinned world mesh in the game; the mount keeps sprite surfaces on skinned meshes as fixed cards; the fix (an unskinned child following the flash bone) isn't small.
- **Left for P1:** the pistol cloud's ~1.85× area (next: one particle's drawn width against twice its `size`); chaingun smoke from the eye; the plasma/BFG see-through re-shoot; the chainsaw; flesh and stone hits; the world-model flash; the x −857 detonations; a ricochet effect seen on a client and melee on one; other client-fired weapons after `CatchUp`.
- **For the user:** ricochet surfaces now play the game's `snd_ricochet` (the s&box surface, footsteps and engine sounds stay metal); `fabric` and `slippy_wheels` stay stone (cardboard and plastic?); physics props aren't marked; whether the world-model flash fix is worth it.

**Package P1, owed checks (2026-12-10; committed, P1 still not finished). Muzzle flashes, the client fire edge, multiplayer and detonation directions pass; projectile trails now let go a tic at a time; ricochet surfaces fail; a chaingun smoke clock question.**

- **Reviewed by the main session:** the diff read (`Doom3Projectile`: `StraightPath`/`PathNow`, `UpdateTrail` stepping a tic at a time to the hit, `FinishTrail` before `exploded` on host and other machines; `EmitSmoke` takes a time); built offline (0 errors). Everything else is the agent's; scratch `p1d\` (`sheets\`, `cs\`, `tools\`, `d3\`). Packaged mount built from 8d064e8d plus this diff.
- **Muzzle flashes: pass.** All 18 flash quads (view and world models of pistol, shotgun, machinegun, chaingun, plasma gun, rocket launcher) are quads in their own triangles (`tools\flashcheck.py`); every flash round with no wedge, the BFG burst with its streaks (`sheets\flash_d3_top_mount_bottom.png`); P2 round 2's fix (e54c32fb) had solved it. The flashlight has no sprite flash. Left: another player's world-model flash is a fixed card that doesn't turn toward the viewer.
- **Fire edge on clients: pass, not a client defect:** func_emitter_31's straight edge is the same on host and client (`sheets\mp_fire_on_host_client.png`): the fire's big flat quads cut by walls and floor, as dhewm3 shows.
- **Sheets:** hand grenade trail 57 particles (20/19/18) before it went off at 3.0 s, dhewm3 20/19/19/1; fists and flashlight have no particles in dhewm3; chainsaw not re-run; plasma/BFG see-through: no window or square seen, no dedicated roof-edge re-shoot; non-particle surfaces unchanged by construction (only the additive branch reads `Doom3AddExponent`, default 2.2 = the pre-P1 maths). **Ricochet: fails.** All four bullet types name `bulletricochet.prt` and 68 materials are declared ricochet, but the mount folds ricochet into metal (`SurfaceTypes.FromDeclared`), so those hits get smoke-and-spark. Stone, glass and flesh hits not run.
- **Multiplayer: pass, mostly by numbers** (host from `mounttestingmap` on Alpha Labs 1, connected client, late joiner; trap: the host player spawns before the map and falls out, teleport it to (-652, 800, 160) yaw 90). Rocket: trail 6 on all three, same detonation point and axis (z along the flight), fireball in the client's picture. Plasma: client detonation axis along the shot (the ring faces the shooter), muzzle smoke 1, trail 3 on both. Shotgun: muzzle smoke 15 on both, 13 pellet detonations identical. Late joiner arrived with the fire on and drew it, parms matched on all three, and saw it go out. The first rocket and plasma shot after the editor started left the host short (probably the first-use load stall). Not run: projectiles fired by a client, or one in flight when a joiner arrives.
- **Smoke counts and timing:** equal to dhewm3 for pistol (20 over 950 ms), shotgun 15, machinegun 10, plasma 1, BFG 27. Chaingun equal while firing; after the burst the mount lets go 15 where dhewm3 lets go 5: dhewm3's clock steps 16/17/17 ms while the dll's smoke rule looks back exactly 16 ms (0x10095835), so a particle whose time falls in a 1 ms gap is never let go (`tools\smokesim.py` replays the rule on dhewm3's clock and predicts every recorded muzzle-smoke particle). Whether Doom3.exe itself steps 16/17 or a steady 16 decides which is right. Pistol cloud from the eye: particle by particle as dhewm3's dump, about as deep (0.32 of the background vs 0.365) but covering ~1.85× the area: unexplained. The chaingun not compared from the eye.
- **Detonation cones: pass by direction:** every logged axis points along its flight; the rocket cloud rises and leans away from the shooter in both (`sheets\cones_d3_vs_mount.png`; timing not compared). No angled wall shot; the grenade's axis came out sideways (0,1,0), unchecked.
- **Fixed: projectile trails.** Straight-flying projectiles let their trail go once per frame at one point with no limit at the surface: a long frame dumped particles past the impact (8 vs dhewm3's 4, the last under the floor), and the frame that found the hit sometimes stopped short. Now the trail is let go 16 ms at a time along the launch path, each at its place, stopping the tic before the path meets something, with the remaining tics run before the projectile is marked exploded (host `Explode`, others `BroadcastExplode`). Rocket: 4 in each of 3 runs (one with a 369 ms frame), dhewm3 4. Scopes `Doom3Projectile.Path`/`.Trail` ~0.001 ms median under 2 s of plasma fire. Still per frame: weapon smoke, wound smoke and bouncing projectiles (grenade).
- **Left for P1:** ricochet; the chaingun clock; the pistol cloud's 1.85× area; chaingun smoke from the eye; client-fired projectiles in multiplayer; a see-through re-shoot at the roof edge; an angled wall hit; the chainsaw in the mount. Ricochet options: (a) a mount-registered ricochet surface (untried); (b) tag those physics shapes at build time and read the hit shape's tags; (c) map ricochet to the engine's `metal.sheet` (changes those surfaces' sounds and makes s&box sheet metal ricochet). **Decided by the user (2026-12-10): (b) tagging**, with the weapons' s&box-surface → Doom 3 effect mapping made explicit for s&box maps (no s&box surface ricochets for now), since the weapons are also used outside Doom 3 maps.

**Package P1 close-out (2026-12-09; committed, P1 still not finished). Detonations turned as the game turns them (the plasma ring faces the shooter); trail particles where dhewm3 puts them; added-particle brightness back to the user as a decision; dark smoke not reproduced.**

- **Reviewed by the main session:** the `Doom3Projectile.cs` diff read (`DetonationAxis` turned 90°, launch-path trail and bolt on every machine, early return without a model); built offline (0 errors). Everything else is the agent's; sheets, scripts and traces in scratch `p1c\` (`sheets\`, `cs\flat.cs`, `d3\`, `tools\cmp.py`).
- **New measuring method (independent of lighting):** dhewm3 on its empty test map spawns `func_emitter`s and takes particles-only images on flat greys with parm dumps; the mount draws the same decl with the dump's parm 4 and view time far outside the map over the same flat colour (`BackgroundColor` taken as gamma). Positions, sizes and angles matched particle for particle, so only the blending differs.
- **1. Added brightness: decided by the user (2026-12-09): keep exponent 1.5** (no per-stage tweak, no accumulation pass). Error in levels at exponent 1.5 (best exponent: its error) on black / grey 0.15 / grey 0.4: vent 6.7 / 8.5 (1.2: 8.2) / 16.9 (1.0: 4.2); hall smoke 3.0 / 9.4 (1.2: 6.5) / 15.1 (1.2: 7.6); `hh_fire1` 13.1 (1.8: 12.9) / 11.9 (1.2: 9.7) / 20.7 (1.0: 4.5); `mc1_hotgrate` 8.1 (1.8: 5.9) / 7.7 / 17.9 (1.2: 9.2); plasma trail 7.1 (1.8: 2.3) / 3.1 / 7.6 (1.2: 3.3). At one background the best exponent varies by ≤ ~0.3 between effects; across backgrounds it moves from ~1.6 (black) to ~1.0–1.2 (0.4 grey). Root cause: the game shows background + sum in gamma; linear blending would need (background + sum)^2.2 − background^2.2, which depends on each pixel's background; no sprite blend can do that, and a per-channel power can't reproduce the fire core's saturation to orange. Options: (a) keep 1.5 (the user's 2026-12-07 choice); (a2) +0.3 for sparse faint stages (trail on black 7.1 → 2.3, on 0.4 grey 7.6 → 9.2); (b) a gamma-space accumulation pass (exact; ~16 MiB at 1080p plus a composite; all ~880 added stages leave the native sprites; blended smoke between added layers composites out of order); (c) a quad shader reading a frame copy (exact for one layer, wrong where particles overlap).
- **2. Plasma trail, fixed:** the host let trail particles go from the bolt's position, which moves in fixed steps and starts a step late; every straight-flying projectile now lets go along its launch path and the host draws its bolt there too. Distance from the eye of particles 0–6: before 37.5/87.4/134.2/188.4; after 37.5/104.6/143.0/198.2/252.0/299.6/353.5 (and 37.5/90.7/145.1/198.9/253.4/301.7/357.0); dhewm3 37.5/95.5/141.6/200.3/246.4/305.2/351.4 (its own steps alternate 46/58). The haze's whole-frame change not re-measured; the rest of it is item 1. Cost: one ray trace per frame per modelled straight-flying projectile on the host; not profiled.
- **7c. Plasma impact ring, fixed:** dhewm3 gives a detonation the projectile's own axis, z along the flight (20° floor shot z = (0.94, 0, −0.342); pistol `bulletsmokeandspark` on a 30° shot z = (0.866, 0, −0.5); the rocket alike), not the surface normal; the mount used the look-along rotation. `DetonationAxis` turns it 90°, as the projectile's model is; axes now equal dhewm3's for 20°, 60°, 89° shots, so the ring faces the shooter on a head-on wall hit. Every detonation's cones now open along the flight (not looked at in pictures).
- **4/7b. Dark smoke: not reproduced; blending ruled out as darkening.** On flat greys 0.15 / 0.55 with the same particles: the pistol's darkening smoke (multiply) off by 3.9 / 1.5; the alpha-blended chaingun, shotgun and rocket smoke off by 3.0/24.8, 1.7/23.2, 3.4/16.7, the mount **lighter** and more see-through on bright grey (linear-space alpha, item 1's cause). Not compared: how many particles a weapon lets go and for how long; smoke over sunlit grass. The user's report stays open.
- **3. Plasma blast, rocket smoke column:** not re-shot in Alpha Labs 1; the flat pairs explain why they're hard to see (added effects 17–21 levels too dim over 0.4 grey; `barrelpoof` 17–25 too light over 0.55).
- **8b. Rocket knockback, cause found, not fixed (gameplay):** `RadiusDamage` gives actors the def's `push` (10000, for physics objects) plus as much upward; the game moves actors by `knockback` (80) scaled by `attackerPushScale` 0.2 for the attacker (from the def and an earlier trace; the exact actor formula needs the dll).
- **8a.** Particles missing from probe captures: not changed (inferred to affect only s&box materials).
- **Not done:** 5 (the fire edge on clients), 6 (multiplayer; hand grenade, fists, chainsaw, flashlight sheets; plasma gun and BFG see-through; ricochet; non-particle surfaces), 7a (muzzle flash lobes on every weapon). Packaged mount not rebuilt.

**Package T2: Doom 3 spawn icons showed the error model (2026-12-09; committed). Models are now given to the engine themselves, not as stand-ins.**

- **Reviewed by the main session:** the `WeakLoader`/`ModelLoader`/`SkinnedModelLoader` diff read; built offline (0 errors). Everything else is the agent's; scratch `t2g2\` (`icons.tsv` lists the cached icons by state).
- **Cause (engine 26.12.10):** the mount's `WeakLoader` gives the engine an `IValid` stand-in so resources can unload, and `Model.Load` then finds the real model among the loaded resources. sbox-public "Iteration 16" (814843675) changed `Model.LoadAsync` for mount paths to `TryLoadAsync(path) as Model ?? Error`, dropping the `Game.Resources.TryGet<Model>` fallback, so every async load of a Doom 3 model got `models/dev/error.vmdl`: the spawn icons (`ThumbLoader` → `Model.RenderSpawnIconProbeAsync` → `Model.LoadAsync`) and Sandbox's `MountSpawner` (`ResourceLibrary.LoadAsync<Model>` for a model not yet loaded). Seen before the fix in a fresh editor; `idtech4_keep_resources 1` avoided it. Only Doom 3: the other mounts have no stand-ins.
- **Fix:** `WeakLoader.AlwaysKept` (false by default); `ModelLoader` and `SkinnedModelLoader` set it, so models are given to the engine and kept until unmount, as every other mount's. Textures and materials keep their stand-ins (loaded by path only on sync paths; `Material.LoadAsync` has the same cast but nothing calls it for Doom 3).
- **Checks:** `Model.LoadAsync` on unloaded LWO, ASE and md5mesh models and `ResourceLibrary.LoadAsync<Model>` give the real model (the same instance as `Model.Load`); `ResourceLibrary.RebuildThumbnailAsync` fixed 4 poisoned icons; Sandbox's `ThumbnailLoader` queue gave real icons for never-cached models; `MountSpawner` spawned unloaded models with their real models. Not run: the packaged game, the spawn menu drawn on screen, the editor's asset browser, host + client, d3xp models; prefab `PreviewModel` icons only by construction.
- **Left:** the icon cache (`<engine>\.source2\cache`, keyed by the path's md5) keeps error icons once saved: of 625 cached Doom 3 model icons, 473 real, 123 error model (one alphabetical run written today), 29 blank (additive models, older; not looked into). They stay until re-rendered (right-click "re-render icon", or a script over `icons.tsv` calling `RebuildThumbnailAsync`). Doom 3 models no longer unload: browsing can pin all 1,075 (+368 d3xp) and map changes accumulate them; memory and bindless slots untested. For Facepunch: `Model.LoadAsync`/`Material.LoadAsync` on mount paths lost their `ResourceLibrary` fallback, and mounts can't drop a loader's cached result (`InvalidateCachedResult` is internal).

**Package G2: the GUI cursor's tip on the crosshair (2026-12-09; committed).** DrawCursor puts the image's corner at the cursor; the hand's fingertip is its only fully opaque row-0 pixel, column 4 of 32, so at 64 GUI units it was drawn 8 units right of the aim (the game hides its crosshair while a GUI is focused, Sandbox's stays). In the user's picture that's ~18 of the 22 crop pixels; no second cause (the camera sits exactly on the eye; aim points far from the panels' middles land on the centre). `Doom3Gui.CursorTip` (hand (4,0), arrow (0,0)) shifts the drawn image so its tip sits on the aim point, on purpose unlike the game; `LocalCursor`, `HandAt` and the point the GUI gets unchanged. Checked in editor play on the A.C.O. door and the shutter panel: every tip on the screen centre within a pixel (that Sandbox's crosshair is exactly at the centre is inferred).

**Package V2: map lights the camera can't see are left out of its view (2026-12-09; committed). Lights holding a shadow map on `mc1_perf` ~100 → 16 (peak 225 → 35); frame time unchanged, GPU +0.47 ms (the engine refreshes the fewer maps more often).**

- **Reviewed by the main session:** the diff read in part (`Doom3LightCull.cs` new, the camera tag handling; `Doom3Areas`, `Doom3Light`, `MaterialDecl`, `Proc` additions); the emptied temporary `PerfAB.cs` removed; built offline (0 errors). Everything else is the agent's; scratch `v2\`.
- **The game's rule (Doom3.exe;** defaults `r_useLightPortalFlow` 1, `r_useLightCulling` 3, `r_useLightScissors` 1):
  1. Light refs (0x4cb721): its area is that of its light point (origin + `light_center`), else its origin's. A shadow-casting light (material `forceShadows`, bit 8 at 0x48a843, or none of fog/blend/ambient and not noShadows, bit 4 at 0x48a7a4) with a `prelightModel` (lightDef +0x94; idLight::Spawn sets it to the `.proc`'s `_prelight_<name>`, gamex86 0x1004f80b–0x1004f830) is flooded from that area through the portals (0x4b89c0 → 0x4b82b0) with its 6 frustum planes, skipping portals the point is >0.1 behind or already on the chain, crossing within 1 unit unclipped, else clipping (0x6787b0); the flood never reads portal blocking bits, so shut doors don't stop light refs; a flooded light with area −1 gets none (0x4b89d7). Any other light is linked by its volume through the area tree (0x4afaa0).
  2. Per view (0x4b8ae0), for each area the view's flood reaches, with that visit's portal stack: a shadow-casting light (and not `parms.noShadows`, +0x3c) is skipped if its area isn't in `viewDef->connectedAreas` (0x4b75a0: a flood from the view's area through every portal not `PS_BLOCK_VIEW`, ignoring the frustum; this is how doors stop a light); then CullLightByPortals (0x4b7d80) clips the light's eye-facing frustum faces (planes +0x184, windings +0x1e0) by the stack's planes but the last; nothing left → skipped, else added (0x4c7e60).
- **Design:** a culled light gets the tag `doom3_light_culled`, which `Scene.Camera.RenderExcludeTags` holds (so it stays `Enabled` and keeps its shadow-cache entry; disabling would delete the scene light). Reflection probes render with their own exclude tags, so they see every map light at load and on any re-capture (the user's constraint; no wait needed). `Doom3Light.Draw` still owns `Light.Enabled` (script on/off, colour, parms, fades); the cull only touches the tag; per machine, nothing sent. Runs at FinishUpdate after cameras are composed, inside V1's flood (a visitor hook), re-done only on a re-flood, a light shape change (`Doom3Light.ShapeVersion`) or a bound light moving. Refs: 259 of 463 Mars City 1 lights flooded (`Doom3Areas.LightAreas`, `.proc` shadow-model names kept in `Proc.ShadowModels`), the rest by volume (`AreasOfShape`). All 6 light-volume faces tested; none in the camera's own area. Margins: view sides 16 units looser (screen shake), a light comes on the frame it can be seen and goes out after 0.5 s unseen. Fog/blend lights not culled (`Doom3FogLights` writes one record for every camera before the cull; no shadow maps). Ambient lights culled like normal ones. Left alone: fx, projectile, weapon, flashlight and s&box lights. Scopes `Doom3LightCull.Cull/Shape/Gather`.
- **Before/after** (`mc1_perf`, 3 rounds, fresh play sessions, alternated; shadow counts from each light's `ShadowStatus` every 10th frame; memory estimated as resolution² × 6 × 2 bytes):

  | | old | new |
  |---|---|---|
  | lights with a shadow map | 99.8 | 16.1 |
  | peak | 225 | 35 |
  | est. shadow depth memory | 219.7 MiB | 119.7 MiB |
  | lights waiting for a first shadow draw | 2.22 | 0.17 |
  | map lights culled | 0 | 407 of 443 |
  | frame p50 | 5.68 (4.92–6.55) | 5.70 (4.46–7.17) |
  | frame p95 | 11.4 | 10.9 |
  | GPU | 1.90 | 2.37 |
  | draw calls | 986 | 2,453 |
  | render-thread record | 1.83 | 1.83 |
  | `Doom3LightCull.Cull` | – | 0.123 ms |

  The engine has no fallback that shrinks maps by light count: it sizes them by screen size (capped by `r.shadows.maxresolution` 2048); settings `r.shadows.max` 256, `r.shadows.updates` 8, a 512 MiB resident cap. What changed is the refresh: the engine redraws maps in turn within a fixed per-frame budget of faces and texels (`ShadowCache.cs` 168–176), so with 16 maps instead of 100 each visible one is redrawn far more often: the extra draws and GPU time (`Borealis Shadow Record` 2.32 → 3.50, `GPU.Shadow` 0.47 → 0.69 in one pair).
- **Checks:** dhewm3's drawn lights (`lights=1`) at pairs 0001/0003/0005/0012/0021/0022 (26/7/19/8/15/15) against the mount's kept lights (30/15/24/16/23/18; the engine's frustum alone keeps up to 433): every light the game drew is kept but `light_5539` at 0022, outside the mount camera's frustum at that pose. Re-shoots off/on/on/off within noise apart from animated GUIs and the moving bioscanner. Not done: a walk-through by eye for pops, a door opening in play, other maps, moved volume-linked lights (swing lamps), `setRadius`/`setShader` re-linking, real render-target memory, multiplayer (nothing networked).
- **Decided by the user (2026-12-09): keep it as is** (~0.5 ms more GPU for fresher shadows; `r.shadows.updates` left alone).
- **For the user:** the game never draws a flooded light with no area (4 kept on Mars City 1); the margins (16 units, 0.5 s) are guesses; fog/blend lights left uncut; `Doom3Light.MayBeSeen` could use the cull's answer.

**Package G1: the GUI cursor's hand (2026-12-09; committed). The hand over clickable windows, per player; matched dhewm3 at 8 points on 3 panels.**

- **Reviewed by the main session:** the diff read (`GuiWindow.HandAt`/`ShowsHand`, `GuiInstance.HandAt`, `Doom3Gui.LocalCursor` and the cursor choice, `Doom3GuiFocus`); built offline (0 errors). Everything else is the agent's; scratch `g1\`.
- **The game's rule (Doom3.exe):** PostParse (0x541C40) sets a window's cursor byte (+0xD2) to the hand whenever its onAction slot (+0x2F4) is set (0x541CE0); nothing else writes it (constructor clears it, 0x543517; read by RouteMouseCoords 0x54822C); there's no `cursor` keyword in the exe, so a `.gui` file's `cursor 1` does nothing; onActionRelease and the other window types don't set it. RouteMouseCoords (0x548060) skips ±2000 moves, takes the topmost visible, not-noEvents child under the cursor and gives the GUI its byte (0x54822C → 0x51F940) before the enter/exit check, then goes into that child: the deepest window reached decides. Each event starts with the arrow (0x54F5B4). Images `ui/assets/guicursor_arrow.tga` and `guicursor_hand.tga` (0x521710, 0x521734).
- **The mount did:** a window's type from its file's `cursor` key (so onAction alone stayed an arrow), kept in shared `GuiInstance.CursorType` that every player's networked events set, reset to the arrow by a button event and kept after a click until the view moved. Now: `GuiWindow.HandAt` walks down without changing anything (same tests as `RouteMouse`), `GuiInstance.HandAt` adds the desktop's visible/noevents test, and `Doom3Gui` picks the image every frame from the local player's own `LocalCursor` (set by `Doom3GuiFocus`, never sent; `Doom3Gui.Cursor` scope, no allocation). `CursorType` removed.
- **Checks** (dhewm3 `entgui … activate=1 cursor=x,y drawcursor=1` vs the editor with the real focus code; `g1\compare_game_top_mount_bottom.png`): the user's panel is `guis/doors/aco_door.gui` ("CLICK TO SCAN A.C.O. ACCESS CARD", e.g. `tim_func_static_1568`): hand on the button, arrow elsewhere; `windshutter1_gui` hand (and arrow after a click with the view held); elevator call `func_static_4316` hand. All 8 match.
- **Inferred, not run:** "`cursor 1` does nothing" rests on the disassembly alone; the A.C.O. door's arrow after a click; a point on the button outside its text window. Not checked on a client (nothing networked changed beyond removing a shared field).
- **Reported by the user 2026-12-09 (queued as T2, after V2): every mount model's thumbnail in Sandbox's spawn browser shows the error model.** The user suspects engine changes: Steam updated the engine today, and sbox-public's history has "Load mount browsers asynchronously and budget thumbnail rendering" (c2d7a8137), "Reuse model thumbnail scenes and render targets" (0753a9a79) and "Scene/map load rework + unify" (152708bc6). The thumbnail studio is a `Scene( isEditor: true, includeGameSystems: false )` (`ModelThumbnailRenderer`): a mount model whose loading or materials depend on a GameObjectSystem or the active scene would fail there. Also possible: today's mount changes to model loading (F7 `ModelLoader.Read` takes the decls; D1 `BakeParms`). The user checked: only Doom 3's thumbnails fail, other mounts' are fine, so it's in our mount (possibly exposed by the engine change). To check: the log at thumbnail time, and a bisect of the mount against the current engine.
- **Reported by the user after G1 (queued as G2, after V2):** the hand is drawn a bit off the crosshair (screenshot `...\images\24.png` in this session's folder). Known so far: both cursor images are 32x32 (pak000.pk4); the arrow's tip is at (0,0), the hand's fingertip at column 4, row 0, so with the image's corner at the aim point (as Doom3.exe's DrawCursor does; the game hides its crosshair while a GUI is focused) the fingertip sits 1/8 of the cursor's width right of the aim. Whether the screenshot's offset is only that, or also the cursor panel's units versus the world panel's pixel scale, is to be measured. Proposed: draw each image so its tip sits at the aim point.
- **Follow-up (same day, committed):** the cursor is also drawn at `LocalCursor`, so each player sees their own cursor where they aim; the shared `Gui.CursorX/Y` still drives routing, clicks and the host-run GUI. Editor check: with another "player's" cursor event injected elsewhere, the drawn cursor stayed at the local aim with the local image (A.C.O. door, shutter panel); it lingers 0.5 s after looking away. Host + client not run (needs the packaged mount; the user's game was running). Trap: the focus code re-sends the aim when it moves more than 0.25 GUI units, so a test that moves the player every frame overwrites injected events (freeze the body: `Body.MotionEnabled = false`).

**Package S2: two-sided shadow casting only where a light needs it (2026-12-09; committed). The engine's `Slot[]` churn is gone on `mc1_perf` (~920 MiB per 12 s → none); GC pauses 23 → 4 per capture; render-thread record 2.32 → 1.39 ms; the lounge unchanged.**

- **Reviewed by the main session:** the diff read (`Formats/ShadowFaces.cs` new, `MapBatches.Build` and `BuildTwoSided`, `MapLoader`); no temporary switch left; built offline (0 errors). Everything else is the agent's; harness, scripts and sheets in scratch `s2\`.
- **The rule:** "light point in solid or outside every area" isn't enough: most leaking lights sit in open areas. The test is a ray test at map build: per shadow-casting light, 500 lit sample points (weighted by light image × falloff × cos × `_color`, clamped as the shader samples), seeded per light so every machine gets the same; a ray whose only caster hits are faces turned away from the light (lit one-sided, dark two-sided) flags those casters. Hits within 1 unit of the light are ignored (lights on a face's plane). Matches 4,000 samples to ±2 parts.
  - Game agrees (dhewm3, one light, shadows on vs off): tim_light_3791 (open area 45, behind a soffit facing away) and tim_light_3883 (inside the snack machine's top) light the wall without shadows and leave it black with them, and the game's dumps list those models as casters. The mount with everything one-sided lit 259k and 11.7k pixels the game has dark; new and old identical (0 px).
  - Lights found (shadow-casting / outside every area, leaking / inside an open area, leaking): Mars City 1 316 / 6 (4) / 17; mc_underground 297 / 4 (4) / 22; Admin 432 / 2 (1) / 2; Alpha Labs 1 362 / 1 (1) / 9. On Mars City 1 light_4833 is caught; three lights the area rule alone would have picked barely leak.
- **Casters:** each area model and each batched placement is one caster; flagged parts: Mars City 1 31 of 2,665, mc_underground 54 of 2,400, Admin 4 of 2,610, Alpha Labs 1 9 of 2,588. Each material's flagged placements become one plain world-space `TwoSided` model; everything else is one-sided aggregates. Splitting the aggregates instead didn't help: 28 two-sided aggregates churned as much as all 361 (738 vs 754 MiB, 20–25 GCs); the same 28 as plain models gave none. Mars City 1: 28 two-sided models, 333 one-sided aggregates, 52 that don't cast; track median draws 912 vs 913. Load cost (harness, one thread): 0.27 s Mars City 1, 0.34 mc_underground, 0.45 Alpha Labs 1, 0.84 Admin, plus 0.07–0.28 s gathering triangles; not measured in the engine.
- **A/B** (`mc1_perf`, 3 rounds, fresh play sessions, alternated; old = F6's all two-sided):

  | | old | new |
  |---|---|---|
  | frame p50 | 4.31 (4.06–4.71) | 4.14 (3.98–4.39) |
  | frame p95 | 8.49 (7.54–10.17) | 7.19 (6.38–7.91) |
  | GPU | 1.81 | 1.75 |
  | render-thread record | 2.32 (2.13–2.56) | 1.39 (1.30–1.47) |
  | GC pauses per capture | 23.3, 366 ms | 3.7, 73 ms |
  | `Slot[]` per capture | 920–932 MiB | < 16 MiB |

  Also gone: `UInt32[]` 151–163, `BackendModel[]` 107–115, `List<GpuDrivenBucket>` 96–106 MiB per capture. A still camera at the lounge was inconclusive (the memo mostly hits while still).
- **Checks:** light_4833 alone at the lounge views: walls and pillars dark, floor lit through the windows, as the game and F6 (old vs new ≤ 0.01 mean, 41–496 px). Re-shoots vs F7's: 0021 313 px; 0022 6,504; 0001 116k (within its own noise 122k–173k); 0003 107k, all on the animated bioscanner in another pose (not touched by S2).
- **For Facepunch (engine, not edited):** 0 / 28 / 361 two-sided aggregates gave none / 754 / 738 MiB of `Slot[]` per 12 s (under "Borealis GPU-driven Bucketed") and 3 / 22 / 25 GCs; the same 28 as plain models none. Reading (residency inferred, not traced): a shadow view draws aggregates from the resident plan only when it has nothing else (`AggregateRenderFeature.cs:488`); a two-sided aggregate gets its own bucket (`BackendContext.GpuDriven.cs:399`, `:421`, `:480`), so any view seeing one draws everything through the combined path, whose record memo is kept per view object in a `ConditionalWeakTable` (`BackendDevice.cs:804–807`), indexed by batch record (`BackendContext.GpuDriven.cs:1008`, `:1222`) and grown with `Array.Resize` (`GpuDrivenRecordMemo.cs:62`). Two-sided meshes are refused residency (`MeshRenderFeature.Resident.cs:19`) and drawn CPU-driven in shadow views (`MeshRenderFeature.cs:671`), leaving the aggregates' plan alone. Not confirmed: whether shadow view objects are new each frame.
- **Open:** precomputing the ray test instead of at load; unbatched models (doors, movers, characters) still one-sided; area models that cast and get flagged (none on Mars City 1); moving lights tested only at their spawn place; func_static `noshadows` ignored; multiplayer (every machine builds the same flags); other maps in pictures.

**Package F7: LightWave normals, the rule from Doom3.exe (2026-12-09; committed). Normals now follow the game's: renderbump surfaces generate theirs, others use LightWave's own corner normals (smoothing groups and SMAN). The bioscanner's pole and the compcart now light as in the game.**

- **Reviewed by the main session:** the diff read (`Lwo.cs`, `MaterialDecl.HasRenderBump`, `ModelLoader.Read` taking the decls); built offline (0 errors); `0012_n.png` looked at (game | before | after: the compcart's faceting gone, its panels as the game's). Everything else is the agent's; draft, harness, sheets in scratch `f7\`.
- **The rule (Doom3.exe):**
  1. LightWave corner normals: polygon normal normalize((p1−p0)×(plast−p0)) (0x49F2E0); a corner starts from its polygon's normal and adds those of polygons sharing the same point index, in the same smoothing group (PTAG `SMGP`, 0x49BDEC) and within its surface's SMAN angle (0x49F400). SMAN ≤ 0 or no SMAN means flat (surface zeroed at 0x67FB10; only SMAN writes +0xA8, 0x49D431). File corner order kept (0x49B9C0).
  2. ConvertLWOToModelSurfaces (0x490020; LoadLWO 0x491FB0 from InitFromFile 0x492660): positions welded within `r_slopVertex` 0.01, UVs within `r_slopTexCoord` 0.001; a vertex is (point, UV, colour); without a renderbump a corner also needs a normal within `r_slopNormal` 0.02 of the first matching corner's and keeps it (0x490EA6). If the material's `renderbump` (idStr at +0x28, 0x48AC36) isn't empty, the file's normals are ignored and "generate normals" is set (0x4909E4). Only triangles (0x490A9F), only the first layer (0x490291).
  3. FinishSurfaces (0x48EC70) → 0x4E22E0: sil remap by exact xyz (0x4DB840), degenerate triangles removed, mirrored-texture vertices duplicated (0x4E1880), dupVerts (0x4E1550); with generated normals (0x4E2040): each triangle's unit normal added to its vertices, then per dupVerts pair n[v] += n[first], n[first] = n[v] (so with 3+ copies the first gets the last pair's sum), then normalized (0x6C5670; generic DeriveTangents 0x6C4AD0 read, not the SSE one).
- **The mount did:** every LWO corner smoothed with all corners of its surface at the same position and UV, area-weighted; SMAN, smoothing groups and renderbump ignored. Now `Formats/Lwo.cs` reads SMAN and SMGP and does the welds, vertex order, normal merge, mirror copies and the partial-sum quirk, skips degenerate triangles, and hands explicit normals to `Surface3D.BuildFrames` (unchanged; ASE unaffected).
- **Flat-bump single-light comparisons** (dhewm3 `r_skipBump 1 r_shadows 0` + `r_singleLight`; mount with flat bump maps, shadows off): bioscanner 0003 light_4767 cell 13.4 → 11.1, changed pixels 34.8 → 24.1; compcart 0012 light_4791 cell 20.2 → 15.6, 57.2 → 40.7; comrack 0022 unchanged; 0021 light_4833 10,347 px 35.0 → 10.6; 0015 doors light_4810 2,724 px 7.2 → 14.5: the game's `r_showTangentSpace 3` shows each bevel one flat colour, as the rule predicts; the old gradient was closer by chance; the gap is in how the mount lights that face (not looked into).
- **Re-shoots** (normal look): 0003 cell 15.2 → 13.6; 0012 9.5 → 5.4 (changed pixels 31.6 → 11.3); 0015, 0017, 0021, 0022 changed pixels all closer (20.1 → 9.8, 15.8 → 6.9, 31.2 → 12.9, 19.7 → 12.5). 0001 (its floor is worldspawn, untouched; the hangar lights vary between shot sets) and 0002 (fan noise) aren't meaningful. No same-code noise floor measured.
- **Affected:** all 716 LWO files load (offline harness `f7\lwoharness\`); 759 materials have a renderbump, 384 files a renderbump surface; 681 files change by more than 5° somewhere (383 on renderbump surfaces, 421 on others, mostly SMAN 0). comrack and mcdoor2frame unchanged. Inferred: renderbump-name lookups match the game's (extensions dropped); the SSE DeriveTangents like the generic; maps other than Mars City 1.
- **Open, for the user:** the same renderbump gate for ASE (the game has it, 0x48F439–0x48F44E); polygons over 3 corners (the mount fans them, the game skips them); first layer only (3 files: sab_shield1a, guardianroom, hellhalldown3); vertex colour from the LightWave surface colour (0x490D05; the mount uses white); 0015's door faces; tangent frames against the game's.

**Package F8: the sky's seams and colour (2026-12-09; committed). The camera cube's faces are now assembled as the game's, and the sky is drawn at the game's colour.**

- **Reviewed by the main session:** the diff of `TextureLoader.cs`, `IdTech4Mount.cs` and `AddSky` read; built offline (0 errors); `f8_game_before_after.png` looked at (six views, game | before | after: before mirrored, pale, split at yaw 45 and wedged looking up; after as the game). Everything else is the agent's; scratch `d1f8\`.
- **Faces:** edge matching of `env/cloudy`, `desert`, `hellsky4` shows a camera cube (forward +x, left +y, each image upright; up with forward at its bottom, down with forward at its top). The old turn table (3,1,2,0,3,3) left 15–27-level seams on all four vertical edges; the right one is turns 1,3,2,0,1,1 with every face mirrored left to right (cube lookups are left-handed, the world right-handed): seams 0.2–4 levels (the down face's 3–10 are in the art). A model of the old table predicted the mount's before shots exactly (the user's 21.png edge at yaw 45, 22.png's wedges). After: every axis, the yaw 45/135/225/315 edges and up-45 at four yaws match dhewm3. Enpro's desert sky too.
- **Colour:** the game's sky is the texel × the stage colour (commoutside .75 each: game 41.7/17.0/13.5 along +x); the mount showed 127.6/82.9/74.6 (the texel read as linear by `sky.shader`'s HDR format, the stage colour dropped). Now the sky material selects `F_TEXTURE_FORMAT2` 1 (8-bit RGB, sRGB read) and `SkyBox2D.Tint` gets the constant colour to the power 2.2 (`IdTech4Mount.SkyTint`): 39.5/14.2/10.6. No shader edit.
- **Not checked:** reflective camera-cube surfaces (e.g. `env/shell3`) get the corrected faces too (inferred right; not looked at); the down face against the game; `wobblesky` motion (not done); skies whose colour changes get white; Enpro's lighter translucent wedges and a Mars City 1 lit building section the game doesn't draw (world surfaces, not the sky); multiplayer.

**Package D1: func_door_1's blank door panel, and lock lights (2026-12-09; committed). The panel is the map's cover plate, which the intro cinematic removes (not fixed: needs cinematics); lock lights fixed.**

- **Reviewed by the main session:** the `BakeParms` diff in `MapLoader.cs` read; built offline (0 errors). Everything else is the agent's; pictures in scratch `d1f8\` (`d1_game_before_after.png`, `d1_logic.png`, `d1_uncovered.png`).
- **The panel:** the dark framed screen is `func_static_gui_hide` (a `hide`-key brush, `sflpanel6`, ~2×15×12 at (186 −1364 195)) right in front of func_door_1's gui2. dhewm3 with map logic off shows the same blank plate; with map logic on, the intro's dropship animation (`marscity_ship3`, `anim hangarend`, `frame 140 trigger trigger_remove_gui_block`) fires the relay that hides it, and the GUI reads "Checkpoint / GENERAL ACCESS / UNLOCKED". Firing the relay by hand in the mount hid it and the panel matched the game. The mount runs no cinematic entities (Phase 6), the same gap as 0001's orange fog. MP1's "5.4 change" was lighting noise.
- **Lock lights, fixed:** `doorlocklightg` is green at shader parm 7 = 1; func_door_1 (`shaderparm7 1`) drew red. Only batched statics had their `_color`/`shaderParmN` baked; doors, movers, skinned models and statics with a skin drew default parms until a script changed one. Now the map build gives such an entity a `Doom3ShaderParms` when a material of its reads parms and its keys aren't the defaults (`BakeParms`); it applies the parms when play starts on every machine, sends nothing. (Per-material overrides by name loaded as the error material: a reloaded scene finds overrides by name, and the mount registers only declared materials.) func_door_1 now green, func_door_9 red, tim_func_door_70 green, as the game. ~19 entities on Mars City 1 and 27 on Admin affected. Not checked: multiplayer, the cost of the extra live materials, the edit view outside play.

**Package MP1: multiplayer check of V1, P-perf, T1, F6, F4/F4b (2026-12-09; committed). Seven of eight items pass; one client-side portal timing defect fixed; func_door_1's door panel shows no content (host and client).**

- **Reviewed by the main session:** the `Doom3Areas.cs` diff read (doors looked at again at StartUpdate 21); built offline (0 errors). Everything else is the agent's; draft, scripts and host|client sheets in scratch `mp1\`. Package built from bcd6158a (then rebuilt with the fix) into `<engine>/mounts`; hosted from `mounttestingmap`; connected client and a late joiner.
- **Passed:**
  - Portal culling on the client: the same 13 door portals shut on both; func_door_1's team opened on the host, the GUI behind it (func_door_9/gui 2) showed and hid with it on the client (open 2.52 s host, 2.51 s client); over 137 GUIs, in the game layer exactly when shown; a late joiner got a held-open door's portal open.
  - A click from the client on `windshutter1_gui`, 3,059 units from the host behind a shut portal: the script ran on the host, both shutters turned on both machines. A joiner's first look showed the click's sequence mid-transition (a GUI out of view fires due `onTime`s on its first drawn frame, then ~0.7 s of transitions); the second look matched.
  - Fx light reuse: `func_fx_13` and `tim_func_fx_14/15` start and light at the same game times on host, client and late joiner, one reused light object each. Unresolved: `tim_func_fx_15` peaked at 73.3 on the host and 42.6 on the joiner, with a few extra short flickers (watches started 350 ms apart at 67 vs 85 fps; sampling may explain it).
  - The airlock (mc_underground): `airlock1_door1_open` fades `airlock1_door2_light` white → red and `airlock1_door1_light` red → white on host, client and joiner by game time, all three channels moving (from the engine lights' colours; not rendered).
  - The fan light's record matrix equal on host and client at the same game times.
  - Pair views 0005, 0009, 0012, 0016 and the lounge 0021: client equal to host (mean difference 0.69); no white dots; the sign at normal width. Spinner direction not judged from pictures.
  - `doom3_pos` on a game client prints the client's own camera.
- **Fixed:** a client's door portal disagreed with its drawn door for a frame or two per opening and shutting (1, 2 and 4 frames in three runs; never on the host). FixedUpdate runs before StartUpdate, so a client's synced door sits at its physics place (`Doom3EntitySync.PlaceForPhysics`) until `Interpolate` (StartUpdate 20); `Doom3Scripts.Update` (10) asked `Doom3Areas` before that through a moving-image light (`Doom3Light.MayBeSeen`). `Doom3Areas` now looks at the doors again at StartUpdate 21. After: 0 disagreements in 3 runs. Not covered: moving-image light records on a client may use the earlier look for a frame; once, before the fix, a client's drawn door itself read open/shut/open on three frame ends (not looked into); the listener's cost not measured.
- **Found, not fixed: func_door_1's `uac_doorparm` GUI shows no content in the world**, on host and client, used or not, first thing in a fresh session too. The GUI draws something (turning it off changes the area by mean 5.4), but only dark; F4's flat render of the same file shows its content. A dark framed screen sits there that isn't the GUI and stays with func_door_1's renderers off; its owner is unknown. Next: `scene_trace` from the shot camera to name it; move the GUI 2 units toward the camera; a dhewm3 reference shot at the pose.
- **Not tested:** spinner direction on the client from pictures; pictures of the airlock and fan light; a joiner's fx catch-up at the moment it joins; a joiner arriving mid-fade on mc_underground.
- **Side effects:** `doom3_pos` wrote the clipboard twice (text put back; other formats not); the editor's active scene tab in `mounttestingmap` is now `main`; nothing saved in the test project.

**Package V1: `.proc` portals and area visibility (2026-12-09; committed). GUIs, particle systems and moving-image light records in areas the camera can't see are culled; `mc1_perf` frame p50 6.66 → 4.81 ms.**

- **Reviewed by the main session:** the diff read (`Proc.cs` portals, `Doom3Areas.cs`, the GUI, door, particle and light changes); the empty temporary `PerfAB.cs` removed; built offline (0 errors). Everything else is the agent's; draft and scripts in scratch `v1\`.
- **Portals:** `interAreaPortals { numAreas numIAP`, then per portal `numPoints positiveArea negativeArea ( x y z ) …` (`Proc.Portals`). The points' right-hand normal points into the negative area (3,921 portals on every base and RoE map that way, none the other; 207 not probeable). Numbered from 1 in file order (FindPortal 0x4b8060 returns index + 1; SetPortalState 0x4b7750).
- **Doors** (gamex86): idDoor finds its portal at spawn (`FindPortal(abs bounds)`, 0x10061a3e) and posts `closePortal` unless `start_open` (0x10061a67); the team opens it when it starts to open (state 0, 0x100623ed/0x100624c9) and shuts it (state 7) when the master gets back to pos1, for every shown door (0x10062210, 0x1005f760); Hide opens it (0x1005ee04), Show shuts it at pos1 (0x10061c1a). `func_portal` toggles its own. No script, map, def or gui calls `openPortal`/`closePortal`. The mount: shut while the door is shown and exactly at its shut position (`Doom3Door.IsAtShutPosition`, from the synced position on clients); a portal several doors find is shut only while all are. 21 of Mars City 1's 42 doors find a portal; 13 portals shut at spawn.
- **The flood** (Doom3.exe 0x4b8c90 on; `Components/Doom3Areas.cs`): from the camera's area with the frustum's four sides; per portal skip it if shut (`blockingBits & 1`, 0x4b8cb4), already on the chain, or the eye more than 0.1 behind it; within 1 unit pass unclipped (0x4b8cd7, 0x4b8cff); else clip and continue with planes through the eye and the clipped edges plus the portal's plane. Cached per camera; recomputed when its transform, fov, the screen size or a door portal changes. Everything counts as seen when it can't tell (not a Doom 3 map, the `.proc` not kept, camera in solid or outside every area). Cost (`Doom3Areas.Flood` scope): 0.0083 ms/frame (0.0076–0.0091), slowest 0.03–0.05.
- **GUIs:** `IsShown()` also needs a visible area: the GUI's middle and four points 40% to its corners, 1 unit in front (if any point is in solid or outside, always drawn: 4 of 137). A hidden panel also leaves the cameras' game layer (`WorldPanel.RenderOptions.Game`; `Enabled` would delete and rebuild its tree), so it's no longer an empty custom object in the translucent pass. GUI logic unchanged: the mount already runs a GUI's clock only while shown, as the game does when drawing it, catches up on its first shown frame, applies state, named, trigger and activate events whether shown or not, and brings a hidden copy up to now before cursor or button events; the shared host-run state is as before.
- **Also culled:** particle systems (fx ones too) by an allocation-free walk of the area tree with their bounds (`CanSeeBox`) after the frustum test; moving-image light records (`Doom3Light.MayBeSeen`) with the light's box. Not measured apart.
- **Before/after** (`mc1_perf`, 33.33 ms/frame, ~1,040 frames, 3 rounds alternated, fresh play session, 1138x630; ms/frame, mean and spread):

  | | old | new | without the layer switch |
  |---|---|---|---|
  | frame p50 | 6.66 (6.09–7.42) | 4.81 (4.34–5.38) | 5.06 |
  | frame p95 | 13.5 (11.6–16.1) | 9.6 (8.2–11.7) | 10.6 |
  | GPU | 2.59 | 2.12 | 2.34 |
  | `Doom3Gui.Update` | 0.561 | 0.252 | 0.283 |
  | `GuiPanel.DrawWindow` | 1.046 | 0.330 | 0.344 |
  | `UI.BuildCommandList` | 1.542 | 0.540 | 0.569 |
  | `Borealis Record` (render thread) | 4.52 | 2.60 | 3.36 |
  | `Borealis Custom Object` | 2.57 | 0.81 | 1.52 |

  Main-thread allocation ~24 → 15 KiB/frame. Three small fixes went in after these numbers (smoke-run, not re-measured).
- **Checks:** 83 poses along the track, culling off/on/on: median difference 0 inside culled GUIs' rects; the top ones were the weapon bob, smoke and a dark wall (before particle/light culling existed). Three doors with a GUI behind: the GUI shows on the door's first frame of movement and hides on the frame it shuts. A culled GUI's `SetState` applies at once; on its first shown frame its clock equals the scene's. Re-shoots 0005, 0012, 0022 within noise (the only check covering particle and light culling). Not checked: a door panel's display after its door was used.
- **Multiplayer not run** (needs the packaged mount and a host + client); GUI event and network code unchanged; a single-process stand-in sent cursor/button/focus events from another connection to a GUI the host can't see and it caught up and took the click. Untested: a client's door-portal state from synced positions; the layer switch on clients.
- **Left for the user:** `start_open` doors never shut their portal (in the mount their pos1 looks open; whether the game shuts it at pos1 isn't settled; comm1 has one); `func_portal`s stay open (host-only state; 20 across 5 maps, none in Mars City 1).

**Package P-perf: camera track, allocations, fog-light scan, moving-image lights, video hitch, fx light churn (2026-12-09; committed). The user's 865-draw spot wasn't reproduced; the big costs found are engine-side.**

- **Reviewed by the main session:** the diff read (fx light reuse, light record buffers, video catch-up and the rest); the temporary A/B switch `PerfAB.cs` removed; built offline (0 errors). Everything else is the agent's; draft and captures in scratch `pperf\`.
- **Camera track** (`Components/Doom3CameraTrack.cs`): text tracks in `FileSystem.Data` `doom3_tracks/<name>.txt`, with lines `key x y z pitch yaw roll`, `pair 0022`, a pasted `doom3_pos` line, `seconds s`, `hold s`, `fov f`, `map …`. `doom3_track_play <name> [ms per frame]` advances fixed track time per drawn frame with the player's camera controls off (same views every run); `doom3_track_record <name>` / `doom3_track_stop`; `doom3_track_add <name>` appends the current camera. Captures are wrapped from outside (`profiler_start`, play, `profiler_stop`; the engine's capture API is internal). Recording a moving camera is untested. Mars City 1 track `mc1_perf` (34 keys, 33.5 s of track time: 0012's corridor, the windows 0013–0017, the lounge 0021, reception 0022/0023).
- **Baseline** (1138x630 4xMSAA; the user on the PC, frame p50 drifted 5.0–6.2 ms between sessions with the same code, so CPU time, allocations and GC only): p50 6.8 ms, p99 28 ms, 45 KiB/frame main thread, 19 GC pauses (531 ms) per run; GUI drawing 2.4 ms, `UI.BuildCommandList` 3.1, `WriteTransforms` 0.63, `Doom3Gui.Update` 0.77; one `GuiVideo.Frame` took 940 ms. F4b's masked layers cost ~0.3 ms of render-thread record (custom objects 1.77 → 2.11, `Borealis Record` 3.54 → 3.83; ~8%), so F4b isn't the cause. F5 not toggled (shader edit).
- **Engine side, found:**
  - **GC spikes:** `GpuDrivenRecordMemo.Slot[]` (render thread) grows ~1 MiB a frame; memos are per view object and shadow views are pooled by atlas region. Aggregates one-sided vs two-sided (F6): the allocation disappears with one-sided, GC pauses 21 → 7.5 per run (307 → 116 ms), render-thread record 3.17 → 2.74 ms; GPU unchanged (2.23 vs 2.18). Area models don't cast; aggregates stay GPU-driven. Lead: `MeshRenderFeature.Resident.cs:19` refuses `ShadowTwoSided` for resident meshes.
  - **The translucent pass:** world-panel GUIs (1.7–2.2 ms of record), blended mount renderers (1.3–2.6) and particles (~0.6), with overlap. World panels and `Doom3ParticleMesh` are `SceneCustomObject`s, never GPU-driven in the in-order translucent list (`MeshRenderFeature.DrawsGpuDriven`): each ends the batch and gets its own block (0.1–0.6 ms); blended draws between panels stop them sharing one. Mount materials look GPU-driven (the device's "left CPU-driven" report was empty; no positive control, so inferred).
- **Mount fixes:**
  - Allocations: `BBox.Corners` iterators → `BBox.Transform` (particles); `Predicate<SoundSlot>` lambdas, `Where`/`ToArray`/`Max` removed from the sound emitters; light records (`Doom3LightRecord.Write` into a kept buffer), light parms and fx parms reuse buffers.
  - `Doom3FogLights.Collect` rescans only when lights change: 0.048 → 0.001 ms/frame.
  - Moving-image light records are written only while the light can be in the camera's view (reflection probes keep the last matrix meanwhile).
  - `GuiVideo`: a video caught up past its end goes straight to its restart (or close) instead of decoding to the end in one frame: the 940 ms hitch is gone, same picture.
  - Fx lights are kept (disabled) between an action's starts and lit again (`Slot.LightOn`), instead of a new object, light and record each cycle; unmeasured on the track (fx barely runs there); a client's catch-up through reused lights untested.
- **After** (final code but the `LightOn` fix, 3 runs): p50 5.21 ms (5.03–5.39), p95 9.4; ~25 KiB/frame main thread (~13 of it the driver script); no video hitch; still ~21 GC pauses per run (the engine's `Slot[]`). The old-vs-new A/B ran while a hotload had broken the mount on both sides (fx and sound decoding failing), so only for paths that ran: 49.3 → 36.5 KiB/frame, `Doom3Light.Draw` 0.107 → 0.077, `Doom3Particles.Systems` 0.099 → 0.081, `Doom3LightRecord.Rewrite` 0.025 → 0.009 ms. No frame-time claim.
- **Visual check:** 0002, 0005, 0021, 0022 re-shot; changes within the noise of two shots of the same code.
- **Not fixed:** `WriteTransforms` (caching masters saved 11%, reverted; networked code untouched); GUIs behind walls (5.2 of the 7.4 GUIs drawn on the track; a ray test is unsafe with clip brushes; the game's `.proc` portal flood, not loaded by the mount, is the proper fix); painter-table allocations (engine); `Doom3Gui.Tick` strings; `sbyte[]` under the sound emitters (seen only on the broken mount). Zero steady allocation not reached. Multiplayer not run (nothing networked changed).
- **For upstream:** two-sided aggregate shadows' memo churn (~1 MiB/frame, +0.4 ms record); `SceneCustomObject`s (world panels) splitting GPU-driven translucent batches.
- **For the user:** keep two-sided aggregate casting or limit it to where it's needed; load `.proc` portals for GUI culling; particles as ordinary meshes (P1 redesign); `WriteTransforms` change tracking (needs a multiplayer run); a `doom3_pos` line at the user's slow spot.
- **Traps:** a hotload can null out `mount.Decls`: fx then throw every frame and GUIs show raw `#str_` keys; a new play session fixes it. Leftovers in the data folder: `doom3_tracks/` (`mc1_perf`, `hold0013`, `smoke_*`, `shots/`) and `doom3_mirror/reshoots/*_pperf_*`.

**Package T1: `doom3_pos` and profiler scopes (2026-12-09; committed).**

- **Reviewed by the main session:** `Components/Doom3Position.cs` and the shared conversion in `Mirror/Doom3Mirror.cs` read, plus the scope pattern in a sample of files; built offline (0 errors). Everything else is the agent's; draft and captures in scratch `t1\`.
- **`doom3_pos`** (plain `[ConCmd]`, runs on whichever machine types it): one line to the log and the clipboard (`Sandbox.UI.Clipboard`), e.g. `doom3_pos: map game/mars_city1 (doom3) | doom eye (-2643.31 -2798.84 252.25) angles (pitch 3.85 yaw -111.4 roll 0) | setviewpos -2643.31 -2798.84 252.25 -111.4 | sbox eye (…) angles (…)`. Not a Doom 3 map → `not a Doom 3 map | sbox eye …`. The mirror's conversion is shared, not copied (`Doom3Mirror.MapToWorld`/`WorldToMap`, the map's world entity as the frame).
  - dhewm3 as a black box: `setviewpos <x> <y> <z> <yaw>`, no pitch (five arguments print the usage); z is the eye, not the feet; Mars City 1's intro moves the player ~150 frames after load and `setviewpos` is ignored from then on.
  - Tested: editor, camera held at pair 0022's view, the line's eye and angles equal the pair's dhewm3 capture; the printed `setviewpos` pasted into dhewm3 lands on that eye exactly. From the player's own camera the eye is 64 above the feet where Doom's is ~68, so dhewm3's player stands ~4 units lower. Not tested: a game's console, a packaged game, a client, a map under a moved parent.
- **Profiler scopes** (`static readonly ProfileScope`, `.Start()`; `ProfileScope.Open` only in map building), as children of the engine's own `System.<Class>.<name>` and `<Type>.Update` scopes: `Doom3Gui.Build/Tick/Sync/VideoSounds`, `GuiTextAtlas.Update/Repaint`, `GuiPanel.DrawWindow/DrawMaterial/DrawText`, `GuiMaskBaker.DrawLayer/DrawWorkedOut`, `GuiVideo.Frame`, `Doom3Particles.Systems/Wounds/Smoke`, `Doom3ParticleDraw.Set`, `Doom3ParticleMesh.Render`, `Doom3Scripts.Frame/RunFx/ServicePosted/MoverPhysics/Run/PlaceMoversForDrawing/Animate`, `Doom3Weapons.RunRuntimes/Tick`, `ScriptRuntime.RunThread/CallEvent`, `Doom3EntitySync.WriteTransforms`, `Doom3Light.Draw`, `Doom3LightRecord.SetMatrix/Rewrite`, `<Type>.Animate` for sound emitters, shader parms and fx, `Doom3FogLights.Collect/Write`, `Doom3TranslucentDraws.Look`, `Doom3Mirror.ParseView/Hide`, and `MapLoader.BuildScene/ReadFiles`, `MapBuilder.AddWorld/AddReflectionsAndSky/AddEntities`, `MapBatches.Build`. Nesting checked in a capture; never fired (nesting unverified): `ScriptRuntime.*` (no threads running at the time), `GuiVideo.Frame`, map building, `Doom3ParticleMesh.Render`, the mirror's.
- **Baseline** (editor play, Mars City 1, pair 0022's view held, 3 s, p50 8.9 ms, p95 15.1 ms; inclusive per frame): `GuiPanel.DrawWindow` 1.42 (203 windows; `DrawMaterial` 0.81, `DrawText` 0.31); `Doom3EntitySync.WriteTransforms` 0.92 per fixed step (~0.53 per frame); `Doom3Gui.Update` 0.71 (137 GUIs; `Sync` 0.30, `Tick` 0.19); `Doom3Scripts.Animate` 0.34 (`Doom3Light.Draw` 0.11, `Doom3SoundEmitter.Animate` 0.08; ~15 KiB/frame allocated, mostly `Predicate<SoundSlot>`); `Doom3FogLights.Collect` 0.10 (scans ~410 lights every frame); `Doom3Particles.Systems` 0.10 (allocates `BBox.Corners` iterators); `GuiMaskBaker.DrawLayer` 0.10; `Doom3TranslucentDraws.Look` 0.4–0.65 per call every 0.5 s.
- **Side effects of the tests:** the user's clipboard was written and put back; dhewm3 wrote its usual files in `Documents\My Games\dhewm3` (log, console history, `base\maps\game\mars_city1\textures\objective1/2.tga`, a black `base\screenshots\shot00001.png`); configs restored to their hashes.

**Package F6: light shape (2026-12-08; committed). Light images move, the lounge's light through walls is gone, 0013's ceiling edge is dark, `parallel` lights shade from afar, the airlock's light changes colour (not run in play).**

- **Reviewed by the main session:** the diff read (all nine files); built offline (0 errors); `lounge_twosided.png` looked at (game | before | after: walls and pillars lit from behind before, dark after as in the game). Everything else is the agent's; draft, tools, references and sheets in scratch `f6\`.
- **Light-stage texture matrices, fixed.** The record (`Doom3LightRecord`) grows from 6 to 8 texels: the light stage's matrix rows, the first with the repeat mode (0 wrap, 1 clamp, 2 zeroClamp). The shader samples the image through it with matching gradients; the box clip stays on the untransformed s, t, falloff. `Doom3Light` works the matrix out every frame when it reads the time and rewrites the record only when it changed (`SetMatrix`); lights whose image moves get a record component; fx lights too (`Doom3Fx`). Seen: fanblade3's turn matches the game (light_5268 alone, t 0 → 100 ms, change correlation +0.75; −0.75 if it turned the wrong way). 0002 as a whole still moved away from the game (unresolved).
- **0013's ceiling, fixed.** F3's clip had removed the lit cross; the rest was the ceiling at z 320 exactly on light_4796's box edge, where `lights/triangle1`'s brightest row sits; the material is `zeroClamp` and the game leaves it dark. Changed pixels 42.6 → 14.5.
- **`parallel`, fixed.** Doom3.exe 0x4cb56b shades a parallel light from origin + normalize(axis·center)·100000 (flag at renderLight +0x3B, gamex86 0x1004dce4); the engine light stays at the centre. Mars City 1's two are `nodiffuse nospecular`, so nothing was seen rendered.
- **`light_origin`/`light_rotation`** are now read for every light (`LightPlacement`, gamex86 0x1004d270/0x1004d3fe), not only volume lights.
- **0018's door frame: no fix needed.** light_5364 (on the swing lamp's `bone2`) leaked 29 units past its box onto the closed door before F3; the game doesn't list the door under it, and its box at rest matches. What's left is F2's dimness (tim_light_3851 alone: 14.1 vs 21.3).
- **The lounge (user's report), fixed: one-sided shadow casting.** light_4833's point (−4440,−1680,1072) is outside the map hull, so the walls between it and the room only face away from it; s&box shadow maps draw only light-facing faces unless a renderer is `TwoSided`. Area models and aggregates now cast `TwoSided` (`MapBuilder.ShadowsOf`). Translucent materials don't cast (Doom3.exe sets noShadows after parsing, 0x48b157, same bit as the keyword at 0x48a7a4): `MaterialDecl.CastsShadows` now excludes them, and `IsTranslucent` moved into `MaterialDecl` unchanged. Why F3's global two-sided test went wrong: the glass blocked the light. 0021 cell 5.7 → 3.8; two-sided alone moved 0001 35.0 → 25.0, 0003 36.1 → 31.4, 0021 25.3 → 22.6 (changed-pixel error). The room faces lit only in the mount were light_4833's. Screenshot 18's view not shot.
- **The airlock (mc_underground), fixed, not run in play.** `crossFadeEnt` fades the lights between red and white with `ent.setColor( c_x, c_y, c_z )`; the event is three floats (gamex86 0x101a1482); the mount read argument 0 as a vector, (r, 0, 0). `Doom3ShaderParms` and `Doom3Light` now read three floats. No other handler makes this mistake (checked against `doom_events.script`).
- **Before/after** (no post-processing; "synced" = the mount's clock at the pair's game time):

  | pair | game | before | after | cell before → after | changed pixels: error before → after |
  |---|---|---|---|---|---|
  | 0001 | 14.9 | 7.6 | 6.7 (synced 8.7) | 7.3 → 8.3 (synced 6.2) | synced 25.1 → 13.7 |
  | 0002 | 17.5 | 8.3 | 8.3 | 9.2 → 9.2 | 22.1 → 30.2 (fan, unresolved) |
  | 0003 | 28.8 | 13.9 | 13.0 (synced 13.8) | 15.6 → 15.8 (synced 15.5) | synced 44.8 → 36.0 |
  | 0005 | 50.1 | 57.7 | 57.6 | 10.1 → 10.1 | 18.4 → 8.4 |
  | 0012 | 70.6 | 68.6 | 68.6 | 9.5 → 9.5 | 36.0 → 36.8 |
  | 0013 | 19.0 | 16.2 | 14.0 | 4.9 → 5.0 | 42.6 → 14.5 |
  | 0014 | 32.4 | 28.8 | 29.0 | 3.7 → 3.5 | 978 px, 2.6 → 9.2 (thin floor strip, likely a zeroClamp edge) |
  | 0021 | 22.7 | 25.4 | 21.9 | 5.7 → 3.8 | 25.3 → 22.6 |
  | 0022 | 25.0 | 20.0 | 19.9 | 5.0 → 5.1 | 19.5 → 17.4 |

  0006, 0015, 0017, 0018, 0019: under 1,000 changed pixels each.
- **Cost** (`profiler_capture`/`profiler_compare`, A/B three times, busy PC): moving images, 4 lights in Mars City 1: script update +0.02 ms/frame (under 0.009 in one round), allocations unchanged; hell1 has 78 such lights, ~0.4 ms extrapolated, and each writes its record every frame even unseen. Two-sided casting: frame p50 unchanged; GPU cost unmeasured.
- **Inferred:** zeroClamp as black edge texels; images without a clamp keyword wrap; parallel lights' shadows; the airlock in play.
- **Not done / open:** unbatched models still cast one-sided; a translucent surface inside an area's merged model casts if any other surface there does (the area renderer casts when any surface casts); moving-image lights could write their records only when visible (P-perf); the airlock check in play; 0002's fan corner.

**Package F4b: GUI stages masked by a `maskcolor` stage (pair 0005's dots) (2026-12-08; committed). All 48 such GUI materials now blend as the game does; costs measured with the engine's profiler.**

- **Reviewed by the main session:** the diff and the new `Gui/GuiMaskBaker.cs` read; built offline (0 errors); `pair_0005_crop.png` looked at (the white dots gone, as in the game; a faint grid behind the schedule text remains in the mount, not in the game, not looked into). Everything else is the agent's; draft, tools, references and sheets in scratch `f4b\`.
- **The game's blend, seen in dhewm3 with test materials:** the mask stage sets the destination alpha to image alpha × stage alpha, replacing it. A masked stage adds its colour times that alpha; its own image alpha never reaches the colour. Each masked stage also changes the alpha the next sees: a·(1+srcA−a) after `GL_ONE_MINUS_DST_ALPHA`, min(1, a·(1+srcA)) after `GL_ONE`.
- **What each class got:**
  - 33 with one masked stage (30 static masks incl. `gui/static` on 372 windows in 340 GUIs, `star3`, `staticfade`, `ekg*flat`, weapon gridscrolls; 3 moving: `ekg3flat`, `ekg3`, `marsspin2`): the stage drawn opaque in a `Painter.BeginLayer` the window's size, at the mask stage's alpha, masked by its picture (placed and turned with `Tile`): src·m + dst·(1−m).
  - 15 chains (13 two-stage incl. `hud/mp/scanline3`, `menu/blackbars`; `fragbgmask` three-stage; `hell/stamina` three additive): worked out per texel on the CPU with the game's arithmetic, in gamma space, at most 128 texels each way, cached by material, matscale, time and colour values. Only `fragbgmask` is on an in-world GUI (alphalabs4 and d3dm3 frag chamber consoles).
  - Not a single draw: the painter has no custom materials and `Painter.MaskFill` is internal (no callers). Not a bake at load: no GUI-used material moves mask and stage together. Dropped: one texture painted per frame for all windows (exact colours, but each `Painter.Begin(texture)` makes a new context; +0.3–0.4 ms UI, +32–80 KiB/frame).
- **Code:** `Gui/GuiResources.cs` (`GuiMasked`, `GuiMaskImage`; a mask stage plus its masked stages become one `GuiLayer.Masked`), `Gui/GuiMaskBaker.cs` (new), `Gui/GuiPanel.cs` (draws masked layers, mirrored windows too; `Tile` internal), `IdTech4Mount.FindImage` (pixels for the CPU path). Drawing only; no timeline, time or network code.
- **Cost** (`profiler_capture`, `perf_cpu`, `perf_gpu`, `profiler_compare`; editor play mode, Mars City 1, A/B alternated three times; the user was using the PC, 90 fps cap on the hidden desktop, so CPU work and GPU busy time count, frame time doesn't). View 0022, 14 GUIs, 8 with masked layers:

  | measure | old | new |
  |---|---|---|
  | OnDraw self, ms/frame | 1.23 / 1.14 / 1.22 | 1.34 / 1.27 / 1.32 |
  | UI category, ms | 2.66 / 2.57 / 2.88 | 2.74 / 2.90 / 3.11 |
  | Allocated, KiB/frame | 31.8 / 28.6 / 29.3 | 31.1 / 27.5 / 26.9 |
  | GPU p50, ms | 3.15 / 3.14 / 3.17 | 3.66 / 3.36 / 3.34 |

  About +0.1 ms CPU, +0.1–0.5 ms GPU, allocations unchanged. The CPU path: the fragchamber GUI drawn flat every frame costs ~1.7 ms/frame for the whole GUI (first version 33 ms); no before number. View 0005 was within noise (load swung frame p50 7.6–16 ms). Main menu not drawn by the mount, not measured.
- **F5's cost (lit translucent surfaces), measured here with a temporary shader toggle (removed):** glass view GPU 7.73→8.02, 5.49→5.43, 5.74→5.53 ms (Translucent Forward 3.27→4.04, 2.49→2.27, 2.35→2.34); 0022's view 3.01→2.99, 2.98→3.01, 3.00→3.35. Nothing above the noise (~0.2 ms on the busy machine). Not measured: lit translucent particles or heavy overdraw. Seen, unexplained: the window's "UAC" decal looked brighter with the light loop skipped than with it on.
- **Pictures, flat at 3000 ms against dhewm3** (error to the game before → after): `aco_door` (`star3` + `gui/static`) dots gone, 38.41 → 37.76; `uac_door` 20.67 → 20.64; `healthstation` (EKG pulses now only through their mask) 44.10 → 41.33; `fragchamber` bright band gone. Regressions: `cpu_two` identical, `machine1` 32.07 → 31.92, `flightschedule` 21.74 → 21.63 (loses the dots); layout unchanged.
- **Inferred:** `Painter.Mask` rotation turns as `Fill.WithRotation` (only the unused `marsspin2` rotates a mask); the CPU path in-world (fragchamber checked flat only). Not modelled: the game's clamp between additive stages; a mask stage whose condition is off (none exist).
- **Open:** fragchamber's ~1.7 ms/frame while in view (could work out at the GUI's tick, smaller, or 256 texels at ~4x); 168 non-GUI materials with the same maskcolor + DST_ALPHA pair (BFG blasts, monster fx) left as they were.

**Package F5: the video disk drawn without its disc (pair 0010) (2026-12-08; committed). Two causes, each a class of materials; both fixed.**

- **Reviewed by the main session:** the diff of `surface.shader`, `MaterialDecl.cs`, `MaterialLoader.cs` read; built offline (0 errors); `sheet_0010.png` looked at (game | fullbright | before | after: the disc's cyan rings and hub now as in the game, the tray hidden under it). Everything else is the agent's; draft, tools and sheets in scratch `f5\`.
- **The entity:** `item_videocd_18`, `models/items/videocd/videocd_world.lwo`. Surfaces: `models/items/pda/cd1` (tray, alpha-tested, drawn), `cd2` (the disc: `translucent`, then a `blend diffuseMap` stage with `alphaTest 0.5`, bump, specular; missing), `cd2fx` (`translucent`, a rotating bump and specular: glints), `pda.tga`.
- **Cause 1: lit `translucent` materials got no light.** The shader ran the light loop only when not translucent, so a translucent material whose stages are all lit added nothing. The game lights them (Doom3.exe has `r_skipTranslucent`, "skip the translucent interaction rendering"). Now a translucent surface's lights are added over what's behind before its stages are drawn on top; where a layer's diffuse alpha fails its `alphaTest`, that layer adds none.
- **Cause 2: `translucent` then an alpha-tested stage is perforated in the game.** From Doom3.exe: the material's coverage (+0xC0) is written as keywords are read: `forceOpaque` 1 (0x48a92c), a stage's `alphaTest` 2 (0x489c13), `translucent` 3 (0x48a8aa); last one wins; only if none was written is it worked out from the stages (0x48b0e9); screen readers are turned back to 3 after parsing (0x48b234/0x48b267). `MaterialDecl.DeclaredCoverage` (enum `Coverage`) replaces `IsTranslucentKeyword`/`IsForcedOpaque`; `MaterialLoader.IsTranslucent` follows it. With only cause 1 fixed, the tray's cut-out showed through the disc.
- **Affected** (base + d3xp, 295 lit `translucent` materials, `f5\tools\coverage*.py`):
  - 19 become perforated: `cd2`, Mars City's `mc_radardish`/`mc_radardish2`, `desknurnies1`, `fanvent`, `glass_on_floor2`, zombie hair/backs, wraith wing, goggles `gog`/`dgog`, chainsaw `chain*_invis`, d3xp `glasses_d`, `icicles1`. None reads the screen or runs a program.
  - 276 stay translucent and are now lit: `chiglass1blue` (Mars City windows), lit decals (`military_logo`, `arrow1`, logos, floor stripes; these drew nothing before), `_invis` weapon skins, webs, some particle materials, `cd2fx`.
  - 5 unlit `translucent` + `alphaTest` (`berserktripp`, `lost_fx`, three d3xp `*_burn`): unchanged.
- **Seen elsewhere:** `military_logo` on mal_func_static_1739 now drawn where the game draws it (slightly fainter, the known darkness); `chiglass1blue` see-through with a faint green tint in both (no before shot: shows no regression, not a gain).
- **Inferred:** that the game adds translucent interactions on top (ONE, ONE) with a LEQUAL depth test; the per-layer alpha test on translucent lit layers (no shipped material reaches it after cause 2).
- **Not checked:** cost (particles and glass now run the light loop with shadow lookups per pixel under overdraw); whether the game shadows translucent interactions (the mount does); `fanvent`, the radar dish, `pl_can_*`, `cd2fx`'s glints in pictures; flatgrass; multiplayer (no network code; every machine builds materials alike).
- **Trap:** a plain camera hold from `run_csharp` renders the mount nearly black: the player's controller moves the camera back each frame and the mount culls by the camera's position. Set `PlayerController.UseCameraControls = false` during the hold (`f5\cs\holdshot.cs`). `doom3_mirror_reshoot` reads pairs only from the real pairs folder.

**Package F4: GUI defects from the user's notes (2026-12-08; committed). Six of nine pairs fixed (four causes); 0005 root-caused, not fixed; 0004 and 0011 needed no GUI change.**

- **Reviewed by the main session:** the diff of `GuiPanel.cs`, `GuiText.cs`, `GuiTextAtlas.cs` read (including the forceaspect translate: a GUI point c+q lands at (c+q)·aspect); sheets `hold_0016` (Monorail Station sign: squashed and cut before, like the game after) and `laptop_flat2` (STATION LOCKED: cut off before, whole after) looked at. Everything else is the agent's; draft and sheets in scratch `f4\`.
- **Fixed:**
  - **0009, 0012 spinners turning the wrong way:** `Tile` gave the material `rotate` angle to `Fill.WithRotation` negated; the UI shader already rotates the sampling coordinates as the material matrix does (`RotateTexCoord`, ui_cssbox_batched), so the angle goes in as is. Seen in dhewm3 captures 20 ms apart: cpu_two's spinner turns anticlockwise; the mount now does too.
  - **0020 plasma flow running backwards:** a window's `rotate` went to `PanelTransform.AddRotation` unchanged, which turns clockwise on screen; the game turns anticlockwise (machine1.gui's charts move up ~13.5 GUI px per 100 ms in dhewm3; the mount moved down 13, now up 13).
  - **0016, 0023 text squashed and misplaced:** `forceaspectwidth`/`forceaspectheight` were ignored. From Doom3.exe: stored at window +0x6C/+0x70 (default 640/480); Redraw sets the draw context's scale to 640/w, 480/h; draws clip first, then scale about the GUI's corner; the simple-window redraw (0x53d490) never sets it. A dhewm3 test GUI (`f4\d3save\base\guis\f4test.gui`) confirmed: a full window's back colour, border and text scale; its children, simple siblings and a simple window's own forceaspect don't (why the game's files give such text windows an empty child). Done in `DrawWindow` with the painter.
  - **0007 "STATION LOCKED" cut off:** simple windows clipped their text to their own rect. Full windows push their client rect as a clip (0x522690) unless `noclip`; simple windows push nothing, so only parents clip their text (test GUI: text hangs out of a simple window, is cut in a full one). Simple-window text still goes into the text atlas: its region is the glyphs' bounds less what the parents clip.
- **Code:** `Gui/GuiPanel.cs` (both rotation signs, forceaspect, simple-window clipping; line layout cached by text, rect and style; `GuiTextLayout` lost `Clips`), `Gui/GuiText.cs` (`Bounds`: where laid-out glyphs land), `Gui/GuiTextAtlas.cs` (takes text its own rect doesn't clip). Drawing only: no timeline, time or network code, so the shared host-run GUI path is unchanged. No new per-frame allocations by reading; not measured.
- **0005 dots, root-caused, not fixed:** `gui/mainmenu/star3` is a `maskcolor` stage then a `GL_DST_ALPHA` stage; the mount skips the first and draws the second with its own alpha, so every dot shows at full strength. A painter layer masked by the first stage's picture removed the dots in-world, but was taken out: 48 GUI materials have this pair, `gui/static` among them (the static overlay on 340 GUIs), and it would add an offscreen layer and a batch flush per visible GUI per frame, unmeasured. The re-shoot `0005_…_f4` was taken with that experiment in, so it doesn't show the committed code. **The user wants it fixed (2026-12-08): package F4b after F5.** For all 48 materials, as cheaply as possible: first a single draw that reads both stages (or a texture baked at load where the two stages move together), and the offscreen layer only where nothing cheaper works; measure UI time before and after.
- **0004 white outline:** a render at the pair's camera with today's code has a dark bezel like the game's, and black behind the GUI. The pair predates F3's light-box clip; that F3 fixed it is inferred, not bisected.
- **0011 cursor blink:** not reproduced. The game blinks with a 400 ms period (flat capture and from the pair's camera every tic); the mount's values cycle at ~400 ms with the same fades, and drawing reads the colour every frame. What the user's session drew wasn't captured; frame rate there is the remaining suspect.
- **Regressions checked** (game vs mount, flat): Mars City 1 uac_door, reception, cpu_two, machine1, flightschedule (video); elevatorcall, bridgesignb, top_door_monorail (forceaspect), teleporter4 (window rotate), a caves map, uac_doorparm. Layout matches; remaining differences are the known brightness and grain. Main menu not checked.
- **Inferred or not modelled:** shear's sign (unchecked); the game clips forceaspect drawing by its parents before scaling, the mount after (differs only when scaled text would cross a parent's edge).

**Package F3: the mount casts far more shadow than Doom 3 (2026-12-08; committed). The premise was mostly wrong: the extra "shadow" was light leaking out of light boxes, which shadows partly hid. Fixed the leak; shadows made hard. The lounge item continues in F6.**

- **Reviewed by the main session:** the shader and `MapLoader.cs` diff read; the 0015 sheet looked at (the ceiling panel the leak lit is dark again, as in the game). Every other number below is the agent's. Flatgrass not run (by construction untouched: s&box's lights take the record-less branch, hardness only on map lights).
- **What changed:**
  - `Assets/shaders/idtech4/surface.shader`: a game light lights nothing outside 0..1 in s, t (after the divide by q) and falloff, that is outside a point light's box or a projected light's pyramid between start and end. `LightPlanes.TryProject` already said "outside of 0 to 1 it isn't lit"; the shader never tested it.
  - `Code/Resource/MapLoader.cs` `AddLight`: `light.ShadowHardness = 1` (the engine's default 0 is its softest). **Reverted by the user's choice on 2026-12-09:** map lights use the engine's default soft shadows again.
  - Both run the same on host and clients (shader; light built by every machine's map build), no networked state.
- **Root cause, seen: light outside its box.** The shader samples light images clamped. An image that isn't black at its edges (`lights/cloudscroll2`, …) lit everything inside the engine light's sphere (`|light_radius| + |light_center|`, far bigger than the box).
  - Mars City 1's hangar fill light_5253: box x 167..1657, engine sphere radius 3039 around (944,-1384,696). The start room (x ≈ -110..170) is outside the box.
  - dhewm3 never draws light_5253 at pairs 0002, 0003, 0017 (light dumps). With `r_singleLight 356` and shadows off, the start room is black apart from self-lit stages. The mount lit its floor with it: 0003's floor cell 47.7 → 26.3 with light_5253 disabled. After the fix, light_5253 alone in the mount at 0003 is black apart from the same stages.
  - Walls block part of the leak while shadows are on. That is why "all shadows off" brightened the mount so much in F2 (+10.1 on 0003, where the game's own share is +0.8).
- **Hard shadows, a separate fidelity change.** The game's are stencil-sharp (lounge floor: window-frame and table shadows). Hardness alone: changed pixels moved toward the game on 11 of 13 pairs (0014 33.8 → 6.9, 0017 17.6 → 5.9, 0018 31.1 → 14.5, 0021 27.9 → 19.5, 0022 31.6 → 21.0, 0003 30.8 → 18.5). Worse on 0006 (12.7 → 15.5) and 0019 (9.8 → 19.2; that floor's lamp swings, so possibly phase). Kept, then reverted on 2026-12-09 by the user's choice (soft shadows, the engine's default).
- **Clip alone:** 0015 36.4 → 5.5 (cell 8.8 → 3.7), 0017 17.9 → 6.2, 0021 65.5 → 14.9 (286 px), 0002 34.6 → 26.5, 0003 41.6 → 27.0, 0005 27.6 → 22.8. Worse: 0018, 18,766 px in the top-right door frame, 2.2 → 10.5, light not named; suspects F1's "normal lights ignore `light_origin`/`light_rotation`" or a bound lamp. Fix that light's box, don't loosen the clip.
- **Game's own shadow share** (dhewm3, `r_shadows 1` vs `0`, maplogic 0):

  | pair | game shadows | game no shadows | mount HEAD gain (F2) | mount after gain |
  |---|---|---|---|---|
  | 0002 | 13.7 | 16.8 (+3.1, nearly all the fan corner) | +8.6 | +4.9 |
  | 0003 | 22.8 | 23.6 (+0.8) | +10.1 | +3.2 |
  | 0017 | 20.7 | 21.1 (+0.4) | +1.0 | +0.2 |

  The 0003 remainder is mostly the bioscanners' `noselfshadow`.
- **Before/after** (no post-processing; mean luminance; cell = mean |mount − game| over 4x3; fresh editors; changed pixels = |before − after| > 8, error to the game there):

  | pair | game | before | after | cell before | cell after | changed pixels: error before → after |
  |---|---|---|---|---|---|---|
  | 0001 | 14.9 | 7.3 | 7.2 | 7.7 | 7.7 | 4335 px, 18.2 → 12.9 |
  | 0002 | 17.5 | 8.4 | 8.4 | 9.1 | 9.2 | 14763 px, 30.5 → 14.4 |
  | 0003 | 28.8 | 14.2 | 13.8 | 15.8 | 15.4 | 51275 px, 38.7 → 22.8 |
  | 0005 | 50.1 | 58.0 | 57.9 | 10.4 | 10.4 | 16817 px, 27.0 → 22.6 |
  | 0006 | 20.2 | 16.9 | 16.9 | 4.5 | 4.6 | 5543 px, 12.7 → 15.5 |
  | 0012 | 70.6 | 68.6 | 68.6 | 9.5 | 9.5 | 15179 px, 31.9 → 27.6 |
  | 0014 | 32.4 | 29.1 | 28.9 | 3.5 | 3.6 | 23954 px, 33.8 → 6.9 |
  | 0015 | 44.2 | 48.2 | 40.5 | 8.8 | 3.7 | 400134 px, 36.5 → 5.5 (ceiling lit by the leak, now black as in the game) |
  | 0017 | 20.7 | 16.0 | 15.3 | 4.7 | 5.4 | 19637 px, 17.9 → 6.1 |
  | 0018 | 18.6 | 13.3 | 13.2 | 5.3 | 5.5 | 38868 px, 17.1 → 12.4 |
  | 0019 | 6.0 | 2.6 | 2.6 | 3.5 | 3.5 | 1000 px, 9.8 → 19.2 |
  | 0021 | 22.7 | 23.7 | 25.4 | 4.4 | 5.7 | 204065 px, 27.9 → 19.5 (lit floor patches brighter than the game's: 70.9 vs 58.6) |
  | 0022 | 25.0 | 19.9 | 19.9 | 5.1 | 5.1 | 6218 px, 32.8 → 11.2 |

  Mean darkness is unchanged: the leak hid part of F2's "too dim" problem, it didn't cause it. The start room's floor is about 26 against the game's 41.
- **Not the cause (checked):** the `noshadows` flares beside the start room's lights (0.2); cinematic `post process` models and hangar1b's `_rest`; the fans' shadows (right: without them the mount lights a box the game leaves dark); 0003's dark right half (stays dark with all shadows off: F2's LWO normals).
- **Found, not fixed:**
  - **Per-surface `noshadows` / `twosided` in mixed models.** Only aggregates honour `MaterialDecl.CastsShadows`; area `rest` models, entity `_rest` models and LWO/ASE/MD5 renderers cast whatever their materials say. s&box's material `DoNotCastShadows` counts only when every material of the object has it (`SceneObject.UpdateFlagsFromMaterials`). A fix means splitting non-casting surfaces into their own renderer. No pair measurably needed it.
  - **`noselfshadow`** (bioscanner, mcitydoor2tex): estimated 0003 14.2 → ~16.7, 0002 8.4 → ~10.0 (proxy on HEAD with light_5253 off). **Decided by the user (2026-12-08): leave it.** They keep self-shadowing (turning their shadows off loses their shadows on walls and floors; a mount-side shadow path re-creates the engine's). Listed in `KNOWN_DEFICIENCIES.md`.
  - **Casters outside the box:** 303 of 13,797 base-game point lights have `light_center` outside `light_radius`; a caster between such a light's point and its box may shadow inside the box in the mount. Not measured.
- **Light through surfaces from behind (user, lounge 0021), unfinished; moved to F6 (light shape):**
  - dhewm3 at three lounge cameras (`f3\ref\lounge`): the game's floor has hard window-frame and table shadows from light_4833 (point at (-4440,-1680,1072), outside its box, behind the window wall; 1024² cube map over radius ~1900 in the mount). The mount's pattern was soft and shifted; hard shadows bring the edges back, the shapes still differ.
  - The window pillars' room faces are lit in the mount and dark in the game; lights not named.
  - Tried and dropped: a facing test (mixed; dhewm3's light_4871 alone, `noshadows`, lights the heater panel the test blacked out) and two-sided casting (0021 26.8 → 37.9, also worse on 0003/0005/0006/0018).
  - Still to do: `r_singleLight 261` (light_4833) at the three cameras against the mount with only that light on; screenshot 18's view (from above past the orange pillar). Also differs: the cola can's place and the window shutters' state.
- **Inferred, not seen:** that the game clips per pixel at the box (it may light whole straddling triangles); that only `cloudscroll2` and a few images leak; fx, projectile and weapon lights go through the clip untested, their hardness unchanged.
- **Traps:**
  - "All shadows off" in the mount isn't the game's no-shadow picture: walls stop leaked light only through shadows. Compare with dhewm3 `r_shadows 0`.
  - Leave-one-out (every other shadow on), not "only this light casts": with the others off their leaks flood in.
  - PowerShell `| Select-Object -First N` after a run_csharp call stops the pipeline and kills the next scripts.
  - The user's `dhewm.cfg` is all `seta` lines; put a changed line back with the Edit tool (keeps CRLF) and check the hash.
  - A plain `sbox.exe` of the user's may run beside the agent's editor; tell them apart by command line and parent.

**Reported by the user during P2 (2026-12-07), flatgrass in daylight unless said; not fixed:**

- **Muzzle flashes** of every weapon show two lobes with a wedge missing. Read from the files, not run: the flash is a `deform sprite` quad whose texcoords don't go around the quad (viewchaingun.md5mesh: (0,1), (0,0), (1,1), (1,0)); the mount places the corners and uses the game's triangles but keeps the model's texcoords. Whether Doom3.exe (0x4C2460) writes the texcoords, and which, is to be read. Given to the P2 round 2 agent.
- **Muzzle smoke** (chaingun) is near black over sunlit grass. Smoke against a bright background was never compared with dhewm3. Candidates: the material's blend darkens by design (then the game looks the same), or the mount's shader draws it unlit where there are no Doom 3 light records. Given to the P2 round 2 agent.
- **Particles in general** are too dark outside Doom 3 maps (user, same evening): not only the smoke. Both draw paths to be compared on flatgrass, on a Doom 3 map and against dhewm3 on a bright background. Given to the P2 round 2 agent with the smoke. Later the same evening: smoke such as the muzzle smoke is too dark and less transparent than the game's on Doom 3 maps too, so the cause isn't only the s&box map (per-particle colour and alpha against the game's, then the draw path, to be compared).
- **Impact ring of the plasma gun (and weapons like it) lies flat, facing up**, where the user remembers it facing the viewer. Not fx: it's the projectile's `model_detonate` (`plasmaimpact`, declared in def/weapon_plasmagun.def), whose ring stage (textures/particles/bfgballblast) has `orientation z`, the only stage of it that isn't `view`. So the ring lies across the detonation model's own z axis, and the mount gives that model no turn (world up). Which axis the game gives the detonation model (the surface normal, the projectile's direction, or something else) is to be read from the dll or measured with doom3-particle-trace (shots at a wall, the floor and at a slant), not assumed. Not given to an agent yet.
- **Weapon lights blink on and off** where the game's fade (user). Read from the files and the code, not run: the mount's muzzle light is `flashColor` at full for `flashTime` and then off (`Doom3Weapon.cs`, "image (`mtr_flashShader`) isn't used"). The game's light material does the fading: `muzzleflash` (materials/weapons.mtr) is `muzzleflashrandom[ time * 3.33 ] * muzzleflashtable[ (time + parm4) * 4 * Parm3 ] * Parm0..2`, the table running 0.45, 1, 0.65 ... 0.30, 0 clamped. To do: work the light's colour out from its `mtr_flashShader` stage each frame, as map lights and fx lights do (`Doom3Light.StageColor`), with the parms the dll gives a muzzle light (parm 3 and parm 4 to be read there), and its light image; check the other weapon lights the same way (projectiles' `mtr_light_shader` and `mtr_explode_light_shader`, the flashlight). Not given to an agent yet.
- **Allocations when firing Doom 3 weapons** are somewhat excessive (user). Not measured or looked into. To do: allocated bytes per shot and per held second for each weapon (GC counters around a scripted burst, host and client), then the sources by path: the weapon script VM's events and strings, the projectile and its visuals, particle emission and per-frame particle arrays, lights, sounds, sync messages. Fix what recurs per shot or per frame. Not given to an agent yet.
- **The whole scene is more vibrant than Doom 3's** (user): the game's lighting and colours are a lot flatter. Not measured. Probably the same question as the open "Alpha Labs 1 is lit brighter than dhewm3" from P1 (lead there: `r_lightScale` 2). To do: the same camera on a Doom 3 map in the mount and in dhewm3 (lit and fullbright layers), compared by numbers (mean, contrast and saturation per region, a few flat-coloured surfaces under one known light), then the candidates one at a time: the camera's tonemapping, exposure, bloom and other post-processing on the mount's maps; whether light is added up in linear space where the game adds it in display space; the light scale and the overbright clamp; the textures' colour space; the ambient and reflection probes the game doesn't have. The user's pair (Mars City lobby, the upper walkway's door; s&box first, Doom 3 second, cameras close but not equal): in the mount the ceiling tiles, the duct and the wall beside the door are clearly lit where the game leaves them near black; the door's surround is brighter with harder local contrast (it looks sharpened); the yellows and the green lamp are more saturated. A second pair (a locked double door with its lamp above; the door's GUIs are green in the mount's shot and red in the game's, so the door's state differs): the game's door and walls are neutral dark grey with one pool of light under the lamp; the mount's door panels are bright blue-grey, the wall beside it bright beige, the frame and floor tiles tinted green, and the lamp's light spreads over the whole wall. The colour casts on metal (blue, green) are new against the first pair: specular or probe reflections tinting it, or the diffuse/specular maps' colour kept where the game's result is nearly grey, are candidates. A third pair (Mars City reception's windows, the closest cameras of the three): the same surfaces are lit in both, so this one is mostly colour: the mount's wall panels are a saturated olive yellow where the game's are a grey beige, the room behind the glass is greener and brighter, the screens' glow more saturated, and the game's glass lays more grey haze over the room. The best pair to start measuring saturation and tone with. So it's at least two things: light reaching surfaces the game leaves dark (falloff, ambient or probes, light scale), and the image's tone/contrast. Decide with the user what should match (the map's own post-processing is the game mode's, not the mount's). Not given to an agent yet.
- **GUI cursor doesn't change over a clickable button** (fixed in package G1, 2026-12-09; the colour, dimmed text and dirt layer below not looked at) (user, a locked door's panel in Mars City; s&box against Doom 3): the game shows a hand over "click to scan" where the mount keeps the arrow. Not looked into: what makes the game switch (which windows count as clickable, which cursor image, read from Doom3.exe or measured with doom3-gui-reference) and what the mount's GUI interaction draws now. The same pair also shows the mount's panel brighter and pinker than the game's dark red, the lower text at full brightness where the game dims it, and white speckles over the panel that the game doesn't have: likely part of the brightness and colour question above, the speckles are in the game too, as a faint dirt layer over the panel (user's close-up of the game), so the mount draws that layer far too strongly (its blend, alpha or colour to be compared, as with the dimmed text). Not given to an agent yet.
- **Specular highlights show triangles** on Doom 3 models lit by s&box's own lights (sun): the highlight breaks along triangle edges on flat panels. Not looked into beyond the shader's text: the sun's term (`surface.shader`, after the Doom 3 lights' loop) uses the same interpolated tangent frame as Doom 3's lights, so either the frame itself is discontinuous across triangles (`Surface3D.BuildFrames`, mirrored texcoords, the tangent's sign) and the brighter sun only shows it, or the game does the same. To do after P2: reproduce with one model and one light, compare with dhewm3 under a bright light at the same angle, look at the tangent frames in the tools view.

- **Glass on s&box maps** (the tram model on flatgrass): windows draw flat blue and hide what's behind them. The user identifies the blue as the engine's material compiling/error colour, so the glass material's shader variant is failing or missing there: cause not looked into (which material and features the tram's glass uses, whether the same material draws on a Doom 3 map, what the console says). The user's second look: it behaves like occlusion; the grass shows through the far windows' openings while the tram's own far wall is blue, and at some angles some polygons show through. That fits the glass being treated as solid (it takes part in depth, so what's drawn after it behind it is rejected, and what was drawn before shows), i.e. the known open defect from package 2a, but not confirmed by running it: outside a Doom 3 map (whose worldspawn carries `Doom3TranslucentDraws`) and the weapons and projectiles that reclassify themselves, the engine sorts the mount's blended draws as opaque. Untried source fix, deferred by the user then: name the shader's feature `F_TRANSLUCENT` instead of `F_BLEND` so the engine sees the materials as translucent everywhere.

**Package P3b: brass live cap and projectile clip models (2026-12-11; committed).** Brass has a saved per-machine cap; rocket, plasma and BFG detonations land within 0.2–0.6 units of dhewm3's (they were 4–10 off; BFG at the door 1.19); the grenade got worse (a decision for the user).

- **Reviewed by the main session:** the diff read in part (`Doom3ProjectileShapes.cs`: one hull body per projectile def in a private PhysicsWorld); built offline (0 errors). Everything else is the agent's; scratch `p3b\`. Packaged mount built from 21a59709 plus this diff.
- **Brass cap:** ConVar `doom3_brass_max` (`Doom3Brass.MaxLive`, `ConVarFlags.Saved`, 0–1000, default 64); before each casing the oldest go until there's room, through the existing cleanup; 0 makes none; still local per machine. 64 ≈ two players' sustained fire (one automatic weapon keeps ~26–30 alive); 64 airborne extrapolated at ~+0.26 ms frame / +0.27 ms physics (not measured). Checked: cap 10 kept a 30-casing burst at ≤10 with the oldest removed; cap 0 none; 64 let all 30 live. Stored in `<engine>\config\convar\mount.json`; reading it back after a restart not tried. Pooling skipped (a disabled Rigidbody gives up its body and the filter joints are remade anyway).
- **Projectile clip models (gamex86):** the clip model from the def (0x10021F80): `clipmodel`, else `mins`/`maxs` (else `size`), as a `cylinder` of n sides (0x10022189), else a `cone` of n sides (0x1002221E), else a box; Spawn copies it into the rigid body (0x1008928D–0x100892DE). Cone (0x10146F50): apex at (0, 0, maxs z), n base corners at mins z on the ellipse of the bounds. Every player projectile but the grenade is `cone 3` (rocket ±3 ±3 ±6, plasma ±6 ±6 ±4, BFG ±10, bullets ±1); the grenade `cylinder 6` in −3..3, −3..3, 0..11. The shape's z runs along the flight, x pitched 90° down from it. idProjectile::Explode (0x1008FAEA–0x1008FB53) detonates at the sweep's end + 2 × the hit normal (the mount used contact + 1 × normal: the rocket's 7 units). On a flat floor the 3-sided cone fits all ten contact heights of a pitch sweep within 0.05; a turned box misses by up to 4.2.
- **Changes:** `WeaponDecls` (`Clip`, `HasClip`, `ClipCylinder`, `ClipCone`, `ClipCorners()` replace `Radius`); `Doom3ProjectileShapes.cs`; `Doom3Projectile` (`Sweep`/`ClipAxes` via `Scene.Trace.Body`, detonation at end + 2 × normal, the visual path on the same sweep, scope `Doom3Projectile.Sweep`; a hull sweep costs as a box sweep, 100 in 0.24 ms); `Doom3Weapon.LaunchOrigin` uses the sweep.
- **Against dhewm3** (dhewm3's exact origin and velocity; distance to its detonation, now / before): rocket door 0.22 / 7.23, floor 0.34 / 5.07; plasma door 0.21 / 5.23, floor 0.34 / 4.08; BFG floor 0.58 / 8.51, door 1.19 / 9.82 (dhewm3's BFG axes turn ~1.5° a tic though its def's `angular_velocity` is 0; the mount's don't). **Grenade worse:** without the game's tumble (`angular_velocity 10 -10 10`) the 11-long cylinder stays along the throw: floor clearance 6.71 (dhewm3 4.0–4.5, old sphere 4.13), 40.9 from dhewm3's end point (old 31.9).
- **No regression:** rocket, plasma, BFG and pistol pass the player clip at x −856 and go off at the ricochet surface beyond; pressed against the door each goes off where the long shot did; launching inside the shooter's capsule is fine; bullets' sweep gives the same object, surface, tags and type as a ray. Multiplayer (host + client, Alpha Labs 1): identical detonation positions both ways; the client's own cap applied to the host's casings. Not tested: a late joiner, monster and RoE projectiles, the `size`/`clipmodel` keys (`clipmodel` not read), the BFG's turning, a bullet damage hit on an actor. P3's `host_al1.cs` waits for a `func_emitter_31` that no longer exists.
- **The grenade: the user chose its tumble (2026-12-11; committed).** idProjectile::Launch (0x10089B60–0x1008A30D) reads `angular_velocity` as angles, makes a rotation (0x1014AC80) and spins at its axis × angle (0x1014B3A0, presumably radians) in the launch axes (0x1008A25B–0x1008A2D3): for the grenade (10, −10, 10) only ~0.3 rad/s; dhewm3's grenade turns ~2° per 0.1 s until its first contact, then tumbles at ~20–35 rad/s, so the tumble comes from contacts. A projectile that bounces and doesn't go off on walls now gets a host-only rigid body: the def's 6-sided cylinder, mass, `linear_friction`/`angular_friction` as damping, gravity 1066, the launch speed and spin, filter joints against the thrower and player clip (removed when it goes off); it goes off touching a player or monster and plays its bounce sound on contact; other machines follow its synced position and rotation. (`ColliderFlags.IgnoreMass` had left zero inertia, so it never turned.) **Assumption, fitted, not the game's:** contact friction 0 and elasticity 1 instead of the def's 0.1 / 0.9, since s&box blends a contact's values with the surface's (Alpha Labs 1's metal floor 0.7 / 0.1); with the def's values it stopped dead after 1.6 s. Against dhewm3 (door at 0.4 s, back wall y 658 at 1.5 s, off at (−659.44, 730.71, 107.09)): replayed launches 63.75 and 59.71 off (45–65 units behind on the way back; the path is chaotic); a multiplayer throw by the host's weapon 9.0 off; before: sphere 31.9, held cylinder 40.9. Lowest origin 97.6 vs dhewm3's floor touches at 100.0–100.5. Multiplayer: the host's grenade tumbled and went off at the identical point on the client; a client's grenade is flown by the host's body. The first grenade given to the client was lost from its inventory (a second give stuck; not looked into). The brass cap survives an editor restart (48 read back). Not tested: a grenade hitting another player, a late joiner, other maps' floor surfaces (the fit depends on them).
- **BFG spin (same round):** idBFGProjectile::Think (0x1008C2D0) sets its angles to (a, a, 0), a = −(game time ms & 4095) × 0.087890625 (0x1008C7E1–0x1008C812), turning its collision cone too; the mount's sweep now uses those axes. Door/floor shots 1.14 / 6.85 and 2.72 / 2.17 off in two runs (1.19 / 0.58 without): the cone's angle follows each game's own clock, so single shots can't match unless the clocks do; kept as the game's rule.

**Package P3: brass (2026-12-10; committed). Machinegun, chaingun, pistol and shotgun eject casings by the game's rules on s&box physics, made locally on every machine; flight within ~2 units of dhewm3's.**

- **Reviewed by the main session:** the new `Doom3Brass.cs` and `Doom3Weapon.Brass.cs` skimmed (not networked, `NotNetworked`/`NotSaved`, `IgnoreTraces | IgnoreMass`, filters removed before destroy); built offline (0 errors). Everything else is the agent's; scratch `p3\` (`sheets\<weapon>_al1.png`, `_flatgrass.png`; `prof\`). Packaged mount built from 08de556a plus this diff.
- **The game's rules (base gamex86):** only four defs have `def_ejectBrass`: machinegun, chaingun, pistol (`debris_brass`, `ejectBrassDelay` 10) and shotgun (`debris_shotgunbrass`, 650) (GetWeaponDef: delay 0x100a472f at +0x814, debris dict 0x100a476a at +0x7e8). launchProjectiles posts `ejectBrass` (0x104db630) `brassDelay` ms after a launch that fired (0x100a7482; not on no-ammo); the script call runs the same EjectBrass (0x100a3140), which no base script calls; dhewm3: 1 tic after the shot, 39 for the shotgun. Gates: `g_showBrass`, the owner's `ui_showGun`, a view-model `eject` joint (0x100a40b9), a brass def, not a client (inferred). Always from the view model's joint (0x100a0f60); the world model's `eject` joint (0x100a0d3b) is looked up but unused; on the server only. idDebris::Launch (0x1008ee40) reads: model `mshell_lo.lwo` / `sshell_bigger.lwo`, linear friction 0.6, angular 0.4, contact 0.1, bounce 0.25 / 0.5, mass 0.5 / 1, gravity 666, fuse 3 s, `snd_bounce` `casings_small_mix` / `casings_shotgun`, no smoke. EjectBrass overrides speed and spin: speed 40 × (forward + left + up) of the player's view axes (~69 u/s, view kick included), spin one random value in [-10, 10) rad/s on all axes. The bounce sound plays once, on the first contact (0x10089680); at the fuse it's hidden and removed at once (0x1008cc20). Contents 0, clip mask 0x21 (passes players and player clip); no live limit; debris isn't network-synced, so clients in the game see none.
- **Design:** local on every machine for every player's shots, hooked on the shot broadcast (`BroadcastShotParms`), the delay on the scene clock (a joiner needs no catch-up). The owner's casings from the view model's `eject` joint placed at the eye as the game places it; other players' from the world model's `eject` joint. A NotNetworked object with the shell model, a box of its bounds and a Rigidbody (damping 0.6/0.4, friction 0.1, elasticity from `bounce`, mass from the def, gravity scale 666/|gravity|), `IgnoreTraces | IgnoreMass`, engine collision sounds and impact damage off, filter joints keeping it off every player's body and the map's player clip; destroyed at 3 s, no fade, no limit. Not the project's collision rules (they're the host game's; Sandbox's `effect` tag falls through Doom 3 maps, whose world has no `solid` tag).
- **Against dhewm3:** flight within 1.2–2.4 units (machinegun, pistol; their spawn ~2 units back-left, unexplained), ~2 (chaingun), shotgun spawn 0.3 / 5.6 off in two runs; bounce sound 0.49–0.54 s after spawn (dhewm3 31–33 tics), once; lifetime 3.0 s; spin up to ~2× dhewm3's (1.7–7.6 rad/s, three of eight at ~7.55: a cap not found in the dll); after landing dhewm3's slide 9–20 units, the mount's stop sooner on Alpha Labs 1 and slide ~21 on flatgrass. Checks: casings made inside the shooter's capsule don't move it, fall through a player's head, are ignored by traces, pass the player clip at x −856 and stop at the wall beyond.
- **Multiplayer (flatgrass only, 640×360):** host and client each saw the other's casings and their own (own from the view model, others' from the world model), none networked, bounce sounds, 3.0 s (3.3–3.5 in one late frame); a joiner seconds after joining saw only one burst's shotgun casing, a minute later all of a machinegun burst (cause not pinned). **Not run: multiplayer on Alpha Labs 1** (the test project's MapInstance didn't load the map that time).
- **Cost:** `Doom3Brass.Eject` 12.2 ms the first time (cold), then 0.17–0.4 ms p50 (p95 0.9); 7–9 KB per casing; `Doom3Brass.Update` ~1 µs a frame; 40 casings in the air: frame p50 2.63 → 2.79 ms, physics step 0.38 → 0.55 ms, +31 `Physics.Ray` calls a frame (unattributed); 1,000 casings leave no joint leak.
- **Untested:** multiplayer on a Doom 3 map; the joiner gap; the local player's third-person casings; NPC and ragdoll bodies (casings would bounce off them and each other; the game's pass through); `g_showBrass`/`ui_showGun` have no mount equivalent; a pending eject surviving a weapon switch (the mount drops it).
- **Decided by the user (2026-12-11):** everyone sees everyone else's casings, with a reasonable live limit; projectiles use their definition's collision size (not the 4-unit cap). Still open: pooling casings, a spin cap; the view-kick tilt waits for 2b.

**Package P3 (planned, superseded by the section above): brass (asked for by the user 2026-12-07):**

- **State:** the `ejectBrass` script call is accepted and does nothing (`Weapons/WeaponScript.cs`, dll 0x100a3140). The weapon keys `def_ejectbrass` and `ejectBrassDelay` are not read.
- **To find out first, from the game (dll, defs, dhewm3 traces), not assumed:** which weapons eject brass and from which joint; whether it comes from the script call, from `ejectBrassDelay` after a shot, or both; the brass entity's def (model, launch velocity and spin, bounce, bounce sounds, smoke, lifetime); whether third-person and other players' weapons eject brass; any limit on how many live at once.
- **Landing conditions:** as for projectiles: host, client and late joiner. Brass is cosmetic, so decide whether each machine makes its own instead of syncing it.

**Package 2e: third-person holds (2026-12-11; committed, not finished).** The s&box body plays the marine's own torso animations for all 11 weapons, picked by the game's own player script (`ai_player.script`'s torso states on the VM); the off hand is IK'd to its grip and the gun sits on the marine's attach joint.

- **Reviewed by the main session:** the new files skimmed (`Weapons/HoldRetarget.cs`, `Weapons/TorsoScript.cs`, `Components/Doom3Holds.cs`, `Components/Doom3Weapon.Holds.cs`, ~960 lines); built offline (0 errors); one dhewm3 | s&box sheet looked at (pistol, shotgun, machinegun idle and fire: the same pose shapes; some weapon models not drawn in that comparison scene). Everything else is the agent's; draft in scratch `C:\Users\Meowcat285\AppData\Local\Temp\claude\s\627847721064\scratchpad\2e\PLAN_section.md`. Packaged mount built from 732c0e5f plus this diff.
- **Prototype answers:** the engine skeleton is the FBX's 94 bones plus eye_L/eye_R, positions within 0.01 in; the rest correction is computed from the engine skeleton and the hold bone takes the attach joint's rotation, so bone axes no longer matter (the barrel points along +X at fire, 0.93–0.99 forward). Twist constraints run on a run-time clip through the slot's layer (forearm twist 69° for a 122° hand roll). Clips play through the `hold_pose` slot with a run-time graph (replacing the body's graph is a serialized property a run-time graph can't be saved or sent as, and would restart locomotion); the slot takes no parameters of its own, so three upper-body floats of the player graph carry the state (`holdtype_pose`: clip index + phase; `holdtype_pose_hand`: the previous clip; `holdtype_attack`: its blend), reset to defaults on release. Down/centre/up weighted by view pitch / 90 (gamex86 0x1007416E..0x10074235) through a blend space on `aim_body_pitch`. LookAt pitch off (the clips carry the pitch); `aim_body_yaw` added on the spine. spplayer vs mpplayer moot (mpplayer is spplayer turned 90° about Z). Neck and head not mapped. Torso changes 1, 8 and 120 tics after the weapon's state changes (dhewm3 1, 9, 121).
- **Per weapon:** all 11 play raise, idle, fire, aim and reload clips; the rocket launcher on `hold_L`; shotgun reload start/loop/end. Off hand 0.00–0.15 in from its grip in steady poses (shotgun 0.83, grenade 1.01). Pistol, shotgun, machinegun, rocket launcher, plasma gun, BFG and pitch ±45° hold dhewm3's pose shapes; **the chaingun and flashlight lean forward** where dhewm3's marine stands upright (suspect: how the game layers the torso over the legs channel; not checked).
- **Multiplayer (flatgrass, first build):** host and client see each other's states live; a late joiner sees current holds on arrival, then every change. Fixed: a re-equipped weapon replayed its last animation for ~0.1 s on other machines.
- **Cost (3 players):** graph evaluation per body 0.139–0.144 ms with a hold, 0.138 without; `Doom3Weapon.Hold` 3 µs median; first build of one weapon's holds 141 ms (machinegun), once per machine.
- **Untested:** the female body, crouch and jump while holding, the shotgun replaying reload_start per shell, 2a's weapon traces after the `WeaponScript.Tick` change, RoE weapons, the final build in multiplayer, Alpha Labs 1.
- **Round 2 (2026-12-11; committed):** the chaingun/flashlight lean was mostly a misreading: dhewm3 draws the marine leaning as the clips do (joints projected through dhewm3's own third-person camera land on the drawn body; the legs channel changes nothing: torso unchanged to 0.0°, SPINNER identical). A real ~5° extra forward lean came from the s&box spine splitting the waist-to-neck length differently; `HoldRetarget` now turns spine_1 so the spine_0-to-neck line follows the marine's waist-to-neck line (forward: chaingun 0.19 vs 0.19, flashlight 0.44 vs 0.43, machinegun 0.08 vs 0.09; before 0.27 / 0.49 / 0.13). Alpha Labs 1 multiplayer on the final build passes (host, client, late joiner; holds and grips; no replayed lower on re-equip). Regressions: 2a's weapon traces (machinegun, shotgun, rocket launcher) 0 state differences and 0 missing or extra events against fresh dhewm3 references; torso state changes within ±1 tic of dhewm3's except the raise after a switch, 1–2 tics late; the shotgun's per-shell reload_start is the game's own (dhewm3 481/547, mount 480/546); crouch and jump keep the hold and grip. ~~New defect: weapons lost when another player joins~~ **Not a defect (checked 2026-12-11):** the losses were rocket deaths caused by round 2's own test script (both players firing rocket launchers 80 units apart); Sandbox's `Player.Kill` destroys the player with its inventory and the respawn gets Sandbox's loadout. On 2de26bd5, weapons, clips and reserves (spawn menu, map pickups, host-given) survive a client join and two late joins, and joiners see the holds and use their own weapons. Decided by the user (2026-12-11): Doom 3 weapons go with the player on death, Sandbox's way. Not done: plasma gun, BFG, chainsaw and flashlight against dhewm3 in play; the female body. Trace input and output files left in `<engine>\data\facepunch\sandbox\2e\`.
- **Defaults kept for now (for the user):** the reuse of the three `holdtype_*` floats; LookAt pitch off; `HandTurn` kept for NPC holders and bodies without the slot; the 24–30 in wrist distance for the off-hand grip picked from the clips.

**Package 2e (planned, superseded by the section above): third-person holds from Doom 3's own animations (2026-12-07):**

The user recalled an s&box developer mentioning an external input on the player's graph for custom hold animations, and asked for a plain bone-to-bone retarget. An Opus agent ran an offline feasibility study (a Python skeleton test on the shipped animations and the s&box human's source FBX; not the engine). Its report, tables, scripts and pictures: scratch `retarget\` (`REPORT.md`, `tables.md`, `metrics.txt`, `img\`). Nothing below has been seen in the editor.

- **Source (from the game's files):** `model_sp_marine` / `spplayer.md5mesh`, 75 joints. `ai_player.script` plays every weapon state (idle, aim, fire, reload, raise, lower) on the torso channel only; the legs have no per-weapon versions, and the torso's model-space pose doesn't depend on them (measured: 0.0° over 22 clips). So only the upper body is retargeted and the legs stay with the s&box body's own movement. Most weapons have idle, aim and fire as down/centre/up pitch triplets plus a reload.
- **Mapping:** each mapped s&box bone takes its marine partner's model-space rotation, with one fixed correction per bone for the different rest poses, matched on two axes (the shortest-turn version bends every elbow 20° off its hinge). Table: pelvis←Hips, spine_0←Waist, spine_1←Chest (spine_2 rides along), neck/head←neckcontrol/headcontrol, clavicle/arm_upper/arm_lower←shldr/uparm/loarm, hand←hand1, index and thumb one to one, the other three fingers from the marine's single `fings` chain. Twist and helper bones are left to the model's own constraints.
- **Measured with that:** right hand 0.3 to 1.4 in from the source's against the chest (5.2 to 5.7 in without the rest correction). Off hand on two-handed clips a mean 1.9 in from its grip, 3.2 in at worst (8.1 in without the correction).
- **Addition 1, the off hand:** bake Doom 3's grip into the human skeleton's `hand_L_to_R_ikrule` bone (a child of `hand_R`; the mirror bone for the rocket launcher) per clip and run a two-bone IK on the off hand in the graph that plays the clip, as `human.ag`'s "Grip IK" group does. Every grip is within reach (at most 0.99 of arm length); the solve itself wasn't simulated.
- **Addition 2, the gun in the hand:** its offset in the hold bone comes from each clip's own hand-to-attach-joint relation, per clip and in two clips per frame (shotgun differs up to 20° between clips, BFG reload 38°). This replaces `HandTurn`. The rocket launcher is on the left hand (`hold_L`).
- **How to play the clips (from sbox-public and the installed 26.12.07 build), to be chosen in the prototype:**
  - The `hold_pose` external graph slot (`body.Animation.ExternalGraphs`; Sandbox's `CameraWeapon` is the example). Only `sandbox_player.ag` has it. Upper-body mask, model-space blend, LookAt pitch on top. It forwards parent parameters of the same name and type (engine commit 0bad48329), can't take new ones, and connecting or swapping still snaps over one frame.
  - Or a run-time graph that references `human.ag` and adds an upper-body layer: own parameters and real cross-fades, but the player graph's features are lost while a Doom 3 weapon is held.
  - Clips and graphs can be built at run time (`ClipBuilder`, `Graph.Builder`). `human.ag`'s own `ik.hand_left` can't help: it runs below the hold layer.
- **Steps:** (1) an editor prototype of one weapon, the machinegun, to settle the open questions below; (2) the retarget and the clips for all weapons, with the grip and the per-clip gun offset; (3) states driven from the weapon script (idle, fire, reload, raise, lower) on every machine; (4) multiplayer: host, client, late joiner.
- **Not settled until the editor:** whether the engine's bone axes after import match the FBX the test used (the test put the muzzle 51 to 74° off `hold_R` +X, which may only be that); whether twist constraints run on a run-time clip through the model-space layer; single-joint spine turns of 65 to 70° on `spine_1` in a few clips (shotgun_fire1, fists_punch2, pistol_idle_down), the most likely visible defect; the female body; how the layer plus LookAt aims; whether animating `hold_R` in a clip moves the world model.
- **Assumptions in the study:** how the down/centre/up triplets are blended; that spplayer (not mpplayer) is the right rest pose; that the 1.9 in gap goes to about 0 after the IK.
- The user asked that the Skyrim mount's retarget approach not be used as a reference for this.

### Why

- `Doom3Weapon.Scripts.cs` (644 lines) is a hand translation of id's `weapon_*.script`. That's id's code reproduced in the repo, which is a provenance problem for upstreaming.
- It branches on `Script` in every state and only covers the 11 base-game weapons. The soul cube, the PDA and any Resurrection of Evil (d3xp) or mod weapon would each need new hand-written code.
- It leaves out lowering, cinematics, invisibility skins, the BFG's GUI and glow, the flashlight's dimming, and the `WEAPON_NET*` paths. The grenade waits for ammo, where the game switches weapons.
- **The user's verdict (2026-12-03): mostly the feel.** It's hard to put into words, so they'd rather redo the weapons than patch them. Treat this as a rewrite: reuse pieces where they hold up, but don't preserve structure for its own sake.

### Feel: find out what's different, and measure it

"Feel" is the sum of many small things, so make it measurable instead of guessing.

**What the game has that the mount ignores.** None of these keys is read by `IdTech4/Code` today (checked 2026-12-03 with a grep):
- weapon defs: `muzzle_kick_angles`, `muzzle_kick_offset`, `muzzle_kick_time`, `muzzle_kick_maxtime`, `recoilAngles`, `recoilTime`, `weaponAngleOffsetAverages`, `weaponAngleOffsetScale`, `weaponAngleOffsetMax`, `weaponOffsetTime`, `weaponOffsetScale`, `hide_distance`, `hide_time`, `def_ejectbrass`, `ejectBrassDelay`, `smoke_muzzle`, `continuousSmoke`, the `nozzle*` glow keys
- `player_base`: `pm_walkbob` 0.3, `pm_runbob` 0.4, `pm_crouchbob` 0.5, view heights, and the `weaponN_best` / `cycle` / `toggle` / `allowempty` switching rules

Find in `gamex86.dll` how each is used, especially how the view weapon is placed from bob, the lag and sway offsets, muzzle kick and recoil. Note the addresses here.

**Other things that change feel:**
- **Timing.** The game runs scripts and the view weapon at a fixed 60 Hz (`GAME_FPS`). The current code runs once per `OnControl`, so `animDone`, waits and blend frames shift with the frame rate. Decide whether the VM ticks weapons at a fixed 60 Hz with interpolation.
- **The view.** The 73.74° lens squash is already done in `Doom3WeaponView`. Check the field of view the game renders the view model with, and the near plane.
- **Animation.** Blend frames, the speed of the raise and lower animations, and cycle wrap (the current code skips lowering entirely).
- **Input.** When the press reaches the script relative to the frame; whether the fire key is sampled at 60 Hz.
- **Sound.** The local player's weapon sounds are made non-spatial now. Check the game's channels, volumes and which sounds override which.
- **The host player.** Sandbox's `PlayerController` camera bob, view punch and speeds stack on top of the weapon. Decide what's turned off while a Doom 3 weapon is held, and whether Doom 3's player bob values replace Sandbox's.

**How to compare:**
- Capture the same actions in dhewm3 (black box) and in s&box: idle, walk, run, fire, sustained fire, reload, switch weapons. Record view model screen position and angles over time, plus the timestamps of sounds and animation events.
- Compare the curves, not impressions. Extend the `doom3-reference-shots` skill to record sequences if it can't already.
- Ask the user to try each weapon after each change. Feel is ultimately their call; the measurements just tell us where to look.

### Shape

- **Works on its own.** A weapon runs the same in a Doom 3 map, in Sandbox's own maps, or spawned from the spawn menu. The prefab carries everything, the script runtime is the scene's (Phase 1), and nothing assumes a map.
- **A new `Doom3Weapon`, built as a thin host on the VM.** It keeps:
  - the `BaseCombatWeapon` integration: inventory, ammo and clip bookkeeping (the "clip counts as carried" mapping in `AmmoAvailable`), holder, drop, NPC `PrimaryAttack`
  - view model creation and placement, with `Doom3WeaponView` rewritten to apply the bob, lag, kick and recoil found above
  - sounds, the muzzle flash light and the flashlight
  - `Doom3Projectile` launching
- **On equip** it instantiates the weapon's `scriptobject` in the VM, sets the `WEAPON_*` fields from input each frame, and calls the game-called functions at the right moments (find when the game calls them in the dll).
- **The 59 weapon natives** map onto what's there:
  - `playAnim`, `playCycle`, `animDone`
  - `launchProjectiles`, `melee`, `createProjectile`
  - `addToClip`, `ammoInClip`, `ammoAvailable`, `useAmmo`, `clipSize`, `totalAmmoCount`
  - `startSound` / `stopSound`, `setSkin`, `flashlight`, `setLightParm`, `setGuiParm`
  - `weaponState`, `weaponReady`, `weaponRising`, `weaponLowering`, `weaponHolstered`, `weaponReloading`, `weaponOutOfAmmo`
  - `nextWeapon`, `selectWeapon`, `getIdealWeapon`, `getPreviousWeapon` (onto Sandbox's inventory)
  - `isMultiplayer`, `isClient`, `netReload`, `netEndReload`
  - `inPDA` and `openPDA`: real, for the PDA (below)
- **Package 2c, the PDA (2026-12-11; committed).** `weapon_pda` runs its `item_pda` script on the VM; at Idle it opens `guis/pda.gui` full screen for that player only, 4:3 with black bars; the personal PDA's user data, its two emails (with reading), its video disk (selection and RoQ playback) and closing back to the previous item work (Mars City 1, Alpha Labs 1 in multiplayer, flatgrass).
  - **Reviewed by the main session:** built offline (0 errors); `pda_pages_vs_dhewm3.png` looked at (user data, email and video tabs: layout, rows and text match dhewm3; the objectives box missing). Everything else is the agent's; draft and references in scratch `C:\Users\Meowcat285\AppData\Local\Temp\claude\s\627847721064\scratchpad\2c\`. Packaged mount built from 10c916a7 plus this diff.
  - **Game rules (gamex86; the only record of the disassembly):** globals gameLocal 0x101EDBA0, isMultiplayer 0x1043F420, isServer/isClient 0x1043F421/2 (by position), time 0x1043F414. idPlayer: +0x1418 the PDA GUI, always loaded (FindGui "guis/pda.gui", forceUnique, 0x10086BA7); +0x141C open; +0x1424 the PDA slot (12); +0x17A0/A4/A8 current/ideal/previous weapon; +0x138C PDA names, +0x13AC video names, +0x1358 viewed bits; saved selections +0x1368/6C/70/74 (PDA, email, video, audio); +0x1C78/98/B8 pdaAudio/pdaVideo/pdaVideoWave. Events (table 0x101E37B8): `openPDA` (0x1007C2E0) toggles (TogglePDA 0x1007B690) outside multiplayer; `inPDA` (0x1006DAD0) returns +0x141C; `getPreviousWeapon` (0x100777B0) `def_weapon<previous>` or `def_weapon0`; `selectWeapon` (0x10077860) by def name, refused on a client; the previous weapon is set at a switch (0x10079F8D..D6) unless the one put away is the PDA or `weaponN_toggle`; `stopAudioLog` (0x1006DC80) sends `audioLogDown`. Impulse 19 (0x1007BC7F): nothing in multiplayer, closes if open, else SelectWeapon(pdaSlot, force); no PDAs → `text_noPDA` (0x100713E9). Opening: the switch lowers the gun and raises the PDA, the screen opens in the script's Idle (dhewm3: raise tic 164, open 212); TogglePDA sets `inv_*`, `weapon0..15`, `*_sel_0`, runs UpdatePDAInfo(false) (0x1007ADA0) and objectives (0x10070A50), activates the GUI, sends `pdaPickupHide`/`videoPickupHide`; closing saves selections and deactivates, nothing else. Closed by impulse 19, ESC (HandleESC 0x1007BDD0), pain (Think 0x100838A9), or the GUI's `close`; `inPDA` turns false at once (putaway 23 tics). The first PDA ever (GivePDA 0x10082410) opens directly and sends `showPDATip`. Drawing (idPlayerView::SingleView 0x10088170): only the PDA GUI, no world, view weapon, HUD or effects (0x10088281..9C, 0x100884B8); the weapon's `mtr_guiLightShader` makes a radius-3 light at the view model's `guiLight` joint (0x100A3F83, 0x100A40D7). Input (Weapon_GUI 0x1007A2D0): attack is mouse1 on the GUI, mouse to the cursor (RouteGuiMouse 0x1006D7A0), view angles frozen (0x10072C20), movement zeroed (0x100838A9, 0x1008403D); impulses still set the ideal weapon. UpdatePDAInfo: PDA 0 at the top then newest first (row r → `r ? count − r : 0`); PDA 0 sends `playerPDAActive`, `pda_personal` 1, `pda_name` = `ui_name`, `pda_location` the HUD's, the video list and `PDAVideo*`; others `playerPDANotActive`, fullname, post, the audio list (`PDAAutioTitle` misspelt in the dll); emails `from\tsubject\tdate`, `PDAEmailTitle/Text`; `PDASecurityClearance`; objectives `objective1..3`, `objectivetitle/text/shot<n>`. Player commands (~0x1007C966): `updatepda`, `updatepda2`, `close`, `playpdavideo` (channel 9), `stoppdavideo`, `playpdaaudio` (channel 9, `audioLogUp`, `stopAudioLog` at length + 150 ms), `stoppdaaudio`. Decl parsers: PDA 0x437D0E, email 0x4370E1. Torso anims `pda_raise/idle/lower` (prefix rule 0x1007A016).
  - **Design:** `Doom3Pda` (local GameObjectSystem): one `GuiInstance` per machine's local player, kept between openings, drawn by a NotNetworked ScreenPanel (black, the 640×480 GUI scaled to the screen height, centred). Input at StartUpdate 4: mouse moves the cursor; attack1 clicks as the game does (a full-screen pointer menu) and `use` too (G1); ESC (consumed), Sandbox's `score` key (Tab) and pain close it; movement, look, jump, duck, fire, reload and use are cleared while open; world GUIs aren't focused. `WeaponInput.InPda` stops the weapon update while open; the previous item (Sandbox tools too) comes back from the inventory's `ActiveItemChanged`. **Shared progression (the user's decision):** `Doom3Progression` holds PDAs, video disks and (for Phase 4) emails and objectives, host-owned, the whole store broadcast as one string on each change, clients and joiners ask until they have it; picking up the PDA gives the session `personal`; screen state is local; `pda_name` resolves to each viewer's own name. The store lives with the scene (not across `Game.Load`, not in saves). New generic `listDef` in the GUI code (rows from `<list>_item_n`, selection `_sel_0`, tab stops, a click selects before `onAction`, rows 14 apart from 5 below the top). Scopes `Doom3Pda.Open/Update/Tick/Sync/UpdateInfo`. Files: `Doom3Pda.cs`, `Doom3Progression.cs`, `Doom3Weapon.Pda.cs`, `Formats/PdaDecl.cs` (new); `WeaponScript`, `Doom3Weapon(.Script)`, `Doom3GuiFocus`, `WeaponDecls`, `Decls` (`newpdas\*.pda`), `GuiWindow`, `GuiPanel`, `GuiInstance`.
  - **Cost** (Mars City 1, open vs closed): frame p50 5.22 → 5.61 ms; main thread ~+0.9 ms (UI recording +0.8, `Doom3Pda.Update` 0.29); GPU +0.05 ms; ~1.9 KiB/frame; the first open ~0.1 s once (Open 33 ms + first Sync 59 ms). The world still renders under the black.
  - **Multiplayer (Alpha Labs 1, host + one client):** the client got the store; each opened their own PDA with their own name and page; each saw the other holding it (world model, `pda_idle` torso; the world model looks dark, not compared). No late joiner.
  - **Empty until Phase 4** (filled by 4d and 4e, except `pda_location`): other PDAs (`idPDAItem`) with audio logs and security; `idTarget_GiveEmail`/`_GiveSecurity`; video disks (`idVideoCDItem`); objectives; `inv_*`; `pda_location` (`idLocationEntity`); the HUD notices, first-PDA auto-open and the `text_noPDA` tip (logged only).
  - **Known gaps:** the "CURRENT MISSION OBJECTIVES" box is hidden: pda.gui's declared `float "personalClick" 1` / `"ddset" 1` read 0 under an earlier package's GUI-wide rule, but dhewm3 shows both 1 at event time (the rule may really be about how a bare quoted name resolves, as in storagecontrol.gui's `"runonce"`, vs pda.gui's `"desktop::personalClick"`); the view model's own screen is black (the `guiLight` light isn't built). Not tested: real mouse and keyboard (all injected), Tab closing, audio logs, list scrolling (not implemented), RoE, the spawn menu itself, ESC against Sandbox's own game code; `listDef` clicks now also apply to shared world GUIs (a list one machine hasn't drawn may resolve rows differently).
  - **Reported by the user (2026-12-11), to fix later:** no scrolling: no scrollbar, and emails and other lists can't be scrolled; videos have no audio; the selected side-bar tab's text runs past the right edge of its box, for every tab (user data, user email, video disks), not just one; the weapons bar at the bottom doesn't wrap around when advanced past its end; the scroll wheel still cycles weapon selection in the background while the PDA is open (the PDA should take the wheel, for its lists). Also open: the hidden objectives box (above).
  - **For the user:** clicking with attack and use; Tab as a close key; the PDA in multiplayer at all (the game turns it off there); hotbar keys while open; the declared-float rule; the view model's screen light (here or with 2d's weapon GUIs).
- **PDA fixes (2026-12-12; committed).** The user's 2026-12-11 list, against Doom3.exe and dhewm3. Reviewed by the main session: built (0 errors, 0 warnings), read the component diffs, looked at `sheet_scroll_vs_dhewm3.png` (list and email body scrolled: rows, bar, wrap and thumbs line up with dhewm3); the rest is the agent's. Scratch `C:\Users\Meowcat285\AppData\Local\Temp\claude\s\627847721064\scratchpad\pdafix\`.
  - **Scrolling (listDef, editDef):** line height = the font's max char height (0x520EF0); text rect = client rect + 2; visible = (int)(h / lh); range = count ≥ visible ? count − visible + 1 : 0; selection bar at y + 3, 16 narrower with a scrollbar; scrollbar 16 px at clientW − 16 (InitScroller 0x535540), drawn only when range > 0 (`guis/assets/scrollbarv.tga`, 16×16 `scrollbar_thumb.tga`); click row = (int)((y − top − 3) / lh) + top, below the last row picks the last; one row of margin after a selection (0x535D11); keys (0x535990): wheel = up/down arrow (selection ±1), pgup/pgdn ±visible/2, every key but mouse1 runs `onAction`; keys go to the focused window, focus from a mouse down (0x54F520), so **the wheel does nothing until a list has been clicked, as in the game**. editDef wraps at textRect.w − 16, scrolls by lh + 5 (0x5235F0), no wheel case. 29/29 dhewm3 scroll cases match (selection, top, thumb ±1 px). The PLAN's earlier "rows 14 apart from 5 below the top" was wrong. Assumptions: the centring rule when the game sets a selection (top = sel > visible ? sel − visible/2 : 0) is fitted to 14 dhewm3 cases, not found in the dll; the track draws brighter than dhewm3 (114 vs 47 grey, the linear-blending gap).
  - **Wheel:** `Doom3Pda.Update` sends the wheel to the GUI as up/down keys and clears it, and blocks `SlotNext`/`SlotPrev`; verified with real Input injection in the editor (not a physical mouse).
  - **Video audio:** the game plays the video decl's `audio` shader. The mount played it at the world origin, where the engine's distance falloff (~394 units) silenced it. `Doom3Pda.PlayLocal` sets the engine's UI-sound flags (ListenLocal, no attenuation, occlusion, air absorption or reverb), used for PDA media, PDA and world-GUI `localsound`. Reported playing at a far position; nobody listened.
  - **Selected tab text:** finished transitions re-apply their end value while any of the window's other transitions still runs (0x549040 / 0x54B597). PDA reference captures (email, video, no event, not active) 0 diffs.
  - **Weapons bar: the game doesn't wrap** (dhewm3 stops at −502 on the last weapon and 0 on the first); the mount matches. The old one-click jump was a register cascade: script `if`s see register values from before that script's sets (EvalRegs 0x5448F0 uses the cache; only Time/resetTime/evalRegs re-evaluate).
  - **Objectives box: the "declared floats read 0" rule was wrong.** Real rules: a bare own-variable name in an expression zeroes that variable at that point of the parse; `W::v` zeroes it when W is already parsed whole; references to later windows resolve at run time; another window can't reach a simple windowDef's non-drawing variables (reads 0, sets do nothing). 131 expression probes match except two (`$` inside an `if`, unused by game GUIs). Full 515-GUI regression 551 → 533 diffs, none worse.
  - **Multiplayer (package from this tree before the sound fix; Mars City 1, host + client):** each kept its own list state; the wheel not tested in MP.
  - **Follow-up (agent; checked in the dll, not dhewm3):** a shrinking list's top row clamps to count − 1, not the range, in the game too (UpdateList 0x537C20, tail 0x53805C–0x538166; Draw 0x5374E0 uses it as is), so row 0 can hide with no scrollbar until a click, as in Doom3.exe; kept. The first video selection is undefined in the game (idPlayer +0x1370 read at 0x1007B9A3, written at 0x1007BA94, never initialised; allocation doesn't zero); `updatepda` (sent by the email tab, not the video tab) sets it to 0, which the mount does; the mount keeps "none" on first open. Scopes `GuiPanel.DrawList` (~0.29 ms/frame for two lists on the email tab, mostly row text) and `GuiPanel.ScrollEditText` (negligible); UpdateList runs inside `Doom3Pda.Tick` every tick where the game runs it on state change (a possible saving). The view model's black screen is a `guiSurf` (`textures/common/pda_gui` → `guis/lvlmaps/genericmap.gui`) on the skinned view-model mesh plus the `viewWeaponGuiLight` glow: GUIs on skinned models are 2d's weapon-GUI package, not a small fix. Installed package rebuilt from this tree. Files: `Doom3Gui`, `Doom3Pda`, `GuiDecl`, `GuiExpression`, `GuiInstance`, `GuiPanel`, `GuiVariable`, `GuiWindow`.
- **Package 2d1, weapon screens (2026-12-12; committed, two rounds).** 2d is split: 2d1 weapon screens, 2d2 soul cube + `sys.spawn` + BFG beams, 2d3 RoE weapons, 2d4 world-model joints, cinematic/death hooks, spawn-menu check and the user's sign-off (brass and the third-person model were done in P3 and 2e). Reviewed by the main session: built (0 errors), looked at the sheets (plasma 50 and low-clip orange 10, machinegun 20 0 and empty 0 0, chaingun 60, PDA through the raise all match dhewm3's layout; the PDA screen is brighter, the known linear UI blending); the rest is the agent's. Scratch `C:\Users\Meowcat285\AppData\Local\Temp\claude\s\627847721064\scratchpad\2d1\`.
  - **Game rules (gamex86):** UpdateGUI (0x100A0D70) runs after UpdateScript in PresentWeapon (0x100A646F), local or spectated player only, not when holstered, no gui, or owner+0x149B: `totalammo` = avail − clip, `ammo` = clip (or "--"), `clips`, `allammo`, `ammo_empty`, `clip_empty`, `clip_low` (clip ≤ the def's `lowAmmo`). A fresh GUI on every raise (FindGui forceUnique, 0x100A4861). `setGuiParm` 0x1001CB40, `setGuiFloat` 0x1001CBC0 ("%f"). GUI light (0x100A3F83 light, 0x100A40D7 joint, updated each frame 0x100A6803–685D): `lights/viewWeaponGuiLight`, point, radius 3, `noShadows` (lights.mtr:362), animated colour; meshes name the joint "guilight" (looked up without case); its renderLight carries the owner's entity number + 1 like the view muzzle flash, so only the owner sees it (the mount lights only the local view weapon: matches). World models get no screen (only `worldpda` has entityGui2, unfed). A `gui::` variable inside a vector expression reads as its first number (dhewm3, bfg.gui's powerlevel).
  - **Covered (from def `gui` keys and md5mesh `guiSurf` surfaces):** plasma gun, machinegun, chaingun, BFG, PDA (`genericmap.gui`); GUI lights also on the soul cube. RoE's grabber would be picked up automatically but is untested and unfed.
  - **Design:** `Doom3WeaponScreen` (a GUI panel posed on the skinned screen surface each frame, corners within 0.002 units), `Doom3Weapon.Screens.cs`, `WeaponScript.UpdateGui/HasGui/setGuiFloat`, the mount's md5mesh `GuiScreens` cache, `Doom3LightRecord.RewriteIfMoved`. Small slanted text: the text atlas is drawn at density 2 and halved per axis into exact half-size targets (`GuiTextAtlas` halvings, picked by `Doom3WeaponScreen.FitText` from projected pixels per unit with hysteresis), because the single-mip atlas under the UI shader's −1.5 mip bias dropped thin strokes (the machinegun's "0" read "n"); normal GUIs keep (0,0).
  - **Shared GUI changes:** `ReadState` reads a state variable's first number (HUD air/stamina/health bars and map loading bars now read right; 515-GUI harness unchanged at 533 diffs, state-driven diffs vs dhewm3: hud 16 → 8, loading bars 1 → 0, chaingun 3 → 0, bfg 5 → 3); `DstColor, One` stages are skipped (the UI can't read the destination; the machinegun's "88" digit masks), not covered by the harness.
  - **Verified:** BFG status crossfades within one 67 ms capture step of dhewm3 (idle ~3.53 s, charge ~8.55 s after the raise); host + client: each player has only their own screen, no new network traffic.
  - **Cost:** `Doom3WeaponScreen.Update` ~0.07 ms/frame (p95 0.13–0.2), `Place` + FitText < 0.01, GUI light ~0.03; each text change `GuiTextAtlas.Repaint` 1.18 ms + `Halve` 0.85 ms (once per shot while firing); up to 5 extra render targets per screen.
  - **Open:** whether an emptied machinegun raises the next weapon as dhewm3 does (it reaches Lower/Holstered); the grabber and soul cube screens untested; the `DstColor, One` skip is an approximation.
- **Package 2d2: soul cube, weapon sys.spawn, BFG beams, running dry (2026-12-12; committed, first round).** Reviewed by the main session: built (0 errors), read the agent's notes, looked at `mine_f2.png` vs dhewm3's `beam1.png` (the mount's BFG shows a huge green swirl filling the view where dhewm3 shows a small ball; open below); the rest is the agent's. Scratch `C:\Users\Meowcat285\AppData\Local\Temp\claude\s\627847721064\scratchpad\2d2\`. Scratch paths below are relative to it.
  - **Running dry (no change).** gamex86.dll: IsReady (0x1009F7D0) counts outofammo; FireWeapon (0x10079120) with an empty clip and no ammo calls NextBestWeapon. Mount vs dhewm3 (`dry\mg_dry.trace.txt`, refs `dry\ref\timeline.jsonl`, mount `dry\mine_timeline.jsonl`): last shot to Lower 8 tics, lowering 13, pistol Raise the next tic, Idle 28 tics later, firing the tic after (attack held): the same counts. The machinegun's clip at the start (mount 10, dhewm3 20) comes from the trace harness's emulation of dhewm3's double give, not from the pickup path.
  - **Weapon sys.spawn.** `spawn` system native in the weapons' runtime goes to `IWeaponWorld.Spawn` (Doom3Weapon.Spawn.cs): a stand-in entity for the script (setOrigin, setShaderParm, getOrigin, remove), sent each weapon frame to the host (`HostSpawn` RPC: keys with origin and shaderParmN, parm 4 turned to the game clock), built with `Doom3Spawner.SpawnKeys`; later removes and parms by `HostSpawnedEvent`. Threads a weapon starts without an entity (doom_util's delayRemove) outlive a weapon switch. dhewm3 (`spawn\spawn.trace.txt`): env_bfg_overcharge 2.5 s after Fire at eye + 16 forward, parm4 = -time, removed 2.0 s later; env_grenade_explodeinhand 3.0 s after Fire, same place and removal. Mount: 2.5 s / 3.0 s, eye + 16, removed after 2.00 s.
    - Fixed on the way: on an s&box map (no Doom 3 map) clients never built spawned entities (Doom3EntitySync waited for a map load that never came; BuildSpawned needed a worldspawn). Spawns outside a map now carry `_doom3_mount`; a client with no map applies the host's load 0 and no-map record 14, and re-matches when its Doom 3 map goes while the host is on none (MapGone). Checked: flatgrass, and main.scene going s&box map → mars_city1 → back, the client's grenade spawn seen both times.
  - **Soul cube.** `weapon_soulcube` usable; FireWeapon's branch (0x10079259: HUD soulCubeNotReady, previous weapon); `idSoulCubeMissile` (Doom3Projectile.SoulCube.cs) per the dll: enemy by trace 1000 from the eye else the hostile with most health that sees the owner, 60 Hz steering, speed start + (end + start)·pct (dll adds; dhewm3 250 → +316.7/s), ×0.65 after the kill, return within 32 of the eye, snd_return, hidden, removed 2 s later; kill: damage_soulblast × power, smoke, health pool to the owner (5 per 333 ms, capped at missing health, snd_healthpulse) unless "boss". Charge: +1 soul per kill by a player's weapon (Doom3SoulCube system, IDamageable.OnDied), snd_soulcube_ready at full.
    - Mount vs dhewm3: launch 55 tics after Fire at eye+32, z −2 (same), pistol raised 6 tics after launch (same), path within sampling (return point (24, 5.7, 9.9) vs (22.9, 5.4, 9.9)), hidden at tic ~273 (dhewm3 snd_return 272), removed ~393 vs 392. With a Sandbox combat NPC: killed, player 60 → 100 in +5 steps every ~0.34 s. Pistol kill +1 soul; the cube's own kill +0 (same as dhewm3); kill without a weapon +0 (mount's choice).
    - Waits for monsters (Phase 5): enemies are Sandbox NPCs as a stand-in; AddAIKill only from idAI::Killed in the game; "can't select the cube while its missile flies" (UpdateWeapon 0x10079DAD) not done; no HUD events.
  - **BFG beams** (Doom3Projectile.Bfg.cs): targets at launch in the damageRadius box (Sandbox NPCs and players, alive, clear line to bounds centre, not the owner), synced; every 333 ms the first live target takes def_damageFreq × power (dll Think 0x1008C2D0; dhewm3 with two zombies damaged only the first, 5 per 20–21 tics); at the explosion every non-player target takes def_damage × power (dhewm3 floor shot: both zombies 200 × 1; mount 400 = 200 × power 2 for a 0.6 s charge, not a matched-charge comparison), beams widen to beam_WidthExplode and go 750 ms later. Quad per Doom3.exe 0x498BF0 drawn per view (SceneCustomObject) with skin_beam's duffybolt, pooled materials.
  - **Multiplayer** (package rebuilt; flatgrass host + one client): client's BFG → host ball with 3 targets, drawn on the client, beams gone 0.74 s after the explosion on both; soul cube from host and client works, kill smoke at the same spot; client's grenade in hand seen on both, gone after 2.0 s. Not run: late joiner (a joiner with no map won't get a spawn already live), Doom 3 map in MP.
  - **Cost:** first ball of a session 8.3 ms once (beam materials); later balls ~0.05 ms/frame update, draw ≤ 0.5 ms. Soul cube not measured.
  - **Unverified / open:** beam damage check is a sight line; first-target order is scene order (game: clip-list order); Sandbox NPCs vanish on death so the next target is damaged (game keeps damaging the corpse).
  - **Round 2 (committed).** Reviewed by the main session: built (0 errors), looked at `swirl\side_matched.png`.
    - **The green swirl is the game's:** stage 0 of the BFG muzzle smoke `bfg_barrel` (`caco_shot2`, size 5 → 60, life 0.5 s) at the barrel ~24 units from the eye; dhewm3 draws the same full-screen swirl (size and timing match at +0.15/+0.40/+0.55 s); the earlier dhewm3 shot was taken after it had ended. Still different: a white-yellow hot spot at the mount's muzzle (source unknown), longer and brighter spark streaks in the mount.
    - **Shots exploding ~20 units out: fixed.** `LaunchOrigin` swept the projectile clip from the eye; s&box's body box is ±8 against the game's ±16, so the eye can sit 8.2 units from a wall and the BFG's 20-unit clip started inside the wall behind. The game traces from where the view leaves the owner's bounds grown by the clip bounds (dll 0x100A726B..0x100A7304); new `LaunchFrom` does the same with the player's `BodyBox`, falling back to the eye. Balls now fly 290–360 units from the failing spot, also from a client in MP. Not proven: a shot parallel to a wall closer than 10 units.
    - **Matched-charge damage matches:** uncharged 200 on beam targets in both; full charge dhewm3 1600 = 200 × 4 × the zombie's head `damage_scale` 2, mount 800 (Sandbox NPCs have no damage zones). Splash not measured. The player's own BFG blast throws the mount player ~100 units where dhewm3's doesn't move: the known `push`-not-`knockback` item.
    - **Late joiner: fixed.** A client with no Doom 3 map while the host has none never asked for the full state; `StateOfNoMap()` now requests it once per load. Verified on flatgrass (a live `env_bfg_overcharge` reached the joiner) and on mars_city1 (a late joiner got an in-map spawned entity; a client's BFG beamed the host).
    - **Soul cube cost:** ~0.02 ms per frame warm, 2.5 ms on the kill frame; the first shot of a session had one 137 ms `Doom3Weapons.Tick` frame (cause not found); `Doom3SoulCube.Tick` not measured.
- **Package 2d3: Resurrection of Evil's weapons (2026-12-12; committed, first round).** Reviewed by the main session: built (0 errors), read the `Doom3Weapon.cs` diff (the clip change below), looked at `shots\sheet_db.png` and `shots\sheet_fire_art.png` (double-barrel idle, flash, smoke, reload and the charged artifact look right; not frame-matched; two tiles mislabelled: "mount artifact charged 10.5s" shows the double-barrel, dhewm3's "artifact petrified" shows the pistol; the artifact's HUD ammo reads "999+", not compared with the game); the rest is the agent's. Scratch `C:\Users\Meowcat285\AppData\Local\Temp\claude\s\627847721064\scratchpad\2d3\`; paths below are relative to it.
  - **RoE's weapons** (d3xp defs with a `weapon_scriptobject`): `weapon_shotgun_double` (slot 5), `weapon_grabber` (2), `weapon_bloodstone_passive` (12, the artifact), `weapon_bloodstone_active1/2/3` (13–15, the powers map scripts give; they use the passive's view model). d3xp also replaces `weapon_pistol.def`. d3xp slots: 0 flashlight, 1 fists, 2 grabber, 3 pistol, 4 shotgun, 5 double, 6 machinegun, 7 chaingun, 8 grenade, 9 plasma, 10 rockets, 11 bfg, 12–15 artifact.
  - **d3xp gamex86.dll** (Iced disassembly):
    - Ammo: the inventory doesn't count the clip. useAmmo 0x100B5060, addToClip 0x100B50E0, ammoAvailable 0x100B5190 = HasAmmo(type, required) + clip, totalAmmoCount 0x100B51E0, idWeapon::AmmoAvailable 0x100B4F80 (FireWeapon, UpdateWeapon, UpdateGUI) without the clip. launchProjectiles 0x100BA3B0 / launchProjectilesEllipse 0x100BAFD0: an empty clip stops them; the clip pays (or the power with powerAmmo), the inventory pays when clipSize is 0. Behind `IdTech4Mount.ClipApartFromInventory`.
    - launchProjectilesEllipse(num, A, B, fuse, power): r1..r3 per projectile, spin r1·2π, dir = fwd + up·sin(r3·B)·sin(spin) − left·sin(r2·A)·cos(spin), damage power 1; the launch origin is traced once, for the first (0x100BB2F8).
    - Brass is posted only if ejectBrassDelay ≥ 0 (0x100BB81A): the double-barrel's −1 leaves its two casings to its reload's EjectBrass calls.
    - UpdateGUI 0x100B5F40: totalammo without the clip, allammo "clip/available", player_ammo_count, grabber_state.
    - FireWeapon's artifact branch 0x1008A97A: passive current, active1 carried, ready → back to the previous weapon unless that's −1 or the passive, else NextBestWeapon (unreachable, since getPreviousWeapon 0x10084440 falls back to def_weapon0). NextBestWeapon 0x10086930 with minclipsize 0x10085420; none → slot 0 (the flashlight in d3xp).
    - launchPowerup(name, secs, useAmmo) 0x100BB870 → GivePowerup 0x10092E80. Powerup numbers (d3xp_main.script): berserk 0, invisibility 1, megahealth 2, adrenaline 3, invulnerability 4, helltime 5, envirosuit 6, envirotime 7.
    - Grabber natives at idWeapon +0x1164; idGrabber ctor 0x1004BDA0, StopDrag 0x1004BF70, grab distance +0x3C0 (384).
  - **dhewm3 -game d3xp** also showed: a new weapon's clip fills from what's carried when first raised; an uncharged artifact can be raised; fire with the passive charged gives helltime, charge −1000, then the previous weapon; active1's fire has no muzzle flash; asking for the held artifact puts the previous weapon back.
  - **Done:** double-barrel and artifact (passive + active1/2/3) on the VM; launchProjectilesEllipse, launchPowerup, the artifact gate, minclipsize, the def_weapon0 fallback, "call" frame commands, d3xp UpdateGUI fields. Powerups (`Doom3Weapon.Powerups.cs`): a host-synced `PowerupsOn` mask on the holder's artifact weapons with expiry, and the player def's `snd_helltime_*` sounds; given again while on restarts its time. Prefabs `shotgun_double`, `bloodstone_*` in the spawn menu (bloodstone's world model stands in for its missing pickup model).
  - **Verified (agent):** offline harness (`harness`, `HARNESS_D3XP=1`) matches dhewm3's db and art traces per tic (states, anims, sounds, ammo, projectiles); d3xp refs of the 2a bfg (powerAmmo), handgrenade (clipSize 0) and machinegun (`xp`) exact; base traces unchanged. In s&box (packaged, mounttestingmap main.scene, d3xp): db and art match, only trace_end differs, 140/140 projectiles.
  - **Multiplayer clip fix:** a client's own clip writes were dropped (Clip1 is host-synced), so its double-barrel came out of a reload "out of ammo" with a full clip. Now the owner keeps its clip until the host's copy agrees (`ClipSeen`, 1 s cap) and sends clip spends itself (`HostTakeClip`). This changes every clip weapon's client path; only the double-barrel has run on a client since (fires, reloads, fires: 40 projectiles; 2 casings on host and client; host, client and late joiner agree on clip, ammo and PowerupsOn; a late joiner sees helltime on; no warnings).
  - **Cost:** `Doom3Weapons.Tick` ~0.014 ms per tick (max 0.021) with the artifact held and helltime on; new scope `Doom3Weapon.UpdatePowerups`. No baseline run.
  - **Open:** on a client the reserve drops 1–2 tics after the clip (untested with real latency); the late joiner lists the host's passive and active3 in swapped order (values agree, cause unknown).
  - **Not verified:** base weapons on a client since the clip change; RoE weapons on a Doom 3 map; NextBestWeapon's d3xp branch in the engine; the artifact's spawn-menu entry; the host's view of a client's weapon.
  - **Owed:** the grabber (natives only, `grabber_state` −1, not in Supported; props next, monsters wait for Phase 5); powerup effects (berserk, invulnerability; helltime's slowdown is on hold while the user asks other players and devs how it should behave in multiplayer outside Doom 3 maps); startWeaponLight/Particle/Smoke are no-ops; ammo is per mount (Doom 3 shells don't feed d3xp's double-barrel, slot numbers from the two mounts collide); toggle-select only in the trace player.
  - **Round 2 (committed).** Reviewed by the main session: built (0 errors), read the `Doom3Weapon.cs` diff (SlotOrder, the reserve overrides); the rest is the agent's. Scratch `r2\` holds the client, host and grab traces.
    - **Client check of the clip change:** pistol, shotgun, machinegun, chaingun, plasma gun, rocket launcher, BFG, hand grenade and a dry run (into NextBestWeapon, then fists) run as the client (packaged, host + one client, mounttestingmap). Ordered weapon/state/clip/reserve changes match dhewm3 for every weapon; projectile counts equal (18/169/81/83/66/9/5/10/152); the host sees the client's flashes and casings (casings above ~64 read low from `doom3_brass_max`). No regression found.
    - **Fixed in round 3 (below):** on the client only, the machinegun's long burst fires every 6 tics where dhewm3 and the host alternate 6 and 7: `sys.getTime() >= next_attack` at 10100 ms is true on the client, false on the host, from the same Fire tic. Reproduces. The clip empties up to 27 tics early; the dry run drifts up to 27 tics late. Plain C# float math gives the same bits on both, so it's the mount's runtime state on the client. Not known whether it predates round 1's clip change.
    - **Shotgun raised half full: fixed** (older than the clip change). A weapon given without ammo raised with 4 of 8; dhewm3 raises it full. `TopUpNewClip` fills the clip from the reserve on the first raise; host dry trace diff 0.
    - **Client reserve lag: fixed.** The owner keeps what it took from the reserve until the host's count agrees or 1 s passes (`GetReserveAmmo`/`TakeReserveAmmo` overrides, a per-inventory table). In all nine client runs clip and reserve changed on the same tic.
    - **Late joiner's order: fixed.** Sandbox's inventory has 6 slots, so the double-barrel (5) and the artifacts (12–15) share slot 5 with equal SlotOrder, and ties fall to network spawn order. SlotOrder is now the Doom slot; host, client and late joiner list the same order.
    - **Toggle-select: not done.** `BaseInventoryComponent.SwitchInternal` returns early for the active item without telling it; the only earlier hook, `OnSwitching`, belongs to Sandbox's player inventory. No clean mount-side hook.
    - **Grabber** (`Doom3Weapon.Grabber.cs`, `weapon_grabber` in Supported), from the d3xp dll: 6-wide trace to 384, radius < 96, speed < 1500, hold 72 along the view, throw 1000 along the view within 64 of the hold point (`grabber_release`), drop after 3 s (`grabber_maindrop`), attack must be let go before the next grab. Host vs dhewm3 (moveable_cartonbox1): states and sounds within a tic (OpenFire 120, release 210, drop 630 vs 631), held ~76 from the eye, thrown at 1006. As a client on a host-owned box: pulled, held, thrown at 1013, dropped after 180 tics (dhewm3 181), not re-grabbed. The pull is a velocity proportional to distance fitted to dhewm3's curve, not the game's force; no jitter/shake, no beam (`textures/smf/flareSizeable`). Phase 5: monsters, players, NPCs, projectiles. Not verified: Doom 3 map movables in the mount (only a Rigidbody box), other players hearing its sounds, the throw's spin.
    - **Artifact HUD: differs, user decision.** The game (UpdateHudAmmo 0x1007CD60) shows the uses (charge/1000, at most 3) as the total, "--" for clip and clips, and the stones in `hud_bloodstone`. The mount shows "999+" because Sandbox's HUD reads the reserve, which the scripts need in points. Fixing it needs a Sandbox HUD change or a mount HUD. Sheet labels fixed (`shots\sheet_db.png`, `shots\sheet_art.png`).
  - **Round 3 (committed): the client's fire timing was the trace harness's.** Reviewed by the main session: built (0 errors), read the one-line diff; the rest is the agent's. A client's weapon trace didn't reset the weapon clock as the host's does, so its `sys.getTime()` ran ~15 s ahead; script times are floats (`sys.getTime() + MACHINEGUN_FIRERATE`), so they round by the clock's size and `next_attack` landed a tic early every other shot. Probe (`r3\host_probe.txt`, `client_probe.txt`): host frame 601 Time 10.016, next_attack 10.116001 (0x4121DB24), fires at 607 as dhewm3. Older than the clip change (b7738aa1 already skipped the reset; shown by the probe, b7738aa1 not run). Fix: `Doom3WeaponTrace` resets the clock on a client trace too; play is unchanged. Client vs dhewm3 after: machinegun 91/95 state changes on the same tic (fires 600/607/613/620…), chaingun 12/20, plasma 76/80, dry run a constant 3–5 tics late (was up to 27); the rest are the round trip to the host for gives and switches; ammo sequences and projectile counts match. In play each machine's script clock is its own, as each game machine's is.
- **Package 2d4: world model animation, OwnerDied, spawn-menu sweep, artifact HUD (2026-12-12/13; committed).** Reviewed by the main session: built (0 errors), looked at `sheet_world_model.png` (six rows, dhewm3 brightened ×2.5 vs the mount's host view of a client: the world model follows the anims; on the s&box body the machinegun's reload sits higher, above the head, where dhewm3's is at the shoulder, and no grenade is visible in the mount's hands; the plasma row isn't the same moment); the rest is the agent's. Scratch `C:\Users\Meowcat285\AppData\Local\Temp\claude\s\627847721064\scratchpad\2d4\`. User decisions (2026-12-13): world-model animation sounds match the game with no doubles; bind pose during the raise kept; late joiner replays the last anim; artifact toggle-select left out (a known difference); artifact uses shown in Sandbox's ammo counter.
  - **Game (gamex86.dll):** playAnim 0x100a2c30 / playCycle 0x100a2df0 play the same name on the world model (same channel, time, blend; a missing name leaves it as it was). Setting up the world model (0x100a0b90) plays nothing, so it's in its bind pose until then. The MP snapshot (0x100a2790/0x100a27f0/0x100a2900) carries clip, world model, a reload bit, isFiring, reload and skin events; every client runs every weapon script. Only the chaingun turns a world-model joint (`toob`, ang_y). dhewm3: the chaingun stays in idle while firing (barrels spin); the plasma gun's `plasma_fire` starts on the view and world model in the same tic.
  - **Mount:** `Doom3WeaponWorldPose.cs` (sequence on the mount's clock, blend from the last drawn pose, joint spin, bind pose); `Doom3Weapon.WorldAnim.cs` (owner writes `[Sync] WorldAnim` = `count|name|blendMs|cycle|idleAfter`; every machine looks it up on its own world model; NPCs play `fire` then idle; barrel spin by the script's angle on the owner, else `[Sync] WorldSpin` rounded to 15°/s, resent on a change > 30°/s or a stop; a new world model on a non-owner takes the synced anim). World-model sound frame commands: only the plasma gun has them (fire1, reload, noammo; same shaders as its view model; scan of every Doom 3/RoE weapon def); copies play them and the owner no longer broadcasts those.
  - **Verified in MP** (packaged, host + client + late joiner): chaingun bind pose in the raise, idle, flash; shotgun fire; machinegun reload from a partly empty clip; grenade idle (throw anims aren't on its world model); barrel spin ~12 updates up to 510°/s, none steady, ~10 down; one remote sound per plasma shot. The late joiner's copy first stuck in its bind pose (Sandbox disables/holsters a weapon on its way in, marking the anim seen); fixed, it now plays idle and spins at the synced 495°/s. Anim order matched dhewm3 over 16 s.
  - **OwnerDied** (`Doom3Weapon.Death.cs`): game 0x100a4ce0 runs the script's OwnerDied, then hides the weapon; dhewm3 drops a cooked grenade at speed 0 from the barrel (4 fwd, 20 right, 5 down of the eye), chaingun fires nothing after. Mount: runs once when the holder's health < 1, before the script stops; host → owner by `OwnerDiedRpc`; a dying client's launch reaches the host by static `HostLaunchDetached`. Root cause of a first launch from the eye: Sandbox destroys the player and view model before the weapon's script ends; the barrel is now remembered each weapon frame. Verified: host (4.4, 20.3, 5.5) vs dhewm3 (4.1, 20.5, 5.4), explodes at its fuse; client's grenade on the host 0.02 s later; chaingun death on both fires nothing. The mount's traces don't log body/body3 stops (they do stop). Not wired: Enter/ExitCinematic (Phase 6, call sites noted), WeaponStolen (Sandbox's drop holsters first, same result), NetCatchup.
  - **Spawn-menu sweep** (`GameManager.Spawn("mountprefab:…")`, Sandbox's pickup path): all 13 Doom 3 and 7 RoE weapon prefabs pick up, raise (view and world model), fire, reload where they have a clip. One warning: `ui/hud/weapon_icon_test.png not found` (the mount sets no `DisplayIcon`; open: the game's HUD icons). Not done: world spawn with touch pickup; ammo/item pickups.
  - **Artifact HUD:** Vitals.razor shows `Ammo1` = `GetReserveAmmo` (protected virtual); the mount's override returns the artifact's uses (charge / 1000, 0–3, as d3xp UpdateHudAmmo), no clip ("--"); the scripts read and spend the raw pool in points. "999+" was the 3000-point pool capped by VitalsSection. Verified: 3 at 3000, 2 after a power. Not verified: a spectator's HUD.
  - **Not verified:** the blend's look; where the pistol and plasma gun sit in their raise in dhewm3 (too dark even with a spawned light; wait for the bright test room the user's dhewm3 tool agent is building).
  - **Package 2d5: weapon HUD icons, artifact powers without slow-mo (2026-12-13; committed).** User decision: helltime gets no slow-mo in single or multiplayer; the artifact keeps its other buffs; a replacement buff "for balancing" is not chosen. Reviewed by the main session: built (0 errors), looked at `2d5\shots\invulnerability_2.png` (the screen effect is an off-centre reddish ring on the left of the view with a faint feedback ghost, which looks suspect next to the game's described "clear oval"; not compared) and `hud.png`; the rest is the agent's. No dhewm3 comparison this round (a dhewm3 the agent didn't start was running).
    - **HUD icons:** `Doom3Weapon.Configure` sets `DisplayIcon` to the game's icons (`mount://<ident>/guis/assets/hud/icons/<name>.vtex`): base's 12 from hud.gui's `WeapIcon0..11` and mphud.gui's materials, `pda` for the PDA. Assumed: RoE's `doublebarrelw`, `grabberw`, `bloodorbw` (all four artifacts) from its hud.mtr, which nothing in RoE uses. Verified: resolve on host and client, the `weapon_icon_test.png` warning is gone. Not verified: how they look in Sandbox's weapon list and pickup notice (Sandbox's own are 512×256, ours 64×64/128×64).
    - **Powers** (`Doom3Powers.cs`, `Doom3PowerScreen.cs`, `shaders/idtech4/powerfx.shader`; from the existing `PowerupsOn` mask). From d3xp's dll, single-player rules: berserk walk/run ×1.7 (crouch not), melee damage ×30, reach ×2, push ×1.7, `snd_hit_berserk` on bleeding targets, projectile damage ×2 on direct hits on actors and BFG beam ticks (not splash); invulnerability takes 0 damage except `noGod` (Sandbox `OnDamaging` accepted 0; `kill` still works); screen effect a feedback trail around a clear oval (`textures/smf/bloodorb1/2/3`), 1 s fades, invulnerability over berserk over helltime, owner only. MP-only rules left out (forced fists, skins, messages, gibbing). Not hooked: all powers ending on teleport/cinematic while helltime is on.
    - **Verified (agent, editor + client):** 30 damage 100→70 without, stays 100 invulnerable (host's and client's player); berserk speed 275/475 → 467.5/807.5 on both, back after; fists 600 (20 × 30); RoE pistol 14 → 28. Not verified: the screen effect against the game (camera mirror captures leave such effects out; waits for the user's new full-screen-fx capture tool), its clock (real time assumed); "actor" for ×2 is anything damageable; the soul cube's damage isn't scaled.
    - **Helltime without slow-mo** does only: its start/loop/stop sounds, the neutral trail effect, and blocking the charged artifact from firing while on. No damage, speed or defence change. User (2026-12-13): no replacement buff for now.
  - **Rule broken (agent, reported to the user):** one packaged build ran at 11:17 while the user's own sbox.exe (PID 2924) was open; the agent listed processes but didn't stop on the result.
  - **Play-test fixes (2026-12-13; committed): BFG arc loop, dark weapons, PDA wheel, artifact screen effect.** Reviewed by the main session: built (0 errors), read the arc, own-shadow and anyLoops diffs, looked at `2d3\amb\ab\cmp_shotgun_10_68.png` (before is dark, after matches pre-regression) and `2d3\fx\sheet2_inv.png` (invulnerability now a centred clear oval like the game's capture); checked dhewm3 config hashes and no leftover processes; the rest is the agent's. **User decision (2026-12-13):** keep the player's own first-person body shadow off while Doom 3 weapons are held (the game's single-player rule). **Reopened by the user:** the PDA email body should scroll (it is a readonly wrapped editDef); being rechecked in Doom3.exe. Not done: pistol/plasma raise check in the test room, 2d4 remote-sound check with doom3-mp-run, Doom 3 map pixel diff, berserk/helltime matching on the same map. The agent's notes:

    **1. BFG arc kept looping** (`Doom3Projectile.Bfg.cs`, `Doom3Weapon.cs`)
    - **Cause:** StartBeams played `snd_beam` (player_bfg_arc, looping) with `GameObject.PlaySound` and dropped the handle, so
      nothing ever stopped it. A looping s&box sound outlives its GameObject.
    - **What the game does** (doom3-sound-trace, agenttest, scratch `2d3\arc\snd_wall`, `snd_range`; an earlier
      doom3-entity-trace run agrees):
      - At launch (tic 156) the ball starts player_bfg_fly on body and player_bfg_arc on body2.
      - Hitting a wall (tic 238) or at the fuse (tic 426, 4.5 s): body2 is stopped, then player_bfg_2explode starts on body,
        which also stops the fly sound.
      - So the arc stops at the explosion, not at removal and not with the beams 750 ms later.
    - **Fix:**
      - The arc's handle is kept and stopped in BeamsExploded. That runs on every machine from BroadcastExplode, which both
        the wall hit and the fuse go through.
      - It is also stopped in StopBeams (OnDestroy), for a ball removed without exploding.
      - `snd_fly` was already kept and stopped at the explosion, at OnDestroy and at the soul cube's return.
    - **Sweep of the mount's other sound starts** (every `PlaySound` / `Sound.Play` in Code). Every looping shader a weapon or
      projectile def names was scanned from the base and d3xp paks (`2d3\tools\loops.py`):
      - Projectiles' fly loops: kept and stopped.
      - Weapon loops: chaingun snd_spin, chainsaw, plasma/soul cube hum, artifact whisper/idle loop, grabber hum, fireloop and
        electroloop. All are on named channels, which the weapon keeps per channel and stops on holster, on disable, and when
        a new sound starts on the channel.
      - Helltime's loop: kept.
      - Hardening, not a fix: a looping shader started on channel 0 (ANY) kept no handle. No game def does this, but the weapon
        now keeps such handles and stops them with the rest (`anyLoops`).
      - Not checked: GUI `play` sounds with a looping shader (Doom3Gui.PlayEverywhere drops its handle). Movers and speakers
        go through Doom3SoundEmitter.
    - **Verified in s&box multiplayer** (packaged build, host sbox-dev on mounttestingmap plus a joined sbox.exe client; every
      `SoundHandle.GetActive` listed on both machines, script `2d3\mp\snd.cs`):
      - BFG fired by the host, and by the client: arc_N.wav.loop and bfg_fly.wav.loop play on both machines in flight.
      - Soul cube fired by the host, and by the client: fly_loop_01.wav.loop plays on both machines in flight.
      - After the explosion or the cube's return, nothing of either is left on either machine.
      - Seen in passing, not looked into: the host's own bfg_fire was not in the client's list while the client's was in the
        host's; the soul cube's fire sound was not seen in either list.

    **2. Weapons too dark on s&box maps** (`Doom3Weapon.Holds.cs`)
    - **Not the ambient or the shader.**
      - Bisect: worktrees under scratch, editor restarted on each commit, flatgrass, pistol and shotgun at fixed views (scripts
        in `2d3\amb\`). Bright through 732c0e5f, dark from **222cd94a** (2e, third-person holds). That commit has no shader
        change.
      - HEAD's code with 28847ec7's surface.shader swapped in was still dark.
      - Views where the gun faces away from the sun matched 28847ec7, so the ambient path is unchanged.
    - **Cause:** a frozen-scene A/B at HEAD (`2d3\amb\ab\hs68_*`, the view model's mean brightness):

      | change | view model brightness |
      |---|---|
      | none | 13.0 |
      | world model's shadow off | 13.0 |
      | body and clothing shadow off | 24.5, as at 28847ec7 |

      The holds raise the citizen's arms to the marine's aim, in front of the eye. The engine's first-person shadow copies
      of the body (PlayerController.CastShadowsInFirstPerson) then put the view model in their shadow, so only the ambient
      lit it.
    - **What the game does** (gamex86.dll):
      - g_showPlayerShadow (static cvar at 0x101E6DD4) is "0", "enables shadow of player model".
      - For the player's body and head (0x10083E07), and for the world weapon in PresentWeapon (0x100A6518): unless
        isMultiplayer (0x1043F420), g_showPlayerShadow or pm_thirdPerson is set, renderEntity +0x30 is set to the owner's
        entity number + 1. The weapon also gets +0x34 = entity number + 100. Otherwise +0x30 is 0.
      - That +0x30 is "no shadow in the owner's view" is inferred from the cvar. So in single player the player casts no
        shadow in their own view. In multiplayer the game does cast it.
    - **Fix:** while a Doom 3 weapon is held with the marine's holds, the local holder's `CastShadowsInFirstPerson` is off, as
      in the game's single player.
      - The previous value is put back on holster, disable or destroy. A later weapon of the same player takes the claim
        over, so the order of holster and deploy doesn't matter.
      - Other players' bodies and third person keep their shadows.
      - **Your choice:** this follows single player, not the game's multiplayer rule, and it turns off an s&box feature (your
        own body's shadow) while Doom 3 weapons are out.
    - **Verified:** before (HEAD) and after shots of pistol, shotgun, machinegun and grenade at three views on flatgrass, in a
      fresh editor. They match 28847ec7's lighting (`2d3\amb\shots\{head,fix,old}_*.png`, crops `2d3\amb\ab\cmp_*.png`).
    - **Not done:**
      - The indoor s&box map with probes.
      - The Doom 3 map pixel diff. No shader or map code changed, and the change only applies while a Doom 3 weapon is held in
        first person, but nothing was run.
    - **Unresolved:** the editor logs "surface.shader compiled, but doesn't load here: Resource header version 7, expected 12"
      (also foglight and powerfx) from Borealis.Vulkan, in every worktree. Shaders still run: powerfx's run-time compile of
      the edited source took effect. Not looked into.

    **3. PDA email wheel** (no code change)
    - **What the game does** (Doom3.exe disassembly, scratch `pdafix\list.asm`/`edit.asm`):
      - The list maps the wheel to up and down arrows (0x535A4B..0x535A78), so the selection moves and onAction runs.
      - The editDef handler has no wheel case.
      - Focus moves on a mouse-1 press to the window under the cursor (0x54F520).
      - So: after clicking the list, the wheel changes the email. After clicking the message body, the wheel does nothing
        until the list is clicked again. This is the behaviour the user reported, and it is the game's.
    - **dhewm3 can't confirm this:** none of the tools inject the wheel or keys into GUIs.
    - **The mount does the same** (scratch harness, `2d3\pdah\wheel.txt`). Selection after each step:

      | step | selection |
      |---|---|
      | wheel before any click | 0 |
      | click a row | 1 |
      | wheel, wheel | 2, 3 |
      | click the body, then wheel down and up | stays 3 |
      | click a row again | 5 |
      | wheel down, then up | 6, 5 |

      "Stops completely" is the body taking focus, which the game does too.
    - The 29 scroll cases give output identical to the committed run that matched dhewm3 29/29; cmpall against dhewm3's
      out1/out32 reports 0 differences.

    **4. Artifact screen effect: off-centre ring and a ghost on the left** (`powerfx.shader`, `Doom3PowerScreen.cs`)
    - **Game reference:** doom3-screen-fx-capture, RoE, agenttest, HUD and weapon off, invulnerability at 0.5/1.5/2.5 s and
      after a turn, berserk and helltime at 1.5/2.5 s (`2d3\fx\d3_*`). It shows a centred clear oval, and the trail fills
      every edge.
    - **Cause 1:** `_accum` was read with the alpha the accumulation was written with, which is 0 at the edges where the mask
      is 0.
      - So ac_capture's and ac_draw's first stage ("blend blend", alpha 1) didn't cover the edges. They showed the plain frame.
      - In the bottom-left 512 × 512, the unscaled accumulation left there showed through: the ghost.
      - Now `_accum` reads with alpha 1, taken to be the game's copy of the framebuffer keeping no alpha. That is inferred
        from the game's frames, not found in the dll.
    - **Cause 2:** positions came from the camera's ScreenRect, which isn't the target's size when the camera renders at
      another size (screenshots). The shader now uses the grabbed frame's dimensions.
    - **Cause 3:** the trail stepped once per rendered frame. Each step rotates, scales and tints by a fixed amount, so above
      60 fps it smeared several times faster.
      - It now steps at most 60 times a second. Doom 3 runs and draws at 60 Hz; that this explains the game's rate is an
        assumption.
    - **After** (`2d3\fx\sheet2_inv.png`, `sheet2_bh.png`, mount shots `2d3\amb\fx\after2_*`):
      - Invulnerability: a centred clear oval with red edges, like the game.
      - Berserk: still a stronger red swirl than the game's.
      - Helltime: a stronger edge blur than the game's.
      - The scenes differ (bright sky on flatgrass, the grey room in the game), so the colours can't be compared. Matching
        needs the same Doom 3 map on both sides.
    - **Not done:** the packaged build in the Steam folder was made before these screen-effect edits (it has fixes 1 and 2).

    **Not done this round:**
    - The pistol/plasma raise position against the game in the bright test room.
    - 2d4's remote weapon sounds and late joiner with doom3-mp-run plus doom3-sound-trace.

    **Tool notes for the tools agent:**
    - doom3-sound-trace worked as documented (`record heard` with `record entity`, `-TestMap -Sound`).
    - doom3-screen-fx-capture worked as documented. There is no trace action to set the view's pitch smoothly; `angles` and
      `hold turn` were enough.
    - No limits hit, apart from the known one: GUIs get no wheel or key input in any tool.

    dhewm3 config hashes (SHA-256 prefixes) unchanged: 413c4eab / d5b3403a / 95fa8c30. All dhewm3 runs went through hidrun.ps1
    on the hidden desktop, and the runners use their own temporary home.
  - **PDA email body scrolling (2026-12-13; committed).** Reopened by the user. **User decision (2026-12-13):** the wheel does not scroll the email body, as in the game. Reviewed by the main session: built (0 errors), read the `Doom3Pda.cs` diff; the rest is the agent's, from Doom3.exe's disassembly (no dhewm3 tool sends wheel, Ctrl+keys or mouse2). Not yet played in the editor. The agent's notes:

    The user remembers scrolling an email's text in Doom 3. The body is `editDef DDUBMail2` (wrap 1, readonly 1, 445x170).
    Doom3.exe's disassembly shows the ways it can scroll; the mount now has all of them.

    **What Doom3.exe does** (addresses in Doom3.exe):
    - **The wheel never scrolls the body.** The edit field's HandleEvent (0x524470) has no case for 0xC3/0xC4. In the whole
      of Doom3.exe the only GUI code that compares a key with the wheel's is the list's (0x535a4b/0x535a64, which turns it
      into the up and down arrows) and the console's (0x4291c8). The slider's HandleEvent (0x53e070) has no wheel case either.
    - **Ctrl+Up / Ctrl+Down scroll the body one line** (0x524b07..0x524bda: the scroll bar's value ± 1.0, 0x74bedc, via
      SetValue 0x53de60).
    - **Plain Up/Down, Left/Right, Home and End do not scroll it.** They move the text cursor, but UpdateScroller (0x5235f0)
      sets the cursor to -1 when the field is read-only, and returns before scrolling to the cursor (0x52392d). PgUp and PgDn
      have no case in the edit field.
    - **The scroll bar.** A wrapped edit field has a slider child as its scroll bar. UpdateScroller sets its range to
      0..lines - visible + 1, step 1 (SetRange 0x53d8a0, called at 0x5238f3).
      - Dragging with mouse1: the slider takes the mouse capture. Its flag 0x4000 (0x53de3e) makes 0x54f6ea call
        SetCapture 0x541560. RouteMouseCoords (0x53e4f0) then moves the thumb. The mount already had this.
      - Mouse2 on the bar: one step towards the cursor, judged against the thumb's position (0x53e070).
    - **Focus.**
      - SetFocus (0x540df0) only takes windows with flag 0x800. The edit field sets it unconditionally, read-only too
        (0x523e07), and so does the list (0x53741e). The slider never sets it.
      - A click on the scroll bar reaches it through the edit field, so the edit field takes the focus and keeps it.
        Ctrl+arrows still work after dragging the bar.
      - The slider's own arrow-key case (left/right, ± step) is therefore unreachable inside a list or edit field.
      - Keys go to the focused window (0x540dd0, used from 0x54fa72 to 0x54fc51), not to the window under the cursor.
      - Mouse2 also gives focus (0x54f8eb).
    - **Correction to an earlier note:** 0x541460 is not SetFocus. It moves a child with flag 0x200 to the front of its
      parent's children.

    So the user's memory fits the scroll bar (drag or right-click) or Ctrl+arrows. It does not fit the wheel. After a click
    in the body, the wheel does nothing because the focus has left the list. That is the game's behaviour, and the mount
    keeps it.

    **Mount changes (uncommitted):**
    - `GuiWindow.Key( key, ctrl )`: a focused edit field takes Ctrl+Up/Down as ± one line. It ignores everything else,
      including the wheel.
    - The list takes the new `GuiKey.WheelUp`/`WheelDown` exactly as it took Up/Down before.
    - `GuiWindow.ScrollerClick2` and `ScrollerUnder`, with `GuiInstance.MouseButton2()`: mouse2 on a list's or edit field's
      scroll bar moves it one step and focuses that window.
    - `Doom3Pda` now:
      - sends the wheel as WheelUp/WheelDown;
      - sends the keyboard's up/down arrows and PgUp/PgDn, with Ctrl state from `Input.Keyboard` ("ctrl"/"rctrl");
      - sends attack2 presses as mouse2.
    - Scrollbar clicks keep the focus on the list or edit field, as before; a comment now cites the flags.
    - Files: `IdTech4/Code/Gui/GuiWindow.cs`, `IdTech4/Code/Gui/GuiInstance.cs`, `IdTech4/Code/Components/Doom3Pda.cs`.
      `dotnet build` gives 0 errors.

    **Verified (scratch harness `2d3\pdah`, `2d3\shots_body.txt`, outputs in `2d3\out_body2`):**
    - The 29 PDA scroll cases are identical to `pdafix\mout_scroll` (29 same, 0 differ). cmpall against the dhewm3
      references gives 0 differences.
    - The wheel sequence (`wheel.txt`) is unchanged.
    - New body cases. The harness has no GuiPanel layout, so the body gets a stand-in of 40 wrapped lines with 7 shown
      (range 34). The real line count is GuiPanel's and has not changed.
      - **wheel:** wheel after a body click gives no change.
      - **Ctrl+arrows:** Ctrl+Down ×3 goes 0→3. Ctrl+Up goes 3→2. Plain Up/Down and PgDn give no change.
      - **Top clamp:** Ctrl+Up at the top stays at 0.
      - **Drag:** dragging the bar goes to 25. The wheel then does nothing, Ctrl+Down goes to 26, and dragging back up goes
        to 0.
      - **Bottom clamp:** a drag to the bottom gives 34, and Ctrl+Down stays at 34.
      - **Right-click:** right-click below the thumb ×2 goes 0→2, above it goes to 1, and the body has the focus.
      - **List scrollbar:** after a click on the list's scroll bar the wheel still moves the selection.

    **What the dll leaves open, or wasn't checked:**
    - **Mouse2 compare:** the slider compares the cursor's y with [3E4h] (0x53e0d7 and 0x53e127). Greater than it adds a
      step, less than it subtracts one, and equal leaves it alone. [3E4h] is read as the thumb's top in GUI coordinates,
      which is not confirmed. If it is the thumb's centre, a click in the thumb's lower half would page the other way.
    - **Held mouse2:** whether holding mouse2 drags the thumb, as the capture suggests, isn't followed.
    - **Keyboard reaching the PDA:** that Doom3.exe hands the PDA GUI the keyboard's arrows and Ctrl was not re-checked
      this round, only the mouse routing (gamex86 0x1006d7a0).
    - **Mouse2 reaching the PDA:** that mouse2 reaches the PDA rather than a binding was also not checked.
    - **No dhewm3 confirmation:** none of the tools send the wheel, Ctrl+keys or mouse2.
    - **In-game:** the in-game PDA was not played. A real long email (one whose text overflows 170 px) should be scrolled
      in the editor with Ctrl+Down, the bar and right-click.
    - **[40Ch] in UpdateScroller:** this field forces the slider to the end. Its name and source weren't identified, and
      the PDA doesn't seem to set it.
- **The PDA, usable in game as a weapon (user, 2026-12-05; the plan).** The game ships it as one: `def/weapon_pda.def`'s `weapon_pda` (`inv_weapon` "weapon_pda", `weapon_scriptobject` "item_pda", view model `viewmodel_pda` with raise/idle/putaway anims, `mtr_guiLightShader`, no ammo or clip), `script/weapon_pda.script`, and `guis/pda.gui` (152 KB). So it's another weapon on the VM, plus its screen:
  - A prefab like the other weapons' (spawn menu, inventory slot, raise and lower through its script), given by picking up an `idPDAItem` or from the spawn menu.
  - Selecting it raises it and opens `guis/pda.gui` for that player; putting it away closes it. Find in the dll and with dhewm3 what `openPDA` and `inPDA` do, when the game opens and closes the screen against the raise and lower anims, what input it takes while open (cursor, clicks, movement), and what it does to the view.
  - The screen is that player's own (full screen or on the view model: check which the game does), not a shared world GUI: its state is per player, and other players only see the world model being held.
  - Contents: start with what the GUI needs to open and navigate without errors (the player's name and the PDA's own entry). What picked-up PDAs, emails, audio logs, video disks and security clearances fill in comes with `idPDAItem`, `idTarget_GiveEmail`/`_GiveSecurity` and the `pda` decls (Phase 4); list what's empty until then.
  - Multiplayer: each player has their own PDA and screen; pickups that add to it follow whatever Phase 4 decides for shared or per-player items. **Decided by the user (2026-12-11): progression is shared by everyone:** collected PDAs, emails and text logs, audio logs, video disks, security clearances and objectives belong to the session (one host-owned store, synced to every machine and to joiners); only each player's screen state (page, selection, playback) is their own.
  - Verify against `doom3-gui-reference` (pda.gui) and `doom3-weapon-capture` (raise, idle, lower).
- **Delete `Doom3Weapon.Scripts.cs`** once every weapon runs on the VM. Keep `WeaponDecls`, `WeaponPrefabs`, `ModelSkins` and the per-index material override trick (`Doom3Weapon.UseGroup`: choosing a material group by name made the chaingun's muzzle flash draw with the gun's material).
- **Networking:** the owner runs the weapon's script for responsiveness. Ammo, projectiles and damage stay host-authoritative through RPCs, as now. Proxies don't run the script; they get the view and world animation from synced state. Decide whether the `WEAPON_NET*` paths are worth emulating or the owner/host split replaces them.
- **Verify:**
  - With the same list as the current weapons (every state of every weapon on alphalabs1), plus lowering, the soul cube, and the grenade switching away when it's empty.
  - Every weapon spawned from the spawn menu in a non-Doom map: Sandbox's own, or another mount's.
  - The dhewm3 comparison curves line up.
  - The user signs off on the feel.

### Code review 2026-12-18, group 1 fixes (2026-12-18; committed)

An Opus agent made the eight fixes in section 1 of `Docs/code-review-2026-12-18.md`. The main session read the whole diff and rebuilt offline (`--no-incremental`: 0 errors, 89 warnings, the same 89 as HEAD before the change; the old 68 baseline is out of date). Nothing was run in s&box or dhewm3: each fix was checked by reading the mount's code, and sbox-public's engine and Sandbox code where it matters.

**1. Trigger touch sets (Doom3Trigger.cs, Doom3Door.cs, Doom3Entity.cs).**
- *Change:* Doom3Trigger and Doom3DoorTrigger now use the object-level `ITriggerListener.OnTriggerEnter/Exit(GameObject)` instead of the per-collider overloads. There is a new shared `Doom3TouchingPlayers` (end of Doom3Trigger.cs) that keeps the players by the game object that came in. A player counts as inside while any of their objects is. The class also drops invalid entries and returns each player once per tick from a kept list. The door's locked sound still plays only when a player first comes in (`Enter` returns whether the player is new). There is a new `Doom3Entity.PlayerOf(GameObject)`.
- *Verified by reading:* in sbox-public `CollisionEventSystem`, the object-level events count collider pairs per `other.Body.GameObject`. They fire on the first pair in and the last pair out, and also on a disabled collider (`RemoveDeactivated`). PlayerController's capsule and feet box sit on one `Colliders` child under the player's Rigidbody, so `other.Body.GameObject` is the player root and `PlayerOf` resolves it.
- *Other listeners:* Doom3Trigger and Doom3DoorTrigger are the only `ITriggerListener`s in the mount. Doom3Target's activator, items and ammo use touch checks, not trigger listeners.
- *Not verified:* no play test of standing on stairs or jumping in a trigger.

**2. Live materials and global parms (MaterialLoader.cs LiveMaterial, IdTech4Mount.cs).**
- *Change:* `LiveMaterial.Make` builds with `Globals = mount.Globals` (the mount's last applied globals, as `BuildMaterial` uses). A declaration that reads globals is made dynamic and registered once with `IdTech4Mount.WatchGlobals`, which keeps a weak list of LiveMaterials. `ApplyGlobals` now also calls `LiveMaterial.ApplyGlobals`, which re-plans from what the material was last made or written from (`made`: the declaration, or the bound declaration for bound ones) and writes the numbers if the signature is unchanged. A released material returns false and is dropped from the list.
- `UpdateBound` plans with the globals too and records the new bound declaration. Its padded-texture write moved into a shared `WriteValues`. The unbound `Update` path writes parms as attributes and doesn't depend on globals.
- `doom3_shader_parms` now also lists the live materials that read globals.
- *Per-scene caveat:* unchanged. Globals are the mount's last applied values, as the shared path already does.
- *Checked in s&box (see below):* the materials are used only on `mp/d3dm1` (only group3, `global2`), not delta1.

**3. Light record images (Doom3Light.cs).**
- *Change:* `ApplyRecord` passes a list kept on the light (`recordImages`), cleared and refilled each time, as the weapon flashlight does. The textures are now held strongly while the record points at them.
- *Not changed:* `LoadVolume`'s images were already held in fields. The MapLoader.cs ~1743 comment ("added to kept ... when a light's material changes at run time (Doom3Light)") now matches without an edit.
- *Not verified:* whether the engine would have kept them anyway.

**4. Soul cube pool (Doom3SoulCube.cs).**
- *Change:* each tick still heals the pool's whole part up to 5. A last part below 1 is now healed whole, so the pool empties.
- *Why this option:* the game's health is a whole number, so the cap leaves no fraction there. Here the fraction comes from s&box's float health and the cap of `MaxHealth - Health` (or from an enemy's fractional health). Healing the fraction reaches full health where the game would. Dropping it would leave the player a fraction short.
- *Assumption:* the last tick plays one more `snd_healthpulse` for that fraction.
- *Not verified:* no run.

**5. Two grabbers on one body (Doom3Weapon.Grabber.cs).**
- *Change:* `HostGrab` refuses a body that another Doom3Weapon has as its `GrabbedObject`, or whose contents are still changed by another weapon (`heldContents`: let go this frame and not yet restored on the host).
- *Basis:* inferred from StartDrag setting the held object's contents to none, so no other grabber trace can find it. Two grabbers on one object were not tried in dhewm3.
- *Behaviour on refusal:* a refused client acts as holding until its own timers end it (3 s, or a release), as with any other host refusal. Its release then reaches a host with nothing to let go.

**6. GUI clicks at the clicker's cursor (Doom3GuiFocus.cs, Doom3Gui.cs).**
- *Change:* the Button event now carries `focused.LocalCursor`. On the host, `OnHost` runs a Cursor event at that position first (on the host's GUI and broadcast to clients), then the button. `Remember` therefore records the clicker's position, and history replay and late joiners get it, since replay already moves the cursor before a Button.
- `HostReceive` refuses client events with non-finite x/y and clamps client x/y to the GUI's 640×480. A huge finite value such as 1e30 would also have stuck, because the move to the corner (−2000) doesn't bring it back.
- *Not verified:* no multiplayer run. Every click now also sends a Cursor event to everyone (one extra RPC per press or release).

**7. Model swap and live materials (Doom3ShaderParms.cs).**
- *Change:* `Draw`'s early return now also requires `SameModels()`: every renderer in `live` still has the model it was drawn into. A renderer with no model now gets an empty entry, so a model given to it later is noticed. On a model change, the old live materials are released by index with the new model in place, which clears the stale per-index overrides; the new model's are then made.
- *Engine check:* the ModelRenderer `Model` setter doesn't clear MaterialAccessor overrides (managed code read). What the native scene object does with them wasn't checked.
- *Paths checked:* Doom3Light's ShowBroken paths all call `ModelParms(...).Apply()` afterwards: Read, OnStart through `brokenBeforeStart`/`readBeforeStart`, and Break.
- *Doom3ModelParms:* not the same pattern. Every `renderer.Model =` site (weapon view and world models, fx models, sprites, projectiles) makes a new renderer and Binds after, so no renderer is reused.
- *Not verified:* no client or late-joiner run with a broken light.

**8. Powers belong to the player (Doom3Powers.cs, Doom3Weapon.Powerups.cs, Doom3ScriptSystem.cs, Doom3Weapon.Pda.cs).**
- *Change:* the host keeps power end times per holder GameObject in `Doom3Powers.owned`, along with the artifact that started helltime's sounds. `Doom3Weapon.GivePowerup` calls `Doom3Powers.Give`. `Doom3Powers.UpdateHost` runs from Doom3ScriptSystem's TickWeapons, where `PowerupGivers` used to be, and does three things:
  - ends powers on time, playing helltime's stop sound through the artifact that started it if that artifact still exists;
  - ends them all when the holder object is gone (Sandbox's `Player.Kill` destroys the player GameObject, so death ends powers);
  - sets every known artifact's synced `PowerupsOn` to its current holder's mask, so a dropped artifact gets 0.
- Artifacts carried by the holder are added to the host's `artifacts` set when a power is given, and each frame while a power is on. `PowerupsOn` stays the synced carrier, so clients and late joiners read it as before.
- *Removed:* `powerupEnds`, `SetPowerups`, `UpdatePowerups`, `PowerupGivers`. `IsArtifact` is now internal.
- *Gaps:*
  - Whether the game clears powers on death wasn't checked; here they end because the player object is destroyed.
  - A player who drops their only artifact mid-power keeps the power on the host's timer, but no artifact carries the mask, so `PowersOf` and the local effects (berserk speed, screen) read it as off until they carry one again. Moving the mask to a synced per-player component would fix that.
  - Two different artifacts giving helltime while it's on still start a second loop, as before.
- *Not verified:* no run, including no drop mid-power.

**Regression risks on changed paths:**
- Trigger sets now ignore per-collider events, so a trigger whose listener sits on a descendant still works: object events go to self and descendants, as the collider events did.
- Live materials that read globals are now made dynamic, with a writable texture instead of static usage.
- Powers expire from a different place: the same TickWeapons spot, now one call per frame.
- GUI clicks now move the shared cursor.

**Checked in s&box (2026-12-18, an Opus agent; the main session read its report and logs, `group1-checks\` in that session's scratchpad).** The package's dll was built with Steam's `ProjectBuild.exe` and swapped in (assets unchanged). Host: sbox-dev on mounttestingmap's `scenes/main.scene`, engine 26.12.18, hidden desktop.
- **1. Triggers: pass.** d3dm1's `teleport_trigger` logged frame by frame against the capsule and feet box, with the old per-collider rule simulated in the same run: the player stays in while either collider overlaps and leaves when neither does; the old rule dropped them 4 times with one still in. Real jumps under a trigger 45 above the floor and one whose top is 30 above it: the old rule dropped the player at h 11.4 and 4.8, the new set held until both colliders were out. Not run: real stairs, a door trigger, a trigger's targets.
- **2. Live materials follow globals: pass.** `light_2912` on d3dm1 made live (`striplight3_cave_group3@live2`, watching globals); global2 set to 0, 1, 0.25 by `SetGlobalParm`: texel 129 of its values read 0, 255, 64, nothing else changed, no new material; pictures dark, lit, dim. Not run: the map's own script ramping them, a client. Seen, not looked into: on d3dm1 loaded this way the globals stay 0 after load, so its `main()` may not run (the log's function count is base's).
- **3. Broken light on clients: pass for stale overrides.** `light_4720` on mars_city1, broken on the host (`breakOnTrigger` set by reflection; lights take no damage in the mount): host, a connected client and a late joiner draw the broken model with its own `bulb02_static`, the intact model's `swinglighttex2@live11` gone from index 0; pictures within 0.2/255. Not exercised: a broken model whose materials read parms (live materials made for the new model); not shown that the old code failed here.
- **4. Two players on one GUI: pass.** mars_city1's cabinet keypad (`1918/gui 1`), host plus client: the client held still on button 1 while the host swept to button 7; the client's press (through the focus code's own `Send(Button, LocalCursor)`; real keys don't reach the hidden desktop) gave `num1=1` on both and history recorded it at the client's (214, 261.3). NaN, +inf and a NaN-cursor press refused; (1e30, −1e30) clamped to (640, 0); the client's next click worked; a late joiner's state and cursor matched the host's. Not run: two clients pressing at once.
- **5. Dropped artifact: pass on the host and in the synced values.** Client given the passive, active2 and active3 artifacts on mars_city1; `GivePowerup("berserk", 8)` on active2 by reflection, then dropped: the dropped one's mask 0 within 0.29 s, the carried two on until 7.9 s and 0 by 8.17 s, staying 0; the client's synced masks the same. `kill` 0.2 s into a 30 s berserk emptied the record; the respawned player had none. Not run: firing through the artifact's script, helltime, a late joiner mid-power.
- **Found (older than this change):** on a client, `Doom3Powers.PowersOf` for its own player stayed 0 while the host read 1: a client adds an artifact to `Doom3Powers.artifacts` only in `Doom3Weapon.OnEnabled` (`Doom3Weapon.Script.cs` ~194), so carried artifacts never drawn there don't count. In play (inferred): a client who drops the artifact they fired loses its local berserk effects while the host keeps the power. **Fixed (2026-12-18, main session, not run in s&box):** `PowerupsOn` has a `[Change]` callback that adds the artifact to the set on every machine when its mask turns on (sbox-public `ChangeCallback.OnPropertySet` calls it whether or not the object is enabled, but not while it loads, so a late joiner misses masks already on: only other players' artifacts, which nothing on a client reads). Build 0 errors / 89 warnings. **Checked in s&box (2026-12-18, an Opus agent; logs `group1-checks\c6_*`): pass.** Host + client on mars_city1, the client given the passive, active2 and active3. (B) Client holding the physgun, power given on the host by `GivePowerup("berserk", 8)`: all three artifacts joined the client's set when the mask came on, and PowersOf 1, walk/run 275/475 → 467.5/807.5 and the screen effect for 7.86 s (host 7.92 s), then 0 with speeds restored. Before a62d16b2 this case read 0 throughout. (A/A2) Fired through active2's own script (`attackPressed` set by reflection; 15 s of berserk, 1000 ammo), then dropped on the client: the client kept berserk for the whole 15 s, in step with the host. In A/A2 Sandbox took out active3 after the drop, so those readings alone don't separate the fix from `OnEnabled`. Not run: a late joiner mid-power, helltime and invulnerability, dropping the only artifact carried (the known gap above).
- Still small: `IdTech4Mount.liveGlobalMaterials` is pruned only when globals change.

### Play-test fixes, round 2 (2026-12-18; committed)

Scratch `playtest2\`. The open items of round 1. Every game fact says where it came from: dhewm3 (a tool run, `playtest2\dh\*`), data (the games' `.pk4` defs, scripts, guis, materials), the disassembly (base `pdafix\gamex86_all.txt`, d3xp `p2close3\r4\d3xp_all.txt`), or inferred. s&box was updated this morning (Sandbox.Engine.dll 10:58); every s&box run here is on that engine.

#### 1. The host's own in-hand explosions, on the final code
- **Packaged MP** (mounttestingmap `scenes/main.scene`, HEAD packaged as `pkg0.log`; the host acting, a client and a late joiner watching; `fxwatch_{host,client,late}.cs`, `fx_{gin,bfgo}_*_final2.txt`, `shots\fx_*_final2_*.png`):
  - Grenade overcooked by the host: client and late joiner each see the system from age 0.017 with 21 particles, 17-18 to age ~1.5 s, then none. The host's shot 0.16 s in shows the red-orange flash and black cloud around its own (dead) body.
  - BFG overcharged by the host: the client and late joiner from age 0 (3 particles), 16 at 0.57 s; the host 18 at 0.62 s, 25 at 0.95 s. The host's and client's shots show the fireball.
  - The host's first sample is its spawn frame (age -0.017, no particles), as the scripts set TIMEOFFSET to `-sys.getTime()` a frame ahead. The host's samples between 0 and ~2.3 s were lost to the shots' renders (the editor is slow there); the shots stand for them.
- **Trap (test tooling):** fxwatch read its label from a shared `who.txt`; machines started a second apart read the same label and wrote one file. The per-machine copies `fxwatch_<who>.cs` fix it.

#### 2. Crosshair: when it hides, and the grabber's spinner
- **Game (disassembly, base gamex86 `idPlayer::DrawHUD` 0x10078FA0 and its caller):**
  - DrawHUD returns before the HUD and the cursor:
    - with no valid weapon;
    - during an influence (`+1838h`; its callers at 0x10098F0F push "influenceLevel");
    - with a private camera (`+184Ch`, set at 0x100756F0; callers near "visualView"/"snd_teleport_enter"; inferred);
    - with a game camera (`gameLocal.GetCamera`, 0x10036360 reads `[ecx+2518E4h]`, gameLocal at 0x101EDBA0);
    - with no hud GUI;
    - with `g_showHud` 0 (cvar object 0x101E6E08; the integer at its +24h).
  - The cursor alone is skipped while a world GUI has the focus (`+1C54h`) or when the weapon's ShowCrosshair (0x100A1620) refuses. ShowCrosshair compares the weapon's state name with "4", "5" and "3", so it always agrees (inferred, as round 1).
  - There's no zoom test anywhere in DrawHUD.
  - The view render that calls it (0x100884B8) skips the whole HUD block (jump to 0x10088759, no DrawHUD):
    - in third person (`pm_thirdPerson`, `[101E6D30h]`, object 0x101E6D04);
    - with `g_skipViewEffects` (`[101E7008h]`, object 0x101E6FDC);
    - with the player's byte `+1493h` set (set at 0x100869D3; meaning not found).
- **Mount:** of those, only the PDA and the GUI focus exist here.
  - There's no influence, private camera, `setCamera` cinematic or `g_showHud`. `Doom3CameraTrack` is a developer performance camera, not the game's.
  - **Third person:** the game draws no crosshair there. The mount draws the GUI at Sandbox's aim point, as Sandbox's own crosshairs do. **User decision**, recommended: keep it (an s&box feature).
- **Exercised (editor host, Mars City 1; `xhpda.cs`, `xhpda2.cs`, `xhtest.cs`; `IsShown` read each frame):**
  - Pistol out: shown.
  - Switch to the PDA: shown until the PDA opens (1.06 s), then hidden. Closing it with the pistol back: shown.
  - Looking at review2's m17 GUI (`1166/gui 1`, focused): hidden. Looking away (focus none): shown.
  - Not exercised on a client. The crosshair is local only.
- **Grabber spinner (the user's question). Game data:** d3xp `guis/cursor.gui` `grabberCursor`: rect 32×32, `guis/assets/common/dataspin`, visible `gui::grabbercursor`, `rotate time*0.5`, matcolor 0.7 1 0.8 1.
- **Game (dhewm3 -game d3xp, test room; `dh\spin_out` at 960×540, `dh\spin43_out` at 720×540; a carton box 150 ahead, HUD on):**
  - Aiming at nothing: the crosshair.
  - Aiming at the box without firing: the spinner, no crosshair (0.1 s apart: 2.6, 2.7, 2.8 s).
  - Pulling (3.1, 3.2 s) and holding (4.0, 4.1 s): the spinner.
  - 0.1 s and 0.4 s after the release (a throw): the crosshair.
  - Aiming at nothing again: the crosshair.
  - Spin: about 50° per 0.1 s, anticlockwise (the gap goes / → | → \), so 0.5° per ms, as `time*0.5` with time in ms.
  - Release frame by frame (`dh\spinrel_out`, shots every 2 tics, attack 3.0-5.0 s): the spinner through tic 296, the crosshair from tic 300 (the release). The thrown box stays under the crosshair to tic 308 and the spinner doesn't come back.
  - Size, read off 8× crops (±2 px, not a tool measure; the colour threshold catches only the bright half on the brown box):
    - at 720×540 (4:3): about 24-25 px round;
    - at 960×540 (16:9): about 33 px wide by 25 high, while the crosshair stays 15×15.
    - So dhewm3 stretches the rotated window across at 16:9 (inferred: its widescreen correction skips rotated windows; Doom3.exe at 16:9 stretches every GUI).
- **Game (disassembly, d3xp `idGrabber::Update` 0x1004D1D0):** its first test reads the time kept at +0x3B4, adds the float at 0x101CD49C (1000.0, read from the d3xp gamex86.dll), and returns 3 (nothing grabbable, no grab) while the game time is under that.
  - StopDrag sets +0x3B4 to the time (0x1004C3D6), so after any let-go (throw, drop, time up) there's a second of state 3.
  - Update's path at 0x1004DD04 (its first argument set; the grabber turned off, inferred) moves it a second back when its second argument is set, so no wait follows that.
- **Mount before:** no such wait. After the throw the state went 3 for one frame, then 1 (spinner) for 0.13 s while the thrown box was in the beam, then 0 (`spinstate.cs`). It could also grab again at once.
- **Fix (`Doom3Weapon.Grabber.cs`):** `GrabCooldownMs` 1000. Each let-go keeps the time; UpdateGrabber answers 3 and takes nothing until a second has passed. `Grabber(false)` clears it.
- **Verified:**
  - Editor host: `spinstate.cs`, state per frame. Attack 3.0-5.0: 1 (aimed) → 2 (held) → 3 from the release for 1.000 s → 0.
  - Packaged client (`pkg2.log`, `spinstate_client.cs`, the box the host's): the same, 3 for 1.000 s.
- **Mount (editor, sandbox scene, `spin.sh`, `spinrate.cs`, UI screenshots 1280×720 in `shots\mt_*.png`, before the cooldown fix):**
  - Grabber state 1 (aimed) and 2 (held) give the spinner without the crosshair; otherwise the crosshair. Taken: nothing, aim ×3, hold, after release, nothing. The frames named `mt_pull_*` are holds: the screenshots are 1.1 s apart, and no pull frame was caught.
  - The spinner is about 25 px round in 540-high terms (same 8× crops), as dhewm3 at 4:3. Its colour is pale green, as dhewm3's.
  - The window's rotate tracks 0.5 × the GUI clock (176903.7 at 353819 ms).
  - Direction is anticlockwise, from the panel transform as checked in round 2d against `cpu_two.gui`. Not re-checked on screen here.
  - Side by side: `shots\spinner_side_by_side.png` (dhewm3 16:9, mount, dhewm3 4:3, ...) and `shots\dh_release.png` (dhewm3's release, tic by tic).
- The 16:9 stretch is dhewm3's own behaviour and isn't copied. **User decision**, recommended: keep the round spinner.

#### 3. The client NullReferenceException in `Doom3Weapon.Reserve`
- **Cause (reproduced on a packaged client, `deadtrace.cs`):** the weapon trace's `AfterFrame` sampled `inventory.ActiveItem` without checking it was still valid. On a client that item can be a weapon whose GameObject is already gone: a client trace's start has the host take the weapons carried away (`Prepare`), and the destroy arrives before the host's change of active item. `Sample` → `AmmoCount` → `Reserve` then threw (its `Inventory` read on a destroyed component), each weapon frame until the active item changed. The stack is the same as round 1's (`Reserve` ← `Sample` ← `AfterFrame` ← `TickWeapons`; round 1's line 203 is the same `if` statement, line 205 now).
  - Destroying the client's active pistol during a trace gave that stack five times and then "repeated", and `ActiveItem` still pointed at the destroyed weapon 1.5 s later (the client had destroyed it itself, so the host never changed it).
  - The first stack that round 1 listed "through AmmoCount" is the same path with `Sample` inlined (inferred).
  - Not round 1's code: `AfterFrame` is unchanged since before 5d1fdd86 (HEAD~2).
  - Only the trace (a test tool) reads a weapon without checking it. Sandbox's HUD (`Vitals.razor`) checks `weapon.IsValid()` before `Ammo1`; the mount's script frames check `IsValid` (`TickWeapon`).
- **Fix:** `Doom3WeaponTrace.AfterFrame` samples only a valid active weapon.
- **Not reproduced by a plain run:** three soul-cube runs on a fresh client, then cycle → RoE → soul cube in one session, logged no exception (timing).
- **Verified (packaged client, `pkg1.log`):** `deadtrace.cs` destroyed the active pistol during a trace. The active item stayed the destroyed one, and the trace ran to its end with no exception in the client's `sbox.log`. Before the fix the same run threw five times.

#### 4. ASE texture paths with a game folder more than once
- **Game (dhewm3, test room, light dumps; `dh\ase2_out`, `dh\ase2base_out`, `dh\alarm_out`, round 1's `playtest1\dh\ase_out`, `grab_out`):** 12 models carry all 27 such paths (`erebus_arcright`, `erebus_pipes1d` and `erebus_deb1` only repeat the bitmaps of `arcleft`, `pipes1a` and `deb2`; the grabber's world model is the one with `d3xp\d3xp`). Each model was spawned as a func_static and the materials of its lit surfaces read from the light dump. The four base models were run in the base game too, with the same result.
- **Checked offline (`tools\aserule.py`, a Python copy of `Ase.ToMaterial`'s old and new rules over all 313 ASE bitmap paths of both games):**
  - The new rule changes one path from the old: the grabber's, `d3xp/models/...` (no such material) → `models/weapons/grabber/grabber_world` (a material).
  - All 12 models' names under the new rule match dhewm3's, but one: `firealarm.ASE`'s `firealarm2`. Its decl (base `materials/mapobjects.mtr`) is `translucent` with one additive stage, so no light lists it (unlit). It can't be seen in a light dump; it's the same path pattern as `firealarm`, which matches.
  - 4 paths resolve to nothing under either rule: 3 `C:\Documents and Settings\...\Newguy\t*.jpg` (d3xp `models/materialeditor/*`) and `steve_temp/tempsoylent`. They were unchanged by the rule.
  - No bitmap path holds `d3xp/d3xp/` or `base/base/` but the grabber's, so no `d3xp/...`-named RoE material (bloodstone decals) can be eaten.
- **No change needed.**

#### 5. Parm-reading particles; deform sprite particles drew nothing
- **Which are drawn in play (data: `tools\prtusers.py` and a search of the defs, scripts, fx and maps in `alltext\`):**
  - `bigexplosion`: the BFG overcharge (item 1) and the vulgar's detonate.
  - `grabber_upper`: the grabber's `weapon_particle1 barrel_upper`, at joint `particle_upper`.
  - Maps only, not compared: `delta2b_analyzer_` (delta2b, deltax func_emitter), `reactor_beam1` (phobos3 func_static), `soulharvest_blood` (fx/soulharvest via d3xp-env.def).
  - Monster only, not compared: `berzerker_enrage2`.
  - Cinematic only: `grabber_fx` (cinematic_gravgun).
  - No user in any def, script, fx or map: `hugeexplosion`, `tankexplosion`, `lightningball`, `bfgtrail`, `helltime_teleport2/3` (`helltime_fireball.fx` has no user).
  - Round 1's "bfgtrail for a normal BFG shot" was wrong: weapon_bfg.def's `smoke_fly` is "".
- **grabber_upper's clock. Game (dhewm3 -game d3xp, `dh\grabp_out`):**
  - The system is an idFuncEmitter-like model on the view weapon. Its parms are `1 1 1 1 -2.516 0 …` after an attack at 2.516 s: parm 4 is minus the start time, parm 5 is 0. The stage ages count from 0 at the attack.
  - Materials (data, d3xp `materials/grabber.mtr`): grabber1 has `rotate parm5*time` and `rgb bathroom2table[time*3]*.4`; grabber2 has `rotate parm5`.
- **Mount before:** TimeOffset 0 (the cycles ran on the scene clock from the scene's start).
- **Fix (`Doom3Weapon.WeaponFx.cs`):** a weapon's model particle gets TimeOffset = minus its start time, on the clock it's drawn by (`Doom3ParticleSystem.SmokeNow`, the scene's).
  - Verified in the editor (`grabp2.cs`): 0.076 s old 0.11 s after the attack began (2.5 s); 40/40 particles from ~1 s.
- **Pose vs dhewm3 (tic 210, eye 0 0 68.25, pitch 19):**
  - dhewm3's system in the eye's frame is (18.32 fwd, -4.57 left, -3.21 up); the mount's is (18.32, -4.04, -2.93). The axes agree to 0.02.
  - The joint itself matches the md5anim (`tools\md5joint.py`, idleopen frame 13: 19.32 -3.51 -3.26 from the view model's root).
  - The 0.5 left / 0.3 up difference is the mount's view-model placement: root at (-1, -0.89, 0), scaled 1, 0.894, 0.894. It's the whole gun, not this fix. Not looked into.
- **New defect found and fixed: deform sprite particle materials drew nothing.**
  - `grabber_upper` with its fix still changed 6 pixels when turned off (`grabvis.cs`), with the view model hidden too.
  - Cause: stages whose material isn't a native sprite are drawn as quads with the stage's surface material. A `deform sprite` material sets the shader's `g_flDeform` 1, and the shader rebuilds each sprite from what the vertices carry where the normal and tangent are (`Formats.Deform.Sprites`, from Doom3.exe 0x4C2460). The quads carried the camera's normal and tangent (tangent w 1). The shader read every vertex as corner 1: the quad moved by one offset, and all four corners took corner 1's texture coordinate (0, 0). It drew one texel of the picture: next to nothing.
  - The game turns every four vertices of a deform-sprite surface into a sprite (0x4C2460), particle quads included (inferred from it being per draw surface; dhewm3 draws grabber_upper, `dh\grabp_out\g35_particles.png`).
  - 53 stages of the games' particles use such materials (`tools\prtdeform.py`, `prtdeform.txt`):
    - 44 view, 8 aimed (bubbles, spawnring, spawnexplosion), 1 x (grabber_fx_flash);
    - among them the imp's, hellknight's, caco's and other fireballs, the monster spawn-ins, soul cube damage, lostsoul_pop, berzerk_hands and grabber_upper.
  - **Fix (`Doom3ParticleDraw.cs`):** a quad mesh whose material is deform sprite gives each quad's vertices the sprite data as a model's (way to the middle and corner 1-4 in the tangent; middle minus first corner in the normal) and the game's triangles (0,1,2), (0,2,3).
  - For a view-oriented particle the sprite is the same square (radius = |middle-first|·0.707 = the half size). Aimed ones become view-facing squares, as the game's deform makes them (inferred).
  - **Verified:**
    - Editor host: `grabvis.cs` now changes 491 pixels; the particles show below the upper barrel, where dhewm3 draws them.
    - Packaged client (`grabvis_client.cs`, `pkg2.log`): 692 pixels, the same place (`shots\crop_gvc_on.png`).
    - Size: blobs 5-12 px across (`tools\blobs.py`). That fits size 0.2 at 18 units (about 14 px): the normal reaches the shader unscaled.
  - **Not verified:**
    - Brightness against dhewm3 (its frame has the beam over them).
    - Any other of the 53 stages in play: monsters and map emitters aren't reachable on the test maps here.
    - Aimed stages becoming squares is inferred, not compared. For these stages the difference is small: spawnexplosion's aimed quad is 3.15 × 4, its sprite about 3.6 square.
    - A machine watching another player's grabber.

#### 6. Repeat gives: the 1-soul give, late joiner, a map's soul cube
- **Packaged MP** (`give2.cs`, `give3.cs`, `give2l.cs`, `ammoall.cs`; inventories reset first through the trace's start):
  - Host: soul cube ×7: souls 0 (the weapon) → 1 → 2 → 3 → 4 → 5 → 5 (capped). Shotgun ×2: 0 → 4 shells. Artifact ×2: 0 → 1000.
  - Client: the same souls sequence; artifact ×5: 0 → 1000 → 2000 → 3000 → 3000.
  - Late joiner: on joining, it saw the host's and the client's weapons and ammo as the host did. Its own soul cube ×7 gave the same sequence, and the host and the client saw its 5 souls.
- **Game (dhewm3 doom3-player-state, test room, `dh\soulmap_out`):** a `weapon_soulcube` spawned on the player while one is carried isn't picked up (no `pickup` record; the first one was). The souls don't change.
- **Mount (host, `mapcube.cs`):** a soul cube in the world with a map entity number, taken through Sandbox's `PickupWorldItem` while one is carried: souls 2 → 2, the item stays in the world, as in the game. The same without a map number (dropped or spawned): 2 → 3, the item is taken (the mount's repeat-give rule).
- No change.

#### 7. Hit flash, talk and item cursors
- Not done (time). The hit flash (`hitTime`, idPlayer 0x10077160 → cursor.gui's `hitOn` for 200 ms) and talkcursor/itemcursor are still open; see round 1.

#### Regression (today's engine)
- **Build:** `dotnet build IdTech4/Code/idtech4.csproj` 0 errors, 89 warnings. The first build gave 145 CS1069 errors (Texture, Material, Resource forwarded to Sandbox.Graphics). Cause: the generated csproj predated this morning's engine update. Starting the editor rewrote it (11:37), and the errors went. Not confirmed on HEAD with the old csproj (that build's count wasn't read), but none of the errors were in changed files.
- **Packages:** `pkg1.log` (before the grabber wait) and `pkg2.log` (the final working tree). A separate step before each showed no sbox.exe, sboxbuild.exe or sbox-dev.exe running.
- **Weapon cycle (act cycle, roe, soul; `review2\cyc.py` summaries vs round 1's):**
  - Editor host on the final code: all three the same.
  - Packaged host (`pkg1`): all three the same.
  - Packaged client (`pkg1`): roe and soul the same.
    - The cycle run straight after `deadtrace.cs` (which leaves the active item a destroyed weapon) differed: the handgrenade raised and lowered without the throw, and the chaingun raised again.
    - A rerun was the same as round 1.
  - Packaged client (`pkg2`), fresh, cycle twice:
    - The first run differed in order only: it began with the shotgun, and the fists came after (same states per weapon).
    - The second was the same as round 1.
    - Both look like the state the client starts the trace in (a destroyed active item, an empty first inventory). Not looked into.
  - No NullReferenceException in the client's log through the runs.
- **PDA:** the 29 scroll cases (`pdafix\shots_scroll.txt` through the `2d3\pdah` harness built to `mhar_bin`) are identical to round 1's (`playtest1\pda_scroll`).
- **Shots vs HEAD~2 (5d1fdd86, a scratch worktree editor, removed afterwards), 8 idle weapon shots each (`tools\imgdiff.py`):**
  - Covered: the sandbox scene, flatgrass (both in the editor, not packaged) and Mars City 1.
  - The sandbox and Mars City 1 shots were retaken on the final code. The flatgrass ones were taken before the particle and grabber edits, which don't touch idle weapons (inferred).
  - Mean differences 0.00-1.46 of 255 after the retake (0.04-2.04 before). Every changed pixel is inside the view weapon's box: idle sway phase (e.g. `sbs_mc1_plasma_b.png`). The world is identical.
  - HEAD~2 → HEAD changed nothing in these idle shots, so this also stands for "vs HEAD" (inferred).
  - The HEAD~2 editor needed `Directory.Mount("doom3")` (`mnt.cs`) before Mars City 1 would load.

#### Rule slips and housekeeping
- Twice `python -I -` (reading stdin): once with an empty heredoc (the REPL waited; the task was stopped), once as a stray `python -I - </dev/null` before `pkcat.py` (that step hung 120 s and was stopped). Neither wrote anything, and no python process was left.
- sed was used on scratch files only, never on repo files.
- No user process touched. Closed by PID: my editors (37040, 32224, 23388, 34424), the HEAD~2 editor 42224, packaged hosts 46496, 17368 and 33960, and clients 33112, 35028, 2916 and 38008. The scratch worktree `playtest2\headwt` was removed.
- dhewm3 configs checked after every run; never changed.

#### User decisions (2026-12-18)
- The grabber spinner stays round (dhewm3 stretches it at 16:9).
- The Doom 3 crosshair follows Sandbox: shown in third person as Sandbox shows its own, hidden whenever Sandbox hides its own (crosshair setting off, photo mode, driving, a camera view) through Sandbox's Hud.IsVisible(HudElement.Crosshair), found through the type library (Doom3Weapon.GameShowsCrosshair). Built, not run.

### Play-test fixes, round 1 (2026-12-14; committed, not finished)

Scratch `playtest1\`. Seven defects from the user's play-test. Every game fact says where it came from: dhewm3 (a tool run, `playtest1\dh\*`), data (the games' `.pk4` defs, scripts, guis, materials), the disassembly (base `pdafix\gamex86_all.txt`, d3xp `p2close3\r4\d3xp_all.txt`), or inferred. Build 0 errors, 89 warnings, as before.

#### Status when stopped for the night (2026-12-14, 21:20)
- **1 BFG overcharge, 2 grenade in hand:** done.
  - Verified in packaged MP: a client acting, with the host watching, and a late joiner watching the BFG.
  - Verified in the editor host, but only before the idle-clock change.
  - Not run on the final code: the host as the actor; a late joiner for the grenade.
- **3 grabber tile:** done and verified in the editor.
- **4 fists tile:** done and verified in the editor. A user decision is open.
- **5 crosshair:** done.
  - Verified: editor host and packaged client, pistol, fists, soul cube, artifact, grabber spinner.
  - The hide branches haven't been executed: PDA open, GUI focus.
- **6 repeat give:** done and verified (editor host, packaged client). A user decision is open.
- **7 artifact light:** done and verified in the editor (before and after).
- Nothing is in progress or unstarted. The build is 0 errors, 89 warnings. No process of mine is running. The dhewm3 configs are unchanged.

#### Next steps (in order)
1. One editor session on `scenes/sandbox.scene` (`ed.sh`, `playh.cs` with `scene.txt` set to that scene):
   - fxwatch `act_gin` and `act_bfgo` with the host acting (delete `who.txt` and `actor.txt` first, `tag.txt` = final). Expect a non-zero frame at NEW, the age rising from about 0, and the fireball in the shot.
   - Retake `baseline.sh pt2 sb "224 -256 382"` and compare with `ph_sb` (`review2\cmp.py`). The `pt_sb` set predates `CountIdleFrames`.
2. Crosshair hide branches:
   - Open the PDA (`Doom3Pda.Toggle(weapon)`) and focus a GUI on Mars City 1 (review2's `realfocus.cs` way), each with a UI shot.
   - Check whether `DrawHud` still fires during a cinematic camera (`Doom3CameraTrack`). If it does, hide the crosshair there or list it.
   - The game's other hide conditions aren't done: influence, private camera, `g_showHud`, zoom.
3. The client NRE (`Doom3Weapon.Reserve` line 203):
   - The stacks came both through `AmmoCount` and through `Doom3WeaponTrace.Sample`. Find the weapon and tic in `out_soul_client.jsonl`, and read what can be null. Its cause isn't known yet; don't call it test-only.
4. `Ase.ToMaterial`: resolve all 27 multi-folder ASE paths offline under the old and new rules. Count how many change and how many still don't resolve. Check that no RoE material whose name starts with `d3xp/` gets eaten.
5. Look at the other parm-reading particles drawn: `bfgtrail` (any BFG shot), `grabber_upper`, `tankexplosion`, `vp2` users.
6. A late joiner for item 6 and for the grenade (packaged MP, `host.sh` / `client.sh`). Check for a user `sbox.exe` before packaging.
7. Flatgrass on mounttestingmap against HEAD would need HEAD packaged on today's engine. The sandbox scene stood in for it this round.

#### 1, 2. No explosion when the BFG overcharges or a grenade goes off in the hand
- **Game (data):**
  - `weapon_handgrenade.script` ExplodeInHand and `weapon_bfg.script` OverCharge `sys.spawn` `env_grenade_explodeinhand` / `env_bfg_overcharge`.
  - These are idAnimatedEntity with a `.prt` model only (`grenadeExplosion.prt`, `bigexplosion.prt`). The scripts set their TIMEOFFSET to `-sys.getTime()` and delayRemove 2.
- **Game (dhewm3, `dh\bfgo_out`, `dh\gin_out`, particle trace, test room):**
  - The systems' shader parms are `1 1 1 1 -4.016 0 ...` at view time 4016 (BFG) and `-4.516` at 4516 (grenade).
  - `bigexplosion` draws an orange fireball (stages 0 and 1, `models/weapons/rocketlauncher/boomboom`) and black puffs (stage 2) (`o45.png`).
  - `grenadeexplosion` draws a red-orange flash, then a large black smoke cloud (`g45.png`, `g50.png`).
- **Cause 1, the game clock (mount, editor):**
  - On an s&box map `Doom3ScriptSystem.Update` returned early while it had nothing to run, so the frame count stood still.
  - On the host the explosion entity stood at frame 0, parm 4 -0.016, age -0.016 for its whole 2 s: no particle (fxwatch, `fx_*_host.txt` before).
  - On a client (packaged MP) the host's clock was taken as running on from the frame it last sent (`FollowHost`). The same explosion was 98 s old there and drew nothing either (`fx_gin_client_mp.txt`).
- **Cause 2, the particle materials' parms (mount, editor):**
  - `Doom3ParticleDraw`'s quads were drawn with `FindMaterial`'s material, which has the default parms folded in. Boomboom's `if ( time + parm4 ) * 1 < 1.0` became `time < 1`, with the scene's time. The fireball never drew, while the smoke did (`fx_bfgo_host_after_1.png`: a black puff only).
- **Done:**
  - `Doom3ScriptSystem.CountIdleFrames`: with nothing to run, the frames are still counted, and a client still follows the host. The game time goes on, as the game's always does.
  - `Doom3ParticleDraw`: a stage whose declared material (`FindDeclaredMaterial`) reads parms is drawn with a `LiveMaterial` of its own. It gets the system's parms 0-11 and a time offset that makes the material's time the system's clock (`Doom3Particles.ClockOffset`: the game clock for an entity, `Clock` or `FixedTimeMs` when set, else the scene's).
  - It is given again only when a parm changes or the offset drifts 0.02 s, and released with the draw.
- **Scope (data, `tools\prtmtr.py`):** 7 of the 146 particle stage materials of the two games read `parmN`, in 14 decl uses:
  - boomboom (bigexplosion, hugeexplosion, tankexplosion);
  - duffybolt, duffyboltfade, grabber1, grabber2 (by parm 5);
  - p_lightning6 (parms 0-2 and 4);
  - vp2 (parm 3).

  They now draw with their system's parms. Before, every one drew with the defaults.
- **Verified:**
  - Editor host: BFG overcharge age 0.117 s with 5 particles, a fireball like dhewm3's (`fx_bfgo_host_after3_1.png`). Grenade: a flash, then thick smoke (`fx_gin_host_after3_0.png`, against dhewm3's `g45`/`g50`).
  - HEAD on the same engine: nothing in either (`fx_*_host_head_*.png`).
  - Packaged MP (mounttestingmap, `scenes/main.scene`), a client overcooking a grenade: the client's system at age 0.050 with 22 particles (`fx_gin_client_mp2_0.png`); the host's at age 0 with 21.
  - Packaged MP, a client overcharging the BFG with a late joiner present: client, host and late joiner each draw the fireball (`fx_bfgo_{client,host,late}_mp3_*.png`), age 0 to 0.47 s.
- **Not verified:**
  - The other 13 parm-reading uses (hugeexplosion, tankexplosion, the duffy bolts, p_lightning6, vp2, the grabber's beam) haven't been looked at drawn.
  - Brightness against dhewm3 is the open P1 question, not looked at here.
  - The host's own in-hand explosion after the idle-clock change: only the host watching a client's was run.

#### 3. Grabber tile empty in the spawn menu
- **Cause (mount):**
  - The grabber's world model (ASE) names its bitmap `\\cortex\nerveworx\D3XP\d3xp\models\weapons\grabber\grabber_world.tga`.
  - `Ase.ToMaterial` took what follows the first `/d3xp/` it found, which gave `d3xp/models/...`, a material that isn't there. Every surface was dropped, so the model was empty (bounds 0) and so was its thumbnail.
  - Its HUD icon was fine. "GRABBER" is the game's own title.
- **Game (dhewm3, `dh\grab_out`, `dh\ase_out`, light/material dumps):**
  - grabber_world → `models/weapons/grabber/grabber_world`;
  - `Z:\D3XP\base\textures\caves\sbricks1` → `textures/caves/sbricks1`;
  - `W:\doom\base\models\mapobjects\base\chairs\chair3` → `models/mapobjects/base/chairs/chair3`.

  The rule is what follows the first game folder, with any game folders right after it stripped too.
- **Data (`tools\asebitmaps.py`):** 27 of the games' 313 ASE bitmap paths have a game folder more than once.
- **Verified (editor):** model bounds 49.9 × 9.6 × 18.3; the thumbnail shows the grabber (`thumb_after_d3xp_weapon_grabber.png`).
- **Trap:**
  - The engine keeps a mount prefab's thumbnail under `prefab/{preview}/{framing}` for good.
  - Sandbox's right-click "Re-render icon" (`ResourceLibrary.RebuildThumbnailAsync`) writes the entry it reads first. This was run once on this PC.
  - A user whose cache holds the empty image may need it once.

#### 4. Fists tile empty
- **Cause:**
  - Data: `def/weapon_fists.def` has `model_view` only, so the game has no fists item or world model.
  - Mount: the prefab had no PreviewModel, so the engine's thumbnail drew nothing.
- **Done (the mount's choice):** a weapon without a world model takes its view model's mesh as the PreviewModel (`WeaponPrefabLoader.IconModel`). The prefab itself still has no renderer.
- **Verified (editor):** two fists and forearms (`thumb_after_doom3_weapon_fists.png`).
- **User decision:** the alternative is the game's HUD icon for the tile.

#### 5. No crosshair for Doom 3 weapons
- **Sandbox (source):**
  - `BaseCombatWeapon.OnUpdate` → `DrawHud(Painter, Vector2)` → `DrawCrosshair`, empty in the base. Doom3Weapon drew nothing.
  - It isn't called when the camera excludes "ui"; in third person the point is the projected aim.
- **Game:**
  - Data: `guis/cursor.gui`, the HUD's crosshair GUI.
  - Disassembly (base):
    - spawn sets `combatcursor` "1" and the other cursors "0" (0x10085B92..BE3);
    - DrawHUD 0x10078FA0 hides it during influence (+1838h, inferred), with a private camera (+184Ch, inferred), a camera view, `hud`/`g_showHud` off, and a focused GUI entity (+1C54h, set by UpdateFocus 0x10071BEC);
    - ShowCrosshair 0x100A1620 is always true for the weapons' state strings (inferred).
  - Disassembly (d3xp): DrawHUD shows `grabbercursor` instead of `combatcursor` while the grabber's state is 1 or 2.
  - dhewm3 (`dh\xh_d3xp_out`): shown with the fists, the shotgun (during its raise too), the grabber idle and the artifact. The spinner shows over a box in the grabber's beam. 15 × 15 px at 960 × 540, at 4:3 scaled by height. `hud 0` removes it.
- **Done:** `Doom3Crosshair` (new, a GameObjectSystem at FinishUpdate):
  - The held Doom 3 weapon's `DrawHud` asks for it each frame.
  - It shows the weapon game's `cursor.gui` (talk, item and GUI cursors "0"; combat or grabber per `GrabberShowsCursor`) at Sandbox's crosshair point.
  - The 640 × 480 desktop is scaled by height (1080/480 on a 1080-high panel), so it matches dhewm3's size.
  - It is hidden in the editor, while a GUI has focus (`Doom3GuiFocus.Focused`), while the PDA is open, and when nothing asks that frame (a Sandbox weapon, no "ui" tag).
- **Verified:**
  - Editor host: pistol, fists, soul cube, artifact, the grabber idle, and the spinner over a box (`xh_*.png`; the artifact in `art_after.png`).
  - Packaged client: pistol (`xh_client_pistol_c.png`).
  - HEAD: nothing (`xh_before_pistol_c.png`).
- **Not done / not verified:** `hitTime` (the hit flash, sent from 0x10077160 after snd_hit_feedback); the talk and item cursors; third person; shots with a GUI focused or the PDA open.

#### 6. A repeat spawn-menu give adds no soul cube or artifact charge
- **Cause:**
  - Data: neither `weapon_soulcube.def` nor the four `weapon_bloodstone_*.def` has an `inv_<ammo>` key, so StartingAmmo is 0.
  - Mount: `OnAdding`'s repeat give added StartingAmmo only.
- **Game (data):**
  - Soul cube: ammo_souls, `ammoRequired` 5, `max_ammo_souls` 5 (`def/player.def`). The game has no soul cube charge item; a kill adds 1.
  - Artifact: ammo_bloodstone, `ammoRequired` 1000, max 3000 (d3xp `def/d3xp-player.def`). `ammo_bloodstone_normal` gives 1000 (d3xp `def/d3xp-ammo.def`).
- **Done (the mount's choice):**
  - `RepeatAmmo` = `ammoRequired` for a weapon whose def gives no ammo, and 0 once carried.
  - A spawn-menu duplicate gives it, within the type's max.
  - A map's item still gives only its def's ammo.
- **Verified:**
  - Editor host: souls 0 → 5 → 5 (capped); artifact 0 → 1000 → 2000 → 3000; the first give of each variant adds the weapon only. The shotgun's +4 is unchanged.
  - Packaged client through `GameManager.Spawn`: souls 0 → 5, artifact 0 → 1000.
- **Not verified:** a map-placed soul cube picked up while one is carried (read in the code only).
- **User decision (2026-12-14):** the soul cube gets 1 soul per repeat give, what a kill gives (changed after the tests above, which showed 5; the 1-soul give is built but not run). The fists icon stays drawn from the view model.

#### 7. The artifact weapon has a bright point light
- **Game:**
  - Data: `weapon_bloodstone_passive`'s `mtr_flashShader` is `lights/d3xp/lights/bloodstonelight`, which is `spectrum 666` (d3xp `materials/bloodstone.mtr`). It reveals the spectrum-666 decals (`d3xp/bloodstone/spectrumdecal`).
  - Data: the passive script turns the flashlight on at Raise's end and off at Lower. The active scripts never call it.
  - dhewm3 (`dh\art_out`, `-game d3xp`, test room, light dumps): with the passive artifact raised, and with active1, only the map's 2 lights.
- **Done:** `Doom3Weapon.LightFlash` makes no light for a flash material of a non-zero spectrum, as Doom3Fx already does for fx lights. All variants now match: no light.
- **Verified (editor):** `art_before.png` (HEAD's light, radius 692.8, colour 4.59, forced by reflection) against `art_after.png` (no light).
- **Not done:** the spectrum-666 decals the light would reveal (the mount has none).

#### Regression
- **Build:** `dotnet build IdTech4/Code/idtech4.csproj`: 0 errors, 89 warnings. Packaged twice (`pkg1.log`, `pkg2.log`), each after checking that no user s&box ran.
- **Weapon cycle** (fists, chainsaw, pistol, shotgun, machinegun, chaingun, hand grenade, plasma gun, rocket launcher, BFG, flashlight; RoE double-barrel, grabber, artifact; soul cube): identical state sequences, projectiles and clips to round 2's.
  - Editor host (before the idle-clock change).
  - Packaged MP host and client (after it).
- **PDA:** 29 scroll cases identical to round 2's (`2d3\pdah` → `playtest1\pda_scroll`).
- **Mars City 1** (-3632, -3416, 192), four weapons × two poses, against HEAD in a scratch worktree on today's engine (s&box updated 19:03): 0.09-0.76 of 255. Plasma gun 1.45/2.17: the gun's idle frame only; the room is the same (`sbs_plasma_b.png`).
- **Sandbox scene** (224, -256, 382), the same eight shots against HEAD: 0.02-0.64.
- **Flatgrass:** not retaken. HEAD wasn't packaged on today's engine.
- These map shots were taken before the idle-clock change. Mars City 1 always has runtimes, so the change doesn't touch it.

#### Seen, not fixed
- Packaged client: a `NullReferenceException` in `Doom3Weapon.Reserve` (line 203), once at the start of each client soul-cube trace run (21:06:13, 21:09:53).
  - One stack came through `AmmoCount`, the other through `Doom3WeaponTrace.Sample`.
  - Cause not found, not compared with HEAD.
  - The spawn-menu repeat gives on the client logged no error.

### Code review fixes, round 2 (2026-12-14; committed)
Scratch `review2\`. One defect left over from round 1 (G1), eight medium findings and part of the low list. Every game fact says where it came from: a dhewm3 tool run (`review2\probes\<name>`, `review2\g1dh`), the disassembly (base `pdafix\gamex86_all.txt`), or inferred. Build 0 errors, 89 warnings, as before.

#### G1: a client's grenade going off in its hand also dropped a live one (fixed)
- **Game (dhewm3 doom3-mp-run, `g1dh`, base, agenttest):**
  - A client cooked from tic 244 and died (-200) at tic 424. No other projectile was made. Its weapon went Fire → OwnerDied, with no Idle between.
  - The server's own player did the same at tic 721.
  - Single player is inferred from the listen server's own player; no separate SP run.
- **Cause (mount trace on a packaged client, `out_gin_client.jsonl` before the fix):** at tic 330 the explode-in-hand ran radiusDamage. The damage is the host's, so the client's script carried on in the same tic: ExplodeInHand → Idle → Fire, and with attack still held it made a new grenade. At tic 332 OwnerDied arrived and launched it (speed 0). The host saw a projectile_grenade go off 7.7 s in. Round 1's inference was right.
- **Fix:**
  - `IWeaponWorld.RadiusDamage` returns true when the damage is applied on another machine.
  - The client's `radiusDamage` native then waits for the host's answer (`WeaponScript.AwaitDamage`: the thread waits until idle on the weapon). The game applies the damage at once, so the next line already runs on a dead player.
  - The host answers with `RadiusDamageAnswered` (owner RPC) when the holder isn't dead. Death answers by itself through OwnerDied.
  - A 2 s timeout warns and lets the thread go, so a lost answer can't freeze the weapon.
- **Second defect, found testing the surviving holder:** the answer never came. A client with 5000 health resumed only after the 2 s timeout.
  - Cause: calling any RPC sets `Rpc.Caller` to the local connection without putting it back (`Rpc.PreCall`, sbox-public `engine/Sandbox.Engine/Scene/Networking/Rpc.cs`). The damage's own RPCs left it naming the host, so the `IsHost: false` check after the damage failed.
  - Fix: the caller is read before the damage. A damage def that isn't found is answered too.
  - The same late read was in `HostSpawn` (`spawnedFor` filed a client's spawn under the host, so its later origin, parm and remove events were dropped). It's fixed the same way.
- **Host's own player:** it never had the bug. Its damage is applied synchronously, and the death restarts the thread inside the native. That is the M5 path, now guarded (`out_ghin_host.jsonl`: OwnerDied at tic 330, no drop).
- **Verified, packaged MP (final package, 17:17):**
  - The client cooking until it dies: Fire → OwnerDied, and no second grenade on the host (`proj_gin_host4.log`).
  - The same in Mars City 1 with a late joiner watching: host and late joiner each saw only the explode-in-hand entity (`proj_ginmc_*.log`).
  - The client surviving (health 5000, `tough.cs`): explosion at tic 330, the script on at tic 332 (the round trip). The client took the damage (5000 → 3835). No timeout warning.
  - With attack still held, it then started a new grenade. That is what the script does for a holder that lives, inferred; not checked in dhewm3.
  - The host cooking (16:30 package): Fire → OwnerDied, and the client saw only the explode-in-hand entity (`proj_ghin_client2.log`).

#### M4: nested Execute had no depth limit (fixed)
- **Game:**
  - `void f() { thread f(); }` (dhewm3, `probes\m4thread`): it died with no error after 33,900 nested threads.
  - A deep call chain (`probes\m4depth`): main + 63 calls, then "call stack overflow". The disassembly matches: 0x10137D63 `cmp [esi+300h],40h`.
- **Fix:**
  - `CallDepthLimit` is 64 (it was 512), to match the game.
  - Nested runs (`thread` inline, Signal → Redirect, trigger/call chains) are counted. Past `NestingLimit` (128) the run fails as a script error ("threads nested too deep"), and the ones it nests in carry on. `RuntimeHelpers.EnsureSufficientExecutionStack` stands behind that limit.
  - s&box's API list doesn't let code name `InsufficientExecutionStackException`, so it's caught as `Exception`. Packaging found this.
  - Matching the game's crash isn't wanted: a stack overflow kills s&box and can't be caught.
- **Verified, harness:**
  - m4thread: one SCRIPT_WARNING, then main carries on. HEAD's harness crashed with StackOverflow.
  - m4depth: errors at 63+1, as the game does.

#### M5: host threads restarted while executing (fixed)
- **Path that does it:** the host's own grenade death. The radiusDamage native kills the holder, OwnerDied runs `SetState` on the same thread, and the stack was reset under the running Execute.
- **Fix:**
  - `ScriptThread.restarts` counts restarts.
  - Execute returns at once if the count changed across a CallEvent or an inline `thread`.
  - The in-loop redirect takes the new count.
- **Verified, harness (`hostthread` mode, `probes\m5.script`):** "other later x 1 (stack 2/64)". HEAD gave stack 3/64, corrupted.

#### M6: an override with a different signature (fixed)
- **Game (`probes\m6`, `m6ret`, `m6ptype`, compile mode):** dhewm3 compiles all three with no warning or error.
- **Game, run (`m6run6`):** each signature is its own method. A derived `act( float, float )` doesn't replace the base's `act( float )`: base ctl 3, derived ovr 4, base act 1, keep 77, base val 5, r 10.
- **Fix:** virtual tables are keyed by name plus parameter and return types (`ScriptProgram.MethodKey`), in DeclareMethod, Link, ThreadMethod and CallMethod.
- **Verified, harness:** m6run6 is identical to the game. HEAD gave "derived act 0 1" and keep 0, a corrupted stack.
- **Side finding (not changed):** in the game, method calls on an object type with no fields do nothing (m6ok/m6run). The mount runs them.

#### M8: O(n²) scheduler (fixed)
- **Fix:**
  - Time-ready threads go into a `PriorityQueue` keyed by (due, order) once at frame start. Threads scheduled during the frame for now join it.
  - Entity and Thread waiters are polled in list order before each pick (ProfileScope "ScriptRuntime.PollWaiters").
  - A stale queue entry (its order changed, done, host-driven, already run unless posted, not due) is skipped.
- **Verified, harness:** the 162 probe scripts are identical to HEAD (`vm_base` against `vm_new1`, `vm_new2`, `vm_new3`). The only differences are file paths in four lexer stack traces.

#### M15: light record not rewritten on re-enable (fixed, reading only)
- `Doom3LightRecord.OnEnabled` now calls `Rewrite()` when the record exists. Before, it only reset `written`, so the box stayed where it was until the light moved.
- **Not verified at run time:** that would need a GPU readback of the record texture.

#### M16: Doom3Light.Read before OnStart (fixed)
- Before `started`, Read stores only what it read: whether it broke, whether its record changed, that it read. OnStart then does ShowBroken, LoadMaterial + ApplyRecord, Show and the model parms, after the start_off handling.
- **Verified, packaged MP (Mars City 1):** the host changed 30 lights (20 colours, 10 off). The client and a late joiner dumped all 459 map lights (colour, level, engine light on/off): identical to the host (`lights_*.txt`). No exceptions in the joiner's log.
- **Not shown:** whether the joiner went through the before-OnStart branch for any of them.

#### M17: GUI events from clients (fixed; history cap not reached)
- **What a client sends (read in `Doom3GuiFocus`):** the cursor, focus on and off, and the button. The PDA sends nothing; its screen is its own.
- **Fix:**
  - `HostReceive` refuses anything else from a client: State, File, Trigger, Named, Activate.
  - Focus on and Cursor need the caller's own player within reach of the GUI rect: `Doom3GuiFocus.Range` + 64 slack, from the player's eye, as the host sees it.
  - Button also needs that player to have it focused.
  - Focus off is always taken. Refusals are warned once per caller and kind.
- **Verified, packaged MP (`m17c.cs`/`m17h.cs`, Mars City 1, `399/gui 1` and `1166/gui 1`):**
  - Refused: a spoofed State (gui_parm9), Named, Trigger; Focus from 2000 units away; Focus and Cursor from under a GUI 130 units overhead; Button without focus.
  - Accepted: Focus and Cursor from 40 units in front (focusedBy 1); Button down and up (history +2); Focus off (focusedBy 0).
- **History cap of 256 (not reached):** a late joiner can't diverge only if the host sends the GUI's whole state. That means each window's variables, bindings, transitions, timelines and the GUI's own state, which is a serializer for all of GuiInstance. Left for a later round. The shared cursor per GUI stays as designed.

#### M18: smokes kept after a scene reset (fixed, reading only)
- Entries whose holder is gone are collected during the update. `DropSmokes` disposes their draws and removes them from `smokes` and `smokesByName`.
- **Not verified at run time.**

#### M19: unchanged per-frame state sent every frame (fixed)
- **Reviewer's premise partly wrong:** Mars City 1's own script sets no parms per frame near the spawn. The host's idle ReceiveSync was 1534 calls / 62.9 KB in 30 s on HEAD and 1528 / 63.4 KB now. Measured instead with a synthetic loop (`m19.cs`): each frame for 10 s, one light's setColor, four setShaderParm on func_static_4456 and one GUI's gui_parm9.
- **Fix:**
  - Shader parms and light state are queued once per entity per message and written at send time. They are skipped if byte-equal to what clients were last sent (`Doom3EntitySync.QueueState`/`WriteState`).
  - Key changes are queued once per entity and key per message; a later value overwrites the earlier one (`QueueKey`). setGuiParm keeps `gui_` keys as entity keys, and that was ~60 changes a message.
  - `Doom3Gui.SetState` skips a value the GUI and history already have.
  - Script state values wait for the end of the fixed update, the latest of each name (`Doom3GuiFocus.SendStates`). Any other event of that GUI sends them first, so order is kept.
- **Measured, packaged MP, host's outbound RPCs, 10 s at ~3,200 host fps:**

| Case | RPC | HEAD | Now |
|---|---|---|---|
| Same values | ClientsApply | 31,896 calls, 2,392,200 B | 1 call, 75 B |
| Same values | ReceiveSync | 499 calls, 9,961,126 B | 501 calls, 20,552 B |
| Changing every frame | ClientsApply | 29,183 calls, 2,294,347 B | 498 calls, 39,166 B |
| Changing every frame | ReceiveSync | 499 calls, 9,890,275 B | 499 calls, 102,527 B |

- **Client's final values:** the same as the host's (light 0.32, parms 0.32, gui_parm9 32032, entity key 32032).

#### Low findings
- **Signal entries outlive their threads (not a bug):** dhewm3 `probes\sigstale`: 16 threads that ended still hold their slots, and the 17th gives "Exceeded maximum number of signals per object". The mount does the same.
- **strToFloat (fixed):**
  - dhewm3 `probes\strtof` reads the leading number, as atof does: "12abc" 12, "-3.5x" -3.5, "1e" 1, "3.25.5" 3.25, "1,5" 1, "5-" 5, "0x10" 16, "inf" inf, "abc" 0, "  -  4" 0, "" 0.
  - `ScriptRuntime.LeadingFloat` does that, and SpawnFloat/SpawnVector use it too (they had a looser copy).
  - Float to text prints infinity as "inf", as the game did. "-inf" is inferred.
  - All 17 cases are identical to the game.
- **`runtimes` changed during enumeration (fixed):** Update runs over a reused copy (`runtimesNow`).
- **Kill(name) misses a parent mid-`thread` (fixed):**
  - dhewm3 `probes\killparent`: a child that kills its parent by name, from inside the parent's thread statement, ends it, and the parent's next line never runs.
  - The runtime keeps a stack of running threads (`executingThreads`), and Kill(name) kills those too.
  - The harness matches the game.
- **Preprocessor (fixed, dhewm3 `probes\preif`):**
  - `#if` gives `*` and `/` precedence over `+` and `-` (prec 1, prec2 1).
  - A backslash at the end of a line continues it (cont 12).
  - A token after a `/* */` comment that spans lines starts a line, so `#` there is a directive (after 5). Before, the mount failed on `\`.
  - The harness matches all four lines.
- **-0 and +0 constants merged (not a bug):** dhewm3 `probes\zero`: -0 prints as 0, and dividing by either warns "Divide by zero" with the same result. Merging them changes nothing a script can see.
- **Threads of removed entities (match the game; KillThreadsOf removed):**
  - dhewm3 `probes\removed`: a removed entity's loop runs to its end, with its fields reading 0.
  - The mount keeps them running too. `KillThreadsOf` was never called and is gone.
  - `Remove()` now drops the script entity's handler, so the threads don't keep the destroyed component reachable.
  - The harness's remove now destructs, as Remove does, and matches the game.
- **Clocks (fixed):**
  - dhewm3 `probes\clock`: sys.getTime gave 33, 50, 66, 83, 100 ms on consecutive tics (rounded down). A 1 s mover's steps were 17, 16, 17, 17, 16 ms of its motion, the same clock.
  - `GameTime` rounded up (17, 34, 50). It now rounds down (`FrameMs`), as script time does, and so do `EventTime`, `NextFrameTime` and `Doom3Fx.CatchUp`. The script system's time comes from the frame count rather than being added up.
  - The doc comment says 16, 33, 50 (steps 16, 17, 17) with its source.
  - This moves movers and fx by 1 ms on two frames in three. The doom3-entity-trace `ms` column is the tool's own ceil(tic/60), not game time. Earlier mover checks against it weren't rerun.
- **Float ms coarse after ~4.7 h (not reached):** movers take float milliseconds throughout, and changing that touches every IDoom3Physics user.
- **Ammo pickups skip Sandbox's notice (fixed):**
  - Sandbox's `PlayerInventory.GiveAmmo` hides the base one with `new` to show its pickup notice (sbox-public `game/addons/sandbox/Code/Player/PlayerInventory.Pickups.cs`).
  - `Doom3Ammo.GiveAmmo` finds the game type's own `GiveAmmo(BaseAmmoResource, int)` through the TypeLibrary, once per type.
  - **Verified, packaged MP (`ammo.cs`):** for both players it picked PlayerInventory's own method, returned 7, and the pool went 0 → 7. The host's player got the notice "Bullets x7".
  - The client's player got none (`notices2.cs`, watched for 6 s). This was through Sandbox's own `PlayerInventory.GiveAmmo`, the call its AmmoPickup makes, so it isn't the mount's routing. Why Sandbox's owner RPC shows nothing there wasn't looked into.
- **Spawns outside a map numbered from 0 (fixed):** outside a single map, numbers start at 2^20, so a map loaded later doesn't number its own entities over them. Seen in MP: the explode-in-hand entity got 1048576 on mounttestingmap.
- **Grabber (fixed):**
  - The host checks a grab: the object is grabbable, within 512 + 64 of the holder's eye (512 is the most weapon_grabber.script asks for), and in line of sight.
  - On release the body's `MotionEnabled` goes back to what it was (off for a pickup riding its bind master).
  - **Not verified with an object:** the RoE cycle's grabber had nothing to grab.
- **Owner reserve prediction ignored pickups (fixed):**
  - The prediction ends when the host's pool goes up (a pickup) or reaches or passes the prediction, not only when it reaches the predicted value.
  - A drop that stops short is taken as an earlier spend of several in flight: the prediction stays, from that value.
  - **Not verified at run time.**
- **`spawnedFor` leak (fixed):** dead entries are swept when the table has doubled since the last sweep.
- **`exploded` and soul cube state for late joiners (fixed):**
  - `Doom3Projectile.Gone` (FromHost sync) is set when it goes off or the cube is back.
  - A joiner's copy makes nothing of its flight, and `SoulCubeOut` reads it.
  - **Not verified with a late joiner.**
- **`fuse 0` (fixed):**
  - Disassembly, idProjectile::Launch 0x1008F4FA..0x1008F56B: a fuse above 0 posts the detonation (detonate_on_fuse) or the fizzle. A fuse of 0 or less posts "<immediateremove>" at 0 ms (0x1008F512, event built at 0x101A5A04).
  - The mount already removed it at the first step but would explode it with detonate_on_fuse. Now it only removes it.
  - No game def has fuse 0 (base and d3xp defs).
- **Per-tick allocations (fixed):**
  - Doom3Activator's trigger list, Doom3TouchTrigger's `seen` set, and `touching.ToArray()` in triggers and doors are reused collections now.
  - `Doom3Light` Color/Parm/fade model colour read from a kept buffer (`ReadParmsAt`), apart from the draw buffer.
- **Doc comments (fixed):**
  - EntitySync SpawnTimeSet / SoundChanged / SendChanges.
  - TickWeapons' summary moved off PowerupGivers.
  - Door MoveTime: rounded to whole ms, not 16 ms frames.
  - **Mover activation (a behaviour change):** activating a hidden func_mover now shows it.
    - dhewm3 `probes\moveract`: a hidden func_mover triggered by sys.trigger was shown, while a hidden func_bobbing stayed hidden.
    - Disassembly 0x10061430 calls vfunc 0x4C, then 0x100612C0.
    - It's sent through the sync system, and for idMover only. Pendulums weren't checked.
    - Not run in the mount.
- **Dead code (removed):**
  - `ScriptOp.Nop` and `BoolToFloat`.
  - `BoolToString` shares `FloatToString`'s case.
  - `Operand.Mark`.
  - `KillThreadsOf`.
- **ScriptRecorder (fixed):** Lines and Json both keep the latest lines and drop the oldest tenth at the limit. Before, it used RemoveAt(0) per line, Json kept the first N and Lines the last N.
- **Not reached:**
  - EntitySync's per-tick transform reads.
  - Weapon key lookups and splits per frame.
  - FogLights/FrameCopy camera queries and the records texture upload.
  - GuiTextAtlas re-packing.
  - Native particle trimming.
  - Doom3Fx.OnDisabled.
  - Doom3Pda disposal.
  - Doom3Areas dead cameras.
  - MapLoader AddRecord texture.
  - Mirror tool.
  - Every loader item.
  - ProfileScope only on the scheduler's polling, the GUI state send and the change writing; the other paths touched are per tick or rare.

#### Regression
- **Engine:** s&box updated at 15:32. HEAD's Mars City 1 shots were retaken in a scratch worktree of 3bd111ac on today's engine (`shots\rh_*`; worktree removed).
- **Mars City 1** (-3632, -3416, 192), four weapons × two poses, against HEAD on the same engine: 0.03-0.24 of 255.
- **Flatgrass** (295, -2013, 0, mounttestingmap host):
  - Run to run on the new code: 0.17-0.81.
  - Against round 1's HEAD shots (previous engine): 0.11-1.53.
  - HEAD wasn't repackaged on today's engine. A user s&box (PID 26108, started 16:55) appeared, so no packaging after that.
- **PDA:** 29 scroll cases identical to round 1's (`review2\pda_scroll`). The harness compiles no file changed this round.
- **Script VM:** 162 probe scripts identical to HEAD (`vm_base`/`vm_new3`), except stack-trace paths.
- **Weapon cycle, packaged MP**, each raising, firing, lowering and reloading where it has a clip:
  - Fists, chainsaw, pistol, shotgun, machinegun, chaingun, hand grenade, plasma gun, rocket launcher, BFG, flashlight: on the host and on the client.
  - Soul cube: one cube on each.
  - RoE double shotgun (20 pellets, reload 0→2), grabber (nothing to grab), artifact: on each.
  - Host and client gave the same state sequences.
  - The first client run died to the host's shots (same spot); rerun 600 units away.
- **MP coverage, and the package each ran on:**
  - **Final package (17:17, the code as left):**
    - G1, dying and surviving, on host + client.
    - G1 watched by a late joiner.
    - M17 spoof / near / click / off.
    - A real focus through the client's own `Doom3GuiFocus` (`realfocus.cs`): looking at `1166/gui 1` gave the host focusedBy 1 and one Activate in its history; turning away gave 0. No new refusals.
    - M19 changing.
    - A late joiner on Mars City 1: all 459 lights the same as the host's after 30 changes, and M19's final light, parms, gui_parm9 and entity key the same as the host's.
  - **16:45 package:** both weapon cycles, soul cube, RoE, M19 same/changing, flatgrass shots.
  - **16:30 package:** first G1 runs, host grenade, first M17 runs, M16 with a late joiner.
  - Changes after 16:45 (the Rpc.Caller reads, the reserve prediction's several spends, the mover comment) weren't in the cycle runs.

#### Modified files
- `Script/ScriptRuntime.cs`, `Script/ScriptRuntime.Execute.cs`, `Script/ScriptThread.cs`: M4, M5, M8, Kill(name), KillThreadsOf removed.
- `Script/ScriptProgram.cs`, `Script/ScriptCompiler.cs`, `Script/ScriptCompiler.Expressions.cs`: M6, dead code.
- `Script/ScriptRuntime.Natives.cs`, `Script/ScriptValue.cs`: strToFloat, inf.
- `Script/ScriptLexer.cs`, `Script/ScriptPreprocessor.cs`: preprocessor.
- `Script/ScriptDumper.cs`: dead ops.
- `Script/ScriptRecorder.cs`: recorder.
- `Weapons/WeaponScript.cs`, `Components/Doom3Weapon.Script.cs`, `Components/Doom3Weapon.cs`: G1, reserve prediction.
- `Components/Doom3LightRecord.cs`: M15.
- `Components/Doom3Light.cs`: M16, ParmsAt buffers.
- `Components/Doom3Particles.cs`: M18.
- `Components/Doom3Gui.cs`, `Components/Doom3GuiFocus.cs`, `Components/Doom3EntitySync.cs`: M17, M19, doc comments.
- `Components/Doom3ScriptSystem.cs`, `Components/Doom3Fx.cs`: runtimes copy, clocks, TickWeapons doc.
- `Components/Doom3Entity.cs`: removed-entity handler.
- `Components/Doom3Ammo.cs`: pickup notice.
- `Components/Doom3Spawner.cs`: numbering.
- `Components/Doom3Weapon.Grabber.cs`: grabber.
- `Components/Doom3Weapon.Spawn.cs`: spawnedFor.
- `Components/Doom3Projectile.cs`, `Components/Doom3Projectile.SoulCube.cs`: Gone, fuse 0.
- `Components/Doom3Target.cs`, `Components/Doom3Trigger.cs`, `Components/Doom3Door.cs`: per-tick collections.
- `Components/Doom3Mover.cs`: activation shows.

#### Housekeeping
- **Build:** 0 errors, 89 warnings.
- **Package:** `review2\pkg_final2.log` (17:17), the code as left.
- **Processes:**
  - None of the user's at the start.
  - A user `sbox.exe` (PID 26108, no arguments, parent explorer.exe) started at 16:55 and was left alone. It had closed by 17:10, and packaging resumed only after that was checked.
  - Mine (MP hosts, clients, late joiners, two editors) are closed by PID.
- **dhewm3 configs:** 413C4EAB / D5B3403A / 95FA8C30 at the start.
  - At the end `base\dhewm.cfg` was C9B9D511. A dhewm3 run at 15:50 (one of this round's probe / MP runs) had saved `r_customWidth 640` / `r_customHeight 360` over 1920 / 1080.
  - Restored from `pdafix\cfgbak`: 413C4EAB / D5B3403A / 95FA8C30 now.
- **Rule slips:**
  - `base\dhewm.cfg` was left changed for about an hour by a dhewm3 run (above), until the final check found it.
  - A `python -` in a bash loop hung until stopped (before the summary point).
  - Scratch files were copied with `cp`; no repo file was touched by shell.

#### Tool notes
- **Harness** (`review2\harness`):
  - `hostthread <script>` runs a script as a weapon host thread with a `reenter:<fn>` hook that restarts it from inside a native (M5).
  - Remove now destructs.
- **s&box's API list:** it allows `RuntimeHelpers.EnsureSufficientExecutionStack` but not naming `InsufficientExecutionStackException`. Only packaging (ProjectBuild) reports that; `dotnet build` doesn't.
- **`Rpc.Caller` is only good until the handler calls an RPC:** `Rpc.PreCall` sets it to the local connection and nothing restores it. Read it first thing into a local.
- **GUI spoofing from a client:** invoke the static `HostReceive` RPC by reflection from run_csharp on the client (`m17c.cs`).
- **Placing a player at a GUI:** trace down from 40 units in front of it. Some GUIs' fronts are over a drop, and the player falls to the level below.
- **GetHashCode differs per process:** compare dumped files, not hashes (`lights.cs`).

### Code review fixes, round 1 (2026-12-14; committed)

Scratch `review1\`. Fourteen review findings: twelve fixed, one partly not a bug (M1: only `time(0)` changed), and one where the reviewer's premise was right but the game turned out different from the assumed fix (M2: the game's `isMoving` is never true for a spline). Every game fact says where it came from: a dhewm3 tool run, the disassembly, the game's data files, or inferred. Build 0 errors, 89 warnings, as before.

#### H1: an exception from a native (fixed)
- **Cause:** `Execute` caught only `ScriptRuntimeError`. Anything else a native threw went through `RunFrame` and `Doom3ScriptSystem.Update`. The thread was left half-run, the frame's later threads were skipped, `inFrame` stayed true, and the rest of Update was skipped.
- **Fix:**
  - `CallEvent` wraps a native's exception in `NativeFailure`, which names the event.
  - `Execute` catches it, and any other exception. It warns once per event name with the full exception (`ReportFailure`), counts `FailedThreads`, and kills only that thread.
  - `Doom3ScriptSystem.Update`: each step runs in its own try/catch, warned once per step (`Failed`). The steps are frame trace, fx, posted events, each mover's physics, each rotater, each runtime, placing movers, and globals. `inFrame` is reset in a `finally`.
- **Verified** (offline VM harness `review1\harness`, `probe_h1.script`; the probe host throws `InvalidOperationException` from `sys.spawn("boom")`):
  - New code: thread A dies with one warning naming `spawn`; thread B goes on at tics 0, 1 and 2; `FailedThreads` is 2 at the end (A, and C at 0.05 s, with no second warning).
  - HEAD's VM (`harness_old`, the same probe): unhandled exception out of `RunFrame`.
  - Editor, Mars City 1: no step failures and 0 failed threads after about 1000 frames. That only shows nothing failed, not that map scripts ran (see Regression for the probe diff).
- **Not verified:** a forced throw inside `Doom3ScriptSystem.Update` in the editor (checked by reading only).

#### H2: static host RPCs took any caller (fixed)
**Engine rule** (sbox-public `Rpc.StaticRpc.cs` `HasStaticPermission`): for a static RPC, HostOnly/OwnerOnly mean host-only. A plain `[Rpc.Host]` static accepts every caller.

**Fix:**
- `HostTraceAction`: refused from a client unless `Application.CheatsEnabled` (sv_cheats) on the host, with a warning.
  - `sv_cheats` is the convar on `Game.CheatsEnabled` (Game.cs:272). The editor turns it on by itself (GameInstanceDll.cs:897), so an editor host always allows client traces; a packaged or dedicated host starts with it off.
- `HostSpawn` (`MaySpawn`), from a client: only classname, origin and shaderParm keys, with an origin that's finite.
  - Either a `Doom3Weapon` the caller owns, held, of that mount, whose `def_` keys name the class (`SpawnsDef`), with the origin within 160 units (`RequestReach`) of the holder's eye;
  - or a death grant (below) for such a weapon, near the eye the host saw.
- `HostSpawnedEvent`: only touches the caller's own spawns (keyed by connection).
- `HostLaunchDetached`, from a client: only with a death grant.
  - **Grant:** the host's proxy of a client's weapon saw its holder die. It records weapon, eye and player for 3 s, and allows one launch.
  - Only the weapon's own projectile, within 160 units of the eye.
  - The attacker is the caller's player as the host had it, not what the client sent.
  - Powers clamped to 0..1, spread ≥ 0, velocity ≤ 2000, count 1.
  - Game data: only base `weapon_handgrenade.script`'s `OwnerDied` launches (`HANDGRENADE_NUMPROJECTILES` 1, launch power 0, damage power 1). RoE's weapon scripts have none.

**Verified, packaged MP** (host editor on mounttestingmap flatgrass, one client):
- Client trace with cheats off: start and gives refused (logged), plasma gun not given. With cheats on: given.
- Client BFG held past its fuse: `env_bfg_overcharge` accepted, 16 units ahead of the eye.
- Client grenade held past its fuse: `env_grenade_explodeinhand` accepted.
- Client cooked a grenade and ran Sandbox's `kill`: the dropped `projectile_grenade` was accepted through the grant.
- Spoofed by reflection from the client, all three refused (logged), nothing spawned:
  - an imp next to the player;
  - `env_bfg_overcharge` 2000 units away;
  - a rocket "after death" with another player as attacker.

**Seen, not changed (open defect, visible in MP):** a client's grenade that goes off in its hand also drops a second, live grenade (`projectile_grenade` on the host 10 ms after `env_grenade_explodeinhand`).
- Mechanism, inferred from weapon_handgrenade.script, not traced: the script goes back to Idle and, with attack still held, `Fire` creates a new held grenade. The death reaches the client only after a host round trip, so `OwnerDied` drops that grenade. In the game the in-hand `radiusDamage` should kill the player straight away.
- That it predates this round is inferred too: HEAD took any launch, and the grant only lets this legitimate-looking launch through. It wasn't run on HEAD.

#### H3: client sounds restarted on any channel change (fixed)
- **Cause:** `Read` cleared the slots and made new ones. `UpdatePlayback` keys what plays by slot reference, so every sound on that emitter started again.
- **Fix:** `Read` takes the previous slot with the same channel, shader, file and start (`TakePrevious`, one-to-one). It reuses it and keeps its sample and lengths; only new slots look them up.
- **Verified, packaged MP** (host on Mars City 1, client next to `speaker_77`, a looping speaker):
  - The loop's engine handle stayed the same object (`36924fa`) while the host added a one-shot on channel 3, then stopped channels 2 and 3.
  - The slot object kept its identity too.
- **Seen:** a one-shot started on that speaker loops, although `player_chainsaw_putaway` isn't declared looping (`sound/weapons.sndshd`).
  - The mount, confirmed in code: `SoundEmitterState.Start` merges the entity's spawn parms into every started sound (`shader.Parms.Override( entity )`) and takes `Looping` from the merged flags. So the speaker's looping applies to all its channels. The client takes it from the host's state, as HEAD did.
  - Whether the game merges an entity's parms this way: inferred, not checked.

#### H4: fx model time on a different clock from parm 4 (fixed)
- **Cause:** parm 4 is −start on the game clock, but the model's live materials read the scene's time (offset 0).
- **Fix:** `Doom3ModelParms.SetTimeOffset` (redraws only when the offset drifts by 0.02 s or more, as `Doom3ShaderParms` does). It's set when the model is made and every `Doom3Fx.Animate`. Animate keeps running while a material reads the time (`ReadsTime`).
- **Verified** (a test fx decl with a model action on `marine.md5mesh`, whose materials read parms and time; `h4.cs`, `h4reg.cs`, `h4m.cs`):
  - Editor, Mars City 1, clocks 6.88 s apart: the material reads ages 0.540, 2.040 and 5.040 s, the same as the game clock. HEAD's scene clock gave 7.421 s for the first.
  - Packaged MP: the client reads 12.623 against 12.625 s on its game clock (the scene clock would give 15.339). The host is 17 ms off, inside the slack.
- **No shipped case:** no shipped fx draws a model that exists. `plasmaexplosion.fx`'s `plasma_impact.lwo` and `hunter_invul.fx`'s lightning models aren't in the paks; the rest are particles. So nothing was compared against dhewm3.
- **Not verified:** an in-session map change. Each play session starts its clocks again, and the offset is worked out every Animate.

#### H5: a GUI stayed active after a focused client left (fixed)
- **Fix:** `Doom3GuiFocus` is a `Component.INetworkListener`. On `OnDisconnected` each GUI's `ConnectionLeft` runs the focus-off path, so the last one out deactivates it, as when a view leaves.
- **Game behaviour not checked:** what the game does with a leaving player's focused GUI. This is the mount's shared-GUI rule.
- **Verified, packaged MP** (Mars City 1):
  - The client focused GUI `1039/gui 1`: active on host and client, host focusedBy 1.
  - Client process closed: on the host it is inactive, focusedBy 0.
  - A late joiner sees it inactive.

#### M1: a move whose time rounds to 0 (not a bug; time(0) fixed)
- **Game** (dhewm3 `review1\probe1`, `probe2`):
  - `time(0)` is a script error: "Cannot set time less than or equal to 0."
  - A move whose time rounds to 0 through a huge speed never ends: isMoving stays 1, the origin doesn't change, and `waitFor` never returns, even after later moves.
  - Disassembly: BeginMove (0x1005CB80) has no zero-time guard.
- **Mount:** the same (Extrapolate with duration 0 stays at its base; it never finishes; no NaN). Only `time` ≤ 0 is changed, to fail the thread with the game's message (`Doom3Mover`).
- **Seen, left:** in the game a waiting thread never woke after a new move. The mount wakes it.

#### M2: finished splines (fixed)
- **Game** (dhewm3 `probe1`):
  - `isMoving` is 0 during a spline and after it.
  - `waitFor` returns at the end tic (13: start 0.033 + 0.2 s).
  - Origin and angles hold at the end (328 64 64, yaw 45).
- **Fix:**
  - `MoverMotion.IsMoving` is false once the spline is done. It gates `LocalAt`, so sync falls back to the placement, which holds at the end.
  - The script's `isMoving` reads linear motion only (`IsMovingForScript`).
  - `SplineMotion` caches segment lengths and the end position and angles.
- **Verified offline** (`spl.cs`, the same 4-point spline on HEAD's and the new code):
  - Positions and angles identical at every sampled tic; `MoveDone` at 2016 in both.
  - IsMoving now false from the end; 1000 frames after the end cost 0.20 ms against 159.31 ms.
- **Not reached:** a map with splines in the editor (Mars City 1 has none).
- **Seen, left:** after the spline, `rotateOnce('0 90 0')` from yaw 45 ended at 180 in the game.

#### M3: activation by name scanned every entity (fixed)
- **Fix:** `Doom3ScriptSystem.AllNamed` reads its name index (entities register on enable and refresh, and leave on disable). Spawned entities are disabled and enabled again after naming (Doom3Spawner). `Doom3Entity.Activate` takes a pooled list per call, since activation re-enters. It falls back to the scan with no script system. Scope `Doom3Entity.ActivateByName`.
- **Verified:**
  - Index against scan for all 1929 names: equal in the editor, on the packaged host, and on a late joiner.
  - 10000 lookups take 1.2 ms (through reflection) against 591 ms for the scan.
  - `tim_func_door_168` opened by name (moved 53 units); the late joiner had it at the host's position.

#### M4: callFunction (fixed)
**Game** (dhewm3 `probe1`):
- It runs in the calling thread.
- 2000 calls of a method that returns a float leave the caller's locals as they were.
- A method with parameters is a fatal error: "Function 'witharg' has the wrong number of parameters for 'callFunction'".
- A waiting method makes the caller wait: "waiter after 0.116", then "CF after waiter 0.116".
- An unknown name is fatal: "Unknown function 'nosuch' in 'probe_obj'".

**Fix:**
- A method with parameters fails the thread with the game's message.
- A frame entered for a pending call drops its return value (`Frame.DiscardResult`).
- `callFunction` is the only user of `CallInThread`.

**Verified** (VM harness, `probe_cf.script`): every line equals dhewm3's, same tics and values. HEAD's VM ran `witharg` with junk (a=0 b=5), and after 60000 calls its stack held 60006 values. Now it holds 6.
- The flag can't leak into a later call: `Enter` writes a whole new `Frame` (the only other write is the flag itself).
- `probe_cf2.script`: after 100 `callFunction` calls, ordinary calls at the same depth return 42 and 86 as they should, stack 4.

**Not reached:** map_erebus2's turret or map_phobos2's hunter in the editor.

#### M5: plasma gun stop every tick (fixed)
- `StopSound` broadcasts only when something plays on that channel here. `HumSound` is looked up once, not per tick.
- **Verified, packaged MP:** the engine's RPC stats (`net_diag_record`, set by reflection; `netrec.cs`) over the client's 72 s weapon cycle, 6 s of it the plasma gun: 9 `BroadcastStop` in all. HEAD sent one per tick while the gun wasn't Ready (not measured on HEAD).
- **No needed stop dropped, by reading:**
  - The owner starts every channel sound on every machine (`BroadcastSound`). Those the world model plays are kept on the owner too (`WorldModelPlays`). So a sound playing elsewhere means the owner holds a handle for that channel.
  - Loops stay valid on the owner, so their stops are always sent. Putting a weapon away stops everything on every machine (`StopAllSounds`).
  - **Gap:** a one-shot that has ended on the owner may still play on a proxy that started it a little later. A stop in that window isn't sent, and the proxy plays at most its last network latency's worth.
  - Not checked in MP: no live loop on the host's proxy after a client's plasma gun or chainsaw switch.

#### M6: put-away order (fixed)
- **Engine** (sbox-public `BaseInventoryComponent.OnActiveItemChanged`): the old item is disabled before it's holstered.
- **Game** (dhewm3 `review1\d3\saw`, chainsaw to pistol): the putaway animation's sound starts on channel 6. 13 tics later it is stopped, destroy's `snd_putaway` starts on channel 7, and it is freed in the same tic. So it's never heard.
- **Fix:**
  - `PutAway` runs once per time out from whichever comes first, OnDisabled or OnHolstered: OwnerDied check, sounds stopped, PDA closed, grab ended, script destroyed, hold released.
  - Sounds started during destroy are traced and not played (`destroying`).
- **Verified, packaged MP** (client's chainsaw-to-fists switch): putaway on channel 6 at tic 3301; at tic 3314, channel 6 stopped and putaway started on channel 7. Same 13 tics as dhewm3.

#### M7: unmount and remount (fixed)
- **Engine:** BaseGameMount keeps the instance; Shutdown runs "when the mount is disabled, refreshed, removed".
- **Fix:**
  - Shutdown clears the compiled scripts and the failed flag (under the lock), map brush models, implicit sounds, sound headers and ranges, particle textures, global materials, globals, sprite joints, GUI screens, weapon world meshes, Props, and the light images.
  - `_noFalloff` and `_black` are per mount now (`NoFalloffImage`, `BlackImage`). They were one static pair for both mounts. Nothing is disposed.
- **Verified, editor:**
  - Engine `Unmount` then `Mount`: same instance; every cache empty after unmount.
  - Mars City 1 played again: scripts compiled again (log), no failures, the door opened by name.

#### M8 and M9 (fixed, build only)
- **M8:** `MapLoader.CastsShadows(material)` is null-safe, and so is the shadow-face call. A material with neither a declaration nor an image is drawn invisible, so it casts none.
- **M9:**
  - `Decls.ReadFile` catches any exception per declaration (and per file read/split) into `Errors`.
  - `FindMaterial` with `@` parms that aren't whole numbers gives the declared material.
- **Not tested:** a bad decl or material. Mars City 1 and flatgrass load as before.

#### Regression
- **Engine changed mid-round:** s&box updated at 14:03, after round 9's shots (13:34), so round 9 is not a fair baseline. HEAD's shots were retaken in a git worktree of d7061949 opened in the editor on today's engine (`shots4\rh_*`; worktree removed after).
- **This round against HEAD, same engine:**
  - Mars City 1 (-3632, -3416, 192), four weapons × two poses: 0.01-0.32 of 255.
  - Flatgrass (295, -2013, 0): 0.09-0.67.
  - Run-to-run on the same code (flatgrass, `rv1` against `rv2`): 0.10-0.61.
- **Against round 9:** Mars City 1 0.35-1.9; flatgrass 0.47-3.25. Side by side: same content, a sub-pixel camera shift (building edges) and idle frames.
- **PDA:** 29 scroll cases identical to round 9's (`2d3\pdah` rebuilt; it compiles no file changed this round).
- **Script VM:** the 162 earlier probe scripts (`506785081519\scratchpad\probes\c` and `d`) run through HEAD's VM and the new one (`review1\vmreg\old`, `new`, 3 s each): identical output. The only differences are the new harness's added `failed threads` line, and file paths in four identical lexer stack traces. No thread failed in any of them.
- **Map scripts in the editor were not traced this round.** Mars City 1 ran with no step failures and 0 failed threads, and scripts compiled again after the remount (log).
- **Weapon cycle, packaged MP:** fists, chainsaw, pistol, shotgun, machinegun, chaingun, hand grenade, plasma gun, rocket launcher, BFG, flashlight. Each raises, fires, lowers, and reloads from a lower clip to full where it has one.
  - On the host: all of them.
  - On the client: all of them. The chaingun needed a 2 s press for its spin-up, then fired 14 and reloaded.
  - Soul cube and RoE weapons not run.
- **MP coverage:** the late joiner ran only for H5 and M3. H2, H3, H4, M5, M6 and the weapon cycle were host plus one client.

#### Modified files
- `Script/ScriptRuntime.cs`, `Script/ScriptRuntime.Execute.cs`, `Script/ScriptThread.cs`, `Script/ScriptRuntime.Natives.cs`: H1, M4.
- `Components/Doom3ScriptSystem.cs`: H1, M3.
- `Components/Doom3Weapon.Script.cs`: H2 trace gate, M6.
- `Components/Doom3Weapon.Spawn.cs`: H2.
- `Components/Doom3Weapon.Death.cs`: H2.
- `Components/Doom3Weapon.cs`: M5, M6.
- `Weapons/WeaponScript.cs`: M5.
- `Components/Doom3SoundEmitter.cs`: H3.
- `Components/Doom3Fx.cs`, `Components/Doom3ModelParms.cs`: H4.
- `Components/Doom3Gui.cs`, `Components/Doom3GuiFocus.cs`: H5.
- `Physics/MoverMotion.cs`, `Physics/SplineMotion.cs`, `Components/Doom3Mover.cs`: M1, M2.
- `Components/Doom3Entity.cs`: M3.
- `IdTech4Mount.cs`, `Resource/MapLoader.cs`: M7, M8.
- `Formats/Decls.cs`: M9.

#### Housekeeping
- **Build:** 0 errors, 89 warnings.
- **Package:** pkg.sh at 14:57 (`review1\pkgv1.log`). Two later edits are not in it:
  - the trace-gate comment;
  - `count = 1` in the client branch of `HostLaunchDetached` (a legitimate client already sends 1).
- **Processes:** none of the user's at the start or the end. Mine (two editors, MP host, client twice, late joiner) are closed by PID. No dhewm3 run this session after the summary point.
- **dhewm3 configs:** 413C4EAB / D5B3403A / 95FA8C30, unchanged.
- **Rule slips:**
  - Scratch scripts edited with `sed -i` (scratch only).
  - One `m7.cs` run meant only to print the state also unmounted and remounted `doom3` during play; nothing broke, scripts recompiled on next use.
  - A git worktree was added under scratch for the HEAD baseline, then removed.

#### Tool notes
- **VM harness** (`review1\harness`, `harness_old` for HEAD's VM from `review1\old`):
  - Now net11.0 with a `ProfileScope` stub (`Stubs.cs`).
  - `sys.setSpawnArg` is per thread in the VM (`ScriptThread.SpawnArgs`), so the probe host reads `call.Thread.SpawnArgs`.
  - It prints each line's stack depth.
- **HEAD baseline on today's engine:** `git worktree add --detach <scratch>\headwt HEAD`. Copy the compiled `*.shader_c` and `.sbox` and make the empty untracked folders. Start the editor on that `.sbproj` (`edhead.sh`). The scene is the same.
- **Engine updates** change shots by up to about 3/255. Retake HEAD's set before comparing across an update.
- **RPC counts:** `netrec.cs` (set `NetworkDebugSystem.NetworkRecord` by reflection, Reset, then read `InboundStats` / `OutboundStats`). Static members of `GameObjectSystem<T>` need `FlattenHierarchy`.
- **`sv_cheats`:** `ConsoleSystem.Run`/`SetValue` refuse it (protected). `Game.CheatsEnabled = false/true` from run_csharp works.
- **Mount private fields from run_csharp:** walk base types (`Doom3Mount` derives from `IdTech4Mount`).
- **MP client placement:** in Mars City 1 a client moved to an arbitrary spot can fall out of the world. Place it next to the player start (-3560, -3300, 192).
- `actout.cs` writes the trace timeline to `out_<name>_<host|client>.jsonl`; `cyc.py` summarises states, projectiles and clips per weapon.

### Phase 2 close-out, round 9 (2026-12-14; committed)

**Four fixes this round:**
- Projectile flight lights follow the game's rule, and flight and explosion lights take colour and image from their material.
- The flashlight is a projected light driven by its material.
- Materials and skins declared in def files are read.
- A new particle system draws on its first frame.

X23 needed no change. X34, X37, X39 and X41 were settled or reclassified. The work is in scratch `p2close9\`.

#### X34: BFG parallel to a wall
**What it hits** (editor, flatgrass; `para9.cs` runs the ball's own clip sweep every frame):
- The 160-175-unit stops at 12 and 9 units are hits on `gutter_wall_pipe_b`. That is a drainpipe at x ≈ 495, about 10.7 units off the south wall. It is a real obstacle, not a defect.
- Whether the ball reaches the pipe depends on the hull's spin phase. At 12 units: 1547, 1554, 175.
- Past the pipe (x 560), 6 of 6 shots at 12 units flew 1554-1561 units.
- At 9 units, 2 of 3 shots started solid in `Block (2)`. That is the 8.3-unit case: the ±10 hull spins and reaches the wall. Any eye within about 10 units of a wall can hit it. LATER with X36 (player size, Phase 6).

**Beam target order** (disassembly, gamex86):
- BFG Launch calls EntitiesTouchingBounds (0x100EF510) from 0x10090EBD, with bounds of damageRadius and at most 0x1000 entries.
- The order comes from the clip sector tree:
  - The tree is built at 0x100EE8B0: depth 12, split at the middle of the longest axis, from the worldMap model's bounds (0x100F1510).
  - The walk at 0x100EEB10 visits the positive half first.
  - Link at 0x100EE5D0 unlinks first, then prepends, so the most recently linked model comes first in its leaf.
  - Duplicates are removed per entity.
- The mount takes NPCs first, then players.
- The order only decides which single target takes the 333 ms beam damage; the explosion damages every target.
- LATER, Phase 5: it needs real actors and clip sectors.

#### X23: `bfg_barrel` spark streaks (done, no change)
- The mount's ParticleSmoke/ParticleSim was fed dhewm3's emit from round 7's `d3\bfg`: origin (24.2432, -7.296, 63.8328), axis rows, start 1616 ms.
- Seed: dhewm3's diversity 0.5118 is rounded in the dump, so the seed (33543) was found by a sweep over 33500-33580.
- With that seed, all 80 stage-2 spark positions (ages 0.1-0.4 s) are within 0.0017 units of dhewm3's.
- Streak length (position minus the position at age − 0.1): 27.0, 21.0, 15.0 and 9.0, the same as dhewm3 to within 0.002.
- Size 0.4-0.1. Direction the same to 4 decimals (round 7's 0.5° was acos rounding). Count 20; start and bunching the same.
- Aimed stages draw through `AimedVerts`.
- Not checked: the mount's own emit axis. It doesn't matter for this stage's 360° cone.
- Brightness is DROP (user decision 2026-12-14).

#### X31: projectile, explosion and flashlight lights (fixed)
**Game rule** (disassembly):
- A flight light is made only if `mtr_light_shader` is non-empty (spawn 0x1008D12E..0x1008D1EC). Its radius and `light_color` (default 1 1 1) are set only then.
- Think (0x1008A70B..0x1008A8E5) places it at the physics origin + `light_offset` in the physics axes, with those axes.
- Parms 0-2 are lerped only after the explosion (idVec3::Lerp 0x1014A760). The explosion light's parm 4 is minus the explode time.

**dhewm3 runs:**
- `d3\rocket` (light dumps, tics 60-110): no flight light during the rocket's flight. The explosion light is `muzzleflash`, radius 320, with shadows; parm 4 −1.1; parms lerped 2, 1.6, 0.8 over 0.5 s; last lit at 233 ms.
- `d3\gren`: no flight light. The explosion light is `muzzleflash`, radius 200, colour 1 0.8 0.4 lerped to 0; lit from 4016 to 4250 ms.
- Round 7's BFG: `lights/baronflash`, radius 160, parms 1 1 1 1 0, with shadows, 16 units down the spin axis.

**Mount** (`WeaponDecls`, `Doom3Projectile`):
- Reads `mtr_light_shader` and `light_offset`.
- A flight light only when the shader is set.
- Flight and explosion lights are built the same way (`MakeMaterialLight`): a point light with the material's record images, shadows, and colour from the stage each frame (`DrawMaterialLight`).
- The flight light sits at the drawn position + `light_offset` in the clip axes, with those axes (scope `Doom3Projectile.FlightLight`).
- The old flat `LightScale` and the in-flight colour from the def are gone.

**Verified in the editor (flatgrass):**
- BFG:
  - flight light on, image set, shadows, colour 4.59 (= Linear(1)), about 16 units off along the spin axis;
  - explosion parms 0 → 1 → 0 through the green table; off at about 0.25 s.
- Rocket:
  - no flight light;
  - explosion parms 1.611 at 0.097 s (dhewm3: 1.6 at 0.1 s);
  - on at 0.231 s, off at 0.264 s.
- `mflash.cs`: the `muzzleflash` stage at dhewm3's 15 game times equals dhewm3's stage colour (worst 0.0000).
- Grenade:
  - no flight light;
  - explosion parms 0.889 at 0.028 s (dhewm3: 0.864 at 0.034 s);
  - off at 0.25 s;
  - engine radius 346 = 200·√3.

**Flashlight, dhewm3** (`d3\flash`, light dumps f150/f200/f201):
- A projected light with material `lights/flashlight5`.
  - It is declared in def/weapon_flashlight.def: `rgb bathroomtable[ time * .05 ] * parm3`, with falloff `makeIntensity(lights/flashoff)`.
  - Parms 1 1 1 1 −0.516; target 0 0 1280, right −640 0 0, up 0 640 0; with shadows.
- Stage colour 0.6093, 0.7443 and 0.7489 at 1516, 2016 and 2033 ms.
- Origin (−0.75, −4.13, 63.6) with the eye at (0, 0, 68.25). It points about 12° right of the view and 4° below it.

**Cause:** the mount's `Decls` read materials only from materials/*.mtr and particles/*.prt. `lights/flashlight5` wasn't found, so its stage colour was 0 and the old flat spotlight stayed in use. The game parses decls of any type in def files: dhewm3's dump shows the def-only material in use.

**Fix:**
- `Decls`: materials and skins in def files are read, after those from their own folders.
  - About 11 materials: the flashlight's light and its beam/bulb/flare materials, burnedImp, particleSurfaceTestMaterial, tbox1_invis, zombie_hazmat_head.
  - About 80 skins: the flashlight's on/off, nade.skin, artifact_normal, maps' and monsters' skins.
  - Skins in def files are inferred from the same parse (they sit in the same file as the proven material). Not proven by a dhewm3 run.
- `Doom3Weapon.UpdateLights`:
  - colour from the `lights/flashlight5` stage (parms flashColor, intensity, −on time);
  - a `Doom3LightRecord` with `LightPlanes.Projected` and the material's images;
  - aimed along the view model's `flash` joint (the light's z is the joint's third axis);
  - cone from the frustum corners (35.3°);
  - placed in front of the eye as before, for the shadow reason in the code;
  - scope `Doom3Weapon.Flashlight`.

**Verified in the editor:**
- Stage colour at dhewm3's times: 0.6093, 0.7443, 0.7489. Exact.
- Light on, record images set.
- Aim (`flaim.cs`, Mars City 1, pitch 10, sampled every 0.25 s): the joint's third axis and the spot's forward agree within 0.05°. They sit 12.2-13.3° right and 2.6-7.6° below the view as the idle animation moves; dhewm3 shows 12.2° and 3.8°.
- During the raise the joint points far off (100° at 1.2 s), and the light follows it.
- The joint's quaternion is about 0.15% long. It is normalised now, so the record's Turn is exactly (0, 90, 90); before it was 89.8 (95 during the raise).
- Picture (`flaim.png`): a round spot right of centre on the floor and lockers, the beam haze, and a lens glow, as in dhewm3's f150.
- Through the `d3xp` mount the light works too. The stage held 0.6000 there because `bathroomtable` has three 0.6 entries in a row and `time * .05` moves one entry per 20 s.
- `skins/models/weapons/flashlight_off` now resolves; set by hand, it hides the beam and the bulb.
- The two other weapons whose skins became declared (model decls: the grenade world model's `nade.skin`, the artifact view model's `artifact_normal.skin`) render normally (`m_nade.png`, `m_artifact.png`).
- Precedence: the def pass runs after the materials/, particles/ and skins/ passes and skips names already read, so the six duplicated particle materials and the two duplicated skins keep their earlier copies, as before. Which copy the game keeps wasn't checked; the dhewm3 logs carry no duplicate-decl warnings.

**Flight lights in the game's data:** of the player weapons' projectiles, only `projectile_bfg` has an `mtr_light_shader`. The rocket and the soul blast had a def-coloured glow in the mount; they lose it, as dhewm3 shows for the rocket. Monster fireballs (`lights/impflyflash`, radius 160/240) come with Phase 5.

**Not verified:**
- The off skin through the script. The flashlight's ToggleOnOff runs only when `sys.isMultiplayer()`, and the mount answers 0 (PLAN: net fields not emulated), so the toggle is never reached. Correct for that rule.
- Light placement at the joint (still eye-ahead).

**Packaged MP** (host editor on mounttestingmap flatgrass, client, late joiner):
- BFG fired by the host:
  - flight light on with colour 4.59 on host, client and late joiner;
  - green explosion light through its table on all three, off about 0.26 s after it lit.
- Rocket fired by the client: no flight light on host or client; the `muzzleflash` explosion flicker on both.
- Flashlight held by the host: a flashlight light on all three, with the same colour and cone (35.3°), on both packages.
- **Not done:** other machines have no view model, so they aim another player's flashlight along that player's eye, about 13° off where the holder sees it. Before this round every machine used the eye. What the game uses for a remote player wasn't checked.
- **Not checked:** the flight light's offset in MP. `lobs.cs` measured it from the projectile's `WorldPosition` (14-45 units), not from the drawn position, which the editor check used (16 units).
- **Engine cone:** the engine cone (on s&box surfaces, outside the record) is now 35.3°, the frustum's corner angle; it was 26.6°, atan(640/1280).

#### X33: detonation timing (fixed; firejets LATER)
**Cause** (editor, `det.cs`; a detonation made in front of the camera, seen from the side, sampled per scene update):
- A new `Doom3Particles` read its decl and bounds on its first frame and drew nothing that frame. The comment said so ("which draws nothing yet").
- On the hidden-desktop editor that is about 50 ms; at 60 fps, one tic.
- Before: update 1 (11 ms) drew nothing; update 2 (59 ms) drew 3/2/1.

**Fix:** `HasBounds` now builds the decl and box when it is asked, so the system is tested and drawn on the frame it is made.
- After: update 1 (11 ms) draws stages 0, 1 and 3 with one particle each. Same as dhewm3 at age 0 (`d3\rex`, rocket on the test room floor: stage 0 drawn 1, stage 1 drawn 1, stage 3 drawn 1 at tic 65).

**Counts per age, mount vs dhewm3's particle trace:**

| Age (mount) | Mount, stages 0/1/3 | dhewm3 |
|---|---|---|
| 59-75 ms | 3/2/1 | 3/2/1 at 50-66 ms |
| 188-201 ms | 0/5/0 | 0/4-5/0 at 183-200 ms |
| 248-334 ms | 0/6/0 | 0/6/0 from 233 ms |

- A real rocket (`rkt.cs`, Mars City 1): the exploded flag and the drawn detonation (1/1/1) come on the same scene update.
- Inferred, not measured: the rest of round 7's lateness from the side was the first-use load stall, X35 (LATER, perf). This round's first detonation of a session took 171 ms for its second update.
- Not compared: stages 2 and 4 (aimed streaks and the ring, drawn as quads); a picture from dhewm3's side camera against the mount.
- Firejets: map func_fx (delta2a), not a weapon effect. LATER, Phase 3 / map fx.

#### X39: grabber and soul cube screens (checked); `DstColor, One` (DROP)
- dhewm3 weapon capture, test room:
  - `d3\grab` (`-Game d3xp`): the grabber's screen reads "SCANNING" above its chevrons. The mount (given through the `d3xp` mount, flatgrass) shows the same.
  - `d3\scube`, with ammo: the soul cube has no GUI (no `gui` key in its def). Charged, its four orange glows sit where the mount's do.
- Not compared: the grabber holding an object; the view-model placement (dhewm3's fov_x is 106.26 at 16:9).
- `DstColor, One` = dest × (1 + src), by the blend equation: it brightens what is already drawn and draws nothing on black, so it is brightness-only.
  - What it needs: the GUI panel would have to read what's under it, a copy of its render target before the stage.
  - Not compared against a dhewm3 crop.
  - DROP (user decision 2026-12-14).

#### X37
- **Second `snd_ricochet`** (disassembly):
  - In idProjectile Collide, after damage, the path skips actors and AF attachments of actors.
  - If `[+280h]` bit 0 (`detonate_on_world`, set at 0x10089D81) is clear, it plays `snd_ricochet` (channel 7, 0x1008D60A) and returns without detonating. Without that sound it plays `snd_bounce`.
  - Bit 1 is `detonate_on_actor` (0x10089DC6).
  - All 13 defs with `snd_ricochet` (bullets, base and d3xp) have `detonate_on_world 1`, so no shipped projectile takes the path. Closed.
- **Laptop** (dll rule 0x1008FBC0 + P1's dhewm3 run): a material with no type is type 0, which gives `model_smokespark` and `snd_metal`. That is what dhewm3 showed, and the mount's unmarked props do the same. Closed.
- **Moveables vs player clip, and clip inside brush entities:** LATER, the clip-kinds review the user asked for (2026-12-10).

#### X41: LATER
- Not reached. Each item needs Doom3.exe disassembly and dhewm3 PDA runs; all are PDA-only details. Left for a GUI pass.

#### Regression
- **Mars City 1** (editor, player start (-3632, -3416, 192)), four weapons × two poses against round 8's `r8_*`: mean difference 0.11-1.25 of 255.
  - The highest are plasma gun b (1.25) and rocket launcher b (1.05). Side by side (`cmp_mc1_*.png`): same pose and room, the gun in a slightly different idle frame.
- **Flatgrass** (295, -2013, 0): 0.05-1.43. Plasma gun b and rocket launcher b again, the same as round 8's sky and idle differences.
- **PDA:** the 29 scroll cases are identical to round 8's (`2d3\pdah` rebuilt; `pdafix\shots_scroll.txt` → `p2close9\pda_scroll9` vs `p2close8\pda_scroll8`: 29 same).

#### Modified files
- `IdTech4/Code/Formats/WeaponDecls.cs`: `LightShader`, `LightOffset`.
- `IdTech4/Code/Components/Doom3Projectile.cs`: flight and explosion lights.
- `IdTech4/Code/Components/Doom3Weapon.cs`: flashlight.
- `IdTech4/Code/Formats/Decls.cs`: materials and skins in def files.
- `IdTech4/Code/Components/Doom3Particles.cs`: first-frame draw.
- `IdTech4/Docs/phase2-closeout-inventory.md`: X23, X31, X33, X34, X37, X39 and X41.

#### Housekeeping
- **Build:** `dotnet build IdTech4/Code/idtech4.csproj`: 0 errors (89 warnings, as before).
- **Package:** built with pkg.sh at 13:36 (`pkg9.log`), then again at 13:55 (`pkg9b.log`) for the flashlight's per-frame allocation and joint normalisation. The 13:55 package holds this round's code. Its MP check was the flashlight with host, client and late joiner.
  - pkg.sh `cd`s into Steam's sbox folder, so the first, relative log name wrote `pkg9.log` there. It was moved to scratch; pass an absolute path.
  - The BFG, rocket and late-joiner checks ran on the 13:36 package; the projectile code didn't change after it.
- **Processes:** none of the user's at the start. Mine (editor, host, two clients, dhewm3 runs) are all closed.
- **dhewm3 configs:** 413C4EAB / D5B3403A / 95FA8C30, unchanged.
- **Rule slips:**
  - A `cat`/`python -I -` heredoc read from stdin and hung; stopped, no process left.
  - Scratch scripts were edited with `sed -i` (scratch only, no repo files).
  - The pkg9.log location above.

#### Tool notes
- **Editor hotloads:**
  - A hotload during play can leave weapons dead and `Game.Decls` null (NullReferenceException in `Doom3Particles.Build`). Restart the editor after a code change rather than restarting play.
  - On the hidden desktop, the editor's game updates about every 50-60 ms while run_csharp resumes more often. Per-frame probes should key on `Time.NowDouble` changing (`det.cs`).
- **RoE weapons in mount traces:** use mount ident `d3xp` (`Doom3WeaponTrace.Begin(..., "d3xp")`). With `doom3` the grabber's give fails ("isn't carried").
- **Light probes:** `lightchk.cs` (projectile lights per frame), `flchk.cs` / `flmat.cs` (flashlight light and stage colour at dhewm3's times), `lobs.cs` + `run9.sh` (MP light observer, lines only on change).
- **dhewm3 traces and grabber/soul cube captures:**
  - Explosion lights: doom3-particle-trace with `record projectiles` plus light dumps. `lights.py <dir>` lists them per tic.
  - Grabber and soul cube: doom3-weapon-capture with `record png` (`-Game d3xp` for the grabber). `give ammo` charges the soul cube.

### Phase 2 close-out, round 8 (2026-12-14; committed)

Scratch `p2close8\`. Changed: `Doom3Brass.cs`, `Doom3Pda.cs`, `WeaponDecls.cs`, `Doom3Projectile.cs`, `Doom3Weapon.cs`, `Doom3Weapon.Smoke.cs`, `Doom3WeaponView.cs`, `IdTech4Mount.cs`, `ResurrectionOfEvilMount.cs`, `Docs/phase2-closeout-inventory.md`. Build 0 errors, 89 warnings. Each result says where it comes from: a dhewm3 tool run, the disassembly, or inferred.

- **X20 casing spawn, fixed (dhewm3 `record physics type:idDebris`, test map; mount editor on Mars City 1).** In dhewm3 each casing's first physics origin is the eject view joint at the eject tic plus the joint's axes × the def's `velocity` × one tic. The ratios agree to the hundredth: debris_brass (0, -1.7, 2.04) on a 17 ms tic, shotgunbrass (0.96, 0.48, 0.16) on a 16 ms tic. The mount now reads `velocity` (`DebrisDescription.Velocity`) and starts the casing that one tic along. Results from the eye (forward, left, up), mount vs dhewm3:
  - pistol: (11.72, -5.37, -2.9) vs (11.56, -5.36, -2.77)
  - shotgun: (3.41, -2.35, -3.44) vs (3.40, -2.37, -3.39)
  - machinegun: (10.7, -3.1, -6.4) vs (10.2..10.8, -3.4..-4.0, -6.9..-8.3)
- **Stale pose on the tic an animation starts, fixed (X23; dhewm3 weapon capture, BFG).** The BFG script plays "fire" before `launchProjectiles`. dhewm3 launches the ball, and lets go of `bfg_barrel`, from the view `barrel` joint of fire frame 1 on that same tic: (24.22, -7.55, -4.38) from an eye 68.5 up. That joint had moved 5.5 units since fire_begin. The mount read the last drawn pose (idle), so the ball launched from (28.97, -7.64, -9.71).
  - What changed: `Doom3Weapon.TryPendingViewJoint` evaluates the md5anim frame of an animation started since the last pose (no blend, root zeroed) for `barrel`/`flash`. `BarrelFromEye` and the own player's muzzle smoke use it. `Doom3WeaponView.PosedSerial` tells it whether the pose is current.
  - After the change the launch is at (26.22, -7.49, -4.20), against dhewm3's (26.22, -7.55, -4.13).
  - First-person smoke sits at the drawn joint, which the view squashes: (24.2, -5.6, -3.1). This is on purpose, so the smoke lines up with the gun on screen.
  - The idle barrel was already right: (27.0, -7.4, -9.4) vs (26.9, -7.4, -10.2).
- **X17 curved and bouncing trails on clients, fixed (packaged host + client on flatgrass, `obs.cs` on both, `g.py`).**
  - Before (round 7 package): a proxy grenade sat at its launch point for about 100 ms, so trail particles 0-6 bunched there. Particles were about 40 units behind the host's at the same index, and the trail's axis never turned.
  - Two changes: a proxy whose projectile hasn't moved since launch holds its trail clock at most 250 ms (`WaitsForFirstMove`); and the trail's direction on a proxy comes from how the drawn grenade moved since the last tic.
  - Now: host's throw seen on the client, cycles 20/19/19/3 (host 20/19/19/4). Particles 3.3-10.6 units from the host's at the same index, shrinking with the grenade's speed. The axis turns at every bounce as the host's does.
  - Client's throw seen on the host: the same within 3.3-9 units.
  - The rest is the proxy's interpolation delay. The trail follows the drawn grenade, so it doesn't come loose from the model.
- **Other players' chainsaw smoke, fixed (dhewm3 doom3-mp-run listen server + 1 client; mount packaged host + client).**
  - dhewm3: a remote player's chainsaw smoke is let go at (10.2, -6.7, 54.4) from its feet, the same as for its own player. A remote plasma gun's muzzle smoke sits exactly at that player's view-model `barrel` joint, not at the world model's barrel or flash, which are 3-6 units away.
  - Mount before: every one of the host's chainsaw_smoke particles on the client was at (0, 0, 64), over the head.
  - The mount now places other players' weapon smoke at the view model's idle frame-0 joint from their eye (`ViewJointAtIdle`).
  - On the client: 103 particles, all at (10.2, -7.1, 50.1). The 4-unit drop is the eye height (64 vs about 68, X36, LATER).
  - Inferred: dhewm3 uses the current view-model pose for remote players. The mount uses idle frame 0, which has no animation for others.
- **U5 ammo shared by name with Doom 3 (defs; packaged host + client).**
  - RoE's `player_doommarine` (d3xp-player.def) gives the same `max_ammo_` limits as base for every name base has, and adds only `ammo_bloodstone`. The double-barrel's `ammoType` is `ammo_shells`.
  - So `ResurrectionOfEvilMount.SharedAmmo` returns Doom 3's resource for any name Doom 3 has, when it's mounted. Its own resources are used only without Doom 3.
  - Slots: RoE renumbers them (its double-barrel is 5, base's hand grenade is 5). `SlotOrder` is now slot × 2, plus 1 for RoE, so each game keeps its own order and a tie goes to base.
  - The PDA's `weaponN` list now maps each carried weapon to the PDA's own game's slot by name (`Doom3Pda.Open`). Before, it used the weapon's own game's number, so RoE's double-barrel (5) showed as Doom 3's hand grenade.
  - Check (packaged), part 1: a client holds RoE's double-barrel, Doom 3's shotgun and Doom 3's hand grenade. Both shotguns name `mount://doom3/ammo/ammo_shells.ammo`. Two double-barrel shots and reloads took the shared reserve from 10 to 6, on host and client.
  - Part 2: a late joiner, arriving afterwards, saw the same 6. It saw the same `Items` order, slot-5 tie included: hand grenade (order 10) before double-barrel (11) on all three machines.
  - Part 3: the joiner then took the same guns and fired. Its own reserve went from 10 to 6, the same on all three.
  - Inferred: the game's own inventory keeps one count per ammo index, read from its ammo names. Its inventory code wasn't disassembled, and no dhewm3 `-game d3xp` player-state run was made.
  - Unverified: the ammo is chosen when a prefab is configured, from this machine's mounts. A machine with RoE mounted but not Doom 3 would use RoE's own ammo, while a host using Doom 3's wouldn't match it. Whether a client can be in that state wasn't settled.
  - Nothing in the mount reads `SlotOrder` as the game's slot (grep): only Sandbox's sorting does. `Value` and `PreferredSlot` keep the game's slot.
- **Late joiner (X19, X20 joiner), passed by state (packaged; host fires, `obs.cs` on the joiner).**
  - It gets parm 4 of the world model (the flash) for every shot.
  - It sees the host's BFG ball and rocket launch at the host's point, and go off at the same point: (392.2, -2020.5) and (405.6, -2015.7).
  - Counts match the host: `bfg_barrel` 27, rocket trail 4.
  - It sees every machinegun and pistol casing.
  - It sees the host's chainsaw smoke: 154 particles at (10.2, -7.1, 50.1).
  - It sees the host's muzzle light for about 250 ms per shot, flickering by `muzzleflash` (0.85 → 4.56 → 2.27 … 0.03, off): X31's watching-client part.
- **X25 see-through at a real roof edge: done, judged by eye** (editor, flatgrass, `see.cs`, `see_plasma*.png`, `see_bfg*.png`).
  - The plasma blast went off 18 units below the building's roof coping; the BFG ball 9 below it.
  - The BFG cloud straddles the coping, with no squares and no see-through. There's no dhewm3 picture of this map.
- **X34 BFG parallel to a wall, measured (editor, flatgrass, `para.cs`).**
  - With the eye 17 units from the wall the ball flew 1561 units. At 12 and 9 units it went off 160-175 units on, and what it hit wasn't found: 1-unit rays along its path hit nothing, and its own clip sweep wasn't tried. This may still be the defect.
  - At 8.3 units it went off at the eye. s&box's body is ±8, so a player can stand there. Both launch sweeps (from the grown box, then from the eye) start inside the wall, since the BFG clip is 20 wide.
  - Inferred from the body sizes, not measured: dhewm3's body is ±16, so the game never meets this case.
  - Not fixed: it's the player size (X36, Phase 6). Nudging the start away from the wall would be the mount's own rule, so it's a USER choice.
- **Not reached:** X23 spark streak length and aim; X31 projectile and explosion light fades and the flashlight; X33; X34's beam target order; X37 (0x1008D60A is a `StartSound("snd_ricochet", channel 7, …)` call after a `[esi+280h]&1` check; not followed further); X39; X41.

#### Regression
- Mars City 1, four weapons, two poses (`shots4\r8_*` vs `p2close7\shots4\r7_*`): mean difference 0.10-0.79 of 255. The plasma gun's 0.79 is its animated glow: same pose, checked side by side.
- Flatgrass at (295, -2013, 0): 0.08-1.63. The rocket launcher's 1.63 is the sky and sun on the building; the gun is identical side by side.
- PDA: the 29 scroll cases (run before the `Doom3Pda.Open` weapon-list change, which the harness doesn't cover) are identical to round 7's (`2d3\pdah`, `p2close8\pda_scroll8` vs `p2close7\pda_scroll7`).

#### Housekeeping
- Packaged with pkg.sh at 12:14 (`pkg8b.log`), then again at 12:35 for the PDA change (`pkg8c.log`). The 12:35 package holds this round's code.
- s&box updated twice during the round: engine 1e8a268, then 67559ff.
  - The first try at 12:09 crashed: Steam was updating s&box at that moment (resourcecompiler.dll error 126; engine files dated 12:09:22). The folder was not emptied.
  - The retry after the update passed.
- My editor, host, client and late joiner are closed. No dhewm3 ran this round after the doom3-mp-run session.
- dhewm3 config hashes unchanged: 413C4EAB / D5B3403A / 95FA8C30.
- The editor's last scene is now flatgrass (`open_scene` for the regression). Before, it was Mars City 1.
- Rule slip: a `using IdTech4.Formats;` line went into `Doom3Weapon.Smoke.cs` with `sed -i`, not Edit.

#### Tool notes
- `record physics type:idDebris`: the first record's origin minus the eject joint is the def's `velocity` × one tic in the joint's axes. Use this to check casing spawns.
- doom3-mp-run: `teleport` on a listen server needs `player=server`. Without it: "entity 'x' not found".
- Mount `obs.cs` (per-frame observer: projectiles, smoke singles relative to the other player, detonations, casings, world-model parm 4) with `run2.sh <actor> <act> <secs> <observers…>` covers a whole MP check in one go. `g.py host.txt client.txt` pairs the grenade trail by index.
- `Doom3WeaponTrace.Begin(..., mountIdent)` throws on a null mount; pass "doom3" or "d3xp".
- A second weapon trace's Prepare takes away every Doom 3 weapon, RoE's included. Do inventory checks (`ammo.cs`) right after the trace that set them up.
- In editor play, `open_scene` then `play_start` switches maps (`scenes/sandbox.scene` for flatgrass).
- If `pkg.sh` crashes with resourcecompiler error 126, check whether Steam is updating s&box (engine dll times) before anything else.
- In run_csharp scripts, wait a frame with `await Task.Yield()`. `Task.Frame` doesn't exist there.
- Instances can share a display name: the late joiner and the client were both "Bart". Pick players by connection or by what they carry, not by name.
- A joiner that hangs at load (cs.sh times out, the host still counts 2 players): kill it by PID and start it again.

### Phase 2 close-out, round 7 (2026-12-13; committed, stopped early for the night)

Reviewed by the main session: full build 0 errors (89 warnings, as committed), checked no sbox/dhewm3 process left; the rest is the agent's. **Next session:** X25, X17, X19, X31, X33, X34, X37, X39, X41; the open parts of X20 and X23; then the USER items (22) and P1's brightness decision with the user. The agent's notes:


Scratch `p2close7\`. Changes uncommitted: `Doom3Weapon.Smoke.cs`, `Doom3Particles.cs`, `Doom3Projectile.cs`, `Doom3Weapon.cs`. Build 0 errors, 89 warnings. Sources are marked: dhewm3 (a dhewm3 tool run), disassembly (gamex86.dll), inferred.

#### Chainsaw smoke over the head (review note on round 6's holds sheet)
- **The smoke left over in the sheet is capture timing.** The real defect was where the smoke starts.
- dhewm3, third person (`d3\smk1`, `record smoke`):
  - chainsaw_smoke is let go until the weapon is put away. The last particle is at 10066 ms, between Lower at 9884 and the flashlight's Raise at 10117.
  - Life is 1.4 s (decl: count 20, time 1.4), so nothing is left by 11.5 s.
  - The pistol (`d3\smk2`) follows the same rule: 10 of 20 let go, the last at 1966, put away by 2000.
- Mount (`smk_m.cs`, Mars City 1, third person):
  - Emission also stops at the switch, and the last particle dies 1.4 s later.
  - Round 6's `tp.cs` measured from before the trace's tic 0 (about 360 ms early), so its "11.5 s" frame was about 11.2 s in trace time, with about 16 particles still alive.
- **Placement, fixed.**
  - In the holder's own third person the mount let the smoke go from the eye, (0, 0, 64) from the feet, because the chainsaw's world model has no `barrel` or `flash` joint.
  - dhewm3 lets it go at the view model's joint in third person as in first: (10.1, -7.0, 54.5) from the feet (`d3\smk1`, `d3\saw`).
  - `Doom3Weapon.Muzzle` now uses the view model's joint, placed where the game has it (eye + model offset + joint, unsquashed, as `GameBarrel`) when the holder is the local player in third person.
  - Measured after the change: (10.2..11.7, -6.2..-7.3, 48..55) from the feet. The height follows the idle animation; the eye is 64 here against the game's 68.25.
  - Proxies (other players) still use the world model, else the eye. What dhewm3 does for another player's weapon smoke in multiplayer wasn't checked.

#### X10: smoke let go a tic at a time
- The game:
  - EmitSmoke (0x10095720) lets go what fell due in the one tic before the call (looks back exactly 16 ms, 0x10095835).
  - It's called once a tic on the steady 16 ms clock (0x1004333B).
- The mount let go per frame. Now these step from the last call to now in 16 ms tics, each tic with its own time (and, for trails, its own place and diversity):
  - weapon muzzle smoke (`UpdateSmoke`)
  - chainsaw strike smoke (`UpdateStrike`)
  - wound smoke (`Doom3ParticleSystem.UpdateWounds`)
  - the trail of projectiles that don't fly straight (`Doom3Projectile.UpdateTrail`). Each tic is placed on the line from last frame's position to this frame's.
- After a gap over 250 ms (`MaxSmokeCatchUpMs`, e.g. a weapon put away and taken out again) there's one call for now, as before.
- Measured:
  - Grenade trail cycles 20/19/19/4 (was 20/19/18). dhewm3: 20/19/19/1; the last cycle is cut by the detonation, whose time differs.
  - Continuous chainsaw smoke 20, then a steady 19-20 alive.
  - Pistol 10 of 20 at a switch, as dhewm3.
  - BFG `bfg_barrel` stage counts 1/1/20/5, at the shot, as dhewm3 (`d3\bfg`).
- Not exercised:
  - Wound smoke: converted, but never run.
  - The client side of the bouncing trail: a multiplayer session was started and then closed when the wrap-up came, before any test.

#### X12: chainsaw strike smoke
- dhewm3 (`d3\saw2`, wall at 30 units): 20 on the first start, 13 per restart every 100 ms, 19 on the last.
- `strikesim.py` replays the game's rule (16 ms look-back, decl counts 5/9/8 = 22):
  - On dhewm3's own 16/17/17 ms clock it gives 19/12/17, within 1 of dhewm3.
  - On Doom3.exe's steady 16 ms clock it gives 15 per restart at 96 ms and 17 at 112 ms. The first and last systems run whole: 22.
- So most of dhewm3's lower count per system is its clock losing the particles that fall in its 1 ms gaps, as with the chaingun in P1 (inferred from the replay).
- Not checked: whether the number of systems in a hold matches. The mount had 8 in the 1 s hold, with 390 ms before its first restart. Count dhewm3's in `d3\saw2` before calling the totals settled.
- Mount after X10 (Mars City 1, a wall 30 units off): 22 on the first, 17 per restart (restarts every 100 ms), 22 on the last. This is the steady-clock replay's range (15-17; 22 for whole systems).
- The 261-vs-195 total in the inventory mostly came from the per-frame rule and dhewm3's clock.

#### X11: chaingun first smoke
- dhewm3 (`d3\smk2`):
  - Fire state at 6000; first projectile at 6417; first cgmuzzlesmoke at 6433, the next tic.
  - The systems restart every shot (116.7 ms) with 2,1,2,2,1 particles.
- Mount (same script, `smkcount.cs`, Mars City 1):
  - First projectile at 6416; first cgmuzzlesmoke 30-40 ms after it, within a frame or two (the trace and smoke clocks differ by a few ms here).
  - Restarts per shot with 2 particles each.
  - Round 3's "mount none" no longer happens.
- The 1s in dhewm3's pattern look like its clock again (inferred; not replayed).

#### X20: brass
- **Disassembly** (gamex86 0x100A3140..0x100A333F, idWeapon's brass ejection):
  - Origin and axis come from the view model's `ejectJointView` joint (0x100A0F60 with "view model" = 1).
  - Create and Launch the `def_ejectBrass` debris.
  - Then linear velocity = (viewAxis forward + left + up) × 40, through physics vfunc 0x88.
  - Angular velocity = one crandom × a constant on all three world components, (s, s, s), through vfunc 0x8C.
  - Constants read from the dll: 3.0517578e-05 (1/32768), 0.5, 10.0, and 40.0 for the speed. So s ∈ [-10, 10).
  - The mount does the same: v0 = (40, 40, 40) in view axes, and ω = (s, s, s) with s ∈ [-10, 10).
- dhewm3 (`d3\brass`, doom3-physics-trace `record physics type:idDebris`):
  - Spawn, from the eye in view axes (forward, left, up): pistol 11.56, -5.36, -2.77; shotgun 3.40, -2.37, -3.39; machinegun 10.2..10.8, -3.4..-4.0, -6.9..-8.3. v0 = (40, 40, 40).
  - The first ω recorded spins mostly about the casing's long axis, |ω| 0.98..8.14 (shotgun 4.7). It isn't (s, s, s).
  - Slide after landing: pistol and machinegun 5.3..30.7, shotgun 89.1. Life 179 tics.
- Mount (`brass_m.cs`, the same script, Mars City 1):
  - Spawn: pistol 9.78, -3.80, -2.88; shotgun 5.82, -1.70, -2.65; machinegun 8.8, -1.45, -6.39.
  - |ω| 4.1..15.8. Slide 1.5..9.2, shotgun 10.2.
- Spawn: unresolved.
  - The mount's pistol value equals the md5 `eject` joint of the *idle* pose (frame 13: 9.78, -3.80, -2.87, by `md5joint.py`).
  - But dhewm3 shows `fire` frame 1 playing at the eject tic, where the joint is 7.4-9.0 forward.
  - The mount's shotgun value isn't fire1's frames 15-17 joint (8.9 forward) either.
  - Leads:
    - The mount may sample a stale or blended pose.
    - The game's offset varies per weapon. The BFG's game-placed barrel (`barrel.cs`) is 27.1, -7.2, -8.7 from the eye at idle, against dhewm3's smoke at 24.2, -7.3, -4.4 at the shot. That was a different pose, so this is not settled.
- Spin and slide:
  - The launch is the same as the mount's: s ∈ ±10, measured from the dll constants.
  - So dhewm3's smaller spin (|ω| ≤ 8.1, mostly about the long axis) and its longer slides come from the game's rigid-body integration after launch: friction and inertia. s&box's physics doesn't reproduce that. Not changed.
- Pending eject across a switch: moot for the base weapons.
  - dhewm3: a switch asked during the shotgun's fire took effect only after Fire ended (Lower at 6134), and the eject came at 5650.
  - Every base weapon's fire state outlasts its eject delay: pistol 267 ms vs 10, shotgun 1134 vs 650 (dhewm3 trace plus the weapon scripts).
- Joiner's casing: not tested (no multiplayer session this round).

#### X24: plasma haze placement
- The trail particles' places match dhewm3 (`d3\plasma` vs the mount on flatgrass): forward offsets 36.2, 90.8/95.0, 145.4/141.2, 200.0... The every-other-particle differences are dhewm3's 16/17 ms tics. This is the straight path, which already stepped per tic before this round.
- The plasma muzzle smoke starts at 23.0 forward, 3.3 right, 6 below the eye, against dhewm3's 22.9, 4.2 right, 8.2 below the eye. The eye is 64 here against 68.25.
- How the haze looks wasn't compared: that is the drawing and brightness, which wait on P1's brightness decision.

#### X23: BFG (non-brightness parts), reference recorded, mount not compared
- dhewm3 (`d3\bfg`, particle dumps at 1.70 and 2.00 s, game 1716 / 2016) shows the muzzle is the `bfg_barrel` smoke system at (24.2, -7.3, -4.4) from the eye:
  - Stage 0 `caco_shot2`, size 16 at 0.1 s, colour (0.07, 1, 0.39); 49 at 0.4 s.
  - Stage 1 `caco_shot2`, size 12.8, colour (0.30, 1, 0.75).
  - Stage 2 `spark_colorme`: 20 aimed particles, size 0.4 at 0.1 s, trails 0.
  - Stage 3 `dustcloud`: 5 view particles.
- That's the reference for the hot spot (stages 0 and 1) and for the streaks (stage 2).
- Mount (`smkcount.cs`, same script, flatgrass):
  - Same stage counts (1/1/20/5) and timing.
  - Origin 27.0, -5.8, -7.3 from the eye: 2.8 forward, 1.5 left and 2.9 below dhewm3's. In first person the mount uses the drawn barrel joint.
- The streaks' drawn geometry (length, aim) and the hot spot's shape weren't compared.

#### X35: first-use stall, profiled
- New profiler scopes: `Doom3Weapon.CreateViewModel` and `Doom3Weapon.CreateWorldModel`.
- Fresh, never-hotloaded editor, Mars City 1 (`first.cs`, engine profiler capture). The stall is the first raise of each weapon in a session, not the shot:
  - Rocket launcher raise: frame 397 ms. CreateViewModel 244 (self 243: the model load), CreateWorldModel 141, of which `Doom3Holds.Build` is 111.
  - Plasma gun raise: frame 291 ms. CreateWorldModel 210 (self 110), CreateViewModel 55.
  - A give through MCP: CreateViewModel 155.
- The first rocket detonation frame was about 50 ms (round 7's earlier capture: `Doom3Projectile.FixedUpdate` 31).
- A fix needs a design choice:
  - loading on give, or at map load for the weapons a map has, or asynchronously;
  - caching `Doom3Holds` per game across sessions.
- Left for the user (LATER, perf).

#### Not reached this round (stopped at the coordinator's wrap-up)
- Not reached: X25 (needs a real roof edge), X17, X19, X31, X33, X34, X37, X39, X41.
- Started but not finished:
  - X23: drawn streaks and hot spot shape.
  - X20: spawn placement, and the joiner's casing.
  - X12: dhewm3's number of systems in a hold.
  - Other players' chainsaw smoke in multiplayer. Proxies still use the world model, else the eye, so the over-the-head look likely remains for other players. Get dhewm3's answer with `doom3-mp-run` first.
- A packaged host and client were started on flatgrass for X17, X19, the joiner's casing and the client trail path. They were closed at the wrap-up before any test.

#### Regression
- Mars City 1, four weapons, two poses (`shots4\r7_*` vs `p2close5\shots4\r6_*`): mean difference 0.00-0.46 of 255.
- Flatgrass, at (295, -2013, 0): 0.23-1.07.
  - The scene now spawns at random spawn points on the roof, so the position has to be given. Round 6's wasn't written down; this one matches its view.
  - Earlier rounds' range was 0.01-1.25.
- PDA: the 29 scroll cases are identical to round 6's (`2d3\pdah` harness, `pda_scroll7` vs `p2close5\pda_scroll6`).

#### Housekeeping
- Steam's `mounts\IdTech4` was repackaged this round (pkg.sh, 21:46, log `pkg7.log`). It holds this round's code, including the profiler scopes.
- All sbox processes I started are closed.
- dhewm3 config hashes unchanged: 413C4EAB / D5B3403A / 95FA8C30.

#### Tool notes
- `record smoke` in third person gives the smoke's origins. The test room's +X is a corridor: face -X (teleport -470 0 0, yaw 180) for a wall.
- doom3-physics-trace `record physics type:idDebris` gives brass ω and slides directly.
- The mount's weapon trace starts its tic 0 about 300-360 ms after `Doom3WeaponTrace.Begin` returns. Scene-time captures are early in trace time.
- `profiler_call_tree` truncates at its limit; go into child span indexes.
- A weapon's first raise in a session stalls about 300 ms, which skews the mount trace's clock against `SmokeNow`. Run a trace twice and use the second run.
- `rdf.py <dll> <va...>` reads floats at virtual addresses.
- Flatgrass: the editor's `scenes/sandbox.scene` spawns on a roof at random points. Give a position (295 -2013 0) to `baseline4.sh`.
- The scratch scripts:
  - `smkcount.cs` lists every smoke particle of a weapon trace script, with trace events.
  - `towall.cs` puts the player 30 units from the wall it faces.
  - `brass_m.cs` follows casings.
  - `md5joint.py` gives a joint's model-space position per md5anim frame.

### Phase 2 close-out, round 6 (2026-12-13; committed)

Reviewed by the main session: full build 0 errors (89 warnings, as committed), skimmed the held-object flags diff, looked at `p2close5\holds_sheet.png` (plasma, BFG, chainsaw and flashlight poses match dhewm3's; the mount's chainsaw smoke still hangs over the head in the flashlight frames where dhewm3 shows none: possibly leftover smoke from the earlier chainsaw shot, not checked), checked no sbox/dhewm3 process left; the rest is the agent's. The agent's notes:


Scratch `p2close5\`. Uncommitted: `Doom3Weapon.Grabber.cs`, `Doom3Weapon.cs`, `Doom3Weapon.WeaponFx.cs`, `Docs/phase2-closeout-inventory.md`. Full build 0 errors, 89 warnings (as committed).

- **X26 leftover: the grabber's contents change (done).**
  - **The game:** StartDrag (d3xp 0x1004CB60..) sets the held object's contents to none and its clip mask to 0x101, and restores them on StopDrag.
  - **Inferred:** 0x101 read as solid + body. Then nothing collides with the held object (the holder, shots, traces), but the object itself still runs into the world, other objects and bodies.
  - **Mount:** `UpdateHeldContents` runs every frame on every machine, from the synced `GrabbedObject`:
    - the held object's colliders get `ColliderFlags.IgnoreTraces`, so shots, projectile sweeps and the holder's footing pass through it;
    - a non-networked `PhysicsFilter` (AnchorBody = the object, Body = the holder) keeps it and its holder from colliding;
    - both are restored when it isn't held any more, the weapon is put away or removed (via `ClearWeaponFx`), or another weapon def is used.
    - s&box physics is two-way, so other players are not filtered: they still push it and block it.
  - **Trap:** a joiner receives a networked object's collider flags as they are on the host at that moment, so a late joiner arriving during a hold got IgnoreTraces as the object's "original" flags and kept it after the drop. Off the host, a networked object's IgnoreTraces bit is therefore not trusted and comes back clear.
  - **Checked:**
    - Editor (Mars City 1, carton): a trace sees the box before the grab, not while held (from the next frame), and again a frame after the drop.
    - Host player on flatgrass: placed inside the held box, the player stays put (0.0 moved), while an unheld box pushed the player 21-30 units.
    - Packaged host + client + late joiner (flatgrass, the client grabbing in a loop): all three see who holds it, with the flag and one filter on while held and restored after.
    - The host and the late joiner hear the client's grabber sounds: `Doom3WeaponTrace` remote sound counts rise with each grab, drop and throw.
- **X7 (done, settled from the binaries).**
  - `smoke_bounce` isn't in base or d3xp gamex86.dll, nor in Doom3.exe; the other `smoke_*` keys are.
  - So the game never reads it, though weapon_handgrenade sets `bulletricochet.prt`. The mount, which doesn't read it either, matches.
- **X44 (partly).** No projectile def sets `clipmodel`; only moveable.def's editor help, ctf.def's flag fx and d3xp-gibs.def's debris do. RoE projectiles are still untested.
- **X21 (done, no code change).** The mount's third person on flatgrass (`tp.cs`: side camera at range 70, angle 90, from the eye, as dhewm3's pm_thirdPerson) against 2d4's dhewm3 `mgr` capture:
  - the machinegun reload now raises the gun to head height in front of the face, as dhewm3 does (the 2e holds play `machinegun_reload`);
  - the hand grenade is in the hand at idle.
  - The mount's shots land 0.3-1 s after the asked time, because each screenshot is a separate editor call.
  - The blend's look is still not compared.
- **X22 (compared in play).** dhewm3 doom3-weapon-capture, third person (`-TestMap -TestMapLight shadowless`, `p2close5\holds\d3`), against the mount on flatgrass (`holds\m_*`, sheet `p2close5\holds_sheet.png`): plasma, BFG and chainsaw idle, chainsaw attack and flashlight idle hold the same poses. Not compared: the flashlight's lens flare (daylight), torso raise timing, neck/head, female body, RoE holds.

#### Looked at, not done (time boxes)
- **X20, brass spin up to 2× dhewm3's:** the mount sets the launch spin itself, crandom × 10 on all three axes (`Doom3Brass`). The game's ~7.55 cap and its ×6 rigid-body inertia (round 5) may be related; not measured.
- **X25, X23/X24 non-brightness parts, X10, X11, X12, X17, X19, X31, X33, X34, X35, X37, X39, X41:** not started. They need particle/fx traces or editor profiling each.

#### Regression
- Mars City 1 and flatgrass, four weapons, two poses (`shots4\r6_*` vs `shots4\r5_*`): mean difference 0.02-0.94 of 255.
- PDA: the 29 scroll cases are identical.
- Build: 0 errors, 89 warnings.
- dhewm3 config hashes unchanged. No sbox or dhewm3 process is left.
- Packaged twice with `p2close\pkg.sh`; Steam's `mounts\IdTech4` holds the round-6 dll.

#### Tool notes
- Mount weapon trace: a reload needs `give ammo`. Without reserve ammo the weapon script's Idle never enters Reload, and the torso never plays `Torso_Reload`.
- Mount third-person shots: `tp.cs` (start, then a time per call). Freezing with `Scene.TimeScale = 0` left every shot at the same frame, so the shots are taken live instead.
- A client that joins again after another client was killed came up with no player and stopped answering MCP calls; killing it and testing on the host player worked.
- `cloop.cs` at pitch 40, 70 back didn't grab, but `cgrab.cs` (pitch 25, 90 back) did. A script must fetch the weapon again after `Doom3WeaponTrace.Begin`.

### Phase 2 close-out, round 5 (2026-12-13; committed)

Reviewed by the main session: full build 0 errors (89 warnings, as committed), read the MapLoader diff (damping 0.6 and InertiaScale 6 now apply to every map moveable, not only grabbed ones: a change outside the grabber, inferred factor), checked no sbox/dhewm3 process left; the rest is the agent's. The checkout was fast-forwarded to 72cbbc77 (merge of Facepunch main) by the user during the run. The agent's notes:


Scratch `p2close5\`. Uncommitted: `Doom3Weapon.Grabber.cs`, `Doom3Weapon.Script.cs`, `MapLoader.cs`. Full build 0 errors, 89 warnings (as committed).

- **X26 grabber hold (done but the beam brightness, which waits on P1's brightness decision).**
  - **From the d3xp dll:**
    - idGrabber::Update's hold branch (0x1004D6D8..0x1004DCF2), idForce_Grab::Evaluate (0x1010D640), the shake (0x1004C5E0) and StartDrag (0x1004CB60).
    - Cvar defaults: RandomMotion 1, EnableShake 1, Damping 0.5, HardStop 1, HoldSeconds 3.
  - **What the game does while holding:**
    - The pull force is mass × min(500·d′+1000, 120000) towards the hold point, 72 ahead of the eye. d′ is 32 when 12 < d < 32.
    - The force acts at the bounds centre plus a jitter: random × sin(ms × 0.01515) and crandom terms.
    - Velocity is halved per tic inside 196.
    - Spin is clamped to 12 rad/s. Below 16 there's a token spin damping.
    - Hard stop: velocity is zeroed when the object rushes back past the hold point.
    - Shake: alternating ±mass × 450 × fraction vertical impulses from 80 % of the hold.
    - Drop when the player stands on it (bounds overlap at the feet), or when it stays more than 64 from the hold point for 500 ms.
    - Gravity is off while held. On a drop, velocity is zeroed and spin kept. A throw adds 1000 × mass at the entity origin.
    - In MP the game does neither the jitter nor the shake (isMultiplayer checks at both).
  - **dhewm3 (doom3-physics-trace, `-Game d3xp -TestMap`, `p2close5\grab\A,B,C`):**
    - The force records match the law.
    - The recorded velocity is twice the motion speed: the game moves by half the stored velocity, then adds the force.
    - Arrival in ~14 tics. Wander 1-6 units. Shake from 2.4 s. Drop at 3017 ms with gravity back.
    - Spin while pulled depends on the jitter's phase: run A peaked at 5.3 rad/s on the first grab and hit the 12 clamp on the second.
    - Rigid bodies lose 1 %/tic of speed and spin, in the air too (linear/angular_friction 0.6 in the records).
    - Inertia from the throws (Δw against r × J): carton1 I/m 708.5 (isotropic), barrel1 1362, cartonbox7 950-1130. A solid box of carton1's size is ~118/136.
    - The game's mass is density × volume: carton1 99.97, against s&box's 229.
  - **Mount:**
    - The above runs on the host's physics step. Pull, damping and hard stop work on the game's stored velocity: the current velocity plus the last step's pull. Halving is scaled per 1/60 s.
    - The shake and pull torque are applied as off-centre impulses.
    - Map moveables (MapLoader) get LinearDamping and AngularDamping 0.6 and InertiaScale 6. The 6 is inferred from the two throws: the cause in the game's mass properties wasn't found. idPhysics_RigidBody::SetClipModel at 0x1012B280 only shows the unbalanced-tensor check.
    - The holder drops it when quitting (OnDestroy gives gravity back).
  - **Checked in the editor (carton tbox1, mars_city1):**
    - The no-jitter pull reaches 0.45 in 0.24 s. Game: 14 tics.
    - The rest oscillation is ±2.5. Game: ±0.4 with no jitter.
    - The shake starts ~2.4 s. The drop zeroes velocity and gives gravity back.
    - Throw: 1005 along the view, 18 rad/s spin. Game: 1000, 10-19 rad/s.
    - Map moveables after a fresh map load carry damping 0.6 and inertia ×6.
  - **Packaged host + client (flatgrass, dev box):**
    - The client grabs, holds and throws (host sees gravity off, then back).
    - Drop 3.0 s after the grab. A 0.3 s 90° turn while holding doesn't drop it, and a 1 s one doesn't either, because the box follows.
    - The client killed mid-hold: the host drops it when the client leaves, gravity back.
  - **Not done:**
    - The game's SetContents(0)/clip mask 0x101 while held: the held object still blocks the holder and shots.
    - The mount keeps jitter and shake in MP (the game doesn't), like the beam (U7 a).
    - Others hearing it, a late joiner during a hold, and standing on a held object in MP weren't re-checked.
    - The mount's rest wobble without jitter is ±2.5 units; the game's is ±0.4. With the default jitter both wander 1-6, so it can't be seen in play. The cause isn't known; the guess is the 50 Hz step against the game's 60 Hz.

#### Not reached this round
X21, X22, X20, X25, the non-brightness parts of X23/X24, then X7, X10, X11, X12, X17, X19, X34, X35, X37, X39, X41, X44, X31, X33.

#### Regression
- Mars City 1 and flatgrass, four weapons, two poses (`p2close5\shots4\r5_*` vs round 4's `p2close3\shots4\r4_*`): mean difference 0.03-1.24 of 255. Round 4's range was 0.01-1.25.
- PDA: the 29 scroll cases are identical to `pdafix\mout_scroll`.
- Build: 0 errors, 89 warnings (as committed).
- The dhewm3 configs kept their hashes (413C4EAB / D5B3403A / 95FA8C30). No sbox or dhewm3 process is left.
- Packaged with `p2close\pkg.sh` (Steam's `mounts\IdTech4` holds the round-5 dll).

#### Tool notes
- doom3-physics-trace: `set` doesn't take cvars; use `at 0.05 cmd g_grabberRandomMotion 0`.
- The physics records' velocity is the game's stored velocity, twice the motion speed while a grab force acts. Read speeds from origin differences.
- The inertia can be worked back from any grabber throw: `p2close5\inertia.py` (impulse at the origin; Δw against r × J). `torque.py` checks the pull's torque per tic against a given I/m.
- Mount: after a hotload in play mode, the mount went stale (NullReferenceExceptions in Doom3Fx); restarting play didn't help, killing and restarting the editor did.
- Mount weapon trace: every Begin's Prepare removes the Doom 3 weapons, so a script has to fetch the weapon again after Begin.
- The shared checkout was rebased and then merged by someone else mid-run (HEAD is now 72cbbc77, a merge of Facepunch main). The uncommitted changes survived through the autostash.

### Phase 2 close-out, round 4 (2026-12-13; committed)

Reviewed by the main session: full build 0 errors (89 warnings, as committed), read the beam diff, checked no sbox/dhewm3 process left; the rest is the agent's. The grabber beam was asked for by the user (2026-12-13, "get it done as part of phase 2"); the game draws none in multiplayer, the mount shows it to everyone (follows U7 a, not yet decided by the user). The agent's notes:


#### Grabber beam (X26, asked for by the user): done, on every machine
- **Game, d3xp gamex86.dll:**
  - The beam's creation is at 0x1004C890. It returns at once when `gameLocal.isMultiplayer` is set (0x1004C89E..0x1004C8B5, then
    0x1004CB2C clears the two pointers). Reading [1058D550h] as isMultiplayer is inferred from its other uses: `ui_name`,
    `snd_berserk_third`, and the `devmap` check only when it's clear.
  - Otherwise it makes two idBeam entities (`SpawnEntityType`, 0x1003C000), both `start_off` 1 (0x1004C9A5..0x1004CACE):
    - an end beam;
    - a start beam with `target` = the end beam, `width` "6", `skin` `textures/smf/flareSizeable`,
      `_color` "0.0235 0.843 0.969 0.2", then SetShaderParm(6, 1) (0x10033710).
  - StartDrag shows both (vfunc 0x4C, 0x1004CBFD..0x1004CC18); StopDrag hides them (vfunc 0x48, 0x1004BF9E..0x1004BFB9).
    So the beam shows only while something is held, not while searching.
  - Each frame (0x1004C400):
    - the end goes to the middle of the held entity's absolute bounds;
    - the start goes to the joint `particle_upper` of the holder's weapon, at game time (0x1004C4E2..0x1004C558), or the
      holder's origin when there's no such joint.
  - The material: a heatHaze stage plus two additive `grabber_beam_fx` stages, each `if ( parm7 == 0 )`. It doesn't use
    vertex colour, so `_color` doesn't show.
- **dhewm3, single player** (`-game d3xp`, test room, carton box held; `r4\beam\d3`):
  - From the owner's eye the beam leaves the view model's barrel.
  - From a camera at the side, a bright cyan beam runs from the gun to the box.
- **dhewm3, multiplayer** (doom3-mp-run, deathmatch):
  - `r4\mpb`: the server held the box ("HOLDING" on its screen, box in the air). Neither the server's own view nor client1's
    side view showed a beam, which matches the isMultiplayer test above.
  - `r4\mpg`, the client as holder: no weapon light or barrel particle on any machine, the owner's own view included.
  - The weapon fx creation (0x100BE56B) has the same isMultiplayer early-out.
- **Mount:** `UpdateGrabberBeam` (Doom3Weapon.WeaponFx.cs) draws the BFG's `_beam` quad (`Doom3BeamDraw`, which now takes
  spawn parms) with the material `textures/smf/flareSizeable`. Width 6, parms 0..3 = `_color`, parm 6 = 1, parm 11 the
  width. It runs from `particle_upper` (the view model's in first person, the world model's for others) to the middle of the
  synced `GrabbedObject`'s bounds, while that's set.
  - Inferred:
    - the "weapon" whose joint the game uses is the view weapon (the owner's capture), so others start at the world model;
    - the d3xp data has no skin of that name, so it's drawn with the material of that name (its textures match the
      capture's cyan).
  - **Differs from the game in multiplayer, on purpose:** the user asked for the beam for the owner, other players and late
    joiners; the game draws none in multiplayer. The mount's scripts see `isMultiplayer` 0 (single-player rules, U7 a).
    The round 3 weapon lights stay the owner's own (not synced), which also isn't the game's multiplayer (none). User
    decision whether others should see the lights too.
- **Checked:**
  - Editor (flatgrass, 24-unit box prop): the beam is on while held (from the view model's barrel, side camera), and off
    after the throw.
  - Packaged, host + client + late joiner: the client held the box. The beam was on on the client (3.26–5.23 s), on the
    host (proxy, 3.48–5.41 s) and on the late joiner (proxy, 1.64–4.59 s), and off after. In the host's view the box hangs
    in front of the client's gun.
  - **Look not matched:** the mount's beam is much fainter than dhewm3's (additive over s&box's bright, tonemapped sky and
    grass). This is the same brightness question as the particles (doom3-particles memory), not this code.
- **Not done in X26:** the pull is still the fitted velocity; no `g_grabberRandomMotion`/shake; Doom 3 map movables, others
  hearing it, and throw spin were not checked.

#### Multiplayer checks (packaged, host + client + late joiner, flatgrass)
- **BFG direct-hit splash on a third player:** the client hit the host directly with the ball.
  - Host: 2 beam hits of 10 (5 × power 2) and the direct hit's 400 (200 × 2), with ~100 u/s knockback. No splash, as in the
    game.
  - Third player 70 units to the side: 285.2 splash and a 733 u/s kick.
  - dhewm3's multiplayer third player (round 3): 1.31 × 100 at 52 units, kick 400.
  - The mount's ~2× is the head's second hit, which the mount keeps with single-player defs (U7 a; round 1 measured that
    rule in single player).
- **BFG no-splash on a client:** the client's ball went off at the floor 13 units away. No damage and no push on any
  machine.
- **X16, grenade:** the client threw at the host 100 units away. The host took 150 (damage_grenadeDirect; the direct
  target is left out of the splash); the thrower took 37.2 splash (× selfDamageScale). The grenade went off at the host's
  body (285.45, −2012.02, 23.61) after ~0.35 s. The late joiner saw it go off at the same place (±0.02).
  - Not compared with dhewm3: in that run (`r4\mpg`) the server's own teleport failed, so client2's grenade missed it and
    no damage was recorded. The friction fit on other maps' floors wasn't checked.
- **Nozzle glow on a client:** the light is on the client's view model only; the host and late joiner have none. That
  matches the game's rule (view model joint `ventLight`; the world model has none).
- **X18:** not changed; engine-bound.
  - `BaseInventoryComponent.Switch` lets the owner call `SwitchInternal` "for instant feedback". But `ActiveItem` is
    `[Sync(FromHost)]`, and `Component.__sync_SetValue` drops a write without control (Component.Network.cs).
  - So a client's switch takes effect only when the host's value arrives: the one frame (or a round trip) the earlier
    rounds measured, the dry run's 3–5 tics included.
  - dhewm3's run docs say a client predicts its own input at once; the switch timing itself wasn't measured this round.
  - Fixing it means predicting the raise in the mount against the engine's design, or an engine change. User decision.

#### X28: done (no change needed)
- dhewm3 `-game d3xp`, test room, double-barrel + machine gun, attack held 25 s (`nbw\d3b`):
  - the double-barrel empties at tic 1198, lowers at 1224;
  - the machine gun raises at 1240 and fires its 20 until 1394;
  - the pistol raises at 1408.
- Mount, same trace on the d3xp mount on Mars City 1 (a Doom 3 map; `nbw\mount_timeline.jsonl`): all 71 weapon states
  identical, same tics.

#### Visual list: not reached this round
- Dependencies found while sorting (from the inventory's text, not worked):
  - X32 (translucent view-model parts) waits for U13.
  - X40's "PDA in MP" part waits for U11.
  - X42's artifact HUD for a spectator waits for the artifact HUD decision.
  - X23/X24/X31/X33 looks are tied to the open particle/additive brightness question.

#### Regression
- Mars City 1 and flatgrass, four weapons, two poses (`p2close3\shots4\r4_*` vs round 3's `shots\r3_*`): mean difference
  0.01–1.25 of 255.
- PDA: 29 scroll cases identical.
- Build: 0 errors, 89 warnings (as committed).

#### Tool notes
- doom3-mp-run: an `angles` input sometimes doesn't take (seen on the first input after a teleport/give). Repeating it
  (several `angles` 0.4 s apart) worked. The grabber needs pitch ~18° at 170 units from the test room's carton box; 23°
  missed it.
- doom3-mp-run: `teleport` for the server's own player needs `player=server` ("entity 'x' not found" otherwise).
- Mount weapon trace: every new trace's Prepare takes the Doom 3 weapons away; give the weapon again in each trace.
- s&box client `run_csharp`: the health of a client's own player is host-synced, so a client can't hold it up. Read
  everyone's damage on the host (`r4\hall.cs`).
- Full d3xp gamex86 listing: `p2close3\r4\d3xp_all.txt` (`dis.exe ... at 0x10001000 900000`).

### Phase 2 close-out, round 3 (2026-12-13; committed)

Reviewed by the main session: built (0 errors, 0 warnings), read the BFG no-splash diff, checked no sbox/dhewm3 process left; the rest is the agent's. No multiplayer run and no package this round. The agent's notes:


#### 1. BFG radius damage (X4 leftover): the ball splashes only after a direct hit
- **Game, dhewm3:**
  - alphalabs1, map logic off, BFG fired 60° down at the player start (`p2close3\bfg\d3al1b`, `record players projectiles`
    + `record damage`): the ball went off at tic 165, 31 units from its owner and 7 above the floor. The owner took no
    damage, no knockback, no `radius_damage` record; health stayed 100.
  - Test corridor, fired level, the player teleported 85 units beside where it would go off (`d3fuse2`): it went off by
    its 4.5 s fuse (tic 156 -> 420-426), in the air. Again no damage, no knockback, health 100.
  - Multiplayer, test room (`mp1`, doom3-mp-run, all god): client1 hit the server directly with the ball (power 2). The
    server took `damage_bfg` (direct, knockback 100 u/s) and no splash. client2, standing 60 to the side, got
    `damage_bfgSplash`: dist 51.8, `damage_scale` 1.309 = power × (1 − 51.8/150), dir = its feet − explosion + 24 up, kick
    400 u/s (80 × 5, not scaled by distance), knockback time 160 ms. No `player2_head` record: the MP player def
    (`player_doommarine_mp` inherits `player_base`) has no `def_head`. The mount uses single-player defs (U7 a), so its
    players keep the head's second hit.
- **Why (gamex86.dll disassembly):** idBFGProjectile's Explode (0x100906C0) sets the projectile's "no splash" flag
  (+0x280 bit 0x10) when its second argument, the entity to leave out, is null (0x10090AA9..0x10090AB1), then calls
  idProjectile::Explode (0x1008FA00), which skips RadiusDamage on that flag (0x1008FF64). RadiusDamage (0x10040BF0) reads
  `push`/`attackerPushScale` itself, so the push goes too. The call just before the test (0x100388B0) is gameLocal
  bookkeeping of a projectile handle, not damage.
- **Mount before:** every BFG detonation, floor and fuse included, ran RadiusDamage: a floor shot at the feet hurt and
  threw its owner.
- **Fixed** (`Doom3Projectile.Explode`): the BFG's splash only when the ball hit something it damaged directly (`direct`,
  which the splash leaves out). Inferred: what the game passes as "leave out" for a damageable non-actor (not read; the
  mount's `direct` is actors only).
- **Mount numbers:** RadiusDamage/Knockback already follow the formula above (rocket measured in rounds 1 and 2).
- **Mount, editor (Mars City 1, BFG fired 70° down at the start):** the ball went off at the floor 18 units from the
  player (`exploded` true at 4.23 s); health stayed 100, no push, as in the game. A direct hit's splash on a third player
  wasn't run in the mount (needs multiplayer; not done this round).

#### X38: soul cube damage under berserk
- No defect. d3xp's gamex86.dll: idPlayer::PowerUpModifier (0x1007D790) has five callers: projectile direct hit
  (0x100A01F8), BFG beam (0x100A474D), melee (0x100B8BDC, 0x100B8D87, 0x100B8FD6). The soul cube's KillTarget
  (0x1009E66A..) calls Damage with a fixed scale of 1.0 (0x1009E7CC) and before it only the health-pool add (0x1007D720:
  pool += enemy health, clamped, time stored). The mount's KillTarget doesn't scale either.

#### X30: DamageImpulse 150 ms throttle
- Game (base gamex86.dll, disassembly only, no dhewm3 run): DamageImpulse (0x10087B10) is skipped whole while
  idPlayerView's lastDamageTime (+0x1B8, seconds) is above 0 and int(lastDamageTime × 1000) + 150 > game time
  (0x10087B17..0x10087B53); lastDamageTime is set to now at the end of each impulse that isn't skipped (0x10087EE1) and
  put far in the past by ClearEffects (0x100879E0, time − 100000).
- Done (`Doom3ViewKick.Impulse`): the same; a clock that went back (new map) counts as none. The game's player damage
  also calls DamageImpulse; the mount has no damage kick yet, so only fx shakes share the throttle.
- Camera turn from the kick vs dhewm3's render_angles: not compared (offsets matched before to 4 decimals).

#### X27: startWeaponLight / startWeaponParticle / startWeaponSmoke (RoE; only the grabber's script uses them)
- Game (d3xp gamex86.dll disassembly): see `Doom3Weapon.WeaponFx.cs`'s remarks for the addresses. Made with the weapon:
  each `weapon_particle*` key names a particle (`<name>_joint`, `<name>_smoke`, `<name>_particle`), each `weapon_light*` a
  point light (`<name>_joint`, `<name>_shader`, `<name>_radius` on all three axes, parms 0). Start marks it on with the
  time (and shows a model particle); stop marks it off (hides it, frees the light). Each frame a smoke particle is let go
  at its view model joint until the smoke system is done (then it's off), a model particle and lights are placed at their
  joints. startWeaponSmoke sets the muzzle smoke's start to now (as a shot), stop clears it; muzzle smoke comes from
  `smoke_joint` when the def has one.
- Done: `Doom3Weapon.WeaponFx.cs` (new), `WeaponDescription.SmokeJoint`, `Muzzle()` prefers it, `WeaponDecls.WithPrefix`
  internal. Profiler scope `Doom3Weapon.WeaponFx`.
- Inferred: the light struct's owner number + 1 (0x100BEE0A) read as "owner's view only"; the lights and particles are the owner's alone here (the script runs there, nothing is sent). A model
  particle's parms are left at 0 (the game's render entity is zeroed; its time offset not read).

- dhewm3 (doom3-particle-trace `lights=1` dumps, `-game d3xp`, test room, grabber held on a carton box,
  `p2close3\glow\d3grab`): `lights/grabberlight` ×2, `lights/grabberlight2` (radius 50), `lights/grabberguilightred`
  (radius 3) at their joints, parms (0,0,0,0), all `no_shadows`; particle `grabber_upper` drawn. Idle: only
  `lights/grabberguilightblue` (radius 3).
- Mount, editor (`p2close3\grab.cs`, the script world's start calls made by hand, not the grabber's own fire): the four
  lights at their joints in front of the eye, radius 50 × √3 (the mount's point-light convention), no shadows; particle
  `grabber_upper` at `barrel_upper`; stopping removes the light and hides the particle. Shadows are now off for all
  weapon lights (dhewm3's dumps: every one `no_shadows`). Not run: the grabber's real open-fire on a moveable in the
  mount (the grabber pull itself is X26).

#### X9: plasma gun nozzle glow light
- Game: dhewm3 light dump (`p2close3\glow\d3plasma`): `lights/plasmaglow`, radius 8, at the view model's vent, parms =
  `nozzleGlowColor` × parm 5 ((0.18, 0.7, 0.82) idle, × 0.51 just after a shot), parm 4 = −time, `no_shadows`. Its stage
  colour evaluated to (1,1,1): the material's `rgb bathroomtable[...]` after `colored` sets the colour, so the parms don't
  show. Base gamex86.dll disassembly: UpdateNozzleFx 0x100A1A70, keys at 0x100A451D..0x100A464D, `ventLight` 0x100A40F5.
- Done (`UpdateNozzleGlow` in `Doom3Weapon.WeaponFx.cs`, fed by `UpdateNozzle`): the light at `ventLight` while the
  nozzle parm is being set (held and active). Mount editor (Mars City 1): light on at the vent, ~17 units ahead, 6.5
  below the eye, radius 8√3, no shadows, colour white × the table (1.6–4.4 with the light scale), parms carrying the colour
  × parm 5. Regression shot: the plasma gun's front lit a little more blue than in round 2.

#### X29: channel 0 and GUI `play` with a looping shader
- GUI `play`/`localSound` names in every base and RoE `.gui` (18 + 23 shaders): none is `looping` (the only looping GUI
  shaders, `guisounds_menuingame` and `guisounds_menuroq`, aren't played by any GUI). So a dropped handle can't leave a
  loop playing; no change. Channel 0 (`SND_CHANNEL_ANY`) stopping nothing: not checked further than the earlier traces.

#### X28 (RoE weapons on a Doom 3 map, NextBestWeapon's d3xp branch): not finished
- dhewm3 `-game d3xp`, double-barrel only + machine gun, attack held 11 s (`p2close3\nbw`): fire / reload loop, no switch
  (14 shells carried), so the empty branch wasn't reached. Needs a run with the shells used up. Mount not run.

#### Regression
- Mars City 1 and flatgrass, four weapons, two poses (`p2close\shots\r2_*` vs `p2close3\shots\r3_*`): mean difference
  0.14–1.91 of 255, inside rounds 1–2's range. Looked at Mars City plasma a side by side: the same apart from the new
  nozzle glow on the gun's front.
- PDA: 29 scroll cases identical (`2d3\pdah` on `pdafix\shots_scroll.txt` vs `pdafix\mout_scroll`).
- Build: 0 errors, 89 warnings (as committed).

#### Not done this round (still FIX in the inventory)
- Multiplayer: BFG direct-hit splash on a third player in the mount, X16, X18 (no package built this round).
- X26, X28 (above), and the visual list: X23, X24, X21, X22, X25, X7, X10, X11, X12, X17, X19, X20, X31–X35, X37,
  X39–X42, X44.

#### Tool notes
- alphalabs1's floor does set the BFG off (the test room's floor in round 2 was a 20 s MP client copy; in single player
  the test corridor's ball went off by fuse at 4.5 s).
- doom3-weapon-capture: `record players every=N projectiles` works in single player and gives the projectile's state
  (`launched`/`exploded`), which `record weapon` doesn't.
- My slip: a `python - <<EOF` with an empty heredoc opened the interactive REPL and hung (stopped by task id; no python
  process left).

### Phase 2 close-out, round 2 (2026-12-13; committed)

Reviewed by the main session: built (0 errors, 0 warnings), read the melee knockback and `selfDamageScale` diffs (moved Melee's doc comment back onto Melee), checked no sbox/dhewm3 process left; the rest is the agent's. **Incident:** a user-started `sboxbuild build --skip-native --skip-managed` (17:15) left sbox-public's engine2.dll out of step with the managed engine; the agent's `SboxBuild build-mount` then failed after deleting Steam's `mounts\IdTech4`, which the agent restored at 17:32 with Steam's own `bin\managed\ProjectBuild.exe` plus BuildMount's copy steps by hand (`p2close\pkg.sh`). `SboxBuild build-mount` fails until the managed engine is rebuilt. The agent's notes:


#### X4 follow-up: the self-knockback's upward speed
- No defect. The "72 u/s up" was a sample taken some frames after the kick, with gravity already acting. Worked back from
  the mount's own flight (multiplayer client, `kb.cs`): it peaked 8.74 above the floor, and with s&box's gravity of 800
  that needs v0 = sqrt(2 × 800 × 8.74) ≈ 118 u/s. The game's is 119 (dhewm3 weapon capture, `knockback` record
  `velocity_after` z 119.0). The mount's first sample (vz 88.6, 3.94 up) fits a kick of 118 made 37 ms earlier.
- What does differ is the fall. The game's gravity is 1066 (dhewm3 player records: vz drops 17.1/18.1 per 16/17 ms tic).
  s&box's is 800, so the mount's hop is higher (8.7 against 6.6) and longer (~0.33 s against 0.23 s). After landing the
  mount slides further (-31 in total against -27.2): that's Sandbox's ground friction. Both belong to player movement on
  Doom 3 maps (Phase 6), not to the knockback. -> LATER.

#### Knockback from direct hits, bullets, BFG beams and melee (gamex86 Damage applies `knockback` to every damage def)
- **Game reference** (dhewm3 doom3-mp-run, test map, a client 300 in front of the server shooting it, the server in god
  mode, `record damage` on the server, `r2\d3kb` and `r2\d3kb2`). Each hit gives one `knockback` record:
  - **Direction**: the shot's direction for projectiles, bullets and pellets (pitch 5 gives z -0.087). For a BFG beam
    tick it's the target's origin (its feet) minus the ball's position. For melee it's level along the striker's facing:
    (-1, 0, 0) at pitch 5 and at pitch 30.
  - **Speed**: knockback × 5 (g_knockback 1000 × 0.005).
    - pistol 1 -> 5 u/s; chaingun 1 -> 5; machinegun 2 -> 10; shotgun 10 -> 50 per pellet.
    - plasma, rocket direct, BFG direct, BFG beam (`damage_bfgFreq`) and fists: the default of 20 -> 100.
  - **Knockback time**: 50 ms throughout.
  - This confirms the mount's default `knockback` of 20 against the game.
- **Mount:**
  - Projectile direct hits (bullets, pellets, plasma, rocket, BFG ball) now call `Knockback` along the sweep's direction
    (`Doom3Projectile.Explode`).
  - BFG beam ticks and the beams' explosion damage use feet minus ball (`Doom3Projectile.Bfg.DamageTarget`).
  - Melee goes through a host RPC (`Doom3Weapon.MeleeKnockback`), because a client's melee hit reaches the host as a
    Sandbox hit claim, and a claim carries no knockback. Its direction is the striker's level facing.
  - Sandbox doesn't push players for bullet damage (`Player.OnDamage` pushes only explosions that have an origin), so
    nothing is doubled.
- Inferred: melee along the facing rather than from striker to target. Both gave the same direction in that run.
- **BFG radius damage: not measured against the game.** On the test map the BFG ball never goes off. It flew all 20 s
  of the run (1200 `mp_projectiles` records, state `launched`), and single player's floor shot gave no explosion either.
  When the ball hits a player directly, the game doesn't give that player splash (the direct target is left out).
  Measuring it needs a real map (see Tool notes).

- **Measured in the mount** (packaged build, host + client, a client 300 in front of the host shooting it, `r2\hkb.cs`;
  the host's velocity jump per hit, less one frame of gravity):
  - pistol 5, a shotgun pellet ~50 (49.6), plasma 99.7, rocket direct 100, client's fists 100 along (-1, 0, 0) at
    pitch 30.
  - Two defects found while measuring, both fixed:
    - Sandbox's bullet impulse moved the struck player's body: +4 for the rocket (push 1000), +19 for the fists (push 2000).
    - RadiusDamage's physics push reached the directly hit player's body, because splash leaves that player out of the
      damage: +51 for the rocket.
    - The game gives a player its knockback alone (dhewm3: the rocket's direct hit gave exactly 100 with push 1000). The
      mount now passes no force for a struck player, and the splash push skips players' bodies.

#### X13: grenade held until it goes off, and BFG overcharge (dhewm3 weapon capture, test map, `r2\d3gren`, `r2\d3bfgo`)
- **Game:**
  - Grenade (`damage_grenadeSplash_inhand`): body 570 at scale 0.2, head 532 at 0.1877. The player dies (health -999).
  - Overcharge (`damage_bfg_overcharge`): body 237 at 0.5, head 231 at 0.4884.
- **The cause** (gamex86 idPlayer damage points, 0x10074B80..0x10074CB6): damage = def `damage` (default 20) × location
  scale × skill scale (single player only, not at skill 1) × damageScale. When the attacker is the player itself, that's
  then × `selfDamageScale`: "1" in single player, "0.5" in multiplayer when the def hasn't got it. The in-hand grenade
  has 20. The mount ignored `selfDamageScale`, so a grenade held too long did 30 + 28 and didn't kill.
- **Fixed** (`DamageDescription.SelfDamageScale`, applied to a player's own splash damage, body and head).
  - The mount now gives grenade 600 + 565 (the player dies) and overcharge 250 + 240.
  - The game's results are ~5% lower than the formula throughout: 570/600, 237/250, and the round-1 rocket 26 against
    28.3. The cause wasn't found in the function's code, so it's left alone and noted.

#### X14: damage amounts of a client's shots on another player
- **Mount** (host's health per hit, `r2\hdmg.cs`): pistol 14, shotgun 2 pellets 28, machinegun 9, plasma 16, chaingun 20,
  rocket direct 170. These are the single-player defs.
- **dhewm3 MP** (`r2\d3dmg`): pistol 15, pellet 15, machinegun 12. These are mp.def's `_mp` overrides (plasma 30 too).
  The records name the parent def.
- So this follows U7's choice; no change. U7's row now lists these numbers and the MP `selfDamageScale` default.

#### X15: first grenade given to a client lost
- Not reproduced: given 10 grenades, one thrown, 9 left on client and host, weapon kept.
- What I did reproduce: starting a second weapon trace on the client removed the grenade. The trace's Prepare removes
  every Doom 3 weapon. That is likely what the earlier report saw (inferred).

#### X6 on a client
- Client, packaged: the soul cube was asked for 0.7 s after its missile appeared. The request was refused (`SoulCubeOut`
  true on the client, the pistol stayed in Idle), and it was allowed after the cube came back.

#### Skipped or moved
- X36 (eye 64 vs ~68) and the gravity/friction differences -> LATER, Phase 6 (player movement).
- Not reached this round: X16, X18, X26-X30, X38, and all the visual items (X7, X9-X12, X17, X19-X25, X31-X35, X37,
  X39-X42, X44).

#### Regression
- Mars City 1 and flatgrass, four weapons, two poses (`shots\r2_*` vs `shots\before_*`): mean difference 0.02-2.29 of
  255, in the same range as round 1. The largest (flatgrass plasma b) looked at side by side: the same apart from idle
  drift.
- PDA: 29 scroll cases identical.
- `dotnet build`: 0 errors.

#### X5: `global_flashlight_intensity` for a late joiner
- The host now sends every shared global sent so far to each client the first time that client is active
  (`Connection.IsActive`, `Doom3ScriptSystem.SendSharedGlobals`). Before this, a client got only changes made after it
  joined.
- Checked: host on Mars City 1 set the global to 0.3, a client joined afterwards and holds 0.3 (`r2\x5set.cs`,
  `r2\x5get.cs`).

#### Tool notes
- doom3-mp-run test map: the BFG ball doesn't detonate on its floor (it flew 20 s); use a real map for BFG splash.
- doom3-mp-run: the server records `knockback`/`damage` for its own player with `record damage`. A melee at pitch 30
  facing a target 40 away doesn't separate "facing" from "striker to target" (same direction).
- Start-OnDesktop with `pwsh -File ... *> log` in `-Arguments`: pwsh exits at once and nothing runs. Leave the
  redirect out.

#### Housekeeping incident
- The `sboxbuild.exe` started at 17:15 (not mine) left sbox-public's `game\bin\win64\engine2.dll` (17:16) out of step
  with the managed `Sandbox.Engine.dll` (14:22). `SboxBuild build-mount` then failed: "interop hash mismatch", and
  ProjectBuild crashed. It had already deleted the output folder, so the Steam `mounts\IdTech4` folder was empty.
- Restored at 17:32 with Steam's own `bin\managed\ProjectBuild.exe` (the same project and output; exit 0). BuildMount's
  remaining steps were then done by hand: the project's compiled `Assets\shaders\idtech4\*.shader_c` (17:13, newer than
  the .shader sources) were copied in, and the empty `Mounts\{doom3,d3xp}\thumbs` folders made. No
  `ThirdPartyNotices.txt` exists in the project.
- sbox-public's engine build was left as it is (mismatched). Rebuilding it isn't my call.
- Every later package this round was made the same way (`p2close\pkg.sh`), each after checking that no sbox process ran.
  The package in the Steam folder has all of round 2.

### Phase 2 close-out, round 1 (2026-12-13; committed)

Reviewed by the main session: built (0 errors, 0 warnings), read the knockback/head-splash diff in `Doom3Projectile.cs`, checked no sbox/dhewm3 process of the agent's is left (an `sboxbuild build --skip-native --skip-managed` started 17:15 isn't the agent's and was left alone); the rest is the agent's. The full inventory (45 FIX, 22 USER, 15 LATER, 23 DROP) is in `IdTech4/Docs/phase2-closeout-inventory.md`. Noted on review: the self-knockback's upward speed is ~72 u/s vs the game's 119 (horizontal matches). The agent's notes:


Inventory of every open Phase 2 item: `p2close\inventory.md` (FIX / USER / LATER / DROP).

#### Self-knockback from splash damage (8b, X4)
- Game (gamex86.dll disassembly): idPlayer::Damage 0x10074F7E..0x10075105 kicks the player by
  normalize(dir) x g_knockback (1000) x `knockback` (GetInt, default 20) x 0.005, times `attackerPushScale` (default 0) when
  the attacker is the player; knockback time clamp(2 x knockback, 50, 200) ms. RadiusDamage 0x10040BF0..0x1004119A: dir =
  target physics origin - explosion + (0,0,24); the head attachment is damaged and kicked separately.
- dhewm3 (doom3-weapon-capture `record damage`, agenttest, rocket at the feet, pitch 60): two hits (body 26, head 19), kick
  80 u/s each, final velocity (-90.4, 10.5, 119), displacement (-27.2, 3.2).
- Mount (`Doom3Projectile.Knockback`/`HeadSplash`, `DamageDescription.Knockback`): velocity (-86.6, 11.3, ~72 first
  sample), displacement (-31.0, 4.0); before: thrown ~100-118 u by Sandbox's explosion knockback, now off for players
  (DamageInfo.Origin zero, the game's kick sent to the owner by RPC).
- Multiplayer (packaged, host + client, the client firing at its feet, `kb.cs` on the client): velocity
  (-86.7, 11.0, 88.6), a hop of ~8.7, displacement (-26.9, 3.4) on landing, HP 100 -> 48.8: the same as single player.
- Inferred: PreventGrounding for the knockback time. Not done: knockback from direct hits and bullets (default 20);
  damage amounts (skill scales, truncation) belong to Phase 4. MP: see below.

#### Plasma gun screen flicker from firing to idle (X45)
- Game (doom3-weapon-capture PNG frames 30/s around fire->idle, test room, `p2close\flick\d3`): the counter reads steadily as
  the gun swings back; no change in the text's look.
- Cause (measured per frame in the mount, `fl2.cs`): two changes of the text's look within half a second of the gun
  settling. (1) The counter changes with each shot, so it was drawn glyph by glyph (un-halved), then 0.5 s after the last
  shot drawn from the halved atlas. (2) The fire animation swings the screen's projected size, so the halvings went
  (4,3)->(3,3)->(3,2)->(3,3)->(4,3) within ~0.4 s, each a repack at another sampling.
- Fix: weapon screens put changing text in the atlas at once (`GuiTextAtlas.SteadySeconds = 0`, a repack per shot of a
  ~96x64 texture, under the existing GuiTextAtlas.Repaint profiler scope); the halvings change only once wanted for 0.5 s
  (`Doom3WeaponScreen.FitText`), except during the first second after the screen is placed (the raise).
- Level change itself (scene frozen, the same pose drawn at halvings (4,3) and (3,2), `burst\lv_cmp.png`): the screen's
  text looks the same; one pixel differs by more than 30 of 255. So the one switch left, ~0.9 s after sustained fire, isn't
  visible at this size.
- Checked after: per-frame samples show no glyph frames, one halvings change into and one out of sustained fire (0.5 s
  late), none for a single shot. Machinegun, chaingun, BFG sampled: atlas only, no rapid switches. The soul cube has no weapon screen (no rows);
  RoE weapons not run. On a client (640x360 window) the plasma screen stayed at (5,4) through firing: no switch to see.
  Not measured: the repack per shot (`GuiTextAtlas.Repaint` scope) under chaingun fire.

#### Soul cube can't be chosen while it's out (X6)
- Game: idPlayer::UpdateWeapon 0x10079DAD..0x10079DE6 (disassembly) puts the ideal weapon back to the current one when it's
  the soul cube (index of "weapon_soulcube", 0x10085836) and the player's soul cube handle is set; set at the launch
  (0x1008EC3C), cleared when the cube gets back and hides (0x1008BF0D). dhewm3 (doom3-weapon-capture, test room): soul cube
  fired at 3.5 s, back to the pistol at 4.5 s, `weapon weapon_soulcube` at 5.0 s: the pistol stays (no Lower).
- Mount (`Doom3Weapon.RequestSwitch`, `Doom3Projectile.SoulCubeOut`): same trace in the editor: at 5.0 s the pistol stays
  (cube out), at 11.0 s (cube back) the soul cube is raised. Multiplayer not run: the check uses the networked projectile and
  its broadcast return, so a client should see the same (inferred).

#### Berserk and helltime screen effects (owed check 1c)
- Game (doom3-screen-fx-capture, -game d3xp; the grey test room `2d3\fx\d3_*`, and Mars City 1 under RoE with map logic off,
  `p2close\fx\mc_*`): berserk's edge is a muted red ((113, 40, 40) at 1.5 s, (106, 69, 69) at 2.5 s over the room's grey);
  helltime a faint grey blur. The capture names the effects' clock "game".
- Cause in the mount: `Doom3PowerScreen` drew at `Stage.AfterTransparent`, on the HDR frame before exposure and the tonemap,
  clamped to 1 by `Frame()`: the trail was worked out in another space than the game's final framebuffer, and the auto
  exposure answered the darkened edges by brightening everything (flatgrass: berserk's edge (168, 40, 28) over a grey of 117).
- Fix: drawn at `Stage.AfterPostProcess` (after the tonemap, under the HUD), the frame read with `SrgbRead( true )` as the
  engine's own post-processing reads it there (`pp_uber`'s ColorBuffer). After: berserk's edge (128, 65, 63) at 1.5 s and
  (129, 71, 69) at 2.5 s over 118; the clear oval's inside equals the plain frame on Mars City 1 ((8, 9, 5) vs (8, 10, 6)).
  Helltime: a fainter edge blur, close to the game's (`p2close\fx\fg_sheet.png`: game, before, after).
- So the stage move is inferred from the material math and the bright-scene colours, not verified on the same view.
- Not matched: the same view on both sides. At the same Doom coordinates on Mars City 1 dhewm3 (map logic off) faces a
  lit monitor and the mount a locker in the dark (frame identity checked), so colours were compared on the bright scenes.
  The mount's camera FOV (58.7 vertical) isn't the game's (73.7 at 16:9); not changed for the shots.

#### Owed checks from 2d
- 1a world model during the raise (dhewm3 doom3-mp-run, server's `mp_player` records of client1 and the weapon defs; the
  640x360 test-room pictures are too small to show the pose): the pistol's and plasma
  gun's world models play `raise` from the Raise's first frame; both defs map `raise` to their idle file, so the game shows
  their idle pose during the raise, not the bind pose (bind pose holds only for world models without a `raise`, the chaingun).
  - Mount before (packaged, host watching a client, `mp\hostA.txt`): every remote world model was made in its bind pose
    and held it until the owner's synced raise arrived: pistol 167 ms, plasma gun 251 ms, soul cube 281 ms, BFG 133 ms.
    Chaingun bind pose until its idle (~650 ms), as the game (its world model has no raise).
  - Fix (`Doom3Weapon.PredictRaise`): on other machines a world model made for a weapon just taken out (synced anim still
    the last `putaway`, or none) starts `raise` at once when it has one; the owner's raise, arriving within 1 s, isn't
    started again. World model raise anims are idle files without frame sounds (weapon defs), so nothing is skipped.
  - After (packaged, host watching a client, `mp\hostA2.txt`; late joiner, `mp\lateB.txt`): no bind-pose frame for the
    pistol, plasma gun, BFG or soul cube on the host or the late joiner; the chaingun keeps its bind pose until its idle.
  - Found on the way: a late joiner drew a weapon already out (the client's plasma gun) in its bind pose until its next
    animation: `Doom3Weapon.CreateWorldModel`-side setup started the synced animation before `WorldModel` was set, so it
    went nowhere and was marked applied. `WorldModel` is now set first; after: the late joiner's copy is posed at once.
- 1b remote weapon sounds (dhewm3 doom3-mp-run, sound records per machine):
  - listen server hears `plasma_fire` twice per remote shot: body torso anim (fire1/fire2 frame 1, emitter 4) and the world
    model's fire1 (emitter 7); a late joiner hears the body's only. -> USER U21.
  - Mount (packaged, host listening to a client, `mp\hostA.txt`): one `2plasma_fire*` per shot (no double, as the user
    decided); chaingun windup, motor loop, shots, winddown; BFG raise, firebegin, fire, fly/arc; soul cube raise,
    fire start (`fly_start`), fly loop, fly end; pistol and plasma raise (`*_use`). The same sounds dhewm3's listener heard
    from the remote player, without the world model's plasma double.
  - chaingun: fire/windup/motorloop/winddown from the body, no anim source; BFG `player_bfg_firebegin`/`player_bfg_fire`,
    soul cube `soulcube_fire_start` from the body anim.

#### 1b the other way round (host fires, client listens; packaged, `mp\c1hear.txt`)
- The client hears the host's plasma_fire once per shot, chaingun windup/motor/shots/winddown, bfg_raise, bfg_firebegin,
  bfg_fire, the BFG ball's fly/arc loops and explosion, and the soul cube's raise, fly_start, fly_loop and fly_end. Nothing
  missing, nothing doubled. Raise poses on the client: no bind frame except the chaingun's until idle.
- Seen, not looked into: plasma_idle's loop starts twice, ~0.23 s apart, after a burst.
- The soul cube refusal (X6) wasn't run on a client: inferred, because the check uses the synced projectile list.

#### Regression checks (after all of the above)
- Mars City 1 and flatgrass, pistol / plasma gun / machine gun / rocket launcher, two poses each (`shots\before_*` vs
  `shots\after_*`, 1280x720): mean difference 0.04 to 1.98 of 255, mostly in the weapon's area (idle drift timing); two
  flatgrass shots differ over the whole frame by a little (sky/grass); looked at the three largest side by side: the same.
- PDA: the 29 scroll cases (`2d3\pdah`, `pdafix\shots_scroll.txt`): 29 identical to `pdafix\mout_scroll`.
- `dotnet build IdTech4/Code/idtech4.csproj`: 0 errors. Packaged mount rebuilt three times (no user sbox.exe running each
  time); the one in the Steam folder has every change here.

#### Still open in Phase 2 (FIX items not reached)
X5, X7-X44 of `inventory.md` (X43 settled: the packaged mount now postdates 4ff88912). Not done here: knockback from direct
hits and bullets (default `knockback` 20), the game's damage amounts (Phase 4), the soul cube refusal on a client (inferred),
the BFG radius damage/knockback against the game.

#### Tool notes
- doom3-weapon-capture: a BFG shot traced 7 s gave no radius_damage/knockback records.
- doom3-mp-run: `-LateJoinAt 7` gave a late joiner whose first record is frame 1657 (~8.6 s later than asked); it missed the
  first plasma and chaingun bursts and arrived 22 frames before the BFG fire.
- The mount's trace player (Doom3WeaponTrace) has no view angles and no player records.
- doom3-screen-fx-capture on story maps: erebus1 starts in its intro cinematic (the effect isn't drawn in one), erebus2 in
  a fade from black; with `set maplogic 0` erebus1's start is black. Mars City 1 under `-Game d3xp` with map logic off works
  but fades in over ~2 s. No same-view pairing with the mount (no camera mirror in that tool).
- My own script slip: `client.sh` gave each client its own `+net_local_port`; clients must all use the host's 55333.

## Phase 3: level flow

- **`idTarget_EndLevel`:** on trigger, go to `nextMap`.
  - Solo: swap the map in place, carrying the player.
  - Multiplayer: `Game.Load( Game.Ident, keepClients: true )`, as GoldSrc does.
  - Show `guiName` if the GUI system can draw it full screen; otherwise skip it.
  - `endOfGame` goes back to the start or does nothing.
  - **Check in the dll** what carries between maps (inventory, ammo, health, armor). Doom 3 has no landmarks, so the player is placed at the next map's start.
- **Map order:** mapDefs in `def/` and the `nextMap` keys.
- **Sandbox saves (user, 2026-12-08):** none of the mount's state is kept when the user saves in Sandbox's game mode. Not looked into. Likely why: the map is built at run time on each machine from the game's files, so a save has to record what changed, not the objects themselves. That means the Doom 3 map, the VM (threads, their stacks and waits, globals, entity variables), movers and doors mid-move, lights' state and parms, GUI state, items taken, entities spawned or removed at run time, and weapons and ammo. On load the save would rebuild the map, then apply all of that. To look at first: how Sandbox's save system stores a scene, and what GoldSrc's mount does (`SaveSystem`).
- **Checkpoints later**, using GoldSrc's `SaveSystem` lookup by name. The VM state has to be saveable for this, which is why Phase 1 keeps it plain data.

### Running Phase 3 (plan, 2026-12-18)

Run as Phases 1 and 2 were: I plan and review, one Opus subagent per package writes and tests the code, and multiplayer (host, client, late joiner) is a landing condition for each package.

**One change from the plan above:** multiplayer level changes swap the map in place, the same as solo, instead of `Game.Load( Game.Ident, keepClients: true )`. Clients already follow a host's map change in place (record 14, verified 2026-12-05 with two clients and late joiners), and swapping in place keeps every player, their Sandbox inventory and `Doom3Progression`, which a reload would rebuild from nothing. `Game.Load` stays the fallback if package 3a finds a reason it's needed.

**Packages, in order:**

1. **3a, `target_endLevel` and what carries over.**
   - Facts first, from base and d3xp `gamex86.dll`: what `idTarget_EndLevel` does on activation with `nextMap`, `guiName` and `endOfGame`; what the player keeps between maps; what `levelTriggers` (`idTarget_LevelTrigger`) is for; whether script globals reset on a map change (open since Phase 1, package 1). `doom3-player-state` gives the carried state per transition.
   - The level change itself: solo and multiplayer, every player placed at the next map's start, mount-side per-player state kept or reset as the game does.
   - The map order for all 40 maps from `nextMap` keys and mapDefs, with each map's exit checked.
   - A chain of five or more map changes in one session, to see whether the "out of storage texture slots" stall (Phase 1, package 1) still happens. If it does, it's fixed here or in a package of its own before 3b.
   - **Done 2026-12-18, section below.** The old stall is gone, but maps stay loaded after they're left; that's package 3a2.
2. **3a2, unloading maps** (added and done 2026-12-18, section below): a left map's textures, materials and models are freed, and a map visited twice still has its lights and models. Starts with the second cause in 3a's "The leak". Landing check: both campaigns' maps in one session.
3. **3a3, memory use** (asked for and done 2026-12-18, section below): what the memory is, textures streamed, released maps' JSON dropped.
4. **3a4, idle without Doom 3 content** (asked for by the user 2026-12-18 and 19, done 2026-12-19, section below): mounts run in every game, so this one sends nothing and does next to nothing until something of Doom 3's is in the scene. Open: an engine deadlock met once in the tests.
5. **3a5, engine workarounds that can go** (approved by the user 2026-12-18, done 2026-12-19, section below): the engine sees translucent materials itself now; heat haze bends again on maps without fog lights, with the mount's own copy; sound distance culling stays, as it saves time. Found: the engine leaves a map's snapshot objects on clients when a `MapInstance`'s map is changed in place.
6. **3b, `endOfGame`** (done 2026-12-19, section below): the credits' `endGame` ends the game, not `target_endLevel`. The mount logs it and leaves everyone on the map. Neither ending can be reached in play until there are cameras and boss AI.
7. **3c, Sandbox saves**: researched 2026-12-19, design below ("Design for 3c"), in six packages, all done by 2026-12-20 (sections below); map state is saved by default. The user asked me to go on with the rest of Phase 3 on my own (2026-12-19), so the design wasn't shown to them before the code.
8. **3d, checkpoints**, on top of 3c (done 2026-12-20, section below): the original's autosave after a level change, solo only, listed in Sandbox's load menu.

### Package 3d: checkpoints (2026-12-20; committed)

Status: done. The first part is commit 2cef0e74, the rest the commit after it: checkpoints moved to Sandbox's saves folder with the original's title, and a guard in `Doom3WeaponView`. Builds with 0 errors and 87 warnings. User decisions of 2026-12-20: keep Sandbox's respawn on death, list checkpoints in Sandbox's load menu, write none for a map opened from the menu, carry on testing after the deadlock. Solo only and on by default are still unconfirmed.

#### In the original

All read from disassembly of Doom3.exe and the gamex86.dlls, not run, unless marked.

- The map change function starts at 0x455610 (3c6 wrote 0x455620). It sets si_map, calls ExecuteMapChange (0x4544A0), then, if the session's spawn dict has no `devmap` key (0x455651 to 0x455672), builds a save name at 0x450760 from "^3AutoSave:^0 %s" (0x755F7C) and the mapDef's `name` (0x74D0F8), and calls SaveGame (0x452E00) with it. 3c4's "Autosave_<map>" is wrong: the name is "^3AutoSave:^0 <mapDef name>".
- So the autosave is written after ExecuteMapChange returns, with the new map spawned and the player's carried state applied. How many game frames ExecuteMapChange runs before it returns was not read.
- The session command handler (0x455810): "map" (sent by target_endLevel) deletes `devmap` (0x455AD2, call 0x6813F0, taken to be idDict Delete, not disassembled) and goes on to 0x455610, so it autosaves. "devmap" sets `devmap` to 1, so there's no autosave.
- Console `map` (0x4565C0) and `devmap` (0x456750) both call StartNewGame (0x455C60) with devmap 1 (0x45669C, 0x45682D; they differ only in the `developer` cvar), and StartNewGame sets `devmap` at 0x455D4F. Neither autosaves. A new game from the main menu (0x459EF9, devmap 0 from 0x459E51, default map game/mars_city1) does autosave.
- No shipped target_endLevel in the base or d3xp maps (42 of them) has a `devmap` key (read from the .map files).
- Death in single player: the game DLL's player think (base 0x1007BE10, called from 0x10083BED; d3xp 0x100892C2) waits until health is 0 or less and either attack is pressed after minRespawnTime or maxRespawnTime has passed. minRespawnTime is time + `respawn_delay` * 1000 (key at 0x101BB834; def/player.def has 1.7), and max is min + 10000 (0x10087215 to 0x1008723B). Then, in single player with g_testDeath 0 (cvar at 0x101E71A8), it sends the session command "died".
- "died" (0x455B82, 0x455B93) unloads the map (0x4527C0) and shows guis/restart.gui (loaded at 0x456D4E). Its buttons, read from base and d3xp pak000: Restart, Load, Main menu.
- Restart (0x459BAA) loads the autosave of si_map by the same name (0x459BE8 via 0x450760). If that load fails, it starts the map anew through 0x455610 (0x459C3F), which writes a new autosave.
- `loadGame` with no argument or "quick" (0x4556D0) loads the quicksave name from #str_07178, not the autosave.

#### What was built

- `Doom3Checkpoints` (`Code/Components/Doom3Checkpoints.cs`) writes `saves/doom3-autosave-<map>.sav` in the game's data through Sandbox's SaveSystem, found by TypeLibrary as GoldSrc does. Sandbox's save menu lists every `saves/*.sav` and shows its `Title` and `Timestamp` metadata (read from `SaveMenu.razor` and `SaveSystem.GetFileMetadata`), so the checkpoint sets both. The title is "AutoSave: " plus the mapDef's `name` run through the game's strings (the original's, without its colour codes), for example "AutoSave: Mars City Underground". With no mapDef it uses the map's file name.
- The session's earlier `Title` and `Timestamp` are put back after the save. No thumbnail is written. A menu thumbnail left at the same path by an earlier menu overwrite is deleted, so it can't show the wrong place.
- It checks Save's result and logs one line of its own if Sandbox didn't save, if saving threw, or if the save has no map part (then loading it starts the map from its beginning).
- ConVar `doom3_checkpoints`, default on; the host's value counts. Only written with nobody else connected. Never in the editor's own play, never while `Doom3SaveState.HoldsMap`, never inside a game frame.
- `Doom3LevelChange`: a target_endLevel with no `devmap` key marks the change for a checkpoint. The checkpoint is written in the update that places players in the new map, after that update's game frames, and only if the map that arrived is the one asked for. None for `Resume`, a change that was given up, or a map started directly (console or Sandbox's menu).
- ConCmd `doom3_load_checkpoint [map]` loads the checkpoint of the given or current map from the new place. Solo only. One log line each for a missing file, an unreadable file, no save system, and Sandbox not loading it. Loading doesn't write a checkpoint. Checkpoints also load from Sandbox's menu like any save.
- Death keeps Sandbox's respawn (user, 2026-12-20). Nothing loads a checkpoint on death.
- Files already in `doom3/checkpoints/` are left alone by the code. Only my tests had written there, and I deleted those files.
- Fixes asked for first:
  - `GuiWindow.WriteTransition` returns null for a transition whose variable no window has, and the window's other state is still written.
  - `Doom3SaveState` clears `propsGone` along with `reloadBy` when the map goes.
  - Added `Doom3SaveState.WroteMap`, `HasFailed` and `Doom3ScriptSystem.InFrame` for the checks above.
- `Doom3WeaponView` no longer sets the sequence time before the renderer has its scene model. Setting it then threw a NullReferenceException on the first frame after a checkpoint load, seen once.
- Saves stay at MapVersion 3: the format didn't change.

#### Changes in play

- After each target_endLevel change in single player, an "AutoSave: <map name>" entry appears in Sandbox's save menu, written 1.2 to 4.2 s after the trigger (mostly the map load).
- `doom3_load_checkpoint`, or the menu entry, brings the map back to where it was a few frames after spawn, with what the player carried.

#### Checked (all run)

Single player, in an editor from the checkout's game folder:

- Fix 3 (`doom3_save_map 0`): took and held comm1's shotgun with the setting at 1, set it to 0, saved and loaded. The shotgun was back in the inventory after 344 ms with clip 4, and in hand at about 3 s. Not lost, because Sandbox's inventory keeps the prefab list and gives it back. No change made.
- mars_city1 to mc_underground, after giving a shotgun, machinegun, PDA, shells, clips, the marine_sop PDA, health 66 and armour 40:
  - One checkpoint, 177400 bytes, 4.2 s after the trigger. Map part v3 at frame 1525 (spawn frame 1521), 3 threads, 4 events, players and session parts present.
  - Loading it: "goes on from frame 1525, 510 entities changed, 0 gone, 0 made again, 4 events, in 36 ms". Health, armour, weapons, ammo and PDAs the same. The load didn't rewrite the file.
- alphalabs1 to alphalabs2: 136049 bytes, 2.8 s, frame 947. Load: 354 changed, 1 event, 33 ms. Carried things the same.
- erebus1 to erebus2 (RoE): 164052 bytes, 3.5 s, frame 2079, 5 threads, 3 events. Load: 473 changed, 12 gone, 11 ms. Carried things the same.
- After the move to `saves/`, Sandbox's own metadata and version readers (the ones its menu uses) list every checkpoint with its title, for example "AutoSave: Alpha Labs Sector 2" or "AutoSave: UAC Administration", a timestamp, and save version 2, which is the menu's.
- Continuation test with the 3c6 tracer: 1500 frames, save and load at frame 0 and at frame 4 (the checkpoint's frame), on recycling2 with level trigger bertchange1, mc_underground, alphalabs2 and erebus2.
  - Script calls, threads and events were the same on all four (trace lines 1615, 12667, 1599 and 2718 on each side).
  - Fields that differed at some point: none on recycling2 and alphalabs2; 2 on mc_underground (a rotater's -0.00 vs 0.00 pitch and a shotgun item's smoke timer); 1 on erebus2 (the same -0.00 rotater).
- Chain of 5 level changes in one editor (mars_city1, mc_underground, mars_city2, admin, alphalabs1, alphalabs2), with readings taken 2 minutes after each change:

  | | Arrival times | Managed memory | Private memory |
  |---|---|---|---|
  | Checkpoints on | 3.9, 2.3, 1.7, 2.5, 2.4 s | 1587, 1690, 1684, 1679, 1676 MiB | 7.7 to 8.9 GiB |
  | Checkpoints off | 2.9, 2.3, 1.7, 2.2, 2.4 s | 1664, 1745, 1719, 1717, 1700 MiB | 8.3 to 9.0 GiB |

  Neither arrival time nor managed memory grows, with or without checkpoints. Writing the same checkpoint 8 times in a row didn't grow managed memory past one 30 MiB step. The growth in the first chain (1627 to 1946 MiB) came from reading 3 s after arrival, before the previous map had gone. Carried state at the end matched.
- Fallbacks, each loaded with `doom3_load_checkpoint`:
  - Missing: "there's no checkpoint of mars_city1".
  - Cut-off JSON: "the checkpoint of zz_json can't be read: ...", and nothing is loaded.
  - Doom 3 state cut short: Sandbox loads the scene, then "the save's state can't be read, so it's ignored", and the map starts from its beginning.
  - Map part version 99: "the map starts from its beginning, as the save's state of it can't be used: it has version 99, and this version of the mount reads 3".
  - Each case gave one mount line, besides the usual "map gone" script line.
- Save returning false: made the checkpoint file read-only and wrote it. Sandbox logged "Failed to write save file ..." and the mount logged "Sandbox didn't save the checkpoint of game/alphalabs4". The file was unchanged. Written again once writable.
- Multiplayer, from sbox_run with the mount built there:
  - Host alone, mars_city1 to mc_underground: one checkpoint.
  - A client joined after it. `doom3_load_checkpoint` on the host was refused with "checkpoints are only loaded by the host with nobody else connected".
  - With the client connected, mc_underground to mars_city2 wrote no checkpoint (file time unchanged), and the client followed ("the host changed its map ...").
  - A late joiner came in. Host against each client: 2439 entities, 0 still and differing. No exceptions or errors in any log in the test window.
  - The only differences are the moveable laptops' GUIs (and their 9 items), which clients don't have. mars_city2 started directly, with no level change, shows the same gap, so it's older than 3d (see Found on the way).
- Flatgrass, host + 2 clients: 0 mount RPCs on all three, no files written in the data folder, per-frame cost 195, 277 and 228 ns.
- Build: 0 errors, 87 warnings.

#### Size and time

- Checkpoint files are 120 to 198 KB on the maps tried.
- Written 1.2 to 4.2 s after the trigger.
- Engine profiler, scope `Doom3Checkpoints.Write`: 146 ms for the first write in a process, then 32 and 52 ms. Each lies in the frame that places players, which already takes 212 to 268 ms and follows a 1 to 2 s load frame. A player sees one hitch at arrival either way. The checkpoint adds about 15 to 20% to that frame once warm.

#### Found on the way

- Editor deadlock (engine, not the mount), once in two tries. In the first checkpoints-off chain, the level change mc_underground to mars_city2 froze the editor.
  - The main thread was in `Scene.ProcessDeletes`, then `WorldPanel.OnDisabled`, `GpuBuffer.Dispose` and `Device.QueueSubmit`, waiting for a lock.
  - While it waited, `ExpirableSynchronizationContext.Wait` ran a queued `MapInstance.LoadMapAsync` continuation, then `Scene.Destroy`, `JoinRenderThread` and `StopKeepPresenting`. That waits on a lock held by the frame thread, which is itself waiting in `Device.Submit`.
  - No graphics errors, live kernel events or display driver events.
  - The same change passed on the second checkpoints-off run and on both checkpoints-on runs. Not reproduced.
  - Evidence in `scratchpad\3d\evidence\` (hang1_stacks.txt, hang1.nettrace, hang1_sbox-dev.log). Worth an engine report: a lock wait pumps the sync context, which can run code that waits on another lock.
- Clients have no GUIs on moveable laptops (mars_city2, 8 laptops). This is already the case before 3d: the map started directly shows it too.
- A save taken at the spawn frame (frame 0) can come out different when written again right after loading (recycling2, mc_underground: GUI `matcolor` from transitions that haven't had their first update yet). Traces still matched. At frame 4, where checkpoints are written, the saved-again state was the same on all four maps.
- After a checkpoint load the PDA shows `r` (3c1's known gap).
- 3c6's map change address is 0x455610, not 0x455620.
- mars_city1 and mars_city2 share the mapDef name "Mars City", so their checkpoints have the same title in the menu, as the original's autosaves would.

#### Known defects

- Checkpoints have no thumbnail in the menu (it shows its placeholder).
- The first checkpoint write in a process takes about 146 ms.

#### Not tested

- Death with checkpoints on (nothing on death was changed).
- A checkpoint loaded from Sandbox's menu by clicking it. It goes through the same `SaveSystem.Load` as `doom3_load_checkpoint`, and the menu's readers were checked.
- A dedicated server.

#### Test tools

All in `scratchpad\3d\`:

- `mp\`:
  - `ed.sh`, `run.sh`, `sand.sh`.
  - `cs\endl.cs`: fire target_endLevel and report the checkpoint.
  - `cs\lcpn.cs`: load a checkpoint by name and wait.
  - `cs\chain.cs`: N level changes, with times and memory after 2 minutes each.
  - `cs\cpsw.cs`: turn checkpoints on or off.
  - `cs\rofail.cs`: write to a read-only checkpoint.
  - `cs\wleak.cs`: repeated writes against memory.
  - `cs\menu.cs`: what Sandbox's menu reads for each save.
  - `cs\keep1.cs`.
  - `spoilcp.py`: spoilt copies of a checkpoint.
  - `cpinfo.py <map>`: the parts of a checkpoint and its metadata.
  - `mcp4` and `cont.sh`, with the 3c6 tracer copied to `tracer\`.
- `mpr\`: 3c6's multiplayer tools pointed at 3d, plus `mp3d.sh` (solo checkpoint, client joins, load refused, level change with the client, late joiner), `cs\cps.cs` and `cs\lcp.cs`.
- `exe\`: dumpbin listings and `refsd.py` string xrefs.
- `out\`: continuation logs, chain results and profiler summaries.
- `evidence\`: the deadlock.

#### Decisions for the user

1. Checkpoints only when playing alone (as built, GoldSrc's rule)?
2. `doom3_checkpoints` on by default?
3. A thumbnail for the menu entry? It would need a camera render at arrival, adding to the arrival hitch.

**Review** (mine): I read both rounds' diffs and `Doom3Checkpoints.cs` whole, built it (0 errors, 87 warnings) and saw no process of the agent's left; only the user's s&box runs. The test results and the Doom3.exe readings above are the agent's; I reran none. The user decided on 2026-12-20: Sandbox's respawn on death, checkpoints listed in Sandbox's load menu, none for maps opened from that menu, and testing went on after the deadlock. The user confirmed solo only and on by default the same day, after comparing with GoldSrc's checkpoints (solo only, always on).

### Package 3c6: loading with other players, then on by default (2026-12-20; committed)

**In the original**
- Sounds go on from where they were after a load. This corrects 3c5, which said they start over: that was dhewm3, not the original. From reading Doom3.exe only, not run: the sound world's save holds its clock (writer 0x4f49f0). The reader (0x4f69e0 to 0x4f6f25) moves each sound's start and fade times by the difference between the clock now and the saved one (0x4f6e74 to 0x4f6e9b). The software mixer then reads the file at now minus start (0x4f7246, 0x4f791f). Only the OpenAL path plays a buffer from its beginning (0x4f76ae), and `s_useOpenAL` is 0 by default and in the installed DoomConfig.cfg. dhewm3 always uses OpenAL. So that a sound goes on is no known defect and no open choice any more; the user chose to keep it (option A).
- A GUI's transition under way goes on after a load. Also from reading only: the window's save (0x542820) writes each transition with its variable's name and 80h bytes of its own (0x5426c0), the reader takes them back (0x54f2b0 to 0x54f36b) and finds their variables again (0x542df0). In dhewm3 one stops where it was, which is what 3c5 built on.
- The autosave after a level change is the exe's: its name is made at 0x450760, which the function that moves to the new map calls (0x455620), unless the map was started with `devmap`. `com_disableAutoSaves` isn't in the installed exe; it's dhewm3's. From reading.
- What 3c1 to 3c5 took from dhewm3 alone and where it comes from: players' things after a load, scripts, movers, doors, events, `sys.random`, binds and `sys.waitFor` are the game DLL's, which dhewm3 runs as the original does as far as anything showed. Sounds, GUIs and the autosave are the engine's (Doom3.exe), and those are the three above. GUI state, window variables and timelines being kept (3c5) agrees with what the exe writes (0x542820: the window's times, flags, variables, timeline, transitions, then its children).

**What a load does to other players** (measured, comm1 with one client and then two, mc_underground and erebus1 with two)
- Sandbox shows each client a loading screen and has it drop its scene before the host builds the new one. A client gets the snapshot only when the host's scene has loaded, builds the map itself and then asks for the state. While the host holds the map (comm1: 3.0 s), no client has a map or a player. Nobody can be pushed, fall, trigger, use or shoot anything then. Points 1 and 3 of the brief needed nothing more.
- Each client gets a new player at a spawn point, as any late joiner does. Its clock goes from 0 to the host's in the first message.
- After the load, both clients differ from the host only as a client that joined late without any load does: movers between two game frames, GUI timelines a client starts when it first sees a GUI, colours that are expressions of time. Places, binds, hidden, doors, lights, parms, fx, pickups and props are the same.

**What was built**
- `Doom3EntitySync`: a client that asks for the state while the host still holds the map is answered once the map is back. Before, on mc_underground, the second client got the state from before the put-back (7 KB instead of 12.4: no GUI histories, lights missing).
- `Doom3PostedEvents`: an event's argument that is a player is kept as the SteamID (`SavedPlayer`) and looked up when the event runs. A player who isn't there is none. No shipped map checks who activated something (only monsters, in `trigger_entityname` and timers), so none can be blocked by it.
- `Doom3SaveState`: when the put-back fails half way and the map is loaded again, with clients the networked props go first, once every connection has been in for a second, and the map a second later. Before, clients lost 8 to 140 props on erebus1, see Found on the way.
- `Doom3Weapon`: whether a weapon taken from a map is saved follows the switch when it changes (`SavesMapChanged`). Only one that lay in the map counts. The `Doom3MapItem` of a taken weapon now goes on clients too.
- `Doom3Gui`: a GUI made anew from a save takes its parms from the entity's keys first. That was a 3c5 bug: mc_underground's crane screen showed gui_parm2 90 from the map instead of 0.
- `GuiWindow`: transitions under way are saved and go on (`transitions`). MapVersion is 3.
- `Doom3SoundEmitter.KeepState`'s comment says what the exe does.
- `doom3_save_map` is 1 by default. Help: "Whether saves keep where a Doom 3 map is, so that it goes on from there when they're loaded. With 0 a loaded map starts from its beginning. The host's setting counts".

**On by default**, because all conditions held on the final build: the continuation test and real saves pass, every failure case falls back to the map's beginning with one log line, also with two clients, host and two clients pass on comm1, mc_underground and erebus1, and nothing I know of leaves a map unfinishable that would be finishable without the switch. What can, and is the same with the switch off, is under Known defects.

**Changes in play**
- Loading a save of a Doom 3 map goes on where it was, unless `doom3_save_map 0`.
- A GUI animation under way goes on after a load instead of stopping.
- Clients' held weapons lose `Doom3MapItem`.

**Checked** on the final build unless it says otherwise
- **Multiplayer**, 1 host and 2 clients, sbox_run with the checkout's engine: comm1, mc_underground and erebus1 saved with a client in, loaded with both, the second client joining late beforehand as a control. A dropped map weapon (comm1), a prop held with the physics gun at the save (erebus1 and comm1), a level change comm1 to recycling1 with a save and load there, all the same on the three machines. The put-back failing half way, run 4 times on the build before and 3 on the final: 0 props missing, 255 items on each. An unusable state: one log line, map from its beginning on all three.
- **Flatgrass** with the default, host and two clients: no RPC sent or received in 12 s; the mount's per-frame code 218 ns on the host, 276 and 309 ns on the clients.
- **Holding stretched to 20 s** (erebus1), both clients arriving during it: both asked while it was held and were answered when it ended.
- **Host leaves** (erebus1, two clients): see Known defects.
- The machines' logs and the graphics driver showed no errors; no driver events all day.
- **Switch off**: comm1's save is 81820 bytes, as at 3c5, in a fresh editor.
- **The switch changed between taking and saving** (comm1): a shotgun taken with it on and dropped, saved with it off: the map's own once, where it lies in the map. Taken with it off and dropped, saved with it on: once, where it was dropped.
- **Old saves**: one with no state (3c1's `old_comm1`), one from 3c1 with players but no map part, and one each with map versions 1 and 2: all load with the map from its beginning. The versions 1 and 2 give one log line each, the others none, as they have no map part.
- **Real Sandbox saves** on alphalabs2, erebus1 and comm1: what differs is what 3c5 found (things drawn or worked out anew); the thrown prop goes on and comes to rest within a few units; sounds go on and none start. **The spoilt states** on comm1, 21 ways and the half-way failure: each starts the map from its beginning with one log line, and the good one in between goes on.
- **Continuation test** on 7 maps, each straight through and with seven saves: alphalabs2, mc_underground, comm1, cpu, commoutside, erebus1, phobos2. Script calls, threads and events are the same on all 7. Of every field, only what 3c5 found differs: the sign of a zero in `Doom3Rotating.placed` and a weapon's `smokePreviousMs`, a scene time.
- `dotnet build --no-incremental`: 0 errors, 87 warnings.

**Size, time and RPCs**
- A load with two clients on mc_underground sends each client one whole state of about 12.5 KB, once. The steady sync goes on as before the load, about 60 messages a second of about 1360 bytes. The engine's own object creates at the snapshot: 14 calls, 214 KB, the largest 63 KB. comm1: a state of about 11 KB, about 50 messages a second of 640 bytes.
- Time added to a save by the map part, by stopwatch, five saves each: mc_underground 10 to 29 ms (part of 86 to 93 thousand characters, about 5 MiB allocated; whole save 31 to 36 ms against 19 to 21 off), comm1 10 to 11 ms (65 to 74 thousand characters; 29 to 33 ms against 20 to 24), erebus1 4 ms (29 thousand; 17 to 20 ms against 15 to 17). One garbage collection pause of 1.1 ms in 15 saves.

**Found on the way**
- Any reload of the same map with clients can lose them props. The host unloads and builds the map again within about 100 ms, the map's objects have the same ids each time, and a client that gets the destroy and the create of one id in the same frame drops the create ("an object with that id already exists"): the engine only frees an object at the end of the frame. Fixed for the save's fallback. `Doom3LevelChange` to the same map does the same and isn't changed; no shipped map does it.
- A client's `Doom3MapItem` on a held weapon has the component id the reloaded map's item gets, and that item then came without its definition on clients (erebus1's flashlight). Fixed with the change above.
- The physics gun can't be pressed with `Input.SetAction` from editor scripts: the game reads its own input context. The test sets the action in every context.

**Known defects**
- **A change of host** (erebus1, two clients): the first client takes over with the same map and clock, the second follows, but nothing starts map scripts on the new host, and it has no `Doom3SaveState`. Sandbox didn't save there (`Save` gave false). This is older than saves and the same with the switch off.
- **Where a client's player ends up**: after every load each client's player is new, at a spawn point, with full health and no armour. Sandbox does that, also for late joiners and respawns. Where a map's start can't be reached from where the host is, such as behind a door that stays shut, the client is cut off until it uses noclip. Not counted on any map.
- A weapon dropped with a map that falls back to its beginning lies there twice, the map's own and the dropped one.
- After a load `fromMap` isn't known, so a weapon taken before the load, dropped, and saved after the switch was turned off lies there twice. The switch is on by default, so this needs someone to turn it off.
- From 3c5: a script variable holding a number that is used again for a new entity.

**For 3d**
- Saves are on by default with MapVersion 3. A change to the format needs MapVersion 4 and falls back cleanly.
- A host change leaves the map without scripts; a save made after one starts the map from its beginning.
- If 3d builds the autosave, its trigger is the exe's (0x455620, not for `devmap`).

**Not tested**
- A client's sounds and fx heard and seen after a load were compared as state, not listened to or looked at.
- Who had a GUI focused: focus isn't kept for anyone (3c5), so a client looks at it again.
- A player standing on a lift at the save in multiplayer: clients get new players at a spawn point anyway.
- A load while a client is still joining was only made to happen by stretching the hold.
- Transitions going on after a load were not compared with the original running; it rests on reading the exe.
- Two hosts in a row (a host change, then a load).

**Test tools** in `scratchpad\3c6`: `mpr\scen2.sh <map> <name> [acts]` (two clients, the second late as control, save, load, compare), `mpr\spoil.sh version|surprise`, `mpr\hold.sh`, `mpr\sess.sh` and `sess2.sh` (dropped weapon, physics gun, failure, level change), `mpr\cs\net.cs` (the engine's RPC counts), `mpr\cs\tl.cs` and `merge.sh` (timeline per machine), `mpr\cs\leave.cs` and `after.cs` (host change), `mpr\cs\phys.cs`; `mp\sp2.sh` (single player: old saves, real saves, spoilt, switch orders, cost, continuation). Doom3.exe readings: `exe\dis.py` over `s.asm`, `g.asm`, `ses.asm`, `ses2.asm`.

**Review** (mine): I read the whole diff and built it (0 errors, 87 warnings) and saw no process of the agent's left. I checked that a transition's variable always comes from a window (`GuiInstance.Find`), so writing one can't miss its window, and that a client asking during the hold is answered once by the host's update. The test results above are the agent's; I reran none.

### Package 3c5: the rest of a map's state in saves (2026-12-20; committed)

With `doom3_save_map 1` a Sandbox save now also keeps pickups, physics props, lights, shader parms, sounds, fx and GUIs, so a loaded map looks, sounds and plays as it did when it was saved. Still off by default. The part's version is 2; a save of version 1 starts its map from the beginning.

**In the original** (dhewm3 as a black box, save in the middle, load in a new process)
- Kept: a light's level, fade, colour and parm 5; a broken light stays broken, and a second trigger doesn't fire its targets again; shader parms and colours; `func_emitter` on or off; a running fx (a light's fade goes on, a delayed sound and model come at the same millisecond, what had ended stays ended); `sys.wait` on a sound's length; moveables at rest; a GUI's state, window variables and timelines, looping ones too.
- A moveable in flight goes on falling, one frame later, and comes to rest a few units from where it did without the load.
- Sounds, loops and one-shots, are heard again from the beginning of their file. A one-shot still ends at its start plus its length, and a fade goes on to the same end.
- Not kept: the random generator behind `sys.random`, which starts from the same fixed state after every load, and a GUI's running `transition`, which stops where it was.
- An entity variable in a script holds a number. `if`, `while`, `for` and `do` take any that was ever assigned as true, also when the entity has been removed; one that was never set, `$null_entity` and `getEntity` of nothing are false. `!e` is 1 when nothing has that number now. The same for globals, locals, fields and returned values. `e && x` and `e || x` don't compile.

**Changes in play, with the switch off too** (each as the original does it)
- `if ( e )` on a removed entity is true (`ScriptMath.IsTrue`); it was false. The mount's compiler finds 174 such conditions in the shipped scripts, counting both games: the AI scripts, the hand grenade and `map_alphalabs4`. The grenade clears its variable each time, and alphalabs4 tests right after `getEntity`, so nothing that runs today changes. It will matter for monsters.
- `func_explosion` is removed 2 s of game time after it's triggered (EV_Remove posted for 2000 ms, 0x100515cc). Until now it was hidden after 2 s of scene time, and a second trigger showed it again. 11 maps have some, enpro 34.

**What was built**
- Pickups: the loose weapons and ammo of a map get their number from `Doom3MapItem`, a component of its own. They don't get a `Doom3Entity`, so nothing that goes by that (sync, scripts, the pickup's ammo) sees them, `MapEntityCount` is the same, and no other number shifts. The component goes when the item is taken. A save has their places and speeds, and those taken are in `gone`.
- A weapon taken from the map and dropped again lies where it was dropped. It's an ordinary Sandbox object by then, so with the switch on it loses the `NotSaved` flag it had from the map, and Sandbox saves it.
- `Doom3Light`, `Doom3ShaderParms`, `Doom3SoundEmitter`, `Doom3Fx` and `Doom3Gui` have `IDoom3Saved`. What nothing has changed isn't written.
- Physics props: a record's `body` has the speed, spin, and whether it's asleep or held still. Place, speed and sleep are set last, after `ClearInterpolation`, so what movers did to a prop while the map was held doesn't count.
- A light or model that a running fx has made is made again with its place, time and colour.
- GUIs run on scene time, so a timeline is saved as how long it has run. Window variables that scripts set are saved as text, or as the variable they follow. A player who has a GUI focused at the save focuses it anew after the load.
- The order of a record's components is now fixed (by name), so the same state always gives the same text.

**Checked** on the final build in the editor from the checkout (engine dbda62e66) unless it says otherwise
- **Continuation test**, stepped by hand with fixed random numbers, 12 maps straight through and again with seven saves each, every one loaded into the map built anew: alphalabs2, mc_underground, comm1, cpu, commoutside, alphalabs3, recycling1, monorail, erebus1, 3, 4, phobos2. Each run was checked to have written new files.
  - Script calls, threads and posted events are the same on all 12, sound lengths too, which differed on three maps after 3c4.
  - Every plain field of the mount's components was compared every six frames, with nothing left out this time. What differs: the sign of a zero in `Doom3Rotating.placed`; a weapon's `smokePreviousMs`, a scene time; on comm1 for a while `readsTime` of one entity, which only decides how often its parms are brought up to date; on erebus3 and 4 two desk lamps in one sample, whose fade of no length ended an engine frame apart, sometimes the straight run's first and sometimes the other's.
  - Physics stands still in this test, and GUIs aren't in it; both are in the next one.
  - Saving again before the first frame gave the same text all 84 times, and so did 12 engine frames later.
- **Real Sandbox saves** on comm1, alphalabs2 and erebus1: a weapon taken, a light broken, a prop moved, one thrown and saved in the air, six GUIs clicked all over, looping sounds and one-shots under way. Every plain field of every component, every GUI variable and timeline was read by reflection just before the save and in the frame the map went on. What differs is drawn or worked out anew: movers' places between two game frames, GUI colours that are expressions of time, caches. The thrown prop goes on from its place and comes to rest within a few units of where it did without the load (20 in one run on erebus1). Sounds that were playing go on at their place, and no others start, apart from what movers begin in the meantime.
- **A weapon taken and dropped, and an ammo box pushed** (comm1): both where they were, the weapon once.
- **Unusable state** on comm1, 21 ways, 11 of them new: an item's place or number, a speed with two numbers, a speed on something without a body, a light's or an entity's parms, an unknown sound file, fx actions, a GUI window, a GUI file, global parms. One log line each, and the map starts over. So does a save without the part and one whose setting is made to fail. An unknown sound shader is accepted and plays the default sound, as anywhere else in the mount. This found three gaps in the checks, now closed: a missing GUI file was only noticed while setting, and too few global parms or a speed on something without a body were let through.
- **The state given to another map** or flatgrass, **a level change** from comm1 and a save during it, and a save made with the switch on loaded with it off: as after 3c4 (run on the build before the last, see the end of this list).
- **Switch off**: comm1's save is 81820 bytes, and so is the one of the last commit's build after the same steps, each in a new editor. Run on the final build too.
- **The look**: comm1 and erebus1 at fixed cameras are the same with the last commit's build and this one, and the same before a save and after its load (what's in the player's hand aside).
- **Flatgrass**: the mount's per-frame code takes 210 ns together (205 after 3c4).
- **One host, one client, a late joiner** (sbox_run, engine f2fd5de, build of 13:10), comm1. Pickups have the same numbers on both. Weapons the host takes are gone on both, with the switch off and on. A late joiner has the same pickups, lights and GUI states as the host (835 lines compared). Loading with the client connected also went well: both keep their weapons, and pickups, lights, GUIs and everything that stands still are the same on both. So are they for a client that joins after the load. No graphics errors. Dropping a weapon with a client connected wasn't tried, nor was the last change below.
- **func_explosion**: one made and triggered on comm1 shows at once and is gone after 2 s, also when it's triggered again after one.
- After the multiplayer run, the other maps, the level change, flatgrass and the pictures, only one thing changed: a weapon taken with the switch on loses `NotSaved`. Everything else above was run after it.
- `dotnet build --no-incremental`: 0 errors, 87 warnings.

**Size and time**: the part is 24 to 161 KB in the continuation test's 84 saves, most on mc_underground (13 to 78 KB after 3c4). Writing it took 3 to 33 ms there, 8 in the middle, by a stopwatch. A real save of mc_underground early in the map had 64 to 91 KB and took 35 to 40 ms as a whole, against 21 to 23 with the switch off. Putting it back took 10 ms on erebus1, 16 on alphalabs2 and 53 on comm1, by the mount's own log line. The engine's profiler wasn't used.

**Found on the way**
- A GUI can end the level while it's being clicked through: erebus1's `exit_erebus1.gui` did in the test.
- `Doom3StateFields.Value` gives the component's own value while a save is checked. What the rest is checked by has to come from the save (`Text`, `Has`, `List`, `Part`).

**Known defects** (with the switch on)
- A sound goes on from where it was, where the original plays it from its beginning. That's how the mount treats clients that join, and it's kept for the same reason.
- When an entity's number is used again, a script variable that held the old one means the new entity in the original. The mount doesn't do that.
- Clients keep `Doom3MapItem` on a weapon someone holds, as removing a component isn't sent. Only a host's save reads it, so it could matter only after the host has changed, and then only for a weapon dropped again.
- A weapon taken before the switch was turned on and dropped again is lost in a load. One taken with it on, dropped and saved after it was turned off should lie there twice after a load, as the map then starts with its own (from the code, not run).
- From 3c4: a player on something moving hangs in the air for a moment. Movers driven by `sys.random` go elsewhere than without the load; the original's do too, as its generator isn't kept.

**For 3c6**
- A load with one client connected worked on comm1. Not looked at: two clients, other maps, a client that does something while the map is held, who had a GUI focused, and sounds and fx as a client hears and sees them.

**For 3d**
- Nothing new.

**Not tested**
- A global parm after a load in the original, a half-used keypad there, and a map item taken there.
- Items that respawn: the original does it in multiplayer only, and the mount doesn't.
- Damage to props: the mount has none to keep.
- A named or bound weapon pushed away and then loaded. (erebus1's grabber, hidden and still, comes back as it was.)
- A prop held with the physics gun at the save.
- Particles that began with the map were compared in a few screenshots only.
- Two maps in one scene; a save with other game files.

**Test tools** in `scratchpad\3c5\mp`, as 3c4's, with `rich.sh <mount> <map> <acts>` (real save with one of each thing, compared by `..\dump.py` and `..\snd.py`), `savshot.sh` (shots before and after), `cs\fail.cs` with the new cases, `size.sh`, `cs\drop1.cs`; `3c5\mpr\itemcmp.sh` compares pickups, lights and GUIs of host and client. The dhewm3 probes are in `3c5\dh`, the results in `3c5\evidence`.

**Review**: I read the whole diff and built it (0 errors, 87 warnings). The test results above are the subagent's; I didn't rerun any. That sounds go on rather than start over is a choice for the user to confirm.

### Package 3c4: a save goes on where the map was (2026-12-19, finished 2026-12-20; committed)

With `doom3_save_map 1` on the host, a Sandbox save of a Doom 3 map keeps where the map is, and loading it goes on from that game frame: scripts, movers, doors, lifts, triggers, delayed events. It's off by default, as lights, sounds, fx, GUIs and pickups don't follow yet (3c5). Off, saves are written and read as after 3c1.

**In the original** (dhewm3 as a black box, agenttest room, save and load in a new process)
- A mover speeding up, one at full speed, an opening door, a light fade and a counting thread are the same in every common frame. A delayed relay, `sys.wait` and `waitFor` end at the same millisecond. Whether a sound fade is kept wasn't settled.
- It saves by itself only after a level change by `target_endLevel`, in the new map once the player has spawned (`Autosave_<map>`). Not for the console's `map`. Nothing in scripts, maps or defs asks for it, and `com_disableAutoSaves` turns it off. A new game from the menu wasn't tried.
- What's bound to a removed entity goes with it, in the same tic once the threads that are due have run: the master, then its children in the order they were bound, then theirs, each with its destructor and then its `SIG_REMOVED`. Their pending events never come. The disassembly says the same (`~idEntity` 0x1002f0d0, RemoveBinds 0x1001e260: unbind each child and post its `remove` for 0 ms).
- A thread in `sys.waitFor` on a mover that gets removed, directly or with its master, waits for good. `sys.waitFor` on nothing, or on an entity that's gone, ends the thread: "Entity not found for event 'waitFor'. Terminating thread."

**What was built**
- `Doom3SaveState.Map.cs`: the `map` part, and holding and putting back the map.
- `Doom3StateFields.cs`: `IDoom3Saved`, one method per component that names each field once. The same code writes, checks and reads. Movers, doors, elevators, rotaters, triggers, speakers and activators have it.
- `Doom3ScriptSystem.Hold` / `IsHeld` / `SetClock`: game time stands still from the moment a save with a `map` part is read until the map is back. No game frame runs and no trigger goes off.
- Scripts and posted events are put back in two halves: `Prepare` reads and checks everything or throws, and gives an action that only sets things.
- `Doom3Entity.IsGone` is the one test for "gone" (destroyed, or under something that is), used by the map part, `Doom3ScriptNames` and `Doom3PostedEvents`. `ScriptRuntime.Write` gets its numbers through `Doom3ScriptNames`.
- The players stay where the save has them while the map is held and put back, and what collides is teleported to its place. Before that, a player on commoutside's lift was pushed 45 units aside.

**Changes in play, with the switch off too** (each as the original does it)
- `Doom3Entity.Remove` removes what's bound to it: unbound at once, and its own removal run later in the frame. Until now bound entities had no destructor, no removed signal and kept their events, and went when the engine deleted the master a few game frames later.
- The two `sys.waitFor` cases above. Until now both let the thread go on.
- `Doom3PostedEvents.Service` drops events of an entity that's gone, as decided after 3c2.

**The order**: the map is built and started as always, with its time held. In the next update what was made at run time is made again under its numbers. In the one after, everything is checked, and then set: clock and `SpawnTime`, the spawner's next number, binds, places, removals, each entity's state, scripts, events, and last where the players stand.

**The part**: `version`, `count` (the map's entities), `frame`, `spawned`, `next`, `gone` (numbers), `made` (number and keys), `entities`, `scripts` (3c3), `events` (3c2). A record in `entities` has `n` and what differs: `at`, `turn`, `master`, `keepsTurn`, `off`, `hidden`, `model`, `keys`, and a component's state under `mover`, `door`, `elevator`, `rotating`, `trigger`, `speaker` or `activator`.

**If it can't be used** the map starts from its beginning, players and session keep theirs, and one log line says why. Everything is checked before anything is set, so there's nothing to undo but the entities made again. Should setting fail all the same, the map is unloaded and loaded anew.

**A save inside a game frame**: writing the scripts throws there, so the save has no `map` part and the log says so. Sandbox doesn't save inside one; this is from reading, not run.

**Checked** on the final code (afterwards only a comment changed), in the editor from the checkout, engine dbda62e66, unless it says otherwise.
- **Continuation test**, stepped by hand with fixed random numbers: 10 maps straight through, and again with seven saves each (eight sets of frames picked with doors, lifts, movers and delayed events under way), every one loaded into the map built anew. mc_underground, comm1, alphalabs2, cpu, commoutside, alphalabs3, erebus1, 3, 4, phobos2. (A further six maps passed on 2026-12-19's build: monorail, caverns1, cpuboss, hellhole, erebus6, phobos3.)
  - Script calls, threads and posted events are the same on 7 maps. On mc_underground, erebus3 and erebus4 one or two `startSoundShader` calls give another length. The shaders have `no_dups`, which skips the file the entity is playing, and that isn't saved before 3c5. On erebus3 the timing supports this; for the others it's inferred.
  - No mover, door, trigger, elevator or place differs, apart from the sign of a zero in `Doom3Rotating.placed`. What else differs is on 3c5's list.
  - Saving again before the first frame gave the same text all 70 times, and so did 12 engine frames later.
- **The same straight runs against 2026-12-19's build**, for the changes in play: the same script calls on 8 of the 10 maps (phobos2 was given other level triggers, so its posted events can't be compared). On commoutside and alphalabs2 a thread ends at a `waitFor`, both times because the test calls script functions in an order the game doesn't (one after its mover was removed, one from another map's script). In every map's own script, what it waits for by name is a mover or door that the mount makes, or is missing in the original's map too (cpu, delta2a, hellhole, monorail, recycling1).
- **Bound to a removed one**: a spawned child and grandchild, the child held by a script variable, each with a delayed event, and the child in another event's argument. The master removed, saved at once, loaded: it goes on, all three are gone, the variable reads as null, and the event that was left runs. On cpu the same with a map's own wall and a static bound to it.
- **Real Sandbox saves and loads** in real time, about 360 game frames compared after each: phobos2 the same; mc_underground (3 doors, 28 movers) and commoutside the same except movers whose script calls `sys.random`, whose generator isn't saved (`redthing_mover`; `gratelight_mover` and the two hell doors).
- **On a moving lift** (commoutside): the player is at the same place after the load and rides on. For about 0.3 s they're up to 11 units above the floor, as a save doesn't keep a player's speed.
- **In a new process**: the lift's save, loaded by an editor started after it.
- **The console**: `doom3_save_map 1` typed as a command takes effect in the editor and in `sbox.exe`.
- **Unusable state** on comm1: version, entity count, missing entity, missing master, bad value, a state for a component that isn't there, unknown class, unknown event, changed script, empty, no part, and setting it failing half way (forced from outside). The map starts over, nothing is there twice, players keep their things, time goes on, and the log says why. The state given to another Doom 3 map or to flatgrass: ignored with a log line, and time goes on.
- **Level change** from comm1, and a save during it, with the switch on and off: both load into the next map's start with the players' things.
- **Switch off**: save and load as after 3c1, and comm1's file has the same 81820 bytes. A save made with it on loads with it off (phobos2, from its beginning).
- **Flatgrass**: the mount's per-frame code takes 205 ns together.
- **One host, one client** (Steam's engine 7363f78 of 2026-12-20, in sbox_run), comm1, off and on: both players get weapons, clips, ammo and PDAs back. On: the same 2248 entities on both, and nothing that stands still is in another place. A removed entity's 14 bound ones are gone on the client too.
- **The look** after a load on comm1 is the same as before it (two screenshots), so the new engine's change to render attributes doesn't show there.
- `dotnet build --no-incremental`: 0 errors, 87 warnings.

**Size and time**: the text is 13 to 78 KB (mc_underground; 3c1's state is under 1 KB). Writing it takes 1 to 16 ms, now and then up to 36. The first time in a process it takes about 45, most likely its compiling. Putting back takes 5 to 60 ms.

**The 779 ms save** of 2026-12-19 didn't come back in some 35 saves. The first save of a process takes 106 ms on mc_underground without the map part and 129 ms with it; 70 and 86 ms of that is the JIT compiling Sandbox's and the engine's code. Later ones take 15 to 60 ms. So the map part accounts for tens of milliseconds at most; what took the rest that time isn't known. This was measured with a stopwatch and the runtime's JIT and GC counters, not the engine's profiler. Sandbox has no autosave (no such code in its addon), and the component isn't sent to clients, so nothing but a save writes the state.

**Found on the way**
- The engine ignores a new place that's nearly the old one, for position and rotation apart. After a load the last digits differed, which adds up, so places are moved away first and then set.
- A script runtime outlives a load and keeps its own time. When the clock went back, new threads waited until the old time came. `SetClock` sets it.
- Right after `UnloadMap` the component is still there and everything in the map is marked destroyed. A state read then had all 2283 entities as gone, and loading it would have given an empty map. There's no `map` part then now.
- A collider that's moved by its object is swept to the new place in the next physics step, pushing what's on the way. `Transform.ClearInterpolation()` afterwards makes the engine teleport it.
- After a load the clock jumps back and then forward. Everything that reads it is listed in `3c4\state-list.md`. Only `Doom3ViewKick` needed a change (70 degrees of kick if the clock went back under it), and on a host a load drops that object anyway. Nothing was found that matters with the switch off.

**For 3c5**
- `3c4\state-list.md` has every piece of state with what happens to it; `3c4\evidence\gaps_<map>.txt` has the entities and properties that differ. They're `Doom3Light`, `Doom3ShaderParms`, `Doom3SoundEmitter`, `Doom3Fx` (some `func_fx` that had gone stay), GUIs, global parms, and the speed of physics props.
- Light state changes the game: on alphalabs2 a light that didn't know it was broken broke again and set off its targets a second time.
- Most weapons lying in a map have no `Doom3Entity`, so no number. One that was taken lies there again after a load (7 of mc_underground's 8). They need a number first.
- `no_dups` needs the files an emitter is playing.
- Lights, sounds, particles and fx of the rebuilt map start at the map's start frame and then see the clock jump to the save's, as if they had played on since the map began.
- Places that 3c5 puts back for anything that collides need `ClearInterpolation` too, and physics props can be pushed by movers while the map is held, as the players were.

**Known defects** (with the switch on)
- Weapons taken from the map lie there again (see 3c5).
- A player on something moving hangs in the air for a moment after a load (see above).
- Movers driven by `sys.random` go elsewhere than they would have without the load.

**For 3c6**: each machine keeps its own players still, and a client's aren't, as it doesn't know that the map is held. A client gets the restored map as any late joiner does. Places and binds that were put back aren't announced to clients beyond what the sync system compares by itself. Not looked at: clients while the host's clock jumps back, movers under way, lights and sounds on clients, two clients, other maps, a client that triggers something while the map is held.

**For 3d**: the autosave belongs after a level change by `target_endLevel`, once players have spawned in the new map. Its name is the new map's.

**Not tested**
- A save with other game files; two maps in one scene; GUIs after a load.
- A map that never loads, or the component destroyed, while time is held: both let go, from reading.
- A client's clock jumping with the host's, from reading only.
- Destructors and removed signals of bound entities in the mount: their order is from the code, only that they go and when was seen.
- In dhewm3, `if ( e )` on a held entity that's gone took the true branch while `!e` was 1. Not looked into, nor what the mount does.
- Whether the original keeps a sound fade or its random generator.

**Test tools** in `scratchpad\3c4\mp`: `ed.sh start|wait|stop|ps`, `sand.sh <map>`, `run.sh host <script>`; `contp.sh <maps>` (continuation at picked frames), `cont.sh <maps> <frames> <ks>`, `reals.sh < <list>` (real saves), `cs\fail.cs`, `wrong.cs`, `going.cs`, `unload.cs`, `switch.cs`. Multiplayer is in `3c4\mpr` (`trio.sh` compares host and client). A copy of the code is in `3c4\code_copy`.

**Review**: I read both diffs (f46cd3e3 and what finished the package) and built them (0 errors, 87 warnings). The test results above are the subagent's; I didn't rerun any. Left for 3c5: the `if ( e )` question, as scripts test entities that way.

### Package 3c3: the script VM's state as JSON (2026-12-19; committed)

A map's scripts can be written to JSON between two game frames and put back, into the same runtime or a new one. Nothing calls it yet; 3c4 puts it into `Doom3SaveState`.

**What was built**
- `ScriptRuntime.Write( names )` and `Restore( state, names )` (`Script/ScriptRuntime.State.cs`). Inside a game frame both throw.
- `IScriptStateNames`: the host numbers and finds entities and thread owners, so the VM doesn't know `Doom3Entity`. `Doom3ScriptNames` does it for a map by `Doom3Entity.Number`.
- `Doom3ScriptSystem.WriteScripts( world )` and `RestoreScripts( world, saved )`, for 3c4. `WriteScripts` is null if the map's game has no script runtime.

**The format**: `version`, `time`, `frame`, `nextThread`, `scheduled`, `globals`, `threads`, `entities`, `removed`.
- Globals and object fields go by name with their type, and only if they differ from what they start as.
- A thread has its number, name, cause, owner, wait, due time, order, spawn args, frames and stack. Events posted with `RunLater` are entries in the same list, as they share its order.
- `entities` has those with a script object or somebody waiting for a signal.
- An entity is its number. One that's gone is its place in `removed`, so values that held the same one still compare equal.
- NaN and the infinities go as their bits, a string that isn't valid Unicode as its characters.
- Each function on a stack has a hash of its code with it (FNV-1a, 64 bits, over names and values rather than list positions). Signals only need the function's name, as they start it from its beginning.
- `sys.random`'s generator can't be written: a load goes on with a new one.

What can't be used throws a `ScriptStateException` that names the thread, global or entity, and nothing has changed. Everything is read and looked up first; after that only lists and fields are set.

**A disabled entity** counts as removed to scripts but still has its number. No place found in the mount, in Sandbox's own code or in the engine's inventory disables a map entity during play: hiding turns off its renderers, lights and colliders, a weapon or ammo that's taken stops being a map entity first, and the spawner does it for a moment while making one. Its object and signals are saved anyway, as it costs nothing. Whether it's disabled isn't: after a load it counts as removed only if it's disabled again (see below).

**Checked offline** (a harness around the VM's own source files)
- The 162 probe scripts, written and read into a new runtime with new entities twice a frame (31,320 times): same output as without. 87 of them run, 75 test compile errors. The 87 were also carried on in a new process every 13 frames (1,218 processes): same.
- A script made for what they miss (NaN, -0, held entities that are gone, signals, posted events, spawn args, nested calls, waits for threads and entities, owned threads): same both ways.
- 24 kinds of unusable state, and writing inside a frame, with a weapon's thread, with an owner that has no number: each says what's wrong and changes nothing.
- Hashes: the same in two processes for all 1,713 functions of the base game and 2,578 of RoE, all different from each other. Another hash for a changed constant, string, entity name, operator or condition; for locals renamed, swapped or added; for another global or one of another type; for a field moved or renamed; for a called function with other parameters or another result. The same one for comments, for other functions, globals and object types in front, and for a change inside a called function.

**Checked in s&box** (all in the editor from the checkout at ac2ca5bcf, nothing on Steam's engine)
- 39 maps, every map of both games except `pdas`: stepped by hand as in 3c2, with scripts and posted events written, read into a new runtime and put back every 4 frames, about 19,600 times in all. Script calls, threads and posted events are the same as in a run without, line for line. For 3c2's 14 maps the runs without are also the same as 3c2's, from before the engine update.
- Entity state has the few differing lines per map that 3c2 had too. Two runs stand out, both through lights: a plain one of delta2b (about 700 lines) and one of hell1 with round trips (1,832 lines: five lights whose moving texture was followed in that run only). Repeated, delta2b twice plain and once with round trips, hell1 twice each, all agree with each other to within 80 lines. So it comes and goes with or without the round trips; the cause wasn't found.
- commoutside's lift and alphalabs3's crane, which only GUIs start, were driven by their script functions. The lift is the campaign's only use of signals. Its signal was saved 192 times and raised once, and the lift stopped the same way in both runs.
- A state written on caverns1 with one entity disabled and one removed, and read after the map was loaded anew and the first disabled there again by hand: two globals with the same entity still compare equal, both count as removed, the disabled one has its signal, and it's back for scripts once it's enabled.
- `dotnet build --no-incremental`: 0 errors, 87 warnings.

**Size and time**: the most on any map is 8,024 characters (mc_underground, 27 threads), then cpu with 7,901 (29 threads) and caverns2 with 7,721 (32 threads). Writing takes 0.1 to 1.7 ms on average by map, at most 12.7 ms. Parsing and putting back takes 0.1 to 0.9 ms, at most 10.3 ms. Most of it seems to go to finding the map's entities, as it follows their number more than the text's length. These were scripted runs, not a player's.

**Review**: the main session read the whole diff and built it (0 errors, 87 warnings); all runs are the subagent's.

**Not explained**: before the engine update the editor ended once, at about 19:01, after at least 200 round trips on mc_underground. There was no crash record, graphics error or shutdown line. It may have been closed by hand for the update. After the update the same map ran four times with round trips (609 each) without trouble.

**For 3c4**
- Order: the game clock; then every entity under its number, those spawned at run time included; then the movers' state; then the scripts; then the posted events. A thread waiting for an entity goes on as soon as that entity isn't busy, so its mover has to be moving again before the first game frame.
- Spawned entities matter already on comm1, whose script holds `func_mover`s it spawned. Without them the scripts' state is refused ("global map_comm1::pipe1 is entity 2283, which isn't there").
- They need the same numbers, not just to be there. comm1's script spawns six of them 3 s after the map starts and more later, and the spawner counts on from the map's last number, so a fresh start can give a saved number to another entity. `Doom3Spawner.nextNumber` has to come back too.
- `RestoreScripts` replaces every thread of the runtime, but not what the new map's start has already spawned, bound or set. Best is not to run that start at all when there's a state to put back; after it, it mustn't run again.
- If anything can be disabled at a save, disable it again before the scripts are read: `Restore` doesn't do it, and a rebuilt map has it enabled.
- All of a game's scripts share one runtime, so its state includes threads that belong to no map.
- An error leaves what the new map's scripts were doing, so a save that can't be used can fall back to a fresh start of the map.
- `sys.trace`'s last result isn't saved. The one map script that reads it does so in the same frame. The AI scripts need checking when they run.
- Weapons have runtimes of their own, which aren't written.
- Raise `StateVersion` if an instruction's meaning changes: the hashes don't show that.

**Not tested**: a state written to a real Sandbox save; a real map carried on in a later session or after a load (only its state was looked at); two maps in one scene; clients; script objects of a real map, as no campaign map makes any yet.

### Package 3c2: posted events hold a name and an argument (2026-12-19; committed)

What an entity does later was a closure, which a save can't hold. It's now an event's name, the component it's for, its due time, its order and at most one argument. Nothing writes them into a save yet; that's 3c4. The order, timing and cancelling are as they were.

**What was built**
- `Doom3PostedEvents`: the list, one table from name to what it does, and `Write( world )` / `Restore( world, list )` as JSON. `Doom3ScriptSystem.Post` and `CancelPosted` take a name where they took a closure and a tag.
- The names are the game's own, from the event definitions in the base and Resurrection of Evil dlls.
- A script's `remove` is run between script threads, by the script runtime and not by this list. It was a closure too (`RunLater`) and is now a script entity and a name, run through the same table (`IScriptHost.RunPosted`).

| Event | Argument | Posted by |
|---|---|---|
| `<triggerAction>` | activator | triggers with a delay, count triggers |
| `<immediateremove>` | none, or the entities to remove first | triggers with a negative wait, `target_show`, `func_remove`, a script's `remove` |
| `<timer>` | none | `trigger_timer`, timer speakers |
| `activateTargets` | activator | `trigger_fade` |
| `gotoFloor` | int | elevators |
| `postArrival`, `<initguitargets>` | none | elevators |
| `setLinearVelocity` | vector | moveables with `init_velocityDelay` |
| `levelTrigger` | the trigger's name | a map's start |

- Two differ from the game's. Its `levelTrigger` has no argument. Its idTarget_Remove (0x10097150) posts one `<immediateremove>` to each target and one to itself; the mount keeps one event with the list, as before. It only matters if the `func_remove` itself goes first: then the mount's targets stay and the game's still go.
- **In the list**: `due` (game time in ms), `entity` (number), `event`, and the argument under `int`, `string`, `vector`, `entities`, `activator` (entity number) or `player` (SteamID).
- **An unknown name is an error**: putting a list back throws and leaves the pending events as they were. So do an entity that isn't there and an event its entity doesn't have. At run time it's a warning in the log.
- An activator that's neither a map entity nor a player with an owner is saved as none, with a warning.

**Checked**
- The 162 probe scripts print the same (four outputs differ only in source paths inside stack traces). They never reach `RunLater`; the maps do.
- Traces of 14 maps, the old build in two editor sessions and the new one in a third: mc_underground, comm1, alphalabs2, cpu, monorail, caverns1, cpuboss, hellhole; erebus1, 3, 4, 6, phobos2, 3. Game frames are stepped by hand with fixed random numbers and a pinned view, and the triggers (not `trigger_touch`), targets, timers, elevators and a fifth of the timer speakers are set off in turn (`target_endLevel` is taken out). Script calls, threads and posted events are the same line for line, between the old runs and between old and new. Entity state has a few differing lines per map in either comparison (things that depend on engine frames, not game frames).
- Every event was reached from every kind of entity that posts it; `trigger_timer`'s three posts weren't told apart. `setLinearVelocity` only came from mc_underground's own moveables, 6 times. No campaign map sets an elevator's `returnTime` or `pauseOnFloor`, so those were set by hand; a `func_remove`, `target_show` and fade were also spawned for it. A script's `remove` ran 94 times.
- With the events written to text, read and put back every 4 frames (7368 times, up to 42 events), the event and script traces are the same too.
- In real time: delayed triggers on comm1 and hellhole act after exactly their delay, comm1's two level triggers go off on recycling2 in its first frame, and hellhole's `startrescue` goes on after its 1 s fade. No Doom 3 errors in the log.
- 3c1's leftover: host and client on comm1, saved, ammo changed, loaded. Both got clips, reserve and weapon in hand back. The client was polled through the load and never had a `Doom3SaveState`.
- `dotnet build`: 0 errors, 87 warnings.

**Review**: the main session read the whole diff and built it (0 errors, 87 warnings); all runs are the subagent's.

**Small differences**: the moveable's body is looked up when the event runs, not when it's posted. A second script `remove` of an entity in the same frame does nothing, where it used to tell the clients twice. An event takes less memory than a closure did, from reading the code.

**Found, not changed**
- A removed entity's event that's already due can still run, because the component stays valid until the engine deletes the object. The game drops it at once. In the test that removes a `func_remove` right after activating it, its target went in 7, 6 and 7 of 14 maps (old, old, new): engine timing, the same in both builds. With the events put back every 4 frames it went in none, as `Write` leaves out events of an object that's marked destroyed. This shows in entity state only, as the recorder skips such events too. **Decided for 3c4:** `Service` takes the same rule, as the game does.
- Entities removed well before a delayed event was due (52 a run) behave the same in every run.

**For 3c3**
- `ScriptThread.posted` and `postedFor` are part of a runtime's thread list, with no thread number. They run in the frame they're posted in; one posted outside a frame waits for the next, and can then be pending at a save.

**For 3c4 and 3c5**
- Restore the clock first: due times are absolute. Restore the events after the components' `OnStart`, which posts timers and `<initguitargets>` again; `Restore` replaces what's there, but not what's posted after it.
- With an event goes state in fields: `nextTriggerTime`, a count trigger's `count` and `spent`, a timer's `on` and `started`, a speaker's `timerOn`, the elevator's state and floors.
- Entities spawned at run time have to be back, with their numbers, before the events.
- A client isn't there yet when a save is loaded, so a pending event whose activator was a client's player gets none (3c6).
- Other delayed work a save would lose: `func_explosion` hides itself again through `Invoke( 2, ... )` in scene time; fx entities have a posted list of their own, already plain data (`FxEntity`); doors, movers and light fades keep times in fields; GUIs run on scene time, not game time. `MoverMotion`'s three delegates are set at init and hold nothing. Projectiles' fuses and `Invoke`s, weapons' brass and muzzle flashes aren't map state.

**Not tested**: posted events with a client connected, beyond the load above; `Restore` in a newly loaded map; two maps in one scene; a list with an activator that can't be saved.

### Package 3c1: saves, the first stage (2026-12-19; committed)

A Sandbox save of a Doom 3 map now keeps players' clips, reserve ammo, weapon in hand, the soul cube's health and Resurrection of Evil's powers, and the session's PDAs, videos, emails, objectives and level triggers. The map itself still starts from its beginning.

**In the original** (dhewm3, black box; mc_underground and erebus1, saved in one process and loaded in a new one):
- Powerups go on with the time they had left: invisibility 29.0 s before the save and 28.5 s at the first reading after the load, then counting down; invulnerability 12.0 s and 11.5 s. From `agentScreenFx`.
- Health, armor, the weapon in hand, its clip and its reserve are unchanged: machine gun 7/45 in both games, base shotgun 7/12, armor 50. Read off the HUD and weapon screens, as a trace ends at `loadgame`. Clips of weapons that weren't in hand weren't read.

**How Sandbox loads** (run, with the component):
- The property is set seconds before the new worldspawn's `OnStart` (3.4 s on comm1).
- With the same map loaded, nobody else connected and the MapInstance's JSON unchanged, Sandbox keeps the map and sets nothing. A text that never reads the same makes every load a full one. Repeated loads work, and Sandbox's cleanup leaves the same after a load as on a fresh map. Undo wasn't tested.
- Until now it was run-time entities saved under the MapInstance that forced full loads (comm1's pipes, mc_underground's unbound bridge pieces).
- Weapons are back before the map starts. One taken from a map comes back too, because Sandbox gives it again by its prefab; dropped on the ground it still isn't saved.
- The host's player doesn't fall while the map loads.
- **The mount's scene systems outlive a full load.** Its PDAs, level triggers and game clock simply went on. A restore has to replace what's there, and later packages can't count on empty posted events or script state.
- A connected client's player isn't kept: its player disappears from the host and Sandbox makes a new one with full health at a spawn point. From reading the engine, that's the client dropping its scene. Flatgrass without Doom 3 content does the same.
- A save after an in-place level change loads the second map.

**What was built**
- `Doom3SaveState`, on the MapInstance's object, on the host, only while a Doom 3 map is loaded. One hidden string property; the class comment has the format.
- Run-time entities, unbound map entities and the grabber's filter are `NotSaved`. What a player places from the menu is saved as before.
- The session is restored before the map's scripts and level triggers start, so triggers for that map fire.
- A player gets theirs once their connection is in, which for a client means on the new player. One who isn't there stays in the text, and in later saves, until they join. Missing Doom 3 weapons are given after a second.
- `TopUpNewClip` would have filled a restored clip on the first raise, so the host marks those weapons (`KeepsClip`) as they're added.
- A save during a level change is marked `arriving` and puts everyone at the next map's start. A load in the middle of one makes the mount forget the change.

**Text**: a line `doom3-save 1 <guid>`, then JSON: `map`, `arriving`, `parts` (`session`, `players` by SteamID). Unknown parts are skipped. An unknown format or another map gives one log line and is ignored.

**Checked**: comm1, mc_underground, recycling1 and erebus2 alone; comm1 and recycling1 with a client connected, and comm1 with one who joined after the load. Also a fresh process, a save from before this package, flatgrass with and without a Doom 3 weapon, and a level change. `dotnet build`: 0 errors, 87 warnings.

**Review**: the main session read the whole diff and built it (0 errors, 87 warnings); all runs are the subagent's. It added one thing, run with 3c2: the property's setter marks the component `NotNetworked`. Until then that was only done as the map started, so a client let in during the seconds before would have been sent the text.

**Gaps**
- Clients lose saved health, armor and position at a load (the engine, see above).
- An absent player's saved body stays standing on the map, ownerless, beside their new one (Sandbox).
- On a map that isn't Doom 3's there's no component, so clips and ammo are still lost there.
- Sandbox puts its best weapon in the player's hands during the load. If that's a Doom 3 weapon that was never taken out, it counts as taken out from then on, so its clip isn't filled on the first raise.
- Helltime's loop sound doesn't start again after a load. Whether the original's does wasn't checked.
- Not tested: Resurrection of Evil with a client or without Doom 3 mounted, two clients, a dedicated server, a save with a held grabber object, objectives and emails (nothing writes them yet).

### Package 3b: the end of the campaign (2026-12-19; committed)

#### Findings

**What ends the game is the credits GUI, not `target_endLevel`.** The last command of `guis/credits.gui` is `endGame`, which Doom3.exe (0x532e90) answers with `g_nightmare 1` and `disconnect`. Both maps also have an `endOfGame` entity, which does the same (base gamex86.dll 0x1009aa28, d3xp 0x100af848), but only a camera view targets it, and activating a camera doesn't activate its targets (base 0x1001acf0, d3xp 0x1001def0). Stopping one does, which these endings don't do. In the dhewm3 traces neither entity is ever activated.

3a's exit tables gave the camera views as the exits of `hellhole` and `hell`; they're corrected now.

**What starts them** (from the maps and defs, not run): killing the cyberdemon activates `cyberdeath`, a relay into nine camera animations; `startrescue` is a frame command (frame 226) of an animation in `def/map_hellhole.def`. Killing the maledict leads through the rocket, fly-in and heart cinematics to `trigger_once_death`. So even the start of both needs actors and cameras.

Both endings were traced in dhewm3 with `maplogic 0`, so the maps' `main()` didn't run. Seconds count from the trigger.

| `hellhole`, from `startrescue` | |
|---|---|
| 0 | Fade to black; at 1.0 the player is moved to 72 -1522 154 |
| 3.0–15.0 | Ship flyby, fade back at 7.0, the rescue team comes in (two sentry bots, two marines) with sound and music |
| 15.0–40.5 | The rescue video (`guis/movies/rescue.gui`) with its voice track |
| 41.0–44.0 | Two radio lines, fade to black |
| 45.5 | `ending_cam_1`, 22.5 s: hell, Betruger as the maledict |
| 69.5 | `ending_cam_2`, 2 s; the credits music starts in it |
| 71.5–152.5 | Credits, 81 s, then `endGame` |

| `hell`, from `trigger_once_death` | |
|---|---|
| 0–20.7 | Three camera animations of the maledict's death. The picture goes to white during the last; McNeil's last line at 16.8 |
| 20.7 | `trigger_credits`: camera on the credits' room, still white |
| 24.7–165.7 | Credits with music, 141 s, coming out of the white in the first seconds, then `endGame` |

On `hellhole` a key press during the credits leaves at once (`disconnect` on the camera). RoE's camera doesn't have that key. Read in the dlls, not run.

**Neither ending can be reached in play yet.** The bosses have no AI and can't die (Phase 5). Started by hand, both stop at their first camera animation, because the mount has no cameras. `hellhole` stopped even earlier, at its first entity: `trigger_fade` didn't activate its targets. The game does that when the fade is over, `fadeTime` seconds on, 0.5 by default (base 0x1009ebd0, d3xp 0x100b3e50).

#### Code

- `Doom3UnfinishedTrigger`: `trigger_fade` activates its targets after `fadeTime`. The fade itself still isn't drawn. Of all shipped fades with targets (also in mars_city1, enpro, cpu, monorail, erebus1), only `hellhole`'s start anything but another fade.
- `Doom3Gui`: the `endGame` command, passed to `Doom3LevelChange`.
- `Doom3LevelChange.EndGame`: both ways of ending go here. Host only, once per map: it writes one log line and changes nothing else. A host that never looks at the credits doesn't get there, as GUIs only run while they're in view; nothing depends on it.

**What players are left with:** the map, with their view and controls as they were. The mount doesn't close the session, disconnect anyone or load another map. Nightmare has nothing to unlock in Sandbox.

#### Verified

Packaged build. Timings below: the sbox-public checkout's editor, host alone. The rest, with multiplayer: a folder of its own with the installed engine (26.12.19-f2fd5de), since the checkout's `sbox.exe` doesn't start (`game/addons/menu/.bin/package.local.menu.dll` is missing). Build: 0 errors, 87 warnings, as before.

| | Original | Mount |
|---|---|---|
| `hellhole`: flyby, rescue music, video, last radio line, Betruger's music | 3.00, 7.00, 15.00, 44.00, 45.40 s | 3.05, 7.05, 15.05, 44.02, 45.45 s |
| `hell`: `trigger_credits` to credits and music | 3.98 s | 4.02 s |
| `hell`: credits to `endGame` | 141.0 s | 141.0 s |

- The mount was sampled every 0.04 s.
- Credits on `hellhole`, triggered by hand, run to their black end and `endGame`. Text and logo were looked at, not compared with the original pixel by pixel.
- **Once per map:** `endOfGame` by hand logs one line, and a second time nothing. A level change after it (`hellhole` to delta5) works and resets the flag.
- **Host and client, `hellhole` from `startrescue`:** the client hears the same 12 sounds within 0.04 s of the host. The rescue video, triggered by hand, plays on both.
- **Credits with a second client joining during them:** one log line on the host, none on either client. All three stay connected, on the map and where they stood. The credits took 81 s by the GUI's clock, as in the original. In game time it was 79.1 s, because the game clock lost 1.9 s to hitches while the client joined.
- **The late joiner's credits start from the beginning** on their own machine, as the host's GUI history replays the trigger. They run to black, and their `endGame` does nothing.
- **Level change with a client:** both arrive on delta5, each at a start place of their own.
- **Other fades, with a client connected:** mars_city1's one fade with targets and five of erebus1's eight, started by hand, lead only to the next relay and fade, at their own times. No Doom 3 errors in the host's log.

No graphics errors or driver events in any run.

#### Review

The main session read the whole diff and built it (0 errors, 87 warnings). All runs are the subagent's.

#### Not tested

- The endings from the boss's death, as bosses can't die yet.
- The fades of enpro, cpu and monorail, and three of erebus1's (`trigger_fade_3`, `_5` and `_9`). By the map files they only lead to another fade too.
- `hell` in multiplayer. RoE's credits weren't looked at in the mount.
- A dedicated server.
- That view and controls stay as they were is from the code: `EndGame` only logs.

#### Open

**The endings as the original shows them need a cinematics package** (Phase 6, after the AI of Phase 5, or before it if cinematics are wanted earlier: mars_city1 and erebus1 have the most). It takes:

- `idCameraView` and `idCameraAnim`, with a reader for `.md5camera`
- fades, and `info_player_teleport`
- `idAnimated` actors and cinematic characters, with their frame commands
- players held and their HUD hidden meanwhile, skipping, and what one player's skip does to the others
- late joiners, and clearing camera and fade on a map change

Fades shouldn't be drawn before cameras exist: many fades to black are only lifted by what a camera activates, and players would stay in the dark.

A second exit of delta2a (`tim_target_endlevel_1`) is also behind a camera animation. Its other one, `target_endLevel_1`, isn't. No other campaign exit has only camera or AI entities leading to it by the maps' target keys (read offline; scripts weren't followed).

### Design for 3c: Sandbox saves (2026-12-19)

Research, with file and line: `Docs/sandbox-saves-research-2026-12-19.md`. It was done by reading, and what it marks [I] hasn't been run.

**The problem.** Sandbox saves the difference between the scene and its file, and leaves a map's objects out. So the save has the map's name and the players, and nothing of the Doom 3 map. Loading either leaves the map as it is (alone, same map, nothing different on the map's object) or starts it over. Clips and reserve ammo aren't kept for any weapon, Sandbox's own included.

**Chosen: save everything, scripts included, in stages.** Finishing a Doom 3 map depends on its scripts. Saving entities without them costs most of the work and can leave a map that can't be finished; saving only the players restarts the map each time. That last one is the first stage, and what's left if the rest doesn't pass its tests.

- **Where it's kept:** a component on the `MapInstance`'s own object with one string property, as GoldSrc's `CheckpointLoader` does. It needs no reference to Sandbox. Not networked.
- **Only on a Doom 3 map.** With a Doom 3 weapon on another map nothing is added: the component would go into saves of maps that aren't the mount's, and make each of their loads a full one. Ammo is lost there as it is for Sandbox's own weapons.
- **Its text never reads the same twice.** If it equals the saved text, Sandbox keeps the map as it is and never hands the text back. So each load on a Doom 3 map is a full load.
- **On load:** the map is built, its start scripts are held back, and no game frame runs until the clock, entities, scripts and posted events are in place. Players' ammo is set when Sandbox has given their weapons back.
- **If the text can't be used** (other format, or a function on a saved stack has changed since): the map starts over, players keep their things, and one line is logged.

| # | What | Landing check |
|---|---|---|
| 3c1 | What the research only inferred is tried first. Then spawned and unbound entities are kept out of the save file, the component, and players and session: clips, reserve ammo, weapon in hand, PDAs, level triggers | Same before and after a load, alone and with a client |
| 3c2 | Posted events by name instead of closures | Entity and script traces don't change |
| 3c3 | Writing and reading the script VM | Offline: the probe scripts, saved and restored at every frame, print the same |
| 3c4 | Clock, held start, placement, movers, doors, elevators, triggers, speakers. Off by default | The continuation test below |
| 3c5 | Pickups, physics props, lights, parms, sounds, fx, GUIs | The same |
| 3c6 | Loading with a client, joining after a load; then on by default | Host, client and late joiner |

**The continuation test.** Saving, loading and saving again only shows that what's written is restored, not what was never written. So a map is also run for N frames without a break, then again with a save and load at frame k, and the two are compared at frame N: entity state, script trace, entity trace. On maps with long scripted sequences. It stays off by default until this passes.

**Checked in the original before 3c4 and 3d:** whether clips and powerups survive a save, whether scripts and movers go on exactly, and when the game saves by itself.

**Decided for the user, to be confirmed by them:** a save goes on inside the map; a save whose scripts no longer match restarts the map with a log line; powerups do what the original's saves do; checkpoints (3d) are for one player only, as in GoldSrc, since each load sends every client through a loading screen. (All four confirmed by the user on 2026-12-20, checkpoints with on by default.)

### Package 3a5: engine workarounds that can go (2026-12-19; committed, not yet installed in Steam's folder)

Audit: `Docs/engine-workarounds-2026-12-18.md`. Engine 26.12.19-f2fd5de, source read at sbox-public 3911a06e4 (the installed build isn't in that checkout).

#### Findings

- **Translucent draws:** the renderer takes a material as blended if a feature called `F_TRANSLUCENT` or `F_ADDITIVE_BLEND` is on and selects code. The mount's was called `F_BLEND`, so none of Mars City 1's 116 blended materials counted. Renamed, all 116 do.
- **The old override also drew something twice:** on models whose haze is drawn last, an invisible stand-in takes the haze's place. The override put the haze material back on it (one draw each on Mars City 1's two dropships and its hangar).
- **Haze didn't bend on maps without fog lights**, before this package. `Doom3FrameCopy` bound its copy in a command list after the sky, but the engine now gives each camera stage attributes of its own and drops them when the stage ends, so no model saw it. With the bend multiplied by 20, Mars City 2's windows still didn't move. Maps with fog lights were right, since the fog pass copies and draws in one list. When this broke isn't known.
- **The engine's own copy isn't good enough:** it bends, but it's taken for the first reader in the translucent pass. Smoke that the camera is inside can be drawn after that, and haze then cuts holes in it (Mars City 2's vents; dhewm3 has none).
- **Sounds:** the engine no longer mixes the newest 64 sounds but the loudest, so culling isn't needed to keep near sounds audible. It still saves time.

#### Code

- `surface.shader` and the C# that reads it: `F_BLEND` is now `F_TRANSLUCENT`, same values (0, 1, 2). The material's `translucent` attribute stays; scene objects go by it.
- `Doom3TranslucentDraws` is gone, with its calls in `Doom3Fx`, `Doom3Projectile`, `Doom3Weapon` and `MapLoader` and the fields that served them.
- `Doom3FogLights` draws haze on every map that has it: the fog pass if there are fog or blend lights, then a copy of the frame, then what's tagged `doom3_drawn_last`. `Doom3FrameCopy` is gone. New profiler scope: `Doom3FogLights.ScanDrawnLast`.
- `Doom3ParticleMesh` still copies the frame for itself: the game copies it after the earlier stages of the same explosion, and the engine's copy is made once a view.
- `Doom3SoundEmitter.CullByDistance` stays. Comments corrected there, in `TextureLoader.Create`, `MapBatches.BuildPostProcess` and the shader.

#### Verified

Packaged build in a folder of its own. Build: 0 errors, 87 warnings, as before.

| | Before | After |
|---|---|---|
| Blended draws sorted as translucent, Mars City 1 / 2 | 574 / 947, by the override | 571 / 947, without it (the 3 are the doubled haze) |
| Row of test models on flatgrass, no override, first frame | 0 of 10 | 10 of 10 |
| GPU, Mars City 2 at the start, 1138×551 | 0.94 ms (one capture; the two before it, 1.87 and 2.27, were soon after the load) | 0.95 to 0.98 ms (three) |
| Median frame there | 5.4 to 5.6 ms (9.2 in the first capture) | 4.8 to 5.2 ms (within the noise) |
| `Doom3FogLights` and `Doom3FrameCopy`, CPU a frame | 0.003 ms | 0.03 ms (looking for haze objects twice a second) |

- **Pictures, same cameras:** 16 on Mars City 1 and 11 on Mars City 2 are the same for the rename alone, apart from lights that flicker, smoke and the sky. Glass, a decal in front of glass, a multiply material, plasma bolts, the BFG's ball and the view models match. The editor's view without play: 590 of 590 draws, glass right.
- **Haze:** Mars City 2's windows now bend as in dhewm3, with no holes in the smoke. Haze in fog (Mars City 1) is unchanged.
- **Sound culling, on and off:** Mars City 1: 8 to 16 sounds against 102 to 104. Mars City 2: 40 to 50 against 261 to 264. Without it the main thread takes about 0.2 to 0.3 ms more a frame on Mars City 2. Every sound in range had a voice both ways, on the host and on a client.
- **Multiplayer** (flatgrass, Mars City 2): the host, a client and a late joiner see each other's plasma guns and bolts, glass and haze. The late joiner came after the first client had left, to keep video memory down while the user was playing.
- **Flatgrass:** no messages, no camera tag, 198 ns for one call of every callback, 0 bytes. The tags go when a map is left.
- **An old save that names a removed component** loads with a "Missing Component" warning and nothing else.

#### Review

The main session read the whole diff, built it (0 errors, 87 warnings), looked at the haze pictures against dhewm3 and checked in the engine's source that `Doom3FogLights` doesn't run in scenes being edited, so its camera tag isn't saved there. All runs are the subagent's.

#### Not tested

- A fog light switched on or off during play, which now records the list again.
- The expansion's maps, and a map without any haze.
- An fx that draws a mesh: none of the models that the shipped fx name is in the game's files.
- The engine's copy for particles.

#### Open

- **A client keeps flatgrass's sun and sky** when the host gives its `MapInstance` a Doom 3 map in the same scene, so the map is far too bright for it. A client that joins later is fine. Seen once. By reading the engine (3911a06e4), not the mount: `MapInstance.UnloadMap` on a client skips children whose `NetworkMode` is `Snapshot`, as all of flatgrass's are, and the host sends no removal for them. The menu's map change (`Game.ChangeSceneAsync`) gives clients a new scene, so this cause doesn't cover it, but the user sees objects persist on that route too, without the mount (2026-12-19); cause not found by reading, not run. Doom 3 map to Doom 3 map isn't affected (its objects are `Never`).
- Haze doesn't bend in the editor's own view, or on a Doom 3 model placed on another game's map (the second by reading).
- `ScanDrawnLast` takes about 0.5 ms twice a second. Having haze objects register themselves would remove that.

### Package 3a4: nothing sent and nothing done without Doom 3 content (2026-12-19; committed)

#### Findings

- **What was sent:** in any session, on any map, the host sent `ReceiveSync` about 46 times a second (1,931 in 42 s, 70 KB) and each client that joined exchanged `RequestSync`, `HostSendProgression` and `ReceiveProgression`. A client without the mount logged 936 "Unknown Static RPC type" errors in about 20 s.
- **What else ran:** 22 callbacks a frame, which kept clocks, sync stamps and playback going. `Doom3LightCull` added its tag to the main camera's `RenderExcludeTags` in every scene of every game, editor scenes included. That property is saved with the scene.
- **The tag is in saved files:** `doom3_light_culled` is in two scenes of another project on this PC, `largescenegi/Assets/scenes/gi_terrain.scene` (line 318) and `gi_test.scene` (line 1109). They weren't edited. The tag does nothing there and can be taken off the camera by hand.
- **Only installed, not used:** see the last part.

#### Code

- **The rule:** a scene has content while it has a Doom 3 map, an enabled Doom 3 entity or a Doom 3 weapon (held, put away or lying about). `Doom3ScriptSystem.HasContent` is the one answer. Entities and weapons register themselves, so nothing searches the scene.
- `Doom3EntitySync.SendChanges`: without content the host sends nothing, apart from changes still waiting. The first message after that starts with the clock and the map.
- `Doom3EntitySync.SendState`: a client asks for the state when the first message reaches it, and gets the PDA store and the shared script globals with it. They used to be sent on joining.
- `Doom3EntitySync.Interpolate`, `PlaceForPhysics`: nothing is timed while nothing moves and nothing has come from the host for 2 s.
- `Doom3LightCull`: the camera gets the tag only while a map is in a scene that's being played, and loses it with the map.
- `Doom3ScriptSystem`: without content the weapon clock stands still, the physics' step count starts again, and script runtimes with no threads left are dropped.
- `Doom3Areas` lets go of a map that has gone. `Doom3Particles` destroys the smoke objects of content that has gone, and its `Stopwatch` timing is removed. `Doom3ViewKick` destroys its object.
- `Doom3Crosshair`, `Doom3Pda`, `Doom3Powers`, `Doom3SoulCube`, `Doom3GuiFocus` and `MapLoader.Collect` return before doing anything when they have nothing to work on. That covers the hooks that other games raise: damage, deaths and disconnects.
- **Still runs:** `CountIdleFrames`, the game's frame count. The host's first message about new content is sent from a fixed update, before the next update, and carries that count. A spawn's age is worked out from it too.

#### Verified

Final packaged build, engine 26.12.19, one host (the editor) and at most two clients, 40 fps cap. Build: 0 errors, 87 warnings, as before.

| Flatgrass, nothing of Doom 3's | Before | After |
|---|---|---|
| Messages, host and one client, join included | about 46 a second | 0 both ways (host 44 s, client 26 s) |
| Time in the mount's scopes (profiler, 400 frames) | 9.1 ms | 8.8 ms |
| One call of every callback | 609 ns | 185 ns |
| Allocated by one call of every callback | 0 | 0 |
| Camera's excluded tags | viewer, doom3_light_culled | viewer |

- **Where the time went:** 406 of the 609 ns was `Doom3Particles` timing itself.
- **The profiler doesn't show the gain.** At about 1 µs a scope it mostly measures the scopes themselves, and its totals vary with single slow calls (0.35 ms in `Doom3Scripts` in this run). The "before" total also has five scopes inside others. The figure from direct calls is the one to compare. Either way the mount costs under 0.03 ms a frame.
- **After leaving alphalabs1:** 164 ns, tag gone, and no entities, worlds, runtimes, smoke or areas kept. A profiler run started a few seconds after leaving shows `Doom3Scripts` with a median of 2 µs, one call of 5.7 ms and 130 KB allocated in 10 s. That fits `MapLoader.Collect`, which looks for the map once a second and releases it when no scene has had it for 10 s. By reading, it returns at once after that; no profile was taken later.
- **After idling:** the first weapon (a plasma gun, its clock at 60 a second) worked, and so did alphalabs1, loaded twice. Light culling took out 184 of 205 lights on erebus1. The game clock ran at 0.996 to 1.007 of real time.
- **The rule, with one client** (messages from the host): nothing: 0. A PDA that was given but never drawn: 11 in 10 s, then 0 once destroyed. A live spawn: 7 in 6 s, then 1 and 0. alphalabs1: 252 in 5 s. After leaving: 4 in 6 s, then 0.
- **Weapons keep it going:** players who carry Doom 3 weapons to another map still cost one message a second.
- **Flatgrass to erebus1 and back, twice, one client:** 0 messages after leaving. On the second load movers were 95 ms behind on average and 118 at most; on the settled map 108 and 131. No steps back.
- **Level change erebus1 to erebus2 through `target_endLevel`:** the host had no map for 6.9 s. `levelChangeNext` stayed set until the new map started and no "no map" record was made.
- **Late joiner on erebus2 as the second client:** 1,596 lines of state (places, hidden, lights on or off, five GUIs' values, focus and windows shown, PDA store) equal the host's, apart from a piston and a spinner that were moving. Both clients' movers were about 119 ms behind on average, 191 at most.
- **Flatgrass with plasma guns, PDAs and a live spawn:** the client there and a late joiner had the same weapons, clips, spawn and PDA store as the host, and saw every projectile. Clocks were within 0.13 s.

**The editor hung once, in the engine.** It was a fresh editor with one client going from flatgrass to erebus1, on the build from before the idle changes. The runs stopped there. The stacks show a deadlock:

1. The main thread destroys flatgrass's terrain (`Scene.ProcessDeletes`, `Terrain.DestroyInternal`, `GpuBuffer.Dispose`) and waits for the queue's `SubmitLock` in `Device.Submit`.
2. `ExpirableSynchronizationContext.Wait` runs queued tasks while it waits, so `MapInstance.LoadMapAsync` and the whole map build run inside that wait.
3. A prefab made there destroys its scene, which joins the frame thread and waits for `keepLock` in `StopKeepPresenting`.
4. The frame thread holds `keepLock` in `KeepPresentingIdle` and waits for `SubmitLock` in `PresentAgain`.

`Device.Submit` also takes `HandleLock` and `recentSubmissions` while it holds `SubmitLock`, and the stacks don't tell which of the three each thread waits for. If the main thread waits for an inner one, it already has `SubmitLock` and these two threads make the whole cycle. If it waits for `SubmitLock` itself, the capture doesn't show the owner. The engine's source that was read is 15c3d861b; the running engine was c194eac.

None of the mount's locks are involved. Its map load was the queued task that ran in step 2, and any load that gets there and destroys a scene could do the same. On the final build, 7 map loads in one editor (5 from flatgrass with a client connected) and one level change went through.

Whether this is behind the freeze of 2026-12-18 isn't known. Both happened while going between flatgrass and a Doom 3 map, and the engine's comment on `KeepPresenting` says some drivers reset the GPU when presenting stops during a load. Against it: this time nothing was presented for minutes and Windows logged no GPU event, and on 2026-12-18 it logged event 141.

#### Review

The main session read the whole diff, built it (0 errors, 87 warnings) and checked that the powers' early return changes nothing (`PowersOf` reads only registered artifacts). All runs are the subagent's.

#### Not done, and assumptions

- **First load lag: not from the idle changes.** Both builds were compared on engine 26.12.19-774bb17 with a 40 fps cap, a fresh host and one client, going from flatgrass to erebus1, two runs each in turn. Doors moved from 1 s after the client's map was ready. Over the first 30 s movers were 110 and 97 ms behind on average before the idle changes, and 108 and 114 ms with them; from 30 s on 98 and 88 against 95 and 95. It settled within 4 to 18 s.
- **Known, in both builds:** if something already moves when the client's map appears, movers can be up to about 0.8 s late for 6 to 8 s (730 ms on average over the first 2 s before the idle changes, 686 ms in an earlier run with them). The client hitches for 0.5 to 0.9 s just after its map is ready, and playback catches up only 10% faster than real time unless it's over `MaxWait` (1 s) past its lead. Proposal: jump to the lead after a hitch in the first seconds on a map.
- **Changed and only read, not run:** the crosshair and PDA screens, an artifact's powers and invulnerability, the soul cube on a death, GUI focus when a player leaves, `ViewKick` removing its object, smoke removed after its weapon has gone, and the tag staying off in an editor scene (the scene that was looked at has no camera of its own).
- The peer without the mount wasn't run on the final build. With the RPC part, in the editor's build, it logged no errors in 47 s; the final build sends nothing in that case.
- The trigger can't be pulled from a script, so shots were fired through `PrimaryAttack`, as NPCs do.
- A client registers a weapon once it's drawn, so one with only a put-away weapon counts as having no content. Only the host decides what's sent.
- The disabled screen objects of the crosshair and PDA stay once used. They cost nothing a frame, and the PDA's holds what was viewed.
- Windows' `LiveKernelReports\WATCHDOG` folder can't be read without elevation. The event log was used instead.

**Other things looked at for the idle rule**

- System constructors only register callbacks.
- No callback searches a scene, loads a file or logs without content. `MapLoader.Collect` is the exception while a built map hasn't been released, which includes a Doom 3 map open in the editor.
- `Doom3Ammo` (`playersScene`, `players`) and `Doom3Light` (`frustumCamera`) keep the last scene they were used in referenced from static fields.
- The engine warned three times that a closed "sandbox" scene was still referenced after 30 s. It doesn't say by what. At least one was on a client that had had nothing of Doom 3's, so those two fields don't explain it. The same warning is in the s&box logs of 2026-12-18.

**Proposals**

- Let `Doom3Ammo` and `Doom3Light` drop their scene, or hold it weakly.
- `Doom3FogLights` adds its tag to cameras only with content. It isn't an `ExecuteInEditor` component, so it doesn't run in scenes being edited.
- Fix the deadlock in the engine, or report it: `KeepPresentingIdle` shouldn't hold `keepLock` while it submits, or waits on these locks shouldn't run queued tasks.

**Only installed, not used**

- The game enables every installed mount at startup unless `config/mounts.json` turns it off. For this one that takes 1 ms and 0.1 MB: it checks that the game is installed and that the folders have pk4 files. The 2.4 MB DLL is loaded and its types registered.
- Game files are read at the first lookup of any of the mount's resources. A client that had only been on flatgrass had read none.
- That first lookup takes about 0.2 s for each game and keeps 48 MB (Doom 3, 26,240 resources) and 57 MB (Resurrection of Evil, 6,275), with files already in Windows' cache. Scripts are compiled when first needed, in 0.15 to 0.19 s.

### Package 3a3: what the memory is, and what was cut (2026-12-18; committed)

#### Findings

Measured in the editor (engine 26.12.18, play mode), all 39 campaign maps once through `MapInstance`, on a PC with 128 GB of RAM and 16 GB of video memory. Sizes are in MB. "Collected" is after forced, compacting collections. A process's private memory includes its video memory here: the write-combined regions match the driver's figure at every point.

| Before this package | Flatgrass, no Doom 3 map played | mars_city1, collected | 10 maps | 10 maps, collected | 39 maps | 39 maps, collected |
|---|---|---|---|---|---|---|
| Private memory | 7,004 | 9,012 | 11,656 | 9,943 | 18,343 | 13,546 |
| Managed heap, live | 1,194 | 1,872 | 2,793 | 2,650 | 3,859 | 3,365 |
| Managed heap, committed | 1,553 | 2,364 | 5,005 | 3,360 | 8,802 | 4,214 |
| Video memory (driver) | 3,168 | 3,921 | 4,052 | 4,048 | 6,345 | 6,197 |
| of it, textures | 1,231 | 1,087 | 1,924 | 1,921 | 4,150 | 3,761 |

The flatgrass column is from a fresh editor. The others are from an earlier session that had opened Mars City 1 first.

A map costs about 1 GB while it's loaded. The rest of the growth over a lap has four causes:

| Part | Size after a lap | What holds it | How it was proven | Can the mount change it? |
|---|---|---|---|---|
| Heap the collector keeps but doesn't use | about 5,000 | The collector. A map load allocates about 2 GB that soon becomes garbage (file bytes and text, tokens, pixels) | Committed against live at the same point; a forced compaction gives it back | Only by allocating less. The engine compacts after a scene's load, and a level change in place isn't one |
| Uncompressed textures of maps no longer loaded | 1,800 | The engine's cache of the mount's models (`AlwaysKept`, needed by `Model.LoadAsync`), through their materials | Clearing the cache freed 1,811 | Yes: streamed now |
| JSON of released maps' objects | 842, about 22 a map | `ResourceLoader` keeps the destroyed `SceneFile` until the map is loaded again | Clearing it took 891 off the live heap | Yes: emptied now |
| Reflection probes | 486 textures, 164 buffers, 514 heap | The engine's six capture views, kept while the scene has any enabled `EnvmapProbe` | Disabling the 22 probes freed it | Not from a mount (see Proposals) |

- **Other native memory** is 2 to 3 GB at every point, so it isn't the mount's. Physics is inside that and wasn't separated.
- **The engine's compaction** logs "Gave back … MiB of the managed heap". The editor's log has none during a lap of 49 level changes in place, and 782 MB given back after the first map loaded directly.
- **Navmesh:** on the direct route (`Game.ChangeScene`) the engine makes one for the map. Turning it off on admin took private memory from 7,747 to 7,654. It stays on, as Phase 5's monsters will want it. All the numbers in the tables are from the `MapInstance` route.
- **Compressed files:** only 762 of base's images exist as DDS alone, 264 MB uncompressed if all were loaded (879 and 361 MB with Resurrection of Evil), and 704 of them are normal maps in RXGB.
- 3a's 15.9 GB isn't compared with: the engine's 365ab89ae (2026-12-16) changed its memory use, and the build that number came from wasn't checked.

Sources: allocations by type, GC pauses, the mount's scopes and video memory by group are from the engine's profiler (`perf_memory`, `profiler_start`/`stop`, `profiler_scopes`, `perf_vram`). Private memory, committed heap, texture totals and what holds what are from scripts reading the process and the engine's own lists, as the profiler doesn't name holders.

#### Code

- `TextureBuilder.CreateStreamed`, `IdTech4Mount.FindStreamedTexture`: the textures of materials are streamed with `WithPixelSource`, as the other mounts do. They hold the mips that draws ask for, and 64 KB of the smallest otherwise. TGA still comes before DDS.
- `MaterialLoader` uses them. Images read by bindless index (lights, fog) or drawn by GUIs and sprites still come from `FindTexture`, unstreamed, because only a material's draws ask for mips.
- `MapLoader.Release` empties the destroyed scene file's `GameObjects`.
- `GameFiles` can be read from the engine's workers while the mount closes: it throws `ObjectDisposedException`, after which the engine keeps the mips it has.

#### Verified

All on the packaged build. Build: 0 errors, 87 warnings, as before.

| | Before | After |
|---|---|---|
| mars_city1, collected: private / video / textures | 9,012 / 3,921 / 1,087 | 8,077 / 3,660 / 1,249 |
| 10 maps: private / video / textures | 11,656 / 4,052 / 1,924 | 10,396 / 3,027 / 922 |
| 39 maps: private / video / textures | 18,343 / 6,345 / 4,150 | 13,375 / 3,543 / 1,187 |
| 39 maps and the first 10 again | not measured | 14,109 / 3,391 / 1,235 |
| The same, collected | not measured | 9,499 / 3,371 / 1,195 |

- **How far the two laps compare:** the video memory and texture rows do. Private memory includes the heap, and the first session had a forced collection after ten maps and measuring scripts that allocated about 2 GB, which the second didn't. Of the 5.0 GB less, 2.8 is video memory and about 0.85 the scene JSON; the rest may be the sessions. One map isn't a clean comparison either, as the first session had already had Mars City 1 open.
- **Against 3a2's laps** (same day, engine build not checked): 17.5 GB private after its first lap and 19.3 after its second. The ten maps after this lap are the only part of a second one that was run.
- **Load time:** 6.1 s a map on average against 6.9 s (38 maps, one run each, the second with the user's game running beside it, so it only shows that loads didn't get slower). `MapLoader.BuildScene` is 1.2 s on mars_city1 and 2.1 s on alphalabs1, with GC pauses of 1.4 ms at most during the change.
- **Pictures change slightly, and the same way every time.** 12 fixed cameras on each of mars_city1, admin, caverns1 and Resurrection of Evil's erebus1, with time stopped. 40 of the 48 differ by at most 0.074 of 255 on average. In the seven pictures looked at pixel by pixel, at most 30 pixels of 518,400 differ by more than 8 where both builds are steady (the most is 118, on one pixel or a few), on the edges of grates, railings and wire mesh. Side by side and enlarged, they look the same. The engine now makes the mips on the CPU instead of the GPU, which is the likely reason, not proven.
- Seven of the other eight show flickering lights and differ by less than two takes of one build do. The eighth, mars_city1's camera 11, has a light that also changes between loads of the same build.
- **Seen by those cameras:** normal-mapped walls, grates, wire mesh, decals, projected lights. No camera was chosen for fog.
- **Late mips:** at the player's start, from the moment a level change ends, everything asked for was in after 0.63 s (mars_city1) and 0.56 s (caverns1). After a jump to a place not drawn before, one near wall on mars_city1 was still blurred after about 0.7 s and right in the next take; on alphalabs1 one of six jumps showed a change, gone within 0.64 s.
- **Hitches:** in the 2 s that the profiler covers, about 8 s after those two changes, the worst frames were 48 and 28 ms. There's no figure from before to compare with, and none for the first seconds.
- **Standing still** for 75 s in front of a projected light changed no pixel.
- **A → B → A** (mars_city1, admin, mars_city1): 421 of 434 light records live both times, pictures within 0.4, released scene files hold no objects.
- **A client** that joined and followed a level change: same light records as the host, streaming on, the old map's scene file emptied. Its pictures match but for a flickering light.
- A GUI and the machine gun with its ammo counter were looked at on the new build, with no picture of the old one to compare.

#### Got worse

- **Remounting the game with a map open** leaves the map's textures at the mips they had until it's loaded again, so surfaces come out blurred (seen on alphalabs1). `MapLoader.outlived` is there so that such a scene goes on drawing as it was, and the textures were held whole before, so this is a step back there. The engine closes a mount's streams when it goes, so the other streaming mounts should do the same. Script and fx errors also appeared after the remount; their stacks are in `Doom3ShaderParms` and `Doom3Fx`, and whether the old build has them wasn't checked.

#### Review

The diff was read and built again by the main session. Material textures reach `surface.shader` only through its material slots; what it reads by index is light records and light images, which stay unstreamed. The lap, the pictures and the client run are the subagent's.

#### Not done and assumptions

- Device textures still grow in number, as the kept models hold small ones: 19,966 after a lap against 18,593 before, of the engine's 65,536 slots.
- Not tested: a map open in an editor tab, a long session in the game itself (the client ran two maps), a PC with less memory. The collector probably keeps less when memory is short.

#### Proposals

1. **Compaction after a level change in place** (the largest part left: 7,706 MB committed against 3,144 collected). The engine's `ClosedGameMemory.CompactAfterLoad` runs only for a scene's load. Best upstream: `MapInstance` could call it once its map is in. The public `Scene.StartLoading()` reaches it too, but also makes a navmesh, sends `AfterLoad` again and tells networking that the scene has loaded, so it needs its own package.
2. **Less garbage per load.** In 12 s around one load: 471 MB of byte arrays, 412 MB of strings, 181 MB of tokens, 143 MB of `Color32[]`, some of it the engine's. A lexer that reads tokens as they're asked for would remove the token lists, and decoding a TGA straight into the texture's buffer would remove most of the pixels. What that does to committed memory isn't known until it's tried.
3. **Probes** (about 1.1 GB with the heap). Upstream: free the capture views once every probe has its picture. From the mount, only having no enabled `EnvmapProbe` frees them, and the captured cube can't be read.
4. **Compressing the TGAs ourselves** would make textures a quarter of the size, but changes the picture. With 296 MB of streamed textures resident at the end of the lap, it would save about 220 MB.

### Package 3a2: maps are released when they're left (2026-12-18; committed)

A map that no scene has any more is released after 10 s, and built again when it's next loaded. This closes package 3a's "The leak (open)".

#### Code

- `MapLoader`:
  - `Collect` runs once a second from `Doom3ScriptSystem.Update` (next to `LiveMaterial.Collect`) and looks at the maps whose scenes are built. A map is in use while any live scene, editor scenes included, has its worldspawn, enabled or not.
  - `Release` calls the loader's own `Shutdown()`, which `SceneLoader` gives its subclasses as a protected method. It destroys the scene file, and with it the file's registration under its path. The next load then goes to the mount and builds the scene, whoever asks: our level change, a MapInstance on host or client, `Doom3MapSource`, the editor. No placeholder objects, reflection or engine change are needed.
  - `OnSceneUnloaded` disposes the map's light records (`MapBuilder.LightRecords`) and drops the rest, as the SourceEngine mount does with its light probes. The images, materials and models are left to their weak references. If a live scene still has the map (the mount was shut down under it), what the map kept stays with that scene instead, since its lights hold only bindless indices.
  - `BuildScene` starts with `OnSceneUnloaded`, as in the SourceEngine mount.

How the other mounts do it: they all build in `BuildScene` and drop their lists in `OnSceneUnloaded`, which the engine calls when the mount goes or the game is loaded again. Quake, SourceEngine and GoldSrc in multiplayer change level with `Game.Load`, so theirs are released that way; GoldSrc playing alone swaps maps in place, as here, and releases nothing then. SourceEngine's check of `LiveScenes` before disposing (449005f5) is the pattern followed here.

#### Findings

- **What a map held by itself:** its light records, about 350 to 600 a map (8x1 textures), kept only by `MapLoader.kept`. With the lists cleared and a forced collection they all went (1,393 for three maps, 1,478 for the next three).
- **The second cause is the engine's render systems for realtime reflection probes**, which the mount makes one of per area (`MapBuilder`). Clearing the cached models, the shared live materials, the sprite joints, the GUI screens and the GUIs one at a time freed few of the 64x3 stage textures (2,631 before, 2,609 after). A walk over every object reachable from the engine's static fields found the rest behind the renderer's draw caches:
  - `MeshRenderFeature.bins` keys hold the render mesh, so its materials and their textures. Bins are only swept when a system has more than 4,096 of them, and then go after 1,024 frames unused.
  - Realtime reflection probes are drawn by six more render systems, one per cube face. They're kept as long as the scene has a probe, and advance only when a probe is captured, about 100 frames a map. So their bins and transform slots (256 frames) age over many maps.
  - These caches have a limit, so they level off; see the numbers below.
- **Cached models** (`WeakLoader.AlwaysKept`, needed by `Model.LoadAsync`) still stay: 951 of base and 635 of RoE after all 39 maps. Their number is bounded by the game's files.
- Code review finding 3 (`Doom3Light.ApplyRecord` with `kept: null`) was already fixed in f9864674. The one `null` left stores both textures in fields of the light.

- **All 39 campaign maps three times over in one session** (final build; base, then RoE, by ordinary map change, about 5 to 7 s a map). All 117 loads succeeded. No collection was forced:

| | Highest live | Live after the lap | Highest private memory |
|---|---|---|---|
| Lap 1 | 19,596 | 19,540 | 17.5 GB |
| Lap 2 | 23,753 | 18,572 | 19.3 GB |
| Lap 3 | 24,876 | 23,989 | 21.5 GB |

  - The count rises until the collector runs a full collection, then falls to about 18,500 to 20,500. An earlier run of two laps went 17 maps without one and was at 26,727 when it ended, the highest seen.
  - Memory was still up 2 GB in lap 3. A second run of three laps, with one full collection forced after each, shows what's really held: 16,425, 19,283 and 19,570 live, and 16.4, 20.2 and 19.8 GB. So both level off after the second lap.
  - Before, the 36th map stopped at 32,746 live, the engine's limit. That was in the first lap, where the highest is now 19,596.
  - Private memory didn't improve over one lap: package 3a saw 15.9 GB when it stopped at the 36th map (on the engine before the rebase), and lap 1 here peaked at 17.5 GB. What holds it wasn't broken down.
  - It levels off, but high. What stays is the cube-face systems' 4,000 to 6,000 bins each (the main view's fall below 1,600), with about 3,900 materials the mount had let go of, and the cached models.
  - Between collections a map adds 600 to 1,000 textures. The collector ran a full collection only every 3 to 17 maps. Calling `GC.Collect` on release would help (7 to 30 ms of pauses, 4,000 to 5,400 textures), but a mount's code may not call it: the packaged build rejects it as a prohibited API, which the offline build doesn't check.

#### Verified (packaged build)

The laps and the map picker's call ran on the final build. The rest ran on earlier builds that differ from it only in comments.

- A, B, A on the host: mars_city2, alphalabs1, mars_city2 gave the same picture from the start, to the pixel. alphalabs1, then its level change to alphalabs2, then alphalabs1 again: four views, three identical and one 0.16 of 255 apart on average. Lights on a live record (515), models (588, none in error), colliders (758) and 1,611 collision rays were the same.
- Same-map reload through a level change: three of the four views identical and one 0.21 apart, with the same lights and models and one collider fewer (757). The map stayed built.
- Map open in an editor tab while the game left it: it stayed built, and the tab's 350 lights kept live records. 14 s after the tab closed it was released. Opened in the editor again after that, it was built again with all its lights.
- Host and client, alphalabs1, alphalabs2 by level change, alphalabs1: each machine had only the current map built, the client's light records went from 555 textures of 8x1 to 398 and back to 555, and its four views matched the first visit (0.19 apart at most). A third player who joined on the revisited map had the same 516 lights on live records (no picture was compared).
- The loader's teardown run by script on a map the game was in: its 522 records outlived two collections (counted, no picture compared).
- The in-game map picker's call (`Game.ChangeSceneAsync`, which plays the map's scene itself, without a MapInstance), run by script: alphalabs1, admin, alphalabs1. Each map was released 13 s after it was left, and alphalabs1 came back with its lights on live records.
- Building a released map: 1.1 to 1.9 s (admin, comm1, delta1).
- Build: 0 errors, 87 warnings, as before.

#### Not done, and assumptions

- The 10 s are a choice: long enough for a same-map reload and for a client that builds the map before it has the host's scene. A map asked for after that is only built again.
- Coming back to a map builds it again: 1.1 to 1.9 s for admin, comm1 and delta1 where the scene file used to be there at once.
- `Shutdown()` destroys the map's thumbnail as well. It's made again when it's next asked for, but a map list that's open at that moment shows none for that map until it draws itself again. Read, not seen: the picker itself wasn't opened.
- A whole mount shut down while a scene has one of its maps wasn't run, only the map loader's part.
- A scene file that something holds for over 10 s without its map being in a scene would come out without lights, as its records are gone. Nothing in the engine or Sandbox was seen to do that: they ask by path when they load.
- The client's first wait was watched only with a fast join. One that takes over 10 s between building the map and getting the scene builds the map twice; nothing in the host's scene needs what the first build made, as none of the map's objects is in it but the map source.
- Spawn icons and the spawn menu weren't run, as model loading wasn't touched.
- The maps were left after about 5 s. A playthrough has more time, so more collections, between maps.
- Not looked into: the other mounts stream their textures since ec04aebc (2026-12-06, video memory); this one doesn't.
- The engine's draw caches keep what they keep. Two things would lower the plateau: upstream freeing the cube-face systems' bins by time, or the mount not leaving a realtime probe in the scene once it's captured.

### Package 3a: `target_endLevel` and what carries over (2026-12-18; committed)

`target_endLevel` goes to its `nextMap`, in place, solo and in multiplayer. Nothing from `Game.Load` was needed. Maps stayed loaded after they were left, and the engine ran out of textures after 35 different maps in one session (see "The leak"); package 3a2 fixed that.

#### Code

- `Components/Doom3LevelChange.cs` (new): a `GameObjectSystem` that runs the change.
  - The host checks `nextMap` against the mount's files, waits for the next update, ends powers, removes projectiles in flight, fills the clips (base only) and gives the MapInstance the next map. Further requests are ignored until that map has started, or for 180 s. After that the change counts as failed: players are let go, and the next map change is an ordinary one again.
  - Every machine holds its own players where they are while there's no map (players are simulated by their owner), then puts them at the first `info_player_start`, facing its `angle`, with no velocity. The host does this when its worldspawn has started, a client when its map is matched with the host's load.
  - Players get one spot each, numbered by connection id. The places are found by walking a standing player's hull outward from the start, 8 units a step, so every machine works out the same list. Where too few fit taking the nearest first, they're taken from a corner on. (Fixed rings were tried first: alphalabs2's small start room put two clients on one spot.)
  - When a single-player map starts, the host adds spawn points at up to 15 more of these places. Sandbox spawns a joiner at the first spawn point with nobody on it, and at the first of all when none is free; with the one `info_player_start` of these maps, a third player joining delta2b was spawned inside the two already there.
  - The session's level triggers are kept here and fired when a map of their name starts, with `Doom3ScriptSystem.LocalPlayer` as activator (on a dedicated host, the first player).
- `Doom3EntitySync`: record 14's number, unused until now, is 1 for a level change. A client that was already on the host's previous load moves its players; a late joiner is spawned by Sandbox as before.
- `Doom3ScriptSystem.MapGone`, `ScriptRuntime.ResetGlobals`: when the last map of a mount goes, its scripts' globals go back to their defaults. The map's threads already ended there; threads of things in no map go on, as before. This closes the assumption open since Phase 1, package 1.
- `MapLoader`: `idTarget_EndLevel` gets a `Doom3Target`; the first `info_player_start` has spawn priority 2, the places added around it 1 and any other start 0. Not on maps with `info_player_deathmatch`: every multiplayer map also has an `info_player_start`, and Sandbox would use that one spot whenever it's free.
- `Doom3Target` (EndLevel and LevelTrigger cases), `Doom3Powers.EndAll`, `Doom3Weapon.FillClipFromCarried`, one call in `Doom3Entity.OnStart`.

#### Facts

- **`idTarget_EndLevel`** (base `gamex86.dll` 0x1009a9f0; d3xp 0x100af848 to 0x100af8c5) reads `endOfGame`, `nextMap` and `devmap`.
  - `endOfGame`: sets `g_nightmare 1` (0x1009aa61) and asks the session for `disconnect` (0x1009aa69).
  - Otherwise it asks for `map <nextMap>`, or `devmap` with the `devmap` key (0x1009ab40 to 0x1009abb6). With no `nextMap` it prints a warning.
  - `guiName` is only editor help in `def/target.def`. Neither dll has the key (d3xp's one match for the text is the script event `guiNamedEvent`) and no map sets it, so package 3b has nothing to draw for it.
- **What carries** (dhewm3, `doom3-player-state`, mostly with `maplogic 0`): health, armor, every ammo type, weapons, the weapon in hand, items such as keycards, PDAs, videos, emails and level triggers. Powerups are gone on arrival. Stamina isn't in what's saved.
  - Base saves no clips. The total counts the clip, and the weapon in hand arrives refilled from it: a machine gun with 56 in the clip and 91 in all arrived with 60 and 91.
  - Resurrection of Evil saves clips (`clip%i`, d3xp 0x1007aea5, restored at 0x10094332).
  - Health and current weapon: base 0x1006f918 and 0x1006f939, restored at 0x100857a6.
- **Stripped inventory:** `idTarget_RemoveWeapons` (base 0x1009a440) takes the weapons it names and their ammo. After delta4's, only fists, soul cube and PDA were left, through hell1 and into delta5 (with map logic off delta5 gave nothing back).
- **Start:** the first `info_player_start` in the map file (base 0x100393df). dhewm3 put the player at the first of enpro's two.
- **`levelTriggers`:** `idTarget_LevelTrigger` (base 0x1009a580) adds its `levelName` and `triggerName` to every player's list (0x100843b0), skipping empty ones and keeping duplicates. When a player spawns, the entries for that map are activated from last to first, with the player as activator (0x10078410). They stay in the list. Only comm1 has any in base: two, both for recycling2.
- **Script globals and threads** reset on every map change. Base's map shutdown (0x10041f05) calls 0x101406f0, which ends the threads (0x10141590) and copies the defaults back (0x101409c1). dhewm3 showed the same reset in both games; the d3xp address wasn't looked for.

#### Map order

From the maps' `nextMap` keys. The `devname` numbers of the mapDefs in `def/` run in the same order (base skips 21 and 25).

| # | Base map | Exit fired by | Next |
|---|---|---|---|
| 1 | mars_city1 | trigger_relay | mc_underground |
| 2 | mc_underground | trigger_relay | mars_city2 |
| 3 | mars_city2 | func_elevator | admin |
| 4 | admin | func_static (GUI) | alphalabs1 |
| 5 | alphalabs1 | func_static (GUI) | alphalabs2 |
| 6 | alphalabs2 | func_static (GUI) | alphalabs3 |
| 7 | alphalabs3 | func_static (GUI) | alphalabs4 |
| 8 | alphalabs4 | func_static (GUI) | enpro |
| 9 | enpro | func_static (GUI) | commoutside |
| 10 | commoutside | func_static (GUI) | comm1 |
| 11 | comm1 | trigger_relay | recycling1 |
| 12 | recycling1 | func_static (GUI) | recycling2 |
| 13 | recycling2 | func_static (GUI) | monorail |
| 14 | monorail | func_static (GUI) | delta1 |
| 15 | delta1 | func_static (GUI) | delta2a |
| 16 | delta2a | trigger_multiple, trigger_relay (two exits) | delta2b |
| 17 | delta2b | func_elevator | delta3 |
| 18 | delta3 | func_static (GUI) | delta4 |
| 19 | delta4 | trigger_once | hell1 |
| 20 | hell1 | trigger_relay | delta5 |
| 21 | delta5 | func_static (GUI) | cpu |
| 22 | cpu | trigger_relay | cpuboss |
| 23 | cpuboss | func_static (GUI) | site3 |
| 24 | site3 | func_static (GUI) | caverns1 |
| 25 | caverns1 | func_elevator | caverns2 |
| 26 | caverns2 | func_static (GUI) | hellhole |
| 27 | hellhole | `endGame` of guis/credits.gui | end of game |

| # | RoE map | Exit fired by | Next |
|---|---|---|---|
| 1 | erebus1 | func_mover (start_elev) | erebus2 |
| 2 | erebus2 | func_mover (transfer_elevator) | erebus3 |
| 3 | erebus3 | func_static (GUI) | erebus4 |
| 4 | erebus4 | func_elevator | erebus5 |
| 5 | erebus5 | trigger_relay | erebus6 |
| 6 | erebus6 | trigger_relay | phobos1 |
| 7 | phobos1 | func_static (GUI) | phobos2 |
| 8 | phobos2 | func_static (GUI) | phobos3 |
| 9 | phobos3 | func_static (GUI) | phobos4 |
| 10 | phobos4 | trigger_once | deltax |
| 11 | deltax | trigger_relay | hell |
| 12 | hell | `endGame` of guis/credits.gui | end of game |

Base's 28th map, `pdas`, is a test map with no exit and no mapDef. Two exits are leftovers that nothing targets: cpu's `endlevel` (to cpu1_boss, which doesn't exist) and hellhole's `target_endlevel_1` (to delta5).

#### Verified (packaged mount, host editor on mounttestingmap, scripted)

"One player" is a hosted session with nobody else in it, unless it says offline. "By its GUI" means that a script put the player in front of the screen with its view on it, the mount's own view focus took the GUI, and the script then sent the button press that the use key sends. The GUIs and elevators needed no earlier map state.

Run with the final code:

- A client in delta2a's `trigger_multiple_1` (put there by script): host and client arrived on delta2b 40 units apart. A third player who joined after that was spawned 48 units from the nearest. All three machines agreed on the places, and nobody overlapped or was pushed.
- delta2b's elevator exit, by its GUI, pressed by the third player: all three arrived on delta3, at least 40 units apart.
- admin's GUI exit, pressed by the host, and mars_city2's elevator exit, pressed by the client: both players arrived, 40 units apart.
- A change that fails (a map that doesn't exist, and the 180 s wait shortened by script): the warning came and the host's level change flag was cleared. The host's next ordinary map change was sent as an ordinary one and the client's player wasn't moved to the start.
- comm1's `target_leveltrigger_2` activated twice, then recycling1, then recycling2 (ends activated by script): `map_recycling2::change2` ran (`btrigger1`, `firstroom_on1` and `speaker_291` gone, `btrigger2` and `speaker_290` still there).
- Spawn points: delta2a 7, delta2b 9 and recycling2 17, the start included; d3dm1 keeps its 13, all of one priority.
- Build: 0 errors, 87 warnings, as before.

Run before the spawn points were added, which is all that changed in between:

- alphalabs1's GUI exit, pressed by the client: both arrived on alphalabs2, 40 units apart.

Run before the review's fixes as well (the failed change, the level trigger's activator):

- Three players, alphalabs1 to alphalabs2 and erebus1 to erebus2, positions sampled on each machine: everyone went straight to a place of their own, 40 units apart, and wasn't pushed. On erebus2 all three rode the start's lift up. A machine gun each at 20 in the clip and 90 in reserve arrived at 60 and 50, and powers set on each player were gone.
- Start places: all 39 campaign maps have room for four players.

Run before the last changes to the start places too:

- One player, mc_underground to mars_city2 with health 73, a machine gun at 47 and 40, and a changed script global: health 73, machine gun in hand at 60 and 27, the global back to its default, yaw as the start's.
- erebus1 to erebus2 with the machine gun at 47 and 37: the same on arrival, as Resurrection of Evil keeps clips.
- Offline (`Networking.IsActive` false): erebus2 to erebus3.
- A `nextMap` that names the map it's on (no shipped map has one): loaded again, player at the start.

Run with the first version (fixed rings, and threads of things in no map ended too):

- Eight level changes in a row from mars_city1 to enpro; enpro used the same start as dhewm3.
- hellhole's `endOfGame`: one log line, the map stays.

Read, not run: a player looking at a GUI when its map goes. `Doom3GuiFocus.Unregister` drops the focus when the GUI is disabled, and focus doesn't lock the player's input.

#### The leak (closed by package 3a2)

The stall after 3 to 4 loads is gone, but every map visited stays loaded, and that ends a long session. Two runs through the campaign maps in order both stopped at phobos3, the 36th different map: "Texture manager out of space! Can't allocate new texture! 32746 live" (the engine's table was full, at 65536 slots), and the map never loaded. The editor then had 15.9 GB of private memory. Loading a map again adds nothing, so either game fits in one session (27 and 12 maps), both in a row don't. It isn't new with this package, but level changes make it reachable in play.

- A map adds about 800 to 1,200 textures: 4,496 live after mars_city1, 9,355 four maps later. A forced garbage collection freed none of the mount's.
- **First cause, confirmed:** `MapLoader.kept` holds what a map's scene finds by name (2,000 to 2,900 resources a map). It's cleared in `OnSceneUnloaded`, which the engine calls only when the mount shuts down. Clearing the lists of three maps by hand freed 1,648 textures of 8x1, their light records, and about 500 materials.
- **Second cause, not found:** the materials' 64x3 stage textures and most image textures stayed after that. Something else holds them.
- **Why it isn't fixed here:** the engine keeps the built scene file and loads from it again without calling the mount, so clearing `kept` alone would leave a map visited twice without its lights and models. `SceneLoader` gives a mount no public way to drop the scene file. Options: give what a map makes loaders of its own (as `WeakLoader` does for models and images), so it's made again when a scene asks for it by name; or ask upstream for a way to release a mounted scene. Suggested as a package of its own before 3b, starting with the second cause.

#### Not done, and assumptions

- **Armor** has nowhere to go in Sandbox yet (Phase 4).
- **`idTarget_RemoveWeapons` and `idTarget_EnableLevelWeapons`** still do nothing, so players keep their weapons through hell1.
- **The start's own targets** aren't fired. The game's player start has some (erebus2's: `trigger_relay_41`, `trigger_fade_2`, `target_primaryobjective_1`).
- **`endOfGame`** leaves the map running where the game goes to its menu.
- **Exits:** fired the way the game does only on admin, alphalabs1, mars_city2 and delta2b. The other GUI and elevator exits, and every mover, relay, trigger_once and script exit, need a playthrough.
- **delta2a's exit in play** is its second one: the teleporter scene (`delta2a_teleporter_cam_2`, then `trigger_relay_6` and `trigger_relay_140`, 6.5 s). It wasn't run. `trigger_multiple_1` is a 16-unit cube 136 units above the floor below it, so a player walking there doesn't touch it.
- The use key itself wasn't pressed in the GUI tests. A dedicated host wasn't run, so the level trigger's fallback to the first player is only read.
- More players than a start has free places for (delta2a has the fewest seen, 7) still share one. The added places weren't counted on every map.
- On an ordinary map change Sandbox leaves players where they were, so they fall if the new map has no floor there. A failed change does the same to the host's player once it's let go.
- The game raises the weapon again on arrival; here it just stays in hand. A soul cube or grabbed object in use during the change wasn't tested.
- A late joiner on delta2b faced yaw 0 and not the start's -90. Sandbox spawns them, and the cause wasn't looked into.
- The level trigger list is one per session, not per player, and fires once per map start, with the host's player as activator. Nothing clears it: a host that starts the campaign over without leaving the session keeps the old entries, which go off again on recycling2. What the game does with its list on a fresh `map` command wasn't checked.
- Assumed: level names compare without case; weapons that aren't in hand refill their clips as the one in hand does.
- The game clock goes on across maps where the game's starts again at 0, and `doom_main` isn't run (both as before).
- Not tested: a real artifact power (the test set the power's end time directly), removing a projectile in flight, whether the reset `global_flashlight_intensity` reaches a client's weapon scripts (the clients had none running), a player dead during the change, and a client joining while the map changes.
- A client that loads so slowly that erebus2's lift has left is put where the lift was. In the test the clients had about 3 s to spare.

## Phase 4: player vitals and items

- **Health:** through `Component.IDamageable` on the host's player (GoldSrc's `PlayerVitals` pattern).
- **Armor** ~~isn't in `IDamageable`, so keep it mount-side per player, applied in damage the way the game does. Check the absorption rule in the dll.~~ Superseded 2026-12-20: `IDamageable` has `Armour` now, and the user chose Sandbox's rule (see "Running Phase 4").
- **Items:** `idItem` health and armor pickups (ammo and weapons are done). Medkit or health station GUIs are driven by script and GUI parms.
- **`idTrigger_Hurt`**, exploding barrels (`idExplodingBarrel`, 227), `idMoveable` damage.
- **`idPDAItem` (151):** picking one up gives the player the PDA weapon if they haven't got it and adds that PDA's contents (its `pda` decl: emails, audio, video, security) to their PDA's screen (Phase 2 has the weapon and the screen). Check in dhewm3 (`doom3-player-state`) what a pickup adds and what the first PDA differs in.
- **Objectives, on Doom 3 maps only (user, 2026-12-05).** Nothing shows on other maps because only Doom 3's maps have the entities that set them; weapons and the PDA don't depend on it.
  - **In the game's files:** `item_objective` (spawnclass `idObjective`) and `item_objectivecomplete` (`idObjectiveComplete`) in `def/items.def`, `target_primaryobjective` (`idTarget_SetPrimaryObjective`) in `def/target.def`; `guis/hud.gui` has the notices: named events `newObjective`, `newObjectiveComplete`, `closeObjective`, and windows that draw `gui::objectivetitle` and `gui::objectivetext`. Find in the dll and with dhewm3 what each entity does when activated (keys read, what it sends the HUD and the PDA, sounds, how long the notice stays, the screenshot the game takes for the PDA's entry).
  - **HUD notice:** a small overlay per player drawn from `hud.gui`'s objective windows only (the rest of the Doom 3 HUD stays out of scope), shown when an objective is given or completed.
  - **PDA:** the current objectives listed on the PDA's screen (Phase 2), fed the same data.
  - **Multiplayer:** objectives are map state on the host, shared by every player; each machine shows the notice, and a client that joins gets the current list without the notices replayed.
  - **Other notices in the same overlay (user, 2026-12-05: "a few other HUD elements like the comms UI").** The overlay is `hud.gui` itself run per player with only some of its windows drawn, so each of these is the window, its named events and the state it reads, not new UI. Chosen because map content drives them and a map reads as broken without them; Sandbox's own HUD keeps health, armor, ammo, weapon icons and the crosshair, so `hud.gui`'s readouts, weapon icons, HUD lines and soul cube pulse stay off.
    - **Radio message, the comms window** (`radioChatterUp`/`radioChatterDown`, section "RADIO MESSAGE"): shown while an `idFuncRadioChatter` (func_radiochatter; 13 on erebus1 alone) plays its sound. That entity is plain today: it needs its class (sound on the player's radio channel, the HUD events, `time` key) from the dll.
    - **Audio log playing** (`audioLogUp`/`audioLogDown`): with the PDA's audio logs.
    - **Tips** (`tipWindowUp`/`tipLeftWindowUp`/`tipWindowDown`, section "TOOL TIP"): `idTarget_Tip` (exists and does nothing since package 1) and the tips items give.
    - **Pickup notices** (`pdaPickup`, `emailPickup`, `securityPickup`, `videoPickup` and their hides; `itemPickup1`–`5`, `invPickup`): with `idPDAItem`, `idTarget_GiveEmail`/`_GiveSecurity`, video disks and items.
    - **Location** (section "LOCATION") and the **NPC name** under the cursor (`ShowNPC`/`HideNPC`): the first with `idLocationEntity`, the second with Phase 5's characters.
    - **Air** (`noAir`/`Air`, section "Air Indicator"): only if Phase 4 does the game's air rule outdoors; otherwise off.
    - For each, take from the dll and dhewm3 when the game raises the event, what state it sets first, and for whom (the one player, or everyone: radio and objectives are map events for all; pickups are the player's own).
  - Verify the notice against `doom3-gui-reference` (hud.gui with the objective windows up) and the timing against `doom3-script-trace` or `doom3-entity-trace` on a map that gives one early (Mars City 1).

### Running Phase 4 (plan, 2026-12-20)

Run as Phases 1 to 3: I plan and review, one Opus subagent per package writes and tests the code, one at a time, and multiplayer (host, client, late joiner) is a landing condition for each package. **All builds and test runs use the sbox-public checkout** (`C:\Users\Meowcat285\Projects\git\sbox-public\game`: its `sbox-dev.exe`, `sbox.exe`, `mounts\`), never Steam's s&box (user, 2026-12-20). The mount's code stays in this repository.

**Correction to the list above:** the engine's `Component.IDamageable` now has `Armour` and `MaxArmour` (checked 2026-12-20 in sbox-public at fa4632b54 and in Steam's `Sandbox.Engine.xml`), and Sandbox's `Player` implements them: armour takes each hit point for point before health (`Player.OnDamage`), and Sandbox's HUD shows it. GoldSrc's batteries write to it the same way.

**User decisions (2026-12-20):**
- **Armor uses Sandbox's rule.** Doom 3 armor pickups and chargers add to the player's `IDamageable.Armour` (capped at `MaxArmour`); there's no Doom 3 absorption rule. The game's rule is still read from the dll and written down here, unused.
- **Skill level is a host ConVar, default Marine** (`g_skill` 1). Whatever the dll scales by skill (damage to players, pickup amounts, anything else found) reads it.
- **The checkout's addons may be built once** (`SboxBuild build-addons --seed-only`) so its `sbox.exe` runs multiplayer clients. Nothing else in the checkout is built, pulled or switched.
- **The air rule outdoors is in Phase 4**, with `hud.gui`'s air indicator.
- **Not in Phase 4:** spawn-menu prefabs for items and barrels (stay in Phase 6's list), location names (`idLocationEntity`, Phase 6).

**Constraints on every package:** idle without Doom 3 content (no listener, RPC, overlay or per-frame work until a Doom 3 map or entity is in the scene); saves and checkpoints keep whatever new state the package adds (a map-part format change means `MapVersion` 4) and level changes carry it as the game does; profiler scopes on per-frame paths; no edits to the engine or Sandbox.

**Packages, in order:**

1. **4a, damage and vitals.** Facts from base and d3xp `gamex86.dll` and `doom3-player-state`: how the player takes a damageDef (amounts, skill scaling, truncation, the armor rule for the record), max health, what carries across a level change. The skill ConVar. Damage the mount deals to players at the game's amounts. Armor in Sandbox's `Armour`, carried and saved. Players as script entities (`$player1`, traces that hit a player; 5 script sites) with the player natives the scripts call (`getHealth`, `setHealth`, `enableDamage` and whatever the coverage report lists). `Doom3Gui.GiveFocusState` gives real health and armor. `idTrigger_Hurt`. **Done 2026-12-20 (ce3e8182), section below.**
2. **4b, health and armor items, and air.** **Done 2026-12-20, section below.** `idItem` health and armor pickups from `def/items.def` (amounts, caps, sounds, when the game refuses one), taken once for everyone as ammo is; health and armor stations checked against the dll (`Doom3Gui.AddHealth` exists). The game's air rule: airless places, air draining and refilling, damage when out, air tanks.
3. **4c, barrels and moveable damage.** Map entities that take damage: `idExplodingBarrel` (burn, explode, splash, debris), `idMoveable` health and damage, the entity natives for damage, from any damage source (Doom 3 weapons and Sandbox's). **Done 2026-12-21, section below.**
4. **4d, the `hud.gui` overlay.** `hud.gui` run per player with only the windows listed above drawn: objectives (`item_objective`, `item_objectivecomplete`, `target_primaryobjective`, and the player start's own targets, which aren't fired yet), the radio window with `idFuncRadioChatter`, tips (`idTarget_Tip`), the air indicator. Objectives shared through `Doom3Progression`. **Done 2026-12-21, section below.**
5. **4e, PDA contents.** `idPDAItem`, `idTarget_GiveEmail` and `_GiveSecurity`, video disks, the audio log window, pickup notices (also 4b's items), what the first PDA does differently. Fills the PDA screen's empty parts listed in Phase 2. **Done 2026-12-22, section below. Phase 4 is complete.**

### Package 4a: damage and vitals (2026-12-20; committed)

Status: done and committed after my review (I read every changed file and rebuilt offline: 0 errors, 87 warnings; the runs below are the subagent's). The offline build has 0 errors and 87 warnings (the baseline), and the packaged build in the sbox-public checkout's `game\mounts` is current. Saves now use MapVersion 4, so the map part of every existing save and checkpoint is dropped when it loads (the session part still loads). What's new in the map part: script state can name players (save numbers 1,000,000 + slot, which a version 3 reader would fail to find), and hurt triggers keep `on` and `nextTime`. An old save's hurt triggers would only come back at their defaults (on, ready), so the bump is mainly for the player numbers; whether that is worth losing old checkpoints is a decision below.

#### In the original

All of this was read from disassembly of the base gamex86.dll (d3xp where marked), not run, unless marked "run". Runs used dhewm3 through the doom3-player-state skill; the traces are in `scratchpad\4a\ref\`.

- **Damage points for a player** (idPlayer's CalcDamagePoints, base 0x10074b80, d3xp 0x10081e50):
  1. `damage` is read from the damageDef with GetInt, default "20". That is an integer from the start: a "14.5" would be 14.
  2. × the location scale (the mount has no hit locations, so 1).
  3. Only in single player, and only when the inflictor isn't the world: × the skill scale, truncated by ftol. Recruit (0) is ×0.8 with a minimum of 1; Marine (1) is ×1; Veteran (2) is ×1.7; Nightmare (3) is ×3.5. The constants are at 0x101BB08C/90/94. World damage (trigger_hurt, the `damage` console command) is never scaled by skill. Run: all 4 skills, pistol and triggerhurt defs.
  4. × the damage scale passed by the caller (projectile `damage` power, splash falloff, berserk).
  5. If the player damaged themselves: × the def's `selfDamageScale` (default 1 in single player).
  6. God mode gives 0.
- **Armor, recorded only; Sandbox's point-for-point rule is used instead (user, 2026-12-20).** Code at 0x10074d0c..0x10074da2:
  - protection = `g_armorProtection` (0.3; 0.6 in multiplayer). Spawn sets it to 0.2 at Veteran and Nightmare.
  - save = ceil(damage × protection), computed as a float, capped at the armor.
  - damage 0 → nothing.
  - If save ≥ damage: 1 health and damage − 1 armor.
  - Otherwise: damage − save health and save armor.
  - Run: 100 armor at all skills; all rows match.
- **Dynamic protection** (idPlayer::Damage, 0x10074e50, single player, `g_useDynamicProtection` 1):
  - At Recruit and Marine, a hit more than 500 ms after the last one first lowers `g_damageScale` by 0.05 while it is above 0.25 (0x10075358..0x100753b8).
  - Then health damage = ftol(damage × g_damageScale) (0x100753cc), with a minimum of 1. The last-hit time is stamped at 0x100754a4 (pain) or 0x10075446 (death).
  - Player think (0x10083c62..0x10083cdd) raises the scale by 0.05 each frame while more than 500 ms have passed since the last hit, up to 1.
  - In the game the scale is a global cvar; the mount keeps one per player.
  - Run: trigger_hurt_7 on comm1 at Marine takes 14, not 15, every 1000 ms (15 × 0.95 = 14.25 → 14); repeated pistol hits land at 14, 13, 12...
- **Player spawn** (0x10086f88, single player):
  - Below Veteran: health = max(health, 25) (0x10086f96..a5), and the scale is reset to 1.
  - Veteran and up: scale 1 and armorProtection 0.2 (0x10086fc8..0x10087000).
  - Nightmare: the next health take is set for now + 5000.
- **Nightmare drain** (0x10070978..0x100709f0):
  - At Nightmare, outside cinematics, once the time passes the next take and health is above 25: health −5, clamped to 25; next take += 5000. It also plays a sound, which the mount doesn't do.
  - Run: 100 → 95 at 5.2 s, 90 at 10.2 s.
- **Level change** (Phase 3 3a facts, re-run here):
  - Health and armor carry over, and the next map's spawn applies the floor of 25 below Veteran.
  - Run: Marine health 13 arrived as 25; Veteran health 10 stayed 10; armor kept.
- **player.def:** health 100, maxhealth 100, armor 0, maxarmor 125.
- **Saves:** the game writes `g_skill` into its save (0x10039a1e) and sets it back on load (0x1003e9dd).
- **Script events on players:**
  - idEntity's event table (0x101e2510, used by idPlayer) has `setHealth` (0x100bfb40: health = ftol(value), and turns on takedamage) and `getHealth` (0x100be6d0).
  - `enableDamage` (EV 0x104D2750) is only in idMoveable's table (0x101e11e8 → 0x10056a40). It switches whether the moveable damages what it hits; it isn't a toggle on players. mc_underground's crane box and beam are moveables.
- **idTrigger_Hurt:**
  - Spawn (0x1009cd30): `on` (GetBool, default "1") and `delay` (default 1.0).
  - Activate (0x1009cd80) toggles on and off.
  - Touch (0x1009ea50): when on and time ≥ nextTime, damages the toucher with the world as inflictor (so no skill scale), using `def_damage` (default damage_painTrigger). Then it activates its targets and calls its script, and sets nextTime = time + round(delay × 1000). Save at 0x1009ccf0.
  - d3xp's Touch (0x100b3bd0) adds `playerOnly` and `kick_from_center`.
  - Run: comm1 trigger_hurt_7, 14 every 1000 ms, 100 → −12 by 8 s.
- **GUI focus** (0x10071dcb..0x10071e13): `player_health` is "%i", `player_stamina` "%i%%", and `player_armor` "%i%%" of the raw armor (no maximum).
- **Player names:** SpawnPlayer (0x1003a46a) names each player `player%d` with client number + 1 (0x1003a49e), in multiplayer too (class player_doommarine_mp). So `$player1` is client 0, the listen server's own player.
- **Respawn:** in single player, death loads the map's autosave (Phase 3 3d facts). In multiplayer a respawned player spawns anew from the def (health 100, armor 0), and Spawn's skill rules apply. The mount keeps Sandbox's respawn (user, 2026-12-20). The new player object starts with its own fresh dynamic protection, and the Nightmare drain covers it.
- **`$player1` in shipped scripts:**
  - Base: map_recycling2 `make_player_cough` (startSoundShader) and doom_util `waitForButtonPress` (getButtons); monorail's uses are commented out. Nothing calls `waitForButtonPress`: no script, def, GUI or map in base or d3xp pk4s (searched all), so `getButtons` has no live caller.
  - d3xp: inventory, powerup, weapon, bloom and enemy events (list under Later packages).

#### What was built

- `Code/Formats/PlayerDamage.cs` (no engine references, tested offline by `scratchpad\4a\harness`):
  - `Points` and `Final` work as above, with float products.
  - `ArmorSave` keeps the game's armor rule for the record (unused).
  - `DynamicProtection` keeps the per-player scale and counts the frames regained since the last hit. A clock that went backwards (an earlier save loaded) rebases to now.
- `Code/Components/Doom3Vitals.cs` (GameObjectSystem):
  - ConVar `doom3_skill` 0-3, default 1 (Marine), Saved; the host's value counts.
  - `Doom3Vitals.Amount(target, damage, scale, fromWorld, self)` gives the health damage for a player victim on the host. Other targets keep `Damage × scale` as Phase 2 decided.
  - `LevelStarted()` applies the floor of 25 below Veteran, resets protection and arms the Nightmare drain.
  - `Drain` is a StartUpdate listener with ProfileScope `Doom3Vitals.Drain`. It does nothing unless the skill is 3 and a Doom 3 world is loaded.
- Player damage paths now use `Amount`:
  - Projectile direct hits, `RadiusDamage` splash and head splash (`Doom3Projectile.cs`).
  - BFG beams and blast (`Doom3Projectile.Bfg.cs`).
  - Melee (`Doom3Weapon.cs`): a struck player goes through the new host RPC `MeleeStrike` (knockback + damage; berserk is checked on the host). Other targets still use ShootBullet.
  - `DamageDescription.Points` (WeaponDecls.cs) is the def's integer `damage`.
- `Doom3HurtTrigger` (`Doom3Trigger.cs`, built by MapLoader for `idTrigger_Hurt`):
  - Host-side IDoom3Physics with ProfileScope `Doom3HurtTrigger.Touch`.
  - Keys `on`, `delay`, `def_damage`, plus `playerOnly` and `kick_from_center` for d3xp.
  - Activate toggles it. It hurts every player touching it when it fires, then activates its targets and calls its script (the player is the activator).
  - On and nextTime are kept in saves.
- Players as script entities (`Doom3PlayerScript.cs`, `Doom3ScriptSystem.Players`):
  - `$player1` is the host's player; other players get `$player2`, `$player3`... in the order they are first asked for. The game's single-player scripts assume one player, and the host's is the one that always exists.
  - Traces that hit a player return its entity (`Doom3Trace.cs`), and a player entity as the pass entity is skipped.
  - Answered natives: getHealth, setHealth (host), startSoundShader (played at the player), getKey/getFloatKey/getIntKey/getVectorKey (from player_doommarine's def; spawnclass gives idPlayer), getOrigin, getWorldOrigin, getAngles, getViewAngles, getLinearVelocity, isPowerupActive.
  - remove/hide/show/bind/bindPosition/unbind are accepted and do nothing to the player.
  - Weapon events are passed on to the player's active Doom 3 weapon script entity.
  - Save numbers are 1,000,000 + slot (`Doom3ScriptNames`). A player missing on load gives a removed stand-in.
- Entity health natives (`Doom3EntityEvents.cs`):
  - getHealth/setHealth on any entity: an IDamageable's health, else a kept value, else its `health` key.
  - enableDamage on an idMoveable is answered and does nothing.
- `Doom3Gui.GiveFocusState` gives real `player_health` ("73") and `player_armor` ("42%").
- `Doom3LevelChange.MapStarted` calls `Doom3Vitals.LevelStarted`.
- `Doom3SaveState`: the session part keeps the skill (as the game's save does); `MapVersion` is 4.
- Armor: nothing in 4a gives armor. Pickups and stations (4b) will write `IDamageable.Armour`, capped at MaxArmour. Sandbox's own save keeps Health and Armour, and the in-place map swap keeps the player object.

#### Checked (all run)

- Offline harness (`scratchpad\4a\harness`): the mount's numbers against all 42 player damage records of the dhewm3 runs match. The runs cover skills 0-3, armor 0 and 100, pistol/triggerhurt_15/explodingbarrel defs, dynamic protection sequences, level change floors and trigger_hurt. The first try in double precision was off by one on 5 armor rows at protection 0.2; float fixed it.
- Editor (checkout's sbox-dev, mounttestingmap, comm1):
  - In trigger_hurt_7 the player loses 14 at +66 ms, then every 1000 ms (100, 86, 72 ... 2, dead at 7 s), as in dhewm3.
  - `$player1` resolves, with kind idPlayer.
    - getHealth 100; setHealth(55.7) gives 55, and getHealth then reads 55.
    - getKey spawnclass "idPlayer", classname "player_doommarine", name "player1"; getIntKey maxhealth 100.
    - getOrigin is the player's; startSoundShader player_cough works; remove leaves the player in place.
    - A trace along a line through the player hits it and returns `$player1`; with `$player1` as the pass entity it goes through.
  - GUI focus with health 73.6 and armor 42 gives "73" and "42%".
  - Save/load: trigger_hurt_7 toggled off at skill 2, saved, toggled back on at skill 1, loaded: off and skill 2 again. No new log lines.
  - Level change through target_endlevel_1 (comm1 → recycling1) at Marine with health 13 and armor 30: same player, health 25, armor 30.
- Multiplayer (host editor + client + late joiner, checkout's sbox.exe, 640×360):
  - On flatgrass with a client connected, no Doom 3 log lines on either machine and no Doom 3 entities on the client.
  - On comm1, the client's player (Bart) in trigger_hurt_7 lost 14 every 1000 ms, applied by the host. The late joiner (Lisa) got the same.
  - `$player1` was the host's player, `$player2` the client's, `$player3` the late joiner's.
  - Logs on all three: only engine pipeline-wait warnings and the known Doom3ParticleMesh view warning.
- Same editor, recycling2:
  - `make_player_cough` run through the VM (RunScript from the world): thread started; `startSoundShader` handled (23 calls in the scene); no unhandled event in the scene's coverage and no log lines.
  - Rocket launcher fired at the feet through `doom3_weapon_trace`: Marine 100 → 53 (47), dhewm3 28 + 19 = 47 → 53. Veteran 100 → 13 (87), dhewm3 51 + 37 = 88 → 12 (see Open defects). dhewm3 runs: `ref\dmgrocket_s1`, `ref\dmgrocket_s2`.
  - Fists swung after the rocket runs: no errors.
  - Nightmare: health 100 → 95 at 5050 ms and 90 at 10050 ms after switching to skill 3 (dhewm3: 95 at 5.2 s and 90 at 10.2 s after spawn).
- No GPU errors.

#### Not checked, assumptions

- **Precision:** the game multiplies in single precision as dhewm3 does. Doom3.exe's x87 control word wasn't checked. A case that would tell them apart: triggerhurt_100 at Marine with protection, 95 against 94.
- Melee through `MeleeStrike` wasn't run with a player as the target (a client hitting another player); only built. Its amount path is the same `Amount` as projectiles. The fists were swung once solo after the change, with no errors; whether they struck anything wasn't checked.
- Splash and BFG amounts on players weren't run in the editor; they share `Amount` with the harness-checked code. The soul cube was left alone: its targets are only NPCs (`FindEnemy` takes BaseNpc), never players.
- The Nightmare drain doesn't stop in cinematics, and plays no sound.
- Sandbox's spawn protection or god mode can refuse a hit after the dynamic protection has already moved on.
- Sandbox doubles damage for the "head" tag; Doom 3 sources don't tag heads (hitboxTags off for players).
- Per-player dynamic protection instead of the game's one global scale (multiplayer only matters).
- trigger_hurt hurts every player touching it on the same fire, each with their own protection.

#### Open defects

- Player events still unanswered (counted by `doom3_script_coverage` as idPlayer):
  - getButtons (doom_util waitForButtonPress), getCurrentWeapon, disableWeapon/enableWeapon, selectWeapon.
  - d3xp's give/removeInventoryItem, setPowerupTime, hasEnemies, weaponAvailable, toggleBloom/setBloomParms, getWeaponEntity, get*Weapon, closestEnemyToPoint, touches, getMins/getMaxs, stopHelltime.
- idTrigger_Fade is still unfinished.
- **trigger_hurt hurts only players.** The game hurts any entity that takes damage (d3xp's `playerOnly` limits it). The mount's trigger tracks only touching players. Non-player IDamageables (Sandbox NPCs and props) in a hurt trigger take nothing. Left for Phase 5, when Doom 3 monsters exist (decision below).
- Self rocket at Veteran: 87 against the game's 88 (body 51 + head 37). Marine matches exactly (47). The vitals arithmetic is the same as in the harness, so the 1 point is the splash falloff the mount measures from its own bounds (Phase 2), which truncates 51 to 50.

#### Decisions for the user

- MapVersion 4 drops the map part of existing saves and checkpoints. The alternative is version 3 with player numbers that an old reader can't resolve; old saves don't have them, so loading old saves under version 3 would work.
- trigger_hurt on non-players: now or with Phase 5's monsters.
- `$player1` is the host's player; other players get 2, 3... in the order first asked for, not by client number as the game does. The game's single-player scripts only use `$player1`.

#### For later packages

- Skill also changes:
  - Which entities spawn: not_easy/not_medium/not_hard (0x100382a3), and at Nightmare the medkits are skipped.
  - weapon_nightmare (0x100852fa).
  - AI melee damage (0x100b931e, Phase 5).
  - Armor protection 0.2 at Veteran and up (recorded only, as armor uses Sandbox's rule).
- 4b: health/armor stations and pickups write Health/Armour capped at MaxHealth/MaxArmour. Check `Doom3Gui.AddHealth` against the dll then.
- Items taken are gone for everyone (shared progression).
- **Spawn filters by skill are missing:** the mount spawns every entity whatever `not_easy`/`not_medium`/`not_hard` say (0x100382a3), so at Marine some items and monsters exist that the game leaves out. Done in 4b (host-side removal at map start).

### Package 4b: health and armor items, and air (2026-12-20; committed)

Status: committed after my review (I read every changed file and rebuilt offline: 0 errors, 87 warnings, the baseline; I ran nothing in the game, so the runs below are the subagent's). The offline build has 0 errors and 87 warnings (the baseline). The packaged build in the sbox-public checkout's `game\mounts` is current. MapVersion stays 4 (the user confirmed 2026-12-20: no saves exist, so no compatibility is needed).

The save format changes like this:
- The map part gains component states under new names, `item` (`armed`) and `portalBlocker` (`flipped`, `stamp`). Both are kept as the difference from how the entity spawned, so an entity a save has no record of reads as spawned.
- The players part gains an optional `air`.
- A save from before 4b would lose its map part on a map with a backpack ("item N isn't there": backpacks are no longer loose items). Not run; moot as no saves exist.

Also in this package, at the user's request: hurt triggers hurt non-players (see the hurt trigger bullets in each section).

#### In the original

All of this was read from disassembly of the base gamex86.dll (d3xp where marked), not run, unless marked "run". Runs used dhewm3 through the doom3-player-state skill (entity sets through its `record entity all`); the traces are in `scratchpad\4b\ref\`.

- **Spawn filter by skill** (idGameLocal::InhibitEntitySpawn, base 0x10038280, d3xp 0x1003c3a0):
  - Single player: skill 0 reads `not_easy`, 1 `not_medium`, 2 and 3 `not_hard`. Each is a GetBool (atoi), so admin's `"not_hard" " 1"` counts.
  - d3xp only: at 3, `not_nightmare` too, when `not_hard` didn't already keep the entity out. Base has no `not_nightmare` string; the 68 such keys in d3xp maps count only there.
  - At 3, the classnames `item_medkit` and `item_medkit_small` are kept out (Icmp, ignoring case); d3xp adds `moveable_item_medkit` and `moveable_item_medkit_small`.
  - Multiplayer (not done, see decisions): only `not_multiplayer` is read, and `weapon_bfg` and `weapon_soulcube` are kept out unless a server flag (0x1043F420) says otherwise.
  - Called at map spawn (0x1003b581, where inhibited entities are counted and skipped, so their numbers go unused) and at loadgame (0x1003ea1f), which runs after g_skill is set from the save (0x1003e9dd). Script spawns don't go through it (run: an `item_medkit` spawned at Nightmare exists).
  - Run: admin at skills 0-3 and erebus2 at 2-3. No entity the rule keeps out exists in dhewm3, and every other named entity does. The only misses are info_locations, which appear in dhewm3 under `#str_` names. Inferred, not read: the game seems to rename them to their location strings.
- **Who a hurt trigger hurts** (scope addition, 2026-12-20; read, not run):
  - idTrigger_Hurt::Touch (base 0x1009ea50) has no check on the toucher's class. When on and time ≥ nextTime, it calls the toucher's virtual Damage (vtable +0xA0) with no inflictor or attacker, the zero direction, def_damage, scale 1.0 and location −1. Then come ActivateTargets(toucher), CallScript, and one nextTime for the whole trigger.
  - Touches come only from idEntity::TouchTriggers (0x1001f1e0). It collects the CONTENTS_TRIGGER (0x1000) clip models in the entity's bounds, skips itself, checks the trigger answers EV_Touch (0x101EC3A8) and that the clip model is really touched, then sends EV_Touch.
  - Its only callers in base:
    - idPlayer's think (0x10083c49);
    - idActivator's Think (0x1004fda3, `func_activator`, from its vtable 0x101b6104 and type info "idActivator");
    - three idAI movement functions (0x100baf39, 0x100bb761, 0x100bbccc, next to AI move debug strings).
  - Moveables, ragdolls and items never touch triggers, so trigger_hurt hurts players, monsters and func_activator only.
  - The skill scales (0x101BB08C/90/94) are read only in idPlayer's damage points (0x10074c15..3f). Dynamic protection and armor are idPlayer::Damage's. So a non-player takes the def's damage with none of 4a's player factors.
  - d3xp's Touch (0x100b3bd0) reads `playerOnly` (atoi). When set, it returns before anything (no damage, no targets) unless the toucher is an idPlayer (type range check 0x100b3c38).
- **Items** (idItem, base 0x1004a370 Spawn, 0x1004a740 Pickup, 0x1004a960 Touch, 0x1004a9a0 Event_Trigger; idPlayer::GiveItem 0x10080cb0):
  - GetAttributes (0x1004b510) gives every `inv_*` key, prefix stripped. idPlayer::Give runs on each, and the item is taken if any of them returned true. A dead player gets nothing; in multiplayer neither does a spectator.
  - idPlayer::Give (base 0x10080ad0, d3xp 0x10092e80):
    - `health` is refused at or above maxhealth (100). Otherwise atoi is added and capped; an amount of 0 still returns true.
    - `stamina` is refused at 100; atof is added, capped at 100.
    - `heartRate` adds, capped at 130.
    - `air` is refused at or above pm_air (1800). Otherwise airTics = ftol(airTics + atoi × pm_air × 0.01), capped, so 50 is 900 tics.
    - Anything else goes to idInventory::Give (0x1007efe0):
      - `armor` is refused at or above maxarmor (125); otherwise added and capped.
      - `ammo_*` is refused at the type's maximum; otherwise added (0 still counts) and capped.
      - name/icon/item return false. Unknown keys log "Unknown stat" and return false.
  - Trigger:
    - idItem: the entity's own clip box (`size` "32 32 32" from the item defs gives −16..16 by −16..16 by 0..32). With `triggersize` set, the clip model becomes a cube of ±triggersize about the origin instead (0x1004a3f6; 0x1053AC4C is the zero vector).
    - idMoveableItem (RoE's `moveable_item_*`): a cube of ±`triggersize`, default "16.0" (0x1004c0bc).
  - canPickUp = !(triggerFirst || no_touch). Touch needs a player and canPickUp. Event_Trigger arms a triggerFirst item that can't be picked up yet; otherwise, with a player as activator, it picks up.
  - Pickup:
    1. `snd_acquire` on channel 7.
    2. ActivateTargets(player).
    3. Hide.
    4. In multiplayer, respawn after `respawn` seconds (default 20) unless dropped or no_respawn; otherwise a 5000 ms post (taken to be the remove), unless inv_objective, dropped or inv_carry.
  - `spin` (or multiplayer) makes it spin and bob 4 units (`cos`).
  - Run (test map, skills 0 and 3):
    - medkit refused at 100 and taken the moment health dropped (+25); small medkit +15.
    - shard +5; vest +50 to 125; shard refused at 125.
    - canister refused at full air.
    - backpack of zeros still taken (ammo under maximum).
    - Nightmare's drain explains a 90 → 95 instead of 100.
- **Item defs:**
  - base:
    - item_medkit: inv_health 25, snd_acquire guisounds_health.
    - item_medkit_small: 15.
    - item_armor_security: inv_armor 50, sound_vest_acquire.
    - item_armor_shard: 5, sound_shard_acquire.
    - item_aircannister: inv_air 50, air_cannister_pickup.
    - item_backpack: every inv_* 0, with maps setting their own (admin's gives armor 50 and ammo); pack_pickup.
  - d3xp: `moveable_item_*` versions of all of these; item_envirotank (inv_enviroTime 30).
  - powerup_megahealth (inv_health 200, idItemPowerup) is multiplayer only.
- **Health station** (idPlayer GUI command "addhealth", base 0x1007c96d): if health < 100 (a constant), stored = atoi(spawnArg gui_parm1), given = min(10, stored); the spawnArg and the GUI state gui_parm1 become stored − given; health += given, capped at 100. "addhealth" is the only station command in the shipped GUIs (healthstation, e2_healthstation, p1_healthstation); there are no armor chargers.
- **Air** (idPlayer::UpdateAir, base 0x10073410, d3xp 0x10080460, every player think at 60 Hz):
  - Nothing happens with health ≤ 0.
  - The vacuum area is set by idVacuumEntity::Spawn (0x10053cc0) as PointInArea(origin); a second info_vacuum only warns. With none (−1), there's no air rule.
  - Airless means AreasAreConnected(vacuumArea, playerArea, PS_BLOCK_AIR = 4). In Doom3.exe (0x4b76a0) an area of −1 gives false, and otherwise it compares the two areas' flood numbers for that bit (0x4b7640, re-flooded by SetPortalState 0x4b7750 on each change).
  - Portal states (SetPortalState 0x10038f60; the last one set wins):
    - doors: shut 7, open 0;
    - func_portal: 7 with start_on, else 0, flipped on activate (0x10054a30, 0x10050aa0); its portal is found from its bounds grown by 32;
    - info_vacuumSeparator: 6 until activated, then 0 (0x10053990, 0x10050580); found from origin ±16;
    - location separators: 2 (no air bit).
  - Without air:
    - on entering, snd_decompress (channel 0), the looping snd_noAir (channel 4) and the HUD's "noAir";
    - airTics −1 a tic, staying at 0;
    - once empty, damage_noair whenever time > lastAirDamage + delay × 1000. lastAirDamage starts at 0, so the first hit is at once.
  - With air: on leaving, snd_recompress, channel 4 stopped and HUD "Air"; airTics +2 a tic up to pm_air.
  - HUD `player_air` = airTics × 100 / pm_air.
  - damage_noair: damage 10, delay 3.0, noArmor 1, knockback 0, no_air 1. A no_air def on a living player plays snd_airGasp instead of the pain sound (0x10075185).
  - d3xp: powerup bit 7 (enviro time) means not airless.
  - Air is set full in idPlayer::Init (0x1007fce7, via 0x10085adc) every spawn. GetPersistantData has no air key, so a level change doesn't carry it.
  - Maps with info_vacuum: alphalabs2, comm1, commoutside, mc_underground, recycling1, erebus6, phobos2, phobos3. Separators are only in alphalabs2 (4). The airlocks are func_portals with start_on (8 in commoutside).
  - Run (commoutside, Marine): the start is an airlock (air). At the info_vacuum's spot a canister was accepted at once; damage_noair came 1800 tics after air was full, then every 181 tics (3016 ms), 9 health each (the def's 10 after 4a's dynamic protection); a canister while empty bought 900 tics.

#### What was built

- `Code/Formats/PlayerItems.cs` (no engine references; offline harness `scratchpad\4b\harness`): Atoi, `Inhibited`/`InhibitedSkills`, StatOf, GiveHealth, GiveArmor, GiveAir, AirTic, AirPercent, Attributes.
- **Skill filter:**
  - MapBuilder keeps each entity's mask on its Doom3Entity or Doom3MapItem (`InhibitedSkills`, bit N for skill N).
  - An entity with a mask is never batched (`IsStatic`), and one with no object of its own gets one.
  - `Components/Doom3SkillFilter.cs` runs on the host as the world starts. It goes after `saveState.Restore()`, which sets the save's skill, and before `StartMap`, so scripts never see the entities.
  - Each inhibited entity gets a removal record (unless it's a network object), is disabled at once (Destroy is deferred) and is destroyed.
  - Clients and late joiners get the existing removal records; record 14 is unchanged, and the built map stays the same for every skill. Numbers stay as the map file has them.
- **Items** (`Components/Doom3Item.cs`) on idItem and idMoveableItem entities whose `inv_*` include health, armor, air or ammo (not inv_weapon or inv_carry):
  - The keys are the entity's over the def's, in a Dictionary; plus sound, InvName/InvIcon, the trigger box as above, triggerFirst/no_touch, and `CanPickUp`.
  - The host checks every player's body box (PlayerController radius/height) each fixed update.
  - Giving: health capped at MaxHealth; armor capped at **MaxArmour (100, Sandbox) instead of 125**; air through Doom3Air; ammo through `Doom3Ammo.GiveAmmo` with the refusal rule.
  - When taken: `Doom3Ammo.PlayTaken` (now internal), ActivateTargets, the static `PickedUp` event (the hook for 4d/4e), a removal record, then disable and Destroy.
  - IDoom3Saved "item" keeps canPickUp. No respawn and no spin.
- **IdTech4Mount:** the ammo prefab path is only for items that give one ammo type and nothing else (`GivesOneAmmo`). The backpack is no longer an ammo prefab that gives 0 and is never taken; it's a Doom3Item with the map's amounts.
- **Station:** `Doom3Gui.AddHealth` now reads gui_parm1 with atoi, with the dll facts in its comment. It otherwise already matched.
- **Air** (`Components/Doom3Air.cs`):
  - A GameObjectSystem plus the `Doom3Vacuum` component (info_vacuum) and `Doom3PortalBlocker` (func_portal, info_vacuumSeparator; IDoom3Activatable; IDoom3Saved "portalBlocker" keeps on and stamp).
  - The flood goes from the vacuum's area over portals that aren't blocked, the last writer winning. Doors come from `Doom3Areas.DoorStates()` (shut, stamped when they change, spawn order by entity number); blockers carry their own stamps.
  - New `Doom3Areas` APIs: MapWorld, FindPortal, DoorStates, Flood.
  - Air per player on the host, counted in script frames (paused while the map is held), with the damage through `Doom3Vitals.Amount(fromWorld)` + OnDamage, tag `doom3_noair`.
  - Sounds by broadcast RPC: decompress, recompress and gasp for everyone; the breathing loop only for the player it belongs to, as their own.
  - The owner gets the percent by a filtered RPC when it changes: `Doom3Air.LocalAirPercent` for 4d. `AirOf`/`IsAirless` on the host.
  - `MapStarted` (called from the world's OnStart before Restore) fills everyone's air for a new map.
  - Idle: the listener returns at once without an info_vacuum.
  - Teardown:
    - A player object that goes while airless (a death Sandbox destroys first, a disconnect) has its breathing stopped for its owner.
    - On a new map, and when the last info_vacuum goes (leaving Doom 3 content), the host sends HUD air 100 and stops all breathing, but only if anyone had air state, so the idle rule holds.
    - Vacuums and blockers are matched to the current map's parent, so a level change's old map doesn't count.
    - Blockers that come later find their portal at the next update, not in OnEnabled, which would build the area table mid-load.
- **Saves:** the players part writes `air` when it's below full and the player isn't leaving for another map; RestorePlayer sets it.
- **Hurt triggers hurt non-players** (`Components/Doom3Trigger.cs`, Doom3HurtTrigger; scope addition):
  - On the host, any `Component.IDamageable` entering its box that isn't a player is kept, by the object that came in. Each time the trigger goes off it gets the def's damage (`Doom3Vitals.Amount`'s non-player branch: no skill, armour or protection), tag `doom3_trigger_hurt`, then ActivateTargets with it as activator, CallScript and SIG_TOUCH, as for players.
  - `playerOnly` skips them all, and there's no knockback for them.
  - Doom 3 map entities are only hurt when they carry the new marker interface `IDoom3TouchesTriggers` (the hook for Phase 5's monsters and func_activator; nothing has it yet). So 4c's moveables won't be hurt, as in the game.
  - Anything else that can be hurt and isn't a Doom 3 entity is hurt (Sandbox's NPCs, props with health, vehicles, dynamite). That goes beyond the game, where only actors touch triggers: see decisions.
  - The interval is the trigger's, shared: everyone in it is hurt on the frame it goes off (4a's existing choice for several players, now also for non-players).
  - Clients don't collect anything: hurting runs on the host's game frames only.

#### Checked (all run)

- Offline build 0/87. Harness: every give/refuse number of the item runs, the air timing (first hit, 181-tic gap, 15 s refill, canister) and the filter over all 56 maps' 84,742 entities at 4 skills against an independent count. All pass.
- Editor (checkout's sbox-dev, mounttestingmap):
  - admin at Nightmare: no entity with the skill's bit left; 13 with a mask kept (the map file predicts 13); no medkits.
    - Vest +50 and capped at 100 by MaxArmour; shard refused at 100.
    - The triggerFirst vest isn't taken by touch, is taken after Activate.
    - The backpack is taken (admin's gives armor 50 and ammo).
  - commoutside at Marine: 39 masked entities kept, and items 71 shards / 21 small / 17 canisters / 14 medkits / 8 vests, all as predicted from the file.
    - Medkit refused at 100, then 53 → 78 while standing on it; small 78 → 100; medkit 93 → 100.
    - Station: 50 → 60 (gui_parm1 50 → 40), again 60 (→ 30), 95 → 100, refused at 100.
    - Air: the airlock has air; the vacuum spot is airless (1800 → 1710 in 1.5 s). From air 60, damage at +1017 ms then every 3016/3017 ms, 9 each. A canister by touch while empty gave 881 (900 less 19 tics); back in the airlock +118 in 59 tics.
  - Save/load (commoutside): a taken medkit stayed gone; air 1000 came back (863 after 2.3 s more of vacuum); a func_portal flipped before saving came back flipped.
  - Level change commoutside → comm1 with air 488 in vacuum: same player, air 1800.
  - Re-run on the final build (after the save-key, blocker and teardown fixes):
    - Save/load on commoutside: medkit gone, air 1000 → 874 after the load's drain, the flipped portal still flipped.
    - The census matched before and after: touchable items 129/130, no triggerFirst item touchable, blockers on 5/8 of 8 start_on. Two airlock portals were already off before the test's flip, so the map's scripts do toggle them.
    - Level change commoutside → comm1: air 487 → 1800, HUD air back to 100, comm1's 6 blockers and 1 vacuum in use, no warnings.
  - Resurrection of Evil, erebus2:
    - At Nightmare, 16 masked entities kept, which the map file predicts. No medkit of either kind left (15 are kept out at 3, including moveable ones, which are network objects; this exercises `not_nightmare` and the filter's networked branch).
    - At Marine, 31 masked entities kept (predicted 31).
    - Moveable pickups (network objects) are taken by touch: moveable_item_medkit_small 50 → 65, moveable_item_medkit 50 → 75, moveable_ammo_clip_small taken. One more run read 55, which was the arrival fall damage again.
  - The editor filter runs cover admin at 3, commoutside at 1 and 2, and erebus2 at 1 and 3. All four skills on every map are covered by the harness, and admin 0-3 / erebus2 2-3 by dhewm3.
  - Hurt trigger on comm1's trigger_hurt_7 (damage_triggerhurt_15, delay 1, Marine), with the player elsewhere:
    - Sandbox's ScientistNpc (health set to 100) and a Prop with health 500 (Rigidbody and BoxCollider) both lost 15 at 750-784 ms and then every 1000 ms (100 → 25, 500 → 425 in 5 s).
    - With its spawn health of 5, the scientist died at the first hit.
    - A Prop with no physics body (static) isn't touched: triggers only see moving bodies.
- Multiplayer (host editor + client + late joiner, checkout's sbox.exe at 640×360):
  - On flatgrass with a client in: no Doom 3 entities and no Doom 3 log lines on the client or the host.
  - commoutside at Veteran (host skill 2, clients' own 1): host and client built the same set (2263 map entities, same checksum).
    - The client's player, left at its flatgrass spot (outdoors there), ran out of air and was killed by damage_noair applied by the host; it respawned in the airlock with HUD air 100.
    - The client took a medkit: host gave 50 → 75 to the client's player; the medkit was gone on both (2260 entities each).
    - The client's HUD air went down (95) while the host counted its air (1694) in vacuum.
  - The late joiner had the same 2260 entities and checksum, without the taken medkit.
  - No mount warnings, exceptions, RPC or GPU errors on any of the three.
  - A second run, host + 1 client on comm1, for the hurt trigger: the client saw the host's damage on its proxies (ScientistNpc 40 and Prop 440 mid-run, as on the host), and both were gone after the host destroyed them. No warnings. This run was on the final build; the 3-machine run above was on the build before the advisor's fixes.

#### Not checked, assumptions

- func_portal's portal is found from its origin ±32, taking its bounds to be a point (no model, no size). Not compared with the game per portal; the commoutside airlock had air as expected.
- The airlocks cycling through their scripts (func_portal toggled while doors open and close) wasn't played through with a sample inside the airlock. Only a direct Activate was run (in the save test), though the census shows the scripts flipping two portals.
- Not re-run on the final build in multiplayer: the item take, air drain and late joiner (they ran on the build before the fixes to blocker refind, teardown and save keys, which don't touch those paths).
- The pick-up check reads `CanPickUp`, which follows `StartsTouchable` until armed or loaded, so it's right however the component's properties are set (run-time AddComponent runs OnAwake first).
- After a load, doors' stamps go back to spawn order, so a door opened after a func_portal on the same portal was flipped loses to it until it moves again. None of the shipped airlocks are known to need this.
- Separators (alphalabs2) weren't run.
- The player's area is the area at origin + 1 up. The game uses its one PVS area, or PointInArea of the origin.
- The trigger box doesn't turn with the entity (only the cube and the def boxes are used, and both are symmetric in x/y).
- The envirotime check wasn't run (no airless RoE map was tried, and there's no envirotank pickup).
- Behaviour change: RoE's `moveable_ammo_*` and `moveable_item_*` are now pickups (they were physics props only).
- The noAir loop and the other air sounds weren't listened to. The loop is played 2D for its own player only.
- Health given is an integer of the current health, so 0.5 + 25 = 25; Sandbox health is a float.
- A dead player in vacuum: the mount stops their breathing loop. The game just stops updating air.

#### Open defects

- damage_noair is `noArmor` in the game, but Sandbox's armour takes it first (no way past it): see decisions.
- item_envirotank (d3xp) isn't a pickup: enviro time comes from Doom3Powers, which needs an artifact to give it.
- Multiplayer-only behaviour isn't done: respawning items, spin, and the `not_multiplayer` filter.
- Weapons and the single-ammo prefabs still ignore `triggerFirst`, `no_touch` and `triggersize` (pre-existing; 71 health/armor items had triggerFirst, plus ammo and weapons). Only Doom3Item honours them.
- A player teleported in keeps their speed: one test lost 10 health on arrival, most likely Sandbox fall damage (not air). Not mount code.

#### Decisions (the user answered 2026-12-20)

1. **Armor cap:** pickups stop at Sandbox's MaxArmour 100 (the game allows 125, so a second vest at 90 gives 10, not 35). **Keep 100.**
2. **damage_noair and armour:** the game ignores armor for it; Sandbox's armour soaks it. **Keep** (Sandbox's armour rule).
3. **Multiplayer filter:** the mount plays the campaign in multiplayer as single player, so it uses the skill keys, not `not_multiplayer`, and keeps the BFG and soul cube. **Keep.**
4. **Spawn-menu backpack:** item_backpack is no longer an ammo prefab, so it's gone from the spawn menu's ammo prefabs (it gave nothing there anyway). **Fine.**
5. **What hurt triggers hurt beyond the game:** 23aa598b hurts every Sandbox thing that can be hurt (NPCs, props with health, vehicles, dynamite, grenades). In the game only actors touch triggers (players, monsters, func_activator). **NPCs only:** done in the follow-up below.

#### Follow-up: hurt triggers hurt NPCs only (2026-12-20; committed)

The user chose NPCs only for decision 5. A hurt trigger now hurts players, s&box NPCs, and Doom 3 entities marked `IDoom3TouchesTriggers`. Props with health and other damageables are no longer hurt.

- The NPC type is the engine's `Sandbox.Npcs.BaseNpc` (`engine/Sandbox.Engine/Scene/Components/Game/Npc/BaseNpc.cs`, a Component and IDamageable). Every Sandbox NPC derives from it:
  - `ScientistNpc`, `DriverNpc` and `ExampleNpc` directly;
  - `CombatNpc` through the engine's `BaseCombatNpc`.
- `Doom3HurtTrigger.Victim` checks, in order:
  1. a `BaseNpc` on the object that came in or its ancestors;
  2. otherwise an `IDoom3TouchesTriggers` with an `IDamageable` (on it, its ancestors or descendants);
  3. otherwise nothing.
- Doc comments updated: the class summary, `Victim`, and the `others` field.
- Checked: offline build 0 errors / 87 warnings, and the packaged build in the checkout.
- Host + 1 client on comm1's trigger_hurt_7 (damage_triggerhurt_15, delay 1, Marine):
  - The ScientistNpc went 100 → 85 → 70 → 55 → 40 → 25 at 767 ms and then every 1000 ms.
  - The physics Prop (health 500, Rigidbody and BoxCollider) stayed at 500.
  - The client's proxies showed ScientistNpc 70 and Prop 500 mid-run.
  - No warnings on either machine.

#### For later packages

- 4d HUD: `Doom3Air.LocalAirPercent` (client), `AirOf`/`IsAirless` (host); `Doom3Item.PickedUp` with InvName/InvIcon for the pickup notice. The game sends the HUD events "noAir"/"Air" on the transitions; the mount has no such event yet, only the sound RPCs there and the percent.
- 4c: idMoveableItem damage and physics are as before; only the pickup was added.
- Phase 5 (AI): no monster cares about air. Monster entities (and func_activator if it's done) should carry `IDoom3TouchesTriggers` with an `IDamageable` so hurt triggers hurt them. They get the def's damage with no skill (read above).

### Package 4c: map entities that take damage (2026-12-21; committed)

#### In the original

Read = disassembly of the Steam base gamex86.dll (d3xp's where named) or the def/map files. Run = dhewm3 through doom3-entity-trace on the agenttest room (`scratchpad\4c\ref\barrels.trace.txt`, `moveables.trace.txt`, `collide3.trace.txt`).

- idExplodingBarrel (227 in the campaign; maps use `moveable_explodingbarrel` and `moveable_burningbarrel`):
  - Health from the def: explodingbarrel 25, burningbarrel 15 (read, run). damage_bullet_pistol takes 14 a hit, so the second pistol hit kills an exploding barrel (run).
  - Damage (0x10057710, read): a damageDef with a `radius` key doesn't take health; it posts EV_Explode 400 ms later (run: a barrel 47 units from an exploding one went off 400 ms after it).
  - Killed (0x10058d20, read; run): with `burn` > 0 and not yet burning, it starts burning (`model_burn` particle) and explodes `burn` seconds later (burningbarrel: killed at 4.0 s, exploded at 6.5 s). Hits while burning only lower health. No `snd_burn` in the shipped defs.
  - Explode (0x10058c30, read; run): hidden at once; `snd_explode`; particle `model_detonate` at the bounds centre (AddParticles 0x10058930); a light at origin + 128 z with parms 0-3 = 2 and `light_radius`, freed after 250 ms (AddLight 0x10058ad0, Think 0x100586c0); splash through `def_splash_damage` with the barrel as inflictor and the attacker passed on (null for chain and burn explosions); `def_debris*` launched along a random direction (run: 4 debris); `model_damage` shown if set; targets activated only with `triggerTargets` 1; removed 5000 ms after the explosion, debris with it.
  - Splash on the player (run, 83 units, Marine): scale 0.4071 body, 0.1541 head, 115 + 43 damage, attacker world.
  - Activate (0x100577f0, read): kills it. Respawn (0x100591b0, read): multiplayer maps only.
- idMoveable / idBarrel (share Collide, Damage and Killed, read from the vtables):
  - Health from the def, 0 = dies on the first damage (run: moveable_cokecan 20; moveable_cartonbox1 0).
  - Killed (0x10057e80, read; run): `unbindondeath` unbinds; `broken` model swapped in; `explode` 1 removes it 1000 ms later; targets activated with itself as activator; takedamage off.
  - The damage scale doesn't matter: entity damage is the def's `damage`, truncated (run: scale 0.01 still did 14).
  - Collide (0x10057a60, read): with `def_damage` and damage on, a hit faster than minDamageVelocity (100; d3xp 300) damages what it hit, scaled by sqrt((v - min) / (max - min)) under maxDamageVelocity (200; d3xp 700), at most once a second. `enableDamage` (0x10057490, table 0x101e3270) turns it on/off; `damageWhenActive` 1 starts it off. Run: a carton box with damage_VagaryObject thrown at the player hit at 536 u/s and did 9; with `damageWhenActive` 1 nothing. d3xp's Collide (0x100629ac) adds `monster_damage` on AI (Phase 5).
- `setHealth`/`getHealth` are idAI's alone (table entries 0x101e45a8/0x101e45b0, handlers 0x100c0580/0x100bf110); idEntity's table (0x101e2510) and idMoveable's have neither. 4a's comment, which put them on idEntity, was corrected; the mount still answers them on anything and doesn't turn a moveable's takedamage on.

#### What was built

- `Doom3Damageable` (new), added by `MapLoader` to idMoveable, idBarrel and idExplodingBarrel entities with a body: an `IDamageable` (Doom 3 and Sandbox damage both arrive in `OnDamage`, on the host) and an `ICollisionListener` (Collide). Phases Normal, Burning, BurnExpired, Exploding; the burn and splash delays are posted events (`<explode>`, saved with the map).
- Explosion effects reach every machine in one HostOnly broadcast (sound, particle, 250 ms light, debris with the host's directions); the phase goes through new sync record 17, so late joiners see burning barrels and killed moveables. Hidden and removed state use the existing records.
- `Doom3Damage` (new): which damageDef a hit came from, set around the mount's own damage calls (projectiles, splash, melee), so Doom 3 hits follow the def's rules and Sandbox hits use their amount and tags. Sandbox damage: amount rounded up; "explosion" = splash (a barrel goes off 400 ms later); "impact" ignored; a Sandbox-side melee claim from a Doom 3 weapon uses that weapon's melee def.
- Debris: `Doom3BrassSystem.Launch` (velocity, `random_velocity`, `angular_velocity`, skin), sharing the brass pool and its limit.
- `enableDamage` is real; activating a barrel kills it.
- Map props no longer take engine impact damage (`EnableImpactDamage = false`).
- Splash still pushes moveables and barrels; they don't count as actors for detonation or blood.
- Map state key "damage" (health lost, damage off, collision damage off, phase), only where it differs from spawn. MapVersion stays 4.

#### Checked

- By me: read every changed and new file; offline build 0 errors, 87 warnings, after the review fixes too.
- The subagent's word (checkout editor, mounttestingmap `scenes/main.scene`, enpro, caverns1, alphalabs1, Marine):
  - Pistol: a burning barrel burns at the second hit and explodes 2.52 s later (game 2.5); an exploding barrel goes off at the second hit, its neighbours 0.39-0.41 s later per step (game 0.4), all removed at 5.0 s.
  - Sandbox damage: three `ShootBullet` hits of 10 explode a barrel; a health-0 moveable dies at the first; `RadiusDamage` "explosion" sets a barrel off 0.42 s later.
  - Save/load mid-burn: exploded 1.40 s after the load (1.36 expected); an exploded barrel gone 3.91 s after the load (3.86 expected); the killed moveable stays killed.
  - Activating a barrel; a level change enpro → alphalabs1; a desk lamp's and an exploding tank's (`triggerTargets`) light targets; a `def_damage` moveable dropped onto a barrel sets it off, and not with damage off.
  - Player 89.5 units from a barrel: 300 → 93 (fits the game's falloff; not run at dhewm3's distance).
  - Multiplayer (editor host + client + late joiner, hidden desktop, 640×360, enpro): the client's pistol explodes barrels in two hits (host saw 25 → 11 → -3), chain reactions, 24 debris and the burn on the client; splash took the client's player 100 → 19 on both machines; the late joiner had the same 95 damageables and the same barrels gone, and a later kill reached it through record 17; no "Unhandled type", exceptions or mount warnings.
  - Flatgrass (host only): idle.
- The checkout's menu addon was stale after an engine rebuild at 11:29 (clients hung in the menu); the subagent rebuilt it with `SboxBuild build-addons`, no source changed, old dll backed up in `scratchpad\4c\menu_bin_backup`.

#### Not checked, assumptions

- No offline harness (falloff, truncation, the Collide scale).
- Doom 3 rocket, BFG and melee on barrels not run; a late joiner arriving mid-burn not run; flatgrass idle with a client not re-run.
- The host's player 125 units from a barrel in the multiplayer run wasn't hurt; it had most likely died and respawned away before the explosion (in reach and in sight otherwise). Not proven.
- Debris angular velocity taken as degrees (not read). No debris smoke trail, no burn-mark decal, no view shake.
- Late joiners don't see a one-shot explosion's effects or debris from before they joined.
- A killed moveable's GUI (slot 1) is turned off: read only.

#### Open defects

- Moveables whose model comes from a map `model` key (`moveable_base`, 208 in the campaign, including Vagary's rocks) load without a prop: static triangle-mesh bodies of mass 0 (caverns1 moveable_base_11: mass 0, one mesh shape; a moveable_cartonbox2: mass 51.8, one hull). A dynamic mesh body passes through the player's capsule, so their Collide damage never reaches a player; a hull-bodied carton box thrown the same way does hit (the player pushed 35.7). Fix: load map-model moveables with a hull and a mass under a resource path of their own, since the same model can be static elsewhere. Their mass and inertia aren't the game's either. Needed before Vagary's fight (Phase 5).

#### Decisions (answered by the user, 2026-12-21)

- Engine impact damage on map props stays off, since the game's Collide replaces it. Kept.
- Sandbox "explosion" damage sets barrels off 400 ms later whatever the amount, as a Doom 3 splash does. Kept.
- The checkout's rebuilt menu addon is kept (if clients hang in the menu after an engine rebuild, rebuild the addons).

#### For later packages

- Hull and mass for map-model moveables (above), before Phase 5. d3xp's `monster_damage` on AI (Phase 5), barrel respawn on multiplayer maps, decals.

### Package 4d: the HUD's notices, the `hud.gui` overlay (2026-12-21; committed)

#### In the original

Read from the Steam base gamex86.dll unless marked run; d3xp compared where named. hud.gui: base and d3xp each have their own, with the same window and event names. The subagent's full draft, with every address, is in its scratchpad (`4d\PLAN-4d.md`); the main ones:

- **idObjective** (item_objective): Spawn (0x10049d40) hides it and posts `<camshot>` at 250 ms, which renders the `camShot` entity's view to `<map>/<screenshot>.tga` (0x1004b800). Activate (0x1004ba70), with the local player and `inv_objective` set: HUD state `screenshot`, `objective` 1, `objectivetext`, `objectivetitle`; GiveObjective (0x10081490) appends to the player's list and raises `newObjective`; the first idObjectiveComplete with that title (no case) gets `objEnabled` 1; 2 s later the player's place is taken, then every 100 ms, once they're over 64 units from it, `closeObjective` and the item removes itself (0x1004ab70).
- **idObjectiveComplete**: Spawn (0x1004b0c0) sets `objEnabled` 0 and hides it. Activate (0x1004b0f0) does nothing until enabled; then removes the `remove` inventory item, sets `objective` 2 and the text, CompleteObjective (0x100817a0) drops the first entry with that title and raises `newObjectiveComplete`; the same 64-unit close.
- **idTarget_SetPrimaryObjective** (0x10099b10): the PDA's `missionobjective`, the `text` key or `#str_04253`. Nothing on the HUD.
- **Objectives across maps:** the list is the player's and no persistent key carries it, so a new map starts with none (read).
- **idTarget_Tip** (0x1009a1e0, d3xp the same): with a tip up, activate is posted again for 5.1 s; otherwise ShowTip(`text_title`, `text_tip`) and a 96-unit close from 2 s on. The entity stays.
- **The player's ShowTip** (0x1006dbd0): nothing if a tip is up; `tip`, `tiptitle`, `tipWindowUp`, and with its third argument it hides after 5 s. The player's own tips (no PDA: `text_noPDA`/`text_infoTitle`, 0x1007b6b0) use that.
- **Attack** (FireWeapon, 0x10079299..0x100792ce) closes the tip and the objective notice; with the world's `no_Weapons` only the tip (0x1007a555). Not while a world GUI has focus (0x1007a181).
- **idFuncRadioChatter** (0x10054dd0, d3xp 0x1005e320): the activator if a player, else the local player; `radioChatterUp`; `snd_radiochatter` on the player's channel 11, and `time` becomes length + 150 ms; `<resetradiohud>` after `time` (default 5.0) raises `radioChatterDown` and activates the targets with the player (0x10054ea0).
- **Air** (UpdateAir 0x10073490): `noAir` once as the player goes airless, `Air` as they leave; `player_air` every frame; `updateArmorHealthAir` colours the air text red at 35 or less.
- **Player start** (SelectInitialSpawnPoint 0x100786d0): the first `info_player_start` is posted `activateTargets` for 0 ms with the player (0x1007878b..0x100787a6).
- **GUI shear** (Doom3.exe 0x544980): shear x goes to row 0, column 1 and shear y to row 1, column 0 (0x544b6e..0x544be5); with row vectors (seen in dhewm3) x' = x + shear.y·y, y' = y + shear.x·x. The mount had the axes swapped: hud.gui's `shear 0,-0.33` italics rose instead of leaning.

#### What was built

- `Doom3Hud` (new GameObjectSystem): base or d3xp `guis/hud.gui` for the local player in a ScreenPanel (ZIndex 9000, under the PDA), 640×480 stretched over the whole screen as dhewm3 does at widescreen. Drawn: AirWin, RadioWin, ObjPopBox, ObjPopBoxC, TipPopBox. Run but not drawn: the notices' timeline windows. Every other window is `Skipped` (new `GuiWindow` flag). Hidden while the PDA is open; off once nothing is up and timelines have had 3 s. Built when a Doom 3 map is first in the scene; nothing in the editor, on a dedicated server or without a map. ProfileScopes Update, Tick, Sync.
- Each machine's notices are its own player's: movement (64 / 96 units from 2 s on, every 100 ms) and attack close them; a map tip finding one up comes again 5.1 s later; the player's own tips close after 5 s.
- `Doom3Target`: idObjective, idObjectiveComplete, idTarget_SetPrimaryObjective, idTarget_Tip on the host; objective items start hidden (MapLoader); an objective item is removed 2.1 s after activation (the game's is removed when its one player's notice closes).
- `Doom3Progression`: `AddObjective`, `CompleteObjective`, `SetMissionObjective`; cleared as a map starts; saved in the map part (`objectives`), no longer the session part; MapVersion stays 4. Clients get the mission as a fifth line of the store.
- `Doom3Pda`: fills `missionobjective`; no PDA shows the game's tip instead of a log line.
- `Doom3RadioChatter` (new): the host picks the sample, sets `time`, broadcasts; every machine plays it listen-local at the shader's volume; files preloaded at map start (a first play otherwise started about 1 s late).
- `Doom3Air`: the host sends each player whether they're airless; `noAir`/`Air` and `player_air` follow.
- Start targets: the first `info_player_start` with targets gets an entity of its own object (so a save's `gone` list can't take the spawn point); `StartMap` posts `<startTargets>`, activated with the host's player.
- `GuiPanel`: shear axes swapped to match Doom3.exe. This changes every sheared GUI: base and d3xp hud, mphud, pda (`0,1`), lvlmaps/genericmap, caves/shutters, screens/bluescan4, scan5/5a/5b/5b2.
- Three HostOnly broadcasts with public argument types: `BroadcastObjective`, `BroadcastTip`, `BroadcastRadio`.

#### Checked

- By me: read every changed and new file; offline build 0 errors, 87 warnings; no sbox or dhewm3 process left.
- The subagent's word (checkout editor, packaged mount, hidden desktop):
  - Flatgrass: no HUD object or GUI work, host alone and with a client.
  - mars_city1: objective notice and store entry; item gone at 2.1 s; moved 100 units at 2.5 s, closed then, box gone at 3.1 s; completion removes the entry and shows ObjPopBoxC; two tips together queue and the second shows at 5.1 s; save/load brings objectives and mission back.
  - Level change mars_city1 → mc_underground with an objective held: the list empty, the mission the new start's `#str_06775`.
  - alphalabs1: the start sets the mission; the no-PDA tip goes at 5.0 s; radio window down at file length + 150 ms. erebus1: start sets the mission; radio sound ended 9.62 s, window down 9.73 s; then mission and objective.
  - Start targets: admin's relay fired; cpu inconclusive; erebus2 indistinguishable (no text).
  - Air 30 red text, 80 normal, 100 hidden.
  - Look against dhewm3's hud.gui with the same state: tip, objective, radio and air boxes match after the shear fix. Shear on other GUIs (flat renders vs dhewm3): scan5, bluescan4, caves/shutters and pda.gui's start screen match.
  - Multiplayer (editor host + client + late joiner, 640×360, erebus1): radio, mission and objective on host and client; the late joiner had the list and mission with no notice up; a later tip reached all three; no "Unhandled type" or exceptions.

#### Not checked, assumptions

- No dhewm3 timing traces of the notices: 2 s, 100 ms, 64, 96, 5.1 s, 5 s are read only.
- Attack closing a notice, `no_Weapons`, checkpoints and a save within the 2.1 s window not run.
- Radio channel and volume not traced; whether a gain over 1 is louder in s&box not measured. A radio shader that isn't declared plays nothing (the game makes one from the file name).
- `#str_` text localized at draw time (assumed the game does before setting it).
- Death doesn't reset the overlay.
- Start targets that are items (erebus1's flashlight, bloodstone, PDAs) do nothing in the mount yet.
- bluescan4's bottom text (TextBottom) is missing in the mount; not a sheared window, not checked whether it was before.

#### Open defects

- Objective screenshots show only where the game ships the image (base alphalabs4, mars_city1, mars_city2, delta5; every d3xp map). Other base maps show an empty frame; the game renders those from `camShot`.
- idObjectiveComplete's `remove` (an inventory item) does nothing until 4e.

#### Decisions (answered by the user, 2026-12-21: all four kept)

- In multiplayer each machine's own player closes its notices. Kept.
- Notices up at save time don't come back after a load (the game's do), since the objectives are in the PDA. Kept.
- camShot renders for base maps without a shipped screenshot (a render-target slot each): later, with 4e.
- The shear fix changes every sheared GUI; it matches Doom3.exe and dhewm3. Kept.

#### For later packages

- 4e: audio log window (add it to `Doom3Hud.Drawn`/`Timelines`), pickup notices, the inventory `remove`, camShot renders, items activated by start targets (check erebus1's start with doom3-player-state), `text_PDANeeded`.
- Phase 5/6: location and NPC name windows.

### Review fixes R1: `#str_` spawnArgs, and targets of weapon and ammo pickups (2026-12-21; committed)

**In the original**
- Every spawnArg that starts with `#str_` is replaced by its text as the entity spawns, before its name, targets and GUI parms are read (gamex86.dll 0x1001d580, only call 0x10023bcf in idEntity::Spawn; d3xp 0x10020930, 0x100316d6). dhewm3 agrees: map keys, `sys.setSpawnArg` before `sys.spawn`, and entityDef values are translated; a later `setKey` isn't; an id without a text stays. So info_locations are named by their text.
- Weapons and ammo are idItems. dhewm3: each fires its targets as it's taken, with that player as activator, also a weapon that's carried already and gives ammo. One that gives nothing stays and fires nothing. `triggerFirst`: the first activation arms it, touch or a second one takes it. `no_touch`: only an activation takes it. A hidden one can be taken.
- The player start's targets give weapons: RoE erebus1's Artifact at tic 0.

**What was built**
- `IdTech4Mount.Localize( MapEntity )`, run on every map entity before the map is built and on entities made at run time (their kept and sent keys stay raw); `SpawnArgOf` for keys that come from the entityDef. FindFunction, setKey and the GUIs are unchanged.
- Every weapon and ammo pickup of a map has a `Doom3Entity` and a `Doom3Item`, loose ones too, so relays and scripts find it by name. `Doom3Item` says whether it can be taken and does what follows; `Doom3Weapon` and `Doom3Ammo` ask it. `Doom3MapItem` is gone.
- A weapon that's kept loses both components, on clients too, and fires its targets once it's in the inventory.
- Nothing can be taken while a save's map is being put back.
- **MapVersion is 5**: pickups are ordinary entity records, the `items` list is gone. A version 4 save starts its map from the beginning.

**Changes in play**
- A loose map weapon that's carried already gives only its def's ammo, as bound ones did (soul cube and Artifact weapons: nothing).
- RoE erebus1 gives the flashlight and the Artifact at the start.
- Objectives, info_locations and GUI parms hold their text. GUI parms that name videos or GUIs (`video/video_bfg`) do too.

**Checked** (packaged build, checkout's editor and `sbox.exe`, hidden desktop)
- All maps, with the mount's compiled scripts: base 36 maps, 3301 `#str_` keys, none without a text, 41 name a function; d3xp mount 56 maps (base's included), 4725 and 47. Not functions: comm1 `airlock_door1_gui` gui_parm6 (`airlock_door1_open`, no namespace), and `func_static_52802` gui_parm2 and 3 on mc_underground and phobos1 (`map_mc_underground1::...`). dhewm3 doesn't find those names either.
- Buttons through `Doom3Gui.Send`: alphalabs3 crane (host; client, the crane moved 11.5 units), delta1 reactor, delta3 teleporter 1 (host). comm1 `trigger_relay_323` starts its script.
- alphalabs1: grenades 6 fire the relay and open func_door_172, new or already carried; at 50 grenades they stay and fire nothing. The cabinet's grenades and clip can't be taken before its relay, and are after. Same activations as dhewm3.
- hellhole: 8 cells refused at full ammo, then taken; trigger_count_2 fires light_3263 (dhewm3 the same).
- hell1: touch doesn't take the Soul Cube, trigger_relay_90 gives it. Its target, trigger_relay_42, isn't in the map.
- cpu: the bound rocket launcher fires trigger_once_84.
- Save and load (alphalabs1): the armed clip is armed, the taken grenades are gone, the relay doesn't fire again.
- Host, client, late joiner (alphalabs1, alphalabs3): a client took grenades 6 and weapon_chaingun_1, whose targets fired on the host; dropped and taken again, the chaingun fired nothing. All three had the same entities by number, name and hidden, also after a load with both clients in, where the dropped grenades were there once.
- Prefabs without a map: shotgun twice and shells, as before.
- `dotnet build --no-incremental`: 0 errors, 87 warnings.

**Not checked**
- RoE's deltax GUIs and any GUI pressed in RoE; the videos and GUIs that `#str_` parms name.
- A version 4 save (only the version check was read). The cost of the extra components, in frames or messages.
- cpuboss's hidden BFG and erebus1's grabber.
- A game that cancels the pickup after `OnAdding`: the weapon has left the map by then (as before); its targets wait for whoever takes it.

**Differences left**
- `triggersize` isn't used for weapons and ammo: they're taken within Sandbox's pickup radius (48). RoE's grabber has 64.
- A hidden item can't be taken by touch.

### Review fixes R2: the clean-up after a level change, the skill a map started at, players on their way into a map (2026-12-21; committed)

**In the original**
- The skill a map started at decides what's in it until the next one, damage reads g_skill as it is. dhewm3, recycling1: started at skill 1 (1632 entities), g_skill 3, saved, g_skill 0, loaded: g_skill 3 and 1632 entities; a new start of the map has 1610. The other way round 1610, and 1632 after a new start. A zombie's melee took 11 at skill 0 and 52 right after g_skill 3.

**What was wrong**
- Sandbox's clean-up compares with what was there when the scene had loaded. After a level change it removed the new map (alphalabs4 -> enpro: 2100 objects) and made 608 pieces of the old one again. On a first map it removed what the map makes as it starts: 63 door triggers on alphalabs4.
- A map started at skill 1 and saved at 3 was loaded without 22 of its entities (recycling1).
- The host's next map ran for 5 to 9 s with a slow client's player still at its old place in it.

**What was built**
- `Doom3Cleanup`: once a map has started, on every machine, the clean-up notes the scene anew with its own public `CaptureBaseline`. Left out by flags that are set only during that call: what has an `Ownable`, and the engine's hidden helpers. The map's objects are noted but can't be made again (their children came back alone: lights, GUIs).
- `Doom3SaveState.MapSkill`, saved as the map part's `skill`. MapVersion stays 5: a save without it uses the session's skill, as before.
- `Doom3LevelChange.IsComing( player )`, on the host: everyone during a level change; a client's player until that client has said its map is built and its player placed (`Doom3Entity.ClientArrived`), the host sees it there, and two fixed updates have passed. Triggers, hurt triggers, items, weapons, air, the Nightmare drain, door blocking and GUIs ask it, and `OnDamaging` cancels any damage. A client that never says so counts as arrived after 180 s (`HoldLimit`).
- A client that joined during a level change with the old map in its scene is held and placed like the others.

**The old exit positions** (39 transitions, base and RoE; exit found for 38)
- 37 of the 39 positions are outside the new map, 2 inside (delta4 -> hell1, mars_city1 -> mc_underground), none in a trigger, hurt trigger or item. Players elsewhere in the old map are the problem: in 24 of 38 map pairs new volumes have their centre inside the old map: 295 of 3544 items, 175 of 1941 trigger_once, 17 of 273 hurt triggers (7 transitions).

**Checked** (packaged build, checkout's editor and `sbox.exe`, hidden desktop; client at 300 ms a frame)
- Clean-up with a player's prop: first map, after level changes, after a save load, and with a client: the map stands on both machines (recycling2: 1538 entities, 38 door triggers on the host), the prop goes, nothing comes back. After a checkpoint load the map stands too.
- Clean-up on any map also removes what the map made since it started: fx models, comm1's script-made func_movers. Taken pickups don't come back, moved props aren't moved back.
- Skill: recycling1 1 -> 3 (1623 before and after), admin 3 -> 1 (1603), mars_city2 1 -> 3 (2463). The next map takes the convar. A save with `skill` cut out loads.
- alphalabs4 -> enpro in a 1000-damage trigger: before, dead within 0.3 s; now 100 health until placed and after. recycling1 -> recycling2 in a toxin trigger: before 100 -> 79; now 100. admin -> alphalabs1 among pickups: before 4 weapons and ammo; now none.
- The host is placed at its first update on the new map, as before, and is touchable about 0.1 s later (0.25 s once, on enpro).
- Late joiner during a change, twice (told 2.5 s and 8 s after connecting): placed at the start, unhurt; the first client wasn't held up.
- A client dead during the change and respawned in the new map; a client killed during it (gone from the host's list, the host plays on); respawn mid-map; damage works again after arrival (after Sandbox's 5 s spawn protection); Nightmare's drain starts 5 s after arrival; a save and a checkpoint loaded with a client; solo level changes.
- `dotnet build --no-incremental`: 0 errors, 87 warnings.

**Not checked**
- RoE in the game (offline only). An actual client that stays connected and never arrives: only the host's 180 s limit, with its clock set forward. More than two clients.
- GUI presses, door blocking and the locked sound for a player on the way: read, not run. Nor were crushing movers tried.
- A save made by an R1 build. The "throws and starts over" case of finding 4: seen only as entities missing.
- That nothing runs without Doom 3 content: read only.

**Differences left**
- A player's object without an `Ownable` counts as the scene's own after a level change, so clean-up leaves it.
- Scene objects destroyed before a level change or load can't be restored by clean-up afterwards.
- A save from an R1 build whose skill was raised mid-map still loses entities.

### Review fixes R3: what the host takes from clients (2026-12-21; committed)

Scope decided by the user during the package: do what the other mounts do, don't over-engineer. So: flags, short guards, one lookup. No rate limits, no distance checks beyond those there were, no refusal logs.

**In the engine** (sbox-public, `Rpc*.cs`)
- No flag: anyone may call it. `HostOnly`: the host. `OwnerOnly` on an instance: the owner, or the host if there's none; the host is refused on a client's object, its own local run included. On a static RPC both mean the host. Refusals are silent.

**In the original**
- What a weapon launches is its def's `def_projectile`; its scripts take radius damage from `def_*` keys, spawn only idAnimatedEntity (`env_bfg_overcharge`, `env_grenade_explodeinhand`), and multiply speed or damage by no more than their MAXPOWER (grenade 6, BFG 4). Artifacts launch their own powerup for 10 or 15 s, the passive one all three.

**What was wrong**
- 14 RPCs could be called by any client: the projectile and weapon broadcasts (sounds, flashes, explosions for everyone) and `OwnerRequestSwitch`.
- A client's weapon could launch any projectile, do any damageDef's radius damage, give any powerup for any time, and spawn the item it drops, also from a weapon that's put away.
- A clip was loaded without the host taking the ammo from what's carried.
- Not-a-numbers and nulls reached the scene.
- R2's `ClientArrived` started its wait again with every message: a client that kept saying it was elsewhere stayed on its way, so unhurt.
- With `sv_cheats` on, a client could take and give itself weapons through `HostTraceAction`.

**What was built**
- Flags: `HostOnly` on `Doom3Projectile`'s five broadcasts, `BroadcastHelltime` and `OwnerRequestSwitch`; `OwnerOnly` on the weapon's seven broadcasts and `MeleeStrike`.
- `HostLaunch`, `HostRadiusDamage`, `HostLaunchPowerup`, `MeleeStrike`: the weapon must be out (for a client), numbers finite, names from its own def (`IsLaunchOf`, shared with `HostLaunchDetached`; `NamesDef`) or its script's powerups; powers clamped to MAXPOWER.
- `HostLoadClip` takes what it loads from what's carried; the client no longer sends that part apart.
- `HostSpawn`: idAnimatedEntity only, finite parms.
- `ClientArrived`: the first in a map load counts; a position that isn't finite counts as none.
- `HostTraceAction` is gone; `doom3_weapon_trace` runs on the host only.

**Checked** (packaged build, checkout's editor and `sbox.exe`, hidden desktop; the same scripts on b5e427e1)
- A client firing each weapon until dry gives the same projectiles, clip and reserve before and after: pistol 24, shotgun 16 shots of 13, machinegun 120, chaingun 120, plasmagun 100, rockets 10, grenades 5, BFG 8, soul cube 1, double-barrel 5 shots of 20. RoE's again with `net_fakelag` 200/100 ms and 3 % loss on client and host: the same.
- Also the same: melee damage on a prop (fists 140, flashlight 200, chainsaw 1300), BFG charged and overcharged (its `env_bfg_overcharge` spawns), grenade cooked and gone off in the hand, each artifact and the passive one's three, dying with a grenade in the hand (1 let go). The grabber took and threw a crate in both.
- Dropped and picked up: clip and reserve kept, fires. NPCs with machinegun, shotgun and rocket launcher fire (30, 104 and 4 projectiles in 12 s; before 17, 91 and 4), and the host's own weapons.
- Bad calls from the client, before -> after: another weapon's projectile launched -> not; NaN speed and origin, infinite damage launched -> not; `damage_bfg_overcharge` from a pistol took 699 from the host's player -> 0; invulnerability and helltime from the fists for 1e9 s -> none; loading a rocket launcher left the reserve at 5 -> 2; `HostSpawn` of the BFG's drop item and NaN places made 2 objects -> 0. After only: a launch and radius damage from a weapon put away, melee from 600 units (R2's check), a null name: nothing. `HostOnly` broadcasts called by the client: no error at the host; that nothing played wasn't measured.
- `ClientArrived`: 40 messages for a far place didn't restart the wait, and the player counted as arrived; a NaN place counts as none.
- recycling1 with a client and a late joiner, then a level change to recycling2: 1623 and 1539 entities and the same state hash on all three, the first client arrived.
- `dotnet build --no-incremental`: 0 errors, 87 warnings.

**Not checked**
- Bad calls of the owner's broadcasts, `HostLaunchDetached`'s and `OwnerRequestSwitch`'s new checks by a second client: read against the engine's code only.
- RoE's maps. Weapons used through a level change. More than two clients.
- That nothing runs without Doom 3 content: nothing was added that runs by itself (read only).

**Differences left**
- A grenade let go by a dying client: its flash event no longer reaches the host once the weapon has no owner (1 -> 0 counted). Whether anything was visible before wasn't looked at.
- A weapon trace can no longer be run on a client.

**What a modified client can still do**
- Fire its weapon out's own projectile as often as it likes, up to 64 at once, without ammo, from anywhere and with any starting velocity; likewise its radius damage, powerups (15 s each) and melee within 256 units. Closing it means the host running the shot, as the other mounts do.
- Claim any finite damage through the engine's own `ClaimShot`, as with Sandbox's weapons.
- Ask for the map's state (`RequestSync`) or send GUI clicks and cursor moves as often as it likes; the name and value of a click are passed on as sent.
- Play any sound on, and flash, its own weapon. Flood the log through the refusals that `HostSpawn` and `HostLaunchDetached` already logged.

### Review fixes R4: failures contained, caches cleared at unmount, warnings, dead code, comments (2026-12-21; committed)

**Changed**
- An fx that throws is logged and destroyed; the others go on. A weapon script runtime that throws is logged once and the other mount's runtime goes on (as the map runtimes already did). `Doom3Cleanup.TakeIn` is tried once if it throws, and the level change's update goes on.
- `HostLaunch` refuses a weapon that has no projectile (a null name used to match it).
- `IdTech4Mount.Shutdown` also drops the static caches of its content: shared materials, particle bounds, BFG beam materials, holds, pending animations, hand turns, idle view joints. The mount object survives a remount, so all of them were stale. Dropped, not disposed, like the rest there.
- The HUD's air goes back to 100/not airless on every machine when the last vacuum goes, not only on the host.
- The projectile's fuse is synced from the host. Player-clip bodies are found through `PhysicsWorld.Bodies` instead of the obsolete `Collider.KeyframeBody`.
- Warnings 87 to 79, all CS1573 (missing param docs), left: upstream's Doom mount leaves parameters undocumented too, and its project file doesn't suppress them.
- Removed: `Decls.materialText`, `HostInterval`, `HasSystemNative`/`HasEntityNative`, `FxTicks`/`FxFrames`, `g_flBlendsAlpha`.
- Wrong comments corrected; labels of our own work (packages, phases, reviews, decisions) taken out of comments.

**Verified** (packaged build, sbox-public checkout)
- Faults provoked in a temporary build: one of 11 fx failed, 10 stayed and ran; Doom 3's weapon runtime failing, Resurrection of Evil's shotgun still fired; TakeIn failing, the level change finished. One log line each.
- Host's grenade 2.370 s before and after; a client's 2.34 to 2.38 s (3 throws), gone at the same moment on both machines. Casings come to rest as before.
- A surface.shader view without moving objects is pixel-identical before and after.
- Host and two clients through level changes; a joiner still loading during a change ended on the new map. recycling1 had the same entities on all three.
- Engine remount (`RefreshInternal`) with a map open: caches empty afterwards, weapons and the next map work, nothing in the log.
- Client leaving by `Game.Close`: air back to 100.

**Not verified**
- `Fuse` across a host migration. The projectile's body, velocity and damage power still aren't synced, so migration isn't covered as a whole.
- Clearing of the BFG, hand turn and idle joint caches: empty in the test.

**Left**
- A record that throws still drops the rest of its reliable message (`Doom3EntitySync`): records aren't length-prefixed, so reading can't go on without a format change.
- `Doom3Vitals.Drain` catches up in a burst after healing, unlike the game (next drain = now + 5 s); only its comment was corrected.
- While a mount is unmounted under an open map (not during a normal remount), weapons and map scripts log null references.

### Visible defects V1: what scripts bind moves everywhere (review findings 6, 7, 8) (2026-12-21; committed)

**Changed**
- One path for script binds: `Doom3Entity.Bind` and `Unbind`/`LetGo`, used by `bind`, `bindPosition`, `bindToJoint`, `unbind` and by a save's restore (its own copy of Unbind is gone).
- Lights: a light gets a `Doom3LightRecord` that follows it just before it is first moved (`Doom3Light.Follow`: bind, setOrigin, setWorldOrigin, setAngles, restorePosition, a save's restore, a client told to move it). `Doom3LightCull` takes the light's place on its object from that record. Fog and blend lights needed nothing: they are drawn from where they are each frame.
- Rotaters: one that a script binds is sent from then on, its master and place only. Every machine still turns its own.
- Rigid bodies stand still while bound, by a script or by the map's `bind` key.
- A network prop that is bound (barrels the alphalabs3 crane picks up): the host takes it back from a client that owned it, stops the engine's transform sync and sends its place in its master (record 1). Clients can't reparent it, so they place it in its master each frame with its rigidbody off. Letting go undoes all of it.

**The original** (dhewm3 traces)
- alphalabs3: the held barrel is at rest with no contacts and keeps its place in the crane. It swings only because the crane does. Damage while held explodes it; it stays bound, hidden. Let go, it falls at once.
- delta2b: a moveable bound by its map key doesn't move for an explosion's impulse. admin's bound barrel stays at rest.
- hell1: rocks 13 to 20 go up 5000 with the mover and keep turning.

**Affected maps**
- Base, 12 lights: alphalabs3, commoutside, enpro (6), mc_underground, recycling2 (3). enpro's `rod_redlight1` already had a record because of its image matrix.
- RoE: erebus6's `heartlight` only. erebus1, 3, 4 and 6 bind other things too, which the normal sync already moved. No shipped map script moves a light by setOrigin or the like.
- Rotaters: hell1 only.

**Verified** (packaged build, sbox-public checkout, host and up to 2 clients)
- All three reproduced first: enpro's tunnel lights had no following record, hell1's rocks stayed at their old height on the client, and a held barrel was at (8, 8, -312) on a client.
- enpro: the tunnel light follows on host and a client that joined while it turned; the lit crate matches a dhewm3 shot at the same angle. recycling2: both warning lights match dhewm3 shots at two angles; the lift light is at the lift.
- hell1: rocks end at z 3464, 3688, 4984, 6888 on host, client and late joiner, as in dhewm3, turning.
- Crane by its buttons (alphalabs3): barrel carried and dropped at the same place on host and both clients. Fall 111 to 251 below in 34 frames; dhewm3 111 to 260 in 32. Joiners while held at rest, while moving, and after release. A client-owned barrel. Two players pressing transfer at once: the crane finished.
- Save and load mid-carry (barrel) and mid-move (hell1): bound and following on host and clients.
- Damage while held: hidden, still bound, on host and client. delta2b's bound box doesn't move for an impulse.
- Cost: enpro has 18 following records without script-bound lights and 23 with them, of 567 lights. hell1's unbound rotater stays out of the sync; bound ones aren't being played back on the client once bound.

**Not verified**
- The last two edits (ownership taken back at bind; held props also placed when nothing else is played back) came after most runs. On the final build only the crane was run again: pick-up, a joiner with it held at rest, transfer, on three machines.
- commoutside and mc_underground weren't run. A client's picture wasn't compared, only its positions and records.
- A rotater bound to a master that is itself turned (none shipped): its angles are taken as in the new master. A bobber or pendulum bound by a script (none shipped) still isn't sent.
- The crane doesn't swing in the mount, so neither does the barrel, and a released barrel has no sideways speed (17.7 units a second in the trace).
- Host migration while something is held.

### Visible defects V2: Nightmare drain, berserk speed, flashlight for joiners, NPCs with Doom 3 weapons, grenades on props (review findings 12 to 16) (2026-12-21; committed)

**Changed**
- Nightmare's drain (`Doom3Vitals.Drain`): the next take is 5 s from now. At 25 or less nothing happens and the due time stands still, as in base's gamex86.dll (0x100709af, 0x100709d3), so a heal is followed by one take at once.
- Berserk's speed (`Doom3Powers`): the walk and run speeds are raised only during a fixed update and put back at its end. A save, level change or death can't keep them.
- Flashlight: `FlashlightOn` and `FlashlightIntensity` are synced from the owner. `BroadcastFlashlight` is gone.
- NPCs:
  - They reload with the engine's reload, for as long as the view model's `reload` animation (the shotgun two shells at a time). Players still reload by script.
  - Their shots and strikes start at their eyes (`GetMuzzleTransform`, as Counter-Strike's knife and Quake's grunt do). Before, they started at the feet, and on flat ground most hit nothing.
  - Fists and chainsaw hurt players. The NPC comes near for a range of 48 and strikes within 125 (`UpdateNpcRange`): the engine stops it by its target's bounds, which include a held gun, but checks the range between origins.
- Actors: one rule (`Doom3Projectile.HitsActor`: a Sandbox NPC or player) for what a grenade goes off on, berserk's x2 on projectiles and x30 on melee. Props, moveables and barrels aren't actors.
- Berserk melee on what isn't an actor is x1.7. What took a projectile's direct hit is left out of its splash, barrels included.

**The original** (dhewm3 traces)
- Grenade: bounces off a carton and an exploding barrel without hurting them; goes off on a zombie (150).
- RoE, berserk fists (20): 34 on a carton and on a barrel, 1020 on a zombie. Berserk pistol: 47 on a zombie (x2), 23 on a barrel (x1).
- A rocket on a barrel: 170 direct, no splash damage to that barrel. A BFG ball on a barrel: 200, and it splashes.
- Nightmare: 40, 35 (5.0 s), 30 (10.0), 25 (15.0); healed to 100 at 22.0 s: 95 at once, 90 at 27.0.

**Verified** (packaged build, sbox-public checkout, one host and up to 2 clients; before and after)
- Drain from 32, healed to 60 at 22 s. Before: 55 and 50 at once. After: 55 at once, then 50, 45, 40, 35 every 5 s.
- Berserk, save, load. Before: 467.5/807.5 stayed after the power was gone. After: properties always 275/475; moving at 468/807 while it's on, also after the load, and 275/475 once it's over. The same after a level change (alphalabs1 to alphalabs2), death and respawn, and losing the weapon.
- Flashlight: before, a joiner had both off. After, joiners have the host's and a client's on, the client's at intensity 0.5, and see each go off.
- NPC machinegun on a client: 189 shots, 3 reloads (before: 60 shots, none). Shotgun: 23 shots, 2 reloads. RoE's double-barrel: 12 shots, 6 reloads. Fists and chainsaw hurt the host's and a client's player, who held a machinegun or (chainsaw, client) the flashlight.
- A client's own shotgun and machinegun reload by script as before; fists 20 on an NPC and a barrel.
- Grenades by host and client: bounce off a crate or chair, a barrel and (host) a carton; go off on an NPC (150).
- Berserk fists by host and client: 600 on an NPC, 34 on a crate and a barrel. A client's berserk machinegun: 18 on an NPC.
- Rocket on a barrel with 500 health: 330 and it doesn't go off. BFG on one with 900: 700.

**Not verified**
- NPC reloads show no reload animation or sound.
- Host migration with berserk on; two boosts at once (both only read: nothing persistent is left to boost twice).
- The flashlight was run on the package's first build; later edits touched only NPC and melee code.
- An NPC with other weapons (pistol, chaingun, plasma gun, rocket launcher).
- Berserk that a base weapon was made to give isn't kept by a save: only a held RoE artifact brings powers back. Unchanged.

### Visible defects V3: light stages, noShadows models, decls in def files, unclosed decls, particle boxes (review findings 9, 11, 17, 18, 22) (2026-12-22; committed)

**Changed**
- Light stages (`Doom3Light.StagesOn`): a light lights with the stages whose `if` is on, at most two at once, worked out again whenever the light is drawn again. A second stage goes in three more texels of the light's record (8 to 11). The shader reads them only when the record's spare value says so and adds that stage as an interaction of its own, clamped by itself. Fx, projectile, flashlight and muzzle flash lights keep the first stage: none of their materials has two.
- Shadows (`MapBuilder.ShadowsOf`): one rule, by the materials a renderer is really drawn with and the `noshadows` key. Used for areas, brush and model entities, what's drawn last, `setModel`, broken lights and weapon prefabs. The batches keep their split by material.
- Decls: one table of folder, extension and default type in the game's order. Every file may declare every type; the first definition of a name wins. A decl still open at the end of its file is kept.
- Particle boxes (`ParticleSim.Bounds`): each sampled particle with its own reach, quad corners and trail included. World gravity is added in the world (`ParticleSim.Fall`), so a turned emitter's box goes the right way.

**The original**
- dhewm3 light dumps: both stages of lights/twopass, rotate and fanlightgrate are enabled; with parm 7 at 1, squarelight_breakable's first is off and its second on. A light that breaks stops its sound, and a sound-driven stage goes black.
- Shadows are decided per surface. `noshadows` is read for the model (gamex86.dll 0x10020bbc) and the light (0x1004dcbb).
- Doom3.exe 0x435180 reads any type in any folder, first definition wins, and ignores a missing last brace. dhewm3 lists the four asteroid fx, berneche_audio_1, erebus5_gibson_email_3 and fx/hellportal1.
- **The original's particle boxes are too small as well** (0x43ba20-0x43bc74: no trail, no quad corners, gravity as if the emitter weren't turned). dhewm3 doesn't draw e6_dustfall (erebus6) or commo2_falldust (commoutside) from views where 43 to 67% of their particles would be on screen, and draws them once the old box is in view. The mount now draws them there.

**Verified**
- Decls old against new, both games: nothing lost or changed. Added: base 1 audio, 1 particle, 19 sounds; RoE 1 audio, 1 email, 5 fx, 1 particle, 19 sounds. Parse time, three alternated runs: base 228-263 before, 220-258 ms after; RoE 269-311 and 262-280.
- Boxes against 4000 simulated particles a stage: too small base 853 of 1338 before, 2 of 1339 after; RoE 1209 of 1840 and 6 of 1841. Mean edge 498 to 563 and 491 to 565 units.
- Renderers that cast though no material does, or despite the key: alphalabs2 201 and 8, admin 129 and 16, hell 66 and 0; after, 0 in all three and in erebus2.
- Pictures at dhewm3's cameras, mean difference before and after: light_4704 3.2 to 2.3; light_2899 8.0 to 2.9-5.7 (it flickers; black before); cage light_4632 1.46 to 1.41 (its cage no longer shades the wall). light_555 mixed: closer in two views, further in one.
- Host, client and late joiner: a broken light's stage and model, RoE's asteroids.
- Frame time, alternated: alphalabs1 CPU 5.5 and 10.5 ms with, 7.1 and 10.8 without; hell 3.5 and 3.6 with, 3.7 and 3.8 without, GPU 1.4 against 1.3. The PC was in use.

**Not verified**
- Found, not fixed: a cage light's glass is white where dhewm3 tints it with the light's colour (light_4632, light_3771), before and after.
- lights/tw_scan_1 (13 RoE multiplayer lights): the second stage is in the record, but no picture shows the light. That fix came after the multiplayer and frame time runs.
- Saves with a two-stage or broken light; `setModel`'s shadows in play; the sounds the def files add.
- Mixed models: the engine takes a model whole, so one with a casting material casts with all of them.

### Package V4: screen fades, generators, timeline commands, opening animations, Doppler, shared ammo, a game that is switched off (2026-12-22; committed)

**Changed**
- `sys.fadeOut` and `sys.fadeIn` (`Doom3Hud.Fade`): one host RPC, drawn by each player on a screen panel of its own over the view, HUD and PDA. `Doom3PowerScreen` only covers the view. A player who joins or loads after a fade out sees the view until the fade in, which starts from black.
- RoE's `setAnimation` (`Doom3Entity.SetAnimation`): plays once and stays at the end. The name is the entity's `anim` key, so clients, late joiners and saves get it from the key sync. `MapLoader` poses an idAnimated whose `anim` is a single frame (11 power cell generators, one hellhole brick).
- GUI events (`GuiInstance.Run`): one entry runs the GUI up to now, runs the event and gives every command. The host sends an empty one each frame while a player has the GUI focused (`Doom3Gui.RunFocused`), in its own view or not. Activate and Trigger set the time. The HUD ticks before a named event.
- Doppler is off for sound shaders, emitters, pickup and air sounds, GUI videos.
- `SharedAmmo` looks Doom 3's ammo up by path, which makes the engine read Doom 3 first.
- `FindSound`, `FindSoundShader`, `FindSoundFile`, `FindProjectile`, `Doom3Holds.For` and `Doom3Particles.Build` give nothing when the game isn't mounted.
- `Doom3ShaderParms` waits for its entity's mount and draws on the refresh that brings it.

**The original**
- Fades are linear in colour and alpha from what's on the screen; with nothing there, from black at 1 minus the target. They cover the HUD and PDA. Monorail: black 50 ms after the crash, fade in 4.900 s after the fade out, 8 s long.
- A timeline's commands run when they're due only while a player has the GUI focused. Otherwise they're lost, not kept (dhewm3 and Doom3.exe).
- `setAnimation` only names the animation; the entity's next trigger plays it. Every script triggers it in the same frame, so the mount plays it at once.
- Doom3.exe never gives OpenAL a velocity.

**Verified** (packaged build)
- monorail `thud_crash`: fade in 4.87 s after the fade out (4.921 in an earlier run), 8.0 s long, linear. Host and client alike. A late joiner saw the view, then the fade in from black. Full fade leaves at most 1 of 255 over HUD and PDA.
- Half fade against the wanted 0.5: 0.45 to 0.53 for levels 30 to 110, 0.30 and 0.36 for 8 to 30, 0.55 to 0.57 above.
- erebus1's generators: spawn poses, closing and opening on host and client, the end pose for a late joiner and after a save's load.
- powerout panels on alphalabs1: the beep at 1.5 to 1.6 s and the disconnect at 4.7 to 4.8 s; before, neither ran. Nothing after unfocus. With a client at the panel and the host not drawing it, each sound started once on both.
- Objective notice opens over 0.2 s on host and client (one step before). The PDA's opening runs from its first frame, twice.
- Doppler: flying past an emitter at 750 units/s, 1.184 s of sound in 1.189 s; 1.249 in 1.185 before.
- RoE's double shotgun made first, both games unread: Doom 3's shells (its own before).
- A client with both games off, host firing 8 weapons of each: no exceptions (68 log lines with one before, Doom 3's weapons only).
- Save and load on monorail, erebus1 and alphalabs1; level changes alphalabs1 to delta2b, erebus1 to erebus2 (with a client), alphalabs1 to alphalabs2 and to mars_city1: no exceptions but the test clients' closed connections.
- Build: 0 errors, 79 warnings.

**Not verified**
- The `Doom3ShaderParms` exception itself: not seen again. The cause is read from the code; a component started without a mount no longer throws and gets its parms on a refresh.
- Most runs used earlier builds of this package. After them came one null check in particles and the GUI video line, and after the Doppler, ammo, objective and first panel runs also the fade's alpha curve. Checked on the final build: alphalabs1, a save and load, one level change. No in-map video has sound, so that line wasn't heard.
- The PDA skip before the fix, fades by their real triggers, the other generators, the generators' own panels, frame time.

**Found, not fixed**
- `trigger_fade` (about 44 in base maps, 38 in RoE's) isn't drawn. The fade can carry it, but most belong to cutscenes the mount doesn't have.
- The rest of idAnimated (189 entities).
- `setGui` on a focused GUI leaves the new one inactive.

### Particles are culled by the game's own box (2026-12-22; committed)

A particle model is hidden where the original hides it, including where that is wrong (`e6_dustfall` in erebus6, `commo2_falldust` in commoutside).

- **The original** (Doom3.exe 0x43b860): a stage's box holds one particle's place every 16 ms of its life, plus the largest size, 8 and `boundsExpansion`. The loop of 1000 particles starts the random sequence from 0 each time, so all passes are equal. Gravity is along the emitter's own axis, also for world gravity. An aimed stage's strip isn't in it. The union of the stages' boxes decides the areas and whether the entity is worked on; then each stage is culled by its own box (0x4c919f). Smoke is never culled (boxes of 99999, gamex86.dll 0x10095c41).
- **The mount**: `ParticleSim.Bounds` is that box, from the same random sequence. `Doom3Particles` tests the system's box against view and areas, then each stage's box turned with the emitter. The scene objects' boxes use `ParticleSim.Reach`, which holds every particle, so the engine hides nothing of a stage or smoke that is in view.
- **Checked**: dhewm3 agrees with the calculated system box in 128 of 130 views on either side of cull edges (6 effects); the other 2 look away from the effect. The packaged mount drew the expected stages in 129 of 130; in the last one the box reaches 0.9 units in front of the eye, nearer than the near plane. `Reach` held all simulated particles of 3180 stages.
- **Different from the game**: areas are tested as seen or not, without the game's clipping to each portal; nothing is drawn beyond 8192 units.

### Package 4e: PDA contents, carried items, pickup notices, objective pictures (2026-12-22; committed)

#### In the original

Read from base gamex86.dll unless marked as run (dhewm3).

- **Items**: GiveToPlayer 0x1004a6e0, Pickup 0x1004a740, GiveItem 0x10080cb0, idInventory::Give 0x1007efe0, pickup names
  0x1007ef30. Run: a weapon with ammo shows the ammo's name ("Shells", "Bullets"); a backpack lists both.
- **Carried items**: GiveInventoryItem 0x10080f50, Find 0x10070b90, Remove 0x10083200, RequirementMet 0x10038850, used by
  idDoor::Use 0x100625b0 and triggers (activate 0x1009dc30, touch 0x1009dd60). idItemRemover 0x1004b060.
  d3xp script: giveInventoryItem 0x1008a110, removeInventoryItem 0x10091ac0. Run: a keycard is kept over a level change.
- **PDAs**: idPDAItem 0x1004ad70, GivePDA 0x10082410. The first PDA opens by itself, with a tip, unless it's given in the
  first 10 frames (0x1008304e). Run: erebus1's start gives the PDA without opening it.
- **Video disks** 0x1004ac80 / 0x10081870; **emails** 0x10081fc0, target 0x100981c0; **security** target 0x1009a340 → 0x10079600.
  Run: the clearance goes back to "General Access" on the next map; the PDAs stay.
- **HUD** 0x10083420, TogglePDA 0x1007b690, `playpdaaudio` 0x1007cc76. Run: the HUD stands still under the PDA and its
  notice goes on when the PDA closes. Run: with attack held as the PDA closes, the gun fires on that same tic.
- **Audio log sign**: its end is posted as the log starts, for its length and 150 ms (0x1007ccea); only `stoppdaaudio`
  (0x1006dc80) takes it away sooner. A video that takes the channel over leaves it up, and one without a sound leaves the log playing
  (0x1007cc49).
- **Never the PDA by itself**: `weapon12_best` is 0, so NextBestWeapon (0x10070d40) doesn't choose it.
- **Objective pictures** (0x1004b800, 250 ms after spawn): from the `camShot` entity's camera target, which is the camera
  itself. A camera with a `target` looks at it (0x10022d40). 640x480, fov 90, into 256x256.
  - Run in dhewm3: admin, alphalabs2, enpro, recycling1 and mc_underground write these files.
  - 36 of 63 objectives have no shipped image, all in the base game. delta2b's camera isn't in its map, so no picture.
  - dhewm3 widens the view with its window (16:9 here). The mount uses the game's default, 4:3.

#### Built

- `Doom3Progression`: carried items, security names and clearance in the session part, host-owned. A player's PDA weapon
  comes with the store's first PDA, also for players who join or respawn later.
- `Doom3Item`, `Doom3Spawner`, `Doom3Target`, `Doom3Trigger`, `Doom3Door`, `Doom3PlayerScript`, `MapLoader`: PDAs, disks,
  carried items, `requires`/`removeItem`, removers, email and security targets, script functions, items as start targets.
- `Doom3Pda`: other people's PDAs, emails, audio logs, videos, items. `Doom3Hud`: the notices, pickup names, audio log sign.
  While it's open, the slot, last-weapon and drop buttons do nothing either. Attack and use held as it closes count only when
  pressed again; the original fires.
- `Doom3Gui`, `Doom3GuiFocus`, `GuiInstance`: `inv_*`, clearance, power cells, `gui::*name`. A focus sends only what changed.
- `Doom3Weapon`: the PDA has the lowest value, so Sandbox doesn't take it out when a gun is empty or dropped.
- `Doom3ObjectiveShot` (new): one disabled object per missing picture, placed by the map loader. The first GUI that shows
  the picture turns it on for three frames. The camera is on an object outside the map and destroyed 0.5 s after it's
  turned off: destroyed at once, it threw on the render thread, which may still be drawing it.

#### Verified

- Packaged, solo: mars_city1, mc_underground, admin, alphalabs1, mars_city2, cpu, caverns1, erebus1, flatgrass. PDAs, emails, audio log,
  disk, security, key door, remover, requires, power cell; level change; save and load, and a save without the new fields.
- Host + client + late joiner (mars_city2): notices, one taker, shared key, late joiner's store without replayed notices,
  PDA weapon after a respawn.
- Pictures: admin, recycling1 and both of mc_underground against dhewm3's files: same place, direction and light. In HUD
  and PDA. Host, client and late joiner each take their own, the late joiner only when its PDA opens. Released on level change,
  taken again after a load, not in the save. 400 taken on host and client and 5 map unloads with a picture under way:
  no exception.
- Injected buttons, machine gun, PDA opened by itself and from the hand: nothing in hand reacts, no shot on a close with
  attack held, a new press fires. `use` held in front of a GUI doesn't reach it (opened by itself).
- Video by clicks: picture moves, sound starts and stops. Log then video: sign stays for the log's length.
- Focus with 2 items and 5 security names, nothing changed: 0 state messages (14 before).
- Door `requires`/`removeItem` and idObjectiveComplete's `remove`, set by hand on mars_city2: no shipped map or def has a door
  with `requires` or an objective with `remove` (56 maps).
- Flatgrass: nothing made, store version 0. The spawn-menu PDA works.

#### Not checked, assumptions

- No real mouse or keyboard: buttons were injected into the engine's input, clicks went through the GUI's functions.
- idMoveablePDAItem, the delta maps.
- Pictures of the other maps, and their GPU time and load cost.
- The multiplayer and most solo runs of the item part were made before the objective pictures were added.

#### Open defects

- A picture shows the map when it's first needed, not 250 ms after the start: mc_underground's door stood open in some.
- Pictures lack what the mount only draws near the player's own view: recycling1's kiosk screen is black and its steam is
  missing.
- Store isn't cleared when a campaign is started again in the same session.
- highScore email (0x10024f4f), dropToFloor and syncLock aren't done. Bloodstone powers go to `$player1` only.
- An old save without a clearance shows the PDA's own until the next map.
- The HUD's PDA and video icons slightly overlap Sandbox's health label.

#### Multiplayer

- Carried items are the session's, like the PDAs: anyone's keycard opens a door for everyone.
- Notices for what goes into the shared store show on every machine; names of a player's own pickups only on theirs.
- Every player gets the PDA weapon with the first PDA; only the taker's screen opens by itself.
- These follow from the user's shared-progression decision (2026-12-11). They were chosen by the main session and reported to the user, who hasn't answered on them.

#### Review

- By the main session: read the whole diff of both rounds; built (0 errors, 79 warnings); looked at the four pictures against dhewm3's and at two PDA pages; no process left. Everything under Verified is the subagent's word.
- Sent back and fixed: held attack fired the gun as the screen closed, the audio log sign during a video, state messages on every GUI focus.

#### Decisions for the user (open)

- Sandbox's own pickup feed shows ammo and weapons beside the Doom 3 names: hide one, or keep both.
- Pictures when first needed (built; no load cost) or at map start as the game does (up to three per map).

### Multiplayer rules for single-player content (decided with the user, 2026-12-20)

The campaigns were made for one player. These rules say what the mount does with several players, wherever the game's content assumes one. Scope: base Doom 3 and Resurrection of Evil only, no mods, so each question is settled by what their content needs. The user said they may still change their mind on any of this.

**Player numbering.** The host is `player1`. Other players get `player2`, `player3`... in the order scripts first reach them, and keep the number for the session (4a's `Doom3PlayerScript`). The game numbers by client slot instead. No base or RoE script or map names a player other than `$player1` (34 files name it), so this was kept.

**What `$player1` means.** Base and RoE scripts call these events on it (26 script files): removeInventoryItem/giveInventoryItem 14 each, setPowerupTime 12, hasEnemies 12, weaponAvailable 11, getOrigin 10, enableWeapon/disableWeapon 10 each, startSoundShader 9, toggleBloom/setBloomParms 5 each, selectWeapon/isPowerupActive/getWeaponEntity/getPreviousWeapon/getCurrentWeapon 4 each, getIdealWeapon/closestEnemyToPoint 3 each, touches/getMins/getMaxs/getLinearVelocity 2 each, stopHelltime/getButtons 1 each. Maps also have 41 `"focus" "player1"` keys (mars_city1/2, mc_underground, alphalabs4, delta2a, delta4, monorail, erebus6).
- **In a weapon's script, the weapon's owner.** RoE's bloodstone weapon scripts store `$player1.getPreviousWeapon()` and later `selectWeapon` it, and check `weaponAvailable` and `isPowerupActive(HELLTIME)`. They run once for each player holding the weapon, so `$player1` must be that player.
- **In map scripts, actions go to every player, each with their own state:** disableWeapon/enableWeapon; `selectWeapon( "name" )` for each player who has that weapon (erebus1 pistol, erebus2 passive bloodstone); item gives and removals; powerups (setPowerupTime is the envirosuit in erebus5 and phobos2-4); bloom; sounds; stopHelltime.
- **In map scripts, questions answer for the host:** getOrigin, getButtons, weapon queries, hasEnemies and closestEnemyToPoint (so the alphalabs2 scientist and the sentry bot follow and guard the host, as the user wanted), touches, and the `focus` keys.
- **Overrides:** where following the game makes multiplayer play wrong, a named exception says what `$player1` means there and why. All of them live in one list in the code and are listed here. Decided so far:
  - The bosses' `$player1.getOrigin()` (maledict and the hunters' helltime and invulnerability scripts) aims at the nearest living player. Build it in Phase 5 with monster targeting.
- Most of these events don't exist yet (4a lists them as open). Each package that adds one follows this rule.

**Players left behind** (late joiners and respawns at the map's start, one-way doors, one-time triggers, elevators that can't be called back, one-way teleporters). **Deferred:** when the campaign is more playable, the user will run a 2-3 player playtest and note where players are left behind. The catch-up design comes from that list. Don't start it before then. Ideas so far:
- **Teleporters:** after a timeout with an on-screen countdown, everyone is moved through (the user's choice).
- **Elevators and one-time progress:** find every place where those behind can't follow or call it back, and move them to the player who went ahead. This is likely the same teleport system, maybe with catch-up points authored per map.
- **How the playtest marks places (the user's plan):** the user hosts the playtest from the editor, steps out of the player camera where someone is left behind, and adds a markup volume there. To build before the playtest:
  - Changes made to the scene during play are thrown away when play stops, and the map scene is built from the game's files. So each volume must be written at once to a separate file per map (in the project, not in the game's data). The map builder reads it back.
  - An editor command could add a volume at the camera or at the player.
  - For simple cases, a volume can be the fix straight away (the user's idea): a catch-up trigger placed on the spot that, once a player enters it, brings every other player to it. It works for the rest of the playtest as soon as it's placed. Points to settle when it's built:
    - Whether it waits for the countdown chosen for teleporters.
    - That it fires once.
    - Arrival spots that don't overlap.
    - That it pulls back players who are already further ahead. Placing it at a choke point avoids that.
  - Harder cases get a plain mark to look at after the playtest.
- **Harder cases and the tools they need (discussed 2026-12-20, nothing decided beyond the storage below):**
  - **One-way by an event, not by area:** a door that a script locks after a fight or objective. Needs catch-ups tied to an entity event or script function, picked in the editor, with hooks in the VM and the entity events.
  - **Rides that go once** (one-way lifts, monorail's train): arrival points attached to the mover, or a hold until everyone is aboard or a countdown ends.
  - **Places the group must share** (airlocks cycling with the inner door shut, rooms sealed for a fight, level ends): a gather gate that delays the map's door, trigger or script until every player is inside or the countdown ends.
  - **Scripted moments that assume the player's position** (spawns behind the player, ambushes, scripts that teleport the player): script patches (below).
  - **Safe arrival:** several spots per entry, checked when used (the player fits, there's air through `Doom3Areas.Flood`, no other player there). The editor previews where each player would land.
  - **Respawn by progress:** entries that are also respawn points, in map order; players respawn at the furthest one the group has reached.
  - **Shared tooling:**
    - an editor list window and gizmos;
    - a host overlay and log showing entries and when they fire;
    - an offline pass over the map logic listing likely problem places before the playtest (doors scripts lock, one-time triggers that close doors, teleporters, elevators);
    - the scripted test client walking a second player to check an entry.
- **Storage: data the tools write, not hand-written C# (the user's requirement).** Two kinds:
  - **Map overrides, one per map:** marks, catch-up volumes, gather gates, event catch-ups, arrival and respawn points, small key changes on map entities. Entities are referred to by `.map` name or number.
  - **Script patches, one per patched game script or topic:** what `$player1` means in a function (owner, host, every player, nearest living player), something to run before or after a function (such as a gather), or a replacement body in Doom 3 script, compiled by the mount's VM.
  - **Trial (2026-12-20, throwaway type, removed):** a mount's own `GameResource` type works fully in the mount's own project: offered by the editor, edited in the inspector, saved, and loaded in play. In a game using the packaged mount it doesn't load or edit:
    - Shipped mount `Assets` are only in the menu scope and the native search path (`engine/Sandbox.Engine/Game/Mount/Directory.cs:178-185`).
    - The game's file system holds only core and the built-in addons (`engine/Sandbox.GameInstance/GameInstanceDll.cs:67-79`).
    - Mount types aren't added to the editor's type library (`Directory.cs:786`).
    - `build-mount` copies only `*_c` (`engine/Tools/SboxBuild/Steps/BuildMount.cs:13`) and didn't compile the mount's type.
  - **Engine changes are off the table (the user, 2026-12-20), so no assets either (the user, 2026-12-20).** Editor tooling in the IdTech4 project writes generated code directly. The generated code is the only source:
    - One data-only `.g.cs` per map for its overrides, and per script or topic for patches, compiled into the mount, so every game using the packaged mount has it. It holds entries as plain data, no logic. Its format is stable and readable (entries in a fixed order, one per line or block), so diffs review well and the tool can read it back.
    - The tool edits what the mount has compiled in: it reads the current entries, changes them, and writes the file again.
    - Nothing writes a `.cs` during play: that recompiles and hotloads the mount mid-playtest. Entries placed during a playtest act at once from memory (a catch-up trigger works for the rest of the session). They're kept in a scratch file so a crash loses nothing, and written to the `.g.cs` when play stops.
- **Fallback with no per-map work (my idea, not decided):** 4b's area flood (`Doom3Areas.Flood`, through open portals) could notice a player shut out from the others for a while and offer to move them.
- **Screen and story effects that go to every player** (fades, tips, emails and security PDAs, hell's weapon removal, `pm_stamina` 0) can hurt or confuse a player who is far away. Stamina 0 for a player still far behind is very painful. Some of these may need the catch-up teleport first.

**Cinematics** (84 `func_cameraview`, plus `idCameraAnim`; not built yet). Any player can skip, but only with a deliberate input, such as a double key press. Who watches and how players are held during it: decide when cinematics are built.

**Helltime's slowdown** (RoE) stays on hold while the user asks other players and devs how it should work in multiplayer (Phase 2's note).

**Candidates still open:**
- RoE's bloodstone walls (`d3xp_bloodstone.script` checks `$player1` touches them with the passive bloodstone): host only under the rule above, unless they're made an override for any player.
- The game's own code (gamex86.dll) may act on "the local player" in places not checked yet. Each package checks its own entities.

### Colours that scripts change (2026-12-22)

- **Fault (user):** materials whose colour a script fades didn't change (mc_underground's `underarm_tube`, the airlock lights' lamps). The script and the parms were right. `LiveMaterial` set them with `Material.Set( "Doom3Parms0" )`, but the engine reads a shader's `Attribute` variables only from what's drawn, never from the material. Since which engine version isn't known.
- **Fix, without a shader change:** a live material's own parms and time offset are constant instructions in its texture of numbers (`StageProgram.OwnParms`, `PutParms`), which is written again only when one changes. Materials that several renderers share (`LiveMaterial.Shared`) still read the renderer's attributes.
- **Not done with renderer attributes:** a renderer can hold a bound material too, whose program already has the time offset, and particles and beams draw through scene objects of their own.
- **A first fix with new variables in `surface.shader` was dropped:** the GPU hung seconds after its first map appeared. It's the main suspect, not proven.
- **Checked** in the packaged game with the shader unchanged: the tube through its fade (host and client) and the airlock lamp at three colours match dhewm3's images in colour. Not looked at: weapons, beams and particles that read parms, and fades on RoE's maps.

### Directly opened maps (2026-12-22)

- **Fault (user):** Sandbox saves of a map opened from the menu or with `map` held nothing of Doom 3. Saves, checkpoints and level changes need a `MapInstance`, which such a map didn't have.
- **`maps/<name>.scene` is now a small scene** (`MapSceneLoader`) with a `MapInstance` that loads the map's own scene, `maps/<name>.scene/world.scene`, as GoldSrc does. Loaded by another scene's `MapInstance` (older scenes, saves and checkpoints), its `Doom3MapSource` makes the map's objects under that one.
- **Saves from another Doom 3 map:** Sandbox only finds scenes that are loaded, so a starting map loads its game's outer scenes (`LoadMapScenes`, 25 ms and 27 MB once for RoE's 36). With no Doom 3 map opened since s&box started, Sandbox can't find the save's scene: open one first.
- **Players who aren't in a save:** Sandbox spawns them before the `MapInstance` has the map, so at the world's origin. `Doom3LevelChange` notes them as the worldspawn starts and puts them at the map's start. They don't avoid a restored player who stands there; the engine pushes the two apart.
- **Checked** in the packaged game: save and load on the same map, from another map, after a level change, after a new game, RoE's erebus1; checkpoints; a save with a `MapInstance` on the old path; copies of the user's two stateless saves load without errors; host, client and late joiner through loads and level changes.
- **Not checked:** the editor, flatgrass with the mount idle, memory after many level changes.

## Phase 5: AI

- **Host:** monsters become `BaseNpc` subclasses (as GoldSrc's `CreatureNpc` and the others), with the def's `scriptobject` running on the VM.
- **Works on its own:** every `monster_*` (and characters, where it makes sense) is a mount prefab, spawnable from Sandbox's spawn menu, that fights in any scene: Sandbox's maps, other mounts' maps, an empty plane. So:
  - Targets come from the engine's NPC systems (dispositions, factions, `IDamageable`), not only from the Doom 3 player. A Doom 3 imp should fight a Sandbox player, a GoldSrc marine or another mount's NPC the same way.
  - Map-only inputs are optional: `idPathCorner` routes, `idCombatNode` hints, `target`/`trigger` wiring, ambush flags. An NPC with none of them still wanders, notices, attacks and dies.
  - Navigation uses whatever navmesh the scene has; behaviour without one is defined (stand and shoot, or move straight).
- **Natives:** about 210 AI natives are called. The VM's per-name coverage report decides the order.
- **Navigation:** use the engine's navmesh, not the game's `.aas` files (AAS only exists for Doom 3's own maps). `idPathCorner` (673) and `idCombatNode` (121) become hints when they're there.
- **Fallback if the AI natives turn out too large:** simple per-class `BaseNpc` behaviour first, real scripts later.
- **Verify** against dhewm3 reference behaviour (black box) on a few encounters.

## Phase 6: the rest

**Reported by the user (2026-12-08), next after F6: poor performance with several GUIs on screen, or translucent objects (windows) at the same time as GUIs.** Their dev-tools capture (1920x1080, 4x MSAA): 39 fps, 25.4 ms frame, CPU 23.4 ms, GPU 16.0 ms, "likely bound by CPU"; 1,983 draws, 410 lights, VRAM 92%. The Translucent Forward pass records 12.9 ms of CPU for 865 draws, and is split into at least five segments, each with SpriteBatch (world-panel GUI) passes between them. Package P-perf: profile that spot with the engine's tools, compare against before F4b and F5 (both changed translucent and GUI drawing today), find what costs the CPU (per-draw cost of the mount's translucent materials, GUIs splitting the translucent pass, CPU-driven draws, the F4b painter layers) and fix it within the mount.
  - **Spikes, from the user's profiler captures (same session):** frames up to 32.9 ms (median 14.2, p95 23.1); render thread `Borealis.Vulkan window` 12.5 ms + `frame start` 7.8 ms; game UI `Build Command Lists` 3.1 ms over ~180 panels. One frame had a **GC pause of 11.7 ms**, with `IdTech4.Doom3Gui.Update` allocating ~0.3 MiB of `BoxInstance[]`/`ScissorInstance[]` (UI command arrays growing) and `Doom3Particles` allocating `get_Corners` iterators (a `yield` enumerator each frame).
  - **Scripts:** `Doom3Scripts` takes 0.4–0.95 ms a frame, and inside it `Doom3LightRecord.OnEnabled` (0.19 ms), `Component.Create` and `GameObject.Create`, so script light toggles (or something else per frame) create components and objects at run time instead of switching existing ones.
  - **Profiler scopes in the mount's code (user, 2026-12-08, for 2026-12-09):** add named scopes with the engine's profiler API to the mount's hot paths (GUI update and drawing, particles, scripts and natives, light records, map build, mirror), so the dev tools' profiler names them; then keep adding them in every package that touches per-frame code. API (`Sandbox.Diagnostics`): `static readonly ProfileScope X = new( "Type.Method" );` then `using ( X.Start() ) { … }` on per-frame paths; `using var _ = ProfileScope.Open( "Type.Method" );` allocates, so only for rare work.
  - **A repeatable camera track for performance tests (user, 2026-12-08):** record a camera path through a map (or define one from saved positions, the position command's output, or mirror pairs), and play it back at a fixed speed with the profiler capturing, so before/after runs see the same frames. A demo system (player input and world state) would be the fuller version; the camera track comes first. Mirror pairs and `doom3_mirror_reshoot` already give single fixed views.
  - **A way for the user to report where they are:** a small ConCmd that prints the map and the eye position and angles in Doom units (and the s&box ones), so spots can be named without the mirror.

**Reported by the user (2026-12-08), for later, not looked into:** on various maps, physics objects (moveables) start asleep and floating in the air instead of resting where the game has them. To check against dhewm3: their spawn origins versus where the game settles them in the first frames, whether the game lets them fall at map start or spawns them already resting, and how the mount puts them to sleep.

Cinematics (`idCameraAnim`, `idCameraView`), `idFuncEmitter` / `idEntityFx`, `idSpawnableEntity`, `idBrittleFracture`, location entities (sound and area names). RoE's extras: helltime and the other Artifact powers, the grabber's physics, `idAFEntity_Harvest`, `idShockwave`, `idPortalSky`.

**Spawnable entities.** The same "works on its own" rule likely applies beyond weapons and NPCs. Candidates for spawn-menu prefabs:
- exploding barrels (`idExplodingBarrel`), `idMoveable` props, `idAFEntity_Generic` ragdolls
- health and armor items, emitters and `idEntityFx`
- lights with their light materials (flicker tables)
- GUI screens (`Doom3Gui` on a panel model)

For each one, decide whether it's worth a prefab, and check it doesn't need a map to run. Ask the user before adding to this list.

## Validation skills

Reference data comes from a modified dhewm3 build in batch mode. Another agent builds those tools; sessions working on the mount use only the built program, its docs and its output (PNG/JSON), never dhewm3's source (clean-room rule).

**Caveat:** dhewm3 isn't `Doom3.exe`. It fixes some bugs and runs its own build of the game code. When a result matters and could differ (timing, bugs the game has that dhewm3 fixed), the disassembly of the original exe and dlls is the authority. Use dhewm3 to find where to look and to check results, not to settle questions alone. Every skill must work with `-Game d3xp` for RoE.

### There already

- **`doom3-reference-shots`**: still frames of a map from exact cameras, lit and fullbright, with a JSON of the camera. `maplogic 0/1`, frozen time.
- **`doom3-gui-reference`**: GUIs flat or framed in the world, plus a JSON dump of the window tree and its state.

### Proposed (for the other agent to build)

Every new skill records **timelines**: one JSON record per game tic (60 Hz) or per event, using a schema written down in the skill. That way the mount can produce the same schema from s&box and a script can diff the two. Each skill also needs **scripted input**: a list of timed actions such as `at 2.0 trigger <entity>`, `at 3.5 teleport player x y z yaw`, `hold attack 0.0-1.5`, `press use`, `give <item>`, `damage player <damageDef>`, `spawn <def> x y z yaw`. The timelines only mean something if both sides are given the same inputs.

1. **`doom3-script-probe`**: ground truth for the script language, for Phase 1.
   - Runs a small test `.script` written by the agent, from a temp mod folder, never the install. It captures `sys.print`/`println` output and the order threads ran in, per tic.
   - This answers language questions by experiment, alongside the disassembly: float formatting in string concatenation, integer-looking maths, vector ops, `&&`/`||` short-circuit, boolean conversion, operator precedence, how a method on a derived object is dispatched, `wait( 0 )`, `waitFrame`, `eachFrame`, thread order within a tic, `killthread`, and reading fields on a null entity.
   - Also useful: a "compile only" mode that reports the game's own compile errors and warnings for a file. Our compiler should reject what the game rejects.
2. **`doom3-script-trace`**: what the real scripts do, for Phases 1 and 3.
   - Runs a map with `maplogic 1` and the scripted input, then logs every script event call: tic, thread name/number, `self` entity, event name, arguments, return value. Plus thread start, end and kill, and which `call` keys or triggers started a function.
   - This is the reference for each native's arguments and results, and for what a map's script does in what order. Diff it against the VM's own trace of the same input.
3. **`doom3-entity-trace`**: the state of entities over time, for Phases 1, 3, 4 and 6.
   - For a chosen set of entities (by name, class or bounds), per tic: origin, angles, hidden or removed, bind parent, mover state (moving, accel/decel phase), door state and locked flag, light colour, radius and shader parms, entity shader parms, GUI parms, and sound starts and stops (shader, channel, volume).
   - Validates movers (`move`, `moveTo`, `rotateOnce`, the accel/decel curves, `func_bobbing`), doors, lights fading, `idTarget_*`, and level-wide sequences such as an elevator ride or an unlock driven by a GUI.
4. **`doom3-weapon-capture`**: feel, for Phase 2.
   - With a chosen weapon in a quiet spot (a test map, or a known open area), it plays the scripted input: idle, walk, run, crouch, fire once, sustained fire, reload, switch, lower and raise, empty clip. Per tic it records:
     - the view weapon's origin and axis relative to the eye, split into bob, lag/sway, kick and recoil if the build can separate them
     - the view angles (to see recoil and kick on the camera), the animation name, frame and blend
     - script state changes (`weaponState`), sounds started, projectiles launched (origin, direction, speed), muzzle flash light on and off, ammo and clip
   - Optionally a PNG sequence of the view with the gun shown (`ui_showGun 1`) at a fixed frame rate, so curves can be checked against the picture.
   - This is the main tool for "the feel is off": it turns the difference into curves.
5. **`doom3-player-state`**: health, armor and inventory, for Phases 3 and 4.
   - Dumps the player's health, armor, inventory (weapons, ammo, clips, items, powerups for RoE) and stamina before and after scripted actions.
   - Answers questions such as: what `target_endLevel` carries to the next map (dump at the end of one map and at the start of the next); how armor absorbs a given damageDef at given health and armor; what pickups give and where they cap.
6. **`doom3-ai-trace`**: monster behaviour, for Phase 5.
   - Spawns a monster (or uses one placed in the map) with a target: the player standing still, the player moving along a path, or a scripted dummy. Per tic it records position and facing, the AI script's state (`setState` names) and animation, enemy and visibility, attacks started, projectiles, damage dealt and taken, pain and death.
   - Run on a few classic encounters per monster class, base and RoE.

### On our side

- **A matching recorder in the mount:** a debug-only component or console command that writes the same timeline schemas from s&box (entities, weapon view, script event calls, player state).
- **A diff script** (in the scratchpad or a tools folder, not shipped) that lines up two timelines by tic and reports the first divergence and the largest error per field.
- **Mount-side checks that need no reference:** the VM compiles every base and RoE script without errors; the native coverage report; every spawnable prefab spawns in an empty scene without errors.

## Open questions

- Which other entities need to work outside the maps (Phase 6 list).
- ~~Whether RoE is a second mount (`d3xp`) or the same mount serving both games.~~ Decided (user, 2026-12-05): a second mount, ident `d3xp`, loading `base` then `d3xp`, as the GoldSrc and Source mounts do per game. It's its own package of "Finishing Phase 1", after 4b and before package 5's sweep, which needs it for RoE's maps.
- How RoE's dll assembles its scripts (see "Resurrection of Evil").
- Whether Doom 3's player script (`player_base` / `player` objects) should run at all in Sandbox. Probably only the pieces weapons need, such as `GetFireAnim`.
- An upstream branch: probably a frozen branch as with Skyrim.
