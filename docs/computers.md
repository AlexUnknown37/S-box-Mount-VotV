# VotV computers and consoles

This spec was recovered from the installed UE 4.27 cook in `VotV-WindowsNoEditor.pak` (v11). It covers the base computers and consoles, their interaction model, how their screens are rendered, every terminal command, and the game state each one reads or writes. It is written for a reimplementation in s&box with world-space Razor panels.

Evidence conventions are the same as `docs/cave-generator.md`:

- Kismet offsets are in-memory bytecode offsets, in decimal, in the named function (`ExecuteUbergraph_X` unless stated otherwise).
- Coordinates are Unreal centimetres, in world space unless marked `rel`. Rotations are UE `(pitch, yaw, roll)` in degrees.
- **(inferred)** marks anything not read directly from bytecode or cooked properties.
- `@x` means a member variable of the blueprint being discussed. `gm` means `mainGamemode_C`, `ap` means `gm.analogPanels` (the desk actor `analogDScreenTest_C`), and `player` means `mainPlayer_C`.

Signal-system internals (download, processing, playback, coordinate triangulation and radar entity scans) are only summarised here, at the point where a console reads or writes them.

## 1. Packages read

| Package | Role |
|---|---|
| `/Game/objects/panel_SATconsole` | Text terminal console. One is in the base and one is in each dish hut (25 total). |
| `/Game/objects/panel_radar` | Radar console (screen, alarm lever, 4 module slots). |
| `/Game/test/analogDScreenTest` | **Main control desk** ("newnewdesk"): processing, coordinates, download and playback screens, plus every desk button. Exposed as `gm.analogPanels`. |
| `/Game/test/ui_consolesAtlas` | One 2000×2000 UMG widget that holds **every** desk, radar and console screen. It is rendered once and sampled by all screen meshes. |
| `/Game/umg/ui_console` | Terminal widget: command parser and log. |
| `/Game/umg/windows/ui_radar`, `ui_coordinates`, `ui_atlasDishesStatus` | Sub-widgets placed inside the atlas. |
| `/Game/umg/components/uicomp_dishStatusSlot`, `ui_coordArrow` | Dish status slot, and the coordinate arrow marker. |
| `/Game/main/datatables/list_consoleText` | RichText style table for the terminal (colour tags). |
| `/Game/objects/event_consoleWrite` | Scripted "possessed terminal" event that types into the console. |
| `/Game/objects/droneConsole` | Drone delivery console (door, call button, timer toggle). |
| `/Game/objects/laptop` + `/Game/umg/interfaces/ui_laptop` | The PC: a 1920×1080 world widget with tabbed apps. |
| `/Game/objects/wallunit_console` | Decorative wall unit. It is a mesh only and has no script. |
| `/Game/objects/prop_computerBackPanel{,_TL,_TR,_BL,_BR}`, `prop_computerpanels` | Removable desk back panels (pickup props). |
| `/Game/objects/tickers/ticker_widgetRender` | Throttled redraw of the atlas render target. |
| `/Game/main/mainPlayer` | `Enter Interface`, `setActiveInterface`, `makeLookAt`, Escape handling. |
| `/Game/main/datatables/list_keybinds`, `/Game/main/enums/enum_physicalModules` | Default keys and module ids. |
| `/Game/meshes/analogDScreen/ADS_1_*` | Screen meshes. Their UV rectangles give the atlas regions. |

`/Game/objects/panel_reactor` was also dumped. It is not placed in `untitled_1`, so it is out of scope.

## 2. Inventory in `/Game/maps/untitled_1`

The actor transform is the root component's world transform. Positions come from `WorldReader.WorldTransform`, and yaw is taken from the matrix.

### 2.1 Base (main building, floor z ≈ 6230–6260)

| Actor | Class | Position | Yaw | What it is |
|---|---|---|---|---|
| `analogDScreenTest_2` | `analogDScreenTest_C` | 155, 1800, 6258 | 90 | Main control desk: 4 analog screens (processing, coordinates, download, playback), ~30 physical buttons, 2 drive slots, 12 physical-module slots and 4 removable back panels. |
| `laptop_3` | `laptop_C` | 320, 1800, 6352.5 | 90 | The PC on the desk (monitor `newpc_pc_monitor`, keyboard, mouse, speaker, floppy and ZIP drives). |
| `panel_radar_2` | `panel_radar_C` | −25, 1405, 6258 | 0 | Radar console. |
| `panel_SATconsole_2` | `panel_SATconsole_C` | 115, 2755, 6230 | 0 | **Root** terminal (`root = true`, `isLlamable = false`) in the server room. |
| `wallunit_console_2` | `wallunit_console_C` | 180, 2415, 6255 | 180 | Wall mesh `meshes/wallunits/wallpcunit_console`, no logic. |
| `wallunit_tapes_2` | `wallunit_tapes_C` | 60, 2415, 6255 | 180 | Tape wall unit. The desk reads it as `ap.tapeObject` (tape compression). Not detailed here. |
| `droneConsole_2` | `droneConsole_C` | −2400, 325, 6380 | −90 (scale 0.75) | Drone console. `drone = drone_2`. |
| `serverBox*` ×30 | `serverBox_C` | x −874…181, y 2692–3017, z 6233.6 | 0/180 | Server racks that the terminal commands address. Out of scope except for the fields that are read. |
| `securityTv*` ×3 | `securityTv_C` | (−1080,1045,6885) (−1033,265,6410) (−1645,1600,6495) | | Camera monitors. These are not consoles (out of scope). |
| `atm_2` | `atm_C` | −2300, 1800, 6125 | 90 | ATM kiosk (out of scope). |

The desk's child actors are `driveSlot_comp` at (102.7, 1935.1, 6368.6) and `driveSlot_play` at (217.5, 1935.3, 6366.5), both `driveSlot_C`. Two more `driveSlot_C` actors are at (130, 1186.6, 6357.8).

### 2.2 Dish huts

Each `dish_C` has a `console` ChildActorComponent that spawns a `panel_SATconsole_C`. The cooked level stores these as `server_GEN_VARIABLE_panel_SATconsole_C_CAT_*` or `console_GEN_VARIABLE…`. In the dishes that use `setAsDish`, the console's `controlObject` and `control_asDish` point back to the dish **(inferred: called by `dish_C`)**. The pairs below were matched by nearest XY. `index` is `dish_C.index`, the cooked default when it is absent.

| dish.index | Dish | Console actor | Console position |
|---|---|---|---|
| 0 | dish6 | server_…_1842 | −10030, −20000, 12214 |
| 1 | dish5 | server_…_1846 | 0, −19970, 9980 |
| 2 | dish4 | server_…_1850 | 9970, −20000, 7643 |
| 3 | dish2 | server_…_1832 | 20030, −10000, 8574 |
| 4 | dish_2 (`dish_Child_C`) | console_…_2546 | 20000, 30, 10308 |
| 5 | dish3 | server_…_1854 | 20000, 9970, 13305 |
| 6 | dish7 | server_…_1838 | 10030, 20000, 12213 |
| 7 | dish8 | server_…_1834 | 30, 20000, 8595 |
| 8 | dish9 | server_…_1830 | −9970, 20000, 8654 |
| 9 | dish10 | server_…_1840 | −20000, 10030, 8270 |
| 10 | dish11 | server_…_1844 | −20030, 0, 9280 |
| 11 | dish12 | server_…_1848 | −20030, −10000, 12502 |
| 12 | dish13 | server_…_1852 | −30000, −29970, 12272 |
| 13 | dish14 | server_…_1856 | 30000, −29970, 7632 |
| 14 | dish15 | server_…_1860 | 30000, 30030, 18094 |
| 15 | dish16 | server_…_1864 | −30000, 30030, 8039 |
| 16 | dish17 | server_…_1868 | −50030, −50000, 13407 |
| 17 | dish23 | server_…_1862 | 0, −49970, 11362 |
| 18 | dish18 | server_…_1872 | 50000, −49970, 7437 |
| 19 | dish22 | server_…_1866 | 50000, 30, 14916 |
| 20 | dish19 | server_…_1828 | 50030, 50000, 19538 |
| 21 | dish24_FIX_ME | server_…_1858 | 30, 49950, 14216 |
| 22 | dish20 | server_…_1836 | −50000, 50030, 9324 |
| 23 | dish21_FIX_ME | server_…_1870 | −50030, 0, 16690 |

`dish_C.nameDish` is a Text, and it is empty in the level data. The terminal uses it as the dish and server name. **Verified (2026-11-30, `probe named untitled_1 <dish>`):** every dish actor also has a cooked `key` string, and `index` 0..23 maps to `dish_bravo` … `dish_yankee` in NATO order (dish6 = Bravo, dish5 = Charlie, … dish24_FIX_ME = Whiskey, dish20 = Xray, dish21_FIX_ME = Yankee). There is no Alpha dish: Alpha is the root base. The mount uses these names (`SignalReceiver.DishKeys` / `DishActors`).

