# Doom 3 mount: which engine workarounds are still needed

Checked 2026-12-18 by reading source. Nothing was built or run.

- Mount: `refs/heads/idtech4`, commit df41f309.
- Engine and Sandbox game: `C:\Users\Meowcat285\Projects\git\sbox-public` at 15c3d861b (2026-12-18).
- The installed engine is `26.12.18-45a2b2e`, a PR build whose commit isn't in that checkout. "Fixed" and "needed" below mean at 15c3d861b. The installed build could differ.

| Verdict | Count |
|---|---|
| Fixed | 1 |
| Partly fixed, or a better API exists now | 3 |
| Still needed | 15 |
| Can't tell from source | 7 |
| Total | 26 |

Mount paths are under `IdTech4/Code`. Engine paths are under `engine/` unless they start with `game/`. "Not traced" means I didn't look up the date.

Short names in the table: `MapInstance.cs` is `Sandbox.Engine/Scene/Components/Map/MapInstance.cs`, `ResourceLibrary.cs` is `Sandbox.Engine/Resources/ResourceLibrary.cs`, `Scene.*.cs` are in `Sandbox.Engine/Scene/Scene/`, `Rigidbody.cs` is in `Sandbox.Engine/Scene/Components/Collider/`, `Sound.Play.cs` is in `Sandbox.Engine/Systems/Audio/`, `SceneSpriteSystem.cs` is in `Sandbox.Engine/Scene/GameObjectSystems/`, `CameraComponent.cs` is in `Sandbox.Engine/Scene/Components/Camera/`, `PhysicsBodyInternal.cs` is in `Sandbox.Engine/Systems/Physics/`.

## Table

