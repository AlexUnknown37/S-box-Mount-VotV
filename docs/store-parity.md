# Store parity · 2026-12-03

What buying each laptop store row gives the player in the port, and which rows are hidden because they give nothing. Part of [gameplay-gaps-2026-12-01.md](gameplay-gaps-2026-12-01.md) (Woodchipper, Farming, Standalone power and charging rows).

## What a purchase does

- `list_store` (473 rows in 0.9.0n) is read by `VotvStore.Load` in `votv/Code/Unreal/WorldReader.cs`. Each row's `PropId` is the `list_props` row it delivers: the row id itself unless the row is a `prop_C` with `asProp` set and `parseRowNameToObject` off, as `drone.compileOrder` does.
- `VotvScreens.Store` lists `VotvPropCatalog.Store.Items`. `VotvReceiver.HostOrder` re-prices the cart from the same dictionary, then `VotvDrone.DropOrder` puts the ids in an `orderBox` crate. Opening or smashing the crate spawns each id through `VotvShared.SpawnCatalogProp`, `VotvInventory.Spawn`, which builds a model, collider, rigidbody and `VotvPropMeta`.
- All 473 rows resolve: every `PropId` has a `list_props` row with a mesh, and every spawned Blueprint exists in the pak. Nothing is lost in transit.
- A bought copy only gets behaviour from `VotvMap.KindOf` (class and id keywords to `VotvItemKind`), `VotvPropCatalog.AttachKind` (floppy, CCTV head, mannequin), `AddBreakable` (`list_breakableProps`) and the held-item dispatch in `VotvTools.Primary` / `UseSpecialHeld` (food, medical, wearables, seeds, cash, wall fixer). Since 2026-12-03 it also gets the per-class components the map builder attaches to placed actors (`VotvMap.AttachWorldDevice`, `BuildMicrowave`, radio toggles) through `VotvPropCatalog.AttachDevice`; the rest are listed under Bought devices.

The tables below mirror those rules from the source (the kind keywords are copied from `VotvMap.KindOf` and `VotvItem.InferKind`); nothing was run in game. The Blueprint function lists come from the pak (`probe dump` on `VotV/Content/objects/<class>`).

## Rule for "inert"

A row is hidden only when all of these hold:

1. VotV's Blueprint is a machine or tool whose whole point is a process (charge, print, build, chip, compost). The class has its own functions and ticks, not just `loadData` / `getData` / `lookAt`.
2. The port has no code for the class or the row id (`grep` over `votv/Code`, 0 hits) and no generic path that produces the same effect.
3. The bought copy is otherwise a lump of mesh: it is not food, a tool the port recognises, a container, a wearable or a seed, and nothing in the port consumes it.

A plain physics prop, container, food or tool that VotV itself treats generically is never inert. Anything with a partial port path is kept.

## Hidden rows (7)

`VotvStore.Unported` drops these at `VotvStore.Load`, so they are absent from the laptop list and `HostOrder` rejects them ("Unknown store item"). The count is logged once by `VotvPropCatalog.Store`: `VotV store: 7 unported rows hidden`.

| Row | Spawned class (parent) | VotV behaviour (pak) | Port handling | Inert |
| --- | --- | --- | --- | --- |
| `woodchipper` (250, machines) | `woodchipper_C` (`prop_C`) | `canChip`, `chip`, `dropTrash` (`@68322+6699`), `gascanFuel`, `chippingSnd`; eats overlapping props through its `eat` box, takes fuel from `fueltank`. | 0 hits for `woodchip`. Not placed in `untitled_1`. Only `actorChipPile` and `trasher` (trash scatter) are ported, not the machine. Plain prop. | yes |
| `wallbuilder` (500, tools) | `prop_wallbuilder_C` (`prop_C`) | `playerHandUse_LMB` / `RMB`, `addWall` (`@35897+1749`), `editShape` (`@49102+1651`), `setPivotLoc`, `editMat`; spawns `customWall_unfinished_C` with the `mat_ghostWallGrid` preview. | 0 hits. `VotvBreakable` only breaks `customWall` actors that already exist in the map. Kind falls to Generic. | yes |
| `batteryCharger` (200, machines) | `prop_batteryCharger_C` (`prop_corded_C`) | `putIn` (`@45290+3247`), `upd` (`@32617+2639`), four `c1..c4` slots charge `prop_batts` from cord power. | 0 hits. `prop_batts` has no charge state in the port and no consumer, and the bought prop has no cord to power it. | yes |
| `carbatteryCharger` (1000, machines) | `prop_carBatteryCharger_C` (`prop_corded_C`) | `ExecuteUbergraph_prop_carBatteryCharger` 628-785: `carBatteryRed.battery += dt/60` clamped to 100 while the red clamp is on the red post; `setup` (`@46301+6026`), `findBattery`, `detachBattery`, `sparkEffect`. | 0 hits. `VotvAtv.Battery` is a float on the vehicle (drain at `VotvAtv.cs:1076`, solar charge at `:1087`); there is no `prop_atvcarbattery` item to put on a post. The one placed charger in `untitled_1` is also an inert mesh. | yes |
| `printer` (1501, machines), `printer_d` (400, machines) | `3dPrinterAnim_C` (`prop_C`), `3dPrinter_desktop_C` (`3dPrinterAnim_C`, no functions of its own) | `selectMesh`, `print`, `makePath` (`@57926+9934`) builds a `ProceduralMeshComponent`; `3dPrinterProcessor` reads saved models. | 0 hits for `printer`. Neither class is placed in the map. | yes |
| `compostB` (100, misc) | `prop_compostBucket_C` (`prop_openContainer_C`) | `upd` (`@28493+1332`), `checkFert` (`@29825+1339`), five `compostLayer_N` meshes, imports `prop_food_C` / `struct_food` (it composts food). | 0 hits for `compost` or fertiliser; `VotvFarmPot` has no fertiliser input. The `bucket` keyword in `VotvMap.KindOf` makes the bought copy a melee tool, which is an accident of the name, not the compost bucket. Two are placed in `untitled_1` and are plain meshes too. | yes |

