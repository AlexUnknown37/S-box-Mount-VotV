# `prop_swinger_C` doors, microwave door, and microwave grab

Derived from the cooked Blueprint bytecode in [objects~prop_swinger.kismet.txt](../tools/kismet-dump/out/objects~prop_swinger.kismet.txt) and its subclasses, plus CDO dumps via `tools/probe dump`. The full 49-placement table for `VotV/Content/maps/untitled_1` is in [doors.txt](../build/verification/swinger/doors.txt).

## 1. CDO defaults (`prop_swinger_C` and subclasses)

| Class | `axis` | `axisLocation` | `swingLimitAngle` | `swingOffset` | `rotateAxis` | `force` | `isVertical` | `isBackwards` | `isLockable` | `hasSound` | `jointStiffness` | Extra behaviour |
| --- | :---: | :---: | ---: | ---: | ---: | ---: | :---: | :---: | :---: | :---: | ---: | --- |
| `prop_swinger_C` | `Z` | `(0,0,0)` | `45` | `0` | `90` | `-100` | `false` | `false` | `false` | `true` | `10` | Base physics-constrained door (`audio_open`/`audio_close` default `door1_open`/`door1_close`). |
| `prop_swinger_crematorDoor_C` | `Z` | `(0,0,0)` | `45` | `0` | `90` | `-100` | `false` | `false` | `false` *(instance `True`)* | `false` | `10` | Binds `doorOpenDamage` (`@109`) to enable overlap `Box` for 1 s and punch `mainPlayer_C` (`@162`–`@369`). Cremator owns the close sound (`crematorDoorClose`). |
| `prop_swinger_firedoor_C` | `Z` | `(0,0,0)` | `60` | `0` | `120` | `-100` | `false` | `false` | `true` | `true` | `25` | Overrides `close()` (`@10`) and `open()` (`@70`) to toggle its child `navModifierBox_C` between `NavArea_Null` and `NavArea_Default`. |
| `prop_swinger_transformerDoor_C` | `Z` *(instance `Y`)* | `(0,0,0)` | `75` | `160` | `90` | `-100` | `true` | `false` | `false` | `true` | `100` | No extra bytecode. |
| `prop_microwaveDoor_C` | `Z` | `(0,0,0)` | `60` | `0` | `120` | `-100` | `false` | `false` | `true` | `true` | `10` | Overrides `getActionOptions` (`@0`, returns `[0]`); `audio_open`/`audio_close` are `microwave_open`/`microwave_close`. |

## 2. How VotV opens and latches a `prop_swinger`

All offsets below are in `objects~prop_swinger.kismet.txt`:

1. **Construction / `set()`** (`UserConstructionScript @0–@76`, `ReceiveBeginPlay @1742–@1958`, `set @0–@722`):
   - Places `@PhysicsConstraint` and `@mirrorAxis` at `@axisLocation` in the door's local frame (`set @0`, `UserConstructionScript @24`).
   - Rotates `@offset` by `MakeRotator(0, 0, -@swingOffset)` (`set @52–@141`), `@mirrorAxis` by `MakeRotator(0, 0, @rotateAxis)` (`set @193–@240`), and `@forward` by `MakeRotator(0, 0, 2 * @swingLimitAngle)` (`set @292–@381`).
   - Constrains the parent primitive (`GetParentComponent()->GetAttachParent()`) to `@StaticMesh` with `SetDisableCollision(true)` (`set @433–@636`).
   - At `ReceiveBeginPlay @1825–@1958`, if the swinger has a parent actor (e.g. a ChildActorComponent), `@mirrorAxis` is re-attached to the parent actor's root component (`KeepWorld`) so it stays fixed to the frame while `@StaticMesh` swings.
   - `set @669–@707`: `SetActorTickEnabled(@isLockable)`. If `!@isLockable`, it immediately calls `open(false)` so non-lockable doors swing freely right from load. If `@isLockable` is true, it does **not** call `open(false)`: the constraint's CDO angular limits (`Swing1Motion = ACM_Locked`, `Swing2Motion = ACM_Locked`, `TwistMotion = ACM_Locked`) hold the door rigidly shut until grabbed or damaged.

