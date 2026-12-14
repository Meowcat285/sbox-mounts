# Phase 2 close-out inventory (2026-12-13)

Source: every open / not done / not verified / owed item in IdTech4/PLAN.md lines 517-2516, extracted range by range, then merged and reclassed by me. "Settled by" was found by grep over PLAN.md and `git log`; DROP rows I relied on were spot-checked (2105-2108, 1768, 2245, 2276, 2290 read in full).

Classes: FIX = Phase 2 scope, can be settled against the game now. USER = needs a decision. LATER = later phase (named). DROP = done/superseded (cited).

A large group of environment-fidelity items (F1-F8, V1/V2, S2, D1, G1/G2, M1 mirror tooling, map lighting/shadows/sky/GUI looks) sits inside Phase 2's text but isn't weapons work. I class them **LATER (fidelity track)** and raise one USER row (U1) on where that track lives.

## FIX

| # | Item | PLAN line | Status after this round |
|---|---|---|---|
| X1 | Owed 2d: pistol/plasma world model during the raise vs dhewm3 (bright test room) | 2283, 2290, 2415 | fixed: remote raise predicted; late joiner's held weapon posed (MP host + late joiner checked) |
| X2 | Owed 2d4: remote players' weapon sounds (plasma, chaingun, BFG fire, soul cube fire) on client + late joiner, no doubles | 2290, 2322, 2416 | checked: matches dhewm3's listener set, no doubles (host + late joiner); game's listen-server double -> U21 |
| X3 | Berserk / helltime screen effects stronger than the game; compare on the same map and camera | 2287, 2290, 2399, 2404, 2408-2411 | fixed (drawn after the tonemap); same view not matched |
| X4 (done: SP and MP client measured) | **8b** rocket/BFG self-knockback: actors get def `push` (10000) not `knockback` x attackerPushScale; player thrown ~100-118 u vs dhewm3 38/0 | 1037, 1141, 1768, 2245 | round 2: the vertical kick matches (118 vs 119 u/s; the low reading was a late sample); the hop's height and length come from s&box's gravity of 800 against the game's 1066 (LATER, Phase 6). Knockback added for direct hits, bullets, pellets, BFG beams and melee, all matching dhewm3 in MP; players no longer get Sandbox's impulse on top. BFG splash not measured (BFG doesn't go off on the test map). Round 3: the ball splashes only after a direct hit (dll 0x10090AA9, 0x1008FF64; dhewm3 alphalabs1 floor + fuse: no self damage/push; MP third player 1.31x at 52 u); mount fixed, floor shot checked in the editor; direct-hit splash in the mount not run (MP). Round 4 (packaged MP): host hit directly took no splash; third player 70 u away 285 + 733 u/s (~2x dhewm3's MP: the head's second hit under U7 a); a client's floor shot: no damage anywhere |
| X5 | `global_flashlight_intensity` not sent to a late joiner until it changes | 558, 770 | fixed round 2: a client joining after the change gets it (MP checked on Mars City 1) |
| X6 | Soul cube can be selected while its missile flies (game refuses) | 2237 | fixed (SP vs dhewm3); round 2: refused on a client while out, allowed after (MP checked) |
| X7 | `smoke_bounce` (grenade bounce smoke) not read | 1087, 1147, 1150, 1172 | done round 6: the game never reads it. The string `smoke_bounce` isn't in base or d3xp gamex86.dll or Doom3.exe (the other `smoke_*` keys are), though weapon_handgrenade sets it to `bulletricochet.prt`. The mount leaving it out matches |
| X8 | func_smoke (`smoke` key) not done | 1086 | |
| X9 | Plasma gun nozzle glow light (`nozzleGlow*`) not made | 933, 961 | done round 3: light at `ventLight` (dhewm3 light dump: radius 8, colour x parm 5, no shadows; checked in the editor) |
| X10 | Weapon smoke, wound smoke, bouncing-projectile trail emitted per frame, not per tic (grenade trail 20/19/18 vs 20/19/19/1) | 1752, 1756 | fixed round 7: muzzle, strike, wound smoke and the trail of projectiles that don't fly straight step in 16 ms tics as gamex86's EmitSmoke is called (0x10095720, look-back 0x10095835, clock 0x1004333B). Grenade trail now 20/19/19/x; BFG barrel stage counts match. Wound smoke and the client trail path not exercised. Round 8: the client trail path is exercised. Hand grenade both ways, packaged: 20/19/19/x on host and client (see X17). Wound smoke still not exercised |
| X11 | Chaingun first smoke particle timing (dhewm3 smoke at tic 150, mount none) | 1724, 1730 | done round 7 (no code change): mount's first cgmuzzlesmoke comes within a frame or two of the first projectile, as dhewm3's (6433 after the shot at 6417); restarts per shot. dhewm3's 2,1,2 pattern is likely its clock (inferred) |
| X12 | Chainsaw strike smoke 261 particles vs dhewm3 195 | 1726, 1730 | done round 7: with X10 the mount gives 22 first / 17 per restart / 22 last. Replaying the game's rule (`strikesim.py`) reproduces dhewm3's 20/13/19 on its 16/17 ms clock within 1, and gives 15-17 per restart and 22 whole on Doom3.exe's steady 16 ms clock. The per-system gap is dhewm3's clock (inferred from the replay). Open: whether the number of systems per hold matches (mount 8 in 1 s; dhewm3's not counted) |
| X13 | Grenade in-hand explosion and BFG overcharge damage amounts not compared | 724 | fixed round 2: `selfDamageScale` (20 for the in-hand grenade) was ignored, so a grenade held too long did 30 + 28 instead of killing. Now 600 + 565 (game 570 + 532); BFG overcharge 250 + 240 (game 237 + 231). The game's own ~5% lower result is not explained |
| X14 | Damage numbers from a client's projectiles on another player not compared | 721 | measured round 2: the mount gives the single-player defs' amounts (pistol 14, pellet 14, machinegun 9, plasma 16, chaingun 20, rocket 170); dhewm3 MP uses the `_mp` defs (pistol 15, pellet 15, machinegun 12, plasma 30). Depends on U7 |
| X15 | First grenade given to a client lost from its inventory | 2107 | not reproduced round 2 (given 10, threw one, 9 left on client and host). Starting a second weapon trace removes every Doom 3 weapon (the trace's Prepare), which is likely what was seen. Inferred |
| X16 | Grenade hitting another player; grenade with a late joiner; friction/elasticity fit on other maps' floors | 2106, 2107 | round 4 (packaged MP): a client's grenade went off on the host's body after ~0.35 s, host 150 direct, no splash on it, thrower 37.2; the late joiner saw the same detonation point (±0.02). dhewm3 MP grenade not captured (its teleport failed); other maps' floors not checked |
| X17 | Curved/bouncing projectiles' trails lag on clients | 1150, 1160, 1176 | fixed round 8 (packaged host + client, flatgrass; tested with the hand grenade only, both ways). A proxy grenade sat at its launch point for about 100 ms, so its first trail particles bunched there, about 40 units behind the host's. Its trail axis never turned. Now its trail waits up to 250 ms for the first move, and on a proxy the direction comes from how the drawn grenade moved. Result: 3-10 units from the host's particle at the same index, the rest is interpolation delay; the axis turns at each bounce; cycles 20/19/19/x on both |
| X18 | A client raises the next weapon one frame later than the host; client dry run 3-5 tics late | 768, 2275 | round 4: engine-bound (a client's write to the host-synced `ActiveItem` is dropped, Component.Network.cs `__sync_SetValue`; the raise waits for the host's value). Proposed USER: predict the raise in the mount, or accept |
| X19 | Late joiner seeing a world-model flash; host rocket on a late joiner failed once; late joiner caught no fx | 994, 1685, 1372 | passed round 8, measured by state (packaged late joiner on flatgrass). It gets world-model parm 4 (the flash) for every host shot, and sees the host's BFG ball and rocket launch at the same point. Detonations land at the same point as on the host (392.2 and 405.6). Counts match the host: `bfg_barrel` 27, rocket trail 4, machinegun/pistol casings. It also sees the host's muzzle light, flickering by its material. Map fx on a joiner were checked by state in P2 (1368); no pictures were taken |
| X20 | Brass spawn ~2 u back-left of dhewm3, spin up to 2x, slide distance; joiner saw one casing; pending eject across a switch dropped | 2115, 2116, 2118, 2119 | round 7, part: the launch values match the game (disassembly 0x100A3140, constants read: v = (fwd+left+up)·40, ω = (s,s,s), s in ±10); dhewm3's smaller spin and longer slides come from its rigid-body integration after launch (not reproduced). Spawn unresolved: the mount's pistol casing is at the idle pose's eject joint though dhewm3 is in fire frame 1 then; leads: a stale/blended pose here, a per-weapon offset in the game. Pending eject across a switch is moot (fire states outlast eject delays; dhewm3 + scripts). Joiner not tested. **Round 8: spawn fixed.**
- dhewm3 `record physics type:idDebris`: the casing starts at the eject joint at the eject tic, plus the joint's axes × the def's `velocity` × one tic. The mount now does the same.
- Pistol: (11.72, -5.37, -2.9) from the eye, against dhewm3's (11.56, -5.36, -2.77).
- Shotgun: within 0.05.
- Machinegun: (10.7, -3.1, -6.4), against dhewm3's spread (10.2..10.8, -3.4..-4.0, -6.9..-8.3).
- The joiner saw every casing (packaged, by state).

Spin and slide stay as round 7 left them: the game's rigid-body integration, not reproduced |
| X21 | 2d4 world model: machinegun reload above the head (dhewm3 at shoulder), no grenade visible in hands; blend look not verified | 2276, 2283 | done round 6 (no code change; the 2e holds fixed it). Third-person shots on flatgrass against 2d4's dhewm3 `mgr` capture: the machinegun reload now raises the gun to head height in front of the face, as dhewm3 does; the hand grenade is in the hand at idle. The mount's shots land 0.3-1 s late, so frames aren't the same moment. The blend's look is still not compared. Trap: a reload needs `give ammo` in the mount trace too (without reserve ammo the script's Idle never reloads) |
| X22 | 2e holds: plasma/BFG/chainsaw/flashlight not compared in play; torso raise 1-2 tics late; neck/head unmapped; female body; RoE holds | 2130, 2134, 2135, 2152 | round 6: compared in play. dhewm3 weapon-capture third person (range 70, angle 90, `-TestMap -TestMapLight shadowless`) against the mount on flatgrass from the same side camera: plasma, BFG and chainsaw idle, chainsaw attack and flashlight idle hold the same poses (scratch `p2close5\holds_sheet.png`). The flashlight's lens flare wasn't compared (daylight). Still open: torso raise timing, neck/head, female body, RoE holds |
| X23 | BFG: muzzle white-yellow hot spot, longer/brighter spark streaks, close-up green arcs missing, `vppinch_bfgbolt` haze not compared, streaks aimed? | 1184, 1217, 1220, 1383, 2243 | round 7: dhewm3 reference recorded (`d3\bfg` particle dumps: `bfg_barrel` stages 0/1 are the hot spot, stage 2 the 20 aimed sparks, size 0.4, trails 0). Mount: same counts and timing, origin ~3 u off (27.0, -5.8, -7.3 from the eye vs 24.2, -7.3, -4.4); drawn streaks and hot spot shape not compared. Brightness parts wait on P1's decision. **Round 8: offset fixed.**
- Cause: the mount read the last drawn pose (idle) on the tic "fire" starts. dhewm3 uses fire frame 1's `barrel` joint, which is 5.5 units from idle.
- Fix: joints are now evaluated from the md5anim when an animation started since the last pose.
- Ball launch: (26.22, -7.49, -4.20), against dhewm3's (26.22, -7.55, -4.13).
- First-person smoke: at the drawn, squashed joint, by design.
- Spark streak length and aim: not reached. Brightness is closed |
| X24 | Plasma gun haze not re-measured after trail/launch fixes; plasma blast barely visible | 1029, 1084, 1134-1137, 1223, 1030, 1767 | round 7: placement matches dhewm3 (trail particle places, muzzle smoke within 1-2 u, eye height aside). What's left is how it looks: waits on P1's brightness decision. **Round 8: DROP (brightness closed 2026-12-07, approximate accepted; nothing else open)** |
| X25 | Plasma/BFG see-through re-shoot at a real roof edge | 1033, 1147, 1725, 1730, 1744, 1757 | done round 8 (editor, flatgrass; `p2close8\see_*.png`). The plasma blast went off 18 units under the building's roof edge, and the BFG ball 9 under it. Both were frozen 30 and 120 ms after the detonation. The BFG cloud straddles the coping: no squares, no see-through, only the soft fade where it meets the wall. Judged by eye; there's no dhewm3 picture of this map |
| X26 | Grabber: pull is a fitted velocity, no jitter/shake, no beam (`flareSizeable`); Doom 3 map movables, others hearing it, throw spin | 2273 | beam done round 4 (d3xp dll 0x1004C890/0x1004C400; dhewm3 SP captures; owner, other players, late joiner checked packaged). Game draws no beam (nor weapon lights) in MP (isMultiplayer early-out, dhewm3 DM confirmed); the mount shows it to all as asked. Beam fainter than dhewm3's (brightness question). Round 5: done except the beam brightness (waits on P1's brightness decision). The hold follows d3xp's idGrabber::Update / idForce_Grab (0x1004D6D8.., 0x1010D640): force law with jitter, damping inside 196, spin clamp 12, hard stop, shake from 80 % of the 3 s hold, drop when stood on or more than 64 from the hold point for 500 ms, gravity off while held. Map moveables get the game's 1 %/tic damping and 6x inertia (inferred from dhewm3 throws: carton I/m 708, barrel 1362). Checked against dhewm3 physics traces: arrival time, shake, drop, throw speed and spin within the game's range. Packaged host + client: client hold, throw, 3 s drop, fast turn, client quitting mid-hold (gravity back). Round 6: the contents change is done. On every machine, from the synced held object: traces don't see it, and a PhysicsFilter keeps it off its holder; both are restored on throw, drop, put-away and removal. Checked:
- the holder placed inside the held box stays put, while an unheld box pushed the player 21-30 units;
- packaged host + client + late joiner: all three see it held, with the flag and filter on, then restored;
- the host and the late joiner hear the holder's grabber sounds (remote sound counts rise with each grab).

Inferred: clip mask 0x101 read as solid + body, so only the holder is filtered and other players still collide with it. Not done: the game's no-jitter/no-shake in MP (the mount keeps both, like the beam). **Round 8: DROP.** The beam brightness is closed (approximate accepted). Keeping jitter and shake in MP is single-player rules, which U7 decided |
| X27 | `startWeaponLight` / `startWeaponParticle` / `startWeaponSmoke` are no-ops (d3xp) | 2265 | done round 3 (d3xp dll); grabber lights/particle vs dhewm3 dump, placed in the editor by direct calls; the grabber's own open-fire in the mount not run (X26). Round 4: the game makes none of them in MP (d3xp 0x100BE56B isMultiplayer early-out; dhewm3 DM: none on any machine); the mount keeps them the owner's (single-player rules) |
| X28 | RoE weapons on a Doom 3 map; NextBestWeapon's d3xp branch | 726, 734-737, 2264 | done round 4: dhewm3 -game d3xp emptied double-barrel -> machine gun -> pistol; the mount (d3xp weapons on Mars City 1) gives all 71 weapon states on the same tics; no change |
| X29 | Channel-0 (ANY) sounds stop nothing: not checked beyond traces; GUI `play` with looping shader keeps no handle | 740, 2315 | round 3: moot for GUIs (no base/RoE GUI plays a looping shader); channel 0 not checked further |
| X30 | `DamageImpulse` 150 ms throttle missing; fx view-kick camera turn not compared | 1419, 1357, 1432 | throttle done round 3 (dll 0x10087B10, disassembly only); camera turn still not compared |
| X31 | Projectile in-flight lights fade linearly; flashlight light vs its material; muzzle light seen by a watching client | 1710, 2091 | round 8, part: a watching client gets the host's muzzle light, measured on a packaged late joiner. It is on for about 250 ms per shot, flickering through the `muzzleflash` table (0.85 → 4.56 → 2.27 ... 0.03, then off), and is the same for every shot. The rocket's in-flight light holds a steady colour (1 0.8 0.4 from the def); its `mtr_light_shader` is empty. Not reached: the projectile and explosion light fades against dhewm3, and the flashlight against its material |
| X32 | Muzzle flash light's look on the view model; translucent view-model parts under the ambient change; blended view-model draws maybe drawn twice | 869, 874, 953, 1002 | translucent view-model part depends on U13 |
| X33 | Detonation cones' timing; rocket fireball >= 3 tics late from the side; firejets | 1709, 1717, 1755 | |
| X34 | BFG shot parallel to a wall < 10 u; beam damage target order (scene order vs clip list) | 2241, 2244 | round 8, parallel shot measured (editor, flatgrass, a wall on the left, the view along it). At 17 units the ball flew 1561 units. At 12 and 9 units it went off 160-175 units on; I didn't find what it hit (thin rays there hit nothing; its own clip sweep wasn't tried), so this may still be the defect. At 8.3 units, which s&box allows since its body is ±8, the ball went off at the eye. Both launch sweeps start inside the wall: from the grown box and from the eye, since the BFG's clip is 20 wide. Inferred from the body sizes, not measured: dhewm3's body is ±16, so its eye can't get within 16 units of a wall and the game never meets this case. Same cause as eye height (X36): s&box's player size, LATER Phase 6, or a USER choice to nudge the start away from the wall. Beam target order not reached |
| X35 | First rocket/plasma shot after editor start stalls the host (first-use load) | 1688, 1753 | profiled round 7 (new scopes `Doom3Weapon.CreateViewModel`/`CreateWorldModel`): the stall is each weapon's first raise in a session, 290-400 ms (view model load ~55-245, world model ~140-210 incl. `Doom3Holds.Build` ~110); the first detonation frame ~50 ms. Fix needs a choice (preload on give or map load, async, cache holds): LATER (perf) |
| X36 | Player eye 64 above the feet vs the game's ~68 | 1938 | moved to LATER round 2: Sandbox's player controller, a Phase 6 movement item like the 800-vs-1066 gravity |
| X37 | Moveables vs player clip in the game; laptop material surface type; second `snd_ricochet` use at 0x1008D60A; player clip inside brush entities | 1722, 1729, 1732, 1737 | |
| X38 | Powers: soul cube damage not x2 under berserk/"actor" rule from the d3xp dll | 2287 | round 3: no defect (soul cube KillTarget damage scale 1.0, 0x1009E7CC; PowerUpModifier not called there) |
| X39 | 2d1 grabber/soul cube screens untested; `DstColor, One` GUI stages skipped | 2225, 2227, 2230 | |
| X40 | PDA: late joiner; wheel in MP; world model held by another player looks dark; video audio never listened; email body not played in editor; UpdateList every tick | 2209, 2212, 2217, 2221, 2222, 2426, 2498 | the MP parts depend on U11 (PDA allowed in MP) |
| X41 | PDA dll leftovers: list centring rule fitted to 14 cases; scrollbar track 114 vs 47 grey; [3E4h] thumb top; [40Ch] forces slider end; arrows/Ctrl/mouse2 reaching the GUI | 2215, 2490-2500 | |
| X42 | `OnEnabled` re-enabled weapon; `doom3_weapon_trace_stop`; mount traces don't log body/body3 sound stops; artifact HUD for a spectator; RoE HUD icon names assumed | 717, 719, 2280, 2282, 2285 | artifact HUD part depends on the artifact HUD user decision (PLAN 2d4) |
| X43 | Packaged mount in Steam folder predates 4ff88912 (screen-effect fix 3) | 2412 | done: rebuilt 2026-12-13 |
| X44 | P3b: `clipmodel` key not read; RoE projectiles | 2106 | round 6: `clipmodel` is moot for projectiles. No projectile def in base or d3xp sets it: only moveable.def's editor help, ctf.def's flag fx and d3xp-gibs.def's debris do. RoE projectiles still not tested |
| X45 | Plasma gun screen flickers from firing to idle (user play test 2026-12-13) | new | fixed, see PLAN_section |
| X46 | Chainsaw smoke over the head in round 6's holds sheet (review) | new | round 7: leftover smoke was capture timing (emission stops at the put-away and life is 1.4 s, as dhewm3's `record smoke`); the real defect, smoke from the eye in the holder's own third person, fixed: now at the view model's joint as dhewm3 (10, -7, 54 from the feet). Other players' smoke in MP not checked. **Round 8: fixed for other players.**
- dhewm3 (doom3-mp-run): a remote player's chainsaw smoke comes from (10.2, -6.7, 54.4) from its feet. A remote plasma gun's muzzle smoke is at that player's view-model `barrel` joint, not at the world model.
- Mount before: on a client, all of the host's chainsaw smoke came from (0, 0, 64).
- Mount now: other players' smoke is placed at the view model's idle joint from their eye.
- Packaged client: 103 particles, and late joiner: 154, all at (10.2, -7.1, 50.1). The 4-unit drop is the eye height (X36) |

## USER

**USER items decided (user, 2026-12-14): every row below takes its recommended option.** Brightness-only parts of FIX items are closed (approximate brightness accepted 2026-12-07).

| # | Item | PLAN line | Options (recommendation first) |
|---|---|---|---|
| U1 | Where the environment-fidelity track lives (F1-F8, V/S2/D1/G, mirror tooling: ~60 rows below marked "fidelity track") | 1436-2085 | **Decided (user, 2026-12-14): Phase 2 is weapons only; fidelity is its own track.** |
| U2 | Burn decals (`ballburn01` rocket glow) - "later", no phase named | 1415, 1670, 1681, 1689, 1695, 1701, 1715 | (a, rec.) Phase 6 with all decals; (b) do burn decals now in Phase 2 |
| U3 | Re-selecting the active weapon while it lowers doesn't cancel; `weaponN_toggle` toggle-select | 767, 780, 2265, 2272 | (a, rec.) accept as known difference (no Sandbox edit); (b) mount reads hotbar input itself |
| U4 | Switching to a non-Doom item still lowers first | 738 | (a, rec.) keep (the game always lowers); (b) instant |
| U5 | Ammo per mount: Doom 3 shells don't feed d3xp's double-barrel; slot numbers collide | 2265 | (a, rec.) share ammo pools by ammo name across base/d3xp; (b) keep separate. **Done round 8 (a).** RoE's player def has the same `max_ammo_` limits as base for every name base has, and adds only `ammo_bloodstone` (defs). So RoE's mount uses Doom 3's ammo resource for any name Doom 3 has, when Doom 3 is mounted. `SlotOrder` is the slot × 2, plus 1 for RoE, so each game keeps its order and a tie goes to base. The PDA's weapon list now reads each weapon's slot in the PDA's own game. Packaged host + client, then a real late joiner:
- RoE's double-barrel and Doom 3's shotgun both used `doom3/ammo/ammo_shells`. The client's two shots took the shared reserve from 10 to 6, on host and client.
- The joiner, arriving afterwards, saw 6, and the same item order. The slot-5 tie came out the same on all three machines: Doom 3's hand grenade first, then the double-barrel.
- The joiner then took both games' guns and fired: its own reserve also went from 10 to 6, the same on all three.

Inferred: the game's inventory counts by ammo index; its inventory code wasn't disassembled, and no dhewm3 d3xp run was made. Unverified: a machine that has RoE mounted without Doom 3 would use RoE's own ammo and wouldn't match a host that uses Doom 3's |
| U6 | Flashlight random fire1/fire2 pick; `.prt` static random parm 4 | 662, 732, 1110 | (a, rec.) accept (machines must agree); (b) emulate idRandom |
| U7 | MP defs: single-player defs used, `_mp` (e.g. `tracers 0`) not | 1205 | (a, rec.) single-player defs (campaign co-op); (b) `_mp` defs in MP. Round 2 found what (b) would change: dhewm3 MP damage pistol 15, pellet 15, machinegun 12, plasma 30 (the mount's single-player 14, 14, 9, 16). The game also defaults `selfDamageScale` to 0.5 in MP (1 in single player, gamex86 0x10074C7C..0x10074C9F); the mount uses 1 |
| U8 | Soul cube kill without a weapon gives +0 | 2236 | (a, rec.) keep; (b) count it |
| U9 | Brass pooling; `g_showBrass` / `ui_showGun` equivalents | 2102, 2118, 2119 | (a, rec.) no pool (cap suffices), add `doom3_showbrass` convar only if asked; (b) both |
| U10 | 2e defaults: reuse of `holdtype_*` floats, LookAt pitch off, HandTurn for NPCs, 24-30 in wrist distance | 2136 | keep all (rec.) or change each |
| U11 | PDA: click with attack and use, Tab closes, PDA allowed in MP (game disables it), hotbar keys while open | 2213 | keep the mount's choices (rec.) / follow the game |
| U12 | Ricochet defaults (`snd_ricochet`; `fabric`/`slippy_wheels` as stone) | 1732, 1745 | keep (rec.) / remap |
| U13 | `F_TRANSLUCENT` rename for non-weapon mount models on s&box maps (deferred by the user) | 928, 968, 1002, 2097 | try the rename in a separate package (rec.) / leave |
| U14 | Quad-drawn particles missing from reflection probe captures | 1037, 1142, 1769 | accept (rec.; only s&box materials sample probes) / fix |
| U15 | Rocket cloud encoding: 2.2 sprite path vs exact sRGB | 1672, 1679 | keep 1.5 / 2.2 (rec.) / exact sRGB |
| U16 | Client fx start events +-1 frame; dhewm3 vs Doom3.exe x87 timing for 0.2 s delays | 1260, 1370, 1431 | accept (rec.) / fix |
| U17 | `Doom3Fx.LightLog` debugging hook; line review of the trace files | 797, 1234 | keep (rec.) / remove |
| U18 | Helltime replacement buff (decided none "for now") | 2288 | none (current decision) |
| U19 | Facepunch reports: network props before values, aggregate memo churn, SceneCustomObject batch split, icon cache | 1778, 1841, 1929 | user sends them |
| U21 | Remote plasma fire heard twice on the listen server in dhewm3 (body torso anim + world model fire1, both plasma_fire, ch 6, emitters 4 and 7); a client/late joiner hears the body's only. Options: (a) keep one everywhere (user's no-doubles rule, rec.), (b) double on the host only as the game | owed check 1b | (a) rec. |
| U22 | Splash damage on players now carries no `Origin` (so Sandbox's own 300-900 u/s explosion knockback stays off): Sandbox's damage direction indicator and the corpse's blast spin are off for explosions too. Options: (a, rec.) accept; (b) give players a Doom 3 damage indicator later (Phase 4 HUD) | X4 | (a) |
| U20 | Ambient on DDGI/AmbientLight maps (probe priority in `Attributes.z`, no ambient specular) | 872, 880-882 | keep (rec.) |

## LATER

| Item | PLAN line | Phase |
|---|---|---|
| Player movement on Doom 3 maps: the game's gravity is 1066 (dhewm3 player records), s&box's is 800, so knockback hops run higher and longer; Sandbox's ground friction gives a longer slide (-31 vs -27.2); eye height 64 vs ~68 (X36) | round 2 | 6 |
| Enter/ExitCinematic hooks; powers ending on teleport/cinematic; intro-cinematic fog (0001) and func_door_1 cover plate | 532, 610, 725, 2280, 2286, 1558, 1867 | 6 |
| Flesh hits, wound smoke types, `model_burn`, wound smoke on joints; brass through ragdolls | 1087, 1106, 1719, 2118 | 5 |
| Monster projectiles, monster fx keys, anim frame command `fx`, monster maskcolor materials | 1222, 1417, 1994 | 5 |
| Soul cube targets/AddAIKill, beam/NPC damage zones, actor scope of x2 damage | 2237, 2241, 2245, 2287 | 5 |
| Flashlight dimming from alphalabs2's scientist script | 558, 718 | 5 |
| `HoldTypes`/`UsableByNpcs` keyed by script name; HandTurn for NPC holders | 782, 1000 | 5 |
| PDA contents (other PDAs, audio logs, emails, videos, objectives, `inv_*`, notices, first-PDA open); world weapon spawn with touch pickup | 2210, 2211, 2281, 2506 | 4 |
| Soul cube HUD events | 2237 | 4 |
| idTeleporter teleport, EV_Fx_Action; func_explosion damage/targets; scripted map reload spawn path | 1086, 1300, 1416, 1685 | 3 |
| Shockwave, fx_collide, joint binding of animated map entities, func_splat decals, decals in general | 1086, 1416-1419 | 6 |
| `allowDrop` | 754 | 6 |
| Hotload during play stops weapons | 771 | 6 |
| Perf: weapon tick strings, P-perf leftovers, two-sided cost, brass ray cost, 64-casing cost, soul cube tick cost, screen-reading particle copy, 2d3 baseline | 851, 875, 1678, 1687, 1708, 1711, 1912-1930, 2102, 2117, 2240, 2262 | 6 |
| T2 packaged/spawn-menu/asset-browser checks; doom3_pos untested paths; camera track recording; crosshair centre | 1777, 1780, 1915, 1938 | 6 |
| Fidelity track (see U1): F2/F3 start-room darkness and 0018 dim light (re-measure after 875cdfe1), vibrancy, 0021 shadow shapes, 0002 fan corner, 0019 swinging lamp, 0014 strip, door slab, offset MapInstance lighting, ASE smoothing/tangent frames, F7/F8/F5/F4/F4b leftovers, S2 one-sided casters, V1/V2 leftovers, D1 MP, MP1 leftovers, GUI dirt layer/pinker panel, main menu, 0005 grid, 0011 blink, G1 inferred, per-player cursor MP, sky under fire corridor, tram far wall, casters outside light box, `start_open` portals, mirror stage 3 and mirror tool tests (8080, map change, keys, MP, alignment, small UI items, hotload hang, ConVars), mirror parts 4-9 and dhewm3 extras, fragchamber cost, moved lights' areas, model caches across restart | 1440-2097 | fidelity track / 6 |

## DROP (settled)

| Item | PLAN line | Settled by |
|---|---|---|
| 2b feel package and feel sign-off; brass view-kick tilt | 525, 532, 760, 2119, 2163-2184 | 525, 9ec8f869 (user: skipped) |
| Grenade angular velocity / tumble | 1184, 1218, 2099, 2105 | 2107, 488b6d11 (read by me) |
| Weapon GUIs, BFG GUI, setGuiParm | 531, 741, 749, 761, 961 | 372a0225, 3bd4b63f |
| Soul cube, sys.spawn, BFG beams | 532, 759, 762, 1184, 1216 | df5e2658 |
| RoE weapons; client reserve order; base weapons since the clip change | 532, 2263, 2264 | f31dd4ee, 0cc5559b, ab521494 |
| Brass; brass MP on a Doom 3 map; cap read back | 532, 760, 2102, 2116 | 21a59709, 3f6ec9f1, 2107 |
| 2e holds started; spine/axes/crouch/jump planning items | 529, 2134, 2152 | 222cd94a, 2de26bd5 |
| World model joints/animation on proxies, MG/CG world models in MP, fists/grenade world models, roll, late turn, bind pose before first frame | 532, 722, 957, 960, 968, 991, 993, 999 | 4fc37a3e, d15ad2b5, 2276 user decision |
| OwnerDied, WeaponStolen, NetCatchup, WEAPON_NET*, netReload | 609, 725, 752, 2280, 2510 | 4fc37a3e, 566 |
| setShaderParm/setColor, setLightParm, setJointAngle, isInvisible, getPreviousWeapon, clip clamp | 741-755 | 1b5c1e8d, 4fc37a3e, 1ab9ebbf, 0cc5559b, code |
| PDA as a weapon, objectives box, black view-model screen, list scrolling/tabs, email body scrolling | 763, 2211-2222, 2290, 2460 | 1ab9ebbf, 089855a7, 372a0225, 89dcc12a, 81644212 |
| Powerups owed; invulnerability ring; artifact 999+ | 2265, 2274, 2284 | 0c1c6f79, 4ff88912, 4fc37a3e, cb1bbb05 |
| Own first-person body shadow; face-normal offset darkening; view weapons in body sun shadow | 832, 871, 885, 2355 | 4ff88912, 678ac99a |
| See-through squares, floating world model, muzzle quads hidden | 805, 887, 906-911 | 1b5c1e8d |
| Tracers, invisible bolts, live material per bolt, trail offset, particle 0 behind wall, BFG spin phase, proxy pull-back | 1179-1213, 1105, 1160 | 38686847, c9d857df, a6674f93, d2c4ff99, 7b4c06e4, 2108 |
| Added-particle brightness, smoke darkness, AL1 brighter, smoke on bright background, hh_fire1 | 528, 1028-1031, 1137, 1150, 1233, 1401-1412, 1715 | 8d064e8d, 875cdfe1 (user) |
| Projectile collision size; rocket launch point; rocket explosion look | 1679, 1686, 1695, 1725 | 3f6ec9f1, c9d857df, 08de556a |
| Ricochet surfaces; client ricochet/melee; slowed rockets x -857; chaingun smoke clock | 1033, 1739, 1741, 1754 | 7b4c06e4, 2fdfe16d, 1740 |
| Muzzle flash lobes, plasma ring flat, muzzle light blink, light shadows | 2087, 2090, 2091, 1699 | e54c32fb, a6674f93, babb31b7, 67c74493 |
| P2 owed sparks MP, regression diffs, teleporter stripes, package build, flashes on clients | 1232, 1427-1432 | 1685, 1705-1708, 1750 |
| Specular triangles; noselfshadow; LWO normals; exp_barrel crease | 1663, 1713, 1591, 1589, 886 | 962af899, 5574b512, dd0dd36b |
| Sky seams; light texture matrices; parallel lights; light_origin; backface light; F3 extra shadow | 1558, 1579, 1646 | 30aeec0e, dec5fa87, d34efe18 |
| Other process/scratch-only notes (rule breaks, old scratch scripts, hooks made internal) | 1091, 1092, 1148, 1235 | notes only |
| X24 plasma haze/blast look; X26 grabber beam brightness and MP jitter/shake | see FIX rows | round 8: brightness closed (user 2026-12-07, approximate accepted); MP behaviour by U7 (single-player rules) |
