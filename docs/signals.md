# VotV signals: spawn, triangulation, dishes, download, processing, storage, sale

Recovered from the installed UE 4.27 cook in `VotV-WindowsNoEditor.pak`, offline. Kismet offsets are in-memory bytecode offsets in decimal, written `function@offset`; `ubergraph@N` means `ExecuteUbergraph_<class>` at offset N. Coordinates and distances on the coordinates screen are widget pixels. World units are Unreal centimetres. Angles are degrees. Everything below comes from bytecode or cooked properties unless it is marked **inferred**.

The [computer UI notes](computers.md) cover the wider terminal and laptop. The scanning sections below also trace `test/ui_consolesAtlas.OnKeyDown`, the coordinate widget, quick-scan arrows, and the download controls.

Some of the task's assumptions do not match the cook:

* The *radar* (`int_radar`, `panel_radar`, `radarSpot`, `radarEye`, `comp_radarPoint`) does **not** detect signals. It is a base proximity scanner for actors that carry `comp_radarPoint`; see [Base radar](#base-radar-not-part-of-the-signal-loop). Signals are found on the coordinates screen by triangulating with three *coordinate radar* towers (`objects/misc/coordRadarDish`).
* `signalChartWeightsSpawn` is an editor/debug pie-chart actor that visualises `list_weightedObject`. It has no gameplay effect.
* `signalCam`, `alexDish`, `radarSpot`, `radarEye`, `serverBox_dish`, and `prop_serverUpg_1..3` have no gameplay bytecode of their own. They are components, data or subclasses.

## Actors and singletons

| Role | Class (`/Game/...`) | Found by | Key state |
| --- | --- | --- | --- |
| Game mode (state hub) | `main/mainGamemode` | — | `dishs[]`, `activeDishes[]`, `servers[]`, `savedSignals_0[]`, `signalNames_default[]`, `signalData_default[]`, `signalUniques[]`, `allObjectsNames[]`, `allObjectsWeights[]`, power fields, `serverEfficiency_*`, `brokenServers`, `coordinateRadars[]`, `radarObjects[]` |
| Save object | `main/saveSlot` | `gamemode.saveSlot` | `points`, `upgrades` (`struct_upgrades`), `catchedSignals[]`, `specials[]`, `forceObjects[]`, `soldSignals[]`, `savedSignals_comp_0[]`, `analogPanelsData` (`struct_signalTableState`), `objectsCount` (Map<enum_objectType,int>), `taskNew` |
| Sky / signal field | `objects/spaceRenderer` | `GetActorOfClass` → `gamemode.master_spaceRenderer` (ubergraph@19079) | `signals[]` (`struct_signal_spawn`), `signals_a[]` (`ui_signal` widgets), cursor motion, `triangleLevel` |
| The four consoles (coords, download, process, playback) and the radar screen | `test/analogDScreenTest` | `gamemode.analogPanels` (ubergraph@18997) | everything in `struct_signalTableState`, plus `coord_*`, `DL_*`, `comp_*`, `play_*`, `physMods[12]` |
| Signal object renderer | `objects/objectRenderer` | `gamemode.objectRenderer` | Renders the list_objects mesh for the detector image (visual only) |
| Dish | `objects/dish` (+ `dish_Child`) | `GetAllActorsOfClass(dish_C)`, stored at `dishs[dish.index]` (ubergraph@55696) | `index`, `calibration`, `losePrec`, `isMoving`, `server`, `techName`/`nameDish`, `hashcode` |
| Server | `objects/serverBox` (type 0 = calc), `serverBox_dish` (type 1 = download, one spawned per dish) | `GetAllActorsOfClass(serverBox_C)` → `servers` (ubergraph@38699) | `type`, `isBroken`, `upgrades` 0..3, `minigame`, `floppyData[]`, `resisnant`/`resTime` |
| Coordinate radar towers | `objects/misc/coordRadarDish` ×3 | `coordinateRadars[id]` (ubergraph@60473), also `analogPanels.pingDishes[3]` | `isBroken`, `fuses[8]`, `puzzleLights[9]` |
| Drive / drive slot / drive box / eraser / rack | `prop_drive`, `misc/driveSlot`, `prop_box`, `signalDriveEraser`, `prop_driveRack` | physical props | `prop_drive.data_0` (`struct_signalDataDynamic`) |
| Sale point | `droneSellLocation` (called by `drone`) | `drone.sellLocation` | — |
| Tickers | `tickers/ticker_dishUncalib`, `ticker_disher`, `ticker_serverBreaker` | spawned by the game mode at begin play, 60 s after load (ubergraph@43088..49466) | — |

Shipped map `maps/untitled_1` (probe `exports`): 23 `dish_C` plus 1 `dish_Child_C`, with indices 0..23 and keys `dish_bravo`..`dish_yankee`. `lib.getSatelliteName(index)` maps index *i* to the *i*-th entry of Bravo..Zulu for `techName` (lower case) and `nameDish` (display). The map also has 30 `serverBox_C` of type 0 (calc), names `a0-0`..`a6-5`, and 3 `coordRadarDish_C` with `id` 0..2. Each dish spawns its own `serverBox_dish` (type 1) at its `serverSpawn` component when its `serverKey` is `None` (dish ubergraph@6933). Total servers = 30 calc + 24 download.

## Data flow

```text
spaceRenderer timer (20–60 s) ── getWeightedObject() ──> sky signal {xy, strength, freq, spread, polarity, spread, objectName}
       │                                                     (expires after 120–240 s)
coordinates console: move 3 radar vertices → triangle → ping (3 stages) or quick scan
       │  gatherSignal: P = overlap(signal circle, incircle)^k ; winding must match signal.direction
       ▼
coord_signalData = sky signal ; all 24 dishes startMovingTo(azimuth/elevation of view cursor)
       │  dishes rotate (yaw, then pitch), lose calibration while rotating if losePrec
       ▼ last dish stops → gamemode.dishesStop
download console: formDownload → list_objects row → list_signals row → DL data (size, random polarity dir)
       │  detector pass (resDetec 0→1) × polarity filter match × frequency filter match × calibration^4 × power × servers
       ▼ decoded ≥ size and resDetec ≥ 1 → [save] → gamemode.savedSignals_0 (named, new id)
playback console: savedSignals_0 ⇄ drive (export/import), play audio/image/text by level
processing console: drive → comp_data_0 → level 0→1→2→3 (conversion, filtering, denoising)
       ▼
drive → drive box (8 slots, lid) → drone → droneSellLocation.sell → points (+ response email)
```

## Data structures

Field names drop UE's `_NN_GUID` suffix. Types are cooked property types.

`main/structs/struct_signal_data` is the row type of `list_signals`, the static signal definition:

| Field | Type | Notes |
| --- | --- | --- |
| name | string | default `unnamed` |
| unique_ID | string | |
| decodedLevel | int | 0..3 |
| size | float | "MB"; download target |
| downloaded | float | |
| downloadedAtQuality | float | |
| date | DateTime | |
| price | enum_signalPrice | 15/30/45/60/75 points |
| signalLocation | Vector2D | |
| polarityDir | int | |
| isACopy | bool | |
| image_raw/low/noisy/high | Texture2D | per level 0..3 |
| sound_raw/low/noisy/high | SoundBase | per level |
| text_raw/low/noisy/high | Text | per level |
| response_raw/low/noisy/clear | enum_signalResponse | email response per level |
| specialResponse | string | `"char1\char2:specialRow"`; see `lib.getResponse` |
| specialPriority | int | |
| objectImage | struct_byteImage {bytes[]} | |
| objectData | struct_spaceObject | always default in the table; overwritten at load (ubergraph@28627) |
| properties | string[] | e.g. `evil`, `roz` |
| dayIntervals | IntPoint[] | (X=min day, Y=max day), −1 = open |
| hourIntervals | IntPoint[] | (X=min hour, Y=max hour); see quirk |
| unique | bool | the signal can be caught once |
| isFunny | bool | requires the `funnySetting` game rule |

`struct_signalDataDynamic` is the runtime signal: a drive's payload, an entry in the saved list, and the processing slot.

| Field | Type | From `lib.signalToDynamic` |
| --- | --- | --- |
| name | string | name |
| level | int | decodedLevel |
| id | string | unique_ID |
| size | float | size |
| decoded | float | downloaded |
| date | DateTime | date |
| isCopy | bool | isACopy |
| polarity | int | polarityDir (0..2) |
| signalLocation | Vector2D | |
| object | name | objectData.signalName |
| signal | name | objectData.signalName (list_signals row key) |
| image | struct_byteImage | objectImage (PNG bytes of the detector render target) |
| frequency | enum_freq | objectData.signal_frequency |
| quality | enum_quality | objectData.signal_qualiy |
| objectType | enum_objectType | objectData.objectType |
| downloadedAtQuality | float | |

`lib.dynamicToSignal` is the inverse. It looks up the static row by `signal` through `nameToSignal`, then overwrites the runtime fields and builds `objectData` from `object`/`objectType`/`frequency`/`quality`.

`struct_signal_spawn` is a sky signal. Values set in `spaceRenderer.addSignal`:

| Field | Value |
| --- | --- |
| coordinates | Vector(x, y, 0), with x, y on the coordinates canvas |
| type | 0 |
| strength | RandomFloatInRange(0.5, 2.0) |
| frequency | RandomFloatInRange(0, 1000); 750 in tutorial |
| frequencySpread | RandomFloatInRange(0.01, 0.99) |
| polarity | RandomFloatInRange(0, 360); 180 in tutorial |
| polaritySPread | RandomFloatInRange(0.01, 0.99) |
| objectName | `lib.getWeightedObject()` (a `list_weightedObject` / `list_objects` key) |

Spawn draw order is: weighted object, then the two spreads (polarity spread first), then polarity, frequency and strength.

`struct_spaceObject` is the row type of `list_objects`: `displayName`, `signalName` (the list_signals key), `mesh`, `ring`, `asActor` (class), `rotation_init/1/2/3`, `objectType`, `signal_frequency` (enum_freq), and `signal_qualiy` (enum_quality, sic).

`struct_signalTableState` is the console save blob, stored as `saveSlot.analogPanelsData` and filled by `analogDScreenTest.gatherData`/`setData`. Fields: `DL_signalDownloadData` (spaceObject), `DL_SignalDownloadDLData` (dynamic), `DL_poFilterOffset`, `DL_FrFilterOffset`, `DL_poFilterSpeed`, `DL_FrFilterSpeed`, `DL_activeFrFilter`, `DL_activePoFilter`, `DL_downloading`, `DL_PolarityDir`, `comp_maxLevel`, `comp_progress`, `comp_data_0` (dynamic), `signalPlayData` (signal_data), `coord_signalData` (signal_spawn), `DL_resPercent` (clamped to ≤ 0.999999 on load), `physMods[]`, `backPlatesStates[]`, `backPlatesUnscrew[]`, `remapVal`, and `radarMods[]`. On load `setData` re-runs `formDownload(decoded, polarity)` and resumes `comp_start(comp_progress)` if progress > 0.

`struct_upgrades` holds 18 ints. The `saveSlot` defaults are all 1, except `upg_processLvl = 0`. Fields in order: downloadSpd, downloadFiltSize, serverStability, processLvl, processSpeed, coordDrift, coordPingSpeed, coordMovementSpeed, coordRadarSpeed, coordCooldown, scanner, scannerFr, detecQual, radarHist, radar_speed, transofrmer, compTime, triangleProb. `saveSlot.points` defaults to 10.

### Enums

| enum_signalPrice | value → points (`lib_getFunc.getSignalPrice`) |
| --- | --- |
| 0 veryCheap_15 | 15 |
| 1 cheap_30 | 30 |
| 2 medium_45 | 45 |
| 3 expensive_60 | 60 |
| 4 veryExpensive_75 | 75 |

`enum_signalResponse` (value: display name): 0 normal_raw, 1 normal_low, 2 normal_noisy, 3 normal_clear, 4 interest_noisy, 5 interest_clear, 6 spooky_clear, 7 special, 8 emptyBox, 9 none. In the tables below these appear as `n_raw`, `i_noisy`, `s_clear` and so on.

`enum_objectType`: 0 unknown, 1 asteroid, 2 comet, 3 object, 4 dwarf_planet, 5 planet, 6 exoplanet, 7 gas_giant, 8 brown_dwarf, 9 star, 10 blue_star, 11 red_dwarf, 12 red_giant, 13 white_dwarf, 14 neutron_star, 15 black_hole, 16 our_home, 17 spooky, 18 none.

`enum_freq`: 0 unknown, 1 very_low, 2 low, 3 below_avg, 4 average, 5 above_avg, 6 high, 7 very_high, 8 none. `enum_quality` has the same indices: 0 unknown, 1 very_low, 2 low, 3 normal, 4 good, 5 great, 6 high, 7 very_high, 8 none.

Per-index multipliers, as switch tables in bytecode:

| index | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| download speed × quality (`analogDScreenTest` ubergraph@68159) | 1.0 | 0.5 | 0.75 | 0.9 | 1.0 | 1.1 | 1.25 | 1.5 | 1.0 |
| processing speed × frequency (ubergraph@72879) | 1.0 | 0.5 | 0.75 | 0.9 | 1.0 | 1.1 | 1.25 | 1.5 | 1.0 |
| sale price × quality (`droneSellLocation.sell@23237`) | RandomFloatInRange(0.5, 2.0) | 0.6 | 0.8 | 1.0 | 1.0 | 1.2 | 1.6 | 1.8 | 1.0 |

`enum_difficulty`: 0 Easy++, 1 Easy, 2 Normal, 3 Hard, 4 Hard++. `enum_gamemode`: 0 story, 1 infinite, 2 tutorial, 3 custom, 4 sandbox, 5 halloween, 6 ambient, 7 solar.

`enum_physicalModules` lists the console and radar modules that matter here:

| value | module | effect in this loop |
| --- | --- | --- |
| 3 | Automatic signal processing | processing auto-restarts up to `comp_maxLevel+1` |
| 4 | Automatic polarity detection | polarity direction always matches |
| 5 | Autosave signals | a saved download is also sent to `laptop.addSignal` |
| 6 | Storm filter | rain drift on the filters = 0 |
| 30 | Coordinate auto rotation | triangle winding check skipped |
| 31 | Coordinate triangle visualiser | shows `img_triangle` |
| 20 | Lightning prediction | `lightningRod.active` |
| 21 | Log tape compression | `tapeObject.speed` 10 vs 30 |
| 22–26 | Radar colors / alarm / radius / path tracking / radial search | radar screen only |

`analogDScreenTest.isModuleAllowed` accepts {1, 2, 3, 4, 5, 6, 7, 20, 21, 30, 31} in its 12 slots. `panel_radar.allowedModules` accepts {22..26} in its 4 slots. Swapping a module while any console is powered (`active_console|comp|coords|download|play`) with `saveSlot.localGameRules.enableColdSwapUpgrades` set calls `explotano` (**inferred**: an electric-shock punishment).

`constNRTsetting_signals` (ConstantQNRTSettings) drives the spectrogram: StartingFrequency 20, NumBands 96, NumBandsPerOctave 12.5, downmix mono, FFT Large, Hann window, BandWidthStretch 0.01. The spectrogram render target is `spectrogramLength` (1024) × NumBands. Cosmetic.

## Tables

Name chain: `list_weightedObject` key = sky `objectName` = `list_objects` key → `list_objects.signalName` → `list_signals` key. Fifteen `list_objects` rows map to a different signal name (for example `whiteDwarf_0..7 → whited_0..7`, `tamalan_fl → tamalanFlag`, `arirSat_d → arirSat_0`, `echoticker → lonelyOne`). `list_objects.callisto` has no `list_signals` row.

### Weighted sky objects

`main/datatables/list_weightedObject` (`struct_objectProb {chance, removeInAmbient}`) has 215 rows, joined with `list_objects` and `list_signals`. Columns:

* **amb0**: in the ambient gamemode (6) the weight is forced to 0 (ubergraph@42428–42611).
* **quality**: list_objects `signal_qualiy`.
* **signal row**: `=` means the same key.
* **days**/**hours**: `[min,max]`.
* **special**: `specialResponse (specialPriority)`.

The total weight is 8595, or 6663 without the amb0 rows.

| weighted row | weight | amb0 | object type | freq | quality | signal row | size | price | uniq | funny | days | hours | responses r/l/n/c | special (prio) |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| mercury | 100 |  | our_home | below_avg | very_low | = | 0.816 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| venus | 100 |  | our_home | below_avg | unknown | = | 1.28 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| mars | 100 |  | our_home | above_avg | very_low | = | 0.798 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| earth_0 | 30 |  | our_home | average | good | = | 0.71 | 30 | y |  |  |  | n_raw/special/special/special | dr_ler:earth (5) |
| earth_1 | 30 |  | our_home | average | good | = | 1.717 | 30 | y |  |  |  | n_raw/special/special/special |  |
| jupiter | 100 |  | object | very_low | very_low | = | 1.0321 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| saturn | 100 |  | object | very_low | unknown | = | 1.048 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| uranus | 100 |  | object | above_avg | very_low | = | 1.2246 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| neptune | 100 |  | object | low | great | = | 1.4923 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| bennu | 100 |  | our_home | low | unknown | = | 1.1841 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| ceres | 100 |  | our_home | very_low | unknown | = | 1.5281 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| ceres_0 | 100 |  | our_home | unknown | very_low | = | 1.2846 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| dione | 100 |  | our_home | above_avg | great | = | 1.528 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| enceladus | 75 |  | our_home | average | unknown | = | 1.3388 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| eris | 100 |  | our_home | very_low | very_low | = | 1.6925 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| europa | 75 |  | comet | low | great | = | 1.7283 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| iapetus | 100 |  | our_home | low | very_low | = | 1.2213 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| iapetus_0 | 100 |  | our_home | below_avg | unknown | = | 1.4012 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| io | 100 |  | comet | high | great | = | 0.6844 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| makemake | 100 |  | exoplanet | very_low | low | = | 0.7888 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| mimas | 100 |  | exoplanet | very_low | very_low | = | 1.0927 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| moon | 150 |  | comet | low | high | = | 0.8926 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| phobos | 100 |  | comet | very_low | great | = | 2.1191 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| rhea | 100 |  | exoplanet | above_avg | unknown | = | 1.476 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| rhea_0 | 100 |  | exoplanet | below_avg | great | = | 1.9184 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| tethys | 100 |  | comet | unknown | unknown | = | 1.9112 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| vesta | 100 |  | exoplanet | above_avg | unknown | = | 0.9987 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| asteroid_0 | 250 |  | unknown | low | very_low | = | 1.772 | 60 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| evil | 20 | y | neutron_star | very_high | very_high | = | 0.666 | 15 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/special | user:the_evil (9999) |
| tamalan | 25 | y | neutron_star | very_high | unknown | = | 1.6811 | 75 |  |  | [2,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| roz_0 | 25 | y | neutron_star | very_high | very_high | = | 0.304 | 75 | y |  |  |  | s_clear/s_clear/s_clear/s_clear |  |
| star_0 | 100 |  | dwarf_planet | above_avg | great | = | 0.9324 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| redDwarf_0 | 200 |  | star | high | very_low | = | 0.7555 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| redGiant_0 | 200 |  | blue_star | very_low | very_low | = | 0.952 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| brownDwarf_0 | 75 |  | gas_giant | unknown | very_low | = | 1.0411 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| blackhole_0 | 20 |  | white_dwarf | low | unknown | = | 1.15 | 60 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| whiteDwarf_0 | 100 |  | red_dwarf | very_high | very_high | whited_0 | 0.6124 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| neutron_0 | 100 |  | red_giant | very_high | very_high | = | 0.8229 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| tamalan_fl | 30 | y | neutron_star | very_high | unknown | tamalanFlag | 0.7929 | 75 |  |  | [6,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| mettus | 50 | y | neutron_star | very_high | very_high | = | 0.8048 | 75 |  |  | [8,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| monty | 50 | y | neutron_star | very_high | very_high | = | 0.7929 | 75 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| amogus | 30 | y | planet | low | unknown | = | 1.7211 | 60 | y |  | [4,6] |  | n_raw/n_low/i_noisy/s_clear |  |
| sat1_0 | 50 |  | planet | above_avg | high | = | 0.8111 | 75 |  |  | [7,10] |  | n_raw/n_low/i_noisy/special |  |
| nev1 | 30 |  | neutron_star | very_high | very_high | = | 2.6511 | 45 |  |  |  |  | n_raw/n_low/n_noisy/special |  |
| lifecrystal | 20 | y | planet | average | good | = | 2.1874 | 75 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/special |  |
| ha | 60 | y | neutron_star | very_high | very_high | = | 0.586 | 75 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/special |  |
| dnoose | 60 | y | neutron_star | very_high | very_high | = | 0.9466 | 60 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| wooshes | 75 | y | neutron_star | very_high | very_high | = | 1.5002 | 60 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| crisps | 80 | y | neutron_star | very_high | very_high | = | 1.2471 | 60 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| gargle | 50 | y | neutron_star | very_high | very_high | = | 0.7419 | 60 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| hisses | 45 | y | neutron_star | very_high | very_high | = | 1.1889 | 60 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| basser1 | 60 | y | neutron_star | very_high | very_high | = | 0.9201 | 60 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| birbies | 45 | y | neutron_star | very_high | very_high | = | 1.4221 | 60 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| shiffler1 | 40 | y | neutron_star | very_high | very_high | = | 0.8982 | 45 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| iris | 50 | y | exoplanet | high | very_low | = | 1.3891 | 75 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| treasurePlanet | 2 |  | exoplanet | very_high | very_high | = | 2.1598 | 75 | y |  |  |  | n_raw/n_low/i_noisy/i_clear |  |
| woowoo | 70 | y | planet | very_high | very_high | = | 2.3712 | 45 | y |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| flesh | 15 | y | planet | very_high | very_high | = | 1.3471 | 75 | y |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sat1_1 | 30 | y | planet | high | great | = | 0.8049 | 75 | y |  | [2,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| calm4 | 1 |  | exoplanet | very_high | very_high | = | 4.06 | 15 | y |  |  |  | special/special/special/special |  |
| retroplanet | 1 | y | our_home | very_high | very_high | = | 2.5171 | 45 | y | y |  |  | n_raw/n_low/i_noisy/s_clear |  |
| sat1_2 | 50 |  | planet | low | unknown | = | 0.7927 | 75 | y |  |  |  | n_raw/n_low/n_noisy/i_clear |  |
| spaace | 3 |  | planet | low | high | = | 1.6391 | 75 | y | y |  |  | n_raw/n_low/i_noisy/s_clear |  |
| pizzabreather | 1 |  | planet | average | good | = | 1.337 | 45 |  | y |  |  | special/special/special/special |  |
| garb_0 | 150 |  | neutron_star | very_high | very_high | = | 1.1911 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| garb_1 | 150 |  | neutron_star | very_high | very_high | = | 1.1207 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| garb_2 | 150 |  | neutron_star | very_high | very_high | = | 1.0822 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| garb_3 | 150 |  | neutron_star | very_high | very_high | = | 1.0602 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| garb_4 | 150 |  | neutron_star | very_high | very_high | = | 1.0319 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| garb_5 | 150 |  | neutron_star | very_high | very_high | = | 1.002 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| virus | 15 | y | planet | average | good | = | 1.3381 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| mars_bday | 30 |  | our_home | low | low | = | 0.798 | 45 | y |  |  |  | n_raw/n_low/i_noisy/i_clear |  |
| poem | 15 | y | neutron_star | very_high | very_high | = | 0.8922 | 75 | y |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| fard | 1 |  | object | very_high | very_high | = | 1.9158 | 45 | y | y |  |  | n_raw/n_low/n_noisy/i_clear |  |
| aburan | 100 |  | exoplanet | low | great | = | 1.4776 | 45 |  |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| amazur | 100 |  | exoplanet | very_low | normal | = | 2.0118 | 45 |  |  | [4,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| blance | 100 |  | comet | average | very_low | = | 1.6621 | 45 |  |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| caliro | 100 |  | neutron_star | average | low | = | 2.2318 | 45 |  |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| friante | 100 |  | comet | low | normal | = | 2.3331 | 45 |  |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| hilero | 100 |  | object | unknown | unknown | = | 1.0887 | 45 |  |  | [4,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| mardad | 100 |  | comet | above_avg | great | = | 1.6254 | 45 |  |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| oscular | 100 |  | comet | very_low | normal | = | 1.6273 | 45 |  |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| subplanet | 20 |  | exoplanet | very_low | low | = | 1.9871 | 45 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| ironstar | 10 |  | planet | average | very_high | = | 1.7844 | 75 |  |  |  |  | n_raw/n_low/i_noisy/i_clear |  |
| shooters | 20 |  | planet | average | very_low | = | 1.5912 | 60 | y |  | [4,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| tan | 10 |  | our_home | average | unknown | = | 0.8791 | 75 | y |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| booer | 20 |  | planet | very_high | good | = | 0.7331 | 45 | y |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| vion | 20 |  | exoplanet | high | low | = | 1.7719 | 60 | y |  | [4,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| ironlung | 5 | y | comet | high | good | = | 2.3331 | 75 | y |  |  |  | i_noisy/s_clear/s_clear/s_clear |  |
| fesh | 25 | y | planet | low | low | = | 0.7298 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| eeh | 10 | y | neutron_star | very_low | high | = | 0.7991 | 60 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| faces | 10 | y | our_home | very_low | great | = | 0.8001 | 60 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| waves | 10 | y | neutron_star | unknown | good | = | 0.9127 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| wormy | 10 | y | planet | low | great | = | 1.098 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| wubbes | 10 | y | neutron_star | unknown | high | = | 1.1281 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| zzzuu | 10 | y | neutron_star | unknown | unknown | = | 1.11111 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| lizard | 10 | y | exoplanet | low | low | = | 0.9884 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| hairy | 10 | y | exoplanet | high | high | = | 1.1074 | 45 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sums2 | 10 |  | our_home | average | good | = | 2.8512 | 15 | y |  |  |  | n_raw/n_low/n_noisy/special |  |
| earth_1_2 | 5 |  | our_home | average | good | = | 0.71 | 15 | y |  | [10,-1] |  | special/special/special/special | dr_ler:earth (5) |
| arirAngry | 5 | y | planet | very_high | very_high | = | 0.904 | 75 | y | y | [6,-1] |  | n_raw/n_low/i_noisy/special |  |
| sigGen6_1 | 10 |  | exoplanet | above_avg | great | = | 0.4441 | 60 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_2 | 10 |  | red_dwarf | low | very_low | = | 1.5888 | 60 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_3 | 10 |  | planet | low | low | = | 0.9153 | 60 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_4 | 10 |  | exoplanet | low | very_low | = | 0.7642 | 60 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_5 | 10 |  | exoplanet | very_low | low | = | 1.5082 | 45 | y |  | [10,-1] |  | n_raw/n_low/i_clear/i_clear |  |
| sigGen6_6 | 10 |  | planet | very_high | very_high | = | 0.9726 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen6_7 | 10 |  | planet | very_low | very_high | = | 1.1023 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen6_8 | 10 |  | planet | above_avg | great | = | 0.7008 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen6_9 | 10 |  | planet | high | high | = | 1.1196 | 45 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_10 | 10 |  | neutron_star | below_avg | normal | = | 0.9576 | 45 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_11 | 10 |  | neutron_star | high | high | = | 1.3988 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/special |  |
| sigGen6_12 | 10 |  | planet | unknown | good | = | 1.428 | 60 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_13 | 10 |  | planet | average | high | = | 0.5332 | 75 | y |  | [10,-1] |  | n_raw/n_low/n_noisy/special |  |
| sigGen6_14 | 10 |  | neutron_star | very_high | very_high | = | 1.1332 | 45 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen6_15 | 10 |  | unknown | low | low | = | 1.1552 | 45 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen6_16 | 10 |  | unknown | low | great | = | 0.782 | 45 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen6_17 | 10 |  | planet | low | high | = | 1.2488 | 45 | y |  | [10,-1] |  | n_raw/n_low/n_noisy/special |  |
| sigGen6_19 | 10 |  | planet | below_avg | very_low | = | 2.502 | 45 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_20 | 10 |  | planet | average | good | = | 1.5464 | 60 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_21 | 10 |  | planet | average | very_low | = | 0.7108 | 60 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen6_22 | 10 |  | our_home | unknown | low | = | 0.9492 | 45 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen6_23 | 10 |  | planet | very_high | very_high | = | 0.8308 | 60 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen6_24 | 10 |  | neutron_star | very_high | very_high | = | 1.8752 | 45 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen602_1 | 10 |  | planet | below_avg | very_low | = | 1.5108 | 75 | y |  | [18,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen602_2 | 10 |  | neutron_star | very_high | very_high | = | 1.6088 | 75 | y |  | [18,-1] |  | n_raw/n_low/i_clear/special |  |
| sigGen602_3 | 10 |  | exoplanet | very_low | very_low | = | 1.3196 | 45 | y |  | [18,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen602_4 | 10 |  | planet | very_high | very_high | = | 2.9376 | 75 | y |  | [18,-1] |  | n_raw/n_low/n_noisy/special |  |
| sigGen602_5 | 10 |  | neutron_star | very_high | very_high | = | 1.8752 | 60 | y |  | [18,-1] |  | n_raw/n_low/n_noisy/special |  |
| sigGen602_6 | 10 |  | our_home | below_avg | low | = | 2.0532 | 60 | y |  | [18,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen602_7 | 10 |  | exoplanet | below_avg | very_low | = | 1.5244 | 45 | y |  | [18,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen602_10 | 10 |  | exoplanet | low | great | = | 1.3152 | 45 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen602_11 | 10 |  | planet | below_avg | great | = | 0.8576 | 45 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen602_12 | 10 |  | planet | high | very_low | = | 0.9332 | 45 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| deer | 10 | y | our_home | average | good | = | 0.7996 | 75 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |
| shitDuende | 25 | y | planet | average | good | = | 0.4019 | 15 |  |  |  | [-1,6] [18,-1] | s_clear/n_low/n_noisy/n_clear |  |
| ufo_0 | 5 | y | planet | average | good | = | 0.4212 | 60 |  |  | [7,-1] | [-1,6] [18,-1] | n_raw/n_low/i_noisy/s_clear |  |
| curiosity | 10 | y | planet | very_high | very_high | = | 0.7952 | 60 | y |  | [14,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| asteroidXS | 100 |  | unknown | below_avg | very_low | = | 0.7684 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| asteroidS | 100 |  | unknown | below_avg | very_low | = | 0.9368 | 30 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| asteroidM | 100 |  | unknown | high | very_low | = | 0.7964 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| asteroidL | 100 |  | unknown | low | very_low | = | 0.8168 | 60 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| asteroidXL | 100 |  | unknown | above_avg | very_low | = | 0.8968 | 75 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| asteroidXXL | 100 |  | unknown | very_low | very_low | = | 1.2492 | 75 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| coffin | 10 | y | planet | very_high | very_high | = | 0.6001 | 75 | y |  | [14,-1] | [-1,6] [18,-1] | s_clear/s_clear/s_clear/s_clear |  |
| planetExp | 10 |  | exoplanet | below_avg | low | = | 0.5545 | 75 | y |  |  |  | i_clear/i_clear/i_clear/i_clear |  |
| comet | 20 |  | asteroid | average | low | = | 0.6386 | 60 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |
| process | 5 | y | planet | average | good | = | 0.5055 | 60 |  |  | [14,-1] | [-1,1] [18,-1] | n_raw/n_low/i_noisy/s_clear |  |
| shortArirTp | 200 | y | planet | low | unknown | = | 0.9376 | 75 | y |  | [30,-1] |  | s_clear/s_clear/s_clear/s_clear |  |
| looker_bathroom | 5 | y | neutron_star | very_high | very_high | = | 0.2655 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | n_raw/n_low/n_noisy/n_clear |  |
| looker_basement | 5 | y | neutron_star | very_high | very_high | = | 0.2655 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | n_raw/n_low/n_noisy/n_clear |  |
| looker_gener | 5 | y | neutron_star | very_high | very_high | = | 0.2655 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | n_raw/n_low/n_noisy/n_clear |  |
| looker_forest | 5 | y | neutron_star | very_high | very_high | = | 0.2655 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | n_raw/n_low/n_noisy/n_clear |  |
| looker_stone | 5 | y | neutron_star | very_high | very_high | = | 0.2655 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | n_raw/n_low/n_noisy/n_clear |  |
| looker_entrance | 5 | y | neutron_star | very_high | very_high | = | 0.2655 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | n_raw/n_low/n_noisy/n_clear |  |
| nolisten | 50 | y | neutron_star | below_avg | low | = | 0.6992 | 75 |  |  | [20,-1] | [-1,6] [18,-1] | n_raw/n_low/n_noisy/i_clear |  |
| bcpu | 25 | y | planet | low | high | = | 0.6517 | 75 |  |  | [25,-1] | [-1,6] [18,-1] | s_clear/s_clear/s_clear/s_clear |  |
| sigGen7_1 | 10 | y | planet | very_high | very_high | = | 1.022 | 60 | y |  | [22,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen7_2 | 10 | y | planet | very_low | great | = | 0.7952 | 60 | y |  | [22,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen7_3 | 10 | y | neutron_star | below_avg | very_high | = | 0.7552 | 45 | y |  | [22,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen7_4 | 10 | y | neutron_star | very_high | high | = | 0.6488 | 45 | y |  | [22,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_5 | 10 | y | dwarf_planet | average | normal | = | 1.2132 | 60 | y |  | [22,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_6 | 10 | y | dwarf_planet | very_high | very_high | = | 0.7108 | 45 | y |  | [26,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen7_7 | 10 | y | our_home | unknown | unknown | = | 0.8352 | 45 | y |  | [26,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_8 | 10 | y | comet | unknown | unknown | = | 0.9196 | 60 | y |  | [26,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_9 | 10 | y | neutron_star | very_high | very_high | = | 1.1289 | 75 | y |  | [26,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_10 | 10 | y | neutron_star | very_high | very_high | = | 0.6308 | 60 | y |  | [26,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_11 | 10 | y | neutron_star | very_high | high | = | 0.4352 | 75 | y |  | [30,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_12 | 10 | y | neutron_star | very_high | very_high | = | 0.6976 | 45 | y |  | [30,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_13 | 10 | y | neutron_star | very_high | very_high | = | 0.8176 | 30 | y |  | [30,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen7_14 | 10 | y | exoplanet | very_high | very_high | = | 0.7376 | 60 | y |  | [30,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen7_15 | 10 | y | exoplanet | average | good | = | 0.5596 | 45 | y |  | [30,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen7_16 | 10 | y | unknown | very_high | very_high | = | 1.0308 | 75 | y |  | [32,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_17 | 10 | y | unknown | low | very_high | = | 0.942 | 45 | y |  | [32,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen7_18 | 10 | y | unknown | very_high | very_high | = | 1.0132 | 60 | y |  | [32,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen7_19 | 10 | y | our_home | low | low | = | 0.662 | 45 | y |  | [32,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| tardis | 5 |  | planet | average | good | = | 0.7299 | 75 | y |  | [7,-1] | [-1,6] [18,-1] | i_clear/i_clear/i_clear/i_clear |  |
| ovalius | 10 |  | planet | low | great | = | 0.7464 | 45 |  |  | [20,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| mreows | 10 | y | planet | average | good | = | 1.6796 | 60 |  |  | [15,-1] |  | s_clear/s_clear/s_clear/s_clear |  |
| corpse2 | 25 | y | our_home | very_high | very_high | = | 2.2796 | 60 |  |  | [15,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sighisser | 25 | y | planet | below_avg | very_high | = | 1.9244 | 60 |  |  | [20,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_1 | 10 | y | our_home | low | low | = | 0.662 | 45 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen8_2 | 10 | y | our_home | low | low | = | 1.12 | 75 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen8_3 | 10 | y | our_home | low | low | = | 0.9908 | 60 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen8_4 | 10 | y | our_home | low | low | = | 0.8488 | 45 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_5 | 10 | y | our_home | low | low | = | 0.4844 | 60 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen8_6 | 10 | y | our_home | low | low | = | 1.0176 | 75 |  |  | [14,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen8_7 | 10 | y | our_home | low | low | = | 1.302 | 45 |  |  | [14,-1] |  | n_raw/n_low/i_noisy/emptyBox |  |
| sigGen8_8 | 10 | y | our_home | low | low | = | 0.8264 | 45 |  |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_9 | 10 | y | our_home | low | low | = | 0.662 | 75 |  |  | [14,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen8_10 | 10 | y | our_home | low | low | = | 0.9552 | 45 |  |  | [14,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_11 | 10 | y | our_home | low | low | = | 1.19655 | 75 |  |  | [21,-1] |  | n_raw/n_low/i_noisy/emptyBox |  |
| sigGen8_12 | 10 | y | our_home | low | low | = | 0.9249 | 75 |  |  | [21,-1] |  | n_raw/n_low/i_noisy/emptyBox |  |
| sigGen8_13 | 10 | y | our_home | low | low | = | 0.8532 | 75 |  |  | [21,-1] |  | n_raw/n_low/i_noisy/s_clear |  |
| sigGen8_14 | 10 | y | our_home | low | low | = | 0.6966 | 75 |  |  | [21,-1] |  | n_raw/n_low/i_noisy/emptyBox |  |
| sigGen8_15 | 10 | y | our_home | low | low | = | 0.9249 | 60 |  |  | [21,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_16 | 10 | y | our_home | low | low | = | 0.822 | 60 |  |  | [28,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_17 | 10 | y | our_home | low | low | = | 1.06155 | 60 |  |  | [28,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_18 | 10 | y | our_home | low | low | = | 1.10655 | 45 |  |  | [28,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_19 | 10 | y | our_home | low | low | = | 0.77325 | 60 |  |  | [28,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| sigGen8_20 | 10 | y | our_home | low | low | = | 0.9196 | 75 |  |  | [28,-1] |  | n_raw/n_low/i_noisy/emptyBox |  |
| sigGen8_21 | 10 | y | our_home | low | low | = | 1.0088 | 60 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |
| echoecho | 10 |  | planet | low | good | = | 0.8576 | 60 |  |  |  |  | i_clear/i_clear/i_clear/i_clear |  |
| trifo | 10 | y | neutron_star | very_high | very_high | = | 2.0532 | 45 | y |  | [15,-1] | [15,23] | s_clear/s_clear/s_clear/s_clear |  |
| robospeak | 10 |  | neutron_star | below_avg | low | = | 1.7244 | 75 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |
| bassechos | 10 |  | planet | unknown | great | = | 1.582 | 45 |  |  |  |  | n_raw/n_low/i_noisy/i_clear |  |
| umfer | 10 |  | exoplanet | very_low | good | = | 1.382 | 45 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |
| poker | 10 |  | exoplanet | high | low | = | 1.7288 | 45 |  |  |  |  | n_raw/n_low/i_noisy/i_clear |  |
| lonelyOne | 10 |  | neutron_star | low | great | = | 1.1108 | 60 |  |  |  |  | n_raw/n_low/i_noisy/i_clear |  |
| echoticker | 10 |  | neutron_star | average | good | lonelyOne | 1.1108 | 60 |  |  |  |  | n_raw/n_low/i_noisy/i_clear |  |
| ker | 8 | y | neutron_star | very_high | very_high | = | 7.4444 | 75 |  |  | [14,-1] |  | none/none/none/none |  |
| reve | 10 |  | asteroid | below_avg | great | = | 1.0008 | 75 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/i_clear |  |
| a33 | 10 |  | planet | average | good | = | 1.05627 | 75 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |
| prtr | 10 |  | planet | average | good | = | 1.0448 | 75 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |
| planeteater | 8 | y | exoplanet | low | good | = | 4.7419 | 75 |  |  | [7,-1] |  | n_raw/n_low/i_noisy/s_clear |  |

### list_signals rows not reachable from the sky

These 64 `list_signals` rows are reachable only through `forceObjects` (story triggers), the tutorial (`marsTut`), or the remapped `list_objects` names above:

| signal row | size | price | uniq | funny | days | hours | responses r/l/n/c | special (prio) | properties |
|---|---|---|---|---|---|---|---|---|---|
| test | 0.816 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| test_0 | 0.992 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| ft | 0.8 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| wh | 4.741 | 45 |  |  |  |  | special/special/special/special | dr_ena:wormhole (10) |  |
| neutron_1 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| neutron_2 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| neutron_3 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| neutron_4 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| neutron_5 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| neutron_6 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| neutron_7 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| neutron_8 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| whited_1 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| whited_2 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| whited_3 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| whited_4 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| whited_5 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| whited_6 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| whited_7 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| cringComp | 2.3799 | 45 |  |  |  |  | special/special/special/special | dr_max:arirImage (10) |  |
| arirstalk | 0.9229 | 45 |  |  |  |  | n_raw/n_low/i_noisy/special | dr_ler:arirTalk (10) |  |
| arirMsg | 3.3927 | 45 |  |  |  |  | n_raw/n_low/i_noisy/special |  |  |
| dngdh | 8.5122 | 15 |  |  |  |  | special/special/special/special |  |  |
| peace | 1.3471 | 75 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |  |
| alk | 2.0301 | 75 | y |  | [10,-1] |  | n_raw/n_low/i_noisy/i_clear |  |  |
| seeker | 0.9931 | 60 | y |  | [1,-1] |  | n_raw/n_low/i_noisy/i_clear |  |  |
| skeleton | 0.666 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| meatball | 1.337 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| spectrTest | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| spectrTest_0 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| spectrTest_1 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| oumuamua | 1.9831 | 60 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |  |
| arirSat_d | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| arirSat_0 | 0.2833 | 60 | y |  |  |  | special/special/special/special |  |  |
| cbtsts | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| rollerer | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| rolle2 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| rir1 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| poper | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| poper2 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| poper3 | 0.9376 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| arirSat_1 | 0.2977 | 60 | y |  |  |  | special/special/special/special |  |  |
| arirSat_2 | 0.5212 | 60 | y |  |  |  | special/special/special/special |  |  |
| camtest_0 | 0 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| camtest_1 | 0 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| specialTest | 1 | 45 | y |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| daySpwnTst_0 | 1 | 45 |  |  | [2,2] |  | n_raw/n_low/n_noisy/n_clear |  |  |
| daySpwnTst_1 | 1 | 45 |  |  | [4,6] |  | n_raw/n_low/n_noisy/n_clear |  |  |
| daySpwnTst_2 | 1 | 45 |  |  |  | [12,23] | n_raw/n_low/n_noisy/n_clear |  |  |
| daySpwnTst_3 | 1 | 45 |  |  | [5,-1] |  | n_raw/n_low/n_noisy/n_clear |  |  |
| daySpwnTst_4 | 1 | 45 |  |  | [-1,5] |  | n_raw/n_low/n_noisy/n_clear |  |  |
| looker_sky | 0.1242 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | special/special/special/special |  |  |
| looker_window | 0.1634 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | special/special/special/special |  |  |
| looker_vent | 0.1361 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | special/special/special/special |  |  |
| looker_locker | 0.1537 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | special/special/special/special |  |  |
| looker_behind | 0.2655 | 15 |  |  | [20,-1] | [-1,6] [18,-1] | special/special/special/special |  |  |
| funny | 1024 | 15 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| piramid | 0.3244 | 60 |  |  |  |  | s_clear/s_clear/s_clear/s_clear |  |  |
| expData | 0 | enum_MAX |  |  |  |  | special/special/special/special |  |  |
| echoticker | 1.5652 | 45 |  |  |  |  | n_raw/n_low/i_noisy/s_clear |  |  |
| frequencyTest2 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| frequencyTest2_0 | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| pugFusedTest | 1 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |
| marsTut | 0.8765 | 45 |  |  |  |  | n_raw/n_low/n_noisy/n_clear |  |  |

### list_objects rows not in the weighted list

| list_objects row | signalName | type | freq | quality | mesh/asActor |
|---|---|---|---|---|---|
| test | test | planet | low | great | planet |
| test_0 | test_0 | planet | very_low | great | MatineeCam_SM |
| ft | ft | neutron_star | very_high | very_high | SM_Cube_02 |
| wh | wh | white_dwarf | very_high | very_high | whStab |
| callisto | callisto | our_home | below_avg | great | callisto |
| whiteDwarf_1 | whited_1 | red_dwarf | very_high | very_high | star_whiteDwarf |
| whiteDwarf_2 | whited_2 | red_dwarf | very_high | very_high | star_whiteDwarf |
| whiteDwarf_3 | whited_3 | red_dwarf | very_high | very_high | star_whiteDwarf |
| whiteDwarf_4 | whited_4 | red_dwarf | very_high | very_high | star_whiteDwarf |
| whiteDwarf_5 | whited_5 | red_dwarf | very_high | very_high | star_whiteDwarf |
| whiteDwarf_6 | whited_6 | red_dwarf | very_high | very_high | star_whiteDwarf |
| whiteDwarf_7 | whited_7 | red_dwarf | very_high | very_high | star_whiteDwarf |
| neutron_1 | neutron_1 | red_giant | very_high | very_high | star_neutronStar |
| neutron_2 | neutron_2 | red_giant | very_high | very_high | star_neutronStar |
| neutron_3 | neutron_3 | red_giant | very_high | very_high | star_neutronStar |
| neutron_4 | neutron_4 | red_giant | very_high | very_high | star_neutronStar |
| neutron_5 | neutron_5 | red_giant | very_high | very_high | star_neutronStar |
| neutron_6 | neutron_6 | red_giant | very_high | very_high | star_neutronStar |
| neutron_7 | neutron_7 | red_giant | very_high | very_high | star_neutronStar |
| neutron_8 | neutron_8 | red_giant | very_high | very_high | star_neutronStar |
| arirstalk | arirstalk | planet | average | unknown | 2arirsships |
| arirMsg | arirMsg | planet | average | unknown | 2arirsships |
| cringComp | cringComp | planet | average | great | 2arirsships |
| peace | peace | planet | very_high | very_high | 1arirship |
| alk | alk | planet | very_high | very_high | invis |
| seeker | seeker | planet | very_high | very_high | invis |
| skeleton | skeleton | spooky | very_high | very_high | invis |
| meatball | meatball | neutron_star | very_high | very_high | meatball_planet |
| oumuamua | oumuamua | unknown | low | very_low | oumuamua |
| arirSat_d | arirSat_0 | planet | low | good | arirSatellite |
| arirSat_0 | arirSat_0 | planet | average | good | arirSatellite |
| arirSat_1 | arirSat_1 | planet | average | good | arirSatellite |
| arirSat_2 | arirSat_2 | planet | average | good | arirSatellite |
| camtest_0 | camtest_0 | neutron_star | very_high | very_high | pumpkin |
| camtest_1 | camtest_1 | neutron_star | very_high | very_high | pumpkin |
| specialTest | specialTest | our_home | below_avg | very_low | barrel_lowpoly |
| daySpwnTst_0 | daySpwnTst_0 | neutron_star | very_high | very_high | 1arirship |
| daySpwnTst_1 | daySpwnTst_0 | neutron_star | very_high | very_high | 1arirship |
| daySpwnTst_2 | daySpwnTst_0 | neutron_star | very_high | very_high | 1arirship |
| daySpwnTst_3 | daySpwnTst_0 | neutron_star | very_high | very_high | 1arirship |
| daySpwnTst_4 | daySpwnTst_0 | neutron_star | very_high | very_high | 1arirship |
| looker_sky | looker_sky | neutron_star | very_high | very_high | pumpkin |
| looker_window | looker_window | neutron_star | very_high | very_high | pumpkin |
| looker_vent | looker_vent | neutron_star | very_high | very_high | pumpkin |
| looker_locker | looker_locker | neutron_star | very_high | very_high | invis |
| looker_behind | looker_behind | neutron_star | very_high | very_high | pumpkin |
| piramid | piramid | planet | average | good | piramidhead_funnypunch |
| marsTut | marsTut | our_home | low | great | planet_mars |

## Sky spawning

`objects/spaceRenderer`:

```text
BeginPlay:                                           # ubergraph@971
    wait until gamemode valid; Delay 1.0 s
    atlas = gamemode.analogPanels.widget; coordinatesUI = atlas.ui_coordinates
    spawnSignal()                                    # ubergraph@15 -> 4251

spawnSignal:                                         # ubergraph@3819
    SetTimer(spawnSignal, RandomFloatInRange(20, 60), loop=false)
    if GlobalTimeDilation <= 1:
        (w, h) = coordinatesUI.getAreaSize()         # canvas_spaceSigns size = (11840, 5920)
        addSignal(Vector(RandomFloatInRange(0, w), RandomFloatInRange(0, h), 0))
        # note: Y is drawn before X (offsets 4092, 4134)

addSignal(v):                                        # addSignal@0
    sig = struct_signal_spawn{ v.xy, type 0, strength, frequency, spreads, polarity, objectName }   # draws above
    if GameInstance.gamemode == tutorial: sig.frequency = 750; sig.polarity = 180
    signals.add(sig)
    w = new ui_signal; w.direction = RandomBool(); w.maxLifetime = RandomFloatInRange(120, 240)
    w.coordinates = v.xy; position = v.xy; render scale = strength
    signals_a.add(w)

Tick(dt):                                            # ubergraph@3622, only when time dilation <= 1
    for w in signals_a: w.reduceLifetime(dt)         # alpha -= dt/lifetime (alpha starts 1.0)
                                                     # alpha <= 0 → spaceRenderer.deleteSignal(w)
    cursor motion (below)

deleteSignal(w): i = signals_a.find(w); signals.removeAt(i); signals_a.removeAt(i); w.RemoveFromParent()
```

The construction script `generate()` rebuilds widgets for any `signals` already present. Sky signals are not in the save (**inferred**: `signals` is not referenced by `saveObjects`/`saveSlot`), so the sky starts empty on load.

### Weighted pick

`lib.getWeightedObject` calls `gamemode.getWeightedObject`:

```text
getWeightedObject():
    w = regenWeights()
    i = weightedRandomV2(w)                   # native, see docs/cave-generator.md ("Row selection")
    sel = saveSlot.catchedSignals[i]
    return gamemode == tutorial ? 'marsTut' : sel

regenWeights():                               # mainGamemode.regenWeights
    (hour, minute, day) = daynightCycle.timeZ (X, Y, Z)
    clear br_weights, saveSlot.catchedSignals   # catchedSignals is reused as the candidate list
    ws = []
    for name in allObjectsNames:              # list_weightedObject row names, table order
        if name in saveSlot.specials: continue                 # a unique signal already caught
        b = signalData_default[signalNames_default.find(name)] # -1 → default struct (no intervals)
        if b.dayIntervals not empty:
            if not any((p.Y < 0 or day <= p.Y) and (p.X < 0 or day >= p.X)): continue
        if b.hourIntervals not empty:
            if not any(hour >= p.X and hour <= p.Y): continue  # no −1 handling (quirk)
        if b.isFunny and not lib.isFunny(): continue           # editor → true; else gameRules.funnySetting
        catchedSignals.add(name)
        ws.add(allObjectsWeights[allObjectsNames.find(name)])
    return ws
```

`allObjectsNames`/`allObjectsWeights` are built once at game mode begin play (ubergraph@42039). The weight is `chance`, or `Temp_float_Variable` (never assigned, so 0.0) when `gamemode == ambient && removeInAmbient`. `signalNames_default`/`signalData_default`/`signalUniques` are built from `list_signals` at ubergraph@28206. Each row's `objectData` is replaced by `{displayName "none", signalName = rowKey, …, rotation_1 = (0,10,0), type/freq/quality 0}`.

## Coordinates console (finding a signal)

### Cursor, view and triangle

These are the `ui_coordinates` fields and constants the loop reads:

* Area (`canvas_spaceSigns` slot size) is 11840 × 5920. The default `viewCoordinate` is (5920, 2960).
* `coordinate_0..2` are the three coordinate-radar vertices. On construct they are set to `viewCoordinate + rotate((100,0), 0/120/240°)`.
* `selected` starts at 3. Values 0?2 steer one coordinate radar vertex and 3 steers the view. Left Alt cycles `(selected+1) % 4`, plays `buttonlong4` and `newdesk_panelCoord_pingChangeCursor`, and logs `CURSOR MODE: [0/1/2/view]`. Entering explore mode sets `viewCoordinate` to the incircle centre. `setCoordinateLocation@142` writes the view coordinate on every movement update, even when also writing a vertex.
* Defaults from `list_keybinds` and the atlas handler are W/A/S/D to steer, Left Alt to change cursor, 1/2/3 to bring a radar, Left Shift for quick scan and Enter for a normal ping. **The port differs on purpose (2026-12-02):** 1/2/3 select vertex 0/1/2 and Ctrl+1/2/3 bring it. The original has no direct-select key. Press E on `button_coords` to focus the screen. The physical select buttons call `changeCursor` directly and can select a broken vertex so the operator can recover with the other buttons.
* The sky display clips the moving sky canvas under a reticle and shows three vertex crosshairs, edges, centre spokes and direction/distance readouts. The active crosshair has opacity 0.9 and the others 0.25. Module 31 reveals the persistent triangle visualiser. The ping uses per-edge outer and inner material parameters and a separate incircle wave material.
* Returns are visible before scanning. `spaceRenderer.addSignal@896?1720` creates one `ui_signal` centred at its sky point and scales it by signal strength. Its `mat_pingWave_time` gets the winding bit (`dir`), random phase, `pingSpeed = lifetime/180` and remaining life fraction. `ui_signal.reduceLifetime` removes the mark at expiry. The final shader pattern was not reconstructed from the cooked material.
* Each frame `updMainCursor` slides the on-screen vertex widgets toward `coordinate_i` at `coordRadarsSpeed` px/s (`Vector2DInterpTo_Constant`). `coordsInPlace` = all three within 0.1 px.

`updCursorLocations` recomputes:

```text
coordinate_middle = midpoint of ClosestPointsOfLineSegments of two angle-bisector segments (±5000 px)
                    from vertex 1 and vertex 0                          # ≈ incentre
line_0 = |c0-c1|, line_1 = |c1-c2|, line_2 = |c2-c0|; s = (sum)/2
innerCircleRadius r = sqrt(s(s-line_0)(s-line_1)(s-line_2)) / s       # inradius (Heron)
canPing  = line_0 <= 740 && line_1 <= 740 && line_2 <= 740 && r > 1 && coordsInPlace
direction = Cross2D(normalize(c0-c1), normalize(c0-c2)) > 0            # triangle winding
canvas_pingCenter.position = coordinate_middle
pingDishes[i].setRot(c_i.x / areaW * 360)                              # tower visual azimuth
```

Cursor motion is in the `spaceRenderer` tick (ubergraph@518..2890, 4256):

```text
movementSpeed   = lerp(2, 4,   (upg_coordMovementSpeed/16)^2)
coordinateDrift = lerp(0.4, 4, (upg_coordDrift/16)^2)            # CDO 0.5 before the first upgrade event
coordRadarsSpeed= lerp(600, 1200, (upg_coordRadarSpeed/16)^2)    # widget CDO 300
maxVel = dt * 150 * movementSpeed * (exploreMode ? 2 : 1)
dir = normalize((right - left), (down - up))                      # coord_* keys; widget Y grows downward
vel = anyKey ? maxVel : 0
movement = ClampAxes2D(Vector2DInterpTo(movement, dir*vel, dt, coordinateDrift), -maxVel, maxVel)
coordinatesUI.setCoordinateLocation(getCursorLocation() + movement)   # moves c[selected] or the view
```

The key and ping handlers are in `ui_consolesAtlas.OnKeyDown`. All keys are ignored while `coord_isPing` is set or the coords console is unpowered (`active_coords`). The keyboard path first plays the keypress and checks `isCoordinateWorking(-1)`: if the selected vertex's tower `isBroken`, the handler logs "Coordinate radar communication error." and does nothing.

### Ping (key `coord_ping`)

```text
if any coordinateRadars[0..2].isBroken:           log 'Coordinate radar error.'; stop
if activeDishes contains true:                    log 'Error code [1] Satellites are active'; stop
if !ui_coordinates.canPing:                       log 'Sensor error: invalid area or offset radar'; stop
log 'Pinging...'; coord_isPing = true; clear the four movement inputs; outer = inner = ping = 0; coord_pingStage = 0

each console tick (process_coords → ubergraph@80105) while coord_isPing:
    L    = lerp(1, 4, (upg_coordPingSpeed/16)^2)
    rate = dt * (L / (r/100 + 1)) / 5
    stage 0: outer = clamp(outer + rate*1, 0, 1); outer == 1 → stage 1
    stage 1: inner = clamp(inner + rate*2, 0, 1); inner == 1 → stage 2
    stage 2: ping  = clamp(ping  + rate*3, 0, 1); ping  == 1 → stage 3 → gather (ubergraph@79143)
```

The ping lasts `5·(r/100+1)/L · (1 + 1/2 + 1/3)` s. For r = 100 px with no upgrade that is ≈ 18.3 s. The ping does not cost cooldown. The screen log updates with `AREA SCAN`, `APPROXIMATION` and `ANALYSIS` progress bars, and independently shows `CDOWN` while cooldown is positive. The ping starts with `newdesk_panelCoord_pingStart` and the background loop. Each stage transition plays `newdesk_panelCoord_stageChange`, then the loop stops and success or failure plays its corresponding sound. The active-dish rejection plays `buttonshort14`. These messages go to the coordinates CRT log, which retains 1,000 characters.

The quick scan (key `coord_quickScan` → `analogDScreenTest.useSearch`, ubergraph@83010) has its own rules:

* If `coord_cooldown > 0` it logs "Cooldown error" and stops.
* Otherwise it plays `newdesk_beepLong1`, calls `spawnDirs()`, logs `Initializing quick scan...`, sets a full cooldown and gathers **immediately**. Cooldown rejection plays `newdesk_beep4`.
* `spawnDirs@234?875` takes a one-time snapshot of every live `ui_signal` widget's sky point and life fraction into a `ui_coordArrow`. Each 512 ? 512 widget is placed at (?256, ?256) in the centred overlay. In `ui_coordArrow`, `a` starts at 3, falls by dt, supplies image opacity and removes the widget at zero. The arrow's image points toward the snapshot target and updates against the current view position each tick. It uses HSV red-to-green tint by the captured life fraction and scales by `clamp(distance/1000, 0.5, 2)`. The distance label remains upright and uses the inverse scale. The overlay survives a return being caught or expiring after the scan.
* It skips the canPing and active-dish checks.
* `coord_maxCooldown = getMaxCooldown() = lerp(30, 5, (upg_coordCooldown/16)^2)` s. The cooldown decreases by dt each tick, clamped at 0.

`movePointToCursor(i)` checks the destination radar and shared cooldown. The raw `EX_Let@267` uses the **function argument** `selected` as its destination switch (0 ? `coordinate_0`, 1 ? `coordinate_1`, 2 ? `coordinate_2`), and its expression is exactly `@viewCoordinate`. It writes the target, then starts half a cooldown, logs `Initiating automatic radar positioning...` and plays `newdesk_beepLong1`. It leaves the current selection in place. The keyboard wrapper adds its own check of the currently selected radar. `isntaCatchSignal` is a debug bypass that sets `coordinate_middle` from the view and uses the skip-check branch.

### What the screen draws (`ui_coordinates`, checked against the real game on 2026-12-02)

Frames of the real game are in `build/verification/coord-real/` (`real-ping-stages.png`, `real-ping-zoom.png`, `real-quick-zoom.png`).

* The desk writes `coord_ping_outer`, `coord_ping_inner` and `coord_ping_ping` (each 0..1) into the scalar `alpha` of three material sets every tick: `dynmat_linesEdges` (`img_edge_0..2`), `dynmat_linesInner` (`img_edgeC_0..2`) and `dynmat_ping` (`image_ping`). `mat_triangleCoord` is masked: only the part of the line with u < alpha is drawn, starting at the line's own vertex. With all three at 0 nothing of the triangle is visible. The figure therefore exists only during a ping and its one-second result hold.
* Sides (`img_edge_i`, 8 px thick) run from vertex i to vertex i+1. Their colour is `HSV(lerp(hue_A, hue_B, u), 1, 1)`. On screen the ramp ends at the secondary colour: red→yellow, green→cyan, blue→magenta.
* Spokes (`img_edgeC_i`, 4 px thick) run from vertex i to the incircle centre and fade from the vertex colour to white (`saturation_B` 0).
* The wave is `image_ping` (`mat_pingWave`, RenderOpacity 0.5) inside `canvas_pingCenter`, which is scaled by `innerCircleRadius`. It is a thin white circle that grows from the centre to the incircle.
* `setCursorOpacity` sets every crosshair's colour alpha to 0.25 and the selected one back to 1, on top of RenderOpacity 0.2. A vertex crosshair is nearly invisible unless selected. Nothing is scaled on selection.
* The `coord` canvas is fixed at the centre of the screen: the yellow bracket (`img_crosshair_3`, 50 px), the three pointer arrows (`tex_triangle`, 15×20 at 25 px) and the distance labels at 80 px. The sky slides under it so that the selected cursor is at the centre.
* The sky is one grey image (`mattT_space`, one channel of `textures/ui/space2`) over the whole 11840×5920 canvas. The grid measured on the real screen has square major cells of about 538 px (22 × 11), each split in ten.
* Quick-scan arrows are `ui_coordArrow` widgets at the view cursor: a `tex_triangle` wedge 8×100 px that lies 46..146 px out and points at the signal, and the distance at 180 px with digit grouping ("5,848"). The wedge is scaled by `clamp(distance / 1000, 0.5, 2)` and the text is scaled back. Colour is `LinearColorLerpUsingHSV(red, green, life)`. The widget fades its image over its last second and removes itself.

### Gather (`spaceRenderer.gatherSignal`)

```text
gatherSignal():
    atLeastOne = false
    for i, s in signals:                                  # insertion order, first hit wins
        rs   = s.strength * 50                            # signal circle radius (px)
        d    = Distance2D(s.coordinates.xy, canvas_pingCenter.position)
        (_, f) = areaOfCirclesIntersection_distance(rs, ui.innerCircleRadius, d)   # native, below
        prob = f ^ lerp(2, 1/3, triangleLevel)            # triangleLevel = (upg_triangleProb/16)^2
        hit  = RandomBoolWithWeight(prob)
        if prob > 0: log "Signal success/failure||Probability: x.xx%"; atLeastOne = true
        if hit:
            if saveSlot.forceObjects not empty: s.objectName = forceObjects[0]
            stats.signals_found += 1
            return (true, i, s, dir = signals_a[i].direction, element = signals_a[i], radiusCheck = true, caughtAtLeastOne=false)
    return (false, 0, default spawn, false, null, radiusCheck=false, caughtAtLeastOne=atLeastOne)
```

Native `/Script/VotV.bpCodeLib.areaOfCirclesIntersection_distance(r1, r2, d, out area, out percent)`. Reflection table RVA `0x3BF5400` → thunk `0x1129110` → implementation `0x111DEA0`. Constants π at `0x3A17338`, 1.0 at `0x3A17330`, 0.5 at `0x3A1732C`:

```text
A1 = π r1², A2 = π r2²
if !(d > r2 - r1) and (r2 - r1) > 0:  area = A1, percent = 1           # circle 1 inside 2
elif !(d > r1 - r2) and (r1 - r2) > 0: area = A2, percent = A2 / A1    # circle 2 inside 1
elif r1 + r2 >= d:
    a1 = acos((d² + r1² - r2²) / (2 r1 d)); a2 = acos((d² + r2² - r1²) / (2 r2 d))
    area = a1 r1² - 0.5 r1² sin(2 a1) + a2 r2² - 0.5 r2² sin(2 a2); percent = area / A1
else: area = 0, percent = 0
```

The calls at `0x1439591A9` and `0x14395914F` are **inferred** to be `acosf` and `sinf`. With r1 = r2 and d = 0, both inside tests fail and the lens branch divides by zero (NaN). In practice d = 0 is unlikely.

Result handling (`analogDScreenTest` ubergraph@79143, 9124):

```text
(ok, idx, data, dir, element, radiusCheck, caughtAtLeastOne) = gatherSignal()
if ok:
    coord_signalData = data
    if data.objectName == None:                       log 'Error [3] Invalid object'; fail
    elif dir != ui.direction and !has(module 30):     log 'Error [4] Triangulation rotation error'; fail
    elif !radiusCheck:                                log 'Error [5] Signal stronger than the sensor…'; fail   # unreachable
    else:
        spaceRenderer.deleteSignal(element)
        log 'Successful ping. Initializing satellite rotation...'
        (az, el) = normCoords()                        # (view.x/11840*360, view.y/5920*90)  ← the VIEW, not the signal
        v = spaceRenderer.getCoords(az, el)            # (1,0,0) yaw az about Z, then elevated el
        for dish in dishs: dish.startMovingTo(v * 100000 + (0,0,3000))
        DL_signalDownloadData = empty; DL_SignalDownloadDLData = empty
else if caughtAtLeastOne: log 'Error [6] Ping failed, inner circle too small'  # positive overlap, every roll failed
else:                     log 'Error [2] Ping failed, no signal in the local area'
fail → ping-failed sound.
After 1.0 s (Delay → ubergraph@5069): coord_isPing = false, outer=inner=ping=0, coord_pingStage = 0
```

`getCoords(az, el)` returns `RotateAngleAxis(RotateAngleAxis((1,0,0), az, Z), el, Cross(that, Z))`, which is a unit vector at azimuth `az` and elevation `+el`.

## Dishes

### Motion (`objects/dish`)

CDO values: `calibration 1.0`, `losePrec true`, `maxSpeedRange (4.5, 5.5)`, `randrot true`, `lookAt (2000,2000,5000)`. With `randrot` set, begin play randomises yaw 0..360 and the elevation-axis roll 90..135.

```text
startMovingTo(rel):                               # world target = rel + actor location
    if isMoving: return
    C_offset = 1 - calibration                    # stored, no reader found
    lookAt = rel + location; startMove()

startMove:                                        # ubergraph@6283 → 2994
    isMoving = true
    maxSpeed  = RandomFloatInRange(4.5, 5.5)      # deg/s
    activeDishes[dishs.find(self)] = true
    calibLose = RandomFloatInRange(0.5, 1.5)
    Delay RandomFloatInRange(1, 12) s; start hum; isRotate = true
    Delay RandomFloatInRange(2, 4) s; movePow()   # speed = lerp(0.1, maxSpeed, Timeline_0) ramp; init speed 0.01, then the 0?1 linear track over 3 s
    look = Rotator(lookAt - axis_Y.location)
    rot_B = Compose(Rotator(pitch = lerp(20, 90, look.pitch/90), yaw = look.yaw), yaw +90)
    loop every frame (Delay 0) while isMoving:
        if isRotate:
            axis 0: axis_Z.relativeYaw  → RInterpTo_Constant(…, rot_B.yaw,   dt, speed)
            axis 1: axis_Y.relativeRoll → RInterpTo_Constant(…, rot_B.pitch, dt, speed)
            if within 1 degree:
                axis 0 → isRotate=false, axis=1, Delay RandomFloatInRange(1.5, 3), movePow(), isRotate=true
                axis 1 → axis=0, isRotate=false, isMoving=false, turnoff timeline →
                         Delay 1.0 → activeDishes[i] = false; gamemode.checkFordDishes()
            if losePrec:                         # calibration loss happens only while rotating
                calibration = clamp(calibration - (dt/5) * rand^3 * calibLose, 0, 1)   # Ease(EaseIn, exp 3)

forever, every RandomFloatInRange(0.5, 2) s:      # ubergraph@3934
    if losePrec: losePrec = RandomBoolWithWeight(0.25)
```

`movePow@6405` starts the motor cue and replays the same 3 s ramp from the beginning on each axis. The yaw stop plays `satellite_moveStop` and stops the motor during the pause. The pitch stop plays it again and the `turnoff` line fades the two loops from 1 to 0 over 0.25 s. The final stop sound and the active-array clear follow 1 s later. `isMoving` goes false at pitch completion, before the active-array slot clears.

`gamemode.checkFordDishes` (ubergraph@60831): if no `activeDishes[]` entry is true, it broadcasts `dishesStop`, points `objectRenderer.cameraAxis`, and calls `spaceRenderer.signalFound()`, which runs `trigger_OnFound` if set. The download console binds `dishesStop` to `formDownload(0, -1)`.

Every 10 s (`CustomEvent_8` timer, ubergraph@31991), `gamemode.setPrec()` sets `analogPanels.DL_precMult = mean(dish.calibration for all dishs)`. Pointing accuracy is **not** an input to the download. Only calibration is. `dish.getDir() = |dot(Arrow1.fwd, Arrow.fwd)|` feeds only the status bars:

```text
eventUpdateDishStats: every 0.05 s, round-robin one slot: bar 'level' = 16 · getDir² · calibration²
                      status icon = isMoving ? redflare : greenflare
```

### Calibration sources and sinks

| Source | Effect |
| --- | --- |
| `ticker_dishUncalib` (story/infinite only) | tick interval `RandomFloatInRange(5,10) × [2.0, 1.2, 1.0, 0.8, 0.5][difficulty]` s; each tick a random dish gets `losePrec = true` |
| Dish rotation | loss above, only while `isMoving && isRotate && losePrec` |
| `ticker_disher` (story/infinite) | first after `RandomFloatInRange(1800, 3600)` s, re-armed; 5 % chance: if no dish is active, **all** dishes `startMovingTo(normalize(1,0,1)·100000 + (0,0,3000))` |
| `misc/lightningStrike` hitting a dish | `calibration = RandomFloatInRange(0, 0.1)` and `dish.server.breakServer()` |
| `prop_uncalibrator` (LMB) | `calibration = 0` |
| virus signal (see special signals) | every dish `calibration = RandomFloat()` |
| `tool_setDishCalibration` (sandbox tool) | sets `calibration` on the hit dish, `dishs[index]`, or the dish matching `name` |
| Terminal recalibration (`ui_console`) | `+dt/10` once, then `+dt/60` per frame until ≥ 1, then 1.0; about 60 s from 0. The command is in the computer-UI spec |

`trigger_breakDish` (story trigger) calls `dishs[index-1].server.breakServer()`.

`dish_Child` (dish_foxtrot) swaps in `NewBlueprint3` at hour 3 when the camera is more than 2000 uu away (**inferred**: a story/prank event, not loop logic).

## Download console

### Forming the download

```text
formDownload(decoded, polarity):                          # analogDScreenTest.formDownload
    row = list_objects[coord_signalData.objectName]; if missing: return
    DL_signalDownloadData = row
    objectRenderer.type = objectName; objectRenderer.init_objectRenderer(objectName)  # visual
    initDownloadSignal(coord_signalData.coordinates.xy, decoded, polarity)

initDownloadSignal(loc, decoded, polarity):
    d = signalToDynamic(nameToSignal(row.signalName))
    d.decoded = decoded
    d.polarity = tutorial ? 2 : (polarity < 0 ? RandomIntegerInRange(0, 2) : polarity)
    d.signalLocation = loc; d.object = d.signal = row.signalName
    d.frequency, d.quality, d.objectType = row.signal_frequency, row.signal_qualiy, row.objectType
    DL_SignalDownloadDLData = d
```

### Detector pass (`resDetec`)

This runs as a latent loop, `download_repeatPlay` → ubergraph@59711 → 3541:

```text
DL_duration = lerp(1, 1/3, (upg_scannerFr/16)^3)                  # seconds per step
DL_alpha += dt
if DL_alpha >= DL_duration:
    download_playSignall(): DL_alpha = 0; new detector frame:
        detectorMosaic = resDetec^0.5 ; resMultQuality = detectorMosaic / lerp(15, 3, (upg_detecQual/16)^2)
    if DL_signalDownloadData.mesh valid:
        if resDetec < 1:
            resDetec = clamp(resDetec + RandomFloatInRange(0.001, lerp(0.004, 0.02, (upg_scanner/16)^2)) * 0.9, 0, 1)
            if resDetec >= 1: buttonlong6 finish beep; canSaveSignal(); objectRenderer.signalObjectActor.fullyProcessed = true
    else: resDetec = 0
```

The detector progress sound is the quiet `newdesk_beep3`. With no upgrades a pass takes about 1/(0.0025·0.9) ≈ 444 steps × 1 s ≈ 7.4 min (**inferred** mean). The `looker_behind` signal forces `resDetec = 1`, `decoded = size`, and `autoSave()`.

### Filters

Per console tick, from `calculate_download` (ubergraph@70275 chain), skipped while the player is dreaming:

```text
rain = has(module 6) ? 0 : daynightCycle.rain
if activePoFilter: poFilterOffset += poFilterSpeed * dt
if activeFrFilter: FrFilterOffset += FrFilterSpeed * dt
FrFilterOffset += dt*RandomFloatInRange(-1,1) * RandomFloat()^3 * lerp(0.01, 10, rain)   # drift
poFilterOffset += dt*RandomFloatInRange(-1,1) * RandomFloat()^3 * lerp(0.01, 10, rain)
poFilterOffset %= 360 ; FrFilterOffset = clamp(FrFilterOffset, 0, 1000)
if DL_signalDownloadData.mesh valid:                    # else frData/poData keep their last values
    s = coord_signalData; e = lerp(20, 1, (upg_downloadFiltSize/16)^2)
    frData = clamp(((1000 - |s.frequency - FrFilterOffset|)/1000 - s.frequencySpread) / (1 - s.frequencySpread), 0, 1) ^ e
    match  = (DL.polarity == DL_PolarityDir) or has(module 4)
    poData = clamp(((cos(s.polarity - poFilterOffset) + 1)/2 - s.polaritySPread) / (1 - s.polaritySPread), 0, 1) ^ e * match
```

Controls (`addFilterParam(±1)` from mouse wheel on the hovered knob; `actionOptionIndex` buttons):

| Button | Effect |
| --- | --- |
| `button_downl_PF_spdAdd_1/5/15` | `poFilterSpeed += ±1/±5/±15`, clamp ±360 |
| `button_downl_FF_spdAdd_1/5/15` | `FrFilterSpeed += ±1/±10/±100`, clamp ±1000 (the "5" knob is ×10, the "15" knob ×100) |
| `button_downl_PF_toggle` / `FF_toggle` | toggle `DL_activePoFilter` / `DL_activeFrFilter` |
| `button_downl_pdir_toggle` | `DL_PolarityDir = (DL_PolarityDir + 1) % 3` |
| `button_downl_saveSig1` | save (below) |
| `button_downl_delSig` (behind `cap`, which must be opened) | `gamemode.deleteActiveSignal()`; tutorial: hint "no" |

### Download rate

This runs only while `DL_signalDownloadData.signalName != None && poData > 0 && frData > 0 && decoded < size` (ubergraph@68640, 66914):

```text
DL_downloading = frData^8 * poData^8
               * DL_downloadSpeed (0.01) * dt
               * (1 - clamp((RandomFloat() - 0.5) * DL_noiseScale (0.5), 0, 1))
               * DL_precMult^4                          # mean dish calibration
               * DL_downloadMultiplier (0.9)
               * qualityMult[DL_signalDownloadData.signal_qualiy]
               * resDetec
               * usesp_downl (0/1) * gamemode.powerUsage
               * (DL_ignoreServers ? 1 : serverEfficiency_downl^6)      # DL_ignoreServers default false
               * lerp(1, 4, (upg_downloadSpd/16)^2)
DL.decoded += DL_downloading                           # tutorial gate: both DL_tutorialspecial_* flags
if DL.decoded >= DL.size: canSaveSignal()               # canDL = resDetec >= 1 && decoded >= size
```

UI rate = `DL_downloading·100000·size` "B\s". `DL_difficultyDownload` (1.25/1.1/1.0/0.9/0.75 by difficulty) is computed but never read, which is a quirk.

### Save (button, or `autoSave`) — ubergraph@25832

```text
if resDetec < 1: click; return
special name hooks on DL.signal (story events, each then continues to the save below):
    'virus'      → saveSignal(DL, new, checkOnly=true, …); if complete: virusEvent() (see servers)
    'shitDuende' → spawn shitDuende at key 'baseBathroomToilet1'
    'process'    → run trigger at key 'bloodSkeleton'
    'tardis'     → spawn tardis at (1650, 267, 6098) yaw 35, delay 60
    'trifo'      → spawn ufo_trifo at (0,0,-12000) scale (2,2,3)
    'ker'        → spawn ticker_kerf
if active_download:
    DL.image = PNG(DL_current render target)
    n = saveSlot.getSigObj(DL.objectType); DL.name = "<enum_objectType display> [n]"
    DL = setSignalID(DL)                              # new random id if empty, else Pearson-rehash
    ok = gamemode.saveSignal(DL, new=true, checkOnly=false, downloadedAtQuality=resMultQuality, selfQuality=false)
    if ok:
        if has(module 5): laptop.addSignal(DL)
        addGloss(DL.signal, 0)
        DL_signalDownloadData = empty; gamemode.deleteActiveSignal()
        # deleteActiveSignal → analogPanels.intComs_signalDeleted → ubergraph@33832: reset DL data,
        # resDetec = 0, initDownloadSignal((0,0), 0, -1), frData = poData = 0, coord_signalData = default,
        # objectRenderer.deleteSignalActor(), sigCam.trigger
key 'argemia_magenta' trigger, click sound
```

`setSignalID(d)`: if `d.id` is empty it becomes `Base64Url(GenerateRandomBytes(16))`. Otherwise it becomes `Base64Url(Pearson(Base64UrlToBytes(id), 16))` (native hash; **inferred**: a 16-byte Pearson hash).

`saveSlot.getSigObj(key)` is a quirk. When `objectsCount` has no `key` it adds `{0: 1}`, not `{key: 1}`, and returns 1. So every type other than `unknown` stays "[1]" forever.

### gamemode.saveSignal(signal, new, checkOnly, downloadedAtQuality, selfQuality) → succ

```text
complete = signal.decoded >= signal.size and signal.size > 0
if checkOnly:
    if complete: saveSlot.forceObjects.remove(signal.signal); return true
    return false
if !complete: return false
signal.downloadedAtQuality = selfQuality ? signal.downloadedAtQuality : downloadedAtQuality
if (signal.date - DateTime(1,1,1)).days <= 0: signal.date = Now()
if lib.isSignalUnique(signal.signal): saveSlot.specials.add(signal.signal)   # removes it from future draws
savedSignals_0.add(signal); analogPanels.widget.CreateSignalList()
saveSlot.forceObjects.remove(signal.signal)
return true
```

The `new` parameter is unused. `gamemode.deleteSignal(i)` removes `savedSignals_0[i]` and refreshes the list.

## Playback console and drives

* `prop_drive.data_0` is a `struct_signalDataDynamic`. Its light shows: level effect `eff_driverLight_l0..l3`; colour red when empty (`size <= 0`), green with data, yellow for a copy. It is saved as `struct_save.signals[0]`. `lookAt` text comes from `lib.makeDriveData`: "Drive data / Name / ID / Level n / Size x MB [*copy]".
* Drive slots (`misc/driveSlot`) broadcast `driveIn`/`driveOut`. The console binds `driveSlot_comp` (processing) and `driveSlot_play` (playback).
* Playback `button_play_left`, when `active_play` and a drive is in the play slot:
  * If `drive.data_0.size > 0`, it **imports**: `saveSignal(drive.data_0, false, false, 1.0, selfQuality=true)`, then clears the drive. saveSignal refuses incomplete signals, but the drive is still cleared: `succ` is not tested (ubergraph@22379–22689).
  * Otherwise it **exports**: `drive.data_0 = savedSignals_0[play_selectIndex]`, then `deleteSignal(play_selectIndex)`.
* `button_play_right` plays or stops the selected signal. It requires `decoded >= size`. Image, sound and text come from `decodedLevel` (0 raw, 1 low, 2 noisy, 3 high). Mouse wheel on `button_play_scroll` moves `play_selectIndex`.
* `button_play_saveSig`: if complete → `laptop.addSignal(savedSignals_0[i])`. `laptop` "copy" → `analogPanels.copySignal(d)` adds a copy of `d` with `isCopy = true` to `savedSignals_0`.
* `signalDriveEraser`: with a drive in its slot and `size != 0`, it clears `data_0` to the empty struct after its wiper animation. Otherwise it plays the deny sound. Kicking a drive in gives an achievement.
* `prop_driveRack`: physical storage that saves its drives' `data_0` (not decoded further here).

## Processing console

```text
button_comp_upload (needs drive in comp slot, active_comp) → comp_uploadData(drive):
    if comp_isDecodeActive: deny
    elif drive.data_0.size > 0: comp_data_0 = drive.data_0; drive.data_0 = empty     # load
    else: drive.data_0 = comp_data_0; comp_data_0 = empty                             # unload
button_comp_start → comp_start(0):
    deny unless comp_data_0.level < 3 and !comp_isDecodeActive and size > 0
                and comp_data_0.level < saveSlot.upgrades.upg_processLvl
    comp_isDecodeActive = true; comp_progress = start; label by level: 0 'conversion', 1 'filtering', 2 'denoising'
button_comp_stop → comp_stop(): comp_isDecodeActive = false ('idle')
button_comp_maxLevel → comp_maxLevel = (comp_maxLevel + 1) % 3     # only used with module 3

tick (calculate_comp → ubergraph@71488) while comp_isDecodeActive:
    noise = 1 - clamp((RandomFloat() - 0.5) * comp_noiseScale (0.5), 0, 1)
    comp_downloading = comp_speed (1.0) * dt * noise / max(comp_noiseScale, 1) / comp_data_0.size
                     * usesp_calc * powerUsage
                     * (comp_ignoreServers ? 1 : serverEfficiency_calc^6)     # comp_ignoreServers CDO = TRUE
                     * lerp(1, 5, (upg_processSpeed/16)^2)
                     * comp_processMultiplier (0.9) * comp_diffMult * freqMult[comp_data_0.frequency]
    comp_progress += comp_downloading                       # percent
    if comp_progress >= 100:
        comp_progress = 100; comp_isDecodeActive = false
        comp_data_0.level += 1; comp_data_0 = setSignalID(comp_data_0)  # new id per level
        comp_data_0.isCopy = false                          # processing launders copies
        addGloss(signal, level)
        if level == 3:
            'evil'        → if gamemode.evil invalid: spawn theEvil(active), after 120 s email 'special_the_evil'
            'lifecrystal' → gamemode.rozship trigger;  'deer' → trigger key 'deadDeer'
            stats.signals_processed += 1
        if has(module 3) and level < comp_maxLevel + 1: comp_start(0)       # auto-continue
```

`comp_diffMult` by difficulty is [1.25, 1.1, 1.0, 0.9, 0.75]. A `comp_mining` text effect scrolls `gamemode.NewVar_3` (cosmetic). Because `comp_ignoreServers` is true in the CDO and is never written, broken calc servers do not slow processing in this cook. Calc servers matter only visually (`check()`) and through the shared power state.

## Selling and points

* `prop_box` (drive box) has 8 slots (`drives`, `drives_in`). Its `putDriveIn` rejects `isCopy` drives (hint text "The drive is empty", a quirk) and empty drives (`size <= 0`). Closing it with `prop_boxCap` sets `opened = false`, `name = 'drivebox_s'`, and `level = cap.level`. Its saved data `signals[]` holds the drive payloads.
* `droneSellLocation.canSell(box)`: the box must be closed and at rest (`|v| + |ω| <= 10`). `prop_container_itemBox` is always accepted.
* `drone` calls `sellLocation.sell(...)`, then `lib.addPoints(points)` and an email from `lib.getResponse(responseEmail, '')` (`drone` @9397–9527).

```text
sell():                                         # droneSellLocation.sell
    signalArray = concat(box.signals for every prop_box in the drone container)
    responses = [9 none]; priorities = [-1]; specials = ['']
    for s in signalArray:
        if s.size <= 0: continue
        if s.id in saveSlot.soldSignals: continue                 # duplicates earn nothing
        saveSlot.soldSignals.add(s.id); soldAmount += 1
        sig = signalData_default[signalNames_default.find(s.signal)]
        base = round(getSignalPrice(sig.price) * lerp(0.4, 1.0, s.level / 3))
        points += round(base * qualityMult_sale[s.quality])       # unknown → RandomFloatInRange(0.5, 2.0)
        responses.add(sig.response_[raw|low|noisy|clear][s.level])
        priorities.add(sig.specialResponse empty ? base : sig.specialPriority); specials.add(sig.specialResponse)
        if taskNew.active and taskNew.sigRequired[s.level] > 0: sigCompleted[level]++, sigRequired[level]--
    other items (floppies, reels, generic props) → lib.sellObject / daily task report
    responseEmail = responses[argmax(priorities)]
```

`lib.addPoints(n)`: `saveSlot.points += n`, updates `playerInterface.text_points`, and adds to `stats.total_points` (n ≥ 0) or `stats.points_spent += |n|`. Purchases on the laptop store call `addPoints(-price)`. `lib.getResponse` picks a random `enum_emailChars` character in {3, 4, 5}. It reads `list_charactersSignalResponse[char]` arrays by response name, or for a `"a\b:row"` special it reads `list_specialResponses[row]`. Email content is out of scope.

## Power and servers

### Power (`mainGamemode.setPower(calc, downl, coords, play, light)`)

The caller is `powerControl` (**inferred**; another subsystem).

```text
usedPower  = 500·calc + 400·downl + 300·coords + 200·play + 100·light      # CDO power_* values
powerRatio = usedPower / totalPower (1500)
powerUsage = lerp(1.0, 1/3, powerRatio)                                    # more load → every console slower
broadcast powerChanged(calc, downl, coords, play, light)
```

At begin play the game mode calls `setPower(true×5)` and `calcServerEff()`, so the starting `powerUsage` is 1/3. Each console uses its own `usesp_*` flag as an on/off multiplier and `active_*` for input gating.

### Server efficiency

```text
calcServerEff(): serverEfficiency_calc  = countServerEff(servers, type 0)
                 serverEfficiency_downl = countServerEff(servers, type 1)
countServerEff(servers, t) = (#servers of type t not isBroken) / (#servers of type t)
```

Download multiplies by `serverEfficiency_downl^6`. One broken dish server out of 24 gives 0.958^6 ≈ 0.77.

### Breaking

| Cause | Rule |
| --- | --- |
| `ticker_serverBreaker` (story/infinite/ambient) | tick interval `lerp(1200, 600, clamp(totalTime/25200, 0, 1))` s; if `brokenServers < 5` and `RandomBoolWithWeight([0.25, 0.30, 0.35, 0.40, 0.45][difficulty])` and `RandomBoolWithWeight(clamp(day/7, 0, 1))` → random `servers[].breakServer()` |
| Lightning on a dish | `dish.server.breakServer()` |
| `trigger_breakDish` | `dishs[index-1].server.breakServer()` |
| `prop_serverBreaker` (RMB on a server) | `breakServer()` |
| Damage ≥ 5 to a server (`addDamage`) | sparks; then, if not already broken, a 40 % chance (retriggerable) of explosion (force 500, radius 600, damage 1–10) and `breakServer()` (ubergraph@4874 → 420 → 1343) |
| Virus signal (`virusEvent`, 15 s after save) | event_solar trigger; every dish `calibration = RandomFloat()`; shuffle servers, `break_type(0)` on the first 16 and `break_type(1)` on the first 8 of a reshuffle; `powerControl.virus_pb()` |

`serverBox.breakServer()`:

```text
if !RandomBoolWithWeight(lerp(1.0, 0.1, (upgrades/3)^2)): return          # canBreak; upgrades 0..3
for line in floppyData:
    if line contains '$srv':                       # one-shot protection from a server floppy
        floppyData.remove(line); repair sound; broadcast serverBroke(self, protected=true); return
if !staticMinigame: minigame = gamemode.getRandomServerMinigameType()
isBroken = true; check(); gamemode.brokenServers += 1
broadcast serverBroke(self, false); gamemode.calcServerEff()
```

`break_type(t)` skips the server if `resisnant`. If `type == t` it sets `isBroken`, sends `rootConsole.ServerAlert`, increments `brokenServers`, and calls `calcServerEff()`. It does not roll `canBreak`, does not consume `$srv`, and does not pick a minigame.

`getRandomServerMinigameType()` returns a random entry of the minigames enabled in `gameInstance.gameRules` (0 math, 1 wires, 2 hack, 3 slider, 4 maze, 5 pipe, 6 simon, 7 compare), or −1 if none are enabled.

### Fixing

Use on a broken server (action 4, `actionOptionIndex`, not looking at the floppy button or the upgrade bay) when the player is not exhausted → `gamemode.launchServerMinigame(server, isLol = alt&&editor, isDeath = run&&editor)` → `serverMinigame.enter(player, server.minigame, isDeath', isLol')`. Here:

* `isLol' = RandomBoolWithWeight(0.005) || isLol`
* `isDeath' = (time 3:33 && RandomBoolWithWeight(0.2)) || isDeath`

Then `resisnant = true`. Completing the minigame is **inferred** to call `serverBox.fix()`:

```text
fix(): isBroken = false; check(); brokenServers -= 1; broadcast fixed;
       kerfusPendingServers.remove(self); damaged = false; calcServerEff()
```

`resTime` counts down by dt each frame and clears `resisnant` at ≤ 0. It is saved. Its writer, apart from load, was not found (**inferred**: set by the minigame).

### Server upgrades

* Holding `prop_serverUpg` and using a server: if `upgrades < 3`, upgrades += 1 and the item is consumed; else the hint "Max upgrade". Action 4 on the upgrade bay with upgrades > 0 removes one and gives the player a `serverUpg_1` prop.
* `misc/initialServerUpgradeSpawn` (begin play, new game) has budgets `upgrades_base 31` (calc servers) and `upgrades_dishes 18` (dish servers). For each pool it shuffles the servers and, while budget remains, does `upgrades += round(Ease(0, 3, RandomFloat, EaseIn, exp 3))`, clamps to 0..3, and subtracts from the budget, for up to 100 passes. **Inferred**: the code subtracts the rolled amount even when the clamp discards part of it.
* Server floppies: a `prop_floppyDisc` (not zip) can be inserted. Its `data` lines become `floppyData`, and lines containing `$srv` are break protection. Writing them is a terminal function (computer-UI spec).

## Coordinate radar towers (`misc/coordRadarDish`)

* Timer `breakdown`: `RandomFloatInRange(3600, 4500)` s, re-armed. On fire, a 50 % chance of `Scramble Radar Dish()`. An explosion within 1000 uu of `base` while the tower is not broken also scrambles it.
* `Scramble Radar Dish()`:
  * If `graceHeal > 0`, decrement it.
  * If any fuse == 1 (good), the first good fuse becomes 2 (burnt), it broadcasts `coordDishDamaged(self, true)`, and returns (protected).
  * Otherwise all `puzzleLights` (9) light, half of the indices (shuffled) toggle their neighbours (a lights-out puzzle), `isBroken = true`, the lever goes down, and it broadcasts `coordDishDamaged(self, false)`.
* Repair: `solvePuzzle()` (all lights on) → `isBroken = false`. Filling every fuse slot also calls `solvePuzzle()` on difficulties Easy++, Easy and Normal. CDO `fuses = [1,1,1,1,0,0,0,0]`.
* Effect: a broken tower blocks pings and moving or selecting its vertex (see coordinates errors). The console blinks that tower's bulbs (`coordTowerN_changed`, 0.5 s timer).

## Base radar (not part of the signal loop)

* `comp_radarPoint` registers its owner in `gamemode.radarObjects` at begin play and removes it on destroy. Its fields are `active`, `color` (default red) and `important`.
* `radarSpot`/`radarEye` are actors carrying it.
* `int_radar` is an interface (`getLoc`).
* The console's `calculate_radar` (ubergraph@37679) does the sweep:
  * It is skipped while sleeping.
  * `radar_angle += dt / radar_radar_spd`, where `radar_radar_spd = lerp(5, 2, (upg_radar_speed/16)^2)` s per sweep.
  * A point p = owner XY counts when `max(|x|,|y|) < 70000` and (`|p| < 70000` or module 24 radius), and the sweep has passed it: radial module 26 uses `|p|/98994.95 < angle`; otherwise `(atan2°+360)%360/360 < angle`.
  * Hits are drawn at `p/140000·500 + 250`. An `important` hit runs trigger `alarmTrigger`.
  * On wrap it logs `[count] hh:mm` and raises an alarm sound if the count grew and module 23 is present.
  * The log has 4 columns of 27 lines. Column *i* is visible if `i <= upg_radarHist - 1`.

## Upgrade scaling

Every console upgrade uses `f(u) = lerp(a, b, (u/16)^k)` with integer u (**inferred** range 0..16):

| Upgrade | a → b | k | Used in |
| --- | --- | --- | --- |
| upg_downloadSpd | 1 → 4 | 2 | download rate |
| upg_downloadFiltSize | 20 → 1 (filter exponent) | 2 | frData/poData |
| upg_processSpeed | 1 → 5 | 2 | processing rate |
| upg_processLvl | max processable level (level < u) | — | comp_start |
| upg_coordDrift | 0.4 → 4 | 2 | cursor interp speed |
| upg_coordPingSpeed | 1 → 4 | 2 | ping stages |
| upg_coordMovementSpeed | 2 → 4 | 2 | cursor speed |
| upg_coordRadarSpeed | 600 → 1200 px/s | 2 | vertex follow speed |
| upg_coordCooldown | 30 → 5 s | 2 | quick scan / bring-target cooldown |
| upg_scanner | 0.004 → 0.02 (max detector step) | 2 | resDetec |
| upg_scannerFr | 1 → 1/3 s (detector step period) | 3 | resDetec |
| upg_detecQual | (u/16)^2 → divisor lerp(15, 3, ·) | 2 | `downloadedAtQuality` |
| upg_triangleProb | exponent lerp(2, 1/3, (u/16)^2) | 2 | gather probability |
| upg_radar_speed | 5 → 2 s | 2 | radar sweep |
| upg_radarHist | visible log columns | — | radar |
| upg_serverStability, upg_transofrmer, upg_compTime | no reader in the files read | — | — |

`mainGamemode.upgraded` sets material param `sensorLevel = (0 - 1)/15`, a constant −1/15. This is a quirk (the bytecode subtracts literals). It also calls `upgraded_pcUpgrades` on every `int_upgrade` actor. The `spaceRenderer` and console recompute the values above there.

## Difficulty and game mode switches

| Value | Easy++ | Easy | Normal | Hard | Hard++ |
| --- | --- | --- | --- | --- | --- |
| dishUncalib interval × | 2.0 | 1.2 | 1.0 | 0.8 | 0.5 |
| serverBreaker chance | 0.25 | 0.30 | 0.35 | 0.40 | 0.45 |
| comp_diffMult | 1.25 | 1.1 | 1.0 | 0.9 | 0.75 |
| fuses auto-repair tower | yes | yes | yes | no | no |

Game mode gates:

* The tickers (`dishUncalib`, `disher`) run only in story and infinite. `serverBreaker` also runs in ambient.
* Ambient zeroes the `removeInAmbient` weights.
* Tutorial forces `marsTut`, frequency 750, polarity 180 and polarity direction 2, and adds `isTutorial` gating to the buttons (`sendTag`/`disableAllButtonsExcept`, not detailed).

## Persistent state

| Where | Field | Notes |
| --- | --- | --- |
| saveSlot | points, upgrades, specials, catchedSignals (candidate cache), forceObjects, soldSignals, objectsCount, taskNew | |
| saveSlot | savedSignals_comp_0 ← gamemode.savedSignals_0 (mainGamemode.saveObjects@3382) | loaded back at ubergraph@57436 |
| saveSlot | analogPanelsData ← analogPanels.gatherData() | console state, incl. coord_signalData, filters, comp slot, modules, back plates |
| per actor (`int_save`) | dish: calibration, hashcode, serverKey, server.isBroken (re-breaks on load) | `dish.getData`/`loadData` |
| per actor | serverBox: isBroken, resTime, name, floppyObjectData, floppyData, type, dishIndex, floppyType, floppyReadwrites, upgrades, minigame | `serverBox.getData`/`loadData`; a loaded dish server re-links `dishs[dishIndex].server` |
| per actor | prop_drive.data_0; prop_box drives/drives_in/zipData; coordRadarDish isBroken, fuses, puzzle | |
| not saved (**inferred**) | sky `spaceRenderer.signals`, ping progress, dish motion in progress | |

## Multiplayer authority (inferred design)

Everything above is single-player Blueprint. This mapping onto s&box host authority is a recommendation, not recovered behaviour:

* **Host-only simulation**: sky spawning and expiry, all RNG (`getWeightedObject`, signal parameters, gather rolls, calibration loss, tickers, server breaks, sale quality multipliers), ping stage timers, dish motion, detector/download/processing integration, power and server efficiency, sell. The cook uses the global RNG with no seed, so a port seeds one host `System.Random` per subsystem.
* **Synced state** (`[Sync]` on host-owned components): the sky list (id, xy, strength, direction, remaining lifetime, plus frequency and polarity only after a catch); coordinate vertices, view, selected cursor, canPing, inradius, ping stage and progress, cooldown; per dish yaw, pitch, calibration, isMoving; console DL data and the filter offsets, speeds and toggles, polarity direction, frData/poData/resDetec, decoded; the processing slot, progress and active flag; `savedSignals` list; drive `data_0`; server isBroken and upgrades; tower isBroken and puzzle; points.
* **Client intents** (`[Rpc.Host]`, validated against console power and `active_*`, range and ownership): `MoveCursor(dir, pressed)`, `SelectCursor(i)`, `Ping()`, `QuickScan()`, `BringTarget(i)`, `AdjustFilter(knob, ±1)`, `ToggleFilter(kind)`, `CyclePolarity()`, `SaveDownload()`, `DeleteDownload()`, `PlayExportImport()`, `CompUpload()`, `CompStart()`, `CompStop()`, `CycleMaxLevel()`, `InsertDrive/EjectDrive`, `ServerUse`, `ServerUpgrade`, `TowerPuzzleToggle(i)`, `BoxPutDrive`, `CallDrone`.
* **Cosmetic** (`[Rpc.Broadcast]` or client-local): sounds, beeps, log lines, detector image noise, spectrogram, comp_mining text, `objectRenderer`.
* The coordinates console is single-operator in VotV. **Inferred**: lock it to the first user, as the console `player_using` does, so two clients cannot steer the cursor at once.

## C# reimplementation outline (inferred)

```csharp
sealed class SignalDef { string Key; float Size; int Price; SignalResponse[] Responses; string Special; int SpecialPriority;
    bool Unique, IsFunny; IntPoint[] Days, Hours; string[] Properties; /* per-level image/sound/text asset paths */ }
