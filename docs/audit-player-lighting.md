# Audit: VotV player feel and interior/underground lighting

Read-only research, 2026-12-01. **Nothing here was run in s&box or VotV.** No code was changed.

Sources:
- `VotV-WindowsNoEditor.pak` (v11): `main/mainPlayer` (class defaults, component templates, Kismet), `main/save_main`, `maps/untitled_1`, `objects/misc/daynightCycle`, `objects/ambientLight`, `objects/ceilingLamp`, `objects/lightOut_ceil`, `objects/triggers/trigger_lightRoot`, `Config/DefaultEngine.ini`, `DefaultInput.ini`, `Engine/Config/BaseEngine.ini`.
- s&box install: `Sandbox.Engine.dll` (decompiled), `core/shaders/common/classes/{AmbientLight,EnvMap}.hlsl`, `addons/sandbox/Assets/scenes/system.scene`.

Units: 1 in = 2.54 cm. Position conversion is `(x/2.54, -y/2.54, z/2.54)` (`Resources/UnrealSpace.cs`). `file:line` refs are relative to `votv/Code/`.

Labels used below: **[pak]** read from the pak. **[engine]** read from s&box code. **[infer]** my inference. **[verify]** needs an in-game check.

---

# Part 1: Player controller feel

## 1.1 VotV numbers

### Body and camera [pak]

| Item | VotV | s&box | Ours now | s&box default |
|---|---|---|---|---|
| Capsule height (half 85) | 170 cm | **66.9 in** | engine default | 72 |
| Capsule radius | 20 cm | **7.9 in** | default | 16 |
| Crouched capsule (half 30) | 60 cm | **23.6 in** | `DuckedHeight` 32 | 36 |
| Standing eye (capsule centre + 70) | 155 cm | **61.0 in** | 64 (72 − 8) | 64 |
| Crouched eye (centre 30, crouchRoot −45, +70) | 55 cm | **21.7 in** | 24 (32 − 8) | 28 |
| Mass | 60 kg | 60 | default | 500 |
| Walkable floor angle | 40.1° | 40° | default | |
| Step height (UE default 45) | 45 cm | 17.7 in | default | |
| Crouch blend (`TL_crouchAnim`) | 0.2 s, sinusoidal in/out | | engine | |
| Default FOV (`M_defaultFOV`) | **110° horizontal** (`MaintainXFOV`) | 110 | user preference | |
| Panel FOV | 65° | | | |
| Zoom (**X**, hold) | FOV → FOV/2 over **0.5 s**, ease in/out exp 3 | | **missing** | |

The camera hangs from `crouchRoot → lag (SpringArm, Z+70) → cameraRoot → Camera`. `lag` has position lag speed 20, rotation lag speed 15 and max distance 50 cm. Whether the runtime changes these was not traced.

### Movement [pak]

| Item | VotV (cm) | s&box (in) | Ours now (`Player/VotvMovement.cs:12`) |
|---|---|---|---|
| Walk (`defSpeed`) | 400 | **157.5** /s | 120 |
| Run (`defSpeed*2*lerp(1,1.25,agility/100)`) | 800 to 1000 | **315.0 to 393.7** /s | 230 |
| Crouch | 150 | **59.1** /s | 60 |
| Heavy drag (`grabsHeavy`) | 150, flat | **59.1** /s | scales 0.4 to 1 × 60 |
| Jump Z velocity `lerp(300,400,agility)` | 300 to 400 | **118.1 to 157.5** /s | **245** |
| Gravity (`DefaultGravityZ`, no override found) | 980 | **385.8** /s² | engine **850** [engine] |
| Resulting jump apex | 46 cm | **18.1 in** | about 35 in |
| Air time | 0.61 s | | about 0.58 s |
| Air control `lerp(0.2,0.3,agility)` | 410 cm/s² effective | **161** /s² | engine: `wish*0.05` per 50 Hz tick, about 394 /s² at walk |
| Max acceleration (UE default) | 2048 | 806 /s² | `AccelerationTime` .18 |
| Braking | 1024 + 4·v (friction 8 × factor 0.5) | 403 /s² + 4·v | `DeaccelerationTime` .12 |
| 0 → walk / run / stop from walk | 0.20 s / 0.39 s / 0.24 s [infer from UE formulas] | | |

**VotV has no stamina bar.** `updateSpeed` and `isExhausted` read only three save values:
- `health <= 25`, `sleep <= 15` or `food <= 10` means no running (speed = walk), with the hint "I'm too injured / tired / hungry".
- Sprinting only drains needs faster:
  - Food: `dt/25 · lerp(1,1.5,max((v−400)/400,0))`.
  - Sleep while awake: `dt/45 · lerp(1,2,clamp(v/400))`.
  - Both are scaled by difficulty.
- A mantle costs 0.5 sleep, and needs `sleep > 15`.

Our `Stamina` (`:149-176`: −13/s sprinting, −8 per jump, jump ×0.7 when low) is invented.

### Headbob: rotation only, no position bob [pak, ubergraph 68194-70119]

With `v` = |velocity| in cm/s, every lerp **unclamped**, `str` = `headbobStr` (1) and `tilt` = `headbobTilt` (1):