| # | Workaround | Where | Why it exists | Since | Verdict | Evidence |
|---|---|---|---|---|---|---|
| 1 | Material override set and cleared so translucent draws are classed again | `Components/Doom3TranslucentDraws.cs`; also called from Doom3Fx, Doom3Projectile, Doom3Weapon | The renderer doesn't see materials made in code as translucent | 2026-12-03 | Better way exists | `Borealis.Backend/BackendResources.cs:1274` takes `F_TRANSLUCENT` or `F_ADDITIVE_BLEND`, or a compiled `translucent` attribute. The mount's feature is called `F_BLEND` |
| 2 | Textures given as a base level only, decoded up front, never streamed | `Resource/TextureLoader.cs:70` | The engine misread a supplied mip chain | 2026-12-03 | Better API exists | ac8099a3d (2026-12-16) added `WithPixelSource` and `WithMipSource` |
| 3 | Frame copied by the mount for heat haze | `Components/Doom3FrameCopy.cs`, `Components/Doom3ParticleDraw.cs:527` | The engine made no copy for models | 2026-12-03 | Partly fixed | `Borealis/Pipeline/Features/MeshRenderFeature.Lists.cs:145`, `:178`; `Borealis/Pipeline/RenderFrame.cs:342` |
| 4 | Sounds out of range aren't played | `Components/Doom3SoundEmitter.cs:21`, `:406`, `:455` | The mixer took the newest 64 sounds at any distance | 2026-12-05 | Fixed | f8bc5feff (2026-12-09): `Sandbox.Engine/Systems/Audio/MixingThread.cs` ranks by loudness |
| 5 | Weak stand-ins for loaded resources | `Resource/WeakLoader.cs` | The loader keeps a strong reference to its result | Models kept strongly since 2026-12-10 | Still needed | `Sandbox.Mounting/MountedAsset/ResourceLoader.cs`: `_cachedResult` is strong and `InvalidateCachedResult` is internal |
| 6 | Unused maps found and shut down by the mount | `Resource/MapLoader.cs` (`Collect`, `Release`) | The engine keeps mounted scenes | 3a2 | Still needed | `Sandbox.Engine/Game/Mount/SceneLoader.cs` has `LiveScenes` and `OnSceneUnloaded`, but nothing releases a scene by itself. GoldSrc, UnrealEngine2 and Unity only override `OnSceneUnloaded` |
| 7 | Networked objects refreshed after the map loads | `Components/Doom3Entity.cs:228`, `:253` | Clients got default property values | 2026-12-05 | Still needed | `MapInstance` calls `NetworkSpawn()` inside the batch that delays `PostDeserialize`, so live values aren't set when they're sent |
| 8 | Clients told which map to load; map objects are `NetworkMode.Never` | `Components/Doom3EntitySync.cs` | `MapInstance` doesn't sync its map | 2026-12-05 | Still needed | `MapInstance.MapName` is a plain `[Property]`, compared locally in `OnUpdate`; `UnloadMap` keeps Snapshot children on clients |
| 9 | Set-up waits for `OnStart` or the first update | Doom3Light, Doom3ShaderParms, Doom3SoundEmitter | The map is built in a temporary scene, saved and destroyed | Not traced | Still needed | `SceneLoader.Load` still does this |
| 10 | Fog light count kept in a texture row | `Components/Doom3FogLights.cs` | `CommandList` attribute sets are recorded, not immediate | 2026-12-04 | Still needed (by design) | `CommandList.Attributes.cs`: every `Set` adds an entry |
| 11 | `translucent` attribute set on runtime materials | `Resource/MaterialLoader.cs:134-139` | Draw flags read the native attribute | Not traced | Still needed | `Sandbox.Engine/Systems/SceneSystem/SceneObject.Draws.cs` (`GetDraws`) |
| 12 | Spawn points added after a level change | `Components/Doom3LevelChange.cs:179`, `:355` | Sandbox puts players inside each other | 2026-12-18 | Still needed | `game/addons/sandbox/Code/GameLoop/GameManager.cs` leaves `scanRadius` at 0 and falls back to the first seed |
| 13 | Dropped physics time made up for | `Components/Doom3ScriptSystem.cs` | Slow frames lose fixed updates | Not traced | Still needed | `game/addons/sandbox/ProjectSettings/Physics.config:5`: `MaxFixedUpdates` is 2 |
| 14 | Margin on WebSocket message size | `Mirror/Doom3Mirror.cs` | A message that fills the buffer throws | Not traced | Still needed | `Sandbox.Engine/Utility/WebSocket.cs` still throws when the buffer is full and the end comes in a later receive |
| 15 | Filter joints on brass removed by hand | `Components/Doom3Brass.cs:52` | The body doesn't list them | Not traced | Still needed | `PhysicsBodyInternal.AddJoint` skips `PhysicsFilter` |
| 16 | `PlayLocal` turns attenuation off by hand | `Components/Doom3Pda.cs:620` | Sounds without a position are still attenuated | Not traced | Still needed | `Sound.Play.cs` only does it for `soundEvent.UI`. Setting `UI = true` would do the same but may send the sound to the UI mixer |
| 17 | Sprite tags per 1024-unit cell | `Components/Doom3ParticleDraw.cs` (~184) | Sprites are grouped by flags and tags; groups are never freed | Not traced | Still needed | `SceneSpriteSystem.cs` removes only isolated groups. Those are for sprites that aren't opaque and have no billboard, so billboards don't get one |
| 18 | GUI event sent over RPC as an int | `Components/Doom3Gui.cs:490` | The mount's enum isn't in the TypeLibrary | Not traced | Still needed | `Sandbox.Engine/Game/Mount/Directory.cs` enrolls only marked types |
| 19 | Camera frustum cached per frame | `Components/Doom3Light.cs:859` | Every `GetFrustum` call rebuilds it | Not traced | Still needed | `CameraComponent.GetFrustum` (~line 873) makes a projection camera each time |
| 20 | `MotionEnabled = false` set in `OnStart` | `Components/Doom3Entity.cs:223` | The prefab copy lost the flag | Not traced | Can't tell | It's an ordinary `[Property]` (`Rigidbody.cs:287`); the cause of the loss was never found |
| 21 | `NeedsLightProbe` set on runtime materials | `Resource/MaterialLoader.cs:134-139` | Native draw flags | Not traced | Can't tell | Path not followed to the end |
| 22 | Materials set by index, not `MaterialGroup` | `Components/Doom3Weapon.cs:533`, `:585` | Groups gave wrong materials | Not traced | Can't tell | `SceneObject.Draws.cs` matches by material name, first one wins. That could be the cause, not proven |
| 23 | Two-sided shadow casters kept out of aggregates | `Resource/MapBatches.cs` (`Build`) | One made the whole view leave the resident path (~60 MiB/s) | 2026-12-09, 5c74a2eb | Can't tell | No such fall-back found in source. `Borealis.Backend/BackendContext.GpuDriven.cs:399`, `:480` handles two-sided batches, but that code dates from 05421e9d7 (12-05), before the measurement |
| 24 | Mount ConCmds called by reflection in its own editor | Workflow, no mount code | The editor doesn't register them | Not traced | Can't tell | `UpdateConsoleMembers` exists; whether it covers the editor's assembly isn't clear |
| 25 | `isolation: isolate` on GUI blending | `Components/Doom3Gui.cs:380` | Blending was in the wrong colour space | Not traced | Can't tell | No related commit found; needs a picture |
| 26 | Skinned sprites and tubes carry their own vertices | `Resource/ModelLoader.cs:97` | Compute skinning packs normals and tangents | Not traced | Can't tell | Not compared with the current skinning shader |