Related field actors that are not consoles: the 3 coordinate radars `coordRadarDish_C` (`cr1..cr3` = `ap.pingDishes`) at (54000,−32655,9537), (−62450,−36980,15898) and (10390,44595,16843); the 3 `transformerMGPanel_C` transformer mini-game panels; and the 3 remote `atm_C`.

## 3. Screen rendering: one atlas render target

### 3.1 Atlas

`analogDScreenTest.widgetRender` is a `WidgetComponent` with these properties:

- `WidgetClass = ui_consolesAtlas_C`, `DrawSize = 2000×2000`
- `bManuallyRedraw = true`, `TickWhenOffscreen = true`
- material `materials/basic/Widget3DPassThrough_noFIlt`
- scale 0.1, absolute location and rotation, no collision

The component itself is not looked at. Its material instance `@mat` is assigned to **material slot 1 ("UI", `mat_tvScreen`)** of every screen mesh (ubergraph 320–581, loop at 734–1235):

```text
BeginPlay (desk):
    mat = widgetRender.GetMaterialInstance()
    screen_play/download/coords/comp.SetMaterial(1, mat)
    radar.radarScreenMesh.SetMaterial(1, mat)
    consoles = GetAllActorsOfClass(panel_SATconsole_C)
    for c in consoles:
        c.widget = widget.umg_console          # ALL terminals share ONE ui_console instance
        c.radarScreenMesh.SetMaterial(1, mat)
        c.begin()
    gm.console.panel = self                    # 1389; gm.console is the shared ui_console (inferred: assigned elsewhere)
```

Each screen mesh samples a fixed rectangle of the atlas. The rectangles below are taken from the `ui_consolesAtlas` "cover" canvases (`canvas_cover_*`, the black covers shown per screen) and are confirmed by the UV bounding box of slot 1 in each `ADS_1_*` mesh (×2000 px):

| Screen | Mesh (scale) | Atlas pieces (x, y, w, h) px | Mesh slot-1 UV bbox |
|---|---|---|---|
| Terminal (all 25 SAT consoles) | `ADS_1_console` (0.75) | (0, 375, 1000, 625) | [0,388]–[1000,1000] |
| Radar | `ADS_1_radar` | (1000, 500, 500, 500) radar; (500, 1000, 500, 350) radar logs | [501,500]–[1500,1334] |
| Download | `ADS_1_download` (0.7) | (0, 0, 1000, 375); (1500, 1004, 500, 250) filter readouts | [1,18]–[1998,1250] |
| Playback | `ADS_1_playback` (0.7) | (1000, 0, 1000, 375); (1500, 375, 500, 625); (1000, 1750, 500, 245) SARV | [1000,0]–[1999,1992] |
| Coordinates | `ADS_1_coords` (0.7) | (0, 1000, 500, 375); (0, 1375, 1000, 620) | [6,1000]–[1000,1999] |
| Processing ("comp") | `ADS_1_comp` (0.7) | (1000, 1000, 500, 750); (1500, 1400, 500, 570) | [1010,1000]–[1999,1967] |

The other mesh material slots are separate dynamic materials, not the atlas: `mat_frequency` and `mat_polarity` dials, spectrogram and graph RTs, `bulbs`, `inst_analogDS_screen_*`, and the radar `compass` scan lines. These are signal-system visuals (`createDynmats`, `assignDynmats`).

Atlas content layout. Quadrants are anchors of `CanvasPanel_133` (2000×2000), with background `Image_6 = Texture2D panelsTestAtlas` (640×640):

- **Top-left: download.** `text_detStat` "Detector status:", `text_det`, `canv_nosign` "NO SIGNAL", and label/value pairs "Object:", "F-Polarity:", "F-Frequency:", "Polarity direction:", "Signal quality:", "Signal frequency:", "Downloaded:", "Efficiency:", "Energy consumption:". The bottom part (y ≥ 387.5) holds `umg_console` (`ui_console_C`, 1000×612).
- **Top-right: playback.** Signal list (`txt_signalpage`, `txt_sigsBorder_*`), volume `txt_vol`, `text_playSignalText` ("Begin text"). `umg_radar` (`ui_radar_C`) sits at (1000,500) 500×500.
- **Bottom-left: coordinates.** `ui_coordinates`, `scbox_coordLog2` + `RichTextBlock_coordLog` (">coordinates log"), `txt1_azim_x`, `txt1_alti_y`, `txt1_cooldown`, hidden radar logs `rtxt_log_1..4`, and the `ui_atlasDishesStatus` strip at (50,1812) 900×188.
- **Bottom-right: processing.** "Progress:", "Efficiency:", "Consumption:", "File size:", "Target level:", "Process:", "DATA:", `text_compConsole` ">pc console log", filter readouts `txt_filterPO/FR_offset/speed` ("-999.99"), and `txt_sarv` "SARV: [-10.00]:[-10.00]".
- 14 collapsed `ui_deathscreen_C` overlays cover the screen rectangles. **(inferred:** these are shown by `beginVirus`/`stopVirus` for the virus event.)

### 3.2 Redraw throttle

`ticker_widgetRender` is spawned at desk BeginPlay (17509) with `widget = widgetRender` and `panels = desk`. Its timer runs every `1 / framerate` seconds, and `framerate` comes from `settings.panelFps` (`intComs_settingsApplied` → `changeFramerate`, 58417):

```text
timer:  if panels.canRenderWidget: widget.RequestRenderUpdate()
desk.checkDist (1.0 s timer, 15208):
    render = Distance(desk, playerCamera) < 2500           # 16599-16679
    canRenderWidget = render OR withinConsoles > 0          # 16403-16475
```

`withinConsoles` is incremented and decremented by each SAT console's 1000-unit proximity sphere (§5). The desk actor ticks at `TickInterval 0.041667` (24 Hz).

### 3.3 Power gating

`gm.powerControl` broadcasts `powerChanged(active_calc, active_downl, active_coords, active_play, active_light)` to the desk (bound at 17822) and to `ui_console`. The desk handler (32710–33982) does the following:

- `active_play`: stopSound, `light_play`, `computerHum_play`.
- `active_comp = active_calc`: `light_comp`, and **`active_console = active_comp`**. The terminals are powered by the "computer" breaker.
- `active_coords`: `light_coord`, `computerHum_coords`.
- `active_download`: resets the download state, `light_down`, `computerHum_downl`.

`setMats` replaces the extra mesh slots with `inst_ADS_empty_black` while a screen is unpowered. It also sets slot 1 of **every SAT console screen** to `mat_ADS_empty` when `active_comp` is false. A remote dish-hut terminal therefore goes dark when the base computer breaker is off.

Each SAT console's `screenLight` (RectLight, 135×76, intensity 500, radius 500) is hidden when `settings.consoleLights` is false (`intComs_settingsApplied`, 15–53).

### 3.4 Laptop screen

`laptop.screen` is a separate `WidgetComponent` with these properties:

- `ui_laptop_C`, `DrawSize 1920×1080`
- `BlendMode Opaque`, `SharedLayerName "layerPC"`
- material `inst_laptopScreen`
- rel loc (0, 25, 34.27), yaw 90, scale 0.031, so the screen is about 59.5 × 33.5 cm

It is shown only while the PC is powered (`@screen.SetVisibility(@powered)`, 604). With `debug enable_pc_ui`, the widget is instead added to the viewport (§9).

## 4. Player interaction model (`mainPlayer`)

### 4.1 Look-at and use

The player traces, and the hit actor's `lookAt(hit)` returns a hover text. `getActionOptions` returns `options_enum`. Pressing use (keybind `use` = **E**) calls `actionOptionIndex(player, hit, action, lookAtComponent)`. Action byte 4 is the generic "use" for every console here. The laptop also uses 8 (power), and the drone console uses 10 and 11 (door).

| Actor | lookAt text (component) | Action → effect |
|---|---|---|
| panel_SATconsole | "Use console" (keyboard `Box`, extent 55×20×5, tag `button_keyboard`) | 4 → enter terminal (§5.2) |
| panel_radar | lever / panel box tags `b/Stop alarm`; module slots | 4 on `panel` → enter radar. 4 on `lever` → stop alarm. 4 on a slot → eject module. |
| desk | `buttons_texts[i]` for `buttons[i]` (§7.2); "Physical module slot: {name}"; back panel "Bolted"/"Take off" | 4 → press button / eject module / take panel |
| laptop | "Turn on" (`boxBlock`); "Floppy disc slot\r\nEject: {ej}"; "ZIP drive slot\r\nEject: {ej}" | 8 → power toggle; 4 on a drive → eject; 4 on `boxScreen` → enter PC |
| droneConsole | status/door/timer texts (§8) | 4 → call drone / toggle timer; 10/11 → door |

### 4.2 Entering an interface (camera snap)

`mainPlayer.Enter Interface(activeInterface: UserWidget, lookAtLocation, camLocation, tag: Name)` (function at 5948):

