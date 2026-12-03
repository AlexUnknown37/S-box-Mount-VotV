# VotV ATV (quad bike)

Recovered offline from the installed UE 4.27 cook (`VotV-WindowsNoEditor.pak`, v11). Sources: `/Game/objects/ATV` (`ATV_C`, parent `Pawn`), `/Game/objects/ATV_Child`, `/Game/objects/prop_atvUpgrade*`, `prop_atvWheel`, `prop_atvcarbattery`, `/Game/objects/misc/atvMap`, `/Game/main/enums/enum_physicalModules`, `/Game/main/lib_converters`, `/Game/meshes/newAtv/*`, `/Game/main/datatables/list_props`, `list_store`, `/Game/objects/prop_gascan*`, `prop_container`, `propInventory`, `prop_inventoryContainer_atv`, `kerfurOmega`, `/Game/umg/interfaces/ui_UI`, `/Game/umg/windows/ui_carmap`, `/Game/main/mainPlayer`, `/Game/main/mainGamemode`, `/Game/maps/untitled_1`, and the `[/Script/Engine.PhysicsSettings]`/input sections of the ini files packed in the pak.

Conventions are the same as in `docs/cave-generator.md`. Units are Unreal centimetres, kilograms, seconds and degrees. Axes are UE axes: X forward, Y right, Z up. A rotator is written (Pitch, Yaw, Roll). Kismet offsets are decimal offsets in `ExecuteUbergraph_ATV`, unless a function name is given. Anything marked **inferred** comes from UE 4.27 engine behaviour or from reasoning. It was not read from this cook.

**This is not a UE vehicle.** The cook has no `WheeledVehicleMovementComponent` or PhysX vehicle setup. `ATV_C` is a plain `Pawn` built from four simulated rigid bodies. A body, two front wheels and one rear axle are joined by `PhysicsConstraintComponent`s. Blueprint code drives it every tick by applying torque to the rear axle, steering the front-wheel constraint frames, and adding forces and torques to the body. There is no engine RPM, gearbox, clutch or brake torque. A marketplace `VehicleSystemPlugin` (`AVS_Vehicle`) is in the pak, but the ATV does not reference it.

## 1. Placement and variants

`/Game/maps/untitled_1` has exactly **one** ATV. It is export 2607, `ATV_C car1_2`.

| thing | value |
|---|---|
| root (`mesh`, export 39388) location | (-1953, 965, 6279) |
| root rotation | (0, -90, 0), so the ATV faces world -Y |
| instance override | `mesh.BodyInstance.COMNudge = (0,0,-90)` (class default -75). The tick replaces it anyway (§4.6). |
| `key` | `atv` |
| `containerKey` | `atv_inventoryContainer|atv` |
| `spawnedContainer` | `prop_inventoryContainer_atv_2` (export 30063). Its mesh is at (50522, 25017, 11458), out of the play area. It is a hidden storage actor (§8.4). |
| `tirescount` | 4 |

The same map has two loose props for the ATV. A spare `prop_atvcarbattery_2` is at (-2152, 1851, 6563). A spare `prop_atvWheel_2` is at (-1577, 674, 6266), rotation (0,-90,35).

Other placements:
* Many `untitled_N` maps (100, 103, 113…) also contain `ATV_C`. Some contain `prop_funGun_atv`. These look like old snapshots of the map (**inferred**). Treat `untitled_1` as the real map.
* `ATV_Child` only appears in `untitled_217`.
* The `list_props` row `atv` (spawn-menu tab `NewEnumerator2`, mesh `newAtv_body`) can also spawn the ATV.

`ATV_Child_C` is a subclass of `ATV_C` with wooden wheels. It only overrides component templates and one default:
* `frontWheel_L`, `frontWheel_R`, `backWheel_L` and `backWheel_R` use `/Game/meshes/woodenwheel/atvWoodenWheel_L|R` (L and R are swapped), with material `inst_woodwheel` and physical material `/Game/materials/phys/wood` (friction 0.6, restitution 0.2).
* `backWheelRoot` uses `atvWoodenWheel_Back` with `wood`.
* The default `skipTireUpdate = true` makes `updDirt` return before it touches any material.

## 2. Component hierarchy

`mesh` is the root. Every scene component below is a child of `mesh` unless it is indented further. Locations are relative to the parent. The non-scene components are `physicsImpact` (`comp_physicsImpact_C`, damage 0.1), `radarPoint` (green), the `svtarget1..3` tags ("vehicle", "atv", "car") and `NavigationInvoker` (generation 5000 / removal 10000).

```text
mesh                StaticMesh newAtv_body, SIMULATES, ObjectType Vehicle, 2000 kg override,
                    COMNudge (0,0,-75), pos/vel solver iters 32/24, ignores "sound";
                    OnComponentHit -> body impact (§6.1)
  Box               box ext (50,30,50) @ (0,0,125), NoCollision (unused)
  tp                billboard @ (0,0,100)      dismount teleport point, explosion origin
  lockB             constraint wheel_BL<->wheel_BR @(-70,0,30). Those names do not exist, so no-op (inferred)
  fuelbox           box ext 8 @ (50.76,0,77.82) rot (48.6,0,0), ObjectType trigger, tag "b/Fuel";
                    BeginOverlap with prop_gascan -> fuelUp; horn sounds attach here
  Billboard         @ (30,14.85,81.07) (unused)
  light_R           SpotLight @ (125,-24,50) rot (-10,0,0) hidden; cone 30/50, radius 500, I=1,
                    no inverse-square, light function mat_flashlight
    PointLight1     point I=10 r=50 falloff exp 12, no shadows, hidden (lens glow)
    eff_beeplight2  eff_carAlarm (alarm)          audio_lightzapR spark_Cue  eff_lightsparkR eff_spark_small
  light_L           SpotLight @ (125,24,50) rot (-10,0,0) hidden; cone 25/45, same settings
    PointLight, eff_beeplight1, audio_lightzapL, eff_lightsparkL    (mirror of light_R)
  eff_carSmoke      eff_carSmoke @ (40,0,70) params freq/color (damage smoke)
  playerHit         capsule r20 hh60 @ (-25,0,90), PhysicsOnly, ObjectType Vehicle, MassScale 0
                    = SEAT. OnComponentHit -> rider head impact (§6.1)
    lag             SpringArm len 0, location lag 25 (max 25), rotation lag 25, no collision test
      lagRot        SpringArm len 0 @ (0,0,45), rotation lag (speed from settings)
        Camera      FOV 100, PP blendable PP_main          => eye at (-25,0,135) in body space
          lagFl     SpringArm len 0; the player's flashlight light_R is attached here while driving
  Box1              box ext (8,15,8) @ (23,0,85)   "dashboard": lookAt shows stats (§9)
  handleAxis        arrow @ (33.07,0,92.61) rot (20,0,0)  handlebar pivot
    cq_handle       newAtv_parts_handle, NoCollision
      digitalMap    ChildActor atvMap_C @ (-6.43,0,11.87) rot (0,90,30)  hidden unless "map" upgrade
  potentialMovement arrow @ (0,0,120)  its forward = water thrust direction
  back              billboard @ (-70,0,30)   teleport target for backWheelRoot
  frontWheels       billboard @ (70,0,0)
    frontWheel_L    newAtv_parts_wheel_L @ (0,-60,0)  SIMULATES, MassInKgOverride 50 but bOverrideMass NOT set
                    (so ≈49 kg computed, §2.1), CCD, AngularDamping 1,
                    pm_tire, ObjectType Vehicle, ignores Pawn/Vehicle/trigger/fire/sound/Destructible
    frontWheel_R    newAtv_parts_wheel_R @ (0, 60,0)  same
    whr / whl       billboards @ (0,±60,0)  default front-wheel transforms
  Billboard2        unused
  ragdollNocollide  constraint with no components (no-op, inferred)
  modulesRoot       billboard
    module_bigLights   newAtv_upgrades_betterLights        (NoCollision, no shadow)
    module_front       newAtv_upgrades_impactDamageAbsorber  (bumper)
    module_belt        atvupgrades_seatbelt
    module_container   atvupgrades_storage (hidden by default)
    module_solar       atvupgrades_solarPanels
    module_floaties    newAtv_upgrades_floaties
    module_radio       atvRadio_radio
      radiobox      box ext (10,8,8) @ (30.93,26.85,65.63)  look target for the radio
    module_aircontrol  /Game/meshes/jet/aircontrol
  container         box ext (22,32,17) @ (-87.31,0,75)  look/use target of the storage upgrade
  unscrewPos        billboard @ (0,0,30)
  backWheels        billboard @ (-70,0,0)  default rear-axle transform
    backWheelRoot   newAtv_backWheels (rear AXLE, hidden, Wireframe override), SIMULATES,
                    PhysicsOnly, CCD, AngularDamping 1, pm_tire, mass NOT overridden
      backWheel_L   newAtv_parts_wheel_L @ (0,-60,0)  not simulating -> welded into the axle
                    (inferred), MassScale 0, kerfusWheel phys mat
      backWheel_R   newAtv_parts_wheel_R @ (0, 60,0)  same
  wheel1Nocollide / wheel1Nocollide1   mesh<->backWheel_L / _R, all free, collision disabled
  sounds            scene @ (0,0,70)
    audio_car_damage, _turbo, _drive_brake, _drive_loop, _stop, _start_Cue, _brakeLever, _drive_start
    Billboard4      battery panel spawn point (body space (0,0,70))
  eff_atvExhaust    eff_atvExhaust @ (-120.30,14.43,43.98) rot (-30,180,0), off by default
  tirePoint_FR/FL/BR/BL  box ext 10 @ (±77.58,±60,3), ObjectType trigger; empty-socket look targets
  spareTireBox      box ext 5 @ (90.97,0,66.03) rot (-14,0,0)
    spareTire       newAtv_parts_wheel_R_dec rot (0,0,-90)
  sus_BR1 @(-70, 60,0)  ── ax_BR1      (constraints, §3.2)
  sus_BL1 @(-70,-60,0)  ── ax_BL1
  sus_FR1 @( 70, 60,0)  ── ax_FR1
  sus_FL1 @( 70,-60,0)  ── ax_FL1
  radio             ChildActor prop_radio_atv_C @ (31.88,0,41.36)
  sitkerf           SkeletalMesh kerfurOmegaV1, anim kerfurOmegaV1_sitOnAtv, hidden, @ (0,0,-130)
                    rot (0,-90,0). Moves to z=-100 when the container upgrade is fitted.
    sitarrow
  backlights        billboard. Visible iff battery > 0 (propagates to children).
    eff_backlightR1/R2  eff_glow_red_med    @ (-123.14, ∓49.78, 55.31) scale (1.5,2,2)
    eff_backlightY1/Y2  eff_glow_orange_med @ (-123.14, ∓56.70, 55.13) scale (1,2,2)
    eff_backlightW1/W2  eff_glow_white_med  @ (-123.14, ∓43.09, 55.13) scale (1,2,2)
```

