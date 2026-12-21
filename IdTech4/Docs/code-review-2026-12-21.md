# idTech4 mount: code review, 2026-12-21

A second from-scratch read of everything under `Code/` and `Assets/shaders/idtech4/` (at fb7591dd), by nine Opus 5.6 reviewers, one area each. They were told not to open the 2026-12-18 review; two of them saw stray lines of PLAN's review-fix sections through greps. The main session then checked the main findings.

- **checked**: the main session read the cited code (and counted the game data, where a number is given) and the failure follows from it.
- **reported**: a reviewer's reading, not re-checked.
- **game?**: what the original does isn't known; settle it in dhewm3 or the exe before changing anything.

Nothing was run in s&box or dhewm3. An offline build of the unchanged code gives 0 errors and 87 warnings, the recorded baseline. No code was changed.

## 1. Fix first: breaks campaign progress, or loses a map

| # | Where | Finding | |
|---|---|---|---|
| 1 | `Doom3Gui.cs:957`, `GuiWindow.cs:866`, `Doom3Trigger.cs:423` | **Control panels whose function name is a `#str_` entry do nothing.** In base maps, 43 `gui_parmN`/`call` keys hold a `#str_` whose English text is a script function name (`#str_02670` = `map_alphalabs3::crane_left`). 36 of them are run by the GUI that the entity starts with. The mount looks for a function literally called `#str_02670`. Affected: alphalabs3 (crane left), caverns1 (crane, broken lift), commoutside (lift), delta1 (`reactor_startup`, hologram), delta2a (cages), delta2b (analyzer), delta3 (decontamination doors, all three teleporters), delta5 (vent ladder), mc_underground (cranes, bridge), monorail (turret). comm1's `trigger_relay_323` `call` has the same fault. PLAN's crane and lift tests called the script functions directly, which hid this. Read from the button to `FindFunction`; nobody pressed a panel. | checked; game? only for where it translates (key at load, or name at use) |
| 2 | `MapLoader.cs:803-826`, `Doom3MapItem.cs` | **Loose weapon and ammo pickups drop their targets.** 25 pickups in the base campaign have targets (24 loose, 1 bound): alphalabs1's grenades (`trigger_relay_150`), hell1's Soul Cube, chaingun, plasma gun and BFG, delta2a's rocket launcher, delta2b's plasma gun, the 8 cell packs that feed hellhole's `trigger_count_2`. Only `Doom3Item` fires targets. `triggerFirst` (128 pickups) is ignored too, which PLAN already lists. | checked |
| 3 | `Doom3LevelChange.cs:285-288` | **After a level change, Sandbox's "clean up everything" deletes the new map.** Sandbox's `CleanupSystem` records its baseline only when a scene loads. The next map loads under the same MapInstance object, so its top objects count as spawned since the baseline and are destroyed on the host and clients. Fix: capture the baseline again once the map is in, without players' props. | checked by reading both sides |
| 4 | `Doom3SaveState.cs:290`, `Doom3SkillFilter.cs` | **Raising `doom3_skill` during a map breaks the next save of that map.** The save holds the skill at save time, and loading filters the map by it. Entities that spawned at the lower skill are recorded but no longer there, so `PrepareMap` throws and the map starts over. Fix: save the skill the map was filtered at. | checked |
| 5 | `Doom3LevelChange.cs`, `Doom3EntitySync.cs:613` | **During a level change, clients stand at their old coordinates in the host's new map** until they finish loading, and the host's triggers, items, hurt volumes and air act on them. alphalabs4 to enpro is lethal: 23 of 156 sampled spots fall in a 1000-damage trigger. Fix: ignore a player on the host until its owner says it was placed. | missing guard checked in triggers and items; overlap counts reported |

## 2. Visible in normal play

