# Doom 3 mount: known deficiencies

One screen, one line each. For judging a comparison pair: a difference that is only one of these is "known", anything else is new. The capture form's tick boxes read this list (the text before the colon is the box's label; `##` headings group them). It lives in the mirror's folder because that's the only place the mount can read it from in the editor; a packaged game reads the copy the editor leaves in the data folder. Details are in `IdTech4/PLAN.md`. Last updated 2026-12-08.

## Missing (not in the mount at all)
- NPCs and monsters: nobody is there, so no characters, their lights, shadows, sounds or scripted scenes
- Cutscenes: no cutscene cameras or their animations
- Run-time decals: no bullet holes, impact or fx decals, or splats (decals that are part of the map are drawn)
- Brass: no ejected casings
- BFG beams: no arcs from the ball to targets
- PDA: the PDA and its screens
- Weapon screens: the ammo displays on the guns
- Player view effects: damage blood, fades, double vision, berserk (the fx view kick is done)
- Teleporter travel: hell1's teleport, and Resurrection of Evil's shockwaves
- Mirrors and camera screens: mirrors, security-camera screens, x-ray and sound-map surfaces draw nothing
- Saves: Sandbox's saves keep none of the mount's state (map, scripts, doors, items)

## Looks different (in the mount, known to be off)
- Overall brightness: light reaches surfaces the game leaves dark
- Dark rooms: some rooms the game lights are black (Mars City 1's start room; cause not looked into)
- Saturation and contrast: more vivid and harder than the game
- Colour cast on metal: blue or green tint where the game is grey
- Glass haze: the game's glass greys the room behind it more
- GUI layers: dirt layer and dimmed text drawn too strongly, panels brighter
- GUI text position: up to 2 pixels off the game's
- GUI animation time: GUIs run on the mount's own clock, so they show another moment than the game's
- GUI cursor: stays an arrow over clickable buttons
- Additive particles: brightness is approximate, big fires look like fog
- Smoke and dark particles: too dark and too solid, on s&box maps more so (cause unresolved)
- Characters and view weapons: lit darker than the game (unverified)
- Specular highlights: triangle edges visible under strong light
- Self-shadowing: models whose material says `noselfshadow` (bioscanner, some doors) shadow themselves; kept by decision, as s&box's shadow maps can't skip an object's own shadow
- Weapon lights: switch on and off where the game fades them
- Plasma impact ring: lies flat, facing up (the game's orientation not yet checked)
- View weapon feel: bob, sway and kick differ; first-person only
- Physics props: some start asleep, floating in the air

## Only outside Doom 3 maps
- Glass on s&box maps: hides what is behind it

## Expected, not defects
- Player model, HUD and crosshair: s&box's own, and hidden while the mirror follows
- Script and NPC state: a scene that depends on a script or NPC that has not run will be in a different state (doors, lights, GUIs)