Timelines:

| timeline | length | curve | drives |
|---|---|---|---|
| `driveVolumeTL` | 3 s | `CurveFloat_0_1`, cubic 0→1 | drive-loop volume and pitch |
| `enginePitchTL` | 3 s | linear 0→1 | turbo pitch |
| `Timeline_0` | 0.5 s | linear 0→1 | zoom FOV |

Class defaults that matter:
* `speed 1000`, `speed_default 1600`, `speed_turbo 3200`. All three are overwritten (§4.2).
* `fuel 100`, `battery 100`, `health 100`, `brake true`, `turnForce -100`.
* `tires [T,T,T,T]`, `tiresDurability [100×4]`, `tiresDirt [0×4]`, `tiresFixes [3×4]`, `tiresTypes [0×4]`.
* `PrimaryActorTick.TickGroup = TG_PostUpdateWork`.

### 2.1 Meshes and collision

| mesh | render bounds (cm) | collision (BodySetup AggGeom) |
|---|---|---|
| `newAtv_body` | X -128.7..127.7, Y ±69.6, Z -12.9..94.3 | 16 convex hulls (seat, fenders, racks, nose, handle area). Slots: body `inst_newAtvBody`, parts `inst_newAtvParts`, chasis `inst_newAtvChassis`, engine `inst_newAtvEngine`. |
| `newAtv_parts_wheel_L` / `_R` | X,Z ±36.42; Y -25.1..5.96 (L) / -5.96..25.1 (R) | 1 sphere, **r = 35**, centred |
| `newAtv_backWheels` | X,Z ±36.42; Y ±75.15 | 2 spheres r = 35 at Y = ±60 |
| `newAtv_parts_handle` | X -12.3..8.3, Y ±41.6 | none |

The wheel spin axis is mesh Y. Visual wheel radius is 36.42 and collision radius is 35. Track is 120 (Y ±60). Wheelbase is 140 (X ±70). Wheel centres are at body-space Z = 0.

**Inferred** masses:
* Rear axle: UE computes it from the two spheres. 2 × (4/3·π·35³) = 359,188 cm³ at `pm_tire` density 1 g/cm³ gives 359 kg raw. UE 4.27 then applies `RaiseMassToPower` 0.75, which gives **≈ 82.6 kg**.
* Front wheels: the templates carry `MassInKgOverride 50`, but only `mesh` has `bOverrideMass = true` (read from the `frontWheel_L/R` BodyInstance). The override is therefore ignored and UE computes the mass from the r = 35 sphere: 179,594 cm³ → 179.6 kg raw → `^0.75` ≈ **49.1 kg** (inferred). For a port, 50 kg and 49 kg are the same thing.
* Welded `backWheel_L/R`: MassScale 0 (and `MassInKgOverride 0.001`, also without `bOverrideMass`), so they add nothing.

Sleep and solver settings (read from the BodyInstances):

| body | SleepFamily | CustomSleepThresholdMultiplier | pos / vel solver iterations |
|---|---|---|---|
| `mesh` | Custom | 0 | 32 / 24 |
| `frontWheel_L/R`, `backWheelRoot` | Custom | 0 | 32 / 20 |
| `backWheel_L/R` | default | default | 32 / 24 |

A sleep threshold multiplied by 0 means the simulated bodies never fall asleep (inferred from UE 4.27 `ESleepFamily::Custom` semantics). In s&box, keep the ATV bodies awake (or wake them every tick) and give the joints high iteration counts.

Physical materials (defaults otherwise: combine Average, inferred):

| asset | friction | restitution | density |
|---|---|---|---|
| `pm_tire` (front wheels, rear axle) | 4.0 | 0.1 | 1 |
| `kerfusWheel` (visual rear wheels) | 5.0 | 0.1 | 1 |
| `metal_barrel` (body with floaties) | 0.5 | 0.6 | 1.25 |
| `wood` (ATV_Child) | 0.6 | 0.2 | 1 |

Engine physics settings, from the packed ini:

| setting | value |
|---|---|
| `MaxAngularVelocity` | 7,200,000 deg/s, so wheel spin is effectively uncapped |
| substepping | on (`bSubsteppingAsync=True`), `MaxSubstepDeltaTime` 0.033333, `MaxSubsteps` 4 |
| `MaxPhysicsDeltaTime` | 0.041667 |
| `DefaultGravityZ` | -980 |
| `bEnablePCM` | False |
| `ContactOffsetMultiplier` | 0.1 |

Custom collision channels: `GameTraceChannel1` sound, `2` trigger, `5` fire, `7` water.

## 3. Physics model

### 3.1 Bodies

| body | mass | damping | notes |
|---|---|---|---|
| `mesh` | 2000 kg | default lin/ang 0.01/0 → set by tick | COM offset set every tick (§4.6) |
| `frontWheel_L/R` | ≈49 kg (computed, inferred; the 50 kg override is inactive) × MassScale | AngularDamping 1, but 17.5 while throttling (§4.4) | MaxDepenetrationVelocity 1 |
| `backWheelRoot` | ≈82.6 kg × MassScale (inferred) | same | the only driven body |

MassScale is 1.25 while any wheel touches something, otherwise 0.01 (§4.6). The `MaxAngularVelocity 1.0` in the wheel templates is ignored, because `bOverrideMaxAngularVelocity` is not set (inferred).

### 3.2 Constraints

Each wheel body has two constraints to `mesh`. At runtime, constraint frames come from the constraint component's world transform (`UpdateConstraintFrames`, inferred). The cooked `Pos1/Pos2` values, including the odd Z = -1122 on `sus_FL1`, are therefore irrelevant.

| constraint | bodies (1, 2) | linear | angular | drives |
|---|---|---|---|---|
| `sus_FR1/FL1/BR1/BL1` | wheel (or `backWheelRoot`), `mesh` | X, Y **Locked**. Z **Limited ±15**, soft (stiffness 100, damping 25), `bScaleLinearLimits=false` | all Free | Linear **position+velocity drive** on X/Y/Z: stiffness 400, damping 250, **PositionTarget (0,0,-50)**. Angular damping 100 written, but the drives are not enabled (inferred no effect). |
| `ax_FR1/FL1` | `mesh`, wheel | all Free | **Twist Locked, Swing1 Locked, Swing2 Free** (wheel spins about frame Y) | angular stiffness 10 / damping 5 TwistAndSwing. **Disabled**: no `bEnablePositionDrive`/`bEnableVelocityDrive` is serialized, so they stay at the default false (read from properties). An unused LinearDrive X/Y/Z stiffness 500 / damping 50 is also serialized, likewise without enable flags. |
| `ax_BR1/BL1` | `mesh`, `backWheelRoot` | all Free | same as front. Swing2 is switched by the brake (§4.5). Cone stiffness/damping 1. | damping 5, LinearDrive 500/50. Both **disabled** (no enable flags serialized). |

All of these constraints have `bDisableCollision = true`.

The suspension is therefore a ±15 cm vertical slider per wheel. A spring drive pulls the wheel toward -50, below the limit, so the wheel rests on the bottom stop until load compresses it (inferred). The drive and soft-limit units are PhysX D6 units after UE scaling. They are not N/cm, and the exact scale is in the open questions.

`updTires` (§7) breaks all eight constraints and rebuilds them (`SetConstrainedComponents`) after snapping the wheels back to their default transforms. That reset happens every time a tire is added or removed, and at construction and load.

### 3.3 Steering geometry (`setFrontWheelsOrientation(A)`, every tick)

```text
for i, (sus, ax) in [(sus_FR1, ax_FR1), (sus_FL1, ax_FL1)]:
    sus.SetConstraintReferencePosition(Frame2, sus.RelativeLocation)   # the rotation uses angle 0: net no-op
    pri = RotateAngleAxis((1,0,0), A*0.5, Z)
    ax.SetConstraintReferenceOrientation(Frame1, pri, Cross(pri, (0,0,-1)))  # = Z-rotated Y axis
```

The front-wheel yaw is therefore **0.5 × A** relative to the body. A comes from §4.3.

## 4. Per-tick logic (`ReceiveTick` → 32947)

The Kismet execution stack fixes the order. The pseudocode below follows that order. `dt` is `deltaSeconds`, stored at 44641.

