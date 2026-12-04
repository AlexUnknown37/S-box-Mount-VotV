# Explosions

VotV has one explosion actor, `explosion_C` (`/Game/objects/misc/explosion`). Anything that blows up spawns it with a few
values set. Our copy is `VotvExplosive.Explode` (`votv/Code/Components/VotvExplosive.cs`). Only the host calls it. It
pushes bodies and damages props, then a reliable host-only broadcast (`Blast`) makes every machine play the effects
and hurt its own player.

## What explosion_C does

Values are in Unreal units (cm, kg·cm/s). These are the defaults when a caller leaves them unset: `force` 10000,
`radius` 1000, `damage` 50, `debris` 0, `debrisForce` 5000, `fireStrength` 0, `fireFuel` 0, `innerShake` 1000,
`outerShake` 2000, `ignoreWalls` false. The spawned actor's X scale multiplies radius, force and shake. Damage is not
scaled.

- **BeginPlay** (`ExecuteUbergraph_explosion` @7661). After the audio distance delay it plays `explosion_Cue` (`att_far`)
  and `explosionEcho_Cue` (0.75 volume, 25000 cm falloff). It sets `RadialForce` ImpulseStrength to force·scale and
  Radius to radius·scale. Underwater, it spawns `explosion_underwater_C` instead. Pitch is `lerp(1, .5, sigmoid(scale−1))`
  and volume is `lerp(1, 4, …)`. The PointLight (color 1, .718, .247; attenuation 2000 cm) follows a timeline that rises
  from 0 to 1 in 0.05 s and falls back to 0 by 0.75 s (intensity `lerp(0, 500000, a⁴)`).
- **After 0.1 s** (@15). It runs `scorchMark` (6 traces of 65 cm that place `grime_explosionScorch_C`), then `processDeaf`
  (tinnitus by `deaf_close` 200, `deaf_mid` 750 and `deaf_far` 1500 cm when the camera can see the blast), then
  `PlayWorldCameraShake(shake, inner·scale, outer·scale)`.
- **Damage** (only if `damage > 0`). It runs `SphereOverlapActors(radius·scale)` over WorldDynamic, Pawn and PhysicsBody.
  For each actor, `d` is the distance from the blast to the closest point on that actor's root collision, and
  `f = clamp(1 − d/R, 0, 1)³`. Unless `ignoreWalls` is set, a trace from the blast to the actor's bounds centre that hits
  anything else blocks the blast (chip piles are skipped, up to 2 retries). Each `int_objects` actor that is reached gets
  `reachedByExplosion(f·damage)`, `exploded(f·damage)` and `addDamage(f·damage)`. Then, with probability
  `f·fireStrength`, it gets `ignite(f·fireFuel)`.
  - Props: `addDamage` goes into `comp_physicsImpact`, where health falls by `damage/damageResistance` when that is
    more than 1. At 0 health the prop calls `broken()` and is destroyed.
  - Player: `mainPlayer.addDamage` passes the damage straight to `Add Player Damage`. `ignite(fuel)` sets
    `burningTime = max(fuel, burningTime)`. The player's `exploded` and `reachedByExplosion` do nothing.
- **After another 0.1 s** (@4783). It calls `RadialForce.FireImpulse()`. The falloff is linear and it is not a velocity
  change, so a body gains `force·(1 − d/R)/mass` cm/s. Pawns are affected too (mainPlayer `CharMoveComp` Mass 60). Then
  it spawns `debris` `burningDebris_C` props (`getDebris`: `d_metal_0..4`, or `d_conc_*` for debrisType 1). Each has
  fuel 10–20 s, velocity `randomUnit·rand(debrisForce/2, debrisForce)`, is set on fire, and lives for its fuel time.
  Then it broadcasts `postExplosion`.
- `runeCheck`: if `|impact| > 40000`, there is a chance (up to 1) that a `rock` prop within 500 cm turns into `prop_rune_2_C`.
- `InitialLifeSpan` 10 s.

### What our copy does and skips