## Changed in the engine, possibly unnoticed

### Mounted maps now ask for a navmesh

cd9a564c1 (2026-12-16) sets `scene.NavMesh.IsEnabled` and `GenerateLinks` on every mounted scene (`Sandbox.Engine/Game/Mount/SceneLoader.cs:43`). The engine's comment calls it temporary. The mount never touches NavMesh.

A Doom 3 map loaded directly as a scene should now generate one (`Scene.Loading.cs:154`), as should one opened in the editor (`Scene.NavMesh.cs:24`). That costs load time and memory. A map loaded through `MapInstance` shouldn't, because `MapInstance` reads only the lightmap and system settings from the scene properties (`MapInstance.cs:392`, `:426`).

This can distort memory measurements taken in the editor. To settle it, open Mars City 1 in the editor and read `Scene.NavMesh.IsEnabled`, `IsGenerating` and `IsLoaded`. If it's on, `BuildScene` can set `IsEnabled = false`; the engine sets it before the build, but check that it stays off in the saved scene.

### Memory baselines from before 2026-12-16 are out of date

365ab89ae changed model and texture allocation, mount loading and GPU memory trimming. Its message claims flatgrass went from about 5,400 to 3,300 MiB. Compare memory numbers only within one engine build.

### Particle mesh brightness may have been tuned against a double draw

b15316e2e (2026-12-12) fixes custom objects recorded twice a frame. `Doom3ParticleMesh` (`Components/Doom3ParticleDraw.cs:362`) is one. The diff concerns which view slot counts as the camera's own, and doesn't show that the ordinary window view was ever doubled. Test: one additive particle, compared with the dhewm3 reference, plus the draw count in the profiler. Recheck any brightness or cost measured before 12-12.

### Async loads that return null for stand-ins

`ResourceLibrary.LoadAsync<T>` returns null with the warning "Mounted resource ... is not a ..." when the loader gives a stand-in (`ResourceLibrary.cs:1034-1039`). The code is from 2026-11-12, so this is an old gap in the stand-in design. Callers include the thumbnail renderer (`ThumbLoader.Rendering.cs:41`), `Utility.Bitmap.cs:173` and Sandbox's `BuilderMaterials.cs:62`. `Texture.LoadAsync` uses another path. Test: request a thumbnail of a mount texture and apply a mount material with the builder tool, then look for that warning.

### Smaller ones

- b7f081a31 (2026-12-18) changed opaque cutouts and depth feathering in the sprite shader. Compare one smoke and one spark effect.
- `MapInstance.cs:143` now throws `SceneLoadException` when a map fails to load in play. Check what the in-place level change does with a missing map.
- 9fd2bdf97 (`OnAwake` for disabled prefab components), e263665f1 (scripts disabled in map instances) and f09b0ad5a (game systems kept out of prefab builds) may touch weapon prefabs. I read only their messages and file lists.