| # | Where | Finding | |
|---|---|---|---|
| 6 | `MapLoader.cs:1904`, `Doom3EntityEvents.cs:161,246` | **A light that a script binds keeps lighting from where the map placed it.** Only lights with a `bind` key or an image matrix get a record that follows them. 12 shipped lights are affected, among them enpro's tunnel and rod lights, commoutside's `lift_light1`, recycling2's warning lights. | checked (list and count reported) |
| 7 | `Doom3EntitySync.cs:408` | **Rotaters bound by a script stay behind on clients.** hell1's script binds `rock13`..`rock20` (`func_rotating`) to `$cageroom_mover` and sends it up 5000 units; the sync leaves rotaters out completely. | checked |
| 8 | `Doom3EntityEvents.cs:161` | **alphalabs3's crane holding a barrel.** The barrel is a network object and the crane isn't, so on clients the parent isn't found and the barrel lands at its crane-relative offset near the map's origin. On the host nothing stops its physics. | checked in code; result likely |
| 9 | `Doom3Light.cs:985` | **Only a light material's first stage is ever used.** 61 lights lose a second, always-on stage. `lights/squarelight_breakable` switches to a second, sound-driven stage when parm 7 is set, so a broken one goes black. Lights take no damage in the mount yet, so today that reaches only the 38 with a `break` key and 3 that start with parm 7 set; once they can be shot, all 449 with that material. | code and material checked, counts reported; game? for the look |
| 10 | `ScriptRuntime.Natives.cs` | **`sys.fadeOut`/`sys.fadeIn` aren't there.** Monorail's crash swaps the train, doors and track in plain view. RoE's `setAnimation` (generators, erebus1-4) isn't there either and isn't planned. The `$player1` item and weapon events are in the Phase 4 plan. | checked |
| 11 | `MapLoader.cs:1776`, `1455` | **Unbatched models cast shadows though all their materials are `noShadows`**: e.g. the cage around 36 lights, shadowed by its own fixture. About 342 entities. | checked (counts reported) |
| 12 | `Doom3Vitals.cs:148` | **Nightmare's drain catches up in a burst.** The due time stands still at 25 health or less, so after healing the player loses 5 per update until it has caught up. The reviewer's disassembly (base 0x100709d3) sets the next take from now. Fix: `= now + HealthTakeMs`. | code checked, disassembly reported |
| 13 | `Doom3Powers.cs:253` | **Saving during berserk makes the speed boost stick**: the boosted `WalkSpeed`/`RunSpeed` are saved and boosted again on load. | code checked, save path reported |
| 14 | `Doom3Weapon.cs:1433-1460` | **A late joiner doesn't see a flashlight that is already on.** Its state is only ever broadcast. Found by two reviewers; also in the 2026-12-18 review. | checked |
| 15 | `Doom3Weapon.cs:484`, `1166` | **NPCs with Doom 3 weapons**: they never reload (`CanReload` is always false), so they fire one clip and stop. Their fists and chainsaw do nothing to players (`MeleeStrike` wants a player holder). | checked |
| 16 | `Doom3Projectile.cs:827` | **Hand grenades burst on Sandbox props and chairs** instead of bouncing, as anything `IDamageable` counts as an actor. `BerserkScale` just below has a different rule, which doubles damage to barrels. | checked; game? for moveables |
| 17 | `Decls.cs:449-472` | **`fx` and `sound` decls in def files aren't read.** RoE's hell map has 36 `fx/maledict_asteroid*` entities whose fx are only in a def file. 19 sound shaders are lost too, all for NPCs that aren't in yet. | fx checked, sounds reported |
| 18 | `Decls.cs:567` | **A file's last decl is lost if its closing brace is missing.** Three shipped files: `mc1_berneche.pda` (its audio log can't be played), `erebus5_gibson.pda` (an email), `hellportal.fx` (unused). | checked; game? |
| 19 | `GuiInstance.cs:179` | **Commands that a GUI's timeline gives wait for the next cursor move or click.** A player who holds still delays them (caverns1's crane stop, RoE's generators). Also in the 2026-12-18 review. | checked |
| 20 | `Doom3Hud.cs:264`, `Doom3Pda.cs:166` | **HUD notices and the PDA skip their opening animation** after a pause: the event runs on the clock of the last tick. Fix: tick first. | checked |
| 21 | `Doom3SoundEmitter.cs:549` | **Emitter sounds get the engine's Doppler shift**, music and global voices included, and then drift and are re-seeked. Fix: `DopplerScale = 0`. | checked in code; not heard |
| 22 | `ParticleSim.cs:474` | **Culling boxes of aimed particles are wrong**: a negative start speed shrinks the box, a trail time of 0 adds nothing. RoE's `maledict_death_pointsoflight` gets about -168. Effects vanish while still on screen. | formula checked, effect reported |
| 23 | `ResurrectionOfEvilMount.cs:37` | **RoE and Doom 3 can end up with separate ammo**, if Doom 3 is enabled but not yet indexed when a RoE weapon prefab is made. | code checked, engine side reported |
| 24 | `IdTech4Mount.cs:455`, `611` | **A player without Doom 3 in a game that uses its weapons gets exceptions** for each projectile and impact: the mount object exists, but `Decls` is null. The same after an unmount with a map open. | checked |