```text
@lookAtLocation = lookAtLocation
@camLocation   = IsValid(activeInterface) ? camLocation : (0,0,defaultEyeHeight=70)
if IsValid(@activeInterface): @activeInterface->int_coms (notify old interface)   # 239-314
@isLookAt = true
ok = setActiveInterface(activeInterface, '', zoom=true, ...)                   # 363 (arg mapping inferred)
if ok: simClick(); CharacterMovement.SetMovementMode(MOVE_None)               # 416-430
else:  (exit) if sittingOn: lag.SetRelativeLocation(0,0,70); SetMovementMode(MOVE_Falling)  # 471-614
if pause menu visible: resume()
```

`setActiveInterface` (6270) does the following:

```text
stopMovement(); @isLookAt = zoom
old interface widget.bIsFocusable = false; hide old 3D interface
@activeInterface = new; input_use = input_fire = input_rotate = false
if new valid:
    widget.bIsFocusable = true
    if zoom: SetInputMode_GameAndUIEx(PC, widget, MouseLockMode=2, hideCursorDuringCapture=false)
    else:    SetInputMode_UIOnlyEx(PC, widget, 2)
    PC.bShowMouseCursor = true
    if showInterface: widget.SetVisibility(Visible)          # inferred flag name
    if zoom: Camera.FOV = settings.M_panelFOV
    simulate_useReleased(); interactedWithWidget(); return true
else:
    SetInputMode_GameOnly; bShowMouseCursor = false
    if zoom: Camera.FOV = settings.M_defaultFOV
    broadcast exitInterface; return false
```

On every player tick while `IsValid(activeInterface) && isLookAt`, `makeLookAt(@lookAtLocation, @camLocation)` runs (ubergraph 71407):

```text
lag.worldLocation = VInterpTo(lag.loc, camLocation, dt, 15)
if sittingOn: rotate cameraRoot/Camera/lag toward (lookAt - cam) with RInterpTo speed 10;
              if |Camera - camLocation| > 250: unsit()
else:         ControlRotation = RInterpTo(ControlRotation, FindLookAtRotation(Camera, lookAt), dt, 10)
if |Camera.loc - camLocation| > 250: Enter Interface(null,0,0,'Exit player')    # auto-exit
```

Mouse input on world-space widgets goes through the player's `WidgetInteraction` component (`InteractionSource = Mouse`, `TraceChannel = Camera`). The OS cursor is visible and its ray hits the world widget.

### 4.3 Exit

- **Escape** (`InpActEvt_Escape` → ubergraph 20558). If an interface is active, the pause menu is resumed when open, then `Enter Interface(None, 0, 0, 'Exit player')`. If the player was ragdolled, `jailtps += 2` and `debugTP()` runs. Then `lag.SetRelativeLocation(0,0,70)`.
- The camera drifting more than 250 cm from `camLocation` exits automatically (above).
- Terminal: when the text box is committed by any method other than Enter (focus lost, cleared), `player.simulateEsc()` runs and the console re-inits (`used.con()`) (ui_console 10587–10695).
- Coordinate panel: `intComs_unfocused` clears `master_spaceRenderer.move_*`, sets `controllingCoordinatePanel = false` and `PC.bEnableClickEvents = false` (desk 78564–78821).

### 4.4 Interfaces and camera targets

| Interface | Widget focused | lookAtLocation | camLocation | Player teleport | Tag |
|---|---|---|---|---|---|
| Terminal | shared `ui_console` | console `radarScreenMesh` (rel 0, −191, 168) | console `stand` (rel 0, −80, 165) | `SetActorLocation(stand)`, then after 3 frames `widget.Enter()` | `'enter console'` |
| Radar | `atlas.umg_radar` | radar `radarScreenMesh` (rel 0, −191, 168) | radar `stand` (rel 0, −80, 165) | `SetActorLocation(stand)` | `'enter radar'` |
| Coordinates | whole atlas `@widget` | `screen_coords` | desk `stand` (child of `screen_coords`, rel 0, 170, 0) | none; also `makeLookAt` immediately, `gm.bullshitWidgetClick(widget)`, `controllingCoordinatePanel = true`, `PC.bEnableClickEvents = true` | `'enter panel coordinates'` |
| PC | `ui_laptop` | `laptop.screen` | `laptop.lookAt_0` (rel 0, 77.25, 35) | none | `'enter laptop'` |

The other desk buttons are pressed in the world (look at the button and press E). They do not enter an interface.

## 5. SAT console (`panel_SATconsole_C`)

### 5.1 Components (class defaults)

| Component | Type | Rel loc | Notes |
|---|---|---|---|
| `radarBody` | SM `meshes/panel2/console` | 0 | body |
| `radarScreenMesh` | SM `meshes/analogDScreen/ADS_1_console` | (0, −191, 168), scale 0.75 | slot 1 = atlas |
| `Box` | Box 55×20×5 | (0, −15, −5) | keyboard; tag `button_keyboard` |
| `buttonsRoot` | Billboard | (0, −145, 112.3), roll 15 | tag `button` |
| `cen` | Billboard | (0, −115, 80) | tag `center` |
| `stand` | Billboard | (0, −80, 165) | camera and teleport point |
| `screenLight` | RectLight 135×76, I=500, R=500 | yaw 90 | |
| `updName` | Sphere R=1000, NoCollision at spawn, overlaps Pawn | 0 | proximity |
| `serverDown` | Audio `audio/effects/serverDown`, vol 2, `att_default_noAO`, not auto-activated | | alert |

Variables: `widget` (ui_console_C, set by the desk), `controlObject`, `control_asDish`, `root`, and `isLlamable` (default true; false on the base root console).

### 5.2 Logic (ubergraph offsets)

```text
ReceiveBeginPlay (1558): Delay 0.2 -> begin() (172) -> Delay 1.0 -> updName.SetCollisionEnabled(QueryOnly)  (133)
begin (1264->562): if root: gm.rootConsole = self
setAsDish(controlObject): control_asDish = cast dish_C(controlObject)

updName BeginOverlap(other is mainPlayer) (259-547):  ap.withinConsoles += 1; con()
updName EndOverlap(other is mainPlayer)   (1269-1486): ap.withinConsoles -= 1
con():  widget.init(valid(control_asDish) ? str(control_asDish.nameDish) : 'ROOT', hide=false, control_asDish)

actionOptionIndex(player, hit, action) (1218):
    if action != 4: return
    con(); widget.used = self                                      # 606-620
    if hit.component == Box:
        player.Enter Interface(widget, radarScreenMesh.loc, stand.loc, 'enter console')
        player.SetActorLocation(stand.loc)
        DelayFrames(3) -> widget.Enter()                           # focus text box (96)

Server Alert(server):                                               # function
    if ap.active_console and ap.physMods contains 1 ("Global alert"):
        lib.addEmail(none, 2, "Server Alert!", "AUTOMATIC SERVER ALERT SYSTEM\r\n\r\nServer \"{ser}\" is down!")
        serverDown.Activate(true)
        widget.writeToLog('>Satellite server "<c>' + server.name + '</>" requires maintenance', 0)
```

Every other `int_objects` event (grab, hold, kick, damage and so on) is a no-op. `canPickup`, `canBePutInContainer` and `noRespawn` are false, and `ignoreSave` is true.

**Shared-widget semantics.** There is exactly one `ui_console` (in the atlas), so every terminal shows the same log. `init` only changes the displayed name (`tex_consoleName`, lowercased) and `activeDish`. Walking within 1000 cm of any terminal re-targets the shared console to that terminal's dish, or to `root`.

## 6. Terminal widget (`ui_console_C`)

### 6.1 Layout

The widget is 1000×612 inside the atlas (§3.1). The anchors are:

- `txt_title` "CONSOLE: " (font_terminal 32) and `tex_consoleName` (font_terminal 32, right-justified) in the top 10%; divider `img_border_baseColor_1` at y = 10%.
- Log area: `ScrollBox_112` → `vertbox_log` (VAlign Bottom) → `richtxt_consoleLog` (RichTextBlock, style table `list_consoleText`). Default text "-1 console begin\r\n-2 console begin\r\n-3 console begin".
- Input line: bottom 5% (anchors y 0.95–1). It holds an `EditableTextBox` (z 50), a collapsed `text_command` mirror (font 32), and a 3 px top border.
- Help sidebar: the right 32.5% (anchors x 0.675–1, y 0.1–1, HitTestInvisible). This is `ScrollBox_62` with font_terminal 10 rows. The rows are listed in §6.4, column "Help text".
- Border `img_border_baseColor_0` (`inst_squareBorder_4`). `setColors(settings)` tints the borders and title with `color_panelBase` and the name with `color_panelMid`.

### 6.2 Rich text tags (`list_consoleText`, all `font_terminal` size 12)

| Tag | Colour |
|---|---|
| `default` | FFFFFF |
| `r` | FF0000 |
| `g` | 00FF00 |
| `c` | 00FFFF |
| `y` | FFFF00 |
| `gr` | linear 0.25 (sRGB 898989) |
| `lgr` | linear 0.5 (sRGB BCBCBC) |

Markup is `<r>text</>`. Unknown tags such as `<>` render literally (inferred, standard UE RichText).

### 6.3 Input, echo and log

