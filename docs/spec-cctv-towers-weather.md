# Spec: CCTV cameras, coordinate/radio towers + fuses, weather (VotV Alpha 0.9.0n)

Research only (2026-12-01). Every number comes from the pak's Blueprint bytecode (`tools/kismet-dump` + `disasm.py`), CDO/component defaults, datatables (`list_props`, `list_store`) and `untitled_1` placements, read with `tools/probe` and a pose reader built on `votv/Code/Unreal`. Anything not read directly is marked **inferred**. `@1234` = bytecode offset in that class's `ExecuteUbergraph_*`.

Coordinates: Unreal cm; s&box inches = `(x, -y, z) / 2.54`. Rotations are UE Pitch/Yaw/Roll.

## 0. Corrections to the task brief and older docs

| Brief / doc says | Pak says |
|---|---|
| `signalCam_C` ×11 are CCTV cameras | They are the fixed viewpoints `objectRenderer` uses to render `looker_*` signal images (§1.1). CCTV is `prop_camera*` (§1.2). |
| Laptop Cams tab is switcher index 7 (`docs/computers.md`) | `canvas_cams` is switcher index **5** (our `VotvScreens` Tabs array is already right). |
| Towers "CR1/CR2/CR3" are classes | They are the three `coordRadarDish_C` actors, console ids `cr1..cr3` (§2.1). |
| Fuses live in a fuse box / transformer panel | Fuses go in the tower-top panels: 8 slots per coordinate tower, 6 on the radio tower. `transformerMGPanel_C` is the generator knob/slider minigame and has no fuse code. |
| Broken coordinate tower blocks pings / drifts vertices (`docs/signals.md`) | Only the desk "bring coord N to cursor" action fails (§2.6). |
| Weather has rain/fog/storm/snow states | Rain is the only real state, and a storm is just high rain strength. Fog is a separate controller. Wind is always on. Lightning comes only from the church storm. Snow is Winter-season only (§3.0). |
| `SatTerminal.cs` `tw.check` prints health 4 | The real value starts at 3 and is uncoloured; `cr.check` must read tower fuses, not desk power (§2.9). |
| `VotvDayNight.DayLengthSeconds` = 1440 | VotV day = 4500 s × difficulty multiplier (§3.9). |

## 1. CCTV cameras

Sources: Blueprint bytecode of `prop_camera_bad` and its subclasses, `ui_laptop`, `uicomp_camSlot`, `prop_tv2`, `ui_tvInterface`, `ticker_surveilanceMaster`, `objectRenderer`, `comp_radarPoint` and `prop_wallAttachable`. Also the CDO and component-template properties, `list_props` and `list_store`, and the `untitled_1` placements. Coordinates are UE cm. s&box inches are (x, -y, z) / 2.54.

### 1.0 Two different "camera" systems (correction)

| | `signalCam_C` (11 placed) | `prop_camera*_C` (security cameras) |
|---|---|---|
| What it is | A fixed viewpoint for rendering **looker_\*** signal images | A placeable CCTV prop with pan, tilt, zoom, IR and a flashlight |
| Logic | Construction script only: `Camera.FieldOfView = @fov`. Its tick is off by default. | `prop_camera_bad_C` (all real logic), its subclasses, and the laptop Cams tab |
| Consumer | `objectRenderer.begin` → `findSignalCam(signalName)` | `gamemode.cams[]` (laptop) and `gamemode.allSecurityCameras[]` (TVs) |
| In the laptop list? | **No** | Yes |

`docs/votv-missing-inventory.md` is wrong on two points:
- It calls the 11 `signalCam` actors "CCTV cameras". They are signal viewpoints.
- It calls `prop_camera_s_C` and `prop_camera_cursed_C` "photo cameras". They are security cameras.

`docs/computers.md:715` says `canvas_cams` is switcher index 7. **The real index is 5.** The `Tabs` array in `VotvScreens.cs` already uses 5.

### 1.1 signalCam_C: the looker signal viewpoints

**Class.** `/Game/objects/signalCam`. Components: `DefaultSceneRoot` (SceneComponent), `Camera` (CameraComponent) and `Arrow`.
- CDO: `fov = 15`, `Camera.FieldOfView = 15`, `breath = false`, `PrimaryActorTick.bStartWithTickEnabled = false`.
- Variables: `signal` (Name), `fov` (float), `breath` (bool), `trigger` (actor implementing `int_ttrigger`).

**Who uses it.**
1. `mainGamemode` BeginPlay (ubergraph @40044) runs `GetAllActorsOfClass(signalCam_C) → @signalCams`.
2. `objectRenderer.findSignalCam(name)` returns the first `signalCams[i]` whose `.signal == data.signalName`.
3. In `objectRenderer.begin`:
   - The previous `sigCam` gets `SetActorTickEnabled(false)`.
   - The new `sigCam` gets `SetActorTickEnabled(true)`.
   - `signalCamRoot` is moved to the sigCam's world location and rotation, with scale 1.
   - `activeCam = signalCam` (a SceneCapture), and `signalCam.FOVAngle = sigCam.fov`. Relative location and rotation are reset to 0.
   - If no camera matches, `activeCam = camRend`, the object-mesh capture.
   - Before and after this step it calls the `int_ttrigger` interface on `sigCam.trigger`. Only `signalCam6_20 → trigger_lockerLooker_2` sets one. The exact interface function was not resolved.
4. The render target comes from `objectRenderer.setRT`: 352×288 ×1, format 3 (RGBA8_SRGB), filter 2 (trilinear), assigned to `activeCam.TextureTarget`.

**"breath" sway.** It runs every tick of objectRenderer while `sigCam.breath`. With `t = GetTimeAlive(objectRenderer)`:
```
signalCam.RelativeRotation = MakeRotator(Roll = cos(33t°)·1, Pitch = sin(45t°)·2, Yaw = sin(21t°)·0.5)
signalCam.RelativeLocation = (0, 0, sin(45t°)·-1)
```

**Placements in untitled_1.** The Camera component sits at the root transform, and all are unscaled. The rotation is the root's world rotator. For s&box, use the WorldReader matrix rather than converting the Euler angles by hand: mirroring Y negates yaw, and pitch is negated because s&box pitch is positive downward.

| Actor | signal | UE pos (cm) | s&box pos (in) | P / Y / R | fov | breath | trigger |
|---|---|---|---|---|---|---|---|
| signalCam10_32 | looker_entrance | 1728, -703, 6263 | 680.1, 276.7, 2465.7 | 2.5 / 138.7 / 1.0 | 60 | true | – |
| signalCam11_35 | looker_bathroom | -1568, 644, 6873 | -617.2, -253.5, 2705.9 | -11.8 / -22.7 / 2.5 | 110 | true | – |
| signalCam2_5 | looker_window | 4453, 685, 7573 | 1753.3, -269.7, 2981.6 | -15.0 / 165.0 / 0 | 15 (default) | false | – |
| signalCam3_8 | looker_basement | -138, 2912, 6955 | -54.5, -1146.6, 2738.2 | -37.5 / -144.9 / 1.3 | 110 | true | – |
| signalCam4_11 | looker_vent | -524, 1811, 6703 | -206.1, -712.9, 2638.9 | -28.1 / 0.5 / -171.8 | 110 | true | – |
| signalCam5_17 | looker_behind | 180, 2024, 6564 | 70.9, -796.7, 2584.3 | -20.0 / -93.6 / -2.6 | 80 | true | – |
| signalCam6_20 | looker_locker | -927, 1640, 6422 | -365.0, -645.6, 2528.2 | -8.3 / 12.9 / -4.1 | 90 | true | trigger_lockerLooker_2 |
| signalCam7_23 | looker_gener | 41670, 22951, 17471 | 16405.5, -9035.9, 6878.4 | -8.7 / -122.7 / 0 | 15 (default) | false | – |
| signalCam8_26 | looker_forest | 64524, 51915, 19945 | 25403.2, -20438.8, 7852.4 | 14.4 / -136.7 / 2.7 | 90 | false | – |
| signalCam9_29 | looker_stone | 22640, 54985, 20389 | 8913.4, -21647.8, 8027.0 | -56.7 / -148.6 / 0 | 45 | false | – |
| signalCam_2 | looker_sky | 39507, -36256, 97849 | 15554.0, 14274.2, 38523.4 | -60.0 / 135.0 / 0 | 15 (default) | false | – |

The export indices in untitled_1 are #36185–36195. The signal rows themselves (looker_*, special/neutron_star) are in `docs/signals.md`.

### 1.2 Security camera classes (prop_camera*)

The hierarchy is `prop_C → prop_corded_C → prop_wallAttachable_C → prop_camera_bad_C → {prop_camera_C, _s, _good, _ultra, _cursed}`. `prop_camera_deco_C` derives directly from `prop_C` and is a decoration only.

The subclasses add no logic: their `init()` only calls the parent. They differ only in CDO values, the head mesh, and the post-process material instance.

| Class | `name` (list_props id of base) | Held item (list_props) | Display name | Head mesh | Base mesh | `res` | `updRate` s (fps) | `isGood` | `supportAudio` | PP material (normal / IR) |
|---|---|---|---|---|---|---|---|---|---|---|
| prop_camera_bad_C | cam_b | cam_h_0 | Camera [Bad] | meshes/camera/2/cam2_camHead | cam2_camBase | 234×192 | 0.125 (8) | – | – | Inst_ppmat_cam_1 / _1_ir |
| prop_camera_C | cam_b_0 | cam_h_1 | Camera [Med] | cam2_camHead1 | cam2_camBase1 | 352×288 | 0.083333 (12) | – | – | Inst_ppmat_cam_2 / _2_ir |
| prop_camera_good_C | cam_b_1 | cam_h_2 | Camera [Good] | cam2_camHead2 | cam2_camBase2 | 704×576 | 0.041667 (24) | ✔ | ✔ | Inst_ppmat_cam_3 / _3_ir |
| prop_camera_ultra_C | cam_b_3 | cam_h_3 | Camera [Ultra] | camOld2_ocamHead | camOld2_ocamBase | 1408×1152 | 0.008333 (120) | ✔ | – | Inst_ppmat_cam_4 / _4_ir |
| prop_camera_s_C | cam_s | cam_s | (blank) | camOld2_ocamHead | camOld2_ocamBase | 352×288 | 0.15 (6.7) | – | – | Inst_ppmat_cam_2 / _2_ir |
| prop_camera_cursed_C | cam_s | – | – | camOld2_ocamHead | camOld2_ocamBase | 704×576 | 0.05 (20) | ✔ | – | Inst_ppmat_cam_3 / _3_ir |
| prop_camera_deco_C | cam_b | – | – | meshes/camera/camera_camHead (+ material override) | – | – | – | – | – | – |

All mesh paths are under `/Game/meshes/camera/2/` unless written otherwise.

**Store** (`list_store`, category `NewEnumerator6` = essentials, size 1):

| Row | Class | Price |
|---|---|---|
| `cam_h_0` | prop_camera_bad_C | 20 cr |
| `cam_h_1` | prop_camera_C | 50 cr |
| `cam_h_2` | prop_camera_good_C | 120 cr |

Ultra (`cam_h_3`) and `cam_s` are not in the store; they are spawn menu only (list_props category 2).

**Shared CDO values (`prop_camera_bad_C`)**

| Property | Value | Meaning |
|---|---|---|
| `Index_0` | -1 | |
| `zoom` | 135 | |
| `clamp_X` | (-90, 90) | yaw |
| `clamp_Y` | (-89, 45) | pitch |
| `clamp_Z` | (30, 135) | FOV |
| `speed` | (20, 20, 20) | yaw, pitch and FOV, in °/s |
| `ignoreParentUnstick` | true | |

Inherited from `prop_wallAttachable_C` / `comp_wallAttachable_C`: `doStick = true`, `initForceStick = true`, `start = -2.5`, `end = 5`, `dir = -1`.

**Cursed camera.** `static = true`, `PrimaryActorTick.TickInterval = 30`.

**Component templates (prop_camera_bad SCS)**

| Component | Parent | Settings |
|---|---|---|
| `StaticMesh` (root) | – | Base mesh from list_props via `prop_C` |
| `head` | StaticMesh | `cam2_camHead` at (23.671, 0, 9.344). No shadow, mass 0.001 kg. Ignores Pawn, Visibility, Camera, Vehicle, Destructible and sound. |
| `PhysicsConstraint` | – | `staticmesh` ↔ `head`, linear free, collision disabled |
| `cam` (SceneCaptureComponent2D) | head | Relative (20, 0, 9). See the capture settings below. |
| `cam_ir` (SceneCaptureComponent2D) | cam | Same as `cam`, with ColorGamma 2 and the Translucency show flag also off |
| `preview` (CameraComponent) | cam | FOV 135 |
| `SpotLight` | cam | Inner cone 20°, outer cone 85°, no inverse-square falloff, falloff exponent 12, attenuation radius 3000, max draw distance 5000, intensity 1.5, `bVisible = false`. Visible only when `isLight`. |
| `l` (Particle, status LED) | head | (18.824, 0, 3.328), scale 0.5, draw distance 2500 |
| `ligh` (Particle) | SpotLight | `eff_glow_white`, scale 3, hidden |
| `Audio_button` | head | `audio/sort/buttonlong8`, volume 0.5, pitch 1.25, `att_default`, not auto-activated |
| `Audio_move` | head | `audio/effects/servoMotor_loop`, volume 0.15, pitch 1.1 |
| `Audio_zoom` | head | `audio/effects/servoMotor2_loop`, volume 0.15, pitch 1.5 |
| `radarPoint` (comp_radarPoint) | – | `color = (0, 1, 1, 1)` cyan (CDO default is red). See 1.6. |
| `comp_wallAttachable`, `stick` (Arrow, rot 0/180/0), `cord` (cord_C), `propThrown`, `physicsImpact` | – | |

**Capture settings for `cam`:**
- FOVAngle 135
- `bCaptureEveryFrame = false` and `bCaptureOnMovement = false`. Captures are manual only, through `capture()`.
- CaptureSource `SCS_FinalToneCurveHDR`
- CustomNearClippingPlane 1
- ColorGamma 1.2
- PostProcess blendable `Inst_ppmat_cam_N`
- Show flags off: AntiAliasing, EyeAdaptation, Bloom, ReflectionEnvironment, ScreenSpaceReflections
- CaptureSortPriority 2

**Post-process parameters.** The parent material is `materials/basic/ppmat_cam` (a scanline, colour-quantise and noise CCTV look):