| explosion_C | `VotvExplosive.Explode` |
|---|---|
| Damage `clamp(1−d/R)³·damage`, measured from the closest point, blocked by walls | Same. `d` is measured from `GetBounds()`. The wall trace skips dynamic bodies, so loose props do not block it. Breakables take damage through `VotvBreakable.HostDamage`, which keeps the `damageResistance` gate. `VotvExplosive` props take it through `Damage`. |
| Player damage and ignite | Each machine works it out for its own player: `DamagePlayer(f·damage)` and, with chance `f·fireStrength`, `IgniteLocal(f·fireFuel)`. |
| RadialForce `force·(1−d/R)/mass` | Same, converted to in/s, on host-simulated bodies. Launch speed is capped at 3000 in/s (a `shortcut:` comment marks it). The local player gets `force·(1−d/R)/60`. |
| Audio and light | `explosion_Cue` and `explosionEcho_Cue`, plus a 0.75 s point light in the same colour and radius (no fade). |
| Scale | Radius and force are multiplied by it. Sound pitch and volume are not. |
| Not ported | Camera shake, tinnitus and deafness, scorch decals, burning debris, prop ignition (we have no prop fire), the underwater variant, rune check, and audio distance delay. |

## Callers wired to it

| Class | When | force | radius | damage | fireStrength / fireFuel | scale | Notes |
|---|---|---|---|---|---|---|---|
| `prop_gascan_C` (and `_mini`, `_funny`, which share the `gascan` row) | `broken` / `broken_fire` when `amount ≥ 25` | lerp(0, 5000, a) | lerp(0, 1000, a) | lerp(0, 50, a) | a / lerp(10, 40, a) | 1 + (amount/100 − 1)/10 | `a = clamp(amount/100, 0, 1)`. Spawned at the Billboard (20 cm up). The can is destroyed. debris 6 and debrisForce lerp(2500, 5000, a) are not ported. |
| `prop_bombBarrel_C` | `broken` / `broken_fire` | 10000 | 1000 | 50 | 0.5 / 20 | 1 | debris 10. Spawned at the centre of mass. |
| `prop_pipebomb_C`, `prop_pipebomb_sticky_C` | fuse timer runs out | 2500 | 1500 | 100 | 0 | 1 | debris 10. The sticky one inherits from the pipebomb. |
| `prop_grenade_C` | fuse timer runs out | `Force` 10000 | 1000 | `Damage` 50 | 0 | 1 | |
| `prop_landmine_C` | armed, and its trigger cylinder empties again (stepped on, then off) | 10000 | 1000 | 50 | 0 | 1 | |
| `ATV_C` | health reaches 0 from impacts | 10000 | 1000 | 50 | 0 | 1 | Sets only `shake`. |

How the trigger works in our code:
- Gas cans break through `VotvBreakable` using their `list_breakableProps` row `gascan`: health 15, impactResistance
  200, damageResistance 2. This matches `comp_physicsImpact`, where damage piles up with no decay and each hit counts
  only when `damage/2 > 1`. Fuel is read from `VotvPropMeta` the same way the ATV reads it: an untouched can holds 100.
- The bomb-barrel family still uses `VotvExplosive`'s own trigger (Health 25, contact speed > 380, tool hits). VotV's
  `bombBarrel` uses its breakable row instead. Only the blast itself was switched to the shared explosion.
- Big fuel tanks (`prop_gascan_big_C` `fueltank_0`, `_big_full` `fueltank_0f`, amount 10000, health 1000) are
  `prop_gascan_C` subclasses and would explode with scale 10.9. They are not wired, because we do not model their fuel.

## Other classes that spawn explosion_C (not wired)

Values come from each class's `Set*PropertyByName` calls on the spawned `explosion_C`. Unset values keep the defaults
(force 10000, radius 1000, damage 50). Every caller also sets `shake = shake_explosion_C`. The "when" column comes from
the event whose ubergraph entry comes before the spawn site, so "unclear" means the bytecode needs a closer read.