```text
writeToLog(msg, bracketsType):            # 0 -> '<gr><<</>', 1 -> '<lgr>>></>', 2 -> ''
    consoleLine += prefix + msg + "\r\n"
    fixLog(): consoleLine = Right(consoleLine, 3000); richtxt_consoleLog.SetText(consoleLine)
    ScrollBox_112.SetScrollOffset(0)

EditableTextBox.OnTextCommitted(text, method)  (10193):
    if !e: return
    if method == OnEnter:
        command = text; if !IsEmpty(command): enterCommand(command)
        PR = true; Delay(0) -> if bIsFocusable: Enter(); PR = false; EditableTextBox.SetFocus(); e = true
    else (Default / UserMovedFocus / Cleared):
        if PR: PR = false; return
        player.simulateEsc(); used.con()
Enter()/adrwewr: e = false; RetriggerableDelay(0) -> PR=false; SetFocus(textbox); e = true

EditableTextBox.OnTextChanged(text)  (10799)  -- scroll mode only:
    if scrollmode: 'j' -> ScrollBox offset -= 50; 'k' -> += 50; then clear text, clamp offset to [0, end]

OnKeyDown (UMG override, when the widget itself has focus):
    if !bIsFocusable or processing or !active: unhandled
    Enter -> enterCommand(command); Up -> vertbox_log slot y += 50; Down -> y -= 50 (clamped to [-2700, 0])
```

`OnKeyDown_0(key)`, `typeSymbol` and `convert` form an older software-keyboard path. `convert` maps the key display names `period`→`.`, `hyphen`→`_`, `semicolon`/`comma`/`slash`/`>`/`<`→`.`. Space and BackSpace are handled there too. No caller was found in the dumped assets **(inferred unused)**.

`enterCommand(c)` (function `enterCommand`, 0–34863) runs these steps in order:

```text
writeToLog(@command, 1)                         # echo uses the member @command, not c
if processing: writeToLog('<r>The terminal is busy</>'); goto end
n = FindSubstring(c, ' ')
noArg = n <= 0
cmd = noArg ? c : Left(c, n)
arg = Right(c, Len(c) - 1 - n)                  # == c when there is no space
switch cmd (case-insensitive)  ... (table below)
end: @command = ''; EditableTextBox.SetText('')
```

### 6.4 Command reference

Commands are case-insensitive. `name` is a dish or server name (case-insensitive match). The console's own name is `@name`: the lowercased dish name, or `root`.

| Command | Args | Effect / exact output | Reads / writes | Help text |
|---|---|---|---|---|
| `sv.ping` | none | `pingServers()`: `pingingServers = lib.getServerTypes(gm.servers, 1)`, processing = true, "Ping 'ALL_SERVERS'". Then per server: "Sending packages 'NAME'…" → 0.1 s → "Server 'NAME' recieved `<g>4\4</>`" (or `<r>0\4</>` if `isBroken`) " packages" → 0.35 s → next. End: "Ping 'ALL_SERVERS' finished", processing = false. Random 0.05–0.1 s gaps. | `serverBox.isBroken`, `.name`; `@activeServer` (last pinged) | "Pings the server(s)" |
| `sv.ping` | name | "Pinging server 'name'" → `findServer`. Not found: `<r>Server not found</>`. Found: `<c>Server found</>`, "Sending package 1\4" … "4\4" (0.1 s each, then 0.25 s), "Ping finished, recieved 4\4 / 0\4 packages". | `gm.svTargets[].name` → `GetOwner()` | |
| `sv.target` | name | Clears `playerInterface.compassLocation`. Then "Pinging server 'name'" → found: "Server found", `gm.compassTarget = server`; else "Server not found". | compass | "Set compass target" |
| `sv.target` | `reset` | `gm.compassTarget = None`, `<c>Server reset</>` | | "Reset compass" |
| `sv.target` | none | `<r>Server not found</>` | | |
| `sd.cal` | [name] | `calibratteDish(arg or @name)`: "Pinging server 'x'" → `findDish` (by `nameDish`) and `findServer`. If either is missing: "Server not found". If the server is broken: `<y>Server not responding</>`. Else "Server found", then calibration (§6.5). | `dish.calibration` | "Calibrate satellite" |
| `sd.calch` | none | `getCals()`: for each `gm.dishs[i]`, every 0.1 s: `<y>Satellite precision</> [<g>{cal×100, 1 dp}%</>] "<c>{NAME}</> "` | | "Write satellite calibration" |
| `sd.calch` | any | `<r>err</>`, processing = false | | |
| `sd.calall` | — | `calAll()`: list = `getServerTypes(servers,1)`, "Calibrate 'ALL_SERVERS'", calibrates each in turn (chained on completion) | | "Calibrate all satellites" |
| `sv.hash` | none | If `@name ∈ gm.dishes_techNames`: dish = `gm.dishs[idx]`. If its hashcode is empty: `<r>No hashcodes found: try again next day</>`; else `>Hashcode {hash}`. Otherwise `<r>Cannot access to the satellite</>`. | `dish.hashcode` | — |
| `sv.hash` | any | `<r>Cannot access to the satellite</>` | | |
| `tr.check` | — | For each `gm.generators`: `Transformer <c>"{svtarget.name}"</> is <g>"Active"</> \| Power: <y>{cycle}</>` | `generator.cycle` | "Check transformers status" |
| `tw.check` | — | `Radio tower status: {<g>Online</> or <r>Disconnected</>}\r\nRadio tower health: {fuses}` | `gm.radiotower.isBroken`, `countFuses` | "Check radio tower status" |
| `cr.check` | — | For each `ap.pingDishes`: `Coordinate radar <c>"cr{id+1}"</> health: <y>{fuses or OFFLINE}</>` | `coordRadarDish.isBroken`, `countFuses`, `id` | "Checks the status of the coordinate tower" |
| `sv.check` | [name] | With an arg: `findServer(arg)`. Without one: uses `@activeServer`, the last server pinged by `sv.ping` (inferred). Found: `Server <c>"{name}"</> health: <g>[{countHealth}]</>`; else `<r>Server "{name}" not found</>`. | `serverBox.countHealth` | "Checks the status of the server" |
| `sv.upgrades` | name | `Server upgrade: <y>{upg}/3</>`, or `<r>Server not found</>` | `serverBox.upgrades` (inferred source of `{upg}`) | "Checks the upgrades on the server" |
| `sv.request` | — | `exportInfo()` if `activeDish.server` is valid, else "Server not found". Export flow in §6.5. | floppy | "Exports server info to a floppy" |
| `sv.eject` | — | `activeDish.server` valid and `floppyType ≥ 0`: `<g>Eject successful</>`, `server.ejectFloppy()`. Else `<r>Floppy slot is empty</>`, or "Server not found". | | "Ejects floppy disc from the server" |
| `scr` | — | Toggle `scrollmode`. "Scroll Mode `<g>ACTIVATED</>`\r\n>Use `<c>J</>` and `<c>K</>` to scroll the log. Type SCR again to disable." or "Scroll Mode `<r>DEACTIVATED</>`". Resets `vertbox_log` position. | | "Activate\deactivate scrolling mode" |
| `time` | — | `Current time: <c>{h:00}:{m:00}</>` from `gm.daynightCycle.timeZ` (X = h, Y = m) | | "Prints out current time" |
| `rd.filter` | `cams`/`orgs`/`bcns`/`macs` | Toggles a colour in `ap.radar_skipColors`. `cams` = (0,1,1,1) "Cameras", `orgs` = (1,1,0,1) "Organic", `bcns` = (0.5,0,1,1) "Beacons", `macs` = (0,1,0,1) "Machines". Prints `Entity group <c>"X"</> <g>visible</>` or `<r>hidden</>`. Otherwise `<r>Invalid entity group<>`. | radar | "Hides\shows radar entities by type". Sidebar: ">cams (blue) - cameras >orgs (yellow) - fauna >bcns (purple) - beacons >macs (green) - machines" |
| `snd.toggle` | source | Toggles one flag, prints `Sound for <c>"X"</> <g>Enabled</>` or `<r>Disabled</>`, then calls `ap.soundUpdated()`. `radar_sonar` → `ap.radar_soundActivePing` "Radar_Sonar"; `radar_ent` → `ap.radar_SoundActiveEnt` "Radar_Entity"; `detector` → `ap.DL_soundActiveBlip` "Detector_Blip"; `coords` → `gm.master_spaceRenderer.soundActive` "Coordinate_Move"; `computer` → `ap.comp_soundActive` "Computer_Notify"; `radar_alarm` → `ap.radar_soundActiveAlarm` "Radar_Alarm"; `buzz` → `ap.sound_buzz` "Panel_buzz". An unknown source prints nothing. | | "Activates\deactivates sounds for panels". Sources: "radar_sonar, radar_ent, radar_alarm, detector, coords, computer, buzz" |
| `clr` | — | Clears `consoleLine` and `logText`, then `writeToLog('',0)` | | "Clear screen" |
| `pos.target` | `X:Y` | Clears `compassLocation`. No arg: `<r>>Position invalid</>`. `reset`: `compassTarget = None`, `<c>Position reset</>`. Otherwise echoes the arg and splits on `:`. With fewer than 2 parts: `<r>Position invalid</>`. Else `compassLocation = (X, Y, 0) × 100` and `Position set <c>[X={x}:Y={y}]</>` (2 dp). | `gm.playerInterface.compassLocation` | "Set target  coordinates" |
| `rd.clearTrack` | — | `ap.widget.umg_radar.drawPathClear()`, "Radar path tracks cleared" | | "Clears radar tracking lines" |
| `sauce.get` | — | Once per session (DoOnce): spawn `prop_container_giftbox_C` at (224, 701, 6356), then `<c>Check the front door, you got mail!</>` | | — (hidden) |
| `tr.reset` | index | Not implemented. Falls through to `<r>err</>`. | | "Reset transformer cycle" |
| `debug` | sub | §6.6 | | — |
| anything else | | If `lib.isFunny`: the easter-egg table (§6.7). Otherwise `<r>err</>`. | | |