| MI | amount | color | color_val | colorMult | colorPow | colorPow_2 | colors_A/B | dist | dist_m | dist_p | imageColors | ir | lines | mul | power | other |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| cam_1 | -0.2 | 0.25 | 2 | – | – | 2 | 128 | 20000 | 1 | 20 | 0 | 0 | 0.5 | 0.75 | 4 | linePow_1 4, linePow_2 6 |
| cam_1_ir | -0.3 | – | – | 1 | – | 2.5 | 32 | 50000 | 0 | 8 | 0 | 1 | 0.5 | 1 | 4 | ir_sr 10, linePow 5/5 |
| cam_2 | -0.15 | 0.25 | 2.25 | 3 | 0.3 | 2 | 128 | 50000 | 0.5 | 5 | – | 0 | 0.15 | 1 | 5 | |
| cam_2_ir | -0.3 | 0.25 | – | 1 | 0.3 | 2 | 128 | 100000 | 0 | 5 | – | 1 | 0.3 | 0.5 | 5 | |
| cam_3 | -0.15 | 1 | 2.5 | 2 | 0.3 | 2 | 256 | 200000 | 0.1 | 3 | 1 | 0 | 0.025 | 1 | 5 | |
| cam_3_ir | -0.3 | 1 | – | 1 | 0.3 | 2 | 128 | 200000 | 0 | 3 | 1 | 1 | 0.01 | 1 | 5 | |
| cam_4 | 0 | 0 | 2 | 1 | 1 | 1 | 512 | 200000 | 0 | 0 | 1 | 0 | 0 | 1 | 5 | res 19200×12800 |
| cam_4_ir | 0 | 0 | 0 | 1 | 0.3 | 1 | 512 | 200000 | 0 | 0 | 1 | 1 | 0 | 1 | 5 | |

There is also an `Inst_ppmat_cam_vid` for the handheld video camera.

### 1.3 prop_camera_bad_C behaviour (bytecode)

**BeginPlay**
1. `upd()`, then `Delay(0)`, then `saveInit()`.
2. `cam` and `cam_ir` run `HideActorComponents(GetActorOfClass(NewBlueprint16_C))`. `NewBlueprint16_C` is a hidden (`bHidden`) procedural-mesh Character that wanders the navmesh. It is excluded from every camera feed.
3. If the camera `IsChildActor()` (for example on a Kerfur), `SetActorEnableCollision(false)`.
4. `gamemode.allSecurityCameras.Add(self)`.

**`saveInit()`**
- If `Index_0 < 0`: `Index_0 = gamemode.cams.Add(self)`. If `cameraName == ""`, set `cameraName = "CAM_" + IntToText(Index_0, minIntegralDigits = 4)`, giving `CAM_0000`, `CAM_0001` and so on.
- Otherwise: `gamemode.cams[Index_0] = self` (after a save is loaded).

**Destroyed.** `allSecurityCameras.Remove(self)`. Note that `cams[]` keeps a null slot, and the laptop skips invalid entries.

**Interaction**
- `getActionOptions` returns `[8]`, which is `enum_interactionActions::NewEnumerator8` = **"Activate"**.
- `actionOptionIndex(action == 8)` sets `active = !active`, then calls `updState()`.
- `updState()` calls `upd()`, and plays `Audio_button` if the camera is now active.
- `lookAt` text: `"Camera: " + cameraName`.

**`upd()`**
- The `l` particle template is `eff_glow_red` if `!active`. If active, it is `eff_glow_green` when `spec` (the camera selected on a laptop) and `eff_glow_blue` otherwise.
- `SpotLight.SetVisibility(isLight)`.

**`setAngle(rot_X, rot_Y, zoom)`** (from the laptop sliders)
- If `!ignoreMove`, set `@rot_X` and `@rot_Y`.
- Always set `@zoom`, then call `move()`.

**`addAngle(dx, dy, dz)`** (keyboard remote control) adds to `rot_X`, `rot_Y` and `zoom`, then calls `move()`.

**`move()`** is a latent loop that runs every frame (`Delay(0)`) until the camera reaches its target:
```
head.pitch = FInterpTo_Constant(head.pitch, rot_Y, dt, speed.Y=20)
head.yaw   = FInterpTo_Constant(head.yaw,   rot_X, dt, speed.X=20)      // roll 0, relative to base
cam.FOVAngle = cam_ir.FOVAngle = FInterpTo_Constant(cam.FOVAngle, zoom, dt, speed.Z=20)
rot_X = clamp(rot_X, -90, 90); rot_Y = clamp(rot_Y, -89, 45); zoom = clamp(zoom, 30, 135)
Audio_move active  ⇔ !(|yaw-rot_X|<0.01 && |pitch-rot_Y|<0.01)
Audio_zoom active  ⇔ !(|zoom-FOV|<0.01)
stop when all three are within 0.01
```

**Capture**
- `capture()` calls `isIR ? cam_ir.CaptureScene() : cam.CaptureScene()`.
- `capture_light()` is a stub that sets `avg = 0`.

**`getInfo`** returns `res`, `updRate`, `rot_X`, `rot_Y` and `zoom`.

**Save data (`getData` / `loadData`).** `loadData` then calls `setRot()` (applies the head rotation instantly), `saveInit()` and `upd()`. `zoom`, `isIR` and `spec` are **not** saved.

| Array | Slot [1] contents |
|---|---|
| bools | `[active, isLight]` |
| floats | `[rot_X, rot_Y]` |
| ints | `[Index_0]` (slot [0]) |
| strings | `[cameraName]` (slot [0]) |

**Power: none.** `prop_wallAttachable` joins `powerControl.wallMounts` only when `@powered`, and the camera classes never set it. The `cord` child is hidden because `useCord` is false. Cameras draw no power and work during blackouts. The laptop itself still needs power.

**Wall mounting.** `prop_wallAttachable` BeginPlay calls `comp_wallAttachable.init(self, stick)`, then `sticking()` unless `static`. Grabbing calls `unstick`. This is the same wall-stick system as other wall props.

**prop_camera_cursed_C**
- `ignoreSave = true`.
- `gatherDataFromKey`: `gather = true`, `loadTransform = false`.
- `ReceiveTick` (every 30 s): if `daynightCycle.timeZ.X == 3` (hour 03:xx), a 10% weighted roll sets `active = true` and `cameraName = BytesToStringUtf8(GenerateRandomBytes(12))`, with `\r\n` replaced by `"NODONOISE"` (garbage text). Otherwise `active = false`.
- It only shows up in the laptop list (and is only watchable) at 3 AM.

**prop_camera_deco_C.** Every tick, `head` turns toward the player camera using `RInterpTo` at speed 10, with pitch and yaw relative to the actor clamped to ±90. It has no feed.

**Placed in untitled_1** (the head is offset (23.67, 0, 9.34) from the base; `cam` is at base + (20, 0, 9) in head space):

| Export | Class | Name | UE pos | s&box pos | P / Y / R | Notes |
|---|---|---|---|---|---|---|
| #29432 | prop_camera_cursed_C | prop_camera_cursed_2 | 2217, 4552, 5950 | 872.8, -1792.0, 2342.4 | -5 / -135 / 0 | key `su4vw3HaMaRU3mCvsYlXGg`. Static. `cam` at (2185, 4520, 5964). |
| #29433 | prop_camera_s_C | prop_camera_bad_2 | 109, 960, 6481 | 42.9, -378.0, 2551.6 | 0 / 0 / 0 | key `ieGehSgrkIbp3dbgkvp2Vg`. `bSimulatePhysics = true`. `cam` at (153, 960, 6499). |

Neither instance overrides `cameraName`, `active` or the rotation variables, so both start **inactive** with an empty name. At BeginPlay `saveInit` names them `CAM_0000` and `CAM_0001` in registration order. Other runtime sources of cameras:
- The Kerfur carries a `prop_camera_good` child at (0, -27, 60) (see `docs/brains-and-power.md`).
- The Kerfur Omega has one on its head.

### 1.4 Laptop Cams tab (`ui_laptop`, switcher page **5** = `canvas_cams`)

The switcher slot order (`switcher.Slots`) is:

| Index | Page |
|---|---|
| 0 | canvas_upgrade |
| 1 | canvas_signals |
| 2 | canvas_email |
| 3 | canvas_store |
| 4 | canvas_advs |
| 5 | **canvas_cams** |
| 6 | CanvasPanel_72 (mods) |
| 7 | canvas_pics |
| 8 | canvas_comps |
| 9 | canvas_char |
| 10 | canvas_floppyBrowser |
| 11 | canvas_subgame |

`button_tab_cams` calls `switcherSwitched(5)`. `switcherSwitched` calls `createRC()` when the active widget is `canvas_cams`, and `leaveRC()` otherwise.

**Widget tree** (anchors given as min → max):

```
canvas_cams <CanvasPanel>
├─ canv_15 <CanvasPanel>                anchors (0,0)→(0.75,1)  — viewport area
│  ├─ CanvasPanel_206                   anchors (0,0)→(0.94,0.9)
│  │  ├─ Image_34   brush inst_squareBorder_4 (frame)
│  │  ├─ Slider_camZ   Min 30 Max 135 Value 135 (zoom/FOV; centred)
│  │  ├─ canvas_drone (Collapsed) → CanvasPanel_421 → Image_161, img_droneBar (Inst_droneBar; Kerfur energy/100 → 'alpha')
│  │  ├─ img_image   brush inst_scanLines_5 → dynmat_cam, texture param 'image_a' = render target  ← THE FEED
│  │  ├─ VerticalBox_cam → TextBlock_176 "CAMERA DISABLED" (font_terminal)
│  │  └─ BackgroundBlur_128
│  ├─ Image_26
│  ├─ Slider_camY   Min -89 Max 45   anchors (0.94,0)→(1,0.9)   — tilt (right edge, vertical)
│  └─ Slider_camX   Min -90 Max 90   anchors (0,0.9)→(0.94,1)   — pan (bottom edge)
└─ canv_16 <CanvasPanel>                anchors (0.75,0)→(1,1)  — sidebar
   ├─ Image_31, Image_32  (inst_squareBorder_4)
   ├─ scrollbox_cams <ScrollBox> SelfHitTestInvisible   — uicomp_camSlot rows
   └─ HorizontalBox_76
      ├─ Button_camC       icon 'back'        Kerfur remote-control toggle
      ├─ Button_camFl      icon 'light'       flashlight (isLight)
      ├─ Button_camIR      icon 'infrared'    IR (isIR) / drone light
      ├─ Button_camUpd     icon 'reload'      → genCams() (refresh list)
      ├─ Button_listen_on  icon 'camSound'    (Collapsed by default)
      └─ Button_listen_off icon 'camSoundNo'
```
All the buttons use the `pc_openFile` style background.

**`uicomp_camSlot` (row widget).** Tree: `CanvasPanel_0 → CanvasPanel_106 → { TextBlock_name, Image_81 (inst_squareBorder_4), Button_33 (style MAT_Groups_Visibility, click sound buttonshort16), EditableTextBox_342 }`.
- Variables: `txt`, `index`, `laptop`, `cam`, `drone`.
- Construct: if it is a drone row, the textbox shows `txt` ("DRONE"). Otherwise it shows `cam.cameraName`, and the slot re-fetches `cam = gamemode.cams[index]`.
- `Button_33` click calls `laptop.setCam(cam, self, null)`, or `setCam(null, self, drone)` for a drone row.
- Textbox changed (drone): resets the text and shows the hint **"Cannot rename a drone camera"**.
- Textbox committed: `cam.cameraName = Left(text, 16)` (or "DRONE"). **Renaming is limited to 16 characters.**
- `upd()`: `Image_81` tint is green (0, 1, 0, 1) if `laptop.camSelect == self`, else yellow (1, 1, 0, 1).

**`genCams()`** (runs only from `Button_camUpd`; the tab button does not rebuild the list):
1. Removes all `camSlots` and clears the array.
2. For every valid **and active** `gamemode.cams[i]`, it creates a `uicomp_camSlot` (txt = cameraName, index = i, laptop, cam) in `scrollbox_cams`.
3. It then adds one row per valid and active `gamemode.drones[j]` (txt "DRONE").
4. Finally it calls `Update Cam(true)`.

**`setCam(cam, camSelect, drone)`**

*Drone row:*
- `@cam = null`. Sliders X and Y become ±5000 and Z becomes ±180.
- `createRC()`, then `upd()` every slot.
- RT is 704×576 and `camUpd = 0.041667`. `drone.cam` and `drone.cam_ir` render to it.
- `canvas_drone` is visible.

*Camera row:*
1. `@drone = null`. Sliders are X [-90, 90], Y [-89, 45], Z [30, 135].
2. The old `cam.spec = false; cam.upd()`. Then `@cam = cam`, `camSelect`, `createRC()`, and `upd()` every slot.
3. The new `cam.spec = true; cam.upd()`, which turns its LED green.
4. `getInfo` gives `camRes = res` and `camUpd = updRate`. The sliders are set to `rot_X`, `rot_Y` and `zoom`.
5. `rt = CreateRenderTarget2D(res.X, res.Y, format 6 = RTF_RGBA16f, clear black)`, `rt.Filter = 0` (**nearest**).
6. `dynmat_cam.'image_a' = rt`; `cam.cam.TextureTarget = cam.cam_ir.TextureTarget = rt`. Then `updCam()`.
7. If the camera's parent actor is a `p_kerfus_C`, set `@kerfur`. If it is a `kerfurOmega_C`, set `@kerfur_o`. In either case `canvas_drone` is shown.

**Capture loop** (ubergraph @223, a self-rescheduling `Delay(camUpd)`):
```
if switcher.ActiveWidgetIndex == 5
   and distance(PlayerCameraManager, laptop actor) < 200 cm:
     if cam valid:   if cam.active → cam.capture(); VerticalBox_cam hidden; isCam = true
                     (kerfur: dynmat_dronebar.alpha = kerfur.energy/100)
     elif drone valid and drone.active → drone.capture(self) (same)
     else → ClearRenderTarget2D(rt, black); VerticalBox_cam visible ("CAMERA DISABLED"); isCam = false
Delay(camUpd) → repeat
```
A second loop runs every 1 s and calls `cam.capture_light()` (a no-op).

The feed refresh rate is therefore the tier's `updRate`: 8, 12, 24 or 120 fps, 6.7 fps for `_s`, 20 for cursed, and 24 for the drone. It runs **only while the Cams tab is open and the player is within 2 m of the laptop**.

**Controls**