2. **Constraint axis, swing range, and sign (`open()` `@0–@2162`)**:
   - Sets angular drive `SetAngularDriveParams(@spring, @jointStiffness, 0)` and `SetAngularOrientationTarget(MakeRotator(0, 0, @swingLimitAngle))` (`open @39–@141`).
   - Unlocks **one** angular DOF selected by `@axis` (`ERigControlAxis`: `0 = X`, `1 = Y`, `2 = Z`):
     - `X (0)` → `SetAngularTwistLimit(ACM_Limited, @swingLimitAngle)` (`open @212–@407`)
     - `Y (1)` → `SetAngularSwing2Limit(ACM_Limited, @swingLimitAngle)` (`open @257–@1913`)
     - `Z (2)` → `SetAngularSwing1Limit(ACM_Limited, @swingLimitAngle)` (`open @302–@2067`)
     (`@isFree` switches `ACM_Limited (1)` to `ACM_Free (0)`.)
   - **Reference frame 1 (parent/frame side, `open @513–@1206`)**:
     - Location: `parentRelLoc + @axisLocation`.
     - Rotation: `ComposeRotators(parentRelRot, MakeAxisRot(@axis, s * @swingLimitAngle))` where `s = @isBackwards ? -1 : +1` (`SelectFloat(-L, +L, @isBackwards)` at `open @802–@844`; note Unreal's `SelectFloat(A, B, bPickA)` returns `A` when `bPickA` is true!).
     - `MakeAxisRot` builds `(roll, pitch, yaw)` = `(a, 0, 0)` for `X`, `(0, a, 0)` for `Y`, `(0, 0, a)` for `Z`.
   - **Reference frame 2 (door side, `open @1249–@1710`)**:
     - Oriented by `MakeAxisRot(@axis, s * @swingOffset)` where `s = @isBackwards ? -1 : +1` (`SelectFloat(-off, +off, @isBackwards)` at `open @1276–@1318`).
   - **Resulting swing interval in Unreal local axis degrees (relative to placed pose)**:
     - The constraint centre sits at `s * (@swingLimitAngle - @swingOffset)` with half-width `@swingLimitAngle`:
       $$\text{HingeMin} = s(\text{L} - \text{off}) - \text{L}, \qquad \text{HingeMax} = \text{HingeMin} + 2\text{L}, \qquad s = \text{isBackwards} \;?\; -1 : +1$$
     - For `swingOffset = 0`: `[0, +2L]` when `!isBackwards`, `[-2L, 0]` when `isBackwards`.
     - **Closed / rest angle**:
       - If `@isLockable`: latches where `close()` locks frame 1 to `parentRelRot` (`close @162–@437`), i.e. `-s * @swingOffset` (which is `0` whenever `swingOffset = 0`).
       - Otherwise: rests at `Clamp(0, HingeMin, HingeMax)` (placed pose, or snapped into range when placed outside it as on transformer doors `[-160, -10]`).
     - **Open angle**: the far end of `[HingeMin, HingeMax]` from `HingeClosed`.
     - **`@force` and `@isVertical` do NOT define the hinge axis or swing range**: in `mouseAssign` (`Ubergraph @386–@1418`), `@isVertical` only chooses mouse Y vs mouse X, `@force` scales the mouse torque, and `@useRightVectorForDirection` chooses the player-side sign dot against `@mirrorAxis`.
     - **`@opened` saved in the map does NOT mean the mesh was authored open**: bins (`cap_*`), base `door_R*`, and transformer doors are saved with `opened: True` simply because they are non-lockable and were saved in their unlatched state; their authored mesh pose is still closed (or outside the range for transformer doors).

3. **Latching shut (`ReceiveTick @2023–@2713` and `close @0–@683`)**:
   - Only runs when `@isLockable && @opened`.
   - Computes `dot(mirrorAxis.<vec>, forward.<vec>)` where `<vec>` is `Up` for `axis = X`, `Right` for `axis = Y`, `Forward` for `axis = Z` (`@2043–@2555`).
   - While `dot < 0.999` (open past `acos(0.999) ≈ 2.56°`), sets `@swinged = true` (`@2702`).
   - Once `dot >= 0.999` with `@swinged == true` (`@2565–@2687`): calls `close()`, clears `@swinged`, and drops any player holding the door (`dropped()`).
   - `close()` locks the active angular DOF (`SetAngularTwistLimit / Swing2 / Swing1(ACM_Locked (2), 0)` at `close @563–@682`), resets frame 1 to `parentRelRot`, sets `@opened = false`, disables tick, and plays `@audio_close` if `@hasSound`.
   - `playerGrabbed` (`Ubergraph @2714–@2993`): if `@locked`, plays `@audio_locked` and drops; otherwise calls `open(false)` (which unlocks the limit and plays `@audio_open` if `!@opened`).

## 3. Coordinate conversion to s&box

`VotvMap.ToTransform` mirrors Unreal's Y axis (`(x, y, z) -> (x, -y, z)`). Under a reflection of Y:
- Pivot: `new Vector3(l[0], -l[1], l[2]) * UnrealSpace.Scale`.
- Local rotation axes matching Unreal's `MakeRotator(roll X, pitch Y, yaw Z)` by angle `θ` under `Rotation.FromAxis(axis, θ)`:
  - Unreal `X` (roll) → s&box `Vector3.Forward` (`+X`)
  - Unreal `Y` (pitch) → s&box `Vector3.Right` (`+Y`)
  - Unreal `Z` (yaw) → s&box `Vector3.Down` (`-Z`, equivalently `-θ` about `Vector3.Up`)

## 4. Port changes

- **Swinger angles & axes** (`WorldReader.cs`, `VotvMap.cs` `BuildHinges`, `VotvHingeProp.cs`):
  - Reads `axis`, `axisLocation`, `swingLimitAngle`, `swingOffset`, `rotateAxis`, `force`, `opened`, `isBackwards`, `isVertical`, `isLockable`, `hasSound`, and `audio_open`/`audio_close` sounds (with `Default__prop_swinger_C` fallbacks).
  - Replaces the old `clamp(HingeLimit) * sign(HingeForce)` shortcut with the exact `HingeMin / HingeMax / HingeClosed / HingeOpen` interval and `HingeAxis` mapping (`X → Forward`, `Y → Right`, `Z → Down`).
  - `VotvHingeProp` snaps to `ClosedAngle` on start, eases between `ClosedAngle` and `OpenAngle`, and plays `OpenSound` on open and `CloseSound` when landing flush at `ClosedAngle`.
- **Physics-hinge doors — microwave & cremator** (`VotvMap.cs` `HingeDoor`/`SwingerDoor`, `VotvActivationPoint.cs` `VotvHingeDoor`, `VotvInteract.cs`):
  - **Flush stop (no overshoot)**: `HingeJoint.LocalFrame2` is placed at the half-open pose (`openAngle / 2`) with limits `[-|openAngle|/2, +|openAngle|/2]` so the joint spans `[closed, open]` exactly and physically blocks swinging into the body.
  - **Lockable latch**: `SwingerDoor` passes `prop.HingeLockable` (`true` for microwave and cremator). Lockable doors start with their `HingeJoint` locked at `(openAngle / 2, openAngle / 2)` (so they cannot be knocked open during map load or flop open while carrying the microwave). Using (`E`) or grabbing (`VotvInteract.Grab` → `BeginGrab()`) unlatches to `[-half, +half]`; swinging past `2.56°` (`LatchDegrees`) and back within `2.56°` (including a one-tick lookahead for fast slams) snaps flush to `ClosedLocal`, zeroes relative velocity, re-locks the joint, releases any door grab, and plays `CloseSound` (`microwave_close` / `crematorDoorClose`).
- **Microwave grab** (`VotvMap.cs` `BuildMicrowave`, `VotvMicrowave.cs`, `VotvInteract.cs`):
  - `VotvInteract.Find` previously returned `Body = null` when aiming at a `votv-usable` trigger (`Use Box`), blocking both RMB grab and the `Grab` menu item from the microwave's front. It now resolves `GetComponentInParent<Rigidbody>()` on the hotspot's parent and offers `Grab` alongside `Activate / Timer` (and lets RMB grab directly through the box).
  - `list_props` `microwave2_0` has `heavy_ = False`, so `BuildMicrowave` + `VotvMicrowave.OnStart` set `MassOverride = 15` (30 kg VotV mass, below `HeavyMass`), keeping it hand-carriable instead of a heavy floor drag.