### Checked and still right

The shader recognises the mount's reflection probes by the packed key 30000. e400e0490 (2026-12-16) changed that code, but `PriorityKey` still gives 30000, and the priority still follows the flags in the buffer (`LightBinnerFeature.EnvMaps.cs:132-140`). The engine's shader struct calls that field unused, so it could be dropped one day. Doom 3 maps would then look brighter. The shader functions the mount calls there still exist.

## Fixed

### 4. Sound culling

The mixer now takes the loudest sounds first and gives unheard sounds no voice, so a distant loop no longer takes a place from a near one. The comment at `Doom3SoundEmitter.cs:21` is out of date.

- **Touches:** the distance tests at lines 406 and 455.
- **Saves:** little code. It removes the risk of a sound starting late when the listener comes into range.
- **Could break:** hundreds of map loops would hold a handle and be updated every frame.
- **Test:** set `CullByDistance = false` on Mars City 1, compare frame time and the number of handles, and walk through a busy room listening for missing sounds. Repeat on a client. Update the comment now; remove the culling only if the cost is small.

## Partly fixed, or a better API exists

### 2. Textures: use a pixel source

GoldSrc, Quake, IdTech3, SourceEngine and UnrealEngine2 use the new builder calls. The closest model is `IdTech3/Code/GameData.cs:236-247`: `WithPixelSource( ... ).WithMips()`, with the image decoded again on demand.

- **Touches:** `TextureBuilder.Create`, and `IdTech4Mount.CreateTexture`, which has to pass a way to decode again. Cube maps can't use it, as it's only on the 2D builder.
- **Saves:** GPU memory for mips nothing needs. How much isn't measured. It may make texture stand-ins unnecessary, but not those for models.
- **Safe already:** a texture's bindless index stays the same when its image is swapped (`Borealis.Backend/TextureStreamer.cs:12-15`, `:632`), so `Texture.Index` in light records stays valid. Archive reads are locked (`Formats/GameFiles.cs`).
- **Must be handled:** light and falloff images are read only through `.Index`, so no draw asks for their mips. Reading `.Index` didn't ask for or pin them in the code I read (`BorealisVulkanRenderBackend.TextureOf`). A stream unasked for 30 s shrinks to the smallest level kept (`TextureStreamer.cs:165`, `:373`, `:501`), so lights may go blurry. Leave those images unstreamed, or call `Texture.MarkUsed( size )` every frame.
- **Not checked:** whether image programs and `TextureBuilder.Read` are safe on several worker threads.
- **Test:** stand still in Mars City 1 for over a minute and compare light edges with the start. Then run through the map watching for blurry walls, and compare GPU memory. Streaming is local to each machine, so multiplayer needs only a quick check.

### 1. Translucent draws: rename the feature

`IsTranslucent` is true for a material made in code if its shader has a feature named `F_TRANSLUCENT` that selects a static combo (`BackendResources.cs:1267`, `Borealis.Shaders/ShaderFile.cs:183`). `S_BLEND` follows the mount's feature, so renaming `F_BLEND` should be enough. `sbox/features.slangh`, which the shader includes, doesn't declare the name, so there's no clash.

One doubt: `PLAN.md` says the shader's `translucent` attribute showed no compiled combos at run time, and `FeatureSelectsCode` also reads the compiled shader's combos. If those lists are empty too, the rename won't work. Check first, without renaming: call `FeatureSelectsCode( FeatureIndex( "F_BLEND" ) )` on the loaded shader by reflection. It must return true.

 GoldSrc, Quake, SourceEngine, Unity and UnrealEngine2 all set `F_TRANSLUCENT`. `PLAN.md:930` already lists the idea, and the user deferred it for models on s&box maps (`Docs/phase2-closeout-inventory.md`, U13).