| Widget or key | Handler | Effect |
|---|---|---|
| Slider_camX changed | `cam.setAngle(v, Y, Z)` | Drone: `drone.move(v, 0, 0)` |
| Slider_camY changed | `cam.setAngle(X, v, Z)` | Kerfur Omega: `remoteControlSpeed = lerp(200, 800, (v+89)/134)`. Drone: `move(0, 0, v)`. |
| Slider_camZ changed | `cam.setAngle(X, Y, v)` | Drone: `move(0, v, 0)` |
| Slider MouseCaptureBegin / End | `camX/Y/Z_hold = true / false` | On End with a drone, all sliders reset to 0 (spring joystick) |
| Button_camIR | `cam.isIR = !cam.isIR; updCam()` | Drone: `drone.alight(!lightActive)` |
| Button_camFl | `cam.isLight = !cam.isLight; cam.upd()` (spotlight) | Plays `buttonlong7` (2D) |
| Button_camC | Toggles `kerfur.remoteControl` or `kerfur_o.remoteControl` | Omega: `move(true)` |
| Button_camUpd | `genCams()` | |
| Button_listen_off → on | See below | |

**Listen.**
- Requires `localGameRules.experimentalWip`, else the hint "This WIP feature is disabled!".
- Not while RCM is recording: "Cannot override the listener".
- Requires `hasEquipment('headphones')`, else "Headphones are not equipped!".
- Requires `cam.supportAudio` (good tier) or a drone, else "The audio is not supported!".
- On success: `SetAudioListenerOverride(cam.cam)`, `PushSoundMixModifier(smix_camera)`, `laptop.audio_camnoise` on, `isListening = true`.
- `Update Cam` turns it off: `ClearAudioListenerOverride`, `PopSoundMixModifier`, and noise off.

**`updCam()` button states**

| Button | Opacity or state |
|---|---|
| Button_camIR | 1.0 if `cam.isIR`, else 0.25 |
| Button_camFl | 1.0 if `cam.isLight`, else 0.25 |
| Button_listen_on / off | Enabled = `cam.supportAudio` |
| Button_camC | 1.0 if the Kerfur's `remoteControl`, else 0.25 |
| Drone mode | IR shows `drone.lightActive`, Fl is 0.25, listen is enabled |

**Keyboard remote control (`createRC` / `leaveRC` / `tick_RC` / `moveRC` / `keyboardRC`)**
- `createRC` (Cams tab active and a cam, Kerfur, Kerfur Omega or drone selected): binds the player's `leaveRC` delegate. If `gamemode.analogPanels.physMods` contains **module 7**, it binds `keyboardRC`, sets `RC_active = true` and shows the hint "Remote Control enabled". Otherwise it shows "Remote Keybord Control module is missing!" (sic).
- `leaveRC` unbinds and sets `RC_active = false`.
- `keyboardRC` maps keybinds (lib `Get Key Bind`) to inputs:

| Key | Input |
|---|---|
| W | `inputRC_forward` |
| S | `inputRC_backward` |
| A | `inputRC_left` |
| D | `inputRC_right` |
| Q | `inputRC_down` |
| E | `inputRC_up` |
| LeftShift | `inputRC_shift` |
| SpaceBar | Kerfur `RCjump()` or Omega `Jump()` |

- `tick_RC`: while `RC_active`, calls `moveRC(camMultiply = (30,30,30), droneMultiply = (5000,150,5000), kerfurMultiply = (1,1,1), kerfurO_Multiply = (1,1,1))`. For a camera:
  ```
  cam.addAngle((D−A)·30·dt, (W−S)·30·dt, (E−Q)·30·dt)   // pan, tilt, zoom at 30°/s; the head then slews at 20°/s
  ```
  Drone: `move((W−S)·5000·k, (A−D)·150·k, (E−Q)·5000·k)` with `k = shift ? 0.25 : 1.25`. The Kerfur and Omega have their own vectors (out of scope).

### 1.5 Plasma TV as a CCTV monitor (`prop_tv2`)

- In `ui_tvInterface`, entering a camera name calls `radio.bindCamera(Name)`. It searches `gamemode.allSecurityCameras` for a matching `cameraName` (string equality). On a miss it shows the hint "cam not found". It then calls `setAsSecurity(valid)`.
- `bindCamera`:
  - `securityRT = CreateRenderTarget2D(cam.res, format 2 = RGBA8)`.
  - `cam.cam.TextureTarget = cam.cam_ir.TextureTarget = securityRT`.
  - `dynmat_security.'tex' = securityRT`.
- **Caveat:** this steals the camera's TextureTarget from a laptop that is viewing the same camera. The last one bound wins.
- `setAsSecurity(true)` adds the TV to `ticker_securityMaster.activeSecurityTvs` and `securityTvsRates`. A duplicate gives the hint "This TV class is already on the scene".
- **`ticker_surveilanceMaster.ReceiveTick`** (round-robin):
  ```
  repeat clamp(settings.securityCamUpdateRate, 1, #tvs) times:
     i = (i+1) % #tvs; rates[i] += dt
     if rates[i] >= tv.bindedCamera.updRate:
         rates[i] %= updRate
         if tv.renderCam && tv.WasRecentlyRendered(0.2) && dot(playerCam − tv, tv.forward.Forward) > 0:
             tv.bindedCamera.capture()
  ```

### 1.6 Radar: `rd.filter cams`

- `comp_radarPoint` BeginPlay calls `gamemode.addRadar(owner)` and binds `owner.OnDestroyed → removeRadar(owner)`. The CDO has `active = true` and `color = (1, 0, 0, 1)`. **The camera's template overrides the colour to (0, 1, 1, 1).**
- The radar groups blips by colour. `rd.filter cams` toggles colour (0, 1, 1, 1) in `ap.radar_skipColors` (see `docs/computers.md:398`; this is already implemented in `SatTerminal.cs` and `DeskState.Filters`). Every `prop_camera*` with a `radarPoint` appears as a cyan "Cameras" blip. That includes the Kerfur's child camera, but not the deco camera or `signalCam`.
- **s&box state today:** `VotvReceiver.cs:~420` emits `orgs`, `macs`, `npcs` and `bcns`, but nothing for `cams`. `VotvScreens.FilterColors[0]` is (0, .5, 1). VotV's colour is (0, 1, 1).

### 1.7 Handheld video camera (not CCTV)

`prop_vidcam_*` and `ui_vcam` / `ui_vcamOverlay` are the handheld recorder.

| list_props row | Display name | Mesh |
|---|---|---|
| vidcam_0 | Video camera (low quality) | vidcam |
| vidcam_1 | Video camera (medium quality) | vidcam1 |
| vidcam_2 | Video camera (high quality) | vidcam2 |
| vidcam_superhigh | – | – |
| vidcam_supershit | Video camera (supershit) | – |

`vidcamTripod` is a separate row. Store rows `vidcam_0..2` exist. It uses `Inst_ppmat_cam_vid` and is unrelated to the laptop Cams tab. `digcam` and `printcam` are photo cameras.

### 1.8 s&box implementation plan

**1. Component `VotvSecurityCamera`** (new file `votv/Code/Components/VotvSecurityCamera.cs`).
- Attach it from `VotvMap.BuildMachines` / `BuildInteractives` for placed `OwnerClass` matching `prop_camera(_bad|_s|_good|_ultra|_cursed)?_C`. Also attach it in `VotvInventory.Spawn` when `item.ActorClass` / list_props `Class` is one of those classes, so store-bought `cam_h_*` work. Keep `prop_camera_deco_C` as a tiny look-at-player component, or skip it.
- Tier table (res, updRate, isGood, supportAudio, PP index) is hardcoded from 1.2, or read from the CDO through the existing `PropertyReader`, as `VotvCatalog` does.
- **Synced, host-authoritative state:** `Active`, `IsLight`, `IsIR`, `RotX`, `RotY`, `Zoom` (default 135), `Name` (≤16 chars, default `CAM_0000` by registration order), `Index`.
- Clients send `RequestToggle`, `RequestAngle(x, y, z)`, `RequestRename` and `RequestLight` / `RequestIR` through `VotvWorldSync`, using the same pattern as `RequestPoster`. The host clamps to X ±90, Y [-89, 45], Z [30, 135].
- Each machine slews the `head` child locally at 20°/s (yaw, pitch and FOV) from the synced targets. It plays `servoMotor_loop` (0.15 volume, 1.1 pitch) and `servoMotor2_loop` (0.15, 1.5) while moving, and `buttonlong8` (0.5, 1.25) on activate.
- LED colour: red when off, blue when on, green while selected by a local laptop. Use a small tinted sprite or emissive at the `l` offset (18.8, 0, 3.3).
- Spotlight with outer cone 85, inner cone 20, radius 3000 cm ≈ 1181 in, toggled by `IsLight`.
- Radar: add `Contact { Kind = "cams", Name, X, Y }` for every `VotvSecurityCamera` in `VotvReceiver` (around line 420), regardless of radar modules. VotV adds it unconditionally through `comp_radarPoint`. Fix `FilterColors[0]` to `new Color(0, 1, 1)`.
- Cursed camera: the host checks every 30 s that `VotvDayNight` hour == 3, with a 10% roll for active plus a garbage name; otherwise inactive. It is not saved.
- **Power:** none (matches VotV).

**2. Rendering, on demand only.** One `CameraComponent` lives on a hidden child of the *selected* camera's `cam` socket:
- Local position: base → head (23.671, 0, 9.344) cm → cam (20, 0, 9) cm, converted to inches.
- `Enabled = false` and `IsMainCamera = false`.
- `FovAxis = Horizontal` (UE `FOVAngle` is horizontal), `FieldOfView = Zoom`, `ZNear = 1 / 2.54`.
- `RenderExcludeTags` covers anything like `NewBlueprint16`, plus the camera's own head and base.

In the laptop Cams view (`VotvScreens.Laptop`, `c.Tab == 5`), which is per viewer, so each client renders only its own view:
- On `setCam`, create `Texture.CreateRenderTarget("votv-cam", ImageFormat.RGBA16161616F or RGBA8888, new Vector2(res.x, res.y))`. Keep it until the selection changes, then dispose it.
- Bind it as `img_image`'s `Style.BackgroundImage`, with point filtering where the panel allows it, to match `rt.Filter = 0`.
- Each frame, only while `c.Tab == 5 && cam.Active && the local camera is within 200 cm (78.74 in) of the laptop && the screen is focused or visible`, accumulate dt. When it reaches ≥ `updRate`, call `camera.RenderToTexture(rt)` once.
  - The ultra tier at 120 fps is effectively every frame. Consider capping it at the display frame rate.
- Otherwise, clear or hide `img_image` and show `VerticalBox_cam` ("CAMERA DISABLED").
- On tab change or leaving the computer (`switcherSwitched` ≠ 5 → `leaveRC`), drop the per-frame hook. This gives **zero GPU cost when the tab is closed**.
- Do not set `CameraComponent.RenderTarget` permanently: that renders every frame.
- Post-process: approximate `ppmat_cam` with s&box post effects on the capture camera (film grain or noise, scanlines via the `inst_scanLines_5` brush already on `img_image`, colour quantise). IR uses grayscale with higher gamma (ColorGamma 2 vs 1.2). Turn off bloom and AA (`DisableAntiAliasing`, `EnablePostProcessing` only if needed).

**3. Cams tab UI** (`VotvScreens.Laptop`; the Tabs index 5 already exists).
- `Button_camUpd` rebuilds `scrollbox_cams` from the host list of *active* cameras, ordered by Index, using `uicomp_camSlot` (`UmgPanel.ReadDocument`, as `EmailSlot` does): `EditableTextBox_342` shows the name, `Image_81` is tinted green or yellow, and `Button_33` selects.
- Sliders X/Y/Z map to `RequestAngle`, throttled to about 10 Hz.
- `Button_camIR`, `Button_camFl` and `Button_camC` (Kerfur) are wired as in 1.4.
- `Button_listen_on/off` stays disabled; it is a WIP flag in VotV and is shortcut-worthy.
- Keyboard RC requires desk module 7 in `Simulation.Modules`. It sends `addAngle` deltas at 30°/s from the WASDQE keybinds, with the same hint strings.

**4. TV binding (`prop_tv2`)** is optional and later. It is the same on-demand render, gated on the TV being visible and the player in front of it, and is limited to `securityCamUpdateRate` TVs per tick.

**5. `signalCam` (separate work, in Signals).** When a `looker_*` signal is processed, render the detector image once from the matching `signalCam` transform and fov (with the breath sway if set) into a 352×288 RT. It is **not** part of the CCTV feature and needs no live rendering.

**Files to touch:**
- new `Components/VotvSecurityCamera.cs`
- `Resources/VotvMap.cs` (attach to placed cameras)
- `Player/VotvInventory.cs` `Spawn` (attach on spawn)
- `Components/VotvScreens.cs` (Cams tab and FilterColors)
- `Components/VotvReceiver.cs` (cams contacts)
- `Multiplayer/VotvWorldSync.cs` (requests)
- `Signals/DeskState.cs` (optional camera list in the snapshot, or the cameras are read directly from the scene, since they are networked objects)

**Not verified:**
- The exact `int_ttrigger` function `objectRenderer` calls on `sigCam.trigger`.
- `ppmat_cam`'s node graph; only the MI scalar values were read.
- `settings.securityCamUpdateRate`'s default.
- `NewBlueprint16_C`'s gameplay purpose (only its hidden status).

## 2. Coordinate radar towers, radio tower and fuses (VotV 0.9.0n)

Sources: kismet bytecode of `objects/misc/coordRadarDish`, `objects/radiotower`, `objects/misc/radiotowerPoof`, `objects/generatorFuckuper`, `objects/prop_fuse`, `objects/drone`, `objects/droneConsole`, `test/analogDScreenTest`, `umg/ui_console`, `umg/windows/ui_coordinates`, `main/mainGamemode` (full, unfiltered), `main/enums/enum_physicalModules`, datatables `list_props` / `list_store`, and the `untitled_1` placements. Coordinates are UE cm; s&box inches are `(x, -y, z) / 2.54`. Offsets like `@4823` are ubergraph bytecode offsets. Anything not read directly from bytecode is marked **inferred**.

### 2.1 What exists and what the names are

There are no `CR1/CR2/CR3` classes. The three coordinate towers are three `coordRadarDish_C` instances. They are named by their `id` (+1) in the console: `cr1`, `cr2`, `cr3`.