### 6.5 Asynchronous procedures (ui_console ubergraph)

These are latent loops. `processing` blocks other commands ("The terminal is busy"), and `setTickOff(bool)` brackets them (its body is empty in the cook).

**Calibration** (entry 9529 → 7031 → 4415):

```text
calibratteDish(x):
    processing = true; log "Pinging server 'x'"; Delay U(0.05,0.1)
    if !findDish(x) or !findServer(x): log "Server not found"; processing=false; return
    if server.isBroken: log "<y>Server not responding</>"; processing=false; return
    dish = found dish; log "<c>Server found</>"; Delay U(0.05,0.1)
    dish.calibration += dt/10;  log "<y>Precision</> [<g>{cal*100:.1f}%</>]"; setTickOff(true)
    loop every frame (Delay 0):
        dish.calibration += WorldDeltaSeconds / 60                   # 3414-3485  => 60 s from 0 to 100 %
        if dish.calibration >= 1:
            dish.calibration = 1; log "<y>Satellite precision</> [<g>100%</>]"; log "<g>Completed</>"
            if calIng: calI += 1; if valid: calibratteDish(pingingServers[calI].name); return
            processing=false; setTickOff(false); calIng=false; return
        if timer > 1: log "<y>Precision</> [<g>{cal*100:.1f}%</>]"; timer = 0
        timer += dt * U(0.9, 1.1)
```

**Server info export** (`exportInfo`, 11444 → 4855):

```text
log "Server information request sent..."; Delay 0.2
srv = activeDish.server
if srv.floppyType < 0: log "<r>Floppy slot is empty. Terminating.</>"; return
if checkFloppy(srv.floppyData)   # any entry Contains(activeDish.hashcode)
    : log "<r>Floppy already contains server information. Terminating.</>"; return
Delay 0.2; log "<c>Floppy found</>"; Delay 0.5; log "<c>Exporting...</>"
servProgress = 0; processing = true
loop: Delay U(0.85, 1.1)
    if srv.floppyType < 0: log "<r>Floppy slot is empty. Terminating.</>"; processing=false; return
    if servProgress >= 10:
        if srv.floppyReadwrites > 0:
            log "<g>Export finished.</>"; srv.floppyData.Add(activeDish.getFloppyData()); srv.floppyReadwrites -= 1
        else: log "<r>Floppy read-write error occured. Terminating.</>"
        processing = false; return
    if RandomBoolWithWeight(Lerp(0.5, 1.0, srv.upgrades / 3)):
        servProgress += 1; log "<c>Packet {p} out of 10 in progress...</>"
    else: log "<r>Unexpected server error. Retrying...</>"
```

### 6.6 `debug` sub-commands

`debug help` prints `<c>"debug X"</>` for each entry of `debugHelp`: events, del.wg, del.murderfur, scrape, moonphase, rep, help, metalog_exp, metalog_out, rules, moontype, respawn_sack, ligh_env, ligh_exp, ligh_flash, ligh_light, ligh_particle, enable_pc_ui, dmg_notif.

| Sub | Effect |
|---|---|
| `events` | For each `gm.activeEvents_senders`: `Class: "<r>{class}</>" \|\| Object: "<r>{name}</>"`. When empty: "No events are active". |
| `del.wg` | Destroys `GetActorOfClass(centipedeHead_C)`: `<g>Deleted successfully</>` or `<r>Not found</>`. |
| `del.murderfur` | Same, for `murderKerfur_C`. |
| `scrape` | Prints `<c>Scraped</> <r>{name}</>` per sender, then `<g>Completed</>`. Clears `gm.eventsActive` and `activeEvents_senders`, and sets `activeEvents = 0`, `disableEventTrack = 0`. |
| `moonphase` | `<c>{lib.getMoonPhase_float}</>` |
| `moontype` | `<c>{enum_moonPhaseType name}</>` |
| `rep` | "Ariral rep info:\r\nRaw rep: `<r>{raw}</>`\r\nNormalized rep: `<g>{(saveSlot.arirReputation+100)/2}</>`\r\nEvent tier: {tier}: `<c>{n}</>`". The tier comes from `ariralRepHandler.calcRep()` 0..4 = Mean, Inconvenient, Normal, Good, Loyal. |
| `rules` | `game rules debug\r\nBegin\r\n{JSON of gameInstance.gameRules, ',' → newline}\r\nEnd.` |
| `metalog_out` | `<c>Meta log output</>\r\nBEGIN\r\n{gm.metaPLog}END` |
| `metalog_exp` | `gm.addToMetaPLog(...)`, then `outputMetaPLogger`. Prints `<c>Meta log export successful</>\r\nFile path: {path}` or `<r>Meta log export failed</>`. |
| `respawn_sack` | Destroys `prop_dronesack_C`: `<c>Drone sack respawned</>` or `<r>No drone sack found</>`. |
| `ligh_light` / `ligh_flash` / `ligh_exp` / `ligh_env` / `ligh_particle` | Toggle `gm.debugLight_noLight`, `_noFlash`, `_noExplosion`, `_noEnvDamage` or `_noParticle`. Prints "disable light :{b}", "disable screen flash :{b}", "disable explosion :{b}", "disable environment interactions :{b}" or "disable particle :{b}". |
| `enable_pc_ui` | The first call prints a yellow 3-line warning and sets `enablePcUi`. The second sets `gm.laptop.laptop.screenUI = true` ("Viewport PC screen is `<g>ENABLED</>`… Reload the save to undo the change."). |
| `dmg_notif` | Toggles `player.debugDamage` and prints the bool. |
| unknown | No output. |

### 6.7 Easter-egg commands (only when `lib.isFunny(self)` is true)

**(inferred:** `isFunny` is a lib predicate, possibly a game rule or date check.)

| Command | Effect |
|---|---|
| `cake` | `<r>Is a lie</>` |
| `c` | `ExecuteConsoleCommand('')` |
| `argemia`, `floppa`, `sogga`, `bingus`, `vargfren` | Print the ASCII art strings in `@argus`, `@floppa`, `@sogga`, `@bingus`, `@fren` (cooked defaults). |
| `sv.cheats` | "no" |
| `impulse` | "objective: shoot them" |
| `noclip` | "nobitches" |
| `god`, `amongus`, `amogus`, `among_us` | No output |
| `summon_alien`, `alien` | `<r>err; try again</>`, and sets `alienated = true` on a random `door_C`. |
| `execute_duende51` | `<r>aliens dead</>` |
| `maxwell`, `argemwell`, `gnarpwell`, `eriewell` | `dingusLook(class, activeMsg, errMsg, okMsg)` with `prop_dingus_C`, `prop_dingus2_C`, `prop_dingus4ugly_C` or `prop_dingus5erie_C`. If one exists, the "currently active" message. Otherwise up to one attempt: a random XY in ±50000, projected to the navmesh (extent 1000,1000,50000) and traced ±200 against WorldStatic/Dynamic. On a hit on grass/gravel/sand/concrete/wood/metal/snow/tile/wood_crate/wood_log, spawn at hit + 25 z and print okMsg. Otherwise "Spawn error, try again". |
| `gooseworx.rufus` / `gooseworx.thiccfus` | Spawn `rufus_C` / `thiccfus_C` at (66000, 66000, 20000). |
| `rufus.fuckoff` | Destroy all `rufus_C`. |
| `llama.saatana` | If `llamaSoul_C` exists: "Llama soul is out there". Else, if `used.isLlamable`: spawn `prop_llama_C` (`yumpskare = true`) at console + right × 450 + (0,0,100), plus a `llamaSoul_C`. Else: "Llama spawn error, try with a different console". |
| `madness.combat` | Only when the hour is ≥ 18 or ≤ 6 and there is no `madnessCombatMaster_C`: spawn one. Otherwise "It is not the time" or "The madness is ongoing". (A `gm.redSky` validity check precedes it; the branch target is ambiguous.) |

### 6.8 Alerts pushed into the terminal

At `intComs_gamemodeBeginPlay` (7517–8737), ui_console binds:

- `serverBroken(server, damagedHealth)` to each `gm.servers`
- `radioTowerBroken(tower, damagedHealth)` to `gm.radiotower`
- `coordDishBroken(dish, damagedHealth)` to each `ap.pingDishes`