- **Touches:** three lines of `Assets/shaders/idtech4/surface.shader`, and the `"F_BLEND"` strings in MaterialLoader, IdTech4Mount, MapBatches, Doom3ParticleDraw and Doom3TranslucentDraws.
- **Saves:** a component, its search every 0.5 s, the calls from three other files and the frames in which a new object is sorted wrongly. It should also fix mount models on s&box maps.
- **Could break:** the value 2 (multiply) under that name, or sorting that was tuned around the override. The shader needs recompiling.
- **Test:** with the override off, check plasma bolts on flatgrass, the glass in Mars City 1, the view model's glow quads and a decal on glass. In multiplayer, check another player's plasma gun.

### 3. Heat haze: the engine's frame copy

The engine now makes a frame copy for translucent draws flagged `WantsFrameBufferCopy`, custom objects included, when the first reader draws. That is nearer to the game than the mount's copy, which is taken before anything translucent. The shader reads it as `Attribute( "FrameBufferCopyTexture" )`, scaled by `FrameBufferCopyRectangle`.

It isn't a full replacement. The copy is for the main pass only, and reaches a draw only if it is classed translucent, so item 1 comes first. The fog pass would still need its own copy (`Doom3FogLights.cs:161`).

- **Touches:** MaterialLoader (the `bWantsFBCopyTexture` attribute), the shader's `F_HEAT_HAZE` branch, `Doom3FrameCopy`, and `Doom3ParticleMesh`, which would set `Flags.WantsFrameBufferCopy` and stop grabbing the frame itself. Core `glass.shader` and SourceEngine2's shaders already use the flag.
- **Saves:** one full-screen copy per camera on maps without visible haze, plus a small component.
- **Could break:** haze in views other than the main one, and haze drawn by the fog pass. The engine masks and blurs its copy by depth, so edges may look different.
- **Test:** set `bWantsFBCopyTexture` on one haze material, read the engine's name in the shader, and look at a vent and at haze behind glass, in the game and in the editor's view.

## Still needed, but worth reporting upstream

- **7:** `NetworkSpawn()` inside the load batch sends default values. Any mount with networked map objects will meet this.
- **8:** `MapInstance.MapName` isn't synced.
- **12:** giving `SpawnPlacement` a scan radius in Sandbox would replace the mount's spawn points.
- **5:** a public way to drop a loader's cached result would remove most of the stand-in code.

## Comments that are out of date

- `Components/Doom3SoundEmitter.cs:21`: the newest 64 sounds.
- `Resource/TextureLoader.cs`, on `Create`: the engine at 15c3d861b accepts a base level or a whole chain, smallest first. Whether a whole chain loads correctly wasn't tested.
- `Components/Doom3FrameCopy.cs:7` and `Assets/shaders/idtech4/surface.shader:25`: the engine makes no copy for models.

## Runtime tests for "can't tell"

| # | Test |
|---|---|
| 20 | Set `MotionEnabled = false` on a prefab copy in MapLoader, save the scene and look for it in the JSON |
| 21 | Leave out `NeedsLightProbe` and look at a Doom 3 model on an s&box map with baked probes |
| 22 | Chaingun world model with `MaterialGroup = "nopostprocess"`; compare its materials with those from `UseGroup` |
| 23 | Put the two-sided casters back in aggregates on Mars City 1's track and compare `Slot[]` allocation per second (it was ~60 MiB/s) |
| 24 | Type `doom3_pos` in the mount editor's console |
| 25 | One GUI with dark bands, with and without `isolation: isolate`, against the dhewm3 capture |
| 26 | One skinned model with a sprite surface on shared vertices; look at its orientation |

## Not covered

- Physics and player: contact friction and elasticity (grenades), mover placement before physics steps, ricochet surface tags.
- Sandbox inventory: pickups that only take weapons, the six slots, holster order, ammo through the type library.
- Weapons: first-person shadow, `Doom3Holds` graph lifetime, `Doom3WeaponView` bones, thumbnail preview models.
- Rendering: the bounds trick that sorts translucent surfaces, additive alpha and mirrored images on engine particles, the map's tonemapping override, the 65,536 texture limit.
- Other: ADPCM sound loading, `HiddenFolderLoader`, whitelist limits, the mirror form's stylesheet cache.
- Left out as design choices: Doom 3's own light maths in the shader, the script VM and GUI text atlas.