| Console name | Actor (untitled_1) | `id` | `analogPanels.pingDishes[i]` | ui_coordinates vertex | Desk bulbs (analogDScreenTest) |
| --- | --- | --- | --- | --- | --- |
| `cr1` | `coordRadarDish_2` | 0 (default) | 0 | `coordinate_0` | `eff_coordbulb_r1/_r2` (red) |
| `cr2` | `coordRadarDish2` | 1 | 1 | `coordinate_1` | `eff_coordbulb_g1/_g2` (green) |
| `cr3` | `coordRadarDish3` | 2 | 2 | `coordinate_2` | `eff_coordbulb_b1/_b2` (blue) |

`mainGamemode` also stores them as `coordinateRadars[id]` (@60473).

**Fuses live in the towers, not in the transformers.**
- `coordRadarDish` has **8 slots**: CDO `fuses = [1,1,1,1,0,0,0,0]`, so 4 are live at start.
- `radiotower` has **6 slots**: CDO `fuses = [1,1,1,0,0,0]`, so 3 are live at start.
- `transformerMGPanel_C` (×3) is the generator transformer knob/slider minigame. It has no fuse code (0 matches for "fuse"); it belongs to the generators and `tr.check`.
- `prop_swinger_transformerDoor_C` (×3) are the doors of the transformer boxes.

Slot state is a byte: `0 = Empty`, `1 = Live`, `2 = Broken`. The hover text is `Fuse {ind}: {status}`, with `Empty` / `Live` / `Broken`.

### 2.2 Placed actors (untitled_1)

**Coordinate radar towers.** The root is the tower foot. The panel sits on top of a 32.9 m tower (`base` at +3290 cm), and a `ladder_old_C` child actor climbs up to it.

| Actor | Root UE (cm) | Root s&box (in) | Yaw | Panel `base`/`SkeletalMesh` UE | `fusesRoot` UE | `buttonLever` UE | Ladder UE |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `coordRadarDish_2` (cr1) | 10390, 44595, 16843 | 4090.6, −17557.1, 6631.1 | 90 | 10390, 44595, 20133 | 10244, 44582, 20149 | 10247, 44604, 20160 | 10630, 44595, 16943 |
| `coordRadarDish2` (cr2) | 54000, −32655, 9538 | 21259.8, 12856.3, 3754.9 | 180 | 54000, −32655, 12828 | 54013, −32801, 12843 | 53991, −32798, 12855 | 54000, −32415, 9638 |
| `coordRadarDish3` (cr3) | −62450, −36980, 15898 | −24586.6, 14559.1, 6258.9 | 0 | −62450, −36980, 19188 | −62463, −36834, 19203 | −62441, −36837, 19215 | −62450, −37220, 15998 |

Per-instance properties:
- Only `id`, `key`, the arrays rebuilt by the construction script (`puzzle_buttons/lights/puzzleMeshes [9]`, `fusesButtons/fusesFuses [8]`) and `brokenLightState = True` are stored.
- `isBroken`, `fuses` and `puzzleLights` use the CDO values (`puzzleLights` = 9× true, `dist = 10.2898`).

Keys:
- cr1 `4GaZoNm3MHmxRIqsl1BqPQ`
- cr2 `jwbe0-5eudRsnBPIyhBMnA`
- cr3 `5L_4ZIrGOd-bTbVzBdnxYA`

coordRadarDish components (SCS template, relative to the root):

| Component | Asset / value |
| --- | --- |
| `coordRadarDraft` | mesh `coordinateRadarTower` |
| `base` | mesh `coordinateRadar_base` @ (0, 0, 3290) |
| `rot_Z` | mesh `coordinateRadar_top`; `setRot(angle)` sets its world roll |
| `SkeletalMesh` | `meshes/coordinateRadar/panel/coordinateRadarPanel`, AnimBP `coordinateRadarPanel_Skeleton_AnimBlueprint_C`, montage `coordinateRadarPanel_Skeleton_Montage` with sections `open`/`close` and notify `finish`; material slot 1 = `inst_coordRadarPanel_on` / `inst_coordRadarPanel_off` |
| `meshLever` | `coordinateRadarPanel_lever` (rides `Arrow`) |
| `panel` | billboard @ (0, −21.14, 34.51): puzzle root |
| `fusesRoot` | billboard @ (−13.01, −26.13, 22.44) |
| `lever` | billboard @ (9.20, −23.22, 11.17) |
| `button_retract1` | (−8.13, 173.25, 113.24) |
| `button_retract2` | (23.56, −23.22, 11.69): open/close the panel |
| `eff_light1..4` | `eff_glow_green` ×10 scale at (±391, ±391, 3500) |
| `PointLight..PointLight3` | colour (89, 255, 89), radius 2000 |
| `ChildActor` | `ladder_old_C` @ (0, −240, 100) |
| `watchYoStep` | `watchYourStepVolume_C` @ (0, −960, 25), scale (1, 6.125, 1) |
| sounds | `audio_click` `button_computer_click`, `audio_fail` `newdesk_panelCoord_pingFailed`, `audio_success` `newdesk_panelCoord_pingSuccess`, `audio_lever` `door0_open`, `audio_fuseInsert` `drive_out`, `audio_fusePullout` `drive_in` |
| `leverTL` | timeline length 1.0 s; drives `Arrow` relative roll `RLerp(1°, 179°, a)` |

Generated components:
- The puzzle row: for each light *i*, a box at `((i − last/2) · dist, −4, 0)` on `panel`, a particle (`eff_glow_green`/`_red`) at (0, −3, 1.5), and a mesh (yaw 180).
- The fuse grid: for slot *i*, a box at `(i%2 · −26.0526, 0, i/2 · −9.8264)` on `fusesRoot`, rotation (P180, Y90, R90). This is 2 columns × 4 rows. Each box holds a `fuse_fuse` / `fuse_fuseBroken` mesh, hidden when the slot is Empty.

**Radio tower `radiotower_2`.**
- Root at UE (1975, −3150, 6090), s&box (777.6, 1240.2, 2397.6), yaw 0, key `radiotower`.
- CDO: `height = 9`, `puzzleSize = (5,5)`, `fuses = [1,1,1,0,0,0]`.
- The instance stores 25 puzzle components and 6 fuse components.

| Component | Asset / world UE (cm) |
| --- | --- |
| `found` | `radiotower_base` @ root |
| `segm_r` / `segm_w` (ISM) | `radiotower_segment` (red, odd i) / `radiotower_segment1` (white, even i) at z = 200 + i·900, i = 0..height (10 segments) |
| `top` | `radiotower_top` @ +8300 (14390 world) |
| `topPoint` | +8500 (world 14590) |
| `rend` | `cube` with `invisible` material @ +4500, scale (10, 10, 90); used only for `WasRecentlyRendered` |
| `gameBase` | `towergamepanel_base` @ (1975, −3079, 15295), the panel at the top |
| `leverConfirm` | `towerpanelParts_applyLever` (1949, −3081, 15446); the box `button_confirm` is the same |
| `leverReset` | `towerpanelParts_resetLever` (1962, −3082, 15406); `button_reset`; slides 9 cm on X over `TL_reset` |
| `InstancedStaticMesh` | `towerpanelParts_light`: puzzle lamps (`puzzleRoot` (1963, −3078, 15420)) |
| `fusesRoot` | (1945, −3076, 15387); 6 slots at `x = (i − last) · 12` cm, mesh yaw −90 |
| `fix` | box (2035, −3000, 15545); hover `Status: Lost connection` / `Status: All fine` |
| `door_L`, `door_R` | `prop_swinger_C` panel doors (1922 / 2028, −3050, 15403) |
| `ladder` | `ladder_old_C` (1975, −3275, 6200), yaw 90 |
| `ParticleSystem..3` | `eff_glow_red` ×25 at (±305, ±305, 1030) relative to `Scene` (world z 16420) |
| `RectLight` | red (255, 0, 0), 20000 intensity, 1000×1000 source, radius 5000 (world z 16495) |
| `greebles_0..3` | `radiotower_greeble1..4`, built by seeded `generateGizmos` (8 segments × 3 subsegments, starts (±140, ±140, 1100)) |
| sounds | `audio_beep` `buttonshort6`, `audio_click` `button_computer_click`, `audio_fail` `newdesk_panelCoord_pingFailed`, `audio_success` `newdesk_panelCoord_pingSuccess`, `audio_lever` `door0_open`, `audio_scramble` `newdesk_panelCoord_stageChange`, `audio_spark` `sparkSh_Cue`, `audio_fuseInsert` `drive_out`, `audio_fusePullout` `drive_in`; `eff_spark` = `eff_spark_small` |
| `TL_lever`, `TL_reset` | 1.0 s each. `leverConfirm` roll `RLerp(175°, 5°)`. `TL_reset` has an event track `reset` |

**The 10 `prop_fuse_C`** all use mesh `fuse_fuse` and simulate physics.

| Actor | UE (cm) | s&box (in) | Rot (P/Y/R) | Context |
| --- | --- | --- | --- | --- |
| `prop_fuse_2` | −1506, 1353, 6936 | −592.9, −532.7, 2730.7 | 0/0/90 | base storage shelf (drives, screwdriver, bandage nearby) |
| `prop_fuse2_5` | −1632, 1284, 6996 | −642.5, −505.5, 2754.3 | 0/0/90 | same shelf, `prop_openContainer5_8` |
| `prop_fuse3` | −1623, 1284, 6996 | −639.0, −505.5, 2754.3 | 0/0/90 | same |
| `prop_fuse4_2` | −40200, −47950, 14545 | −15826.8, 18878.0, 5726.4 | 50/35/0 | hut with plastic chair (indoor volume) |
| `prop_fuse5_5` | 39860, 19750, 16965 | 15692.9, −7775.6, 6679.1 | 65/0/0 | hut (water can, MRE, drive) |
| `prop_fuse6_8` | −55015, 23570, 10890 | −21659.4, −9279.5, 4287.4 | 90/0/25 | shed (car battery charger, oil can) |
| `prop_fuse7_11` | −33200, −53815, 15710 | −13070.9, 21187.0, 6185.0 | −80/0/0 | `prop_openContainer8_2` beside `trasher2_2` |
| `prop_fuse8_14` | −33195, −53815, 15720 | −13068.9, 21187.0, 6189.0 | 0/0/85 | same container |
| `prop_fuse9_17` | −33175, −53830, 15715 | −13061.0, 21192.9, 6187.0 | 40/−35/0 | same container |
| `prop_fuse10_20` | −33180, −53815, 15715 | −13063.0, 21187.0, 6187.0 | 60/0/0 | same container |

Item rows:
- **`list_props` `fuse`**: mesh `fuse_fuse`, `spawnAsObject = prop_fuse_C`, displayName "Fuse", description "A fuse prevents machinery from breaking down.\r\nCan be used on:\r\n- Radio tower\r\n- Coordinate radars". Other fields: price 1, canHold/canCollect true, not heavy.
- **`list_props` `fuse_0`**: mesh `fuse_fuseBroken`, no `spawnAsObject` (plain `prop_C`), "Broken fuse", "A broken fuse, can only be deconstructed".
- **`list_store` `fuse`**: price **40**, object `prop_fuse_C`, category `enum_shopCats::NewEnumerator6` (essentials), size 1.
- `prop_fuse_C` has only `getPriceMultiplier → 0.25` and CDO `name = fuse`.

### 2.3 Coordinate tower decay (who breaks it)

**The only live driver is `generatorFuckuper_C`** (`generatorFuckuper_2` at UE (6400, 6425, 6680), found by the gamemode @39461):

1. BeginPlay: wait for the gamemode, then `setRandomCoordTowerIndex()` (`coordTowerID = RandomInt(0, LastIndex(pingDishes))`, so 0..2), `setRandomTRansfID()`, timers `sendElec` 5 s and `timer_transformers` 30 s, then call `timer_coordTowers()` once.
2. `timer_coordTowers` (@1811) runs only if `gameRules.enableCoordRadarDecay`:
   1. Re-arm itself once after `RandomFloatInRange(3000, 3600)` s.
   2. `p = Lerp(0, 0.75, clamp(day / 14, 0, 1))`, where `day` comes from `daynightCycle.getNamedDaytime`. If `RandomBool(p)`:
      - First success ever: only set `coordFirst = true` (no damage).
      - Later successes: `t = pingDishes[coordTowerID]`; if `!t.isBroken`, call `t.Scramble Radar Dish()`.
   3. Then, every tick regardless: with 10 % chance, re-roll `coordTowerID`.

So one tower is the "current target" and damage is focused on it.

`coordRadarDish.breakdown` (timer 3600–4500 s, then a 50 % scramble, re-armed) exists in the BP, but **nothing ever arms it**. No dumped asset that imports `coordRadarDish_C` calls `breakdown` or binds it, and BeginPlay (@4071) does not. It is dead code; do not port it. `docs/signals.md` describes it as live.

Other triggers:
- `reachedByExplosion(location)`: if the explosion is within 1000 cm of `base` and the tower is not already broken, `Scramble Radar Dish()`.
- `loadData`: if the saved `isBroken` is true, it calls `Scramble Radar Dish()` again after restoring `fuses` (the puzzle is not saved).

### 2.4 `Scramble Radar Dish()` (coordRadarDish), exact

```
if graceHeal > 0: graceHeal -= 1; return          // the grace absorbs this hit entirely
if fuses contains 1:                              // a live fuse absorbs it
    fuses[first index of 1] = 2; updFuses()
    coordDishDamaged(self, damagedHealth=true); return
for i in puzzleLights: puzzleLights[i] = true     // reset to solved
if !skipPuzzle:                                   // skipPuzzle = !gameRules.enableLightsOut
    scr = shuffle([0..n-1]); resize(scr, n/2)
    for i in scr: switchNeighbors(i, false)       // toggles i, (i+1)%n, (i-1+n)%n
updPuzzle(); isBroken = true; updBroken(); moveLever(false)
coordDishDamaged(self, damagedHealth=false)
```

- **Fuse burn rate:** exactly **one live fuse per damaging event**. There is no per-second wear and no durability value. A tower with k live fuses survives k hits; the (k+1)-th hit breaks it.
- `graceHeal` is set to 1 after every lever repair, so the first hit after a repair is free.
- Puzzle length `n` = `puzzleLights` resized at BeginPlay by `gameRules.difficulty`: Easy++ 3, Easy 6, Normal 6, Hard 8, Hard++ 10. The CDO/editor value is 9.

`updBroken()`:
- `eff_light1..4` use template `eff_glow_red` if broken, else `eff_glow_green`.
- The 4 PointLights are `(1, 0.1, 0.1)` red or `(0.1, 1, 0.1)` green.
- It fires `stateChanged(isBroken)`.
- Broken: a looping 0.25 s timer (`brokenLightTimer`) flips `brokenLightState` and swaps `SkeletalMesh` material 1 between `inst_coordRadarPanel_on` and `_off`, so the panel blinks. Fixed: clear the timer and `brokenLightState = true` (`_on`).