## 3. What the host trusts

A modified client is needed for all of these. Read against the engine's RPC checks: without a flag anyone may call, and `OwnerOnly` checks the caller, never the arguments. Checked unless noted.

- **`HostLaunch`** (`Doom3Weapon.cs:1117`): any projectile, origin, power and velocity; only the count is capped (64). **`HostRadiusDamage`** (`:1240`): any damage def. **`HostLaunchPowerup`** (`Doom3Weapon.Script.cs:522`): any powerup for any time, from any weapon. **`HostLoadClip`** (`:327`): fills the clip for nothing (reported). `HostLaunchDetached` already does the right checks; reuse them.
- **`OwnerRequestSwitch`** (`Doom3Weapon.Script.cs:390`) has no flag: anyone can switch another player's weapon. Add `HostOnly`.
- **`BroadcastExplode`** (`Doom3Projectile.cs:925`) has no flag: anyone can turn a live projectile into a dud. The other projectile and weapon broadcasts are open too, for cosmetics only.
- **`RequestSync`** (`Doom3Entity.cs:570`) has no rate limit; each call makes the host write the whole map state.
- Reported: `MeleeStrike` has no rate check; `HostSpawnedEvent` "origin" isn't checked; `name`/`value` of client GUI events are stored and rebroadcast as they are.

## 4. Smaller or latent (reported unless marked)

- **Sync protocol:** one record that throws drops the rest of a reliable message, with no request for the state again (checked, `Doom3EntitySync.cs:1541`); `Follow` can match a map without having that load's full state; `switching` can stay set after a failed load; the host scans and writes every entity each fixed update even when alone.
- **Two Doom 3 maps in one scene:** `$name` in a map's own threads finds the first map's entity, as `thread.Owner` isn't used (checked, `Doom3ScriptSystem.cs:1407`); saves throw or replace the other map's threads.
- **`sys.getcvar( "g_skill" )` gives ""** (checked); erebus3's orbs always use the harder timing.
- **One failing fx stops all later fx** each frame, and a failing weapon runtime stops all weapons (checked, `Doom3ScriptSystem.cs:1205`, `838`). A weapon whose script frame throws can't be switched away from (checked, `:883`).
- **State left over:** `LocalAirPercent`/`LocalAirless` after leaving a server (checked); a rejoining player's saved air across a level change (checked); entity names of earlier maps; `farUpdates`, which delays a later sound's start (checked).
- **After a remount** these keep old content: `LiveMaterial.sharedByMount`, `Doom3ParticleDraw.bounds`, the BFG pools, `Doom3Holds` caches, `pendingAnims`, `handTurns`, `idleViewJoints`.
- **GUIs:** `setGui` on a focused GUI leaves the new one inactive; a looping video freezes when the clock goes back; about 128 focus changes push clicks out of a late joiner's history.
- **Other:** `Doom3Damageable.cs:320` uses the contact's speed, not the moveable's own; game time in `float` milliseconds gets coarse after about 5 hours; three `monster_zombie_security` sound lines with backslashes are skipped (checked); skins pair tokens across lines (three unused skins).
- **Mirror:** `KNOWN_DEFICIENCIES.md` still lists the PDA, weapon screens, BFG beams and saves as missing. Its folder can't be removed as its comment says: `Doom3Position` and `Doom3CameraTrack` use its helpers (checked).

