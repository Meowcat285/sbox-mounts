# Package 3c research: keeping the Doom 3 mount's state in Sandbox saves

2026-12-19. Reading only. Nothing was built, run or changed.

- sbox-mounts read at `0e6480b82275a2c791b92a111778502f48c410b5` (`idtech4`, clean when read and when checked again before writing).
- sbox-public read at `c29614d8276d6ed94a56c93038d2b43513e7090a`.

**[R]** = read in the code. **[I]** = inferred from what was read, not run. **[T]** = needs a test in s&box.

Path prefixes:
- `SB/` = `C:\Users\Meowcat285\Projects\git\sbox-public\game\addons\sandbox\Code\`
- `EN/` = `C:\Users\Meowcat285\Projects\git\sbox-public\engine\Sandbox.Engine\`
- `D3/` = `C:\Users\Meowcat285\Documents\S&box Projects\sbox-mounts\IdTech4\Code\`
- `GS/` = `C:\Users\Meowcat285\Documents\S&box Projects\sbox-mounts\GoldSrc\Code\`

---

## 1. Sandbox's save system

`SB/Save/SaveSystem.cs`: `internal sealed class SaveSystem : GameObjectSystem<SaveSystem>, ISceneLoadingEvents` (10), file version 2 (12).

### What starts it

- [R] The spawn menu's saves page (`SB/UI/SpawnMenu/SaveMenu.razor`, `Saves/SavesPage.cs`). Host only. My search found no console command and no autosave.
- [R] Load is host only and only for the active scene (`CanLoad`, 230).
- [R] Files: `FileSystem.Data`, `saves/<yyyy-MM-dd-HH-mm-ss>-<guid>.sav` plus `.thumb.png`. Workshop saves (`world.sav`) load only on the same map (326-328).

### What is written

Order (135-215): `BeforeSave` event (155), baseline from the scene files (157), live scene as JSON (164, 660-689), the difference between them (172), write (204), `AfterSave` (213).

Fields (183-195):

| Field | Content |
|---|---|
| `Version`, `Map`, `SceneId`, `SceneSources` | `Map` is the live `MapInstance.MapName` of the one with `UseMapFromLaunch` (229) |
| `Patch` | difference between the live scene and its scene files |
| `SceneProperties` | scene-level properties that differ, including `[Property]` members of `GameObjectSystem`s |
| `Metadata` | string to string, from `SetMetadata` / `GetMetadata` (45, 56) |
| `NetworkOwnership` | object guid to SteamID (730) |
| `SyncState` | `[Sync]` members without `[Property]`, by component guid (792-857) |
| `RequiredPackages` | cloud packages |

### What is skipped

- [R] `DontDestroyOnLoad` roots (669).
- [R] An object with `GameObjectFlags.NotSaved`, with everything under it (`EN/Scene/GameObject/GameObject.Serialize.cs` 97-120). The check is per object. `NetworkMode.Never` and `NotNetworked` only matter for the network, **not for the file**.
- [R] Map objects: `MapInstance` flags each root of the map's scene `NotSaved` (`EN/Scene/Components/Map/MapInstance.cs` 401). An object put under the MapInstance any other way isn't flagged (see section 3, defect 1).
- [R] `SyncState` does include `NotSaved` objects. Only what `TypeLibrary` exposes is seen. Private engine members without `[Expose]` aren't (`engine/Sandbox.Reflection/TypeLibrary/TypeDescription.cs` 263-396; the hook in `EN/Game/Game/Game.Local.cs` 26 only adds RPCs).

### Load (261-395)

1. Version check (300-306), scene files found, packages mounted (319), the saved scene rebuilt from baseline and patch (324).
2. `BeforeLoad` event (334).
3. `TryRestoreInPlace` (401-481), used only when all of these hold:
   - nobody else is connected
   - same scene files, and the launch map is loaded
   - the MapInstance object's saved JSON **equals its JSON now** (413-415)
   - scene properties are equal

   The MapInstance and all its children then stay as they are. Other saved roots are destroyed and made again.
4. Otherwise a full load: loading screen RPC (350), 50 ms, `LaunchArguments.Map = savedMap` (357), `Game.ChangeScene` (365).
5. Metadata (379), SyncState (385), ownership by SteamID (390), `AfterLoad` event (393).

[I] On a full load `AfterLoad` comes **before the map's objects exist**. `Game.ChangeScene` returns with loading still running in the background (`EN/Game/Game/Game.Scene.cs` 66-115) and `MapInstance.OnLoad` is an async loading task (`MapInstance.cs` 136). There is no Sandbox event after the map is there. `MapInstance.IsLoaded` / `OnMapLoaded`, or the worldspawn's own `OnStart`, are the signals.

### Map identity after an in-place level change

[R] The save records the **live** `MapName` and loads that map (229, 994-1030, 357). `Doom3LevelChange` sets `MapName`, so a save made on the second map goes back to the second map. No change to the level change is needed. [T] once.

### Clients

[R] On a full load each client destroys its scene, mounts the map, asks for a snapshot, and gets it once the host has finished loading (`EN/Scene/Networking/SceneNetworkSystem.cs` 124-165, 407-515). An in-place restore never happens with clients connected.

### Hooks for outside code

- [R] `Global.ISaveEvents` (`SB/Save/ISaveEvents.cs`) and `Global.SetSaveData` / `GetSaveData` are public, but a mount can't name them without a reference.
- [R] Reachable without a reference:
  - `TypeLibrary.GetType( "Sandbox.SaveSystem" )`, then `GetMethod( "Save" / "Load" / "SetMetadata" )` and `GetPropertyValue`, as GoldSrc does
  - a component on a saved object whose `[Property]` getter is read while the scene is serialized
- There is **no before-save event a mount can receive**. The getter is the only timely hook.

### Limits

- [R] No size limit in the code. The version must match exactly.
- [I] `JsonNode.Parse` with default options has a nesting limit of 64, so deep state should be stored as one string.

---

## 2. What GoldSrc does

`GS/Components/MapState.Checkpoint.cs`:

- **Carrier:** `CheckpointLoader` (304), a component added at run time to the MapInstance's own object (27-28). That object is saved, so the component is.
- **Write:** its `[Property, Hide] string MapSnapshot` (320-325). The getter captures the map while the scene is serialized; the setter keeps the text as `_pending`.
- **Read:** `OnFixedUpdate` (327-343) waits for `MapInstance.IsLoaded` and a `MapState`, then restores once. Older saves used metadata `goldsrc.map`.
- **Reaching SaveSystem:** by type name plus `Scene.RunEvent<ISceneLoadingEvents>` (75-84); `Save` (95) and `Load` (130) through `InvokeWithReturn`.
- **Content:** `SavedEntity` by entity index with optional parts per type (31-57), globals, light patterns, delayed uses, NPCs from another map, player position, eyes and velocity. A map entity missing from the snapshot is removed on restore (241).
- **Checkpoints:** `goldsrc/checkpoints/<map>.sav`. Solo only (13). The player's death loads it (136-139).
- **Level transitions:** `CampaignTransition.cs` writes a recovery save `goldsrc/checkpoints/changelevel.sav`, and restores after the next map has loaded and started. A multiplayer change is `Game.Load( ..., keepClients: true )` (`ChangeLevel.cs`, about 53-58).
- **Multiplayer:** capture and restore run on the host. Checkpoints don't exist with two players.

[R] No other mount has a save hook.

[I] Two side effects:
- If the live snapshot differs from the saved one, the in-place path fails and the map is rebuilt, which is what we want. **If they're equal, the saved MapInstance is skipped (`SaveSystem.cs`, `TryRestoreInPlace`) and the setter is never called**, while players and their weapons are still made again. GoldSrc gets away with it as its text holds the player's place and view; see the carrier rules in section 6.
- The getter also runs at `TryRestoreInPlace`, when Sandbox takes its cleanup baseline, and for client snapshots unless the component is `NotNetworked`. GoldSrc doesn't set that flag.

---

## 3. What happens to a Doom 3 map and weapons today

### In the file

- [R] The MapInstance (with the map's name), players, things spawned from the menu. Not the map's objects.
- [R] No VM, clock, entity, `Doom3Progression` or level trigger state.

### On load

| Case | Result [I] |
|---|---|
| Solo, the same map loaded now, and the MapInstance's JSON equal to the saved one | In place. The Doom 3 map **stays as it is at load time**. Doors, scripts, taken items and progression aren't rewound; the players are. |
| Anything else (other map, new session, a client connected) | The map is built fresh, its start scripts run again and every item is back, while players return to their saved places. Progression and level triggers start empty (the scene's systems are new). |

### Defects found

1. **Some Doom 3 objects are in the save file.** [R] Three kinds have no `NotSaved` flag on a path to the scene's root:
   - entities made at run time on a map: `Doom3Spawner.Build` sets `NetworkMode.Never` and the map parent, no flag (`D3/Components/Doom3Spawner.cs` 192-196)
   - entities a script unbinds: `D3/Components/Doom3EntityEvents.cs` 225-235; as children they had no flag of their own
   - entities made at run time with no Doom 3 map (a weapon's spawn on an s&box map): roots of the scene

   What follows:
   - [I] If one of the first two has moved, appeared or gone since the save, the MapInstance's JSON differs, which forces the full load. This is why the same save can behave in two ways.
   - [I] On that load they are made from the file first. `MapInstance` then empties itself before it builds the map: `LoadMapAsync` calls `UnloadMap` (`MapInstance.cs` 233), which destroys every child that isn't an active network object (174-190). So lasting duplicates are **not** expected. But they exist for a moment with a real `Number`, and `Doom3EntitySync.Register` (395-413) records a spawn place once per number, so the real entity could inherit the wrong one. [T]
   - [I] The third kind isn't under the MapInstance. It stays, unknown to `Doom3Spawner.live`.

   Flagging all three is a small fix and should come first.
2. **Reserve ammo isn't in the save, for any weapon.** [R] The engine keeps it in `[Sync] private NetDictionary<string,int> Ammo` (`EN/Scene/Components/Game/Inventory/BaseInventoryComponent.Ammo.cs` 15). It isn't a `[Property]`, so it isn't in `Patch`, and it's private without `[Expose]`, so it isn't in `SyncState`. `PlayerInventory` doesn't override the pool, and nothing in Sandbox's code writes ammo to the metadata (only the loadout list uses it). [I] So it comes back as what the weapons give when picked up.
3. **Clips are lost.** [R] `Clip1` is in `SyncState`, but `PlayerLoadout` then destroys all weapons on `AfterLoad` and gives new ones from a list of prefab paths (`SB/Player/PlayerLoadout.cs`, `SerializeLoadout` and `ReplaceLoadoutAsync`). [I] Doom 3 weapons come back with what their prefab gives on a first pickup.
4. **A weapon taken from the map isn't in the player's JSON.** [R] An unbound pickup is a map root, so it has `NotSaved`, and nothing in the engine's inventory code or the mount clears it. [I] It still comes back through the loadout list, as its prefab source survives (`SceneLoader.cs` 59 serializes with default options, which keep prefab links). [T]
5. **The grabber's filter object** (`D3/Components/Doom3Weapon.Grabber.cs` 341) has no `NotSaved` flag. [I] If a save is made while the grabber holds something, it's left behind as a disabled object. Minor.
6. **A map played directly as the scene** (from the editor): the save fails if no tracked scene source is found (149). Not a case to support.

---

## 4. The mount's state

Legend for "Keep?": **save** = must be in the file, **derive** = worked out again, **drop** = let go.

### Clock

| State | Where | Keep? | Notes |
|---|---|---|---|
| `frame`, `time`, `accumulated` | `D3/Components/Doom3ScriptSystem.cs` 146-147 | **save** `frame` | Everything else is absolute against it: thread due times, posted events, mover stages, fades, sound starts, fx, rotaters, shader parm 4. Restore the clock rather than shifting them all. |
| Setting it | `SetFrame` (961) | | Returns at once on the host (`Runs`). Needs a host setter. |
| `weaponFrame` | 712 | drop | Weapons start over. |
| Scene time (`Time.Now`) | engine | | Anything kept in scene time must be saved as time left, as `Doom3Powers.Ends` (110). |

### Script VM (map runtimes)

All plain data except where noted. `Doom3ScriptSystem.cs` 103 holds one runtime per mount.

| State | Where | How to name it in a file |
|---|---|---|
| Globals | `Script/ScriptRuntime.cs` 69 | by global name; values by type |
| Threads: number, name, cause, wait kind, due, order, waited entity or thread, spawn args, stack, frames | `Script/ScriptThread.cs` | function by full name plus a hash of its code; program counter by index |
| `nextThread`, `scheduled`, `Frame`, `lastRunFrame` | `ScriptRuntime.cs` 101, 163, 75 | numbers; needed for the same run order |
| Values | `Script/ScriptValue.cs` | floats, string, or entity reference |
| Entity references | `ScriptEntity` | map entity by `Doom3Entity.Number`, or null. [R] Map runtimes only ever hold a `Doom3Entity`'s (124); the mount has no script entity for a player there. The other kinds made in the code all belong to weapon scripts. A removed entity that a thread still holds needs a placeholder, as scripts compare by reference. |
| Object fields | `ScriptEntity.Fields` | by field name with the object type's name |
| Signals | `ScriptEntity.signals` (51) | signal, thread number, function name |
| Thread `Owner` | | the worldspawn, or none |
| Random numbers | `ScriptRuntime.Natives.cs` 9, 150-151 | `System.Random`, which can't be written out. **Drop** and go on with a new one. |
| `RunLater` entries | `ScriptRuntime.cs` 374 | a closure; only one caller (`Doom3EntityEvents.cs` 127, `entity.Remove`) |

All of it: **save**. What's hard:
- **There is no identity check for the compiled program.** No hash or version exists. A change to the mount's compiler moves instruction positions, so an old save could resume in the wrong place. Use a hash per function that's on a saved stack.
- **The state must be taken between game frames.** Within one, `executing`, `redirectFunction` and nested runs are live. The menu's save is outside a frame [I]. A checkpoint asked for by a script or trigger must wait until the frame ends.
- Weapon scripts run in separate runtimes on the owner's machine (633). **Drop** them; the weapon is raised again.
- `sentGlobals` / `receivedGlobals` (644): derive.

### Posted events

`Doom3ScriptSystem.posted` (158): `Due`, `Order`, `Owner`, `Tag` and an `Action` closure. **Save**, but a closure can't be written to a file. Every caller in the code today:

| Caller | What it needs to be named by |
|---|---|
| `Doom3Elevator.cs` 90, 175, 193, 208, 296 | event name; a floor for `gotoFloor` |
| `Doom3Entity.cs` 412 | `init_velocity`; velocity can be read from keys again |
| `Doom3LevelChange.cs` 159 | trigger name |
| `Doom3Speaker.cs` 50 | `timer` |
| `Doom3Target.cs` 47, 59 | `remove` with its targets (from keys); `remove` |
| `Doom3Trigger.cs` 206, 224, 253, 293, 300, 321 | `triggerAction` with an activator; `remove`; count trigger with an activator; `timer` |

Ten or so event names, with at most a number or an entity. The change is small and doesn't alter behavior: the owner gets "run this named event" with one argument. An activator is a map entity (by number) or a player (by SteamID; the saved object's guid may also do).

### Entities

| State | Where | Keep? | Notes |
|---|---|---|---|
| Identity | `Doom3Entity.Number` (43), place in the `.map` file | | Stable between builds. Object guids aren't known to be. |
| Placement, bind master, joint bind | transform, parent | **save** | as `Doom3EntitySync.Placement` |
| Hidden, keys set at run time, model from `setModel` | sync's `Tracked` (193, 217, 207) | **save** | |
| Removed | `Tracked.Removed` | **save** | numbers |
| Spawned at run time | `Doom3Spawner.live` (48): number, keys | **save** | plus `nextNumber` (49). Must be built with the **same number**. |
| `SpawnTime` | `Doom3Entity` 70 | save for the worldspawn | |
| `constructed`, `resolvedTargets` | 139, 98 | save / derive | `constructed` so that `init` doesn't run again |

### Movers, doors, elevators, rotaters

| Owner | State | Keep? |
|---|---|---|
| `Physics/MoverMotion.cs` | `Origin`, `Angles`, both `Extrapolate`s, `Time`, `Speed`, move / accel / decel times, destinations, waits, `lastCommand`, `move`, `rotation`, `stopRotation`, prior motions | **save**. Plain structs; most setters are private, so it needs its own write and read. |
| Spline | points, times, start | save the path entity's number and start values, build from its keys |
| `Doom3Mover` | place last applied | **save** with it. `CatchUp` (197) takes an unexplained move as a teleport. |
| `Doom3Door` | `state`, `wait`, `moveFrom`, `moveStart`, `openedAt`, `nextLockedSound` (87-105), run-time `Locked`, `Toggle`, `UseEnabled`, `Wait` | **save**. Trigger objects and the closed and open places: derive. |
| `Doom3Elevator` | `state`, three floors, `controlsDisabled` (45-48) | **save**. The doors it binds at `State.Init` (121-134) come from placement, so `Init` mustn't run again. |
| `Doom3Rotating` | `on`, `turned`, `turnedAt` (430-433) | **save**; `SetState` (478) works as it is |

### Triggers, targets, speakers

- `Doom3Trigger`: `Touchable`, `waitingForFirst`, `nextTriggerTime`. **Save.** Who's touching it: derive, as it looks each tick.
- `Doom3CountTrigger`: `count`, `spent`. `Doom3TimerTrigger`: `on`, `started`. `Doom3TouchTrigger` and `Doom3Activator`: `On`. **Save.**
- `Doom3Speaker`: `timerOn`. **Save.** Its `OnStart` posts a timer, which the restore has to replace.
- `Doom3Target`: nothing of its own. Its effects are in keys, parms, lights and level triggers.

### Looks and sound

| Owner | Covered by existing `Write` | Left out |
|---|---|---|
| `Doom3Light` (1068) | level, base color, parms, fade, broken, shader, radius | `triggerCount` (54) |
| `Doom3ShaderParms` (280) | parms, fade | nothing found |
| `Doom3SoundEmitter` (615) | slots with shader, file, start, parms, fade | nothing needed |
| `Doom3Fx` (221) | start, kill time, delays | random state (41), re-activation wait if outside those |
| `Doom3Gui` (728) | file, state values, last 256 events | window timing, running transitions, variables set by its own scripts beyond 256 events |
| Global shader parms (845) | all | |
| Particles | | drop; they run from parm 4 and the clock |
| Brass, smoke, decals, wounds | | drop |

GUIs are the weakest part. Replaying history at load runs each `onTime` from the moment of the load, so a half-finished sequence starts over. A complete save of `GuiWindow` (variables, `timelineStart`, `transitions`) is possible, as it's plain data apart from expression links, but it's separate work.

### Physics props and pickups

- Props that roll are network objects and have a `Number`. The late-joiner state skips them because the engine sends them. A save needs place, velocity, angular velocity and whether they're asleep. **Save.**
- **Unbound pickups have no `Doom3Entity` and no number.** [R] `D3/Resource/MapLoader.cs` (about 795-806) only calls `AddInfo` for those bound, hidden or made at run time. Nothing today can say "item 412 was taken". `MapBuilder` has to stamp each with its entity number, without making it a script entity. Then: present or taken, and its place. **Save.**

### Players, weapons, session

| State | Where | Keep? |
|---|---|---|
| Health, place | Sandbox's player | Sandbox does it |
| Clip per weapon, reserve per ammo type | engine, see section 3 | **save** by SteamID, weapon `Definition`, ammo resource path |
| Weapon in hand | inventory | **save** the definition; Sandbox picks the "best" otherwise |
| Powers | `Doom3Powers.owned` (92), `Ends` in scene time | **save** as seconds left, or drop (question for the user) |
| Soul cube pool | `Doom3SoulCube.pools` (34) | **save** amount, time left |
| PDAs, videos, emails, objectives | `Doom3Progression` | **save**. `Write` (95) gives one string already. `Read` (100) refuses on the host. |
| PDA screen (viewed, selections) | `Doom3Pda` 77-80, per machine | drop |
| Level triggers | `Doom3LevelChange.levelTriggers` (66) | **save** |
| A level change in progress | 42-57 | don't save during one |
| Projectiles in flight, held object | `NotSaved`; `GrabbedObject` | drop. The player would notice a missing rocket; rare. |

### What can be reused from `Doom3EntitySync`

`SendState` (1139) already writes: the clock, spawned entities with keys, removed ones, placement and bind master, keys, hidden, model, rotaters, lights, parms, spawn time, sounds, fx, global parms, GUI histories.

**It leaves out:** the VM, posted events, mover stages, doors, elevators, triggers, speakers, physics props, pickups, players and weapons, progression (sent apart), level triggers.

**The writers can be reused. The readers can't as they are, because they were made for a client:**
- `Receive` (1304) returns on the host.
- `Doom3Fx.Read` returns on the host.
- `Doom3SoundEmitter.Read` sets `fromHost` (641).
- `Doom3Light.Read` and `Doom3ShaderParms.Read` don't set `Changed`, so a client that joins after the load wouldn't be sent them.
- `ReadHistory` (750) doesn't fill the host's own history, with the same result.
- `Tracked.Removed`, `Hidden`, `SetKeys`, `Model` and `Doom3Spawner.live` have to be filled in too.

So the restore needs host entry points that go through the same paths as a script's change. "A client joins after a load" has to be a landing test.

---

## 5. What the original game does

The task limits this to shipped files and the repo's docs, and limits searching to the two folders. The game's install folder is outside them, so I used the repo only and added nothing from memory.

**Established in the repo:**
- Carried to the next map (not a save): health, armor, ammo, weapons, weapon in hand, items, PDAs, videos, emails, level triggers. Powerups end and stamina isn't kept. Base keeps no clips; Resurrection of Evil does (`IdTech4/PLAN.md` 4757-4759).
- Globals and threads reset at a map change (`Doom3ScriptSystem.cs`, remarks on `MapGone`).
- Savegames keep GUI window state, at least a window's cursor byte (`D3/Gui/GuiWindow.cs` 281-284, from Doom3.exe).

**Not established anywhere in the repo:**
- whether threads, waits, movers mid-move, fx and sounds continue exactly after a load
- whether clips and powerups are in a savegame
- when the game saves by itself, and whether it has checkpoints inside a map

**Runs that would settle it** (dhewm3 as a program, not its source): save and load in the middle of a door move, a lift ride, a light fade, a scripted `wait` and a GUI countdown, and compare `doom3-entity-trace`, `doom3-script-trace` and `doom3-player-state` before and after. [T]

**What a player would notice if the mount didn't restore it** (my judgement):
1. The map's intro and scripted events play again, doors they opened are shut. Can block progress.
2. Keycard, PDA and level trigger progress gone. Can block progress.
3. Items back, or ammo wrong.
4. Lifts and doors in the wrong place, the player inside one.
5. Lights, GUIs and looping sounds wrong.
6. A missing rocket, brass or smoke. Unlikely to be noticed.

---

## 6. Designs

The carrier is almost forced, so the choice is really how much to save.

| Carrier | Verdict |
|---|---|
| **Component on the MapInstance's object, string `[Property]`** (GoldSrc's way) | Use this. No reference to Sandbox, travels with any save, forces the full load, also serves 3d. |
| Sandbox metadata through `TypeLibrary` | No before-save event for a mount, and an in-place restore wouldn't rebuild the map. |
| `[Property]` on a mount `GameObjectSystem` | Needs no object, but also goes into client snapshots and scenes saved in the editor. |

Rules for the carrier:
- `ComponentFlags.NotNetworked`, `[Hide]`, added only when Doom 3 content is in the scene (`HasContent`), so idle games get nothing.
- The getter runs in more places than a save. It must be host only, change nothing in the game and never throw. It returns the pending text while a restore waits, null with no content.
- **It must never read the same twice** (a serial that goes up on each read), so that every load is a full load. Otherwise: save, walk around without firing, load, and the text is equal, so the mount is never told and clips are reset. This matters most in 3c1, whose text holds only player state. The cost is that a solo load on the same map always reloads the scene.
- It has to be on the map's object even when only a Doom 3 weapon is in the scene and the map isn't Doom 3's. The player part therefore can't wait for a Doom 3 worldspawn; it starts when the setter has been called.
- The text has a format version, the map, and each part on its own, so a failed part can be reported.

### Design 1: players and session only, map from its start

Saves clips, reserve ammo, weapon in hand, soul cube, powers, progression, level triggers. The map always starts again, with players at its start.

- **Cost:** small.
- **Can't:** continue inside a map. Wouldn't serve 3d beyond "restart the map".
- **Risk:** low. Players are moved from where Sandbox put them, which may surprise someone who saved a build.

### Design 2: design 1 plus entity state, scripts not saved

- **Cost:** medium. Most of the late-joiner state is there.
- **Can't:** continue scripts. Either the start scripts run again over a half-played map, or none run and waiting sequences never finish.
- **Risk:** high. Maps can be left impossible to finish, in ways that differ per map. Not worth shipping by itself.

### Design 3: everything, VM included (my pick)

On load the map is built, its start scripts are held back, and the clock, entities, VM and posted events are put in place before the first game frame.

- **Cost:** the most work. The VM is already plain data, and the posted events are about ten names.
- **Can't:** save projectiles or weapon scripts mid-action. GUIs resume only roughly at first. Saves may not survive every mount update.
- **Risk:** a missed piece of state shows up as an odd bug on one map. A save, load, save comparison finds most of these.

**Why this one:** what matters most to a player is that the map can still be finished, and in Doom 3 that depends on the scripts. Design 2 costs most of design 3 without that. Design 1 is the first step of design 3 and can be used while the rest is made.

### How the restore would run

1. The component's setter keeps the text. [I] It's set before the map starts loading, as properties are set when the scene's callback batch ends.
2. The worldspawn's host `OnStart` (`Doom3Entity.cs` 217-239) sees pending text for **this** map. It starts a new map load for clients as now, but skips `StartMap` and the level triggers that `MapStarted` activates.
3. Game frames are held until every entity's `OnStart` has run. Those post timers and elevator events.
4. Then, in order: clock, spawned entities, removals and taken items, keys, placement and binds, movers and the rest, lights and parms, sounds, fx, GUIs, VM, and finally the posted list, replaced as a whole.
5. Frames go on. Clients ask for the state as they do now.
6. Player state is applied apart, when Sandbox's loadout has given the weapons back. As nothing tells the mount when, set clips and reserve when a weapon is added for a player with pending state, always to absolute values so that doing it twice is harmless.

**If the state can't be used:** another map, ignore it. An unknown format or a changed function on a saved stack: start the map fresh, keep the player part, and log one line saying so.

---

## 7. Packages

| # | Content | How it's tested |
|---|---|---|
| 3c1 | Flag spawned and unbound entities `NotSaved` (defect 1, all three kinds) and the grabber filter. Carrier component. Player and session part. | Save on comm1 after its pipes have spawned: none of them in the file, and the load is clean. Ammo and clips the same before and after, solo and with a client. **Worth shipping alone.** |
| 3c2 | Posted events by name instead of closures. No change in behavior. | Existing entity and script traces are the same before and after. |
| 3c3 | VM write and read, function hashes. | Offline: run the 162 probe scripts, save and restore into a new runtime at every frame, compare output with an uninterrupted run. No editor needed. Scripts that use `sys.random` need a seeded generator in the harness. |
| 3c4 | Clock, held start, entity state: placement, binds, removals, spawned, keys, movers, doors, elevators, triggers, speakers, rotaters. Behind a switch that's off, with 3c3 connected. | Save, load, save again before the first frame runs: the two texts match apart from the serial. Load in mid-move of a lift and a door. |
| 3c5 | Numbers for unbound pickups, physics props, lights, parms, sounds, fx, GUI histories. | Same comparison, and by eye on three or four maps. |
| 3c6 | Multiplayer: load with a client connected, a client joining after a load, dedicated host. Switch on. | One host and two clients at most, per the user's limit. |
| 3d | Checkpoints: call `Save` / `Load` through `TypeLibrary` with `doom3/checkpoints/<map>.sav`, after the frame ends. | |

Until 3c6, a load starts the map fresh, with the player part restored. 3c2 and 3c3 can be done in either order. Exact GUI timing, if wanted, is a package after 3c6.

---

## 8. Open questions

**For a test in s&box:**
1. Does the setter really run before the worldspawn's `OnStart` on a full load?
2. Does a weapon taken from the map come back through the loadout (prefab source kept)?
3. When does `PlayerLoadout` finish against the map's load, and how often is a weapon added?
4. Do players fall while the map loads? GoldSrc puts them back by itself.
5. How big is the text on a large map, and how long does the getter take?
6. What does the getter cost at Sandbox's cleanup baseline? It runs there once per map load (`SB/Cleanup/CleanupSystem.cs` 156-202). [I] Cleanup only makes destroyed objects again, so it shouldn't put an old text back.
7. Does a load after an in-place level change go to the second map?
8. Does defect 1 leave anything behind on comm1 (a wrong spawn place, a warning)?

**For dhewm3:** the runs in section 5.

**For the user:**
1. Should an ordinary Sandbox save continue a Doom 3 map where it was, or is "map from the start, players keep their things" enough for now?
2. After a mount update that breaks a save's scripts, is a fresh map with a log line acceptable?
3. Powers: keep the time left, or end them as a level change does?
4. 3d: checkpoints solo only, as in GoldSrc, or with players connected too? A load sends every client through a loading screen.