### 2.5 Repairing a coordinate tower (player steps)

All interaction is action 4 (use). It is gated as follows: ignored while `isAnim`. Look-at targets are computed in `getActionOptions`: `buttonLever` → "Lever", a puzzle box → `Switch [{i}]`, a fuse box → `Fuse {ind}: {status}`, `button_retract1/2` → "Open/Close".

1. Climb the ladder and press `button_retract1/2`. This plays montage section `open` (or `close` if `opened`). `opened` toggles on the notify `finish`, and `audio_lever` plays.
2. If not `opened` or `leverMoving`, nothing else responds.
3. Fuse slot:
   - Live → hint "The fuse is locked in".
   - Broken → the player receives a **`fuse_0`** prop (Broken fuse) in hand, the slot becomes 0, and `audio_fuseInsert` plays.
4. Holding a `prop_fuse_C` and using an Empty slot (`playerUsedOn`):
   - On difficulty 0/1 (Easy++/Easy) `solvePuzzle()` runs first: all lights on, `audio_success`, `isBroken = false`. This repairs the tower without the lever and does **not** set `graceHeal`.
   - Then `fuses[i] = 1`, `audio_fusePullout`, `updFuses()`, and the held fuse is destroyed.
   - A non-empty slot gives the hint "Fuse slot is occupied".
5. If `isBroken`:
   - Puzzle switch *i* → `switchNeighbors(i, true)` + `audio_click`.
   - Lever → `moveLever(true)` (lever timeline forward, `audio_lever`).
   - On finish forward: any light off → `audio_fail` and the lever returns. Otherwise `audio_success`, `isBroken = false`, `updBroken()`, `graceHeal = 1`.
6. If not broken: hint "Coordinate radar is working fine".

Save data (`getData`/`loadData`): `bools[0].bools[0] = isBroken`, `bytes[0].vectors = fuses`.

`insertFuseIn()` and `createMinigame()` are uncalled helpers.

### 2.6 Effect of a broken coordinate tower

This was verified against `ui_coordinates`, `analogDScreenTest` and `ui_console`. The tower is **not** referenced by the space renderer or the ping (`gatherSignal`). Pings, drift, the triangle and the cooldown all keep working.

- **Vertex "bring to cursor" fails for that tower only.**
  - Desk buttons `screenbutton_bringCoord1/2/3` call `ui_coordinates.movePointToCursor(0/1/2)`, and `bringCoordCent` calls `changeCursor(3)`.
  - `isCoordinateWorking(selected)` reads `pingDishes[selected].isBroken`. Broken → it plays `panel.audio_coordFail` (`newdesk_panelCoord_pingFailed`), writes **`Coordinate radar communication error.`** to the coord log, does not move the vertex and does not start the cooldown.
  - Otherwise it sets `coord_cooldown = getMaxCooldown() / 2`, logs `Initiating automatic radar positioning...` and plays `newdesk_beepLong1`. When on cooldown it logs `Cooldown error` and plays `newdesk_beep4`.
  - `getMaxCooldown = Lerp(30, 5, (upg_coordCooldown/16)^2)`.
- **Selecting** the vertex (`switchToCoord1..3` → `changeCursor`, log `CURSOR MODE: [0|1|2|view]`) is **not** blocked. `isAnyCoordinateWorking` (which actually returns "any broken") has no caller.
- **Desk bulbs**: `coordTowerN_changed(broken)` is bound to each `pingDishes[i].stateChanged`. Broken → a looping 0.5 s timer toggles the visibility of that tower's two bulbs (cr1 red, cr2 green, cr3 blue). Fixed → the timer is cleared and the bulbs are shown steadily.
- **Alerts** (`ui_console.coordDishBroken(dish, damagedHealth)` bound to every `pingDishes[i].coordDishDamaged`, @14064). Only when `analogPanels.physMods` contains **1** = "Global alert" module:
  - `lib.addHint('Coordinate radar "cr{id+1}" ' + (damagedHealth ? 'has been damaged!' : 'is down!'), 1)`
  - `lib.addEmail(none, 2, '!!!Automatic Alert System!!!', <same text>)`
  - console `writeToLog('<r>' + text + '</>')`
  - `analogPanels.rootConsole.serverDown.Play()`
  - `gamemode.wakeup()`
- `cr.check` (see 2.9).

### 2.7 Radio tower logic (`radiotower_C`)

BeginPlay (@2888):
1. `skipPuzzle = !gameRules.enableLightsOut`.
2. `puzzleSize` by difficulty: Easy++ 2×2, Easy 3×3, Normal 3×3, Hard 4×4, Hard++ 5×5.
3. `blinking()`, `setHeight()`, `genPuzzle()`, `genFuses()`.
4. Delay 0, then if `gameRules.enableRadioTowerDecay`, timer `breakdown` once at `RandomFloatInRange(2400, 3600)` s.
5. Delay 1 s, then `setBroken(isBroken, pullLever=true)`.

Decay and damage:
- `breakdown` (@4495) re-arms (2400–3600 s, same rule check). Then `p = Lerp(0, 0.7, clamp(day/14, 0, 1))`; `RandomBool(p)` → `scramble()`. There is no first-hit grace for the radio tower.
- `reachedByExplosion(location)` within 1000 cm of `audio_beep` (top panel) → `scramble()`, even when already broken.

`scramble()`:

```
if fuses contains 1: fuses[first 1] = 2; updFuses(); radioTowerBroken(self, true); return
puzzleData[*] = true
if !skipPuzzle: scr = shuffle(0..X*Y-1) resized to X*Y/2; switchNeighbors(each)
setBroken(true, false); updPuzzle(); radioTowerBroken(self, false)
```

`switchNeighbors(index)`: the grid index is `x*Y + y`. It toggles the plus shape (self + 4 orthogonal) with **torus wrap** (`(x+dx+X)%X`, `(y+dy+Y)%Y`), plays `audio_click`, then `updPuzzle()`. On 2×2 the −1 and +1 neighbours on each axis are the same cell and get toggled twice, so a press flips only the pressed cell. This follows from the wrap math.

`updPuzzle()` sets lamp templates:
- Tower fine → `eff_glow_green` for all.
- Broken → `eff_glow_blue` when that cell is on, `eff_glow_red` when off. Lamps are the `towerpanelParts_light` ISM.

`setBroken(b, pullLever)`: `isBroken = b`, `stateChanged(b)`, `setblinktimer()`. If `pullLever && b`, `resetLever()` (lever timeline reverse from end).

Repair at the top panel (open `door_L`/`door_R` swingers by hand, action 4):
- Fuse slot: Live → "The fuse is locked in". Broken → you receive a `fuse_0`, the slot becomes 0, and `audio_fuseInsert` plays.
- Holding `prop_fuse_C` on an Empty slot: `fuses[i] = 1`, `audio_fusePullout`, `updFuses()`. On difficulty 0/1, `completeMinigame()` (all cells on → `tryToFix()`). The held fuse is destroyed. Occupied → "Fuse slot is occupied".
- If broken:
  - Switch → `switchNeighbors(i, true)`.
  - **Reset lever** (`button_reset`) → `TL_reset` plays (lever slides 9 cm). Its `reset` event calls `scramble()` + `audio_scramble` + `audio_click`.
    - Quirk: with a live fuse fitted, the "reset" burns that fuse instead of re-scrambling.
  - **Confirm lever** (`button_confirm`) → `TL_lever` forward. On finish, `tryToFix()`:
    - Any cell off → `audio_fail`, `eff_spark`, `audio_spark`, `resetLever()`.
    - Else `setBroken(false, true)`, `audio_success`, `updPuzzle()`.
- If not broken: hint "The tower is fine".

Lights and beeps:
- `blinking`: every **0.5 s** (fine) or **0.2 s** (broken), it toggles the 4 red `ParticleSystem*` glows and the `RectLight`.
- `blink` / `setblinktimer`: every **1.0 s** (fine) or **0.333 s** (broken), `i = (i+1) % 3` and `audio_beep` plays.

Save: only `bytes[0].vectors = fuses`. **`isBroken` is not saved**, so a reload brings the tower back fixed (with its burnt fuses).

Paranormal "poof":
- `mainGamemode.ticker_radiotowerPoof` runs every 3600 s, looping. With 0.5 % chance it spawns `radiotowerPoof_C` (`d = 60`, `d2 = 1200`).
- After 60 s, the poof checks every 1 s. Once `radiotower.WasRecentlyRendered(0.2)` is false, it disables tower collision, calls `setHidden(true)` (top, RectLight, found, segments, glows), and turns off ladder and segment collision.
- Every 1200 s, once `rend` was not rendered in the last 0.2 s, it restores everything and destroys itself.
- The tower stays "working"; isBroken is untouched.

Easter egg: the gamemode spawns `ufo_joel_C` at `topPoint + (0, 0, 8000)` when a player is within 400 cm of `topPoint` under a date condition (@16602 / @112483). It is irrelevant to the tower logic.

### 2.8 What a broken radio tower breaks

- **Drone orders** (`drone`, @13464): when an order arrives and `radiotower.isBroken`, the drone sends one email per outage (`calledError`) and retries every 1 s until fixed, then `beginFly()`. The email has avatar `pfp`, topic `Cannot determine location`, and body:
  > `We cannot triangulate your location Dr.Kel, please check that all the systems are working properly: servers, consoles, radio tower\r\nThe drone will be sent out eventually when we determine your location.`
- **Drone shop dispatch** (@325): `sendShop(order)` waits in a 1 s loop while the tower is broken.
- **Drone return/flight** (@14554): it also loops while broken.
- **`droneConsole`**: the status line reads `Status: OFFLINE` while broken, else `Online`/`Active`. Its blink lamp is `eff_glow_red` when broken (`chagedTower`, already in `docs/computers.md`).
- **Alerts** (`ui_console.radioTowerBroken`, @11634), only with the Global alert module (physMod 1): hint, email `!!!Automatic Alert System!!!` and log `<r>Radio tower {has been damaged!|is down!}</>`, `rootConsole.serverDown`, `wakeup()`.
- Nothing else reads it. Signals, emails and the store UI are unaffected; only the delivery waits.

### 2.9 Console commands (exact, `umg/ui_console`)

Commands match case-insensitively (`NotEqual_StriStri`).

`cr.check` (@27219) loops over `gamemode.analogPanels.pingDishes` in order and writes one line each:

```
Coordinate radar <c>"cr{id+1}"</> health: <y>{isBroken ? "OFFLINE" : countFuses()}</>
```

`countFuses` = number of slots == 1 (live). Initial output on a new game:

```
Coordinate radar <c>"cr1"</> health: <y>4</>
Coordinate radar <c>"cr2"</> health: <y>4</>
Coordinate radar <c>"cr3"</> health: <y>4</>
```

`tw.check` (@5477) writes one entry, `Format('Radio tower status: {stat}\r\nRadio tower health: {hp}')`:
- `stat` = `<r>Disconnected</>` if broken, else `<g>Online</>`.
- `hp` = `radiotower.countFuses()` with no colour tag.
- Initial: `Radio tower status: <g>Online</>` / `Radio tower health: 3`.

`tr.check` (@4725), for reference: `Transformer <c>"{generator.svtarget.name}"</> is <g>"Active"</> | Power: <y>{generator.cycle}</>`. It always says "Active".

### 2.10 Differences from our current code and docs

- `votv/Code/Signals/SatTerminal.cs:283-289`:
  - `tw.check` hard-codes health `<y>4</>`; the real value is uncoloured and starts at **3**.
  - `cr.check` keys "OFFLINE" off desk `coordPower`; the real source is `coordRadarDish.isBroken`, with health = live fuses (4).
  - `tr.check` prints a fake falling power; the real one prints `generator.cycle`.
- `VotvDroneConsole.cs:15` has the shortcut "radio tower isn't simulated". `VotvDrone` never blocks on the tower.
- `docs/signals.md` §Coordinate radar towers corrections:
  - (a) the BP `breakdown` timer is dead; `generatorFuckuper` drives decay.
  - (b) `graceHeal > 0` absorbs the whole hit; it is not only decremented.
  - (c) a fuse insert auto-repairs only on **Easy++ and Easy** (difficulty 0/1), not Normal.
  - (d) a broken tower does **not** block pings or vertex selection, only `bringCoordN`.
- `docs/votv-missing-inventory.md` rows 300/337/458/1078-1079 match "not implemented".
- No code exists for `coordRadarDish`, `radiotower`, `prop_fuse` or `generatorFuckuper`. `VotvMap` only hides the `rend` cube. Ladders already work (`VotvMap` ~1025 tags `ladder_old_C` as `ladder`, so the tower ladders are climbable if their child actors are built).

### 2.11 s&box implementation plan (host-authoritative)

1. **State in `SignalReceiver`** (the engine-free host sim, already snapshotted by `VotvReceiver`):
   - `byte[][] CoordFuses` (3×8, init `1,1,1,1,0,0,0,0`), `bool[] CoordBroken`, `bool[][] CoordLights`, `int[] CoordGrace`.
   - `byte[] TowerFuses` (6, init `1,1,1,0,0,0`), `bool TowerBroken`, `bool[] TowerCells`, `(int X, int Y) TowerSize`.
   - Decay timers: `coordTimer` (3000–3600 s, `coordFirst`, `coordTarget`, 10 % re-pick) and `towerTimer` (2400–3600 s).
   - `Scramble(i)` / `TowerScramble()` exactly as in 2.4 / 2.7. Use `Day` from the existing clock for `p`.
   - Gate on the `enableCoordRadarDecay` / `enableRadioTowerDecay` / `enableLightsOut` rules and difficulty. Defaults are on (story) **inferred**; read them from the existing game-rules source if there is one, else constants.
   - Add the snapshot fields to `VotvReceiver`'s JSON.
2. **Commands** through the existing `VotvReceiver.WorldCommand` path (like `"transformer i"`):
   - `crswitch t i`, `crlever t`, `crfuse t slot` (insert if the holder has a `prop_fuse` via `VotvInventory.Remove`; pull if Broken → give `fuse_0` via `VotvPropCatalog`), `cropen t`.
   - `twswitch i`, `twconfirm`, `twreset`, `twfuse slot`.
   - Validate distance with the existing `Near()` check.