```text
anyContact  = wheelsOnSurface.contains(true)          # §6.2
dirtVel = anyContact ? InverseTransformDirection(actor, mesh.velocity/50) : 0   # 32947

if fly:                                               # 33299, fly upgrade + honk held
    for b in mesh, frontWheel_R, frontWheel_L, backWheelRoot: AddForce((0,0,980), accelChange)

blocked = empty || brake || brokenn || underwater || battery <= 0          # 34680
if !blocked:
    turning = input_left || input_right
    vmax    = turning ? max(speed/1.25, 1000) : speed                      # 34881
    thr     = input_forward - input_back                                   # -1, 0, +1
    rate    = (torqAlpha > |thr|) ? 2000 : 1000                            # 35303
    torqAlpha = FInterpTo_Constant(torqAlpha, thr*vmax, dt, rate)
    if inWater: mesh.SetPhysicsAngularVelocityInDegrees((0,0,rotAlpha*50))  # 35489 (replaces)
    if isDriven:                                                           # 29949
        applyWheelTorque()                                                 # §4.1
        if inWater:
            d = Normal(Lerp(pm.fwd, pm.fwd*(1,1,0), 0.2))
            mesh.AddForce(d * (floater ? 0.5 : 0.1) * torqAlpha, accelChange=false)  # 30408
        if anyContact:                                                     # 30468
            h = |mesh.velocity.xy|
            mesh.AddForce(mesh.up * (-0.75*h/2), accelChange=true)         # downforce
            mesh.SetAngularDamping(Lerp(1, 5, clamp(h/2000, 0, 1)))
        else:
            mesh.SetAngularDamping(0.1)
    if hasAircontrol:                                                      # 28565 (any time, not only airborne)
        yawIn   = input_right - input_left
        pitchIn = input_forward - input_back
        mesh.AddTorqueInDegrees(mesh.right*(pitchIn*turnForce) + mesh.up*(-yawIn*turnForce),
                                accelChange=true)                          # turnForce = -100
# when blocked, torqAlpha keeps its value, and nothing above runs (no torque, downforce, air control)

steering()            # 38776, §4.3
handlebar()           # 38079, §4.3
engineSoundOff()      # 37896, §10
fuel()                # 37705, §5.1
exhaustParams()       # 35644, §10
solar()               # 43515, §5.2
distanceStat()        # 43092: if isDriven && |v|>10: save.stats.distance_driven += |loc-lastLoc|; lastLoc = loc
interpVel = VInterpTo(interpVel, mesh.velocity, dt, 20); lastVel = GetVelocity()   # 42891
flipTracker()         # 39447, §6.3; then previousUpVector = actor.up
unscrewProgress()     # 34591, §7.3
batteryDrain()        # 33562, §5.2
dirtVel_lerp = VInterpTo(dirtVel_lerp, dirtVel, dt, 2)                     # 32855
massScale = anyContact ? 1.25 : 0.01  -> backWheelRoot, frontWheel_L, frontWheel_R  # 29329
mesh.SetCenterOfMass( VLerp((0,0,-60), anyContact ? (0,0,-90) : (0,0,-60), tirescount/4) )  # 29622
```

### 4.1 Drive torque (`applyWheelTorque`)

The ATV is rear-wheel drive, with torque on the rear axle only:

```text
govern = 1 + max(|frontWheel_R.angVelDeg| - (turbo ? 4000 : 2000), 0) / 500
T = backWheelRoot.right * sign(torqAlpha) * |torqAlpha|^0.98 * 75 / govern * (1 + dt*15)
backWheelRoot.AddTorqueInDegrees(T, accelChange=true)          # angular ACCELERATION, deg/s²
if hasFloaties && inWater: mesh.AddForce(mesh.forward * torqAlpha, accelChange=true)
```

Notes:
* `^` is `MultiplyMultiply_FloatFloat` (power).
* The governor reads only the **front-right** wheel's angular speed.
* The `(1+dt*15)` factor makes acceleration depend on frame rate. It is about 1.25 at 60 fps.

Reference numbers (arithmetic from the formula; the speeds use r = 35):

| setup | torqAlpha target | base α = 75·tA^0.98 (deg/s²) | governor knee (front wheel) | speed at knee |
|---|---|---|---|---|
| stock | 1500 | 97,230 | 2000 deg/s | 12.2 m/s ≈ 44 km/h |
| stock turbo | 2250 | 144,600 | 4000 deg/s | 24.4 m/s ≈ 88 km/h |
| overcharged | 2000 | 128,900 | 2000 deg/s | 44 km/h |
| overcharged turbo | 5000 | 316,000 | 4000 deg/s | 88 km/h |

Above the knee, torque halves for every extra 500 deg/s. There are no gears, and the HUD figure is not real speed (§9). An **inferred** equivalent physical torque for the stock setup: axle inertia is about 2·(0.4·41.3·35²) ≈ 40,500 kg·cm², times MassScale 1.25. That gives roughly 8.6 kN·m at the axle, or about 24 kN at the contact patch. This is far above what is needed, so traction (μ = 4) and the governor dominate. Recalibrate this in s&box rather than port it literally.

### 4.2 Speeds and turbo

`updUpgrades` sets the speed values:
* `speed_default = hasChargedEngine ? 2000 : 1500`
* `speed_turbo = hasChargedEngine ? 5000 : 2250`

At spawn, `intComs_gamemodeBeginPlay` (26841) sets `speed = speed_default`. In the BeginPlay chain it runs before `updUpgrades`, so `speed` stays at the class value 1600 until the first `unturbo` (inferred ordering quirk).

`simulate_turbo(pressed)`:
* **Press** (24656): ignored if `empty||brake||brokenn||underwater||zapped||battery<=0` or `input_back`. Otherwise `turbo = true` and `speed = speed_turbo`. If moving: `audio_car_turbo` active (unless `isDown`) and `enginePitchTL.Play()`.
* **Release** (24895): if not blocked, `unturbo` (25134): `turbo = false`, `speed = speed_default`, turbo audio off, `enginePitchTL.Reverse()`.
* Pressing `atv_back` while in turbo calls `simulate_turbo(false)` (23649).

### 4.3 Steering

```text
# 38776
camYaw = clamp(InverseTransformRotation(actor, Camera.worldRot).yaw, -90, 90)
mouse  = clamp(camYaw/30, -1, 1)                                     # look 30° to steer fully
keys   = FInterpTo_Constant(rotAlpha, input_right - input_left, dt, 30)
rotAlpha = FInterpTo(rotAlpha, input_control ? mouse : keys, dt, 15)
# 38079
maxA = Lerp(45, 15, clamp(|frontWheel_R.angVelDeg|/5000, 0, 1))      # speed-sensitive lock
A    = rotAlpha * maxA
handleAxis.relRot = (20, A, 0)                                       # handlebar shows full A
setFrontWheelsOrientation(A)                                         # wheels turn A/2: 22.5° .. 7.5°
```

`input_control` selects the steering source:
* On mount it is the settings flag `atvMouseSteering`.
* While `atv_viewSteering` is held it is inverted (`!mouseSteering`). On release it goes back.

In water, the body yaw rate is set directly to `rotAlpha*50` deg/s (§4).

### 4.4 Throttle state and wheel damping (`sound_drive`, 48064)

```text
if zapped: return
newDrive = (input_forward || input_back) && !brake
if newDrive == isDrive or battery <= 0 or empty: return
isDrive = newDrive
d = isDrive ? 17.5 : 0
backWheelRoot/frontWheel_L/frontWheel_R.SetAngularDamping(d)     # 47877
if !isDown(): isDrive ? (drive_start on, drive_brake off, driveVolumeTL.Play)
                      : (drive_start off, drive_brake on, driveVolumeTL.Reverse)
```

While throttling, the wheels have angular damping 17.5. When coasting they freewheel with damping 0. **There is no service brake.** Speed falls off when `torqAlpha` decays to 0 at 2000/s, or when `atv_back` reverses torque.

### 4.5 Handbrake (`atv_brake` = toggle)

* 7344: `brake = !brake`. `audio_car_brakeLever` plays `leverOn` (brake) or `leverOff`.
* `brake → 7152`: `setBrake()`, `sound_drive()`, `torqAlpha = 0`.
* `release → 7215`: `setBrake()`, `sound_drive()`.

`setBrake`:
* `ax_BR1/BL1.SetAngularDriveParams(0, brake ? 1000 : 1, 0)`. The `ax_*` drives have no enable flags in the cook and nothing in `ATV_C` enables them, so this call has no effect (the flags are read from properties; the no-op follows from UE drive semantics).
* `ax_BR1/BL1.SetAngularSwing2Limit(brake ? Limited : Free, 1°)`.

The handbrake therefore **locks the rear axle to the body (±1°)**. The front wheels stay free. The default is `brake = true`, so a parked ATV holds. `loadBrake` re-applies the saved state.

### 4.6 Airborne tuning

These run every tick, whether or not the ATV is driven:
* **Wheel MassScale** is 1.25 with any contact and 0.01 in the air. Airborne wheels are almost massless, so the body can rotate freely for flips.
* **COM offset** is `VLerp((0,0,-60), contact ? (0,0,-90) : (0,0,-60), tirescount/4)`. That puts the COM 90 cm below the hull's computed COM on the ground with 4 tires, and 60 cm when airborne or with no tires.

## 5. Resources

### 5.1 Fuel

* `fuel` runs 0..100 and is saved.
* While `isDrive`: `fuel -= dt * (turbo ? 0.2 : 0.1) * diff_fuel` (37705), then `checkIfRunout()`.
* `diff_fuel` by `lib.getDifficulty()` (`setSett`): 0→0.75, 1→0.9, 2→1.0, 3→1.1, 4→1.25.
* At normal difficulty that is 1000 s of throttle per tank (500 s with turbo).

`isDown = fuel<=0 || health<=0 || underwater || battery<=0 || zapped`. `checkIfRunout`: if `isDown`, call `runout()`. `runout()`:
1. `isDrive = false`.
2. `audio_car_stop` on. drive_loop, drive_brake, turbo, exhaust and start_Cue off. `turbo = false`.
3. `fuel = max(fuel,0)`, `health = max(health,0)`.
4. `empty = fuel<=0`, `brokenn = health<=0`, then `updBattery()`.

Refuelling is **instant and one-shot per overlap**:
* `fuelbox` OnComponentBeginOverlap (ubergraph 7097) does `Delay(0)`, then at 16 casts the other actor to `prop_gascan_C` (subclasses included). On success it calls `fuelUp(gascan)`.
* `fuelUp` calls `gascan.getFuel(ref fuel, 100, out hasFueled, out changed)`. If `changed`: `empty = false` and `PlaySound2D(fuel1, 1, 0.5)`.
* There is no per-tick transfer. To refuel again the can has to leave `fuelbox` and enter it again.

