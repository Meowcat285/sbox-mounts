# Doom 3 mount: plan for playable maps in Sandbox

Written 2026-12-03 for future sessions. It covers making the campaign maps playable inside the existing Sandbox game, in the way Half-Life 2 could be played in Garry's Mod. The script VM comes first, and the weapons get redone on top of it, mainly for feel. Weapons, NPCs and likely other entities also have to work outside the maps. Update this file as phases land, and record what was verified, what was assumed and what was skipped.

## Goals and boundaries

- **Target:** the 28 single-player maps in `base/maps/game/` and Resurrection of Evil's 12 (see "Resurrection of Evil" below), played in Sandbox (`facepunch.sandbox`, the mount's `ParentPackage`), solo first and multiplayer later.
- **Resurrection of Evil is in scope (user, 2026-12-03).** Since id merged its Steam listings in August 2022, every Steam owner of Doom 3 or BFG Edition also owns RoE (app 9070), so it can be treated as always available.
- **BFG Edition is out of scope (user, 2026-12-03):** it's less well documented and understood. That includes The Lost Mission, which only ships with BFG.
- **Upstream:** the mount is meant to go to Facepunch/sbox-mounts eventually. Their GoldSrc mount is the model to follow: Half-Life playable in Sandbox, built on the engine's own gameplay types. See "Precedent" below.
- **Stays in the mount:** whatever makes Doom 3 content work in any host game: entities, movers, GUIs, weapons, monsters (AI included), map scripts, level changes.
- **Out of scope for now (possible separate game later):** Doom 3's own player rules (stamina, flashlight rules), HUD, main menu, difficulty. (In scope since 2026-12-05: the PDA, as a weapon, see Phase 2; and objectives on Doom 3 maps, a notice and the PDA's list, see Phase 4.) The question to ask of each feature is "would the map look broken in Sandbox without it?"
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
- **Host-agnostic:** the local `PlayerController`'s `EyePosition`/`EyeAngles`; no `MapInstance`; a GUI without a `Doom3Entity` still works (its key is its object's id; `activate` without a name and `setGuiParm` need an entity). Clicks: `attack1`, and Sandbox's `use` too (the game has no use key). While a GUI is focused `attack1`/`use` are cleared each frame (`Input.Clear`) so weapons don't fire.
- **Facts (base gamex86.dll):** focus = idPlayer::UpdateFocus 0x100715a0: eye + view forward × 80 (0x101B0A98); an entity qualifies if its gui[0] is interactive and `inv_item` is 0; focus lingers 500 ms after the view leaves (0x10071f33); every focused frame the cursor is moved by (-2000, -2000) then (x·640, y·480); a new focus gets `inv_count`, `player_health`, `player_stamina` "%i%%", `player_armor` "%i%%" and the entity's `gui_parm*` keys, then Activate(true) (onActivate everywhere); losing focus does Activate(false); going straight from one GUI to another never deactivates the first. Clicks = Weapon_GUI 0x1007a2d0: StopFiring + LowerWeapon every frame; attack press and release each send mouse1 down/up. Commands = idEntity::HandleGuiCommands 0x10024910: `activate [name]`, `runScript` (new thread, no self, "::" joined), `play` (sound on the GUI entity), `setkeyval`, `setshaderparm`, `close`, `print`, arcade scores; the rest go to the player's, the GUI entity's and its targets' HandleSingleGuiCommand (`addhealth` 0x1007c96d: up to 10 from `gui_parm1`, health capped at 100). ActivateTargets 0x1001f100 and sys.trigger 0x101419b0 trigger GUIs (onTrigger). setGuiParm 0x1001cb40 sets all 3 GUIs' state and, for `gui_*` keys, the spawnArg; setGuiFloat "%f". RoE (d3xp dll): getGuiParm/getGuiParmFloat/guiNamedEvent take a 1-based GUI number; setGui swaps the GUI file.
- **Facts (Doom3.exe):** interactive = a window has onAction and `noninteractive` (from `gui_noninteractive`) isn't set (0x53f260, 0x543050). Mouse moves add to the cursor, clamped at 0 (0x53ea60); RouteMouseCoords 0x548060 ignores ±2000 moves, picks the topmost child under the cursor, exits the old one / enters the new one and stops, or recurses into the same one (so nested windows are entered one move later). Mouse1 0x54f520: topmost children first, recursively; the first onAction (onActionRelease on release) runs, a child that gave a command ends it. Simple windows (0x542ff0: no children, scripts, timeline or expressions) never take events: the full-screen overlays most GUIs end with would otherwise swallow the cursor. runScript appends "runScript <value>", `set "cmd"` appends its words. The cursor is drawn while the GUI is active and not `nocursor`/`showCursor 0`, 64 units, corner at the cursor, arrow or hand (window `cursor 1`).
- **Multiplayer (user, 2026-12-04: one GUI shared by everyone):** every event (cursor, button, focus, trigger, named event, state) goes to the host (`[Rpc.Host]` static, by `Doom3Gui.Key` = entity number/object name, since object ids differ now that every machine builds the map), which runs it on its copy, carries out the commands (scripts run on the host) and broadcasts it; clients run the same event on their copy, so the copies stay the same (GUIs are deterministic given their events). Focus is counted per connection: active while anyone has it focused. `play` sounds are broadcast; `localSound` plays only for the player whose event it was. The host keeps each GUI's last state values and its other events (no bare cursor moves, at most 256), which a client that joins replays with the rest of `Doom3EntitySync`'s full state; approximate, as GUI time only runs while a machine draws the GUI. The event kind goes over the network as an `int`: the mount's `Doom3GuiEvent` enum isn't in the TypeLibrary, and editor play mode in Sandbox is always networked, so as an RPC argument it threw "Unhandled type" every frame even when playing alone.
- **Verified:** dhewm3 trace (`doom3-script-trace`, Mars City 1, player at the shutter panel, attack pressed): the click plays `guisounds_connect3` on `windshutter1_gui` and starts `map_marscity1::windshutter1_close` in the same tic, self null, cause `gui runScript`; focus set `inv_count 0, player_health 100, player_stamina 100%, player_armor 0%`; the "open" button only comes back 5.1 s after a click (the GUI's timeline). In the editor (play mode, Mars City 1, Sandbox player placed in front): the panel focuses at 42 units, the cursor is drawn where the player looks, a click starts the same thread with the same cause and the shutters turn 180° in 3 s; `cabinet.gui` keypad: hover sets the button's matcolor `1 0.7 0.2 0.3`/forecolor alpha 0.6 on the second move, as dhewm3 (`doom3-gui-reference`, cursor=109,260); a click enters a digit. The user then tried it with the real mouse in play mode and it works. `bioscan_opendoor`'s `setGuiParm("gui_parm3", 1)` sets both of func_door_9's GUIs and its key, as the dhewm3 trace shows; `doom3_script_coverage` lists setGuiParm as implemented.
- **Not verified / not done:** multiplayer with a real client (only the host's own events, through the networked path, were run); late joiners don't get earlier GUI events; two players on one GUI share one cursor; the weapon isn't lowered while focused (only kept from firing); `snd_guienter`/`snd_guiexit` (player def sounds) not played; `setshaderparm` (no shader parms on entities yet) and HandleSingleGuiCommand handlers other than `addhealth` (`changefloor` of elevators, PDA commands) log once; `setGui` (RoE) not done; window `hover`/`hovercolor` (used by list/choice windows only); SetFocus/BringToTop/capture flags (0x40, 0x200) of windows not copied; the game takes the first entity in its clip list, the mount the nearest GUI; the trace is taken against the GUI's rect from its front only (the game traces the surface's triangles, sides not checked); no occlusion check (the game has none either within 80 units); the GUI's material-named GUIs (slot 0) can't be focused (assumed: not an entity GUI); addhealth caps at the host player's MaxHealth.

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
- **Not done / assumptions:** per-entity live materials are built with globals at 0; a second scene with other globals would share the mount's materials; `deform flare` isn't drawn (delta1's `flare_global` glows); light colour driven by `sound` is taken at full loudness (package 3); one fade per entity; the first light stage only; break damage and sounds; light parents (sound); `setShader`/`setRadius` work but only AI scripts use them, untested; entities batched into the world can't change parms; `light_origin` ignored (existing defect); parm 4 is 16 ms off dhewm3 (its game time inside a frame is one frame ahead); a material's time animation jumps phase once when it goes live; overrides would be serialised if a scene is saved during play; in the delta1 comparison the mount shows red light on the upper walls that dhewm3 doesn't (flickering red lights under the floor: phase or a shadow leak, not looked into); where Doom3.exe reads the light stage's colour and copies the globals into the view wasn't found (pictures are the evidence); RoE's dll not checked.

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
- **The PDA, usable in game as a weapon (user, 2026-12-05).** The game ships it as one: `def/weapon_pda.def`'s `weapon_pda` (`inv_weapon` "weapon_pda", `weapon_scriptobject` "item_pda", view model `viewmodel_pda` with raise/idle/putaway anims, `mtr_guiLightShader`, no ammo or clip), `script/weapon_pda.script`, and `guis/pda.gui` (152 KB). So it's another weapon on the VM, plus its screen:
  - A prefab like the other weapons' (spawn menu, inventory slot, raise and lower through its script), given by picking up an `idPDAItem` or from the spawn menu.
  - Selecting it raises it and opens `guis/pda.gui` for that player; putting it away closes it. Find in the dll and with dhewm3 what `openPDA` and `inPDA` do, when the game opens and closes the screen against the raise and lower anims, what input it takes while open (cursor, clicks, movement), and what it does to the view.
  - The screen is that player's own (full screen or on the view model: check which the game does), not a shared world GUI: its state is per player, and other players only see the world model being held.
  - Contents: start with what the GUI needs to open and navigate without errors (the player's name and the PDA's own entry). What picked-up PDAs, emails, audio logs, video disks and security clearances fill in comes with `idPDAItem`, `idTarget_GiveEmail`/`_GiveSecurity` and the `pda` decls (Phase 4); list what's empty until then.
  - Multiplayer: each player has their own PDA and screen; pickups that add to it follow whatever Phase 4 decides for shared or per-player items.
  - Verify against `doom3-gui-reference` (pda.gui) and `doom3-weapon-capture` (raise, idle, lower).
- **Delete `Doom3Weapon.Scripts.cs`** once every weapon runs on the VM. Keep `WeaponDecls`, `WeaponPrefabs`, `ModelSkins` and the per-index material override trick (`Doom3Weapon.UseGroup`: choosing a material group by name made the chaingun's muzzle flash draw with the gun's material).
- **Networking:** the owner runs the weapon's script for responsiveness. Ammo, projectiles and damage stay host-authoritative through RPCs, as now. Proxies don't run the script; they get the view and world animation from synced state. Decide whether the `WEAPON_NET*` paths are worth emulating or the owner/host split replaces them.
- **Verify:**
  - With the same list as the current weapons (every state of every weapon on alphalabs1), plus lowering, the soul cube, and the grenade switching away when it's empty.
  - Every weapon spawned from the spawn menu in a non-Doom map: Sandbox's own, or another mount's.
  - The dhewm3 comparison curves line up.
  - The user signs off on the feel.

## Phase 3: level flow

- **`idTarget_EndLevel`:** on trigger, go to `nextMap`.
  - Solo: swap the map in place, carrying the player.
  - Multiplayer: `Game.Load( Game.Ident, keepClients: true )`, as GoldSrc does.
  - Show `guiName` if the GUI system can draw it full screen; otherwise skip it.
  - `endOfGame` goes back to the start or does nothing.
  - **Check in the dll** what carries between maps (inventory, ammo, health, armor). Doom 3 has no landmarks, so the player is placed at the next map's start.
- **Map order:** mapDefs in `def/` and the `nextMap` keys.
- **Checkpoints later**, using GoldSrc's `SaveSystem` lookup by name. The VM state has to be saveable for this, which is why Phase 1 keeps it plain data.

## Phase 4: player vitals and items

- **Health:** through `Component.IDamageable` on the host's player (GoldSrc's `PlayerVitals` pattern).
- **Armor** isn't in `IDamageable`, so keep it mount-side per player, applied in damage the way the game does. Check the absorption rule in the dll.
- **Items:** `idItem` health and armor pickups (ammo and weapons are done). Medkit or health station GUIs are driven by script and GUI parms.
- **`idTrigger_Hurt`**, exploding barrels (`idExplodingBarrel`, 227), `idMoveable` damage.
- **`idPDAItem` (151):** picking one up gives the player the PDA weapon if they haven't got it and adds that PDA's contents (its `pda` decl: emails, audio, video, security) to their PDA's screen (Phase 2 has the weapon and the screen). Check in dhewm3 (`doom3-player-state`) what a pickup adds and what the first PDA differs in.
- **Objectives, on Doom 3 maps only (user, 2026-12-05).** Nothing shows on other maps because only Doom 3's maps have the entities that set them; weapons and the PDA don't depend on it.
  - **In the game's files:** `item_objective` (spawnclass `idObjective`) and `item_objectivecomplete` (`idObjectiveComplete`) in `def/items.def`, `target_primaryobjective` (`idTarget_SetPrimaryObjective`) in `def/target.def`; `guis/hud.gui` has the notices: named events `newObjective`, `newObjectiveComplete`, `closeObjective`, and windows that draw `gui::objectivetitle` and `gui::objectivetext`. Find in the dll and with dhewm3 what each entity does when activated (keys read, what it sends the HUD and the PDA, sounds, how long the notice stays, the screenshot the game takes for the PDA's entry).
  - **HUD notice:** a small overlay per player drawn from `hud.gui`'s objective windows only (the rest of the Doom 3 HUD stays out of scope), shown when an objective is given or completed.
  - **PDA:** the current objectives listed on the PDA's screen (Phase 2), fed the same data.
  - **Multiplayer:** objectives are map state on the host, shared by every player; each machine shows the notice, and a client that joins gets the current list without the notices replayed.
  - Verify the notice against `doom3-gui-reference` (hud.gui with the objective windows up) and the timing against `doom3-script-trace` or `doom3-entity-trace` on a map that gives one early (Mars City 1).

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