3. **World components** (new `Components/VotvCoordTower.cs`, `Components/VotvRadioTower.cs`, `IPressable` like `VotvTransformer`):
   - Built in `VotvMap.BuildMachines` from `coordRadarDish_C` / `radiotower_C` components (add both to `ActorRules.MachineClasses`).
   - Press targets are the generated box positions from 2.2 (fuse grid offsets, puzzle row `dist = 10.2898`, radio 5×5 at 10 cm pitch `(cell − (size−1)/2)·5·2`).
   - Visuals: green/red PointLights + glow, panel material blink 0.25 s, radio blink 0.5/0.2 s and beep 1.0/0.333 s.
   - Sounds from 2.2 via `VotvAudio`.
   - The panel open/close montage can be a lid toggle (shortcut: skip the skeletal montage, show the panel always open, upgrade when skeletal anims are mounted).
4. **Effects:**
   - In the `("Coordinates", …)` handler, add a `bring v` command that fails with `Coordinate radar communication error.` when `CoordBroken[v]`, plus the cooldown `Lerp(30,5,(upg/16)^2)/2`.
   - Desk bulbs: blink 0.5 s in `VotvScreens`/`VotvDeskControls` for the matching colour.
   - `VotvDrone`: hold dispatch while `TowerBroken`, and send the email once per outage.
   - `VotvDroneConsole`: `Status: OFFLINE`.
   - Global-alert module (module id 1 in `HasModule`): hint, email and log lines from 2.6/2.8.
5. **Console:** fix `SatTerminal` `cr.check` / `tw.check` strings per 2.9.
6. **Save:** coord `isBroken` + fuses; radio fuses only (it reloads fixed, matching VotV).
7. **Skip:** the dead `coordRadarDish.breakdown`, `insertFuseIn`, the radiotower poof (optional paranormal event; a `VotvEventDirector` entry if wanted), `generateGizmos` (greebles are static meshes already drawn from the umap? **inferred**; check that `greebles_*` ISM instances are cooked).

## 3. Weather (rain, fog, wind, lightning, snow), VotV 0.9.0n

Sources are pak bytecode and defaults, dumped with `tools/kismet-dump` from a scratch folder and disassembled with `disasm.py`. Offsets such as `@15319` are byte offsets in `ExecuteUbergraph_<class>`. Anything that is not read straight from bytecode or defaults is marked **inferred**.

Coordinates are Unreal cm. s&box inches = (x, −y, z) / 2.54.

`Ease(A,B,α,5,e)` is UE `EEasingFunc::EaseIn`, which gives `A + (B−A)·α^e`. `RandomBoolWithWeight(p)` is true with probability `p`.

### 3.0 What actually exists in 0.9.0n

| State | Exists? | Driver |
|---|---|---|
| Rain (light to heavy, "storm" is just high `rainStrength`) | yes | `daynightCycle_C` (`/Game/objects/misc/daynightCycle`) |
| Fog events (thick fog) | yes | `weatherFogController_C` spawned by daynightCycle |
| Super fog (+UFO) | yes, rare | `superFog_C` (`/Game/objects/superFog`) |
| Wind (always on, gusty) | yes | `directionalWind_C` (`/Game/objects/misc/directionalWind`) |
| Lightning strikes | yes, but **only via the church** | `outsideChurch_C` → `lightningHeightAnalyzer_C` → `lightningStrike_C` |
| daynightCycle's own sky flash + 2D thunder (`ligh`/`timerLightning`) | **dead code** | `timerLightning` is never started: its only `K2_SetTimerDelegate` is inside itself, and grepnames finds no other caller in the pak |
| Snow | yes, but only in **Winter** (or Christmas) | `mainGamemode.Update Season` → `intComs_triggerSnow(season==2)` |
| Seasons cycling with time | **no**: `getSeasonFromTime` is literally `season = 0` (Summer) | Season ≠ Summer only via game rule `enablePermanentSeason`/`permanentSeason`, or `isChristmas` → Winter |
| Puddles/wetness material params | **no** | `params_weather` has only `windStrength`, `season`, `windLocation`, `windDirection` |
| Hail, blizzard, separate "storm" state | no | — |

Halloween mode (`gameInstance.gamemode == 5`) turns off both the rain roll and the fog roll (`@22419`, `@20074`).

### 3.1 Placed actors (untitled_1)

| Actor | UE cm | s&box in | Notes |
|---|---|---|---|
| `daynightCycle_C daynightCycle_2` | (−200, 0, −125) | (−78.7, 0, −49.2) | `skysphere` → `newsky_C newwsky_2` at (0,0,0). Instance overrides: `light_sun.Intensity` 1.2514, fog `FogDensity` 0 (overwritten every tick), `eff_rain` param `rain`=5 |
| `directionalWind_C directionalWind_2` | (−14, −918, 5659) | (−5.5, 361.4, 2228.0) | child `WindDirectionalSource` Strength 25, Speed 15 |
| `newsky_C newwsky_2` | (0,0,0) | (0,0,0) | sky mesh scale 250, `alpha` 0.125, mat `mat_bholeSky` |
| `SkyLight editorSkyLight` | (20350, −2555, 9520) | (8011.8, 1005.9, 3748.0) | bHidden, intensity 0.05, `T_ClearSky` (editor only) |
| `indoorAmbienceMaster_C indoorAmbienceMaster_2` | (−1525, 3925, 6075) | (−600.4, −1545.3, 2391.7) | outdoor beds and rain muffling, see §3.7 |
| `indoorAmbienceVolume_C` ×107 | (already read by `WorldReader.ReadAmbience`) | | box extent 50 × scale |
| `outsideChurch_C outsideChurch_2` | (65500, −59300, 7560) | (25787.4, 23346.5, 2976.4) | **the storm lightning driver** |
| `baseLightningRod_C baseLightningRod_2` | (−250, 2800, 7049) yaw −90 | (−98.4, −1102.4, 2775.2) | mesh `tower2`; hidden `radiusVisual` cylinder ×100 at z 6000 (5000 cm radius) |
| `lightningRod_C` ×20 (no bytecode) | see table below | | concrete base + metal (`inst_triplanarMetal`) mast, `tower2` ×1.5 |
| `base2_collision_rain` (StaticMeshActor) | (0, 2100, 6100) | (0, −826.8, 2401.6) | mesh `/Game/meshes/base2/baseV2Geometry_rainCollision`. This is a rain-only collision shell over the base. **Inferred**: it is used by the rain particle collision |
| `AmbientSound lakeLoop2` / `lakeLoop_3` (tag `snd_lake`) | (41000,−42200,6300) / (36100,−35500,6300) | (16141.7,16614.2,2480.3) / (14212.6,13976.4,2480.3) | `lakeLoop` vol 0.4; switched off in winter |

`lightningRod_C` positions (UE cm → s&box in):

| name | UE | s&box |
|---|---|---|
| lightningRod_5 | 35600,−45900,6325 | 14015.7,18070.9,2490.2 |
| lightningRod2_8 | 32890,−38860,6224 | 12948.8,15299.2,2450.5 |
| lightningRod3_11 | 34400,−30800,6300 | 13543.3,12126.0,2480.3 |
| lightningRod4_17 | 50200,−41450,6850 | 19763.8,16318.9,2696.9 |
| lightningRod5_20 | 22350,−3750,9025 | 8799.2,1476.4,3553.1 |
| lightningRod6_23 | −32450,−6875,13525 | −12775.6,2706.7,5324.8 |
| lightningRod7_26 | −60000,−5950,17075 | −23622.0,2342.5,6722.4 |
| lightningRod8_29 | −49875,−29425,13075 | −19635.8,11584.6,5147.6 |
| lightningRod9_32 | −32275,−42375,11525 | −12706.7,16683.1,4537.4 |
| lightningRod10_35 | −60400,−33725,15250 | −23779.5,13277.6,6003.9 |
| lightningRod11_38 | −55900,19300,13075 | −22007.9,−7598.4,5147.6 |
| lightningRod12_41 | −24850,30750,6325 | −9783.5,−12106.3,2490.2 |
| lightningRod13_44 | 5675,49025,16675 | 2234.3,−19301.2,6565.0 |
| lightningRod14_47 | 39125,26875,16975 | 15403.5,−10580.7,6683.1 |
| lightningRod15_50 | 54250,20150,17025 | 21358.3,−7933.1,6702.8 |
| lightningRod16_53 | 20450,−48700,13350 | 8051.2,19173.2,5255.9 |
| lightningRod17_56 | −33275,−53775,15625 | −13100.4,21171.3,6151.6 |
| lightningRod18_59 | −51000,41800,8300 | −20078.7,−16456.7,3267.7 |
| lightningRod19_62 | 1825,24150,9825 | 718.5,−9507.9,3868.1 |
| lightningRod20_65 | −62700,−62275,15675 | −24685.0,24517.7,6171.3 |

These rods only attract strikes passively: they are tall and metal, and the analyzer below picks the highest metal point.

### 3.2 daynightCycle weather state (defaults from `Default__daynightCycle_C`)

| Var | Default | Meaning |
|---|---|---|
| `rainProbability` | 0.1 | chance per rain roll |
| `fogProbability` | 0.15 | chance per fog roll |
| `rainSpeed` | 120 | seconds for `rain` to go 0→1 or 1→0 |
| `enable_rain` / `enable_fog` / `enable_superfog` | true | |
| `rain` | 0..1 | current wetness/intensity envelope |
| `isRaining` | bool | target (rain ramps toward 1 or 0) |
| `rainStrength` | rolled | 0.5..3 |
| `rainLightningChance` | rolled | read by the church |
| `rainDeactivateChance` | rolled | stop chance per check |
| `rainWindSpeed` | rolled | pushed to wind |
| `thickFog` | 0..~2 | written by fog controllers |
| `isSnow` | bool | swaps particle/sound |
| `seasonalExponent` | Summer 1, Autumn 2, Winter 3, Spring 2 (`updSeason @22761`) | |
| `maxTime` | 4500 | real seconds per in-game day at timescale 1 |
| `diff_mult` | difficulty 0..4 → 0.75, 0.9, 1.0, 1.1, 1.25 | |

#### Rolls and timers (bytecode)

- **Start** (`intComs_gamemodeBeginPlay` → `@18383`):
  - Reads the game rules `permanentRain` and `permanentFog`.
  - Starts a looping 2 s timer `rainClean`.
  - If `enable_superfog`, starts timer `superFogEvent` at `rand(1800,3600)` s.
  - Fog: `permanentFog` → `spawnFog()`, else `fogEvent()`.
  - Rain: `permanentRain` → `setRainProperties(true, s=Ease(0.5,3,r,2), s/2·Ease(0.05,0.5,r,2)/4, 0, Ease(1,10,r,3))`, then `rain = 0.999`, then timer `permaRain_timer` at `rand(600,1800)`. Otherwise → `timerRain()`.
- **`timerRain` (`@22409`)**:
  - If `enable_rain` and gamemode ≠ 5, it calls `rainS()`.
  - It re-arms itself at **`rand(300,600)` s**.
- **`rainS` (`@19828`)**:
  - If `RandomBool(rainProbability=0.1)` and `rain <= 0`, it calls **`causeRain(true)`**.
  - It then enters the stop loop: `Delay(rand(60,120))` → `RandomBool(rainDeactivateChance)`. If true, `setRainProperties(false, 1, 0.1, 0.25, 0)`, which only clears `isRaining`. Otherwise it loops.
- **`causeRain(isRaining)`** rolls fresh parameters:
  - `rainStrength = Ease(0.5, 3.0, r, 2)`, i.e. `0.5+2.5r²`.
  - `rainLightningChance = rainStrength/2 · Ease(0.05,0.5,r',2)`, range 0.0125..0.75.
  - `rainDeactivateChance = rand(0.2,0.3)`.
  - `rainWindSpeed = Ease(1,10,r'',3)`, i.e. `1+9r³`.
- **`permaRain_timer`** (`@23748`): over 1 s it lerps `rainStrength` toward a new `Ease(0.5,3,r,2)` and `rainWindSpeed` toward `Ease(1,10,r,3)`. It holds for `rand(60,90)` s, then sets `rainLightningChance = lerp/2·Ease(0.05,0.5,r,2)/2` and re-arms at `rand(600,1800)`.
- **`fogEvent` (`@20064`)**:
  - If `enable_fog` and gamemode ≠ 5, `RandomBool(0.15)` → `spawnFog()`.
  - It re-arms at **`rand(900,1200)` s**.
- **`spawnFog` (`@22365`)**: only if no `fogEventObject` exists. It spawns `weatherFogController_C` with:
  - `duration` = `permanentFog ? 10 : rand(300,1200)`
  - `fogPhase` = `rand(200,1000)`
  - `permanent` = `permanentFog`
  - `strength` = `permanentFog ? 2 : rand(1,2)`
- **`superFogEvent` (`@20574`)**: always re-arms at `rand(1800,3600)`. `RandomBool(0.05)` → spawns `superFog_C`.
- **New day** (`@5820`): `directionalWind.windSpeed_background = Ease(2,10,0,…)` = **2.0**. The alpha is a literal 0, so in practice the value is always 2.

Expected cadence (**inferred** from the numbers above):
- One rain roll every 450 s on average at 10%, so about 1 rain per 4500 s (one in-game day).
- A rain lasts about 90 s / 0.25 ≈ 6 min, plus 120 s of fade in and 120 s of fade out.
- A fog event comes about once per 1050 s / 0.15 ≈ 2 h real time.

#### Per-tick weather math (`ReceiveTick @14170`)

```
fogHeightFalloff  = lerp(0.2, 0.05, thickFog)                          // ExponentialHeightFog.SetFogHeightFalloff
cloudsTimer      += dt·(1 + rain·((rainStrength−0.5)/1.5 + wind.intensity/1.5)); sky dynmat 'cloudstime'
rain_root.worldLocation = camera location                              // particles follow camera
rain  = clamp(rain + dt/rainSpeed · (isRaining ? +1 : −1), 0, 1)       // 120 s ramps
eff_rain 'rain'          = rain^8 · rainStrength
sky dynmat 'rain'        = rain^0.5
sky dynmat 'rain_cloudsDark' = rainStrength + 0.5
setRainParameters():  rainSnd.Volume = rain^3 · rainStrength;  rainSnd.Pitch = lerp(1.15, 0.85, mapRangeClamped(rainStrength,0.5,2,0,1))
                      eff_rain 'size' = rainStrength · (5, 100, 0)
finalFogDensity = max( lerp(0.03, rainStrength/10+0.05, rain) · lerp(1, 15, thickFog),
                       lerp(0,    rainStrength/10+0.20, rain^3) )      // SetFogDensity
sunColor = sun_color(|phase_sin|^seasonalExponent).rgb  →  lerp(c, c·0.05, max(rain, thickFog))  · c.A
           (apocalypse: lerp((0.5,0.35,0.35),(0.02,0.016,0.016), rain))
setWindParameters(): wind.windStrength_rain = (rainStrength+0.5)·rain; wind.windSpeed_rain = rainWindSpeed
                     rain_root yaw = wind actor forward; rain_tilt pitch = atan(windSpeed_total·windStrength_total·intensity/50)/2 (deg)
eff_rain.SetActive(rain > 0)
```