## Kept although VotV's Blueprint does more

| Row | Why it is not inert |
| --- | --- |
| `wallfixer` (100), `wallfoam` (30) | `VotvTools.UseSpecialHeld` lets either one remove an aimed `grime_crack` decal and syncs it through `RequestScrub`. VotV's `prop_wallfixer_C` actually mends `customWall_C` (`updConcrete @29679+200`, uses `prop_concreteBucket_C`), and `prop_wallfoam_C` is a `prop_wallAttachable_C` with no functions of its own, so the port's behaviour is a stand-in. Partial, so both stay. |
| `fpot`, `fpot_0`, `fpot_1` | The filled pots (placed or bought) are the plantable `VotvFarmPot`s and draw their Blueprint soil mesh; empty `prop_emptyFillablePot*_C` only take dirt clumps (shovel dirt, addDirt 3 / 5) and turn into `fpot_0` / `fpot_1` at 5, as in VotV (2026-12-03, compile-checked only). |
| `miner`, `roomba`, `rdrone`, `fax`, `arcade_inv`, `coingun`, `cookingPad`, `minioven`, `digcam`, `printcam`, `vidcam_0..2`, `uvlight`, `laptop_f` | Same defect as the hidden rows (machine Blueprint, 0 port hits, none placed in `untitled_1`) but not hidden in this change: each needs its own check that nothing partial exists (power cord, camera, screen UI) before it is called inert. Candidate list for the next pass; remove from the shop with a line in `VotvStore.Unported` once confirmed. |
| `workbench`, `microwave_0`, `cuttingboard` | Wired for bought copies: `VotvPropCatalog.AttachDevice` runs `VotvMap.AttachWorldDevice( ..., spawned: true )` (workbench, cutting board) and `BuildBoughtMicrowave` (microwave), see Bought devices below. |

Oddities of the existing keyword rules that the table below exposes (not changed here): `coffee_m` (coffee maker), `soap` and `driveRack` / `floppyBox` pick up Food or Drive kinds from words in their class names.

Corrections to the research report (`gameplay` F28): `list_store` has no `generator_p` or `generator_s` rows, and `wallfixer` / `wallfoam` are not inert.

## Bought devices (2026-12-03)

Every runtime-spawned copy of a `list_props` row now goes through `VotvPropCatalog.AttachDevice( go, id )`, which resolves the row's Blueprint class and calls `VotvMap.AttachWorldDevice( go, cls, spawned: true )`, the same switch the map pass runs for placed actors. It is called from `VotvPropCatalog.Build` (gibs, mannequins, order crates) and from the fresh branch of `VotvInventory.Spawn` (the path every `VotvShared.SpawnCatalogProp` caller takes: crate contents, store orders opened or smashed, loot, dug-up items, restored saves), always before `NetworkSpawn`. `spawned: true` never touches the network mode (a bought prop is already a Takeover object; the map's `Networked()` would make it Fixed and break carrying). Placed actors call the same function with `spawned: false`, so their branches are unchanged.

Every per-class builder in `VotvMap`, and what a bought copy gets from it:

| Builder | Classes | Store rows | Bought copy |
|---|---|---|---|
| `AttachWorldDevice` workbench case | `prop_workbench_C`, `prop_workbench_portable_C`, `prop_workbench_cuttingboard_C` | `workbench`, `cuttingboard` | `VotvWorkbench` (shared code). |
| `AttachWorldDevice` kitchen, vending, shower, ATM, safe, bunker hatch, telescope, explosives, dumpsters, alarm lamp | `kitchen_C`, `prop_vending*_C`, `prop_shower_C`, `atm_C`, `prop_safe*_C`, `bunkerHatch_C`, `telescope_C`, `prop_bombBarrel_C`, `prop_pipebomb*_C`, `prop_grenade_C`, `prop_landmine_C`, `prop_garbage*_C`, `alarmLamp_C` | none (fixtures or not sold) | Wired by the same call if one is ever spawned by id (admin spawn, loot). |
| `AttachWorldDevice` farm pot case | `prop_farmPot_C`, `_flat_C`, `_small_C` (placed and spawned); `prop_emptyFillablePot*_C` as empty pots | `fpot`, `fpot_0`, `fpot_1` | `VotvFarmPot` (plantable). The placed `prop_farmPot_small_C` is plantable too now that the map skips pots' `dirt` / `soil` mesh placements (they came first and took the device). |
| `BuildToggles` radios | `prop_radio*_C` | `radio_o` | `VotvToggleProp` (title Radio, `radionoise` loop, off), through the shared `RadioToggle`. |
| `BuildMachines` / `BuildMicrowave` | `prop_microwave_C` | `microwave_0` | `BuildBoughtMicrowave`: 15 kg mass, the use box, light and plate copied from a placed microwave, and `VotvMicrowave.Bought`. The door (`HangBoughtDoor`, the same `HingeDoor` call as `SwingerDoor`: model, pivot, swing, sounds, latch) is hung by the host in `VotvMicrowave.OnStart`, after the body is network-spawned, so the joint's frame exists on clients; clients find it by `Frame`. It is destroyed with the body. |
| `BuildMachines` other cases | cargo lift, cremator, sink, toilet, drone, drone console, coordinate and radio towers, tape unit, lockers | none | Skipped: fixed map machines, not purchasable. |
| `BuildHinges` | `prop_swinger*_C` parts (hinge numbers read from the placed actor) | none | Skipped: not sold. |
| `BuildToggles` lamps, `BuildLights` | `lampPost_C`, `ceilingLamp*_C`, `prop_lamp_C`, light holders | none (`desklamp`, `floorlamp`, `saltLamp` are `prop_deskLamp_C`, `prop_floorlamp_C`, `prop_saltLamp_C`, not in `LampClasses`) | Skipped: needs the placed actor's light components (`world.Lights`). The map gives those three classes no behaviour either. |
| `BuildSeats` | seats of chairs and couches | `chair`, `dchair`, `couch_0`, `couch_1`, `chairfold`, `gplasticChair`, `gwoodenChair`, sleeping bags | Skipped: the sit position (`world.Seats` `Location`) is read from the placed actor's arrow component, which a bought copy does not have. |
| `BuildPower` cords and sockets | `cord_C`, `cordSocket_C` | corded appliances (`tv_0`, `plasmaTv`, `minitv`, `floorlamp`, `minifridge`, ...) | Skipped: cord anchor and length are placed-actor data. Only the microwave gets a cord, from its own `OnStart`. |
| `BuildInteractives`, `BuildDigSpots`, `BuildTrash`, `BuildGarbagePiles`, `DeskPart`, `BuildLadders`, `BuildBrokenProps`, `BuildDens`, `BuildAmbience`, `BuildAreas` | keypads, switches, garages, dig spots, trash heaps, desks, ladders, dens | none | Skipped: placed-only map context. |
| `Describe` | kind, `VotvPropMeta`, `AddBreakable`, `AttachKind` | all | Already shared (`Build`, `VotvInventory.Spawn`). `Describe` also gives paper and containers a `VotvPropUse`; `Build` and `Spawn` still do not (the drone adds it by hand to its crates). |

Shortcut: the microwave's parts are copied from the first placed microwave in the scene (`VotvMap.MicrowaveTemplate`), because the Blueprint's component data is only in the map's data. A map with no placed microwave leaves the bought one a plain prop. The plate copy keeps the template's current spin, and the door keeps the model's default materials. Not run in game.

### Live check through `run_csharp` (host, singleplayer or listen server)

Spawn exactly as the drone crate does when opened (host only, networked, through `VotvInventory.Spawn`):

```csharp
var scene = Game.ActiveScene;
var player = scene.GetAllComponents<PlayerController>().First(p => !p.IsProxy);
var at = player.WorldPosition + player.WorldRotation.Forward * 90 + Vector3.Up * 20;
var go = Votv.VotvShared.SpawnCatalogProp("workbench", at, Rotation.Identity, Vector3.Zero); // row id, e.g. "microwave_0"
```

`SpawnCatalogProp` is the hook `VotvWorldSync` registers; `VotvReceiver.HostOrder` -> `VotvDrone.DropOrder` crate -> open or smash it ends in the same call. Check on the host and, in a duo run, on the client (the object replicates with its components).

| Row | Check | Use |
|---|---|---|
| `workbench`, `cuttingboard` | `go.GetComponent<Votv.VotvWorkbench>() != null`; `go.Network.OwnerTransfer == OwnerTransfer.Takeover` (not Fixed). | Enter VotV mode (P), aim at it, press E: `VotvWorkbench.Press` opens the workbench modal (without VotV mode it toasts). Or `go.GetComponent<Votv.VotvWorkbench>().Press(new Component.IPressable.Event{ Source = player })`. |
| `microwave_0` | `mw = go.GetComponent<Votv.VotvMicrowave>()`, `mw.Bought`, `mw.Light`, `mw.Plate` valid; a child `VotvActivationPoint` named like the placed one; after about a second `mw.Door` is valid, `Door.Frame == go`, `Door.GameObject.Network.Active`, tag `votv-hinge-door`, `Door.IsLatched`, `Door.Angle` near 0. On a client `mw.Door` resolves by itself after the door arrives. Destroy `go`: the door must vanish. | Put the player within 250 in of it. Aim at the use box (`Microwave`), press E: with the door shut and no cord plugged it toasts "no power"; plug its cord (`VotvPowerCord.ForAppliance(go)`, host adds one in `OnStart`) into a socket, E again: `mw.Running` true, `mw.TimeLeft` counts down, `mw.Light.GameObject.Enabled`, plate spins; at 0 `Running` false. With the door open E cycles `mw.TimerMode`. Grab it: the door stays latched and follows. Put a `potato` inside during a run: it becomes `potato_c`. |
| `fpot`, `fpot_0`, `fpot_1` | `go.GetComponent<Votv.VotvFarmPot>() != null`, `PlantId == ""`. | Hold a seed pack, aim at the pot, press E: `PlantId` set, `Progress` rises (growth pace x12); E waters (`Water` up); at `Progress >= 1` E harvests the drop. |
| `radio_o` | `t = go.GetComponent<Votv.VotvToggleProp>()`, `t.Title == "Radio"`, `t.On == false`. | Aim, press E: `t.On` true, the `radionoise` loop plays at its position; E again stops it. |
| Any other id | Nothing is added unless the id's class is in the table above. | |