```
h    += dt * lerp(0.2, 1.5, v/400) * (falling ? 0.1 : 1)
a     = lerp(0.2, 0.5, v/400) * str * (crouched ? 5 : 1)
yaw   = a*cos(h*180°)
roll  = a*cos(h*180°) + 3 * dot(vel, right)/400 * tilt     // strafe bank, deg
pitch = a*sin(h*360°) + (-5) * (vz*tilt/400)               // UE pitch+, i.e. up
Camera.RelativeRotation = RInterpTo(current, (pitch,yaw,roll), dt, 15)
```

| State | Pitch frequency (yaw/roll is half) | Amplitude |
|---|---|---|
| Idle (breathing) | 0.2 Hz | 0.2° |
| Walk | 1.5 Hz | 0.5° |
| Run | 2.8 Hz | 0.8°, strafe bank up to 6° |
| Crouch-walk | 0.69 Hz | 0.31° × 5 = 1.56° |

Ours (`Bob`, `:339`) moves the camera ±1.1 in up and ±0.7 in sideways. That is the wrong kind of motion.

No lean input or lean code was found. There is no weapon-style positional sway on the camera. `arms_lag` (position lag 5, rotation lag 25) only moves the hidden viewmodel.

### Footsteps [pak]
- `step += footDistance * (running ? .75 : crouched ? 2 : 1) * (water ? .5 : 1)`, and a step plays when `step > 150`.
- Effective stride: walk 59 in, **run 79 in**, **crouch 30 in**, and double that in water.
- Ours: 59 in, crouch factor 1.4 (42 in), run 59 in.

### Landing and fall damage [pak, `event_landed`]

```
impact = (|vz| + (|vx|+|vy|)/4) * (strong ? .75 : 1) * (fallboots ? .75 : 1)    // cm/s
if impact <= lerp(800,1000,agil): nothing
elif impact > lerp(1000,1250,agil): pl_fallDeath; punch (full ragdoll) with damage (impact/200)^1.5
else: falldamage sound; Crouch(); damage impact/200
```

At agility 0 that is **315 in/s** to hurt and **394 in/s** to ragdoll, about 3.3 m and 5.1 m drops at VotV gravity. Landing on `paper`, in water, or on an actor that ignores fall damage skips it.

Ours: thresholds 360/430 on **vz only**, and the horizontal part uses vector length instead of |x|+|y|.

### Tripping: the VotV "kick" (`kick`, runs each tick, 1 s cooldown) [pak]

- Trace a sphere of r = 20 cm (7.9 in) from the capsule centre down 85 cm (to the feet). It queries object type index 3 [infer: physics bodies] and ignores the grabbed prop.
- On a **simulating** body, with `f = (v/800)^5 * 800`:
  - `J = flatDir(propCentre − player)*0.25f + vel*0.75 + up*0.5f`
  - The prop gets `AddImpulse(J / massScale, velChange)`, plus a small `(0,0,0.5f)*(mass/10)` impulse at the hit point. A slap sound plays if `f/1600 > .25`.
- **Trip if `v > 750 cm/s` (295 in/s) and `|J / mass| < 75`.** The result is `punch(-velocity, 'lowlegs')`, a ragdoll.
- At v = 800, |J| is about 900, so **sprinting into a loose prop of about 12 kg or more trips you**. Lighter props get punted. Walking never trips.

I found **no wall-bump trip** in mainPlayer. The only `ragdollMode`/`punch` callers are: the kick, the ragdoll key, fall impact, `kill`, and `impactDamage` with damage > 25 (`punch(impact,'chest')`, e.g. a heavy thrown object hits you). `comp_physicsImpact` was not disassembled.

Ours (`CheckTrip`, `:231-300`):
- Trips on walls (`HitWall`).
- Trips on knee-high props of 3 or more s&box mass units.
- Needs Forward held and only 175 in/s.

### Ragdoll (**C**) and getting up [pak]
- The key is a toggle: `ragdollMode(!isRagdoll)`. It is blocked while sitting, held or in a UI.
- It spawns `playerRagdoll_C` (or the `_crouch` variant) and the camera attaches to the **head** bone.
- It drops the grab and holds, and leaves the ladder.
- While down, WASD pushes the head body with force 500.
- **Space** calls `forceGetUp`: wait 0.2 s, then get up only if ragdoll speed ≤ **6 cm/s** and `canGetUp`.
- **No automatic get-up was found.**
- Standing up plays a 1 s `wakingup` timeline.

Ours (`Player/VotvRagdoll.cs:137-139`):
- Gets up by itself after 2.2 s below 45 in/s.
- Space works at any speed after 0.6 s.
- No WASD wriggle.
- Camera snaps back.

### Ledge grab / mantle (`processClimb` each tick; **Space while airborne**) [pak]

All traces are against static and dynamic world.
1. Skip if |vz| > 1000 cm/s (394 in/s).
2. Sphere r15 down `halfHeight+25` from the centre. `B` = hit + halfHeight, or the centre if nothing was hit.
3. Headroom: sphere r15 from `B` up **135 cm**. Any hit means no.
4. Sphere r15 from the top of that **forward 35 cm** (13.8 in).
5. Sphere r10 **down 150 cm** (crouched 125) from that point or its hit, to find the ledge top.
6. The target is ledge + (0,0,30), and a capsule overlap (r15, hh25) there must be free. That sets `calClimb`.
7. A jump press while falling with `calClimb`: sleep −0.5, sound `inventory_Cue`, crouch, movement off. Over **1.0 s**: Z moves with ease in/out exp 1.5, and XY with **ease-in exp 5** (up first, then over). Then falling mode.