**Sky light (`setSkyIntensity`)**, with `sh = sun_height^seasonalExponent` and `A = amb_color(sh).A`:
- `intensity = lerp( lerp(A·lerp(0.5,1,sh²), A·lerp(1,2.5,sh), thickFog) / (FogDensity·5+1), LC_int_amb, LC_int_amb_a ) · (enableSunlight ? 1 : 3) / 1.5`
- Fog therefore dims the sky light by `1/(5·density+1)`. At full rain (density ≈ 0.35..0.5) that is ×0.36–0.29.

**Fog colour (`setSkyColor @24328`)**:
1. Start from `avg(fog_color_A, fog_color_B)` sampled at `sun_height^1.25`.
2. Lerp to its grey (luma) by `rain`.
3. Lerp to fully desaturated by `thickFog`.
4. Fog inscattering = HSV(H, S^0.5/1.5, max(V·(sun_height+0.1), 0.01)).
5. Sky-light colour = HSV(H, S^0.5/3, max(V/2, 0.05)).

Halloween forces fog (0.0334, 0.1, 0.0334), skylight red 0.5 and intensity 0.5, and a blue moon.

**ExponentialHeightFog defaults**:
- FogDensity 0.03, SecondFog density 0.0005 with falloff 0.001.
- Volumetric fog on: scattering 0.25, extinction ×1.5, distance 25000.
- Settings `volumFog` toggles volumetric fog.

**Density → visibility, s&box mapping (inferred)**: UE4 scales `FogDensity` by 1/1000 per cm. 50% transmittance at ground level is then reached at `d ≈ 1000/density` cm:

| Condition | density | 50% distance (UE m) | s&box in |
|---|---|---|---|
| clear | 0.03 | 333 m | 13 100 |
| full rain, s=0.5 | 0.25 | 40 m | 1 575 |
| full rain, s=3 | 0.50 | 20 m | 787 |
| thick fog, thickFog=1 | 0.45 | 22 m | 875 |
| thick fog, thickFog=2 | 0.87 | 11.5 m | 453 |

**Summer curves** (`/Game/materials/curves/sky_summer/`, as time:value):

| Curve | R | G | B | A |
|---|---|---|---|---|
| `skyCurve_sun_summer` (sun) | 0:1, 1:1 | 0:0.597, 0.5:0.665, 1:0.941 | 0:0.2, 1:0.85 | 0:0, 1:1 |
| `skyCurve_amb_summer` (amb) | 0:0.0824, 0.4:0.259, 1:1 | 0:0.0824, 0.5:0.291, 1:1 | 0:0.112, 0.5:0.247, 1:1 | 0:1, 1:3 |
| `skyCurve_bottom_summer` (fog A) | 0:0.012, 0.1:0.281, 0.3:0.583, 0.7:0.387, 1:0.126 | 0:0.012, 0.3:0.431, 0.5:0.502, 1:0.474 | 0:0.02, 0.4:0.276, 0.7:0.75, 1:0.839 | 1 |
| `skyCurve_top_summer` (fog B) | 0:0.0035, 0.2:0.126, 1:0.258 | 0:0.0035, 0.4:0.233, 1:0.416 | 0:0.005, 0.3:0.185, 1:0.772 | 1 |

Autumn and red curves exist in the pak, but daynightCycle never switches curves; only `seasonalExponent` changes.

Clock and sun (for the weather lerps):
- `phase = ((day + 900) % maxTime) / maxTime`.
- `phase_sin = sin(phase·360°)`; **phase_sin > 0 is night**. Shooting stars and `ambience_night` key off it.
- `sun_height = (1 − dot(Arrow2.fwd, Arrow1.fwd))/2`.

#### Rain side effects

- **`rainClean`, every 2 s**: if `isRaining` and `RandomBool(rain)` → `rainCleanup` (`@20829`). This step is skipped in **Winter** (season 2). It:
  1. Gathers `grime_C` within **10 000 cm** of the camera (`SphereOverlapActors`), shuffles them and keeps `round(lerp(0,N,rand))`.
  2. For each one with `!resistRain` whose upward line trace (from `loc+fwd·25` up 2500, static objects) hits nothing: `grime.clean(none, 2.0, true)`.
  3. For each of `gamemode.allBurningObjects` within 10 000 cm: if `RandomBool(rain/0.75)` and there is no static roof within 2500 above → `int_objects.extinguishFire()`.
- **Signals** (`analogDScreenTest`, `DL_rain`, `@63215`–`@66426`): every tick during a download, the frequency and polarity filter offsets each drift by `dt·rand(−1,1)·r³·lerp(0.01, 10, rain)`. `DL_rain = 0` if physical module **6 `physmodule_stormfilter`** is installed.

### 3.3 Fog controllers

**`weatherFogController_C`** (defaults duration 10, fogPhase 100, strength 1):
- BeginPlay sets `time = rand(−1000,1000)`.
- Each tick: `time += dt/fogPhase` and `alpha += dt/duration`.
- `thickFog = lerp(0, (Perlin1D(time)+1)/2·strength, permanent ? alpha : sin(alpha·180°))`.
- When `alpha > 1`: a permanent controller stays in `permafog` mode with `thickFog = (Perlin+1)/2·strength`; otherwise `thickFog = 0` and the actor is destroyed.

**`superFog_C`** (duration 300, thickness 1.75):
- `thickFog = lerp(0, 1.75, sin(alpha·180°)^3)` for 300 s.
- Sets `lib.setEvent(true)`.
- Spawns `HoelUfo_C` 500 above the navmesh, projected from a random map-edge point (±75000 on X or Y).
- Destroys the UFO at the end.

Both controllers write `thickFog` directly, so the last writer wins.

### 3.4 Wind (`directionalWind_C`)

Defaults: `windSpeed_rain` 5, `windSpeed_background` 5, `windSpeed_total` 5, `tickable` true. Child `WindDirectionalSource` (Strength 25, Speed 15). `Audio` = `/Game/audio/ambience/highwind_loop` (SoundWave, looping, **class `cl_rain`**), attenuation `att_sfar_noAo`. `eff_wind` = `/Game/particles/eff_wind`. Sphere radius 10000 (Pawn overlap).

- **`changeWindOrigin`** (gusts):
  - Timer `rand(1,60)` s, re-armed each time.
  - `windTarget.relLoc = RandomPointInBox(±150) · Ease(0,1,r, exp = lerp(4,2,rain))`. More rain means bigger gusts.
- **Tick**:
  - `windOffset` spring-interps to `windTarget` (`VectorSpringInterp`, stiffness 0.25, critical damping 0.1, mass 500).
  - `intensity = max(|windOffset|−5, 0)/50`.
  - `windStrength_background = intensity`.
  - `windSpeed_total = windSpeed_rain + windSpeed_background`.
  - `windStrength_total = windStrength_rain + windStrength_background`.
  - Actor yaw = look-at(windOffset).
- **Audio**: volume `clamp(windStrength_total/10·intensity/1.25, 0, 2)`; pitch `lerp(1, 1.25, windSpeed_total·intensity/25)`.
- **`eff_wind`**:
  - `speed = (windSpeed_total·intensity·1000+1000, 0, 0)`
  - `lifetime = 20/(windSpeed_total·intensity)·2`
  - `rate = (windSpeed_total·intensity)^1.25/25·windStrength_total`
- **`params_weather`**:
  - `windDirection` = actor forward.
  - `windStrength` = `windTexStr = windStrength_total/2 + 0.5`.
  - `windLocation += fwd·windSpeed_total·dt·(intensity+0.05)·100`.
- **`updateDirWind`**: every 1 s, `WindDirectionalSource.Speed = Strength = windSpeed_total·intensity·windStrength_total/2`.
- **`timer_spawnLeaves`**: every 20 s, with chance `1 − 1/(windTexStr·intensity/100·(windSpeed_rain·windStrength_rain+1)+1)` it calls `autumnLeafSpawner.spawnLeaves()`. VotV also leaves a debug `PrintString` in this path.
- **`doWind`** pushes Characters downwind with force `dir·Speed·100·mass/(mass/(Strength/10+1)+1)·lerp(0.75,1.25,groundDist/2000)·intensity`. A trace 2500 upwind counts as shelter. It **has no caller in this BP**, so it is not active (**inferred**).
- **`setParameters(intensity, angle, speed, strength)`**: target and offset = `rotate((intensity·50,0,0), angle)`. Used by `tool_wind` (defaults: intensity 1, speed 5, strength 5).

### 3.5 Lightning

#### Natural strikes = `outsideChurch_C` (BeginPlay → `init_lightningStorm(20.0)`)

- **`truckLightning`**, a looping timer every **20 s** (`@2316`):
  - Fires `fireLightningAtPlayer()` when `rain ≥ 0.9 AND (RandomBool(rainLightningChance) OR angry OR superstorm)`.
- **`fireLightningAtPlayer`**:
  - Gate: `(angry ? initAngryDelay : RandomBool(0.15)) OR superstorm`.
  - If angry and the player has a static roof within 1000 above, there is only a 20% chance to proceed.
  - Spot: `player + (0,0,5000) + rotZ(rand 0..360)·(Ease(0, 100000, r, exp = angry?8:1), 0, 0)`. Not angry means uniform 0..1 km; angry means r⁸.
  - Trace down 15000 → spawn **`lightningHeightAnalyzer_C`** at the hit.
- Natural strike chance per 20 s ≈ `rainLightningChance·0.15` (**inferred**), about 0.2–11%.
- The church's own story strikes (angry or harvested herbs, 8+ harvests → angry) are out of weather scope.
- Cheat `superstorm` re-inits the timer at **0.2 s**.

#### `lightningHeightAnalyzer_C`

Defaults: checkAmount 50, search 5000, TickInterval 0.15, lifespan 30 s.

- Each tick runs a sphere trace (radius `rand(100,500)`) from +15000 to −15000 at a random XY offset within ±5000. Object types 0,1,2,4; foliage is ignored.
- Score per hit = `Z · multHeight(physmat, class) · Ease(1,0.5,r,3)`.
- `chance += multHeight/checkAmountRemaining/1.5`.
- `multHeight`:
  - Character or ATV class → **10**.
  - physmat map: `metal`, `metal_barrel`, `metal_grate`, `metal_hollow`, `metal_sheet`, `metal_small` → **5**; `wood`, `wood_crate`, `wood_log`, `sand` → **1.5**.
  - Anything else → 0 (grass, dirt and concrete never attract).
  - An `int_objects.lightningInfluence(influence, multiplier)` result multiplies it.
- After 50 traces (about 7.5 s): the highest score location +5 z. `RandomBool(chance)` → spawn `lightningStrike_C` there.
- **Base rod redirect**: if `analogPanels.lightningRod.active` (base `baseLightningRod_2`, active when **physical module 20 `physmodule_lightning`** sits in the analog panel; our `VotvModuleSlot` labels it "Lightning prediction") and the analyzer is within **5000 cm XY** of the rod, the strike goes to `rod + (0,0,600)` instead.
- A sound plays per hit: `spark_shortArc_Cue` at volume 1, pitch 0.75, `att_far_noAO`.

#### `lightningStrike_C`

Defaults: debris 6, explosionTag `lightning`, radius 2500, lifespan 10 s.

- `eff_lightning` = `/Game/particles/eff_lightningSTrike` with Z scale 2. Shown for `rand(0.3,0.4)` s, re-triggered in a loop until the actor dies.
- **Light**: `PointLight` at +50000 z, no inverse-square falloff, attenuation 150000, source radius 1000, length 100000, no shadows. Visible, with a 1 s timeline (curve 1→0): `intensity = lerp(1, 10, a³)`. Hidden at the end.
- **Thunder** after `lib.getAudioDistanceDelay` = `distance_cm/100/343` s (speed of sound):
  - `audio_far` = `/Game/audio/ambience/thunder_Cue`: vol ×3, pitch ×1.5, non-spatial. Cue: Modulator pitch 0.5–1.5, vol 1–5, random `thunder1/2/3`, class `cl_ambient`.
  - `audio_background` = `/Game/audio/effects/lightningPost_Cue`: vol ×3, non-spatial. Pitch 0.9–1, `lightningPost-01..03`, `cl_effects`.
  - `audio_close` = `/Game/audio/effects/lightningHit_Cue`: vol ×2, priority 10, NaturalSound attenuation with inner extent 2500 and falloff 200000, non-spatialized. Plays `lightningHit-01..03`.
  - All three sit at z −50000 relative.
- **Flash overlay**: `ui_flashbang_C` with `time` 10, `exp_opacity` 20, `opacity = (1 − clamp(dist/100000,0,1))³`. Skipped with debug `debugLight_noFlash`.
- **0.05 s later, explosion**: `explosion_C` with force 250, radius 1500, debrisType 1, debris 6 (church: 10), debrisForce 2000, **fireStrength 2, fireFuel 15**, shake `shake_explosion_C`, innerShake 500, tag `lightning`.
- **Environment damage** (unless `debugLight_noEnvDamage`): sphere trace radius 10 from +100 to −1000; the actor snaps to the hit.
  - physmat **sand** → spawns a fulgurite: `quartzCrystal` (1%: `radCrystal`), as a prop or food per `Prop To Object`.
  - Hit `dish_C` → `calibration = rand(0, 0.1)` and `dish.server.breakServer()`.
  - Hit `generatorBuilding_C` → `transformer.break()`.
  - Hit `windturbine_C` → a random `gamemode.generators[]`.break().
  - Hit `eelecPole_C` without `transformer` → `pole.lightningSTrike()`.
  - Every actor in the 2500 sphere (object types 1,2,3) → `int_objects.reachedByLightning(self)`.

Other spawners of `lightningStrike_C`: `tool_lightning` (LMB spawns a strike at the hit, RMB spawns an analyzer) and `prop_lightningRod` (handheld: LMB strikes where the camera looks, up to 10 km). Bosses and NPCs also spawn it, which is out of scope.

### 3.6 Snow and seasons (`mainGamemode.Update Season`)