Each handler runs **only if `ap.physMods` contains module 1 ("Global alert")**. `{damageType}` is "has been damaged!" when `damagedHealth` is true, and "is down!" otherwise. Each handler does the following:

1. `lib.addHint("Radio tower {damageType}" | "Coordinate radar \"cr{id+1}\" {damageType}" | "Server \"{serv}\" {damageType}")`
2. `lib.addEmail(none, 2, "!!!Automatic Alert System!!!", same text)`
3. `writeToLog("<r>{msg}</>")`. The server variant writes through `gm.console.writeToLog`.
4. `ap.rootConsole.serverDown.Play()`, then `gm.wakeup()` (wakes a sleeping player).

### 6.9 `event_consoleWrite` (scripted event)

At BeginPlay: `c = gm.console`, `lib.setEvent(true)`, then Delay U(2,5). The event cycles through these lines, each followed by `c.enterCommand('')` and a Delay U(1,6):

`>MM NS 88 IIW 11 22 AA B`, 3 random-byte garbage lines, `>Qjjg&&s8ymYPy$?` (loops back to `>MM…`)

It then plays the sequence `>EXECUTE`, `>CONNECT STATION`, `>CONNECT SYSTEM CORE`, `>CONNECT CORE`, `>SYSTEM CORE ACCESS`, `>SYSTEM REACTOR CONNECT`, `>REACTOR DISABLE`, `>CORE DEACTIVATE`, `>TEMPERATURE FALSE`, `>REMOVE KERNEL`, and finishes with `lib.setEvent(false)` and `DestroyActor`.

The garbage loop sits at offsets 1982–3184 and jumps back to 1982. The `>EXECUTE` sequence starts at 15. The only path into 15 is the loop's last Delay target **(inferred:** the order of the two parts is uncertain).

`enterCommand('')` echoes the **current** `@command` with `>>` and then prints `<r>err</>` (or nothing when `isFunny` is on and nothing matches; inferred).

## 7. Radar console (`panel_radar_C`)

### 7.1 Components

The console shares the SAT console geometry: `radarBody` = `panel2/console`; `radarScreenMesh` = `ADS_1_radar` at rel (0, −191, 168); `stand` at (0, −80, 165); `buttonsRoot` at (0, −145, 112.3); `center` at (0, −150, 135).

- `panel`: Box 55×20×5 at (0, −15, −5), tag `b/Stop alarm`.
- `lever`: Box 15×5×8 at (30, −185, 137), tag `b/Stop alarm`.
- `slots`: Billboard at (−74, −209.5, 80).
- `meshslot1..4`: SM `deskPanels2/moduleslotNoBolts`, z 0, −20, −40, −60.
- `meshmodule1..4`: SM `physmodule/physmodule`.
- `radarBeep`: `audio/sort/buttonshort15`.

### 7.2 Logic

```text
BeginPlay (1840): moduleMeshes=[meshmodule1..4]; Delay 0.2 -> begin(ap) (96)
begin(screens): @screens = ap; radarElement = ap.widget.umg_radar; alarmTrigger = gm.getObjectFromKey('alarmTrigger')
actionOptionIndex(player, action):
    action 4 and lookAtSlot: if module == 0: hint "Slot is empty"
                             else spawn physModToActor(module) at player, player.Hold Object(it); upgrades[i]=0; updModules(); soundPlugModule(loc, false)
    action 4 on lever: if alarmTrigger.active: alarmTrigger->int_ttrigger (stop alarm)   (150-269)
    action 4 on panel: player.Enter Interface(radarElement, radarScreenMesh.loc, stand.loc, 'enter radar'); player.SetActorLocation(stand)
setUpgSlot(upgrade actor, slot component)   # module mesh overlap or used-with-held item
    allowed = module in [22,23,24,25,26]
    if !allowed: hint "This module is not compatible"; elif slot busy: hint "This slot is busy"
    else upgrades[i] = module; updModules(); upgrade.Destroy(); soundPlugModule(loc, true)   # drive_in / drive_out sounds
updModules: module meshes visible where != 0 (scale (0.333,1,1) when empty);
    ap.radar_hasColors = 22 in upgrades; radar_hasAlarm = 23; has_radarRadius = 24; has_radarDraw = 25; has_radarRadial = 26
    radarElement.setRadarRadius(has_radarRadius); radarElement.dynmat.radarPingType = has_radarRadial
```

### 7.3 `ui_radar` controls (while the interface is active)

Keybinds come from `lib.getKeybindFromName`, with defaults from `list_keybinds`:

| Bind | Default | Effect |
|---|---|---|
| `radar_up` / `radar_down` | W / S | `move_up = ±1` while held |
| `radar_left` / `radar_right` | A / D | `move_right = +1 / −1` while held |
| `radar_zoomIn` / `radar_zoomOut` | E / Q | `move_zoom = ±1`; zoom = Lerp(zoomMin = 1, zoomMax = 3, zoom) |
| `radar_target` | Enter | Without Shift: `translationToCoords(canvas_offset translation)` → `compassLocation`, writes `Position set <c>[X=…:Y=…]</>` into the terminal log, sound `button_keypad_success`. With Shift (`player.input_run`): MOAB mortar launch when `ap.radar.moabMortar` is valid. Otherwise hint "Not found". This plays the mortar audio and sets `loadingMortar`. |
| `radar_resetView` | Left Shift | Reset view (listed in the keybinds, handler not traced) |

Other functions: `drawPath`, `drawPathFadeout`, `drawPathClear` (path RT `rt_path`, module 25), `makeRadarMoabPoints`, `setZoom`, `setColor`. Entity scanning (`ap.calculate_radar`, `radar_logArray`, `radar_skipColors`) belongs to the radar subsystem.

## 8. Main desk (`analogDScreenTest_C`)

### 8.1 Physical layout

The desk mesh is `deskPanels2/newnewdesk` at rel z 43.8. The screens are rel to the actor, which sits at (155, 1800, 6258) with yaw 90:

| Screen comp | Mesh | Rel loc | Yaw | Tag | Atlas region (§3.1) |
|---|---|---|---|---|---|
| `screen_comp` | ADS_1_comp | (180.9, 67.1, 123.1) | 112.4 | `screen_processing` | processing |
| `screen_coords` | ADS_1_coords | (−180.2, 67.1, 123.1) | −112.4 | `screen_coordinates` | coordinates |
| `screen_download` | ADS_1_download | (−180.9, −84.3, 123.1) | 292.4 | `screen_download` | download |
| `screen_play` | ADS_1_playback | (180.2, −84.3, 123.1) | 67.6 | `screen_play` | playback |

Each screen has a RectLight (`light_comp`, `light_coord`, `light_down`, `light_play`) and a button root billboard:

- `buttonsRoot` → `screen_comp` (0, 133, −100) roll 6
- `buttonsRoot1` → `screen_coords` (0, 63, −85) roll 14
- `buttonsRoot2` → `screen_play` (0, 75, −95) roll 18
- `buttonsRoot3` → `screen_download` (0, 133, −100) roll 6

### 8.2 Buttons (`makeButtons` hover texts; `allButtons` collision is toggled by `disableAllButtonsExcept`)