sealed class SpaceObjectDef { string Key, SignalName; ObjectType Type; Freq Frequency; Quality Quality; string Mesh, AsActor; }
struct WeightedDef { string Key; float Chance; bool RemoveInAmbient; }
struct SkySignal { int Id; Vector2 Pos; float Strength, Frequency, FrequencySpread, Polarity, PolaritySpread;
    string ObjectName; bool Direction; float Lifetime, Alpha; }
struct SignalData { string Name, Id, Signal, Object; int Level, Polarity; float Size, Decoded, DownloadedAtQuality;
    DateTime Date; bool IsCopy; Vector2 Location; byte[] Image; Freq Frequency; Quality Quality; ObjectType Type; }
// SignalSky (spawn/expire/gather), CoordinatesConsole (triangle, ping FSM), Dish (2-axis FSM, calibration),
// DownloadConsole (filters, detector, rate, save), ProcessingConsole, SignalStorage (savedSignals, saveSignal),
// ServerNetwork (efficiency, break/fix), PowerGrid, Sale (sell formula), Upgrades (f(u) table).
```

Check these when implementing: `Overlap(25, 50, 0) = 1` (circle 1 inside), `Overlap(50, 25, 0) = 0.25`, `Overlap(10, 10, 25) = 0`. Download with every factor 1 except `DL_downloadSpeed·0.9·powerUsage(1/3)` gives 0.003 MB/s. Sale of a level-3 `veryExpensive_75` signal with `normal` quality gives 75 points; at level 0 it gives `round(75·0.4) = 30`.

## Quirks to keep or decide on

1. `hourIntervals` has no −1 bypass. The 25 rows with `[18,-1]` never match on that interval, and `[-1,6]` means hours 0..6. Night signals are therefore limited to 00:00–06:59.
2. The dish target uses the **view** coordinate (`normCoords`), not the caught signal's coordinate. Dish pointing does not affect download; only mean calibration does (`DL_precMult^4`).
3. `getSigObj` stores counts under key 0, so names stay "<type> [1]".
4. `comp_ignoreServers = true`: calc servers do not affect processing.
5. Processing resets `isCopy`, so a copied signal can be processed and sold. Copies and raw signals get new ids per level, so `soldSignals` deduplication is per id.
6. `regenWeights` checks `specials` by the weighted key, but `saveSignal` adds the list_signals key. For remapped objects (`whiteDwarf_0` → `whited_0`, `tamalan_fl` → `tamalanFlag`) a unique catch never removes the weighted entry.
7. The quick scan bypasses `canPing` and the active-dish check.
8. `DL_difficultyDownload` is computed and unused. `sensorLevel` is constant −1/15.
9. `initialServerUpgradeSpawn` subtracts the unclamped roll from the budget (**inferred**).
10. With equal radii at d = 0, the native intersection divides by zero.

## Port comparison ? 2026-12-02

| Part | Previous s&box port | Current s&box port |
| --- | --- | --- |
| Controls and motion | Fixed 380 px/s, client-supplied deltas, view could move mid-ping, startup selected the first vertex, explore recentered on the centroid. | Host takes held direction with a short renewal window, normalizes diagonals, simulates upgrade-scaled drift and vertex settling, starts in explore, and locks movement during the timed ping. Explore recentres on the incircle. VotV defaults and physical select/bring controls are preserved. |
| Bring and tower faults | Bring was locally blocked by cached status, and timed ping ignored tower failures. | Host checks controller reach, selected and destination radar faults according to entry point, and the shared half-cooldown for bringing a vertex. Normal ping checks all three towers. The world tower heads follow the displayed vertices directly, without the old 90?/s secondary slew. |
| Sky and displays | Static uniform rings, one repeating ping wave, a five-second overlay rebuilt from live returns, log driven by per-notice text, azimuth/elevation from triangle centre, and the cooldown tube displayed ping time. | Winding-coloured returns fade over their life. The three cumulative ping stages drive rings and log bars. Quick scan takes a fixed snapshot and draws distance labels, tint and scale for three seconds. The host replicates the ordered log. Azimuth/elevation show the view and the cooldown tube shows the shared timer. |
| Normal ping and quick scan | Normal ping checked a fixed-radius approximation and movement status, with no result hold. Quick scan displayed arrows but shared the radius cutoff. | Normal ping needs three settled vertices, all sides ?740, radius >1 and no active dish. The completed ring state holds one second. Quick scan tries to gather immediately, including if the triangle exceeds the normal limit, and spends the full cooldown. |
| Gathering and feedback | Any radius under 10 yielded [6], with no probability log. Capture announced the object immediately. | Rolls use the fractional overlap and upgrade exponent. The log includes each overlapping roll, [2] for zero overlap, [6] for a miss after overlap, [3] for an invalid hit object and [4] for winding. [5] is unreachable in the original's normal gather path. The hit logs successful rotation without revealing the object. Start, stage, completion, cooldown and detector finish have separate sounds. |
| Satellite dishes | Combined start delay, almost simultaneous yaw/pitch near the yaw threshold, one fast ramp, raw sky elevation, no shutdown interval, bars derived from calibration alone. | Host rolls stagger and speed per dish, then runs yaw, a 1.5?3 s pause, and the mapped reflector axis with its own 3 s ramp. One second after pitch, each dish clears its active slot. The last clear forms the pending download. The status lamps report movement and bars include directional alignment. Motor and hum follow phase. |
| Calibration and automatic re-aim | Fresh loss variation every tick, a 5% floor, occasional re-arm of every dish simultaneously, random periodic target. | Loss variation is per move with the recovered suppression and one-at-a-time re-arm. Mean calibration is sampled every 10 s for download. The periodic aim uses the stock fixed target when the array is idle. |
| Download, tuning and save | The download object was assigned at catch, polarity direction rolled at spawn, no rate noise, discard cap was local, reset left detector progress visible, saved location came from the dish target. | After the array stops, form the carrier and roll its polarization. Sweeps use the physical steps. The host checks the discard cap, advances detector and download with the rate noise, clears progress on delete/save, and stores the caught point in the recording. Save still needs both passes complete. |

Remaining differences include s&box's fixed default key bindings and bounded sky cursor, CSS approximations for Unreal's procedural return and ping materials, and snapshot interpolation on peers. The download scopes are approximations. Object-renderer frames, the detector mosaic image and image quality metadata, audio mix and all story/tutorial save hooks still need parity work. Local audio is spatialised through s&box. The original's random noise and timer values can be compared from bytecode, but its presentation was not compared side by side in a running VotV session.

## Open questions

* The `ui_serverMinigame` completion path (calls `fix()`? sets `resTime`?) was not read.
* `powerControl` (who calls `setPower`, breaker and generator interaction) is outside the files read.
* The laptop store items that raise `upg_*`, and the purchasable upgrade range (assumed 0..16 from the `/16` normalisation), are not confirmed. `upg_processLvl` starts at 0, so processing is locked until it is bought.
* The terminal command names, and how `$srv` lines get onto server floppies (`ui_console`), belong to the computer-UI spec.
* `lib.sellObject` pricing for non-signal items, and the daily task (`taskNew`) generation, were not read.
* `panel_SATconsole` (the per-dish console, `setAsDish`) and `prop_driveRack` capacity were not decoded.
* Day and hour semantics of `daynightCycle.timeZ` (X = hour, Y = minute, Z = day) are inferred from the 3:33 check in `launchServerMinigame`.
* Whether `forceObjects` writers (`trigger_forceObject`, `trigger_lockerLooker`, `trigger_eventer`) add more than one name at a time; only `[0]` is consumed per catch.