**Performance, none of it measured:** `Decls` reads and tokenizes every material and particle file twice at mount; each waiting script thread is polled again before every running one, with an array allocated per poll; heat haze copies the frame on every camera whenever a map has any; sound files are fully decoded on the main thread at first use; `ParmsAt` allocates per emitter per frame.

## 5. Root causes worth fixing once

1. **"Who moves this" is decided at load, and scripts change it later.** Findings 6, 7 and 8. One "motion owner changed" path, called by bind, bindToJoint, bindPosition and unbind, would cover lights, rotaters and props.
2. **The same decision made in several places, which then drifted:** shadow casting (five places, two wrong), pickups (three paths, one fires targets), what an actor is (two rules), decl types per folder (one table would fix 17 and the double read), setting up a light's record (about seven copies).
3. **GUIs have no single way in.** Findings 19, 20 and the `setGui` one are callers that forget to tick or to take commands. One entry that ticks, runs the event and returns every waiting command would end that.
4. **"The mount object exists" is used as "its data is loaded"** (23, 24). One accessor that gives null unless `Decls` is there.
5. **No single "this player has arrived".** Holds, restore holds, `IsChanging` and `arriving` each cover part of it (5).
6. **File size:** `Doom3EntitySync` (2,135 lines), `MapLoader` (2,096), `Doom3Weapon` (1,632 plus 14 partials) and `Doom3ScriptSystem` (1,473) each do several jobs. Clocks, lights and entity behaviours would split out cleanly. This matters for the upstream submission more than for play.

## 6. The 2026-12-18 review: what's left

- **Group 1** was fixed then. Nothing in this review contradicts those fixes.
- **Found again independently, so still open:** GUI commands from ticks, the late joiner's flashlight, the owner RPCs, the open broadcasts, `RequestSync`, rotaters left out of the sync, `setGui` while focused, backslash sound paths, statics after a remount, decls read twice.
- **Not found again, but still in the code (checked):** model decls ignore `remove <anim>` (`Decls.cs:50-81`); `animDone` treats a cycle as done for weapons but never for the torso; any compiler exception other than `ScriptCompileException` compiles all scripts again on every use (`IdTech4Mount.cs:302`).
- **Half settled:** same-priority operators grouping to the right comes from the exe for material expressions, per the project's notes. For GUI expressions (`GuiExpression.cs:141`, a separate parser) it's only said to be "as in materials": game?
- The rest of its sections 2 to 5 wasn't gone through one by one.

## What held up

The script compiler, VM and its saved state; `SetNetworkModes` and map release; the C# to shader contract; portal floods and culling signs; binary decoders; ammo accounting through switches and interrupted reloads; grabber restore; pickups by two players at once; barrel chains; restore checks before anything is applied; GUI clicks from two players; the idle rule (no system does real work without Doom 3 content); the mirror, which does nothing unless switched on.

## Coverage

Every file in the 182-file list was assigned to exactly one reviewer, and each reported reading all of its files in full. Not covered: anything at run time, multiplayer with real clients, frame time and memory, dedicated servers, and the comments' exe addresses, which were taken as given.