Placed actors: the unchanged `spawned: false` path; check one placed workbench (`wiredDevices` still gives one `VotvWorkbench` per actor) and the placed `prop_microwave_5` (door latched at load, `Bought == false`) after a map load.
## All 473 rows by what the port gives the bought copy

The per-row listing (row, price, tab, `list_props` id, spawned class, port handling, hidden) is [store-parity-rows.tsv](store-parity-rows.tsv); this table groups the same rows.

| What the port gives the bought copy | Rows | Count |
|---|---|---|
| Plain physics prop: grab, carry, stash | `box_p`, `cup`, `batts`, `clocks`, `curtains_cl_0`, `palete_h`, `reginald`, `soccer`, `map`, `petrock`, `beacon`, `rug_0`, `rug_1`, `rug_2`, `rug_3`, `rug_4`, `rug_5`, `rug_6`, `rug_7`, `rug_8`, `rug_9`, `rug_10`, `rug_11`, `rug_12`, `rug_c`, `roomba`, `spotlight_b`, `spotlight_h`, `varg`, `igp`, `bananMoth`, `sleepingbag_m`, `sleepingbag`, `sleepingbag_br`, `sleepingbag_st`, `pic_t`, `rdrone`, `arcade_inv`, `sleeppills`, `cancermeds`, `shelf`, `baskethoop`, `grayFigure_s`, `kerfus`, `kerfus_0`, `kerfus_1`, `kerfus_2`, `digcam`, `balloonP`, `passchange`, `curtains_cl_1`, `roachRepel`, `metalSheet`, `flag_S`, `flag_M`, `flag_L`, `cone`, `wfloor`, `desklamp`, `tv_0`, `radio_o`, `couch_0`, `couch_1`, `nail`, `nail_ax`, `stickers`, `poster_c`, `fax`, `thermometer`, `microwave_0`, `popcorn`, `corkboard`, `meter`, `ruler`, `garbBag_f`, `ubaitBox_1`, `ubaitBox_0`, `ubaitBox_2`, `ubaitBox_3`, `mop`, `fpot`, `fpot_0`, `fpot_1`, `table_1`, `table_2`, `coffeTable`, `workbench`, `chairfold`, `pinbox`, `wlshelf_0`, `saltLamp`, `wshelf_0`, `wshelf_1`, `wshelf_2`, `wshelf_3`, `canopener`, `cookingPad`, `batt_a`, `plasmaTv`, `wf_bshelf`, `miner_gpu`, `miner`, `swatter`, `nailgun`, `coingun`, `lightI_2`, `lightI_3`, `3cat`, `floorlamp`, `dtable_0`, `dtable_1`, `dtable_2`, `dchair`, `rifle_4`, `ramp`, `bbq`, `bbq_1`, `gplasticChair`, `gwoodenChair`, `floortv_s`, `gwoodenTable`, `kelplush_0`, `jolly`, `jolly_0`, `carkeys`, `tableclocks`, `wallclocks`, `tvremote`, `tvErie`, `neon_0`, `neon_1`, `neon_2`, `neon_3`, `neon_4`, `neon_5`, `neon_6`, `neon_7`, `neon_8`, `partydemon`, `ashtray`, `kerfsp_1`, `kerfsp_2`, `glue_0`, `trampoline`, `cuttingboard`, `candle`, `witch_cauldron`, `witch_broom_0`, `ghostprop_0`, `sLantern_0`, `sLantern_1`, `rake`, `hose`, `sprinkler`, `faucet`, `printcam`, `kerfbowlY_e`, `kerfbowlY_f`, `kerfbowlB_e`, `kerfbowlB_f`, `globeS`, `globeL`, `rollingpin`, `breadmold`, `totge`, `bakingtray`, `butter_c`, `torch`, `torch_h`, `shitlog`, `tWreath`, `cw_wreath`, `cw_2candle`, `cw_3candle`, `cw_full`, `xmaslights`, `xmaslights_0`, `pigeon`, `cleanjar`, `sugar`, `fueltank_1`, `minitv`, `cinderblock`, `berd`, `gclock`, `plasticplantS_0`, `plasticplantS_1`, `plasticplantM_0`, `plasticplantL_0`, `motionlight`, `medkitbox`, `uvlight`, `whiteboard`, `wb_pen_0`, `wb_pen_1`, `wb_pen_2`, `wb_pen_3`, `wb_wiper`, `samplush`, `minioven`, `laptop_f`, `atvwheel`, `atvcarbattery`, `vidcam_0`, `vidcam_1`, `vidcam_2`, `vidcamTripod`, `reelcase_0`, `reelcase_1`, `ut_spatula`, `cement`, `serverUpg_1`, `hallplush_bat`, `hallplush_corn`, `jacko_1`, `jacko_0`, `jacko_2`, `jacko_3`, `jacko_4`, `jacko_5`, `monika`, `copperwire`, `ducttape`, `office_tape`, `svenskfisk`, `moai_xs`, `moai_s`, `moai_m`, `moai_l`, `bunnydoll` | 230 |
| Edible: LMB eats (VotvTools.Eat, VotvSurvival bites, trash left behind) | `burger`, `foodbox`, `mre`, `shrimp`, `choco`, `coffee_b`, `coffee_m`, `soap`, `cake`, `cookie`, `pizza`, `pizza_0`, `pizza_1`, `pizza_2`, `taco`, `meatball`, `longtrianglechocolate`, `pumpkin`, `chnugg`, `bun_0`, `banana`, `cheese`, `bread`, `cucumber`, `lemon`, `mango`, `orange`, `pineapple`, `tomato`, `watermelon`, `french`, `hotdog`, `steak_r`, `ppie`, `milk_n`, `rastabanana`, `crossbun`, `eastercake`, `easteregg_1`, `easteregg_2`, `easteregg_3`, `easteregg_4`, `easteregg_5`, `easteregg_6`, `easteregg_7`, `easteregg_8`, `easteregg_9`, `easteregg_10`, `easteregg_11`, `easteregg_12`, `carrot` | 51 |
| Desk or ATV module (VotvTools.UseModule, VotvModuleSlot, VotvAtv) | `kerfsp_0`, `physmodule_autopol`, `physmodule_autosavesig`, `physmodule_autosig`, `physmodule_keyboard`, `physmodule_serveralert`, `physmodule_spectrogram`, `physmodule_stormfilter`, `atvup_lights`, `atvup_bumper`, `atvup_belt`, `atvup_solar`, `atvup_container`, `atvup_floaties`, `atvup_map`, `atvup_radio`, `atvup_aircontrol`, `atvup_chargedEngine`, `transformerUpgrade`, `physmodule_tapecompress`, `physmodule_lightning`, `physmodule_radarColors`, `physmodule_radarAlarm`, `physmodule_radarRadius`, `physmodule_radarTracking`, `physmodule_radarRadial`, `physmodule_coordVis`, `atvup_alternator` | 28 |
| Seed pack: plants into a VotvFarmPot or outdoor soil (VotvFarmPot.ResolveSeed, VotvTools.UseSpecialHeld) | `seedp_foliage_bush_0`, `seedp_foliage_bush_1`, `seedp_foliage_bush_2`, `seedp_foliage_bush_3`, `seedp_foliage_bush_4`, `seedp_foliage_bush_5`, `seedp_foliage_bush_6`, `seedp_foliage_bush_7`, `seedp_foliage_bush_8`, `seedp_foliage_bush_9`, `seedp_foliage_bush_10`, `seedp_foliage_bush_11`, `seedp_foliage_bush_12`, `seedp_foliage_bush_13`, `seedp_foliage_bush_14`, `seedp_foliage_bush_15`, `seedp_foliage_bush_16`, `seedp_foliage_bush_17`, `seedp_foliage_bush_18`, `seedp_foliage_flower_0`, `seedp_foliage_flower_1`, `seedp_foliage_flower_2`, `seedp_foliage_flower_3`, `seedp_foliage_flower_4`, `seedp_foliage_flower_5`, `seedp_grass` | 26 |
| Wearable (VotvEquipment.IsWearable / Equip) | `backpack`, `hazsuit`, `scuba`, `scuba_t`, `bikehelmet`, `firesuit`, `fannypack`, `witch_hat`, `compass`, `flashlight`, `glasses`, `watches`, `krampushat`, `flashlight_c`, `mittens`, `kerfoout_maid`, `charhat`, `biglight`, `tool_wm`, `headphones`, `bunnyears` | 21 |
| Plain physics prop: grab, carry, stash; breaks with damage and drops gibs (list_breakableProps, VotvBreakable) | `palete`, `vase`, `chair`, `rock`, `pic_h`, `pic_s`, `pic_v`, `plank`, `mann1`, `pencil`, `goose`, `saltrocket`, `flour`, `cubicle`, `sled`, `cubicleW_0`, `cubicleW_1`, `cubicleW_2` | 18 |
| Container: open, fill and take out (VotvInventory.Open, VotvPropUse) | `toolbox`, `bedtable`, `drivebox_b`, `plate_oc_S`, `plate_oc_L`, `bowl_oc_S`, `bowl_oc_M`, `bowl_oc_L`, `wf_bedtable`, `wf_drawer`, `wf_wardrobe`, `minifridge`, `brickstack`, `wastebasket`, `beercrate_oc`, `scrapbox`, `woolboot`, `basket` | 18 |
| Container: open, fill and take out (VotvInventory.Open, VotvPropUse); breaks with damage and drops gibs (list_breakableProps, VotvBreakable) | `barrel`, `crate`, `cbox_222`, `cbox_422`, `cbox_442`, `cbox_444`, `cbox_844`, `cbox_884`, `cbox_888`, `cardbbox` | 10 |
| Hand light / glowstick (VotvTools.ToggleHandLight) | `glowstick`, `glowstick_r`, `glowstick_g`, `glowstick_b`, `glowstick_c`, `glowstick_y`, `glowstick_m`, `lighter`, `ghostprop_1`, `hallplush_kel` | 10 |
| Melee swing (VotvTools.UseMeleeTool), no other function | `bucket`, `mop_b`, `broom`, `ut_knife`, `plunger`, `hacksaw`, `smokedetec`, `tool_gw`, `tool_sc` | 9 |
| HIDDEN: bought copy is a plain prop (or a melee swing) while VotV's Blueprint runs a machine | `woodchipper`, `printer`, `batteryCharger`, `wallbuilder`, `compostB`, `printer_d`, `carbatteryCharger` | 7 |
| Heals (VotvSurvival.Medical, VotvTools.Primary) | `pills_bt_1`, `pills_bt_0`, `pills_b`, `medkit`, `bandage` | 5 |
| Readable (VotvInventory.Read) | `cookingbook`, `blueprint_emf`, `blueprint_geiger`, `blueprint_beebox`, `blueprint_metaldetec` | 5 |
| Floppy disc with data (VotvFloppy via AttachKind) | `floppy_0`, `floppy_1`, `floppy_2`, `floppy_4`, `floppy_5` | 5 |
| CCTV camera head (VotvSecurityCamera via AttachKind) | `cam_h_0`, `cam_h_1`, `cam_h_2` | 3 |
| Readable (VotvInventory.Read); breaks with damage and drops gibs (list_breakableProps, VotvBreakable) | `clipboard`, `paper`, `toiletroll` | 3 |
| Gas can: refuels the ATV and the cremator valve (VotvTools.UseGasCan); breaks with damage and drops gibs (list_breakableProps, VotvBreakable) | `gascan`, `fueltank_0` | 2 |
| Wrench / power tool for back panels (VotvTools.UseWrench) | `powertool`, `tool_w` | 2 |
| Drive item (VotvComputer / drive slots) | `driveRack`, `floppyBox` | 2 |
| Hammer (VotvTools.UseHammer: nails, melee) | `hammer`, `tool_h` | 2 |
| Aimed at a grime_crack decal it removes it (VotvTools.UseSpecialHeld); VotV's wallfixer mends customWall_C, not decals | `wallfixer`, `wallfoam` | 2 |
| Smokable (VotvEffects.Smokable) | `cigp`, `cigar` | 2 |
| Log tape reel (VotvItemKind.LogTape, VotvTapeUnit) | `reel_0`, `reel_1` | 2 |
| Drive item (VotvComputer / drive slots); breaks with damage and drops gibs (list_breakableProps, VotvBreakable) | `drive` | 1 |
| Crowbar (VotvTools.UseCrowbar, melee) | `crowbar` | 1 |
| Sponge: scrubs grime (VotvTools.Scrub) | `sponge` | 1 |
| Grapple hook (VotvHook) | `hook` | 1 |
| Metal detector (VotvTools.Ping) | `mdetect` | 1 |
| Foam spray that douses fire and pushes light props (VotvTools.UseSpecialHeld) | `fireExt` | 1 |
| String / rope pin tool (VotvTools.PlacePin) | `rope` | 1 |
| Trash bag roll (VotvTools.BagPile) | `garbBag_r` | 1 |
| Edible: LMB eats (VotvTools.Eat, VotvSurvival bites, trash left behind); breaks with damage and drops gibs (list_breakableProps, VotvBreakable) | `beer_c` | 1 |
| Fuse for the breaker boxes (VotvItemKind.Fuse) | `fuse` | 1 |

