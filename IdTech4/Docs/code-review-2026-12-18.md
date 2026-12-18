# idTech4 mount: code review, 2026-12-18

A from-scratch read of every file under `Code/` and `Assets/shaders/idtech4/`, split into seven areas. Nothing was run, in s&box or dhewm3. Each finding is marked **checked** (I read the code and the failure follows from it) or **reported** (a reviewer's reading, not re-checked). "Game?" means the code is deliberate or the original's behaviour is unknown: settle it in dhewm3 or the exe before changing anything.

## 1. Hits shipped content or normal multiplayer play

| # | Where | Finding | |
|---|---|---|---|
| 1 | `Doom3Trigger.cs:127-137`, `Doom3Door.cs:558-577` | Touch sets are per collider, but `PlayerController` has two (body capsule, feet box) that `PlayerOf` maps to one player. When one leaves while the other is still in, the player is removed and no new enter comes: trigger_multiple and door triggers stop working until the player walks out and back in (stairs, jumping in a trigger that doesn't reach the floor). Fix: object-level `OnTriggerEnter(Collider, GameObject)` or a per-player collider count. | checked |
| 2 | `MaterialLoader.cs:461-469`, `:540-543` | `LiveMaterial` builds with no `Globals` and isn't added to `globalMaterials`, so `globalN` is 0 and `sys.setShaderParm` never reaches per-entity materials. 65 shipped materials read both global and entity parms (e.g. `striplight3_cave_group1..3`); such an entity ignores its light group's globals. | checked |
| 3 | `Doom3Light.cs:1030`, `:1044` | `ApplyRecord` passes `kept: null`, so after `setShader` or a break the new projected/falloff images are held only by `FindTexture`'s `WeakReference`; the record keeps just the bindless index. If nothing else uses the image the GC can free it and the light projects garbage. Contradicts the comment at `MapLoader.cs:1743`. Every other caller passes a list. (Didn't check whether the engine itself holds runtime-created textures.) | checked, likely |
| 4 | `Doom3SoulCube.cs:73` | Heals `(int)Min(pool, 5)`; a fractional remainder below 1 never drains, so the pool lives forever and `snd_healthpulse` plays every 333 ms. Health and the cap (`MaxHealth - Health`) are floats, so this happens after splash damage. | checked |
| 5 | `Doom3Weapon.Grabber.cs:251-266` | Nothing stops two players grabbing the same body. The second grab records the first grab's `Gravity = false` (and, on the host, `IgnoreTraces`) as the original state, so after both let go the object floats for good and can't be shot or grabbed. | checked |
| 6 | `Doom3GuiFocus.cs:181-182`, `GuiInstance.cs:262-271` | `Button` carries no position; the host clicks at the shared cursor, which is wherever the last player to send a Cursor event pointed. A player who holds still stops sending cursors after 4 repeats, so their click lands on someone else's button. | checked |
| 7 | `Doom3ShaderParms.cs:387` | `Apply`'s early-out compares only parm values and time offset, not a model swap. On a client, a light break's parms state arrives before the light state, so `ShowBroken`'s new model never gets live materials and may draw with the old model's per-index overrides. Same for late joiners via OnStart order. | reported |
| 8 | `Doom3Weapon.Powerups.cs:49-64`, `Doom3Powers.cs:62-71` | Only the giving artifact expires a power, through `Inventory?.Items`. Artifacts can be dropped; drop it mid-power and the carried artifacts keep the bit: permanent berserk/invulnerability. | reported |

## 2. Needs an original-game check (don't fix blind)

- **Material/GUI expression grouping** (`Expression.cs:262-264`, `GuiExpression.cs:141-143`): same-priority operators group right (`a - b - c` = `a - (b - c)`). The comment states it on purpose, but nothing in PLAN.md verifies it and it dates from the initial commit. It changes 22 shipped expressions, e.g. `lights/roundfire`'s `time / 6 * parm3` becomes `time / (6 * parm3)`. Probe: a roundfire light with parm3 ≠ 1 in dhewm3.
- **GUI commands from ticks** (`GuiInstance.cs:133-140`): `set "cmd"` from `onTime`/`onEvent` is never collected by `Doom3Gui.OnUpdate` or the PDA. It waits until the next player event and then runs as that player's (checked: the only other reader of the buffer is `GuiWindow.MouseButton`). 127 shipped uses, e.g. `elevatormove.gui`'s `activate`. The buffer also grows without limit on an untouched GUI with a looping timeline, which is a bug either way.
- **Door touch fires targets every fixed update** while a player stands in an open door's trigger (`Doom3Door.cs:305-309`).
- **`AnimDone` on a cycle** is true at once (`WeaponScript.cs:779,786`), while `TorsoScript.cs:229` treats a cycle as never done; the two disagree.
- **`addToClip` with "any" ammo** (`WeaponScript.cs:935-945`): `HasAmmo()` returns -1, used as a clip limit.
- **Model decl `remove <anim>`** is ignored (`Decls.cs:54-82`); 3 shipped zombie decls use it.
- **Backslash sound paths** are skipped (`Decls.cs:273`, `monster_zombie_security_sight`).
- **Torso `playAnim` returns 1, weapon's returns 0** (`TorsoScript.cs:196` vs `WeaponScript.cs:782`).

## 3. Multiplayer trust and divergence

- **Owner RPCs trust their arguments** (reported; `OwnerOnly` checked): `HostLaunch` (`Doom3Weapon.cs:1061`) takes the projectile def, origin, count ≤ 64 and damage/launch power unchecked; `HostRadiusDamage` takes any damageDef; `HostLaunchPowerup` (`Doom3Weapon.Script.cs:492`) any powerup and duration from any weapon; `HostLoadClip` adds to `Clip1` whatever the reserve gave. `HostLaunchDetached`/`HostSpawn` already validate; the live path doesn't.
- **Unvalidated GUI floats** (`Doom3Gui.cs:497,522-536`): a NaN/Inf cursor sticks for the session and the GUI stops taking clicks. `TakesFromClient` doesn't check `Interactive`/`gui_noninteractive`.
- **Unrestricted `[Rpc.Broadcast]`s** on weapons and projectiles (cosmetic spoofing): `BroadcastSound`, `BroadcastFlash`, `BroadcastFlashlight`, `BroadcastShotParms`, `BroadcastExplode`, etc. `HostSpawnedEvent` "origin" moves a spawned entity unchecked after the first reach check.
- **`RequestSync` has no rate limit** (`Doom3Entity.cs:478-483`).
- **Client divergence:** rotaters/bobbers/pendulums never send transforms (`Doom3EntitySync.cs:350`), so a script `bind`/`setOrigin` on one is host-only; elevator inner doors compare elevator-space position with old-parent-space `closed` on clients (`Doom3Door.cs:474`), so their portals never shut; a door's `Locked` and `"locked"` key drift (`Doom3Door.cs:297,531`); the flashlight state isn't synced to late joiners (`Doom3Weapon.cs:1364-1371`); `MoveTo` drops a record with a non-increasing time (`Doom3EntitySync.cs:1665`), and line 954 mixes scene and game seconds.
- **Grab refused by host** leaves the owner in the hold state for 3 s, then a drop anim for nothing (`Grabber.cs:153-161`).
- **Shared globals** broadcast a reliable RPC per change per weapon frame; the scientist's flashlight fade is 60/s (`Doom3ScriptSystem.cs:609-637`).

## 4. Latent: modded content, edge cases, robustness

- `WeaponScript.cs:697-716`: a frame command whose call restarts the animation loops forever (inner loop keeps indexing the old commands). No shipped weapon has one.
- `FxEntity.cs:514-562`: `test 1` fx with duration 0 and a delay that rounds to 0 ms ping-pong Activate/Kill forever in `Service`.
- `GuiVariable.cs:127-133`: mutually linked variables recurse to a stack overflow.
- `Lexer.cs:8,34`: `Peek` at end of input gives a null `Text`, and `Is` throws `NullReferenceException`, which the filtered catches in `Doom3Weapon` and `GuiResources` don't catch.
- `GuiFont` catches only `FileNotFoundException`; a short `.dat` throws out of GUI rendering. `GuiResources.cs:71` / `GuiVideo.cs:135` don't cache other parser exceptions, so they retry and throw every frame.
- `Doom3ScriptSystem.TickWeapons` (`:716-758`) has try/finally but no catch, unlike `Update`; one throw escapes into the engine (checked).
- `IdTech4Mount.cs:300` catches only `ScriptCompileException`, so any other compiler failure recompiles all scripts on every `RuntimeFor`.
- `ScriptCompiler.cs:122-124`: undefined-function check runs per `Compile` call, though the doc says Compile can be called again to add more.
- `SoundLoaders.cs:31-34`: non-PCM wavs other than float/extensible are fed raw to `FromPcm` (noise); the engine's `FromWav` decodes ADPCM. The comment says the opposite. All 644 shipped wavs are PCM.
- `MoverMotion.cs:662-665`: `freq <= 0` logs but still divides.
- `MapLoader.cs:889,1412`: `ToDictionary` throws on keys differing only by case, dropping the entity (not in shipped maps; possible for script spawns).
- `MapLoader.cs:1169-1179`: brush model cache key ignores the parms suffix, so run-time spawns of one brush model with different parms share materials.
- `MirrorRegions.cs:249`: `Math.Clamp` throws when a box is wider than the picture.
- Pending event, PDA and power lifetimes: PDA destroyed while open never deactivates (`Doom3Pda.cs:189-195`); `Doom3Powers` never disposes `Doom3PowerScreen` or restores berserk speed; use held across a focus change never sends button-up (`Doom3GuiFocus.cs:150-186`); `setGui` with players focused never activates the new GUI (`Doom3Gui.cs:346-358`).
- Removed spawned entities get re-tracked by a queued state in the same message (`Doom3EntitySync.cs:745-760`): slow leak.
- `HoldRetarget.cs:122-158`: a straight arm in rest pose gives a zero axis to `LookAt` (offline bake only).
- Smaller GUI layout mismatches: line spacing truncated vs scroll step rounded (`GuiText.cs:39` vs `GuiWindow.cs:463`), text clip not the client rect (`GuiPanel.cs:495`), list hit-test 2 px off the drawn rows (`GuiWindow.cs:618`).

## 5. Quality and performance themes

- **State outliving a remount.** `IdTech4Mount.Shutdown` nulls `Files`/`Decls` while open scenes still call `FindSoundShader`, `FindTexture` etc. (NRE), and the remount refills plain `Dictionary`/`HashSet` caches on a worker thread. Statics keyed by mount or ident are never cleared: `LiveMaterial.sharedByMount`, `pendingAnims`, `handTurns`, `idleViewJoints`, `Doom3ParticleDraw.bounds`, `WeakLoader.found`.
- **Per-frame work in hot paths:** `Doom3FrameCopy` grabs the frame for every camera every frame even with no haze (plus grabs in fog lights and haze particles); `ParmsAt` allocates `float[12]` per emitter per frame (`Doom3Particles.cs:197`); `WorldSpinJoint.Split` per frame, `ToLowerInvariant` per `IWeaponWorld.Key`, decl lookup + `Split` per frame in `UpdateNozzleGlow`; `ListCount`/`DrawList` build strings per row per frame (PDA); `weapons.ToArray()` per weapon frame; `Scene.GetAllComponents<CameraComponent>()` per frame in fog lights.
- **Whole-scene or quadratic scans:** door team lookup per touch (`Doom3Door.cs:233-237`); `Doom3Activator` copies all triggers every fixed update; posted-event service rescans and removes by value; thread end scans all threads; any light enable/disable rebuilds every light's keys and floods (`Doom3LightCull.cs:213-227`); `MirrorPairs.Unnoted()` parses every pair.json on each refresh.
- **Load and GPU cost:** `Decls.cs:556` tokenizes every decl body before checking its type, so the tables-only passes tokenize all ~5 MB of materials; the material program runs per vertex in `surface.shader` (128 instructions, two loads per value) though the result is per draw; spline motion solves curve time twice per step.
- **Duplication:** `Expression`/`GuiExpression` (why the grouping question is in both); `Lexer`/`Scanner` (different float parsing); the anim-name digit rule ×4; light + `Doom3LightRecord` setup ×5; `Doom3WeaponView`/`Doom3WeaponWorldPose` helpers; md5 joint-space code ×3; PDA vs GUI command splitting (disagree on quotes); mirror hide/render code.
- **Comments that contradict code:** `MapLoader.cs:1743` (light images kept), `SoundLoaders.cs` (engine decodes non-PCM), `Proc.cs:484`, `MaterialDecl.cs:286-291` and `518-519`, `MaterialLoader.cs:217`, `GuiWindow.cs:598`, misplaced `Animate` summary in `Doom3SoundEmitter.cs:383`, duplicate `<summary>` on `GuiInstance.Find`, grabber "not in multiplayer" note vs code.
- **Dead code:** `HostInterval`, `PlaybackLead` alias (`Doom3EntitySync.cs:94`); `Interpolate`/`AdvancePlayback` run on the host.
- **Undisposed:** Mirror `Bitmap`s (~8 MB each at 1080p), `AddRecord`'s record texture when `StrengthFor` is null, PDA render targets.

## What held up

The script VM and compiler (re-entrancy, limits, codegen); the C#/shader value-texture contract; fog record layout; frustum and portal plane signs; binary decoders (DDS, RoQ, LWO, MD5, `.cm`, `.proc`); switch/holster handshake; death-grant validation; mirror input limits and write paths; late-joiner map matching.