When airborne this reaches ledges from about 0.6 m to 2.2 m above your feet [infer from the trace geometry]. **We have no mantle at all.**

### Carry, grab, throw [pak]

| Item | VotV | s&box | Ours (`Player/VotvInteract.cs`) |
|---|---|---|---|
| Hold distance | camera to prop centre, clamp 0..150 cm; wheel ±10, clamp 50..150 | **19.7..59 in**, step 3.9 | 30..100, step 6, start 40..90 (`:84,:434`) |
| Physics handle | linear 100/25, angular 1000/50 | | velocity drive |
| Follow speed | `clamp(1000/mass,5,100)`, **ramped from 0** on the `grab` timeline (`a²·2`) | | no ramp |
| Throw (LMB) | `camFwd*1000/(max(m,10)/15) + playerVel` cm/s | ≤10 kg **591**, 15 kg 394, 30 kg 197, 60 kg 98 in/s | 550·clamp(10/m,.12,1) (`:501`) |
| Throw spin | random axis × U(100,300) / (max(m,10)/15) deg/s | | none |
| Heavy drag tether | walks you toward the prop's closest point when > 100 cm away, input `clamp((d−100)/100,0,2)` | over 39 in | none |
| Standing on the held prop | drops it | | same |
| Keys | use E, drop R, fire LMB, rotate RMB, crouch LCtrl, run LShift, ragdoll C, zoom X, flashlight F | | match, except zoom |

### Swim, air, ladder, flashlight [pak]
- **Water:** switches to falling plus custom float. While in water, a jump press does one `LaunchCharacter(0,0,300)` (118 in/s) per water contact.
- **Air:** `+20/s`. Underwater without scuba it is `−2·(depth_cm/200+1)/s`. At 0 you take 5 damage per tick of the drown timer.
- **Ladder:** `useLadder` refuses above |vz| 850 cm/s and hands control to the ladder actor. The ladder actor's own climb speed was not dumped. Keep the engine ladder.
- **Flashlight:** outer cone **50°** (half-angle), radius **5000 cm (1969 in)**, legacy intensity 0.2, IES profile plus light function. Battery drains `dt/10·usage`. Ours: `ConeOuter` 28, radius 900 (`:346`).

## 1.2 Change spec

Everything in this section is **VotV mode only** unless it is marked "both". Save it in `VotvMovement.Enter` and restore it in `Exit` (extend the `saved` tuple).

### `Player/VotvMovement.cs`
1. **Constants:** `Walk=157.5, Run=315, Crouch=59.1, Jump=118.1`. No agility stat exists, so use agility 0.
2. **Body:** `BodyHeight=67`, `BodyRadius=8`, `DuckedHeight=24`, `EyeDistanceFromTop=6`, `DuckedEyeDistanceFromTop=2.3`.
   - These give eyes at 61 / 21.7.
   - On `Exit`, `TraceBody` first. Growing back to 72×16 in a tight spot can embed you, so use the same nudge search as `VotvRagdoll.StandSpot`.
3. **Gravity:** `Player.Body.GravityScale = 385.8f / Scene.PhysicsWorld.Gravity.Length`, about **0.454**. `MoveModeWalk` and `MoveModeSwim` integrate with `body.GravityScale` [engine]. Re-assert it each `Update` and restore the saved value. This must not touch world gravity, so Sandbox props are unaffected. **[verify]** apex ≈ 18 in.
4. **Acceleration:** `AccelerationTime = DeaccelerationTime = .1f`. These are smooth-damp times, not UE accelerations. **[verify]** about 0.2 s to walk speed.
5. **Air control:** in a fixed update while airborne, limit the horizontal velocity change per tick to `161*dt`. It must run after the controller's own move step. **[verify]** the ordering. If it cannot be ordered, skip this item.
6. **Delete stamina.**
   - Remove `Stamina`, `Exhausted`, `boost`, and the jump scaling.
   - The rule becomes `RunSpeed = VotvShared.StaminaFactor() < .35 || drag > 0 ? walk : Run`. This already matches VotV: `StaminaFactor` returns .3 only at the three thresholds, and never goes below .35 otherwise.
   - Drop the `.8+.2*energy` walk scaling.
   - Callers to update: `VotvSurvival.cs:109,269,270,522` (`Boost` and the HUD stamina bar) and `VotvTools.cs:531,570`. Coffee and food boosts should add `Sleep` through `Survival.Refresh`.
   - A heavy drag sets walk, run and duck speed to 59.1.
7. **Headbob:** replace `Bob` with the formula above.
   - s&box mapping: `view.Rotation *= Rotation.From( -pitch, -yaw, +roll )`. **[verify]** the signs.
   - Smooth with `1 - exp(-15*dt)`.
   - Add one deviation: clamp the vz pitch term to ±15°. VotV is unclamped, which is about 50° at terminal speed.