| Component | Parent → rel loc, extent | Hover text | Press effect (ubergraph) | Sound |
|---|---|---|---|---|
| `button_play_right` | buttonsRoot2 (−26, 23, 7), 5×6×5 | Play/Stop | toggles signal playback: `stopSound()` or `playSignal()` (21703) | button_computer_click 0.5 |
| `button_play_left` | buttonsRoot2 (23, 1, 5) | Import/Export | if `active_play` and a drive is in `driveSlot_play`: a drive holding data → `gm.saveSignal(drive.data)`, clear the drive (import). Else export `gm.savedSignals[play_selectIndex]` to the drive and `gm.deleteSignal(index)` (22029–23419). | click |
| `button_play_scroll` | play_right (43, 8, 2) | Scroll signal list | hold use and scroll: binds player scroll up/down to `event_up`/`event_down`, `scroll_list = true`, ends on use release | |
| `button_play_vol` | play_right (13, 5, −1) | Playback volume | hold and scroll `play_volume` (`scroll_volume`) | |
| `button_play_saveSig` | play_right (62, 8, 2) | Save signal | `gm.laptop.addSignal(selected)` on success, or `button_keypad_deny` (23434) | click / deny |
| `button_play_vis` | play_right (61, −9, 0) | Toggle spectrogram | `visualizerMode = !visualizerMode`; `setCanvas`/`endCanvas` | click |
| `button_play_remapMin` / `button_play_remapMax` | play_right (10/17, −3, −1) | SARV: min / SARV: max | hold and scroll `remapValue` (`scroll_remapMin/Max`) | |
| `button_downl_PF_toggle` / `button_downl_FF_toggle` | buttonsRoot3 (−22/12, −12, 2) | Toggle Polarity / Toggle Frequency | `DL_activePoFilter` / `DL_activeFrFilter` toggle, `updToggles` | switch sound |
| `button_downl_PF_spdAdd_1/5/15` | PF_toggle (6/11/15, 1, 0) | +1 / +5 / +15 polarity | scroll buttons (`isScrollButton`) → `scroll_downloadScroll` | |
| `button_downl_FF_spdAdd_1/5/15` | FF_toggle (6/11/15, 1, 0) | +1 / +10 / +100 frequency | scroll buttons | |
| `button_downl_pdir_toggle` | buttonsRoot3 (24, −33, 2) | Switch polarity direction | `DL_PolarityDir = (DL_PolarityDir+1) % n`, `updPolarity`, lights | tick1 + click |
| `button_downl_saveSig1` | buttonsRoot3 (−3, −28, 4) | Save signal | finish the download: `gm.saveSignal(DL_SignalDownloadDLData, …, resMultQuality)`, `gm.laptop.addSignal`, `gm.deleteActiveSignal()`; special cases for scripted signals (`spawn_trifo`, `virusEvent`, keys `bloodSkeleton`, `baseBathroomToilet1`, `argemia_magenta`) (25780–28242) | click |
| `button_downl_delSig` | buttonsRoot3 (−16, −28, 3) | [[[Delete signal]]] | `gm.deleteActiveSignal()` (hint "no" in some state). Collision is enabled only while the `cap` lid is open. | click |
| `cap` | desk lid | Open lid | `capOpened = !capOpened`; enables `button_downl_delSig` | |
| `button_coords` | buttonsRoot1 (0, 5, 0), 35×25×5 | Use coordinates | enter the coordinates interface (§4.4) | |
| `button_comp_upload` | buttonsRoot (−17, −49, 8) | Import\Export | `comp_uploadData(driveSlot_comp.drive)`, `drive.imported()` | click |
| `button_comp_start` / `button_comp_stop` | buttonsRoot (−11/2, −15, 2) | Start / Stop | `comp_start(0)` / `comp_stop()` | click |
| `button_comp_maxLevel` | buttonsRoot (−12, −32, 6) | Change max computing level | cycles `comp_maxLevel` (wraps by modulo; the bounds depend on the processing modules), sets `text_comp_maxlvl` | tick1 0.25 pitch 1.5 |
| `button_phone` | buttonsRoot3 (−42, −61, 10) | Doesn't work | red-phone easter egg (`tryRinging`, `redphoneEventTimer`), not traced | |

There are also mouse-click boxes on the coordinates screen. They are `OnClicked` components that need `PC.bEnableClickEvents` (on only while in the coordinates interface):

- `screenbutton_switchToCoord1/2/3`: `ui_coordinates.changeCursor(0/1/2)`, sound `newdesk_panelCoord_pingChangeCursor`.
- `screenbutton_bringCoordCent`: `changeCursor(3)`.
- `screenbutton_bringCoord1/2/3`: `movePointToCursor(0/2/1)`, sound `buttonquick1`. The handler order maps components bringCoord1 → 0, bringCoord3 → 2, bringCoord2 → 1.

All are 2×5×2 boxes in a row at rel (−32 … +16, 10, −22) of `screen_coords`.

### 8.3 Coordinates interface keys (`ui_consolesAtlas.OnKeyDown`, only while `controllingCoordinatePanel`)

Every key plays `ap.audio_coordKeyPress` (terminalClick_Cue).

| Bind | Default | Effect |
|---|---|---|
| `coord_up/down/left/right` | W/S/A/D | `gm.master_spaceRenderer.move_*` (held) |
| `coord_quickScan` | Left Shift | quick scan |
| `coord_ping` | Enter | ping |
| `coord_switchTarget` | Left Alt | switch cursor |
| `coord_bringTarget_1/2/3` | 1/2/3 | bring radar n |

Coordinate maths, `ui_coordinates` (default `viewCoordinate` (5920, 2960), `coordRadarsSpeed` 300) and the `ui_coordArrow` marker belong to the coordinate system.

### 8.4 Physical modules, back panels and other parts

- **Module slots.** `physModSlots` (12) and `physMods` (`enum_physicalModules`). Using a slot with a held module calls `plugInModule`. Using a filled slot ejects it. If any screen is powered and `coldswapEnabled`, ejecting calls `explotano` (a shock) unless the module set allows hot swap (module 32 "Hot swap"; inferred). Ids: 0 empty, 1 Global alert, 2 Spectrogram visualisation, 3 Automatic signal processing, 4 Automatic polarity detection, 5 Autosave signals, 6 Storm filter, 7 Keyboard remote control, 20 Lightning prediction, 21 Log tape compression, 22–26 radar modules (radar console only), 27–29 Processing module LV1–3, 30 Coordinate auto rotation, 31 Coordinate triangle visualiser, 32 Hot swap. Ids 8–19 and 33 are ATV modules.
- **Back panels** (`panels`, `panelsState`, `panelsUnscrew`). Using a panel while holding `tool_w` or `powertool` runs `unscrewPanel` (progress widget `ui_linearProgress`). Panel index 2 gives "This pannel does not move". An unbolted panel spawns `prop_computerBackPanel_{TL,BL,TR,BR}_C` (prop names `deskpanel_TL`, `deskpanel_BL` and so on) and the player picks it up. Otherwise the hints are "This panel is bolted" or "No panel". Sound `metal_scrape`.
- **Drive slots.** `driveSlot_comp` and `driveSlot_play` are `driveSlot_C` child actors that fire `driveIn_*`/`driveOut_*` events.
- **Timers** set at BeginPlay:
  - `coordLog2` every 0.2 s
  - `checkPeek` every 0.5 s
  - `eventUpdateDishStats` every 0.05 s
  - `redphoneEventTimer` at a random interval
  - `checkDist` every 1.0 s
  - `pingComp` once, after 3 s

### 8.5 Dish status strip (`ui_atlasDishesStatus`, inside the coordinates screen region)

The strip has 24 `uicomp_dishStatusSlot`s. Each slot has `text_symbol` (font_terminal 40, default "A"), `img_bar` (`inst_levelBar_vert`, scalar `level`), `img_satStatus` (flare texture) and `img_updImage` (highlight).

`eventUpdateDishStats` updates one slot per call (offsets 51566–53406):

```text
if queue empty: queue = atlasDishesStatus.dynmat_slots (refill)
i = index of queue[0]; dish = gm.dishs[i]; slot = slots[i]
slot.img_satStatus = dish.isMoving ? redflare : greenflare
previous.setUpdImg(false); slot.setUpdImg(true)   # highlight = color_mid, else color_mid*0.15
if !dish.server.isBroken:
    bar.level = 16 * dish.getDir()^2 * dish.calibration^2
    audio_coordDishSwitchSound.Play()   # newdesk_beep1, vol 0.001
queue.RemoveAt(0)
```

A full sweep takes 24 × 0.05 s = 1.2 s.

## 9. PC (`laptop_C` + `ui_laptop`)

### 9.1 Parts

The monitor is `newpc/newpc_pc_monitor`. `screen` is the WidgetComponent described in §3.4. `boxScreen` is 32×8×24 at (0, 20, 31.25), and `boxBlock` (power button) is 5×2×5 at (7, 31, 21). There are child-actor props `pcpart_keyboard`, `pcpart_mouse`, `pcpart_speakerR`, `pcpart_block` and `pcpart_zip`, all `prop_C`. Each is tethered with a cable and a physics constraint. The floppy slot is `floppyHitbox` and the ZIP slot is `zipHitbox`. The remaining components are:

- media players: `MediaSound`, `MediaSound_floppy`
- `Camera` (FOV 65)
- `lookAt_0` (0, 77.25, 35)
- audio: `startup` (`hiveBootup` / `hiveShutdown`), `audio_hit` (`sparkLong_Cue`), `audio_camnoise` (`WhiteNoise`), `audio_coordKeyPress`

### 9.2 Use logic (ubergraph 2079–4495)

```text
if anim: ignore; if !powered: ignore
action 8 (power): if isOpened: close floppy media; anim = true; startup.sound = isOpened ? hiveShutdown : hiveBootup;
                  RetriggerableDelay(instantHit ? 0.1 : (isOpened ? 0.5 : 2.0)) -> toggle isOpened (= !isOpened && powered),
                  rootswitch index 1 while booting / 0 when ready (inferred from 29/329), screen visibility = powered
action 4: if looking at the floppy or ZIP slot: ejectFloppy()
          elif keyboard |vel| < 5 and up·Z > 0.5 and distance <= 150
           and  mouse   |vel| < 5 and up·Z > 0.5 and distance <= 150
           and  Box (50 cube at rel (0,100,-25)) overlaps the player:
                widget.genStore(); enter(player); widget.createRC()
          else hint "The keyboard is unusable" | "The mouse is unusable" | "Cannot reach the monitor"
enter(player): if screenUI (debug enable_pc_ui): widget.AddToViewport; setActiveInterface(widget, zoom=false)
               else player.Enter Interface(widget, screen.loc, lookAt_0.loc, 'enter laptop')
               widget.bIsFocusable = true; widget.nearestActor = self
```

### 9.3 `ui_laptop` structure