`prop_gascan.getFuel(ref currentFuel, maxFuel, out hasFueled, out changed)` (the `maxFuel` parameter is 100 from the ATV; `@maxFuel` is the can's own field):

```text
cf = currentFuel
if can.amount > 0:
    add = min(can.amount, can.@maxFuel, maxFuel - cf)          # 143..235
    currentFuel += add / 1.0                                   # VictoryFloatPlusEquals, by reference
    can.amount = max(can.amount - (maxFuel - cf), 0)           # 360..494
    hasFueled = true; changed = (cf != currentFuel)
else:
    hasFueled = false; changed = false
```

Quirk: the can loses `maxFuel - cf` (what the tank lacked), not `add`. The two differ only when `can.@maxFuel < can.amount` or the can holds less than the tank lacks (then both clamp to 0, which is the same thing).

| can | `amount` | `maxFuel` | store row (price, size, subcategory) |
|---|---|---|---|
| `prop_gascan` (`gascan`) | 100 | 100 | `gascan` 50, size 1, "Containers" |
| `prop_gascan_mini` | 256 | 256 | not in store |
| `prop_gascan_big` (`fueltank_0`) | 0 | 10000 | `fueltank_0` 300, size 25, "Other" |
| `prop_gascan_big_full` (`fueltank_0f`) | 10000 | (parent 10000) | not in store |
| `prop_gascan_funny` | (parent 100) | 0 | not in store. `add` is always 0, yet the can still drains. |

Price multiplier of a can: `Lerp(0.1, 1, amount/100)`. `prop_gascan.gascanFuel` is the can-to-can pour (LMB/RMB while holding a can, per the `list_props` description). It does not involve the ATV.

### 5.2 Battery

`battery` is 0..100. **-1 means no battery installed.** `≤ 0` counts as dead for `isDown`/`blocked`.

Drain each tick while `battery > 0` (33562):

```text
base   = dt/20
lightsD = lights ? base / (hasBigLights ? 5 : 2.5) : 0
turboD  = turbo  ? base / (has_alternator ? 6 : 4)  : 0
engine  = has_alternator ? 0 : (isDriven ? base/10 : 0) + (isDrive ? base/8 : 0)
energyWaste = (engine + turboD) * (hasChargedEngine ? 2 : 1) + lightsD
battery = clamp(battery - energyWaste, 0, 100)
```

Stock idle with the rider seated drains 0.005/s, about 5.5 h per charge. Throttle adds 0.00625/s and lights add 0.02/s.

Solar charge (43515) runs if `battery >= 0 && hasSolar`:
1. Trace from `tp.TransformLocation(RandomPointInBox(±50,±50,±25))` along `-5000 * RandomUnitVectorInCone(sun.forward, 90°)` (toward the sun) against `lib_obj.obj_static` objects.
2. If not occluded, `!isDriven` and `battery < 100`: `battery += dt/30 * max(sun_height*2 - 1, 0)`. The code also sets `empty = false` here, which clears the **fuel** flag (a bug; keep it or decide to fix).

Swapping batteries:
* Holding a `prop_atvcarbattery` and using it on the ATV (`playerUsedOn`, 11486):
  * If `battery >= 0`: hint "Battery is equipped".
  * Otherwise: `battery = prop.battery`, destroy the prop, play `toolboxFix_Cue`, `updBattery`.
* Removing a battery needs a wrench or power tool (§7.3). It spawns `prop_atvcarbattery` (with `battery`) at `Billboard4` and sets `battery = -1`.
* `updBattery`: `backlights.visible = battery>0`, then `Upd Lights`.

The battery prop itself: `battery 100`, `heat`. `fireDamage` heats it. At `heat ≥ 1` it explodes (`explosion_C`, fireStrength 2, fuel 15, scale `Lerp(0.25,1,battery/25)`) and sets battery to 0. Price multiplier `Lerp(0.5,1,battery/100)`. It cannot be picked up while a cable pin is plugged.

### 5.3 Health, smoke, damage

* `health` runs 0..100. `updHealth` clamps it to ≥ -1.
* `a = 1 - clamp(health,0,100)/100`.
* `eff_carSmoke`: `freq = Lerp(0,4,a²)`, `color = Lerp(grey 0.5, dark 0.1, a)`, then activate.
* Repairs: `toolboxCanFix = health < 100`, `toolboxFixTime = Lerp(15, 3, health/100)` s. `toolboxFix` sets `health = 100`, `brokenn = false`, plays `car_fix`.

`atvBlink`, every 0.15 s, only when `health ≤ 0.8`:
1. Twice, with probability `Ease(0.1, 0.001, health/100, EaseOut, exp 3)`, a random delay of 0–0.05 s.
2. Then zap `light_L` or `light_R`: play spark, emit sparks, and hide light plus point light for 0.05–0.25 s.

## 6. Collisions, damage, airtime

### 6.1 Impact damage (`impulse(J)`, 24217)

Callers:
* `mesh` OnComponentHit, debounced by `imp`, which resets after 0.1 s (24097). It also sets `bodyIsOnTheGround = true` for 0.1 s and calls `checkAirtime`.
* `playerHit` (seat capsule) OnComponentHit (20829), which also shows a debug hint "head".
* `addDamage(actor,dmg,hit,impact)` → `impulse(impact + hit.Normal*10000*dmg)`.
* `exploded(dmg,loc)` → `impulse(SetLength(loc-actorLoc, 10000*dmg))`, plus for each tire i: `damageWheel(i, dmg/(dist(tire_i,loc)/50)*rand, tire_i)`.

```text
v = |J| / 500000                       # J in kg·cm/s → v>1 ≈ Δv > 2.5 m/s on the 2000 kg body
if v > 1 and GlobalTimeDilation <= 1:  # 19643
    old = health
    dmg = v * 2 * getBumperMult(J)     # bumper: clamp(dot(normal(J), actorForward), 0, 1), else 1
    health -= dmg; updHealth()
    if dmg > 0: audio_car_damage.Activate()
    if v > 4 and player and isDriven and !hasBelt:        # eject
        sittingKerfuro.getOffCar(true)
        prevPlayer.punch(interpVel/2, interpVel/2, 'head', 0, 0)
    if health <= 0 and old >= 0: explode(actor.forward*1000 + (0,0,1000))
```

`explode(_)` (23675):
1. If a player is valid: the kerfur gets off, and `prevPlayer.punch(interpVel/2, …, 'head')`.
2. Spawn `explosion_C` at `tp` with shake `shake_explosion_C`. The vector argument is unused.

Car bomb: `trap` is a saved flag. Pressing forward with `trap` set waits 0.5 s, then does `trap = false`, `health = 0`, `updHealth`, `explode((0,0,250))` (23584).

`hitActor` (OnActorHit): `v = mesh.velocity + J / (mass/-5)`. If `|v| > 100` and the other actor is `actorChipPile`, call `turnToPile(v/1.5)`.

Fire, ignite, microwave, lightning, kick and crowbar events do nothing on the ATV. §14 has the full list of no-op events.

### 6.2 Wheel contact and tire wear

Ground contact comes from **hit events, not traces**. Each wheel's OnComponentHit sets `wheelsOnSurface[i] = true`. A retriggerable 0.1 s delay clears it again. Index order everywhere is **0 = FR, 1 = FL, 2 = BR, 3 = BL**.

| component hit | ubergraph | action |
|---|---|---|
| `frontWheel_R` | 9168 | `processTire(0)`, `checkAirtime`, set [0] |
| `frontWheel_L` (bound as `frontWheelRoot`) | 9123 | `processTire(1)`, `checkAirtime`, set [1] |
| `backWheelRoot` | 8120 | picks 2 or 3 by the sign of `dot(hit - comp.loc, comp.right)` for `processTire`, sets both [2] and [3] |
| `backWheel_R` | 15037 | `processTire(2, comp, J)`, `checkAirtime`, set [2], RetriggerableDelay 0.1 → clear [2] |
| `backWheel_L` | 14864 | `processTire(3, comp, J)`, `checkAirtime`, set [3], RetriggerableDelay 0.1 → clear [3] |

The `backWheel_L/R` handlers only matter when **one** rear tire is left. Only then is that tire `QueryAndPhysics` and `backWheelRoot` `QueryOnly` (§7.1). With both rear tires present the axle's two spheres take all contacts and wear, through 8120. With no rear tire nothing touches at the back. That a welded, non-simulating child still raises its own hit event is UE behaviour (inferred). All five components have `bNotifyRigidBodyCollision = true`.

`processTire(i, comp, J)`:

```text
a = |J / mesh.mass| / 100 / 1.5
if a > 1: damageWheel(i, a, comp)                               # Δv > 1.5 m/s
else:
    d = (|J/mass|/10) * (|mesh.velocity|/5000) * |dirtVel_lerp - dirtVel|
    if d > 1: makeDirtTire(i, d, comp)
```

`damageWheel` is a DoOnce per index that reopens after 0.25 s:
1. `tiresDurability[i] = max(tiresDurability[i] - dmg, 0)`.
2. If it reaches ≤ 0: `ejectWheel(i, comp)`.
3. `sound_tireDamage(comp)` plays `damage_rubber_Cue`.

`ejectWheel`:
1. Spawn `prop_atvWheel` at the tire transform with its durability, dirt and `fixes-1`.
2. Copy the linear and angular velocity onto it.
3. `tires[i] = false`, `updTires`, play `damage_metal_light_Cue` (volume 2, pitch 0.9).

`makeDirtTire` is a DoOnce per index (0.25 s). It calls `diretTire`:
* `tiresDirt[i] += d/5000`, clamped 0..1.
* Trace against `mesh` from `wheel + (wheel-actor)*0.25 - (0,0,50)` along a random up-cone ×500. If it hits: body `dirt += d/5000`, clamped.
* `updDirt`.

Cleaning (`cleanSponge`): `dirt -= clean*0.003`, plays `poop_Cue` (0.1, 2). On the wheel prop the rate is `clean*0.01`.

`updDirt` (skipped if `skipTireUpdate`):
* `mesh` CustomPrimitiveData[0] = `dirt`.
* For each wheel i: material = `lib_converters.getTireDamage(tiresFixes[i])` (3 → `inst_newAtvWheel`, 2 → `_dmg1`, 1 → `_dmg2`, 0 → `_dmg3`), CPD[0] = `tiresDirt[i]`.

### 6.3 Airtime and flips

`checkAirtime` runs on every wheel hit, every `mesh` hit (24078, reached through `push 24078` in the 24097 handler) and every water change. The `steppedOn` interface event (entry 24077) is a bare `pop`, so it does **not** call it:
* `airtimeTimer()`, then `if !landed && isDrive: landed = true`.

`airtimeTimer`:
* `grounded = anyContact || !mesh.awake || !isDriven || !landed || inWater || underwater || anyTireMissing || bodyIsOnTheGround`.
* Not grounded and not yet `isInAir`: `isInAir = true`, `canDoFlip = false`, `upVector = actor.up`. A Delay(0) loop then adds `dt` to `airtime` every frame.
* On landing: if `airtime > 1`, show hint "Airtime: {a}" and award achievements `atvStunts`, `atvair_1` (>1 s), `atvair_2` (>3), `atvair_3` (>5), `atvair_4` (>10). Then `airtime = 0`.

The flip tracker (39447) runs while `isInAir`:
* It measures `DegAcos(dot(-up, previousUp)) * sign(dot(fwd, previousUp)) + 180` relative to `prevDot`.
* `canDoFlip` arms when `dot(up, previousUpVector) < -0.5`.
* `isFrontflip` comes from the sign of `dot(mesh.right, angVel)`.
* A completed half-turn in the armed direction awards `frontflip` or `backflip`.

This is cosmetic.

**Flip-over recovery:**
* The ATV blueprint has no auto-righting code. A flipped ATV must be pushed back by physics or teleported.
* `teleportVehicle(loc, rot)` sets the actor, then moves `frontWheel_R/L` to `ax_FR1/FL1` and `backWheelRoot` to `back`. `trigger_vehtp` and `soltomiaCleaning` call it.
* `teleportVehicleAdvanced` and `vehicleGetParts` save and restore all four body transforms.
* `wakeUp` (2 s timer) wakes `mesh` if `backWheelRoot` drifts ≥ 20 cm from `backWheels`.

### 6.4 Water

* `enterWater(w)` / `leaveWater(w)`: forward to `player.enter/leaveWater` (sic), set `inWater`, then `checkAirtime`.
* `enteredTheWater`: `underwater = !floater`, play `audio_car_stop`, `unturbo`, `checkAirtime`. Without floaties, submerging kills the engine through `isDown`.
* `exitTheWater`: `underwater = false`.
* Floaties: `floater = true`, body physical material becomes `metal_barrel`, and the extra water thrust from §4.1 applies. Buoyancy itself comes from the `waterVolume` actor (inferred; `overlayBoyancy` returns false/0).

## 7. Tires, spare, unscrewing

### 7.1 `updTires` (runs at construction, BeginPlay, load and every tire change)

1. `setWheelsType()`. On April 1st (`Now()` day 1, month 4) it swaps all wheel meshes to `/Game/meshes/newAtv/rofl/atvSquareWheels*`. Otherwise it calls `wheelTypeToMesh` for indices 0..2, which is an empty function (`tiresTypes` is unused).
2. Front wheel i:
   * `visible = tires[i]`.
   * Collision: tire present → `QueryAndPhysics`, else `QueryOnly`.
   * Pawn response: Block if present, Ignore if not.
   * `tirePoint_*`: NoCollision if present, QueryOnly if not.
3. Rear:
   * `backWheelRoot` is visible and `PhysicsOnly` only if **both** rear tires are present. Otherwise it is `QueryOnly`.
   * `backWheel_R` is visible iff tires[2]. It is `QueryAndPhysics` only when it is the single remaining rear tire, else `QueryOnly`. `backWheel_L` mirrors this.
4. Break all eight `sus_*`/`ax_*` constraints:
   * Snap `backWheelRoot` to `backWheels` and the front wheels to `whr`/`whl`.
   * Reset `sus_*` relative locations to (±70, ±60, 0).
   * Re-link the constraints, plus `wheel1Nocollide*`.
5. `tirescount = count(tires)`, then `updDirt`.

### 7.2 Putting tires on and the spare

All of this goes through `playerUsedOn` while holding the item:
* **Upgrade prop:** if its `module` is already in `modules`, show hint "This upgrade is equipped". Otherwise add it, `updUpgrades`, destroy the prop and play `drive_in`.
* **Wheel prop, looking at `spareTireBox`:**
  * If the slot is free, store durability, dirt and fixes, set `hasSpareTire`, and destroy the prop.
  * Otherwise show hint "Spare tire slot is occupied".
* **Wheel prop elsewhere:**
  * `durability > 0` and looking at an empty `tirePoint_*`: `putTire` is instant. It checks the socket ("Not a socket" / "The socket is occupied"), copies the values in, then `updTires` and destroys the prop.
  * Broken wheel: hint "The wheel is broken".
* **Taking the spare:** action option 7 while looking at `spareTire` spawns a `prop_atvWheel` in the player's hands.

Wheel prop (`prop_atvWheel`):
* Defaults: `durability 100`, `fixes 3`, mesh `wheelProp`.
* `toolboxCanFix` needs `durability < 100 && fixes > 0`. Otherwise hint "This tire cannot be repaired".
* `toolboxFix` sets durability to 100. Fix time is 10 s. Price multiplier 0.25.

### 7.3 Unscrewing (wrench `tool_w` or `powertool`)

* **`powertool`** calls `unscrewPanel(getUnscrewSpawn())` instantly.
* **`tool_w`**:
  * Looking at a present tire (or at nothing, provided a battery is present), it starts the unscrew widget `ui_linearProgress`.
  * `sawSound` timer every 0.8 s.
  * Each tick while fire is held and the trace is still blocking: `UnscrewProgress += dt/10`. That is 10 s in total.
  * At ≥ 1 it calls `unscrewPanel`.
  * If the player lets go: `resetUnscrew`.
* `unscrewPanel(at)`:
  * With a tire targeted: spawn a wheel prop with its values, `tires[i] = false`, `updTires`, play `car_fix`.
  * Otherwise, if `battery >= 0`: spawn the battery prop at `Billboard4`, set `battery = -1`, play `car_fix`.
  * Hints: "No wheel", "No battery".

## 8. Rider: enter, exit, camera, input

### 8.1 Interaction menu

`getActionOptions(component)` (looking at the ATV body) returns options `['sit','upgrades']` labelled "Sit", "Upgrades". Special components take priority, in this order:

| component | options |
|---|---|
| radio (`radiobox`) | enum option 4 |
| `spareTireBox` | none |
| `spareTire` | option 7 |
| a wheel | sets `lookAtTire` |
| a `tirePoint` | sets `lookAtTireSocket` |
| `container` | option 4 |

The same function caches the key display names for the HUD.

* `actionName('upgrades')` opens `gamemode.objectViewer` with `ui_objectUpgrades`. Taking an item calls `upgradeTake` → `takeOffUpgrade(player, name)`. That spawns the module's prop class (`lib.physModToActor`) into the player's hands, removes the module and calls `updUpgrades`.
* `actionName('sit')` mounts (46282).

### 8.2 Mount (46282 → 5312)

```text
player.input_use = false
if |player.fallVeloc.z| >= 800:                    # landed hard on the seat
    zero velocity, face ATV yaw, teleport to playerHit, player.punch((0,0,150)), PlaySound2D(flesh_impact_3)
    return
if player holding something: hint "Cannot drive while holding an object"; return
if playerHit.GetOverlappingActors() non-empty: hint "Cannot get on"; return
hide every actor in `hides`
player = prevPlayer = rider; rider.Capsule.SetMassScale(0)
rider.AttachToActor(ATV, KeepWorld); rider.SetActorLocationAndRotation(playerHit.world)
rider.input_alt = false; rider.unzoom(); rider.SetActorHiddenInGame(true)
PlayerController(0).Possess(ATV)                    # the ATV pawn now receives input
light = rider.light_R; light.AttachTo(lagFl)        # the rider's flashlight follows the ATV camera
isDriven = true
then, in this order:
    rider.justDropped = true; rider.simulate_useReleased()
    checkIfRunout(); input_control = mouseSteering; rider.flashlight = false; rider.Flashlight Update()
    rider.stopMovement(); landed = false
    allKerfuros = all kerfurOmega_C; each.tryToOccupyCar(ATV)    # kerfur NPC passenger
    rider.atv = ATV; rider.lastLoc = cameraLoc; lib.setEvent(true)
    bind rider.faint -> fainted (= dismount)
    setSett(settings); Camera.PostProcessSettings = rider.Camera.PostProcessSettings; driven()
    next frame: rider.dropGrabObject(); HUD umg_carmap visible
        if !zapped && !isDown: audio_car_start_Cue, audio_car_drive_loop, eff_atvExhaust active
```

### 8.3 Dismount (`dismount` → 45871 → 45296)

Triggers: the `dismount` key, the rider fainting, or `fainted`.

```text
rider.atv = null; rider.DetachFromActor(KeepWorld); rider.Capsule.SetMassScale(1)
isDriven = false; dismounted()
unhide `hides`; Possess(rider); rider visible
rider.teleportWObackrooms(tp.location); rider.K2_TeleportTo(tp.location, (0,0,0))
light.AttachTo(rider.lag_fl); HUD umg_carmap hidden
stop start_Cue, turbo, exhaust, drive_start, drive_loop, drive_brake
input_* = false; sound_drive(); unturbo(); rider.playermodel visible; unzoom()
if !isDown: audio_car_stop
rider.lastLoc = cameraLoc; lib.setEvent(false); unbind faint; sittingKerfuro.getOffCar(false);
each kerfur.failCar(); landed = false; player = null
```

### 8.4 Camera

* Eye position is body-space (-25, 0, 135): the seat capsule plus `lagRot`.
* `lag` gives 25-speed positional lag, capped at 25 cm.
* Mouse (25881):
  * `lagRot.relPitch = clamp(pitch - mouseY*sens*2, -89, 89)`.
  * `lagRot.relYaw += mouseX*sens*2`. Yaw is not clamped.
  * Then `lagFl.worldRot = Camera.worldRot`.
  * `invX`/`invY` are read from settings but never used.
* `setSett` (§8.7): `lagRot.CameraRotationLagSpeed = Lerp(0, 15, 1/settings.mouseSm)`, copied to `lagFl`.
* Zoom (`atv_zoom` hold): `Timeline_0` 0.5 s. `FOV = Ease(defaultFOV, defaultFOV/2.5, t, EaseInOut exp 3)`.
* `addCamRot(pitch,yaw)` adds to `lagRot` for external callers.

### 8.5 Storage container (upgrade 12)

`createContainer` runs 0.2 s after BeginPlay and on load. It ensures a hidden `prop_inventoryContainer_atv` exists, keyed `atv_inventoryContainer|<atv key>`. It is spawned at (0,0,-1000) with `static = true` and collision off. It is re-found by key, or by any instance as a fallback, with hints if that fails. Using the `container` box opens `gamemode.openPropInv(spawnedContainer)` (12560).

`prop_inventoryContainer_atv` (parent `prop_container`):

| field | value |
|---|---|
| `name` / `key` defaults | `atvcontainer` / `atv_inventoryContainer` |
| sounds | `sound_open` `/Game/audio/newsounds/effects/metalContainerOpen`, `sound_close` `metalContainerClose` |
| `usableVolume` template | BoxExtent (35,20,20). **Dead value**: `prop_container`'s construction script runs `usableVolume.SetBoxExtent(volume)`, and the child leaves `volume` at the parent default (25,25,25). The placed instance in `untitled_1` (export 15098) stores BoxExtent 25,25,25 with `UCSModifiedProperties: BoxExtent`, which confirms this. |
| `list_props` row | `atvcontainer`: mesh `drivebox_bbox`, tab `NewEnumerator1`, no display name |

Capacity (`propInventory.init`, called from `prop_container.spawned`):

```text
maxVol = propInventory.customVolume > 0 ? customVolume
       : (2*volume.X) * (2*volume.Y) * (2*volume.Z) * volumeMult * volumeMult
```

`propInventory` defaults are `volumeMult 1`, `customVolume` unset (0), `maxVol 1000` (overwritten by `init`), `maxLoot 10`. For the ATV container that gives **maxVol = 50·50·50 = 125,000**. `addObject` accepts an item when `lib.Get Volume(item mesh) + currVol <= maxVol`. The `lib.Get Volume` rule (presumably mesh-bounds volume in cm³, inferred) was not decoded, because the `main~lib` bytecode dump is incomplete. Its unit decides how many items fit.

### 8.6 Input map

Default bindings come from the packed ini. VotV also has its own rebinding through `lib.getKeybindFromName`.

| action | default key | behaviour |
|---|---|---|
| `atv_forward` / `atv_back` | W / S | hold. Sets `input_forward/back`, gated by `empty||brokenn||underwater||zapped||battery<=0`. When gated by `zapped`, also plays `eff_metalSpark` + `sparkLong_Cue` at the handlebar. Then `sound_drive`. |
| `atv_left` / `atv_right` | A / D | hold, same gate |
| `atv_turbo` | LeftShift | hold (§4.2) |
| `atv_brake` | SpaceBar | **toggle** handbrake (§4.5) |
| `atv_lights` | F | toggle `lights`. `Upd Lights` forces `lights = false` if battery ≤ 0. Plays `flashlight` (0.5, 0.5), plus `button_atvFlashlight` when turning on. |
| `atv_honk` | LeftAlt | press: `atvHorn_in` attached at `fuelbox`, `input_alt = true`, and `fly = hasFly`. Release: `atvHorn_out`, `fly = false`. |
| `atv_viewSteering` | LeftControl | hold to invert mouse/keyboard steering |
| `atv_zoom` | X | hold zoom |
| `atv_use` | E | if the rider's trace hits `radiobox`: `rider.useSelectedAction()`. Otherwise hint "Interactions except the radio are not supported at the moment". |
| `atv_fall` | C | `prevPlayer.punch(0…)`, a zero-strength punch (purpose unknown) |
| `dismount` | Escape | dismount |
| `fire` / `rotate` | LMB / RMB | forwarded: `rider.simulateLMB/RMB(pressed)` |
| `mouseX` / `mouseY` | axes (Y scale -1) | camera (§8.4) |

### 8.7 Settings (`setSett(settings)`)

Called on mount (6413, with `gamemode.save_main.settings`) and from `intComs_settingsApplied(settings)` (18871). The second path runs **every time the player applies settings**, mounted or not. It is followed by `Delay(0)` → 124: if `player` is valid, `Camera.PostProcessSettings = player.Camera.PostProcessSettings`.

```text
lagRot.CameraRotationLagSpeed = Lerp(0, 15, SafeDivide(1, s.mouseSm)); lagFl.CameraRotationLagSpeed = same   # 0..147
invX = s.invertX; invY = s.invertY                                  # stored, never read
mouseSteering = s.atvMouseSteering                                  # 274
diff_fuel = [0.75, 0.9, 1.0, 1.1, 1.25][lib.getDifficulty()]        # 302..599
r = s.atvTirePropCollide ? 2 (Block) : 0 (Ignore)                   # 608..858
frontWheel_L / backWheelRoot / frontWheel_R .SetCollisionResponseToChannel(5, r)
tex = LoadImageFile(lib.GetAssetFolder() + "/atvDecal.png")         # 949..1087
decalTexture = tex
if IsValid(tex): tex.Filter = 0 (TF_Nearest); TextureUpdateResource(tex)
                 decal_dynmat.SetTextureParameterValue('tex_decal', tex)
else:            decal_dynmat.SetTextureParameterValue('tex_decal', null)
```

* Channel 5 is `ECC_PhysicsBody` (engine channel index, inferred from UE's `ECollisionChannel` order). **`atvTirePropCollide` decides whether the tires hit simulated props.** The body `mesh` keeps its template response.
* `decal_dynmat` is created in BeginPlay: `mesh.CreateDynamicMaterialInstance(0)` (27579), which is element 0 of `newAtv_body` (slot "body", `inst_newAtvBody`). The user decal is a PNG in the game's asset folder. In s&box, a per-client cosmetic file texture is the natural fit. It should not be synced.
* `mouseSteering` is copied into `input_control` only on mount. A settings change while seated takes effect at the next mount or `atv_viewSteering` release.

### 8.8 Kerfur passenger (`kerfurOmega_C`)

The ATV side is in §8.2/§8.3/§6.1. The kerfur side, read from `/Game/objects/kerfurOmega`, is below. It belongs to the kerfur NPC and can be left out of an ATV-only port. In that case drop `allKerfuros`, `sittingKerfuro`, `sitkerf` and the calls listed here.

```text
# ATV mount (5007..5307): allKerfuros = GetAllActorsOfClass(kerfurOmega_C) (6829); each.tryToOccupyCar(ATV)
tryToOccupyCar(car):  if state == 0: state = 6; occupyCar = car; move(false)
# kerfur behaviour, state 6 (ubergraph 17464): AI MoveTo(occupyCar, acceptance 20)
#   OnSuccess (8110) -> sitOnCar(occupyCar);  OnFail (8082) -> nothing (stays in state 6)
sitOnCar(car):
    car.allKerfuros.Remove(self); each remaining.failCar(); car.allKerfuros.Clear()   # first one to arrive wins
    CharacterMovement.SetMovementMode(None); AttachToActor(car, KeepWorld x3, weld)
    dropObject(); SetActorLocationAndRotation(car.sitarrow.worldLoc, car.sitarrow.worldRot)
    SetActorEnableCollision(false)
    car.sittingKerfuro = self          # the ONLY writer of ATV.sittingKerfuro besides dismount's reset
    anim.isOnAtv = true; Mesh.bAbsoluteRotation = false; Mesh.relRot = (0,-90,0)
failCar():            if state == 6: occupyCar = null; state = 0; move(false)
getOffCar(kill):
    DetachFromActor; SetActorEnableCollision(true); SetMovementMode(Falling)
    SetActorLocationAndRotation(occupyCar.playerHit.worldLoc, (0,0,0))
    state = 0; move(false); occupyCar = null; anim.isOnAtv = false; Mesh.bAbsoluteRotation = true
    if kill: addDamage(null, 100, emptyHit)
# ATV dismount (45515, 4618..4909): sittingKerfuro.getOffCar(false); each allKerfuros.failCar();
#                                   sittingKerfuro = null; allKerfuros.Clear()
# ATV ejection/explosion (20382, 22185): sittingKerfuro.getOffCar(true)
```

* Only kerfurs in state 0 respond. The state enum names were not resolved, so "idle/follow" is inferred.
* **`sitkerf` is never made visible.** No code in `ATV_C` or `kerfurOmega_C` touches its visibility. It is only a hidden anchor: `updUpgrades` moves it to z = -100 with the container (2189), which moves its child `sitarrow`, the real seat transform. The visible passenger is the kerfur actor itself.
* While seated, the kerfur's own tick skips its floor-alignment code (`anim.isOnAtv` checks at 28527, 29507 and in its rotation function).

### 8.9 Coupling with `mainPlayer` and `mainGamemode`

| where | what |
|---|---|
| `mainPlayer` 70929 | Footstep code: `if IsValid(atv): skip lib.step(...)`. No footstep traces or sounds while seated. |
| `mainPlayer.firstPersonBodyAnimation` → 110511/110470 | If not already in an FPB animation: `atv.dismount()`, `ladder.drop()`, `unsit()`, `UnCrouch()`. Any first-person body animation (sit, ladder etc.) forces a dismount. There is no IsValid guard; a null `atv` is a no-op call (inferred). |
| `mainPlayer` | Nothing else reads `atv`. `addCamRot`, `isDriven` and `torqAlpha` are not used by `mainPlayer`. |
| `mainGamemode` 6604, 52905, 92216 | `car = GetActorOfClass(ATV_C)`. 92216 retries every frame (`Delay(0)` loop to 92216) until one exists. **This assumes one ATV per world.** `@car` is never read inside `mainGamemode` itself; other blueprints may read `gamemode.car` (not searched). For multiplayer or multi-ATV, replace it with a registry of ATVs or with the player's `atv` reference. |
| `mainGamemode` 63973..64415 | Positions `playerInterface.umg_carmap.minimaps` from `umg_carmap.beacons` (§9.1). |

## 9. Look-at text (HUD)

`lookAt` returns (text, number):
* Radio: "Radio".
* Wheel: "Durability: {d}%".
* Empty socket: "Tire socket {n}".
* "Spare tire slot". Spare tire: "Durability: {a}".
* "Container".
* Otherwise one of three:
  * **`Box1` (dashboard):** "Fuel / Speed {spd} km/h / Power {torqAlpha} / Health / Brake / Battery {x}% or 'Empty slot' / Energy waste {energyWaste/dt} u/s". `spd = avg(|ωFR|,|ωFL|) deg/s · 70 · 2 · π · 0.2 / 10000`. That is about 0.4× true speed and is kept as a display quirk.
  * **`fuelbox`:** "Fuel: {f}".
  * **Anything else:** the controls help text (drive, dismount, toggle brake, turbo, lights, view steering, zoom, honk).

### 9.1 Beacon compass strip (`gamemode.playerInterface.umg_carmap`)

The ATV only toggles it: `SetVisibility(3)` (HitTestInvisible, by `ESlateVisibility` order) at mount (3077) and `SetVisibility(1)` (Collapsed) at dismount (4077). Its default in `ui_UI` is Collapsed. The widget is `/Game/umg/windows/ui_carmap` (`ui_carmap_C`), placed full-screen in `ui_UI`'s canvas (anchors 0..1).

* Layout: a strip in `CanvasPanel_22` at screen centre, offset (-600, +350), size 1200 × 32. It has two box-brush images, black at alpha 0.5 and 0.1.
* `gen(beacons)` stores `beacons`. For each beacon with `isActive` it creates a `ui_carmapPoint_C` in `canvas` (`points`). It also creates a second 16×16 point in `gamemode.minimap.canvaas` (`minimaps`). The caller of `gen` is not in the dumped assets (it is not `ATV_C` or `mainGamemode`).
* Tick (379), per point i:

```text
cam = PlayerCameraManager(0)
d   = Normal((beacon_i.loc - cam.loc) * (1,1,0))
f   = Normal(cam.forward * (1,1,0)); r = Normal(cam.right * (1,1,0))
s   = dot(d, f) > 0 ? dot(d, r) : sign(dot(d, r))      # behind you: pinned to the nearer edge
point_i.slot.SetPosition( (Lerp(0, 600, s) + 600 - 16, 0) )   # x in 0..1200 along the strip
```

* Construct: waits for `getMainGamemode` (Delay(0) retry). `intComs_settingsApplied` sets `bords = (500, windowWidth - 500)`, which is unused in the tick.

So it is a horizontal compass that shows the bearing of active beacons while driving. It does not show the ATV's own position. The handlebar map upgrade (`atvMap`, §11) is separate.

## 10. Lights, effects, sounds

| item | value |
|---|---|
| headlights | `light_L/R` and the point lights are visible iff `lights` (and battery > 0). `module_bigLights` material: `inst_newAtvParts1` when on, `inst_newAtvParts` when off. |
| headlight upgrade (`updUpgrades`) | Attenuation radius 15000 always. Intensity 0.9 (big 1.2). Colour (0.8,0.9,1.0) (big (1.0,0.95,0.8)). Inner/outer cone 35/55 (big 45/65). These overwrite the template cones. |
| tail lights | 6 glow sprites, on iff battery > 0 |
| exhaust | `eff_atvExhaust`, or `eff_atvExhaustFire` with the overcharged engine. Params from `exhaustForce`, which is never written (stays 0): force (50,0,0), freq 1, vel 1, size (5..10,0,0). |
| alarm (`alarm` event) | `babyPenguin` attached to mesh (att_sfar_noAo, volume 2), `eff_beeplight1/2` scaled `1 + camDist/2500`. Repeats once after 0.25 s. |

| component / call | asset | when |
|---|---|---|
| `audio_car_start_Cue` | `/Game/audio/effects/newatv_engineStart_Cue` | mount (engine OK) |
| `audio_car_drive_loop` | `newatv_driveLoop` (wave, init volume 0) | while mounted. `driveVolumeTL` sets volume `Lerp(0,0.5,a³)` and pitch `Lerp(0.5,1,a)`. `enginePitchTL` sets pitch `Lerp(1,1.25,a)`. |
| `audio_car_drive_start` | `newatv_driveLoop_Cue` | while `isDrive` |
| `audio_car_drive_brake` | `newatv_brake` | while mounted and not `isDrive` |
| `audio_car_turbo` | `newatv_driveTurbo_Cue` | turbo while moving |
| `audio_car_stop` | `newatv_engineStop` | dismount, runout, water |
| `audio_car_brakeLever` | `car_brakeLever`, swapped to `leverOn`/`leverOff` | handbrake |
| `audio_car_damage` | `car_damage` | impact damage |
| one-shots | `atvHorn_in`, `atvHorn_out`, `flashlight`, `button_atvFlashlight`, `spark_Cue`, `sparkLong_Cue`, `damage_rubber_Cue`, `damage_metal_light_Cue`, `car_fix`, `toolboxFix_Cue`, `fuel1`, `drive_in`, `poop_Cue`, `flesh_impact_3`, `babyPenguin` | see the sections above |

Attenuation: `att_default`. The light zaps use `att_small`.

## 11. Upgrades

`modules` is a `TArray<enum_physicalModules>` (byte). `enum_atvUpgrades` is empty (only `_MAX`) and is unused. Each `prop_atvUpgrade_*` (parent `prop_atvUpgrade` → `prop_physModule`) carries `module` and `name`. The `updUpgrades` function applies them:

| byte | display name | prop / `name` | effect (from `updUpgrades` and its readers) |
|---|---|---|---|
| 8 | ATV big lights | `prop_atvUpgrade_bigLights` / atvup_lights | shows `module_bigLights`, headlight stats above, lights drain /5 instead of /2.5 |
| 9 | ATV reinforced bumper | `_bumper` / atvup_bumper | shows `module_front`. Impact damage × clamp(dot(Ĵ, fwd), 0, 1) (§6.1). |
| 10 | ATV solar panel | `_solar` / atvup_solar | shows `module_solar`, solar charge (§5.2) |
| 11 | ATV belt | `_belt` / atvup_belt | shows `module_belt`, no ejection on v>4 impacts |
| 12 | ATV container | `_container` / atvup_container | shows `module_container`, `container` box QueryAndPhysics (else NoCollision), kerfur seat z -100 |
| 13 | ATV guns | `_guns` / atvup_guns | sets `hasGuns` only. It is never read, so this upgrade is **dead**. |
| 14 | ATV floaties | `_floaties` / atvup_floaties | shows `module_floaties`, `floater`, body phys mat `metal_barrel`, water thrust, not `underwater` |
| 15 | ATV map | `_map` / atvup_map | unhides the `digitalMap` child actor (`atvMap`: minimap widget showing ATV x/100, y/100, heading, translation loc/70000·256) |
| 16 | ATV radio | `_radio` / atvup_radio | shows `module_radio`, `radiobox` QueryOnly (else NoCollision). Removing it pauses and closes the radio media player. |
| 17 | ATV air control | `_aircontrol` / atvup_aircontrol | shows `module_aircontrol`. W/S pitch and A/D yaw torque at 100 deg/s² (§4). |
| 18 | ATV fly | `_fly` / atvup_fly | holding honk cancels gravity on all bodies |
| 19 | ATV overcharged engine | `_overchargedEngine` / atvup_chargedEngine | speed 2000 / turbo 5000, exhaust fire, electric drain ×2 |
| 33 | ATV alternator | `_alternator` / atvup_alternator | no idle/drive drain, turbo drain /6 |

`upgradesNames` is rebuilt from `modules` through `lib.physModToActor` + `getPropNameFromClass`. The UI lists these names, and `takeOffUpgrade` looks them up by name.

### 11.1 Getting upgrades and parts

In normal play, the player buys the props from the in-game store (`/Game/main/datatables/list_store`). The order arrives as a physical prop, which the player carries to the ATV and uses on it (§7.2). In the store, all of these rows have `category = enum_shopCats::NewEnumerator10` with subcategory text **"Vehicle"**. The same enum value also holds the "Blueprints", "Modules" and "Misc" subcategories. No row has an `achievementUnlock`.

| store row | prop class | price | size |
|---|---|---|---|
| `atvup_lights` | `prop_atvUpgrade_bigLights` | 200 | 1 |
| `atvup_bumper` | `prop_atvUpgrade_bumper` | 500 | 1 |
| `atvup_belt` | `prop_atvUpgrade_belt` | 500 | 1 |
| `atvup_solar` | `prop_atvUpgrade_solar` | 1500 | 1 |
| `atvup_container` | `prop_atvUpgrade_container` | 350 | 1 |
| `atvup_floaties` | `prop_atvUpgrade_floaties` | 700 | 1 |
| `atvup_map` | `prop_atvUpgrade_map` | 300 | 1 |
| `atvup_radio` | `prop_atvUpgrade_radio` | 150 | 1 |
| `atvup_aircontrol` | `prop_atvUpgrade_aircontrol` | 400 | 1 |
| `atvup_chargedEngine` | `prop_atvUpgrade_overchargedEngine` | 450 | 1 |
| `atvup_alternator` | `prop_atvUpgrade_alternator` | 200 | 1 |
| `atvwheel` | `prop_atvWheel` | 200 | 10 |
| `atvcarbattery` | `prop_atvcarbattery` | 200 | 2 |

**`atvup_guns` and `atvup_fly` have no store row.** They can only come from the spawn menu (`list_props`) or the world. The ATV itself has no store row either.

`list_props` rows (spawn menu, all `price 1`, `canHold`/`canCollect` true, nothing hidden):

| row | display name | description | prop mesh | tab |
|---|---|---|---|---|
| `atvup_lights` | ATV upgrade (big lights) | Big lights are brighter, illuminate further, have a wider field of view, and conserve the car battery. | `newAtv_upgradesProps_betterLights_prop` | NewEnumerator2 |
| `atvup_bumper` | ATV upgrade (bumper) | Prevents the ATV from taking damage from impacts from the front | `newAtv_upgradesProps_impactDamageAbsorber_prop` | 2 |
| `atvup_belt` | ATV upgrade (belt) | Player will not get ejected from the seat on impact | `atvbeltprop` | 2 |
| `atvup_solar` | ATV upgrade (solar panel) | Recharges the car battery when the sunlight is available | `atvupgrades_solarpanelsProp` | 2 |
| `atvup_container` | ATV upgrade (container) | Adds a big container on the back of the ATV | `atvupgrades_storageProp` | 2 |
| `atvup_floaties` | ATV upgrade (floaties) | Allows the ATV to float and swim in water like a mini boat | `waterbarrel` | 2 |
| `atvup_map` | ATV upgrade (map) | Attaches a digital map on the ATV handle | `digitalMap2` | 2 |
| `atvup_radio` | ATV upgrade (radio) | Adds a radio player to the side. Play audio files from the Asset folder just like a normal radio | `atvRadio_radio_prop` | 2 |
| `atvup_aircontrol` | ATV upgrade (air control) | Allows to control the ATV in mid air | `aircontrolProp` | 2 |
| `atvup_chargedEngine` | ATV upgrade (overcharged engine) | Makes ATV engine more powerful | `engine` | 2 |
| `atvup_alternator` | ATV upgrade (alternator) | ATV does not use the battery while driving or moving. | `alternator` | 2 |
| `atvup_guns` | ATV upgrade (guns) | (none) | `shArGun` | 2 |
| `atvup_fly` | ATV upgrade (fly) | (none) | `waToy` | 2 |
| `atvwheel` | ATV wheel | Spare ATV wheel. ATV wheels takes damage on huge bumps. Can be replaced by using the Wrench on the ATV. Can be repaired by using the toolbox. | `wheelProp` | 2 |
| `atvcarbattery` | Car battery | Car battery is used by the ATV functions: idle, driving, turbo, lights, turning etc. Can be replaced by using the Wrench on the ATV | `trashRiver_batt1` | NewEnumerator1 |
| `atv` | (none) | (none) | `newAtv_body` | 2 |
| `atvcontainer` | (none) | (none) | `drivebox_bbox` | 1 |

The ATV's own price multiplier and the store delivery mechanism belong to the store system and are not covered here.

## 12. Save data (`getData`/`loadData`, `struct_save`)

| field | content |
|---|---|
| `class`, `transform`, `key` | `key` defaults to `atv` if None on load |
| `bools[0]` | [brake, lights, trap, hasSpareTire] |
| `bools[1]` | tires[4] |
| `floats[0]` | [fuel, health, battery, dirt, spareTire_durability, spareTire_dirt] |
| `floats[1]` | tiresDurability[4] |
| `floats[2]` | tiresDirt[4] |
| `ints[0]` | tiresFixes[4] |
| `ints[1]` | [spareTire_fixes] |
| `bytes[0]` | modules |
| `names[0]` | [containerKey] |

On load:
* `empty = fuel<=0`, `brokenn = health<=0`.
* Modules go through `GetValidValue(enum_physicalModules)`.
* Then `loadBrake`, `updHealth`, `loadLights`.
* `processKeys` (after keys) runs `createContainer`, `updTires`, `updSpareTire`, `updDirt`, `updUpgrades`.

The saved transform is the actor's only. The wheels are re-snapped by `updTires`.

## 13. s&box rebuild notes (suggestions, not from the cook)

* **Units:** convert cm to inches (×0.3937) for distances, velocities, and the forces or accelerations given in cm/s². Masses stay in kg. Angular quantities stay in degrees.
* **Body layout:** keep the 4-body layout for faithfulness:
  * A body Rigidbody of 2000 kg, using the convex hulls of `newAtv_body`.
  * Two front-wheel Rigidbodies of about 49 kg (sphere r 35) and one rear-axle Rigidbody of about 83 kg (two spheres r 35 at y ±60). Bodies never sleep.
  * Tire-vs-prop collision follows the `atvTirePropCollide` setting (§8.7). In multiplayer that is a host setting.
  * Per wheel: a slider/suspension joint with 15 cm travel, plus a hinge with its axis along the wheel's Y.
  * Steer by rotating the front hinge frames by `0.5·A`.
* **Simpler alternative:** a raycast-wheel controller on one Rigidbody. Use radius 35, ride height = wheel centre at body Z 0, and 15 cm travel. Reproduce:
  * rear-only drive acceleration `75·tA^0.98·(1+15dt)/govern`, with tA ramp 1000/2000 per s
  * front-wheel governor knees of 2000/4000 deg/s
  * speed-dependent lock `Lerp(45,15,ω/5000)/2`
  * handbrake that locks the rear wheel spin
  * downforce `0.375·|v_xy|` (cm/s²)
  * angular damping `Lerp(1,5,|v_xy|/2000)` on the ground, 0.1 in the air
  * low COM (-90 grounded, -60 airborne)
  * near-zero wheel inertia in the air

  Tune the friction (UE μ 4–5) against the s&box terrain.
* **Multiplayer:**
  * The host owns physics and every resource variable.
  * The driver client sends the button bits (`forward`, `back`, `left`, `right`, `turbo`) and the camera-relative yaw (for mouse steering) every tick. It sends edge RPCs for brake toggle, lights, honk/fly, zoom, use and dismount.
  * Sync: `driver`, `isDrive`, `turbo`, `brake`, `lights`, `fuel`, `battery`, `health`, `modules`, `tires`, `tiresDurability/Dirt/Fixes`, the spare-tire fields, `dirt`, `rotAlpha` (handlebar pose), `torqAlpha` (audio).
  * Sounds and effects derive from the synced state on each client.
  * `GlobalTimeDilation`, `lib.setEvent`, the kerfur passenger (§8.8), achievements and save keys belong to the wider game layer.
  * Do not copy `mainGamemode.car` (a single `GetActorOfClass`). Track the driven ATV per player (the `mainPlayer.atv` equivalent), and keep any world list of ATVs as a list.
  * Refuelling is an edge event (fuelbox overlap begin), so run it on the host only.

## 14. Interface events with no behaviour

Each of these events has a stub that jumps to an ubergraph entry whose first instruction is a bare `pop`. With an empty flow stack that ends execution, so the event does nothing. Do not invent behaviour for them:

* **Objects/props:** `padlock_lock`, `padlock_unlock`, `sendTag`, `lookedAt`, `sendName`, `setKey`, `setIgnoreSave`, `setPropProps`, `craftDepleted`, `crafted`, `thrown`, `broken`, `broken_fire`, `physDestroyed`, `physPreDestroyed`, `digUp`, `updateStrAgl`
* **Damage/world:** `impactDamage`, `impactDamageCPP`, `impactSquishCPP`, `receivedPhyiscsDamage` (sic), `reachedByExplosion`, `reachedByLightning`, `damageByPlayer`, `fireDamage`, `ignite`, `attemptIgnite`, `extinguishFire`, `addTemperature`, `accumulateTemperature`, `microwave`, `microwaveElec`, `kicked`, `crowbarOpen`, `eaten`, `bitten`, `slice`, `virus`
* **Towing/grapple:** `hooked`, `hookTension`, `unhook`
* **Drive events (owner system not traced):** `driveBrokenNearby`, `driveDetached`
* **Player:** `player_use`, `playerSit`, `playerUnsit`, `playerStepped`, `steppedOn`, `stepped`, `playerLookAway`, `playerUsedOn_delay`, `playerHitWith`, `playerGrabbed`, `playerGrabbed_pre`, `playerHoldPre`, `playerHoldPost`, `playerUnequip`, `unequpped`, `beginHoldingObject`, `playerHandUse_LMB/RMB`, `playerHandRelease_LMB/RMB`, `playerHandMouse`, `playerHandMouseWheel`, `playerHandAnyKey`
* **Water:** `enterWaterOrigin`, `leaveWaterOrigin` (only `enterWater`/`leaveWater`, `enteredTheWater` and `exitTheWater` act, §6.4)
* **intComs broadcasts:** `intComs_stuffUpgraded`, `intComs_triggerSnow`, `intComs_applyColor`, `intComs_texturePickerApply`, `intComs_signalSaved`, `intComs_signalDeleted`, `intComs_unfoc`, `intComs_unfocused`, `intComs_gamemodePreLoad`, `intComs_gamemodeMakeKeys`, `intComs_gamemodePostKeys`, `intComs_anyKey`, `intComs_propRenderer_finishProps`
* **Battery:** `insertBattery`. A battery goes in only through `playerUsedOn` with a held `prop_atvcarbattery` (§5.2).

The events that do act are: `ReceiveBeginPlay`, `ReceiveTick`, `intComs_gamemodeBeginPlay`, `intComs_settingsApplied` (§8.7), `actionName`, `actionOptionIndex`, `upgradeTake`, `playerUsedOn`, `dismount`, `fainted`, `impulse`, `addDamage`, `exploded`, `explode`, `hitActor`, `alarm`, `cleanSponge`, `makeDirtTire`, `damageWheel`, `unscrewPanel`, `resetUnscrew`, `sawSound`, `wakeUp`, `atvBlink`, `airtimeTimer`, `loadBrake`, `loadLights`, `f_brake`, `unbrake`, `unzoom`, `unturbo`, `simulate_turbo`, `sound_drive`, the water events above, the component hit/overlap handlers and the input events. Interface *functions* (`lookAt`, `getActionOptions`, `getData`, `loadData`, `toolboxFix`, `fuelUp` etc.) are separate functions and are covered in their sections.

## Open questions

1. Joint units. These are UE 4.27 PhysX D6 conversions and were not read from the exe. Do the `sus_*` `LinearDrive` stiffness 400 / damping 250 and the soft linear limit 100/25 use acceleration mode, and does `ConstraintLinearStiffnessScale` apply? This decides the ride stiffness, so the s&box suspension must be tuned by feel. (Settled: the `ax_*` angular and linear drives have no enable flags in the cook, so they are off and `setBrake`'s drive call is a no-op, §3.2.)
2. The welding of `backWheel_L/R` into `backWheelRoot`, the 82.6 kg axle mass and the ≈49 kg front-wheel mass come from UE defaults (`bAutoWeld`, `RaiseMassToPower` 0.75, `bOverrideMass` default false). They are not confirmed in the cook.
3. Who sets `zapped`, `trap` and `hides` at runtime? Nothing in `ATV_C` writes `zapped` or `hides`, and `trap` only comes from save data.
4. `atv_fall` calls `punch` with zero vectors. Its intended effect lives in `mainPlayer.punch` and was not read.
5. (Gascan answered in §5.1.) `useRadio` is in `prop_radio_atv` / `prop_radio_internet` and was not traced.
6. Water buoyancy for floaties comes from `waterVolume` / the player water code, not from the ATV. Not read.
7. (Mostly answered in §8.9.) Still open: which other blueprints read `gamemode.car`, and who calls `ui_carmap.gen(beacons)` (which actors count as beacons).
8. The `untitled_N` maps with an ATV (and `prop_funGun_atv`) are assumed to be stale copies. Confirm which maps actually ship in play.
9. `lib.Get Volume` (item volume for container capacity, §8.5) could not be decoded because the `main~lib` bytecode dump is incomplete, so the number of items that fit in the 125,000 container is unknown.
10. Kerfur `state` byte values 0 and 6 were not mapped to enum names (§8.8).