8. **Stride:** `strideLeft -= dist * (running ? .75 : ducked ? 2 : 1) * (inWater ? .5 : 1)`, with stride 59 in.
9. **Zoom:** hold X eases a 0→1 value over 0.5 s with ease in/out exp 3, and `view.FieldOfView = lerp(base, base/2, a)`.
   - Use `base = 110`, applied in `ModifyCamera`. It runs at order 150, after the controller sets the preference FOV.
   - Put it before `Effects.Camera`, which adds LSD wobble to the FOV.
   - Zoom is blocked while a modal or computer has focus.
10. **Mantle (new, about 90 lines):** a `TryClimb()` doing the sphere traces above, in inches:
    - r 5.9; down `HH+9.8`; up 53.1; forward 13.8; down 59 (crouched 49); r 3.9; target +11.8.
    - Its fit test is `Player.TraceBody` with ducked height.
    - Trigger on `Input.Pressed("jump") && !IsOnGround`.
    - Over 1 s, set `Body.MotionEnabled=false` (as the ragdoll does) and lerp the position: Z with `EaseInOut(a,1.5)`, XY with `a^5`. Then restore motion with zero velocity.
    - Cancel on ragdoll, seat or mode exit, and always restore `MotionEnabled`.
    - If the engine's coyote jump eats the press, test the climb before it. **[verify]**
11. **Fall:** keep peak velocity as now, with `impact = (|vz| + (|vx|+|vy|)/4) * 2.54`. Hurt above 800 (damage `impact/200`, forced crouch blip). Above 1000, damage `(impact/200)^1.5` and ragdoll. Delete `FallHurt` and `FallTumble`.
12. **Trip:** delete `HitWall` and `HitLowProp` and add the kick.
    - Sweep a sphere r 7.9 from `feet+33.5` to `feet`, with a 1 s cooldown. Skip the held body.
    - Use `v` in cm/s. Mass is `VotvInventory.VotvMass(go)` (VotV kg), not s&box mass, which is capped at 35.
    - Punt: `body.Velocity += J/2.54 * massScale⁻¹`.
    - Only the owner may push the body, so reuse the `Own()` pattern.
    - Trip if `v > 750 && |J|/kg < 75`.