- `currentSeason = gameRules.enablePermanentSeason ? gameRules.permanentSeason : getSeasonFromTime(weeklySeason)`.
- `getSeasonFromTime` returns **0** (it is a stub). `isChristmas` forces 2. `isWinter = season==2 || isChristmas`.
- Enum `enum_seasons`: 0 Summer, 1 Autumn, 2 Winter, 3 Spring. `params_weather.season`: Summer 0, Autumn 1, Winter 2, Spring 3.

Winter effects:
- Every `int_coms` actor gets `intComs_triggerSnow(season==2)`. daynightCycle sets `isSnow` → `eff_rain` template = `/Game/particles/eff_snow`, `rainSnd` sound = none. Rain logic is unchanged, so "rain" falls as silent snow.
- `params_mat.snowness` = 1.
- Landscape spline meshes are hidden.
- Landscape params from `seasonsParams` (`tex_grass`, `grassPatches_*`, `coordinatesScale`).
- Pines swap to `pine2_snow`, plus the `snowToFloliage` map.
- `waterVolume_C.freeze(true)`, `riverFlow.water_river` inactive, `snd_lake` AmbientSounds inactive.
- `isSnowyFootsteps`.
- `indoorAmbientMaster.ambience_morning` → `/Game/audio/ambience/winterWind_loop`, and `ambience_night` → `/Game/audio/ambience/ambience_winterNight`.
- The outdoor reverb becomes `noreverb` (otherwise `Mountains2`).
- `rainCleanup` is off in Winter.

### 3.7 Indoor/outdoor audio (`indoorAmbienceMaster_C`, `indoorAmbienceVolume_C`)

**Master** (tick every 0.25 s): the camera or listener point is "inside" if it lies in any `indoorAmbienceVolume` box (`IsPointInBoxWithTransform`, extent 50 × actor scale). The highest-priority volume is chosen by sorting on `volume_priority`.

- **Going inside**:
  - `PushSoundMixModifier(smix_rain)`.
  - The volume's `activate(true)` calls `ActivateReverbEffect(reverb, room, priority, reverb_volume, fadeTime)`, plays its loop `Audio` (`@sound`, `@audio_pitch`) and fades `lerp(0, audio_volume, a)` over a 1 s timeline.
  - The master's outdoor beds fade out (`indoorVol`, 1 s timeline, `volume` 1).
- **Going outside**: pop `smix_rain`, deactivate the volume, fade the outdoor beds in.
- **Outdoor beds**:
  - `ambience_morning` (`/Game/audio/ambience/ambience_outsideMorning`) volume = `indoorVol·max(−phase_sin, 0)` (day).
  - `ambience_night` (`ambience_outsideNight`) volume = `indoorVol·max(phase_sin, 0)` (night).
  - In winter these are swapped for the winter sounds (§3.6).
- **`smix_rain`** (`/Game/audio/misc/smix_rain`) muffles the rain indoors:
  - EQ on: Gain0 1.5, FrequencyCenter1 500 / Gain1 0.5, **Gain2 0, Gain3 0** (the highs are removed).
  - Fade in and fade out 0.5 s.
  - Class effect on `cl_rain` with volume 1 and LPF 20000.
  - The volume is not reduced. Only the EQ makes it sound muffled. UE's default band centres 600/1200/5000 Hz are **inferred**.
- **Sounds in `cl_rain`**: `/Game/audio/misc/rain` (SoundWave, looping, volume 0.5, 16 kHz mono) and `/Game/audio/ambience/highwind_loop`. So wind is muffled indoors as well. Thunder is `cl_ambient` and strikes are `cl_effects`, so neither is muffled.
- `rainSnd` lives on daynightCycle with no attenuation: a 2D bed.
- **`trigger_box_rain_C`** (bool `rain`) pushes or pops `smix_rain` and sets `daynightCycle.rainMuted`, which nothing reads. None are placed in untitled_1.

### 3.8 Admin and debug overrides in VotV

| Source | Command | Effect |
|---|---|---|
| `ui_cheatMenu` | `rain` | `daynightCycle.causeRain(!isRaining)` (toggle, new random params) |
| | `instarain` | `rain = isRaining ? 1 : 0` (skip the 120 s ramp) |
| | `superfog` | spawn `superFog_C` |
| | `superstorm` | toggle `outsideChurch.superstorm`; `init_lightningStorm(superstorm ? 0.2 : 20)` |
| | `spawnBFof` | `gamemode.spawnBlackFog()` |
| | `redsky`, `eye`, `badsun` | sky events |
| | `debugligh_noLight/noParticle/noFlash/noExp/noDmg` | toggle the `debugLight_*` flags read by `lightningStrike_C` |
| `tool_rain` (toolgun) | params `is_active`, `wind_strength`, `lightning_chance`, `rain_stop_chance`, `wind_speed`, `instant` | `setRainProperties(active, wind_strength→rainStrength, lightningChance, rainStopChance, wind_speed)`. Defaults: speed 2, strength 1, lightning 0.1, stop 0.25. If `instant`, `rain = active` |
| `tool_wind` | `wind_intensity`, `wind_angle`, `wind_speed`, `wind_strength` | `directionalWind.setParameters(...)` (defaults 1, 0, 5, 5) |
| `tool_lightning` | LMB / RMB | strike / analyzer at the hit point |
| Game rules (`struct_gameRules`) | `permanentRain`, `permanentFog`, `daySpeedMult`, `enablePermanentSeason`, `permanentSeason` | |
| Settings | `accurateRain` (→ `eff_rain_detailed`), `volumFog`, `enableSunlight`, `enableMoonShadow`, `sunUpdateRate` | |

Related sky events, rolled hourly from daynightCycle (not weather):
- `spawnBlackFog` 0.05%/h.
- `spawnRedSky` 1% at 12:00, or forced if a red sky already exists.
- Sky `eye` 0.5% at 12:00.
- `event_fleshRain_C` 0.01%/h.
- `jellyfishPath.spawn` 0.7% at 18:00.
- `event_fossilBoarWar_C` 2.5%/day from day 39.

### 3.9 Our code today: where weather plugs in

| File:line | What is there | Weather hook |
|---|---|---|
| `votv/Code/Resources/VotvMap.cs:525-571` `BuildEnvironment` | Environment GO: Sun `DirectionalLight`, `SkyBox2D`, transparent `AmbientLight`, `Networked(env)` (539), `VotvDayNight` (540), exposure, ambient probes | Add `VotvWeather` next to `VotvDayNight` (540), plus one fog component (`GradientFog` or `VolumetricFogVolume`) as a child. No new GO tree. |
| `votv/Code/Components/VotvDayNight.cs:26-31` | host-synced `TimeOfDay`, `DayNumber`, rules | weather keeps its own synced state (same `[Sync(FromHost\|Query)]` pattern) |
| `VotvDayNight.cs:123-160` `Apply()` | sun color 139/145, probe tints 156-158, sky tint 159 | multiply the sun by `lerp(1, 0.05, max(rain,thickFog))` (139/145). Outdoor probe tint (156) ÷ `(5·density+1)`. Sky tint (159) toward grey by `rain`. Read through `VotvWeather.Find(Scene)`. |
| `VotvDayNight.cs:22` | `DayLengthSeconds = 1440` | VotV is `maxTime 4500 · diff_mult` (out of weather scope; flag only) |
| `VotvDayNight.cs:176-193` `Relay` + `[Rpc.Host]` request pattern | | copy for `RequestSetRain/Fog/Storm/Season` |
| `votv/Code/Components/VotvAmbienceZone.cs:32-33,54-80` | `Current`/`Indoors` from the same indoorAmbienceVolume boxes VotV uses; ticked by `VotvLightCuller.cs:105` every 0.25 s (VotV also uses 0.25 s) | The `Indoors` flip drives rain/wind muffling (smix_rain) and the outdoor-bed fade. This is the exact VotV rule, so no ray tests are needed. |
| `votv/Code/Components/VotvAudio.cs:209-217,246-248` | forest bed volume 0.35 driven by an up-ray `outside` test; `forest_night` is defined (line 90) but never used | Replace the ray with `!VotvAmbienceZone.Indoors` for the beds (VotV rule). Crossfade `forest`/`forest_night` by `phase_sin`, 1 s fade. Winter swap to `winterWind_loop`/`ambience_winterNight`. Keep the up-ray only for "rain hits the camera" (particles). |
| `votv/Code/Player/VotvAdminMenu.cs:51-89` `Build` | DAY/NIGHT + SURVIVAL columns, `Act()` host gate | add a WEATHER column: Rain toggle, Instant rain, Fog, Super fog, Storm (superstorm), Season. Add `votv_rain`/`votv_fog`/`votv_storm` ConCmds next to `votv_effect` (42) |
| `votv/Code/Components/VotvModuleSlot.cs:31-43` | module 6 "Storm filter", 20 "Lightning prediction" | 6 cancels the rain drift on download filters; 20 activates the base rod redirect |
| `votv/Code/Signals/SatTerminal.cs:18,20` | dish `Calibration`, `Broken` | lightning dish hit: `Calibration = rand(0,0.1)` + break server |
| `votv/Code/Components/VotvServerRack.cs` / `VotvReceiver` `DownServers` | | `dish.server.breakServer()` |
| `votv/Code/Components/VotvTransformer.cs` | generator reset | `generatorBuilding.transformer.break()` / windturbine → random generator break |
| `votv/Code/Player/VotvEffects.cs:162` `Ignite` | | explosion `fireStrength 2, fireFuel 15`; rain extinguishes burning when not roofed |
| `votv/Code/Components/VotvDecal.cs` (grime) | | `rainCleanup` grime wash (2 s tick, 10 000 cm, open sky only) |
| `VotvScreens.cs` | no weather UI exists in VotV (no laptop or console weather readout) | nothing needed |

### 3.10 s&box implementation plan (minimal, host-authoritative)

1. **`VotvWeather` component** (`votv/Code/Components/VotvWeather.cs`, added at `VotvMap.cs:540`):
   - Synced from host: `IsRaining`, `Rain`, `RainStrength`, `RainLightningChance`, `RainDeactivateChance`, `RainWindSpeed`, `ThickFog`, `Season`, `IsSnow`, `Superstorm`.
   - The host runs the timers in §3.2 with VotV's exact numbers: 300–600 s rain roll at 0.1, 60–120 s stop checks, 900–1200 s fog roll at 0.15, 1800–3600 s superfog at 0.05, 2 s rainClean.
   - It integrates `Rain` (±dt/120) and the fog controller envelopes (sin envelope, Perlin1D on `time` with `fogPhase`).
   - Clients only read the values and apply visuals and audio locally, so nothing per-frame goes over the network beyond the Sync properties (they can also integrate `Rain` locally from `IsRaining` to avoid 60 Hz sync).
2. **Visuals** (each client, in `VotvDayNight.Apply` or a `VotvWeather.Apply` called from it):
   - Sun `×lerp(1,0.05,max(rain,thickFog))`.
   - Ambient probe tint `÷(5·density+1)`.
   - `finalFogDensity` (§3.2) → fog component. Convert with the inferred table, roughly `GradientFog.EndDistance ≈ 2·1000/density cm / 2.54`.
   - Fog colour from the summer curves (§3.2), using HSV desaturation by rain and thickFog.
3. **Rain particles**:
   - The Cascade `eff_rain`/`eff_snow` cannot be loaded, so use one camera-following s&box `ParticleEffect` (or a cylinder of scrolling streak quads).
   - Rate ∝ `rain^8·rainStrength`, streak size `rainStrength·(5,100)`, tilt `atan(windSpeed_total·windStrength_total·intensity/50)/2` toward the wind yaw.
   - Hide while the camera has a roof, using the existing up-ray in `VotvAudio.cs:246-248`.
   - Snow: same emitter, slower white flakes, no sound.
4. **Audio**:
   - Rain loop `/Game/audio/misc/rain` (volume `0.5·rain³·rainStrength`, pitch `lerp(1.15,0.85,…)`) and wind loop `/Game/audio/ambience/highwind_loop` (formulas in §3.4), both as 2D `VotvAudio.Loop` handles positioned at the eye like `forest`.
   - Indoors (`VotvAmbienceZone.Indoors`): apply a low-pass ramp of 0.5 s to the rain and wind handles. Use a dedicated mixer with a low-pass processor if the s&box Mixer API is available (verify the processor class name), else ~×0.35 volume as a `shortcut:`.
   - Thunder (`thunder_Cue` waves `thunder1..3`, pitch 0.5–1.5 × 1.5, vol 1–5 × 3) after `dist/34300` s. Close crack `lightningHit-01..03` and rumble `lightningPost-01..03`.
5. **Wind**: port `directionalWind` as plain math in `VotvWeather` (gust timer 1–60 s, spring to a ±150 target, intensity). Drive the wind loop, the rain tilt and (optionally later) foliage sway. Skip `doWind` (inactive in VotV).
6. **Lightning** (host):
   - Every 20 s run the church gate (§3.5).
   - Pick a spot 0–1 km from a random player.
   - Run 50 downward sphere traces over ±5000 cm (about 197 in) spread across 7.5 s. Score with `Z·mult` (metal 5, wood/sand 1.5, players/ATV 10, else 0) and accumulate chance.
   - Strike the max, or `baseLightningRod_2 + 600` if module 20 is installed and within 5000 cm XY.
   - **Strike** = broadcast RPC with the position. Every client does the flash (brief bright light/ambient boost, `lerp(1,10,a³)` over 1 s), thunder with the distance delay, and a screen flash `(1−d/100000)³`.
   - The host does the explosion (force 250, radius 1500 cm, ignite 2/15), the sand→quartz spawn, and dish/transformer/turbine/pole effects through the existing components (§3.9).
7. **Rain side effects** (host, 2 s): wash grime decals and extinguish burning props that are open to the sky within 10 000 cm of each player. Apply the signal-filter drift in the download loop unless module 6 is installed.
8. **Seasons**: default Summer. Winter only via an admin toggle (or the December `isChristmas`, **inferred** date check). It switches snow, the ambience bed swap and lake loops off. Foliage and landscape swaps are deferred.
9. **Admin** (`VotvAdminMenu.cs:67-89`): WEATHER column plus ConCmds mirroring `ui_cheatMenu` (`rain`, `instarain`, `superfog`, `superstorm`) and `tool_rain`'s parameters, all through `[Rpc.Host]` requests (the `VotvDayNight.cs:176-193` pattern).
10. **Skip, with a reason**:
    - daynightCycle `ligh` skylight flash: dead in VotV.
    - `trigger_box_rain`/`rainMuted`: unused and not placed.
    - Volumetric fog and `accurateRain` settings.
    - Autumn leaves (Autumn is never reached by default).