| Class | When it explodes | Values set |
|---|---|---|
| `generator_C` | a use-menu action (`actionOptionIndex`); condition unclear | damage 30 |
| `greenfire_C` | two sites; event unclear | damage 10, debris 5 / 25, fire 1 / 15 |
| `kerfurOmega_C` | an animation notify (self-destruct) | force 2000, damage 10 |
| `kerfurOmega_asmodena_C` | an animation notify end | damage 75, debrisType set, debris 32, fire 10 / 10 |
| `murderKerfur_C` | a timeline finishes; `updStage` also spawns two effect-only blasts | force 50, radius 500, damage 0, fire .5 / 10; effect-only: force 1, radius 1, damage 0 |
| `outsideChurch_C` | its `break` function | force 5000 |
| `p_kerfus_C` | a use-menu action | damage 20 |
| `printedObject_C` | `broken`; also from `loadData` | broken: force 2500, radius 250, damage 25, tag; loadData: debris 10, fire 10 / 10 |
| `prop_atvcarbattery_C` | a tick condition, unclear (overcharge?) | fire 2 / 15 |
| `prop_balloon_h_C` | `broken` / `broken_fire` | force 1000, damage 10, fire 5 / 2, innerShake 100 |
| `prop_batts_C` | microwaved | force 1000, radius 500, damage 20, fire 10 / 1 |
| `prop_bombBottle_C` | `broken` | fire 1 / 10 |
| `prop_bombbox_C` | a use-menu action | force 1000, radius 500, damage 20, fire 1 / 10, ignoreWalls |
| `prop_carBatteryCharger_C` | a tick condition, unclear | force 1000, damage 20 |
| `prop_cf_egg_C` | microwaved | force 1000, radius 250, damage 5, shake 100 / 1000 |
| `prop_comet_C` | its mesh hits something | force 5000000, damage 100 |
| `prop_crystal_explode_C` | `broken` | force 1000, radius 500, damage 10 |
| `prop_dingus_C` | two sites; event unclear | force 20000, radius 200, damage 1.1; and an effect-only 0 / 0 / 0 |
| `prop_dingus3_C` | unclear (`player_use` or BeginPlay) | defaults |
| `prop_dingusDies_C` | unclear (BeginPlay or its audio finishing) | force 1000, damage 5 |
| `prop_drive_explosive_C` | `broken`, or `imported` (read in a computer) | force 1000, radius 500, damage 25, ignoreWalls |
| `prop_equipment_nightGlasses_C` | `equip`; condition unclear | defaults |
| `prop_eriePlush_C` | event unclear | effect only: force 0, radius 0, damage 0 |
| `prop_explodVehicle_C` | `impactDamageCPP` (a crash) | debris 16, debrisForce 2000, fire 60 / 100, tag |
| `prop_explotano_C` | unclear (soon after BeginPlay) | defaults |
| `prop_flareGren_C` | its mesh hits something | force 5000, damage 35 |
| `prop_fork_C` | something overlaps its sphere | force 1000, radius 500, damage 10, fire 1 / 5 |
| `prop_grenade_a_C` | unclear (fuse after BeginPlay) | defaults |
| `prop_igp_C` | a use-menu action | radius 5000, damage 100, debris 100, debrisForce 15000, fire 1 / 60 |
| `prop_lemonade_C` | unclear (`fuse` after RMB use) | debris 4, fire 30 / 1 |
| `prop_lithium_C` | it enters water | defaults |
| `prop_miner_C` | unclear (alarm or `broken`) | force 1000, radius 100, damage 10, debris random |
| `prop_popcorn_C` | microwaved | force 1000, radius 500, fire 1 / 10 |
| `prop_rifle_C` | unclear (LMB) | defaults |
| `prop_rocket_C` | from tick (in flight) | `force` / `damage` variables |
| `prop_soos_C` | it leaves water | damage 25, fire 1 / 20 |
| `prop_stickybomb_C` | its `explode` event | force 4000, radius 500, damage 20 |
| `prop_toiletPaperRoll_C` | a `physicsImpact` hit event | damage 100, fire 1 / 10 |
| `prop_vending_C` | its dissolve timeline finishes | force 5000, damage 100 |
| `prop_vidcam_C` | `microwaveElec`; a second site is unclear | defaults |
| `prop_wireComponent_dynamite_C` | `wirePass` (a signal along the wire) | defaults |
| `rufus_C` | event unclear | force 50000, damage 20, fire .25 / 10 |
| `serverBox_C` | event unclear | force 500, radius 600, damage random, `ignores` set |
| `tentacleBallShot_C` | unclear (its hit) | `explosion_force` / `_radius` / `_damage` variables, Skip Setting, ignoreWalls |
| `tool_explode_C` | `init` (a debug tool) | defaults |
| `wisp_red_C` | something overlaps its sphere | force 15000, damage 25 |