13. **Flashlight:** start with `ConeOuter=50` (VotV's value), `ConeInner=20`, `Radius=1500` and colour ×3 as now, then tune in game. It matters much more once the dark is real.

### `Player/VotvPlayerSystem.cs`
- `ModifyCamera`: `Bob` (now rotational), then zoom/FOV 110, then `Effects.Camera`. Add the 1 s get-up blend: on `Ragdoll` Active→false, slerp from the last ragdoll view.
- `OnFixedUpdate`: call `Movement.FixedUpdate()` for the air clamp, kick and climb lerp.
- `OnUpdate`: treat climbing like `frozen` for hotbar and interact. Keep `Input.Clear("jump")` while climbing.
- HUD help line (`:380`): add `X Zoom · SPACE (mid-air) Climb`.

### `Player/VotvRagdoll.cs` (both modes)
- Delete the auto get-up.
- Space or C gets up only when `body.Velocity.Length < 15 in/s` and `since > .2`. VotV's 6 cm/s (2.4 in/s) is too strict for a rolling sphere [infer], and ground drag already stops the ball.
- C could instead toggle immediately, since VotV's toggle path calls `wakeup` directly. **[verify]** against the game if it matters.
- WASD: `body.ApplyForce(wishDir * k)`, tuned to a gentle wriggle.
- Faint and death stay locked, as now.
- The sphere stand-in stays. A real skeletal ragdoll and showing it to other players are out of scope.

### `Player/VotvInteract.cs`
- `grabDistance = Clamp(dist(eye, mass centre), 19.7, 59)`, with wheel step 3.9. Keep `Reach` at 110.
- Ramp `follow` from 0 over about 0.5 s (`min(1, 2t²/0.25)`). The exact `grab` curve length was not extracted.
- Throw: `speed = 5906f / max(kg,10)` in/s, plus player velocity, plus the spin above.
- Heavy tether: when the held spot is more than 39 in away horizontally, push `Player.WishVelocity` toward it.

## 1.3 VotV mode vs Sandbox mode

| Feature | VotV | Sandbox |
|---|---|---|
| Speeds, body size, gravity, air clamp, headbob, FOV/zoom, mantle, kick, fall rules, flashlight, survival | on | **fully restored** |
| Ragdoll (thrown from ATV), ladder clanks | on | on, as today |
| Map lighting (Part 2) | on | on, because it belongs to the map. Gate the exposure and ambient objects to VotV map scenes, never a global convar. |

Check in game **[verify]**:
- Press P five times, then compare Walk, Run, Duck, Jump, BodyHeight, BodyRadius, DuckedHeight, both eye distances, GravityScale and the two accel times to their values before the first press.
- Switch mode while crouched under a desk, mid-air, mid-climb, seated, and on a ladder.
- Die and respawn in VotV mode: `Enter` must not save already-tuned values. A fresh controller makes this safe today.
- Check that a Sandbox spawn menu or window blocks X and Space-climb.
- Check that Sandbox's own `Player` does not rewrite any new property every frame. It does rewrite `UseInputControls` (see the comment in `Update`).
- Not checked: whether Sandbox applies its own fall damage on top of ours.

---

# Part 2: Interior, basement and cave lighting

## 2.1 What untitled_1 does [pak]

| Thing | Value |
|---|---|
| Sun `daynightCycle.light_sun` | intensity 1.25 on the instance (template 1). Colour = `skyCurve_sun_summer(|phase|^e)` × curve alpha (alpha 0→1). R≈1, G .60→.94, B .20→.85. Faded ×0.05 by rain or fog. |
| `light_moon` | template intensity 0, colour (.827,.843,1) |
| `SkyLight_A` | movable, `CastShadows=false`, cubemap `Desert_Outer_HDR`, template intensity 0 and driven by `setSkyIntensity`. From the formula: about **3.0 at noon and 0.33 at midnight** (no fog). Colour comes from the sky curves with saturation ÷3 and value ÷2 (minimum .05). Curve `amb` alpha runs 1→3. |
| `lightning` SkyLight | 15, hidden, flashes only |
| `editorSkyLight` | 0.05 |
| Height fog | template .03 and .0005, volumetric. The instance is saved at 0 and driven at runtime. |
| PostProcessVolumes | `PostProcessVolume2_3`: unbound, material `pp_megasun_Inst`. `PostProcessVolume_1`: **disabled**. Neither darkens anything. |
| Exposure | `r.DefaultFeature.AutoExposure=False`. The player camera overrides method, speed and bias but **not** min or max brightness. By UE 4.27's rule that gives **fixed exposure** [infer from engine behaviour]. |
| Darkness volumes | none found. `indoorAmbienceVolume_C` is audio only. |
| Light components | 229 point, 75 rect, 48 spot, 3 directional, 3 sky |

**Ambient fill lights are off by default.** `ambientLight_C` (13 actors named `ambLigh_*`, two rect lights each, bottom facing up and top facing **down**) calls `SetActorHiddenInGame(!settings.enableAmbientLight)`. `save_main` defaults have **`enableAmbientLight: False`**.

**The real room lamps are hidden in the template.** `ceilingLamp_C.PointLight` has `bVisible: False`. At runtime, `setVis()` and `lightOut_ceil` set its visibility to `isActive`.
- Template: legacy falloff, exponent **4**, IES profile, source length 150.
- `upd()` sets intensity = `strength × strengthMult` (default 2.5×0.5 = **1.25**; instances run 1.0 to 1.5) and attenuation = `@radius` (default 2000; base lamps mostly 1000 or 1500 cm).

**Switches:** 15 base and bunker `lightswitch_C` drive a `trigger_lightRoot`, whose lists hold lamps (`@lights`) and fills (`@ambs`). It flickers 1 to 4 times at 20 to 100 ms. The base roots serialise **no** `isActive` (so false), while dish-hut roots have `True`. So a new VotV game appears to start with the base dark [infer, save data can override]. Ours starts `On = true` (`VotvLightSwitch.cs:28`). That is a design choice, and I would keep it on.

## 2.2 Why our rooms are bright and the basement is not black

Ranked by my expected impact. The first four are certain from code. How much each one contributes on screen was not measured.

1. **Flat ambient with no occlusion** (`Resources/VotvMap.cs:510`): `AmbientLight (0.24, 0.32, 0.39, a=1)`.
   - `Scene` adds every `AmbientLight.Color` and `DirectionalLight.SkyColor` into `SceneWorld.AmbientLightColor` [engine, `Scene.cs`].
   - The shader returns `lerp(envmapDiffuse, AmbientColor.rgb, AmbientColor.a)` [`AmbientLight.hlsl`].
   - With a = 1, **every pixel in the world**, basement included, gets exactly this diffuse ambient. Walls, floors and depth change nothing.
   - **[verify]** The standard shading model's call into this class is not in the shipped HLSL.
2. **Sandbox auto exposure, 1× to 3×.**
   - Sandbox's `system.scene` camera has `Tonemapping { AgX, AutoExposure, Min 1, Max 3 }`, so dark views are multiplied by up to 3.
   - Combined with item 1, an unlit basement can show about **(0.72, 0.96, 1.17) × albedo**. VotV uses fixed exposure.
   - The comment at `VotvMap.cs:361-368` justifies `LightScale = 2` with "Unreal's eye adaptation". The pak says there is none.
3. **We build the fill lights VotV hides.**
   - All 26 rect lights become shadowed **89° spots** at `cd/6.45 × 2`.
   - Colour values: sigRoom and garage **2.98**, bottomCorr, lobby and bedroom 1.49, topcorr **1.98**.
   - They are often the brightest lights in the room, with radii of **375 to 1850 cm**.
4. **We do not build the real lamps.**
   - `WorldReader.ReadLight` (`Unreal/WorldReader.cs:939`) drops hidden components.
   - **18 base ceiling lamps plus 1 in the bunker are missing**: `ceilingLamp2,4,5,7,8,9,10,11,13,14,15,16,17,18,19,20,21,22` and `12_1033`.
   - As a result, a switch only toggles the fill. A switch with no fill (`lightswitch11` → `ceilingLamp19`, `lightswitch12` → `ceilingLamp13`) is skipped completely.
5. **Shadowless lights shine through floors** (`Components/VotvLightCuller.cs:24-40` and the loop).
   - Lights stay on within `radius*2.5+800` in.
   - Only the **8 nearest** within 1200 in cast shadows. Every other light stays on **without shadows**.
   - Lights whose radius reaches into the basement can then light it through the slab.
   - Example from basement point UE(−1430,2500,5750): the **downward** `ambLigh_bottomCorr` top fill is 879 cm away with R 1388. The other nearby fills are either upward-facing or just out of range from that point.
   - This **stays a problem after the lamp fix**, because the real lamps are omni point lights. From the same point, `ceilingLamp5` is about 808 cm away (R 1000) and `ceilingLamp4` about 1207 cm (R 1500).
6. **Infinite sky cubemap.** `SkyBox2D.SkyIndirectLighting` defaults to true and creates a `SceneCubemap` of size 2.1e9 at priority −5 [engine]. Its **specular** sky reflects off every surface, indoors and underground. Its diffuse is hidden today only by item 1, and would appear the moment ambient is removed. So fixing item 1 alone is not enough.
7. **Base realtime EnvmapProbe** (`VotvMap.cs:515-526`). Its bounds are the `ambLigh_*` box grown by 200 in, which **includes the basement**. One capture from the centre of that box is reflected everywhere inside it.
8. **Night adds more ambient.** `Components/VotvDayNight.cs:133-135` sets `sun.SkyColor` to (.015,.02,.035, a=1) at night, on top of ambient (.02,.025,.045). The total is about (.035,.045,.08) everywhere, ×3 exposure. The captured day `SkyColor` is transparent black.
9. **Smaller sources:**
   - `PointLight3_3` (8 cd, R 1000 cm at UE(−1050,1480,5790), in the freezer beside the basement) is **unswitched**, with colour 2.48. It is not hidden in the pak either, so keep it, but tie it to base power.
   - Unlit materials are self-lit at 1× albedo (`VotvMaterial.cs:161-168`). That is correct for screens. Lamp meshes never swap `inst_lightInt_on/off`, so a switched-off lamp may still glow.
   - The screen rect lights are faint (0.016 to 0.8 cd) and fine.
10. **Sun leaking:** not demonstrated. The sun (4.0, contact shadows) reaches underground only where cascade shadows fail (thin or one-sided casters, distant cascades). Treat it as a risk and see the fix.

**Caves** (`VotvCaveGenerator.cs:100-117`) already disable the sun, `AmbientLight` and `SkyBox2D`, which also deletes the sky cubemap. Still leaking there:
- Item 2 (3× exposure on crystals, flashlight spill and emissives).
- The camera clear colour once the sky is gone. Sandbox's `BackgroundColor` is (.33,.46,.52), visible through any mesh gap.
- AO, SSR and Bloom from Sandbox. These are harmless in black.
- Any new probe we add (handled below).

## 2.3 Measured interior bounds

Sources: `indoorAmbienceVolume_C` boxes and world AABBs of the `base3segment_*`, `base4segment_*` and `newbaseWineCellar` shell meshes. These are AABBs, wall thickness included. **Pull each face in about 6 in** when used for lighting.

The garage has no ambience volume, so it comes from `base4segment_garage`. Round rooms' boxes include some outside air.

| Region | UE cm (min .. max) | s&box in (min .. max) | s&box centre / size |
|---|---|---|---|
| **Alpha Base interior (union)** | (−2450,−130,6228) .. (510,3236,7130) | (−964.6,−1274.0,2452.0) .. (200.8,51.2,2807.1) | (−381.9,−611.4,2629.6) / (1165,1325,355) |
| Garage | (−2450,−129,6230) .. (−1400,1550,7031) | (−964.6,−610.2,2452.8) .. (−551.2,50.8,2768.1) | (−757.9,−279.7,2610.4) / (413,661,315) |
| Entrance, security, lobby | (−1460,−104,6230) .. (227,1275,6539) | (−574.8,−502.0,2452.8) .. (89.4,40.9,2574.4) | (−242.7,−230.6,2513.6) / (664,543,122) |
| Bottom hall, breakroom, storage | (−2196,493,6232) .. (−873,3112,6563) | (−864.6,−1225.2,2453.5) .. (−343.7,−194.1,2583.9) | (−604.1,−709.6,2518.7) / (521,1031,130) |
| Signal room | (−950,1150,6231) .. (507,2502,6716) | (−374.0,−985.0,2453.1) .. (199.6,−452.8,2644.1) | (−87.2,−718.9,2548.6) / (574,532,191) |
| Server room | (−954,2452,6231) .. (254,3149,6739) | (−375.6,−1239.8,2453.1) .. (100.0,−965.4,2653.1) | (−137.8,−1102.6,2553.1) / (476,274,200) |
| Upper: bathroom, bedroom | (−1550,−50,6563) .. (−360,1100,7105) | (−610.2,−433.1,2583.9) .. (−141.7,19.7,2797.2) | (−376.0,−206.7,2690.6) / (469,453,213) |
| Upper: top hall, storage, stairs | (−2417,1041,6563) .. (−825,3236,7127) | (−951.6,−1274.0,2583.9) .. (−324.8,−409.8,2805.9) | (−638.2,−841.9,2694.9) / (627,864,222) |
| **Basement** (`indoorAmbienceVolume18_44`) | (−2257,1855,5510) .. (−603,3155,6110) | (−888.6,−1242.1,2169.3) .. (−237.4,−730.3,2405.5) | (−563.0,−986.2,2287.4) / (651,512,236) |
| Freezer (mesh) | (−1324,991,5743) .. (−562,1913,6189) | (−521.3,−753.1,2261.0) .. (−221.3,−390.2,2436.6) | (−371.3,−571.6,2348.8) / (300,363,176) |
| Sub-basement | (−629,1048,5241) .. (345,3085,6084) | (−247.6,−1214.6,2063.4) .. (135.8,−412.6,2395.3) | (−55.9,−813.6,2229.4) / (383,802,332) |
| Wine cellar | (−2745,−304,5271) .. (−619,2734,5904) | (−1080.7,−1076.4,2075.2) .. (−243.7,119.7,2324.4) | (−662.2,−478.4,2199.8) / (837,1196,249) |
| Bunker | (1640,3000,5745) .. (2520,4138,5995) | (645.7,−1629.1,2261.8) .. (992.1,−1181.1,2360.2) | (818.9,−1405.1,2311.0) / (346,448,98) |

- The basement floor is about UE z 5752 (**2265 in**). The base ground floor is 6230 (**2453 in**).
- The stairwell connecting them is `base3stairs_stairs`: UE (−2199,2394,5749)..(−1557,3092,6861), s&box (−865.7,−1217.3,2263.4)..(−613.0,−942.5,2701.2).
- Caves sit at `AreaOffset.z = −30000` in (`VotvMap.cs:256`).

## 2.4 Design

### Principle
Ambient should depend on **where the surface is**, not where the camera is. The s&box envmap path gives that per pixel: higher-priority boxed probes override the sky, but **only when global ambient alpha is 0**.

### Layers

| Layer | Bounds | Priority | Day colour | Night colour |
|---|---|---|---|---|
| Global `AmbientLight` | (remove, or `Color.Transparent`) | | none | none |
| `SkyBox2D` | visible sky only, **`SkyIndirectLighting=false`** | | | |
| Outdoor probe | x,y ±100000; **z −2000 .. 30000**, so caves are excluded | lowest (0) | (.24,.32,.39), same as today | (.035,.045,.08) |
| Base interior probes | the above-ground boxes in 2.3, shrunk 6 in | 10 | **(.035,.045,.055)**, about 14% | (.004,.005,.008) |
| Underground probes | basement, freezer, sub-basement, wine cellar, bunker, base stair shaft below 2430 | 20 | **(.0015,.0018,.0022)** | same |
| Caves | none | | pure black | pure black |

Each probe uses `Mode = CustomTexture`, one shared white 1×1 cube (`Texture.CreateCube`; check that the builder works with the mount DLL), `TintColor` set to the table colour, and `Feathering` about 2. One constant cube gives the same colour for diffuse and specular, so there is no sky sheen indoors. All numbers are starting values to tune.

**[verify] first, before building everything:** add one dark box probe over the basement, set ambient to transparent, and confirm all of these:
- The basement goes dark while you view it from **both** inside and the stair top.
- Higher priority wins.
- `CustomTexture` + `TintColor` colours diffuse as well as specular.

**Fallback** if any of those fail: a camera-zone controller.
- Same boxes. Lerp `AmbientLight.Color` (alpha 1) over about 0.4 s to the colour of the zone the camera is in.
- Keep `SkyIndirectLighting=false`. Delete the base probe.
- It is guaranteed to work with the existing `lerp`. The cost: windows and doorways show the other side with your zone's ambient.

### Required alongside it (all file-level)
1. **Fixed exposure** (`BuildEnvironment`).
   - Add a GameObject with an **infinite** `PostProcessVolume` and `Tonemapping { Mode = AgX, AutoExposureEnabled = true, MinimumExposure = 1, MaximumExposure = 1 }`.
   - Sandbox's `DefaultTonemapping` turns its own off when the scene provides a global one [engine/addon code], so this is the supported override. It disappears with the map.
   - Check that `VolumeComponent`'s shape is set to Infinite.
2. **Delete the base realtime probe** (`VotvMap.cs:515-526`).
3. **Hidden fill lights:** in `BuildLights`, skip `OwnerClass == "ambientLight_C"`. If you want an option, add one off by default, matching VotV.
4. **Real lamps:** in `ReadLight`, allow `Hidden(index)` for owner classes `ceilingLamp_C`, `ceilingLamp_hanging_C`, `lightOut_ceil_C`, `lightOut_floor_C`, `lightOut_wall_C`. `ActorHidden` and `HiddenAtBeginPlay` still apply. Add the three `lightOut_*` classes to `LampClasses` (`:776`). Intensity and radius already inherit correctly from the instance and template.
5. **Re-key what depended on `ambLigh_`:**
   - `votv-base-light` (`:387-388`) becomes any lamp light inside the base or basement boxes, plus `PointLight3_3`.
   - The probe bounds code goes away.
   - The `VotvEventDirector.cs:305` comment is only a comment, and its name filter still matches.
6. **Brightness:** split `LightScale`. Use **1.4 indoors** and keep 2 for outdoor lamp posts and the sun at 4.0. With fixed exposure, a 1.25 lamp then reads 1.75. Tune in game. There is no IES in this path, so pools will be rounder than VotV's.
7. **`VotvDayNight`:**
   - Stop writing `sun.SkyColor` and `ambient.Color`. Set `SkyColor` to `Color.Transparent` once.
   - Drive the probe `TintColor`s from the same `day` and `tint` factors. Underground stays constant.
   - Keep driving the sun and the sky tint.
   - Only update a tint when it changes by more than about 1%, so the probe does not get dirtied every frame.
8. **Sun underground:** when the camera is in an underground box (not the bunker, whose entrance is open to the outside), fade the sun's `LightColor` to 0 over 0.3 s. Fold this into `VotvDayNight.Apply` so the two writers cannot fight. Keep the cave rule that disables the component.
9. **`VotvLightCuller`:**
   - **An indoor point or spot light that cannot get a shadow slot is turned off**, never drawn shadowless. This applies only to lights authored with `Shadows=true`. VotV's own shadowless lights (screens, lamp posts) stay as authored.
   - Raise `MaxShadowLights` to **16** and measure the frame cost.
   - Zone gate:
     - Camera underground (not in the stair shaft): above-ground base lights and lamp posts off.
     - Camera above ground (not in the stair shaft): underground lights off.
   - Do not use only distance order. Prefer lights in the camera's zone.
   - It must keep toggling only `Light.Enabled`, as the comment at the top of the file requires.
10. **Lamp meshes:** have `VotvLightSwitch` and the power toggle swap the lamp material between `inst_lightInt_on` and `inst_lightInt_off`. Check the exact pak paths.
11. **Caves** (`SetDark`):
    - Also set `Scene.Camera.BackgroundColor = Color.Black`, and restore it.
    - The outdoor probe's z floor excludes caves.
    - Check that `_darkened` still collects the `SkyBox2D`.
    - Fixed exposure removes the 3× lift.
    - With ambient transparent and no probe in range, the shader returns black [`AmbientLight.hlsl`: `Range.Count == 0` returns the ambient colour].
    - The probes are clustered per screen tile. **[verify]** no leak from the outdoor probe.

### Expected result against the requirements
| Requirement | How it is met |
|---|---|
| (a) Moody interiors, switches plunge rooms dark | Items 3 and 4 make switches control the real light. Interior ambient is about 14% of today's, with no 3× lift. Rooms with windows keep sun shafts. |
| (b) Basement almost black | `lightswitch14` then removes its only switched sources (`ceilingLamp20`; the fill is gone). Underground probe about 0.002. No sun, sky or shadowless bleed. The freezer light follows base power. Flashlight needed. |
| (c) Caves pitch black | Existing disables, plus black clear colour and fixed exposure. Only authored glows remain. |
| (d) Outdoors crisp | Same sun and the same outdoor ambient colour. **What changes:** no 3× auto lift, so night and shade get darker, and the sky specular is replaced by a flat colour. If noon looks flat, raise exposure with a fixed `ExposureCompensation`. If night is unreadable, raise the night outdoor tint. Never turn auto exposure back on. |

Honesty note: VotV's `SkyLight` casts no shadows, so the real game's daytime interiors and basement are not guaranteed to be physically black either. Requirement (b) is a deliberate art target here. The pak supports it through fixed exposure, off-by-default fills and base lamps that switches can turn off. It does not contain a darkness volume that proves it.

---

# Implementation order

1. **Lighting probe test** (2.4, [verify] first). It decides between per-pixel probes and the camera-zone fallback.
2. `WorldReader.cs` (lamps), then `VotvMap.cs` (no fills, tags, exposure, sky, probes, `LightScale`). Do both together, or the base goes black.
3. `VotvDayNight.cs`, `VotvLightCuller.cs`, `VotvCaveGenerator.cs`, `VotvLightSwitch.cs`.
4. `VotvMovement.cs` numbers, body, gravity, stamina removal (with the `VotvSurvival` and `VotvTools` callers), then headbob, stride, zoom.
5. Fall, kick, mantle, then `VotvRagdoll.cs` and `VotvInteract.cs`.

The shaders need no change. `votv_surface`, `votv_triplanar` and `votv_terrain` all light through `ShadingModelStandard::Shade` with AO 1, so they follow the same ambient and probe path. `votv_terrain` leaves `m.AmbientOcclusion` at the init default. `votv_water` adds `litReflection*0.12` on top and darkens along with its inputs.

Quick offline check for step 2: `WorldData.Lights` for untitled_1 should gain exactly the hidden lamp-class lights. In the base box that is 18, with 26 `ambientLight_C` entries filtered at build time.

# Not checked
- Nothing was run in either game. Every s&box behaviour claim comes from decompiled code or HLSL.
- Not traced: runtime changes to the SpringArm lag, the ladder actor, `playerRagdoll_C` tuning, `comp_physicsImpact`, the 43 `PostProcessComponent`s, `PP_main`, lamp IES shapes, SkyLight curve colours, and the `grab` timeline curve.
- Agility and strength are ignored (assumed 0).
- The kick trace's object type index 3 is assumed to be physics bodies.