The widget is a ScaleBox with a 1920×1080 canvas.

- `rootswitch` index 0 is the OS. It has a tab bar and the content switcher `switcher`. Index 1 is a blank canvas (off or boot; inferred).
- `canvas_cursor` holds a drag ghost (`pcui_file_C`).
- `canvas_windows` holds the windows.

The tab buttons are Upgrades, Database (signals), Email, Store, Advancements, Cameras, Media, Components and Viewer (floppy). The `switcher` pages are:

| Index | Page | Contents |
|---|---|---|
| 0 | `canvas_upgrade` | upgrade description |
| 1 | `canvas_signals` | signal database: Azimuth, Altitude, Object; play/stop/copy/delete; listen buttons; filters for `buttonEA_signalProc`, `_radar`, `_misc`, `_detector`, `_coordinates` |
| 2 | `canvas_floppyBrowser` | Floppy, Buffer, Read-writes, Data array |
| 3 | `canvas_subgame` | "VPCMG_test2.exe" launcher |
| 4 | `canvas_email` | user, time, topic, text, "Clear all" |
| 5 | `canvas_store` | categories: essentials, tools, storage, machines, food, favourites, deco, misc; search; cart; "Order" |
| 6 | `canvas_advs` | advancements |
| 7 | `canvas_cams` | camera view ("CAMERA DISABLED"), X/Y/Z sliders, IR, flashlight, update |
| 8 | (unnamed) | |
| 9 | `canvas_pics` | Videos / Photos |
| 10 | `canvas_char` | remote-controlled character (kerfur) |
| 11 | `canvas_comps` | "root:/BREAKER.EXE" |

API used by other systems: `addSignal`, `removeSignal`, `addEmail`, `updEmails`, `addPhoto`, `addStoreCart`, `makeAnOrder`, `genStore`, `genCams`, `setCam`, `createRC`, `moveRC`, `leaveRC` (remote control of a camera, drone or kerfur, driven by `inputRC_*`), `processFloppy` and `exitLaptop`.

The PC apps (store, email, upgrades, remote control) are their own subsystems. Only the shell and the interaction model are specified here.

## 10. Drone console (`droneConsole_C`)

Components:

- body `droneConsole/2/droneconsole2_consoleBody`
- `door` (`droneconsole2_consoleDoor`), hinged on `doorAx` (−53.4, 21.8, 5.0) and driven by a timeline that runs `RLerp` to the open rotation
- `button_door` 50×2×75
- `button_call` 30×2×20 at (11, 27, −15)
- `button_changeLeave` 15×10×15 at (−31, 25, −15)
- blink lights `eff_blinklight2` / `eff_blinklight3`
- audio: `button_keypad_success`, `button_keypad_modify`, `button_keypad_deny`, `door0_open`

Logic:

- BeginPlay binds `chagedTower(broken)` to `gm.radiotower`. The blink light template is `eff_glow_red` when the tower is broken, else `eff_glow_green`.
- Action 4: on `button_changeLeave`, toggle `drone.leaveAfter5min` and play `audio_change`. On `button_call`, run `drone.triggerFly(self)` (only when `opened`).
- Actions 10 and 11 (ubergraph 806–930; action 4 never reaches the door branch): `player.lookAtActor = None`, play the door sound, and play the timeline forward or reverse. Then `opened = !opened` and `setButtonsCollision()` (the buttons collide only while open).

Hover text:

- Door: `Open` (or a close text).
- Keyboard: "Status: " + (`OFFLINE` if the tower is broken; else "Online" or "Active" when `drone.flyingType >= 0`), then "Drone distance - {m}", then "Call drone" or "Drone is active".
- Timer button: "Drone timer: {Leave after 5 minutes | Stay indefinitely}".

## 11. Sounds

| Asset | Used by |
|---|---|
| `audio/effects/serverDown` (vol 2, `att_default_noAO`) | SAT console alert (`Server Alert`, global alert handlers on `rootConsole`) |
| `audio/effects/button_computer_click` (2D, vol 0.5) | most desk buttons |
| `button_computer_turnon` / `turnoff` / `compProcess` / `compFinish` / `deny` | present in `audio/effects` (inferred: processing screen) |
| `computerHum_coords` (1.5), `computerHum_downl` (0.3), `computerHum_play` (0.3) | screen hum loops, on while powered |
| `computerWorking_Cue` (`_start` / `_loop` / `_end`) | processing |
| `consoleRoom_loop` | present (inferred: room ambience) |
| `audio/ui/terminalClick_Cue` (`terminalClick-01..07`) | coordinate key press (`audio_coordKeyPress`, vol 0.25); laptop key press |
| `tick1` | toggles and max level |
| `buttonshort14` / `buttonshort16` / `buttonlong6` / `blip1` / `newdesk_beep3` | deny, progress, done, detector empty, detector process |
| `newdesk_panelCoord_*` (`pingBackgroundProcess`, `pingFailed`, `pingChangeCursor`, `pingStart`, `pingSuccess`, `stageChange`), `newdesk_beep1/4`, `newdesk_beepLong1`, `newdesk_beepLoop1` | coordinates screen |
| `newdesk_radioLoop_frequency(Tune)`, `newdesk_beepLoop_polarityMove` | download dials |
| `buttonquick1`, `buttonlong4/5`, `buttonmetallic2` | coordinate and screen buttons |
| `redphone` (vol 2) | red phone |
| `metal_scrape`, `sparkLong_Cue`, `impact_metalSheet_Cue`, `powerDown`, `toolboxFix_Cue`, `car_fix` | panels, short circuit, repair |
| `drive_in` / `drive_out` | module plug and unplug (radar) |
| `audio/sort/buttonshort15` | radar beep |
| `button_keypad_success` | radar target set, drone accept |
| `button_keypad_deny` / `modify` | drone, signal save failure |
| `hiveBootup` / `hiveShutdown`, `WhiteNoise` | PC |

No typing sound is played by `ui_console` itself.

## 12. s&box implementation notes (inferred)

- **One component per console type**: `SatConsole`, `RadarConsole`, `ControlDesk`, `PcTerminal`, `DroneConsole`.
  - The host owns all state: logs, `processing`, dish calibration, filter toggles, module arrays, and the compass target and location.
  - Clients send `[Rpc.Host] SubmitCommand(string)`, `PressButton(id)` and `SetHeld(id, bool)` (scroll buttons and coordinate movement).
  - The host appends to a synced log string, capped at 3000 chars as in `fixLog`.
- **Shared terminal log**: VotV shares one log across all 25 terminals. Two options: keep one host-side `TerminalLog` (faithful), or give each `SatConsole` its own log and its own `activeDish`. With several players, per-console `name` and `activeDish` are recommended, because the shared `init()` re-targeting would fight between players.
- **Rendering**: skip the 2000×2000 atlas. Put a `WorldPanel` on each screen mesh, sized to that screen's atlas piece(s) (§3.1), and reuse the same Razor sub-panels: the terminal panel is 1000×612, the radar panel is 500×500, and so on. Throttle `StateHasChanged` with the same rule: the camera is within 2500 of the desk, or the player is within 1000 of a terminal (`withinConsoles`). The panel FPS is a setting.
- **Focus mode**: on use, store `(lookAt, camPos)`.
  - Lerp the local camera to `camPos` with speed 15 for position and 10 for rotation.
  - Freeze movement and show the cursor.
  - Route keyboard to the focused panel.
  - Exit on Escape, or when the camera is more than 250 from `camPos`.
  - The terminal needs a text entry with autofocus.
  - The radar and coordinates screens consume WASD, Q/E, Shift, Alt, Enter and 1–3 instead of movement.
  - The PC can either keep the world panel with mouse-ray input (VotV's `WidgetInteraction`) or switch to a `ScreenPanel` (VotV's `screenUI` debug mode).
- **Power**: the terminals' screens follow the "computer" breaker (`active_calc`), not their local hut.

## 13. Open questions

1. ~~How `dish_C.nameDish` is assigned~~ Answered in §2.2: `dish_C.key` gives Bravo..Yankee by `index`. Whether `nameDish` is filled from `key` at runtime is still unverified.
2. `lib.getServerTypes(servers, 1)`: what type 1 means, and whether it excludes the base racks.
3. What `lib.isFunny` checks.
4. The setter for `gm.console` (the shared `ui_console`), and who calls `panel_SATconsole.Server Alert` and `setAsDish` (expected: `serverBox_C` and `dish_C`).
5. `setActiveInterface`: the exact positional argument names (zoom, showInterface, 3D) were mapped from the function body, not from the signature.
6. `button_comp_maxLevel`: the modulo bound and its dependence on processing modules 27–29. `button_phone` and red-phone behaviour.
7. The exact `rootswitch` semantics (0 vs 1) during PC boot.
8. `event_consoleWrite`: the order of the `>EXECUTE` sequence relative to the garbage loop.
9. Whether `tr.reset` was ever implemented. It is listed in the help sidebar but missing from `enterCommand`.
10. Signal-system details referenced but not specified here: download, processing, playback, coordinate pinging, radar scans and `master_spaceRenderer`.