## Spawned classes whose Blueprint has player-use or tick logic with no port equivalent

Rows above that spawn as a dedicated Blueprint (not the generic `prop_C`) and have functions such as `playerHandUse_*`, `playerUsedOn`, `upd`, `use`. Their bodies, kind and any generic handling still work (see the first table); the listed behaviour does not. These are kept: the bought copy is at least the item (a prop, tool swing, edible, container) and only the extra function is missing. The 7 hidden rows are not repeated here.

| Spawned class | Rows | Port handling | Blueprint functions with no port equivalent |
|---|---|---|---|
| `prop_drive_C` | `drive` | Drive item | playerHandUse_LMB, playerHandUse_RMB, upd |
| `prop_box_C` | `box_p` | Plain physics prop | playerUsedOn, upd |
| `prop_food_C` | `burger`, `crossbun`, `eastercake` | Edible | playerHandUse_RMB, used |
| `prop_batts_C` | `batts` | Plain physics prop | playerHandUse_LMB, playerHandUse_RMB |
| `prop_gascan_C` | `gascan` | Gas can | crafted, playerHandUse_LMB, playerHandUse_RMB |
| `prop_coffeeMaker_C` | `coffee_m` | Edible | upd |
| `prop_crowbar_C` | `crowbar` | Crowbar | playerHandUse_RMB, activatePrying |
| `prop_camera_bad_C` | `cam_h_0` | CCTV camera head | move, capture, upd, capture_light |
| `prop_map_C` | `map` | Plain physics prop | playerHandUse_RMB |
| `prop_sponge_C` | `sponge` | Sponge | playerHandUse_LMB, playerHandUse_RMB |
| `prop_food_soap_C` | `soap` | Edible | playerUsedOn, upd |
| `prop_bucket_C` | `bucket` | Melee swing | playerUsedOn, playerHandUse_LMB, playerHandUse_RMB, upd, calcPoints |
| `prop_notebook_C` | `clipboard` | Readable | playerUsedOn, playerHandUse_RMB, upd |
| `prop_beacon_C` | `beacon` | Plain physics prop | playerHandUse_RMB, open |
| `prop_rug_C` | `rug_0`, `rug_1`, `rug_2`, `rug_3` ... | Plain physics prop | playerHandUse_RMB, playerHandUse_LMB, placeOnGround, placeFromHand |
| `prop_rug_c_C` | `rug_c` | Plain physics prop | playerHandUse_RMB, placeFromHand, placeOnGround |
| `prop_backpack_C` | `backpack` | Wearable | playerHandUse_RMB, explode |
| `prop_roomba_C` | `roomba` | Plain physics prop | use, activate, upd |
| `prop_spotlightHead_C` | `spotlight_h` | Plain physics prop | used, playerHandUse_RMB |
| `prop_varg_C` | `varg` | Plain physics prop | playerHandUse_RMB |
| `prop_toolbox_C` | `toolbox` | Container | playerHandUse_RMB, playerHandUse_LMB, completeSaw |
| `prop_picture_h_C` | `pic_h` | Plain physics prop | upd |
| `prop_rdrone_C` | `rdrone` | Plain physics prop | capture, move, upd |
| `prop_sleeppills_C` | `sleeppills` | Plain physics prop | playerHandUse_RMB |
| `prop_cancermeds_C` | `cancermeds` | Plain physics prop | playerHandUse_RMB, used |
| `prop_meatball_C` | `meatball` | Edible | playerUsedOn |
| `prop_driveRack_C` | `driveRack` | Drive item | playerUsedOn |
| `p_kerfus_C` | `kerfus` | Plain physics prop | jump, crafted |
| `prop_digcam_C` | `digcam` | Plain physics prop | makePhoto, playerHandUse_RMB, playerHandUse_LMB |
| `prop_hook_C` | `hook` | Grapple hook | playerHandUse_RMB, playerHandUse_LMB |
| `prop_mdetect_C` | `mdetect` | Metal detector | playerHandUse_RMB, upd |
| `prop_balloonPack_C` | `balloonP` | Plain physics prop | playerHandUse_LMB |
| `prop_passchanger_C` | `passchange` | Plain physics prop | playerHandUse_LMB |
| `prop_deskLamp_C` | `desklamp` | Plain physics prop | used, playerHandUse_RMB, upd |
| `prop_lighter_C` | `lighter` | Hand light / glowstick | playerHandUse_LMB, playerHandUse_RMB, upd |
| `prop_tv2_C` | `tv_0` | Plain physics prop | upd |
| `prop_radio_internet_C` | `radio_o` | Plain physics prop | useRadio |
| `prop_fireExt_C` | `fireExt` | Foam spray that douses fire and pushes light props | playerHandUse_LMB, shoot |
| `prop_nail_C` | `nail` | Plain physics prop | playerHandUse_LMB |
| `prop_stickers_C` | `stickers` | Plain physics prop | playerHandUse_LMB, playerHandUse_RMB |
| `prop_fax_C` | `fax` | Plain physics prop | print |
| `prop_thermometer_C` | `thermometer` | Plain physics prop | playerHandUse_RMB, playerHandUse_LMB |
| `prop_popcorn_C` | `popcorn` | Plain physics prop | pop, upd |
| `prop_rope_C` | `rope` | String / rope pin tool | playerHandUse_LMB |
| `prop_pencil_C` | `pencil` | Plain physics prop | playerHandUse_LMB |
| `prop_ruler_C` | `ruler` | Plain physics prop | playerHandUse_RMB |
| `prop_garbBagFold_C` | `garbBag_f` | Plain physics prop | playerHandUse_LMB |
| `prop_garbBagRoll_C` | `garbBag_r` | Trash bag roll | playerHandUse_LMB |
| `prop_mop_C` | `mop` | Plain physics prop | playerHandUse_LMB, playerHandUse_RMB |
| `prop_broom_C` | `broom` | Melee swing | playerHandUse_RMB |
| `prop_farmPot_C` | `fpot` | Plain physics prop | playerUsedOn |
| `prop_workbench_C` | `workbench` | Plain physics prop | craftItem |
| `prop_pin_C` | `pinbox` | Plain physics prop | playerHandUse_RMB |
| `prop_canopener_C` | `canopener` | Plain physics prop | playerHandUse_LMB |
| `prop_kitchenKnife_C` | `ut_knife` | Melee swing | playerHandUse_LMB, playerHandUse_RMB |
| `prop_cookingPad_C` | `cookingPad` | Plain physics prop | upd |
| `prop_tv_plasma_C` | `plasmaTv` | Plain physics prop | upd |
| `prop_wallfixer_C` | `wallfixer` | Aimed at a grime_crack decal it removes it | playerHandUse_LMB, fixing |
| `prop_miner_C` | `miner` | Plain physics prop | playerUsedOn, upd, calc |
| `prop_nailgun_C` | `nailgun` | Plain physics prop | playerHandUse_RMB |
| `prop_coingun_C` | `coingun` | Plain physics prop | playerHandUse_LMB, sell |
| `prop_lightIntWall1_C` | `lightI_2` | Plain physics prop | upd |
| `prop_3cats_C` | `3cat` | Plain physics prop | playerHandUse_RMB |
| `prop_floorlamp_C` | `floorlamp` | Plain physics prop | playerHandUse_RMB, upd |
| `prop_waterShooter_C` | `rifle_4` | Plain physics prop | playerHandUse_LMB, playerHandUse_RMB |
| `prop_bbq_C` | `bbq` | Plain physics prop | playerUsedOn, upd, addCoal |
| `prop_snack_beer_C` | `beer_c` | Edible | playerHandUse_RMB |
| `prop_scubaTank_C` | `scuba_t` | Wearable | playerHandUse_LMB |
| `prop_cigpack_C` | `cigp` | Smokable | playerHandUse_RMB |
| `prop_plunger_C` | `plunger` | Melee swing | playerHandUse_RMB |
| `prop_carKeys_C` | `carkeys` | Plain physics prop | playerHandUse_RMB |
| `prop_tableclock_C` | `tableclocks` | Plain physics prop | upd |
| `prop_tvremote_C` | `tvremote` | Plain physics prop | playerHandUse_RMB, playerHandUse_LMB |
| `prop_cigar_C` | `cigar` | Smokable | playerHandUse_RMB |
| `prop_saltrocket_C` | `saltrocket` | Plain physics prop | explode |
| `prop_trampoline_C` | `trampoline` | Plain physics prop | jump |
| `prop_hacksaw_C` | `hacksaw` | Melee swing | playerHandUse_LMB, completeSaw |
| `prop_flour_C` | `flour` | Plain physics prop | playerHandUse_LMB |
| `prop_workbench_cuttingboard_C` | `cuttingboard` | Plain physics prop | playerHandUse_RMB |
| `prop_candle_C` | `candle` | Plain physics prop | playerHandUse_RMB, playerHandUse_LMB |
| `prop_rake_C` | `rake` | Plain physics prop | whack, playerHandUse_RMB |
| `prop_hose_C` | `hose` | Plain physics prop | playerHandUse_LMB |
| `prop_sprinkler_C` | `sprinkler` | Plain physics prop | dowater, upd |
| `prop_faucet_C` | `faucet` | Plain physics prop | playerHandUse_LMB |
| `prop_pumpkinpie_C` | `ppie` | Edible | upd |
| `prop_breadmold_C` | `breadmold` | Plain physics prop | playerUsedOn |
| `prop_bakingtray_C` | `bakingtray` | Plain physics prop | playerUsedOn |
| `prop_butterchurn_C` | `butter_c` | Plain physics prop | playerUsedOn |
| `prop_torch_C` | `torch` | Plain physics prop | playerHandUse_RMB, upd |
| `prop_torchHolder_C` | `torch_h` | Plain physics prop | playerUsedOn |
| `prop_xmaslights_C` | `xmaslights` | Plain physics prop | playerHandUse_RMB, playerHandUse_LMB |
| `prop_equipment_flashlight_c_C` | `flashlight_c` | Wearable | playerHandUse_RMB |
| `prop_equipment_maid_C` | `kerfoout_maid` | Wearable | upd |
| `prop_uvlight_C` | `uvlight` | Plain physics prop | upd |
| `prop_whiteboard_C` | `whiteboard` | Plain physics prop | playerUsedOn |
| `prop_minioven_C` | `minioven` | Plain physics prop | upd |
| `prop_portablePc_C` | `laptop_f` | Plain physics prop | open, usePC, upd |
| `prop_vidcamTripod_C` | `vidcamTripod` | Plain physics prop | putCamOn, used, playerUsedOn |
| `prop_wrenchtool_C` | `tool_w` | Wrench / power tool for back panels | playerHandUse_RMB |
| `prop_reelbox_C` | `reelcase_0` | Plain physics prop | playerUsedOn, upd |
| `prop_floppyBox_C` | `floppyBox` | Drive item | playerUsedOn |
| `prop_spatula_C` | `ut_spatula` | Plain physics prop | playerHandUse_RMB |
| `prop_cementBag_C` | `cement` | Plain physics prop | crafted, playerHandUse_RMB, playerHandUse_LMB |
| `prop_officetape_C` | `office_tape` | Plain physics prop | playerHandUse_RMB, playerHandUse_LMB |
