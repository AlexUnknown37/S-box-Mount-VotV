# VotV → s&box mount: missing-content inventory

Audit date: 2026-12-01. Game: Voices of the Void Alpha 0.9.0n (`VotV-WindowsNoEditor.pak`, pak v11). Mount: `votv/Code` (29,345 lines of C#).

This is a read-only gap inventory: everything the pak contains, against what the mount does today. Nothing in `votv/` was changed.

## How this was measured

- **Pak side.** Every one of the pak's 19,429 packages was opened header-only with the mount's own readers (`votv/Code/Unreal`) and classified by its main export. Every DataTable was parsed for its row count. `untitled_1` was read twice: once for the raw level-actor list (7,484 actors, 573 classes) and once through the mount's `WorldReader`, to count what it actually extracts per class (meshes, physics bodies, lights, decals, text, machine parts).
- **Mount side.** Every class name, DataTable name and widget path referenced in `votv/Code` was collected, and the components that consume them were read.
- **Statuses** mean:
  - **Implemented**: the VotV behaviour exists in the mount (shortcuts noted).
  - **Partial**: some behaviour exists, named parts are missing.
  - **Visual-only**: the mesh spawns (static or as a physics prop) with none of its VotV logic.
  - **Skipped**: nothing spawns and nothing runs.
- **Limits.** Statuses come from reading code and pak data. Nothing was launched, so "Implemented" means "code exists", not "verified in game" (most passes in the project notes are also compile-only). Blueprint behaviour was inferred from class names, function names and properties, not from full bytecode disassembly, so the "what VotV does" column is a short description, not a spec.

## Pak at a glance

| Asset kind | Count |
|---|---:|
| Files in pak | 42,941 |
| Blueprint classes | 2,473 |
| of which `prop_*` | 1,275 |
| of which `tool_*` (sandbox tool gun) | 38 |
| of which `item_*` / `weapon_*` | 0 (weapons are `list_weapons` rows and `prop_funGun_*`) |
| Widget Blueprints (UMG) | 176 |
| Anim Blueprints / skeletal meshes | 73 / 140 |
| DataTables (+ StringTables) | 39 (+2) |
| Particle systems | 291 |
| Sound waves / cues | 2,635 / 282 |
| Maps (`.umap`) | 264 (15 exposed by the mount) |

## Executive summary

| Area | Biggest gaps |
|---|---|
| 1. Placed actors | 205 of 573 classes work fully or partly (4,784 of 7,484 actors, of which 1,037 are plain `StaticMeshActor` scenery). 200 classes are meshes with no logic and 154 are skipped. The largest skipped groups are 51 `trigger_spawnProp`, 58 `propSpawner_editor` (scripted props that never appear), every `trigger_*`/`ticker_*` and the 11 `signalCam` CCTV cameras. |
| 2. Props and tools | About 20 item behaviours exist (drives, food, notes, containers, flashlight, shovel, hook, rope, hammer, crowbar, wrench, sponge, trash bags, gas can, metal detector, keycard, modules, posters). Whole families are inert: wiring (43), fishing (73), farming (54), cooking (61), weapons (104), cameras/TV (39), wearables (34), medical (21), wall building, and all cleaning tools except the sponge. |
| 3. DataTables | Of 39 DataTables, 9 are read, 3 partly, 2 are hand-copied subsets and 25 are ignored (plus 2 unread StringTables). Ignored tables include crafting (189 recipes), achievements (88), farming (57), equipment (34), weapons (62), help (104) and the scientist email replies. |
| 4. Entities and story | The mount has Kerfur, Kerfur-Omega, a cloaked Ariral, a deer, an antibreather stand-in, mannequin waves and six ambient events. Of the 69 dated story events only the 16 Ariral prank slots are scheduled. About 60 creature Blueprints, all 11 dreams and all 31 tickers are missing. |
| 5. Base and world | The signal desk, SAT terminals, radar, doors, keypads, power, drone, store, ATV and caves work. The daily task loop does not: no daily task, no hashcode report hand-in, no floppies, no log tapes. Coordinate towers and the radio tower are static (their `cr.check` / `tw.check` answers are hard-coded), servers have one of the minigame types, transformers reset with one press. |
| 6. UI, audio, VFX | 9 of 176 widgets are translated. No pause/settings/help/save menus, crafting, inventory equipment, ATM, oven, telescope, camera or TV UI. No weather at all (rain, fog, snow, lightning, wind), no particles (0 of 291), no post-process, no music. |

---

## 1. `untitled_1` placed actor classes (complete accounting)

Every class placed in `VotV/Content/maps/untitled_1`, with its instance count. Counts are level actors, so child actors spawned from a parent Blueprint are listed under their own class.

| Status | Classes | Placed actors |
|---|---:|---:|
| Implemented | 156 | 3275 |
| Partial | 49 | 1509 |
| Visual-only | 200 | 1207 |
| Skipped | 154 | 546 |
| Engine | 14 | 947 |
| **Total** | **573** | **7484** |

#### Implemented

| Class | Count | Note |
|---|---:|---|
| `StaticMeshActor` | 1037 | static scenery, merged into cells with collision |
| `dirthole_item_C` | 216 | VotvDigSpot (shovel + metal detector) |
| `dirthole_rake_C` | 154 | VotvDigSpot |
| `sitBox_C` | 151 | VotvSeat |
| `indoorAmbienceVolume_C` | 107 | VotvAmbienceZone room loops |
| `prop_container_sbox_C` | 88 | storage window + loot |
| `lampPost_C` | 75 | toggle lamp |
| `logFence_C` | 72 | scenery |
| `garbagePileSpawner_C` | 65 | 837 baked piles become VotvGarbagePile |
| `ModelComponent` | 61 | BSP model components |
| `cordSocket_C` | 59 | VotvPowerSocket |
| `door_C` | 53 | sliding doors, sensors, keycards, jam + pry (VotvDoor) |
| `prop_food_mre_C` | 44 | eatable (list_food); no cooking, temperature or rot |
| `lightswitch_C` | 42 | VotvLightSwitch |
| `prop_swinger_C` | 42 | hinged door/lid (VotvHingeProp) |
| `prop_drive_C` | 41 | drive item works |
| `ceilingLamp_C` | 39 | switched lights |
| `prop_container_oldBarrel_vert_C` | 37 | storage window + loot |
| `prop_food_mushroom_C` | 36 | eatable (list_food); no cooking, temperature or rot |
| `waterVolume_C` | 36 | swimmable WaterVolume |
| `actorChipPile_C` | 34 | VotvGarbagePile |
| `DecalActor` | 34 | VotvDecal |
| `prop_container_fileCabs_C` | 32 | storage window + loot |
| `prop_snack_beer_C` | 32 | eatable (list_food); no cooking, temperature or rot |
| `cheat_place_C` | 30 | teleport/spawn spots |
| `prop_notebook_paper_u_C` | 30 | readable; not editable/drawable |
| `ladder_old_C` | 25 | climbable |
| `panel_SATconsole_C` | 25 | 25 SAT terminals with VotV command set |
| `prop_container_oldCrate_S_C` | 25 | storage window + loot |
| `sign_C` | 25 | dish name signs |
| `dish_C` | 23 | dishes: calibration, slewing, SAT terminals |
| `prop_notebook_paper_C` | 22 | readable; not editable/drawable |
| `prop_sitBench_C` | 22 | seat |
| `prop_burger_C` | 21 | eatable (list_food); no cooking, temperature or rot |
| `prop_food_coffeeCup_C` | 20 | eatable (list_food); no cooking, temperature or rot |
| `prop_container_crate_C` | 19 | storage window + loot |
| `prop_gascan_C` | 19 | pour into ATV / cremator valve |
| `prop_sitOfficeChair_C` | 18 | seat |
| `prop_sitFoldChair_C` | 17 | seat |
| `locker_C` | 14 | door opens (VotvActivationPoint) |
| `passwordLock_C` | 14 | VotvKeypad with real codes and card slot |
| `prop_pryablePlank_C` | 12 | crowbar pulls nailed planks |
| `prop_container_garbagebin2_C` | 11 | storage window + loot |
| `prop_container_oldCrate_C` | 11 | storage window + loot |
| `TextRenderActor` | 11 | VotvTextSign |
| `prop_vent_C` | 10 | unscrews |
| `prop_baseroomsign_C` | 9 | sign |
| `prop_container_desk_C` | 9 | storage window + loot |
| `prop_sitChair_C` | 9 | seat |
| `instancedArray_C` | 8 | scenery |
| `prop_bunkbed_C` | 8 | sleep |
| `splineFence_C` | 8 | scenery |
| `prop_container_barrel_C` | 7 | storage window + loot |
| `prop_notebook_C` | 7 | readable; not editable/drawable |
| `prop_pryablePlank_edgesOnly_C` | 7 | crowbar pulls it |
| `prop_container_oldbox_kerfurJoints_C` | 6 | storage window + loot |
| `prop_cubicle_C` | 6 | instaBreak contents |
| `prop_foodBox_C` | 6 | eatable (list_food); no cooking, temperature or rot |
| `prop_sitVillageBench_C` | 6 | seat |
| `poster_C` | 5 | take/place posters |
| `prop_cannedFood_0_C` | 5 | eatable (list_food); no cooking, temperature or rot |
| `prop_donut_C` | 5 | eatable (list_food); no cooking, temperature or rot |
| `borderFence_C` | 4 | scenery (no border push-back logic) |
| `door_pryable_C` | 4 | VotvDoor, crowbar pry |
| `driveSlot_C` | 4 | VotvDriveSlot |
| `locker_personal_C` | 4 | door opens |
| `prop_cannedFood_3_C` | 4 | eatable (list_food); no cooking, temperature or rot |
| `prop_container_bin2_C` | 4 | storage window + loot |
| `prop_minelight_C` | 4 | flashlight item works |
| `prop_shovel_C` | 4 | shovel item works |
| `prop_sitLoungeChair_C` | 4 | seat |
| `prop_toolbox_C` | 4 | storage window + loot |
| `sink_C` | 4 | VotvFixture (water on/off) |
| `toilet_C` | 4 | VotvFixture (use, +stamina) |
| `PointLight` | 3 | point lights |
| `prop_cannedFood_1_C` | 3 | eatable (list_food); no cooking, temperature or rot |
| `prop_cannedFood_2_C` | 3 | eatable (list_food); no cooking, temperature or rot |
| `prop_sitVillageChair_C` | 3 | seat |
| `prop_swinger_transformerDoor_C` | 3 | hinged door/lid (VotvHingeProp) |
| `baseBuilding_C` | 2 | base shell scenery |
| `bed_bunkMattress_C` | 2 | sleepable bed |
| `cargoliftDoor_C` | 2 | two manual swing doors |
| `ceilingLamp_hanging_C` | 2 | switched light |
| `ladder_C` | 2 | climbable |
| `ladder_wood_C` | 2 | climbable |
| `prop_container_bedsidetable_C` | 2 | storage window + loot |
| `prop_food_C` | 2 | eatable (list_food); no cooking, temperature or rot |
| `prop_food_pumpkin_C` | 2 | eatable (list_food); no cooking, temperature or rot |
| `prop_hook_half_C` | 2 | hook item works |
| `prop_plankLockLocker_C` | 2 | pry |
| `prop_swinger_villageGate_C` | 2 | hinged door/lid (VotvHingeProp) |
| `waterVolume_dirty_C` | 2 | swimmable |
| `analogDScreenTest_C` | 1 | the signal desk: coordinates, download, processing, playback |
| `ATV_C` | 1 | VotvAtv: driving, fuel, battery, upgrades |
| `baseMural_2_C` | 1 | decal |
| `baseMural_C` | 1 | decal |
| `buttons_C` | 1 | garage button |
| `cargoLift_C` | 1 | VotvCargoLift |
| `customWall_C` | 1 | breakable basement wall cube |
| `dish_Child_C` | 1 | dish variant |
| `drone_C` | 1 | VotvDrone delivery + sell flight |
| `droneConsole_C` | 1 | VotvDroneConsole |
| `droneSellLocation_C` | 1 | sell pad |
| `droneSpline_C` | 1 | flight path |
| `garage_C` | 1 | VotvGarageDoor |
| `InstancedFoliageActor` | 1 | 63,957 foliage instances drawn by VotvInstances |
| `Landscape` | 1 | heightfield, layers, holes, baked grass (VotvGrass) |
| `mainPlayer_C` | 1 | spawn spot + VotvPlayerSystem |
| `Model` | 1 | level BSP (BspReader) |
| `mushroomMaster_C` | 1 | VotvEcology (ground rows only) |
| `panel_radar_C` | 1 | radar console + modules |
| `pineconeSpawner_C` | 1 | VotvEcology |
| `powerControl_C` | 1 | breaker box |
| `prop_basementSecretWall_C` | 1 | breaks open |
| `prop_baseroomsign_serv_C` | 1 | sign |
| `prop_blueprint_kerfurOmega_C` | 1 | readable; not editable/drawable |
| `prop_blueprint_rad_C` | 1 | readable; not editable/drawable |
| `prop_briefcase_C` | 1 | storage window + loot |
| `prop_bunkbedSleepable_C` | 1 | sleep |
| `prop_cannedFood_C` | 1 | eatable (list_food); no cooking, temperature or rot |
| `prop_cargolift_C` | 1 | lift platform |
| `prop_cigpack_C` | 1 | smoking effect |
| `prop_clipbook_crafts_C` | 1 | readable; not editable/drawable |
| `prop_coffeeBag_C` | 1 | eatable (list_food); no cooking, temperature or rot |
| `prop_container_ffDrawers_C` | 1 | storage window + loot |
| `prop_container_fishman_C` | 1 | storage window + loot |
| `prop_container_oldbox_C` | 1 | storage window + loot |
| `prop_container_suitcase_C` | 1 | storage window + loot |
| `prop_drive_ae_C` | 1 | drive item works |
| `prop_flareTextureGlowStick_C` | 1 | flashlight item works |
| `prop_flareTextureGlowStick_notex_C` | 1 | flashlight item works |
| `prop_food_banana_C` | 1 | eatable (list_food); no cooking, temperature or rot |
| `prop_food_choco_C` | 1 | eatable (list_food); no cooking, temperature or rot |
| `prop_food_shrimp_C` | 1 | eatable (list_food); no cooking, temperature or rot |
| `prop_garbageClump_C` | 1 | trash clump |
| `prop_garbBagRoll_C` | 1 | bags trash piles |
| `prop_inventoryContainer_atv_C` | 1 | ATV trunk |
| `prop_jar_honey_C` | 1 | eatable (list_food); no cooking, temperature or rot |
| `prop_keycard_C` | 1 | keycard item works |
| `prop_lamp_C` | 1 | toggle |
| `prop_lighter_C` | 1 | flashlight item works |
| `prop_microwaveDoor_C` | 1 | hinge |
| `prop_notebook_paper_fp_C` | 1 | readable; not editable/drawable |
| `prop_notebook_uneditable_C` | 1 | readable; not editable/drawable |
| `prop_pizza_C` | 1 | eatable (list_food); no cooking, temperature or rot |
| `prop_seat_C` | 1 | seat |
| `prop_sitBreakroomTable_C` | 1 | seat |
| `prop_sitCouchL_C` | 1 | seat |
| `prop_sitPlasticChair_C` | 1 | seat |
| `prop_sitSwingSeat_C` | 1 | seat |
| `prop_sponge_C` | 1 | scrubs grime |
| `prop_swinger_crematorDoor_C` | 1 | hinged door/lid (VotvHingeProp) |
| `prop_ucookingBook_C` | 1 | readable; not editable/drawable |
| `prop_unotebook_kerfuro_C` | 1 | readable; not editable/drawable |
| `prop_unotebook_pipebombs_C` | 1 | readable; not editable/drawable |
| `subAreaTransition_C` | 1 | cave mouth teleport (VotvAreaTransition + VotvCaveGenerator) |

#### Partial

| Class | Count | Note |
|---|---:|---|
| `prop_C` | 544 | plain list_props props: physics, pick up, weight, breakables; per-prop VotV behaviour (by list_props id) is not run |
| `grime_dyn_C` | 259 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `grime_leaky_C` | 198 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `grime_dusty_C` | 189 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `grime_grainy_C` | 67 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `grime_leaky_rusty_C` | 39 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `cord_C` | 32 | only 5 of 32 cords become a VotvPowerCord (appliances that are translated); the rest have no plug |
| `serverBox_C` | 30 | random breakdown + math minigame only; other minigame types, floppy insert/eject, damage and upgrades missing |
| `grime_light_C` | 27 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `prop_mannequin_C` | 15 | moved by the mannequin wave event |
| `ambientLight_C` | 13 | lights drawn; not driven by the day curve |
| `grime_leaky_wet_C` | 13 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `prop_openContainer_wastebasket_C` | 11 | opens as a storage window; in VotV it holds the props put on it |
| `prop_openContainer_plate_S_C` | 10 | opens as a storage window; in VotV it holds the props put on it |
| `prop_openContainer_C` | 8 | opens as a storage window; in VotV it holds the props put on it |
| `grime_poo_C` | 7 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `prop_openContainer_plate_L_C` | 5 | opens as a storage window; in VotV it holds the props put on it |
| `prop_openContainer_bowl_S_C` | 4 | opens as a storage window; in VotV it holds the props put on it |
| `generator_C` | 3 | transformer charge drains and one press resets it; no door, damage, upgrades |
| `prop_food_soap_C` | 3 | eatable; no washing |
| `dirthole_item_3am_C` | 2 | dig spot works; the 3 AM-only condition is ignored |
| `prop_openContainer_ffWdL_C` | 2 | opens as a storage window; in VotV it holds the props put on it |
| `prop_openContainer_ffWdLS_C` | 2 | opens as a storage window; in VotV it holds the props put on it |
| `antibreatherSPawner_C` | 1 | VotvAntibreatherDen: night spawn loop, rock plug and den sting; the creature is the roaming stand-in (docs/antibreather-den.md) |
| `cremator_C` | 1 | burn, gas, valve, door; no fireballs, burns or flammability table |
| `daynightCycle_C` | 1 | synced clock, sun and survival rules; no weather, seasons, weekdays, daily tasks or drive-box delivery |
| `deer_C` | 1 | placed deer ignored; VotvNpcSync spawns its own roaming deer |
| `grime_blood2_C` | 1 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `grime_blood2_drip_C` | 1 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `grime_oil_C` | 1 | decal drawn, sponge scrubs it; not saved, never re-dirties, no cleaning pay |
| `indoorAmbienceMaster_C` | 1 | replaced by VotvAmbienceZone |
| `laptop_C` | 1 | tabs Upgrades (5 slots), Signals, Email, Store, Components; Advancements, Cams, Pics and Floppy tabs are empty |
| `newsky_C` | 1 | replaced by s&box sky; no stars/moon/space objects |
| `prop_discBox_C` | 1 | picked up as a "drive" item; floppy/server/zip loop missing |
| `prop_floppyDisc_G_C` | 1 | picked up as a "drive" item; floppy/server/zip loop missing |
| `prop_floppyDisc_R_C` | 1 | picked up as a "drive" item; floppy/server/zip loop missing |
| `prop_floppyDisc_Y_C` | 1 | picked up as a "drive" item; floppy/server/zip loop missing |
| `prop_microwave_C` | 1 | timer, light, power; food is not cooked |
| `prop_openContainer_bowl_M_C` | 1 | opens as a storage window; in VotV it holds the props put on it |
| `prop_openContainer_fridgeshelf1_C` | 1 | opens as a storage window; in VotV it holds the props put on it |
| `prop_openContainer_fridgeshelf2_C` | 1 | opens as a storage window; in VotV it holds the props put on it |
| `prop_openContainer_fridgeshelf3_C` | 1 | opens as a storage window; in VotV it holds the props put on it |
| `prop_openContainer_scrapbox_C` | 1 | opens as a storage window; in VotV it holds the props put on it |
| `prop_radio_atv_C` | 1 | ATV radio module; no stations |
| `prop_safe_C` | 1 | ui_safe wheel lock as VotV (docs/safe.md) |
| `SkyLight` | 1 | replaced by s&box sky + ambient light |
| `waterVolume_basementFlooder_C` | 1 | static water box; the basement-flood event never raises it |
| `waterVolume_black_C` | 1 | swimmable; no special effect |
| `waterVolume_blood_C` | 1 | swimmable; no special effect |

#### Visual-only (mesh spawns, no logic)

| Class | Count | Note |
|---|---:|---|
| `trashBitsPile_C` | 392 | litter mesh drawn; cannot be swept or vacuumed |
| `grime_crack_C` | 134 | wall crack decal drawn; cannot be fixed (wallfixer/cement) |
| `prop_roadbarrier_C` | 31 | static |
| `winerack_C` | 28 | meshes drawn, no logic |
| `prop_barnshelf_C` | 23 | physics prop only |
| `eelecPole_C` | 21 | power poles drawn; no power-line logic |
| `lightningRod_C` | 20 | drawn; no lightning |
| `prop_radBarrel_C` | 17 | no radiation |
| `ariralThrowStuff_C` | 16 | throw-spot prop drawn; the director has its own rock-throw event |
| `prop_fireExt_C` | 16 | extinguisher: no spray, no fire system |
| `growingPlant_C` | 13 | plant mesh frozen at placed size; no growth |
| `halloweenPumpkinLocation_C` | 13 | seasonal spot; no calendar |
| `prop_shelf_C` | 13 | physics prop only |
| `prop_box_C` | 12 | physics prop only |
| `prop_carcass_C` | 12 | static |
| `alarmLamp_C` | 11 | drawn; never spins or sounds |
| `prop_bombBarrel_C` | 11 | does not explode |
| `prop_emptyBottle_C` | 11 | physics prop only |
| `fireExtHolder_C` | 10 | drawn; holder logic missing |
| `prop_batts_C` | 10 | batteries: nothing consumes them |
| `prop_emptyFillablePot_C` | 10 | ported 2026-12-03 (compile-checked only): takes shovel dirt clumps (addDirt 3, map dirtLevel kept) and becomes `fpot_0` at 5; `broken` / `dropDirt` and `eff_dirtBreak` not ported |
| `prop_fuse_C` | 10 | fuses for the coordinate towers / radio tower: nothing accepts them |
| `prop_rock_C` | 10 | physics prop only |
| `prop_screwdriver_C` | 10 | held only; vents open with the wrench |
| `burstWaterPipe_C` | 9 | drawn; pipe-burst event not run |
| `prop_circularSaw_C` | 9 | no action |
| `prop_curtains_C` | 9 | static |
| `prop_garbageContainer_C` | 9 | dumpster: does not consume trash |
| `prop_torchHolder_C` | 8 | static |
| `rockcandle_C` | 8 | drawn; not lightable |
| `prop_garbageBin_blue_C` | 7 | bin: no trash sorting |
| `prop_metalTable2_C` | 7 | physics prop only |
| `prop_sskull_C` | 7 | physics prop only |
| `prop_curtains_s_C` | 6 | static |
| `prop_emptyFillablePot_small_C` | 6 | ported 2026-12-03 (compile-checked only): one dirt clump (addDirt 5) makes it `fpot_1`; `dropDirt` not ported |
| `prop_medkit_xs_C` | 6 | no healing |
| `prop_tunnelRock_C` | 6 | static mesh |
| `lightOut_ceil_C` | 5 | light fixture drawn; lights-out event not run |
| `prop_bucket_C` | 5 | no water carrying |
| `prop_garbBagFold_C` | 5 | no use |
| `atm_C` | 4 | drawn; no withdraw (ui_atm) |
| `baseWindow_C` | 4 | drawn; not breakable |
| `bunkhouse_C` | 4 | drawn |
| `lightOut_floor_C` | 4 | as above |
| `prop_bunkhouseDoor_C` | 4 | static mesh |
| `prop_cinderblock_C` | 4 | physics prop only |
| `prop_garbageBin_brown_C` | 4 | bin |
| `prop_garbageBin_green_C` | 4 | bin |
| `prop_garbageBin_yellow_C` | 4 | bin |
| `prop_medkit_bandage_C` | 4 | no healing / bleeding stop |
| `prop_oilcan_C` | 4 | no action |
| `prop_soos_C` | 4 | physics prop only |
| `prop_workbench_C` | 4 | crafting bench: no crafting |
| `radiator_base1_C` | 4 | drawn |
| `radiator_C` | 4 | drawn |
| `windturbine_C` | 4 | static; blades do not turn |
| `asoSignSpawner_C` | 3 | sign drawn; letters do not fall |
| `clocks_C` | 3 | clocks drawn; hands do not move |
| `coordRadarDish_C` | 3 | 3 coordinate towers drawn; no health, breakdown, lever, fuses or switch puzzle |
| `generatorBuilding_C` | 3 | transformer hut drawn |
| `prop_bunkbed_broken_C` | 3 | static |
| `prop_garbageBin_black_C` | 3 | bin |
| `prop_toiletPaperRoll_C` | 3 | no use |
| `prop_waterCan_C` | 3 | no watering |
| `radiator_base2_C` | 3 | drawn |
| `securityTv_C` | 3 | drawn; shows nothing, cannot be pried off |
| `portal_phys_log_C` | 2 | drawn |
| `prop_broom_C` | 2 | cannot sweep |
| `prop_compostBucket_C` | 2 | no compost |
| `prop_equipment_weldMask_C` | 2 | holdable physics prop, no tool action |
| `prop_kerfuroAcc_badge_C` | 2 | physics prop only |
| `prop_kerfuroAcc_bow_C` | 2 | physics prop only |
| `prop_kerfuroAcc_glasses_C` | 2 | physics prop only |
| `prop_kerfuroAcc_jacket_C` | 2 | physics prop only |
| `prop_medkit_s_C` | 2 | no healing |
| `prop_pillow_C` | 2 | physics prop only |
| `prop_shower_C` | 2 | shower: no water, no washing |
| `prop_waspnest_C` | 2 | no wasps |
| `warpbox_C` | 2 | drawn |
| `altar_C` | 1 | drawn; no ritual |
| `baseLightningRod_C` | 1 | drawn; no lightning |
| `basementDrain_C` | 1 | meshes drawn, no logic |
| `baseOak_C` | 1 | drawn |
| `basevoid_C` | 1 | drawn |
| `batchSpawner_waterlocker_C` | 1 | drawn without collision; never triggers |
| `boneman_C` | 1 | drawn |
| `borders_C` | 1 | meshes drawn, no logic |
| `breakroomCounter_C` | 1 | drawn |
| `bunkerHatch_C` | 1 | drawn; hatch does not open |
| `carDropperFence_C` | 1 | meshes drawn, no logic |
| `church_C` | 1 | drawn |
| `d_window_C` | 1 | meshes drawn, no logic |
| `darkrock_C` | 1 | drawn |
| `fakeMaxwell_C` | 1 | drawn |
| `fleshroom_C` | 1 | drawn |
| `fridge_C` | 1 | drawn; inert |
| `fridgeGlow_C` | 1 | drawn |
| `gayBabyJail_C` | 1 | drawn |
| `generatorFuckuper_C` | 1 | meshes drawn, no logic |
| `goat_C` | 1 | drawn |
| `greenFireSpawner_C` | 1 | drawn |
| `grock_C` | 1 | drawn |
| `hallwayDoor_C` | 1 | drawn |
| `hook_Child_C` | 1 | drawn |
| `kitchen_C` | 1 | counter drawn; stove/oven do not cook |
| `lakeglow_C` | 1 | meshes drawn, no logic |
| `lightOut_wall_C` | 1 | as above |
| `locker_death_C` | 1 | static locker; its event is not run |
| `log_C` | 1 | meshes drawn, no logic |
| `mg_invaders_C` | 1 | arcade cabinet drawn; minigame not playable |
| `outsideChurch_C` | 1 | drawn |
| `pcWASDtest_C` | 1 | drawn |
| `prop_ABfriend_C` | 1 | static mesh |
| `prop_ammobox2_C` | 1 | physics prop only |
| `prop_ammobox_C` | 1 | physics prop only |
| `prop_arg2_b_C` | 1 | physics prop only |
| `prop_arg2_g_C` | 1 | physics prop only |
| `prop_arg2_r_C` | 1 | physics prop only |
| `prop_argemmug_C` | 1 | static mesh |
| `prop_atvcarbattery_C` | 1 | ATV battery is simulated but not swappable |
| `prop_atvWheel_C` | 1 | wheels not swappable |
| `prop_axe_C` | 1 | cannot chop |
| `prop_biotoilet_C` | 1 | no use |
| `prop_bookshelf_C` | 1 | physics prop only |
| `prop_camera_cursed_C` | 1 | cannot take pictures |
| `prop_camera_s_C` | 1 | photo camera: cannot take pictures |
| `prop_carBatteryCharger_C` | 1 | no charging |
| `prop_carKeys_C` | 1 | no use |
| `prop_chainsaw_C` | 1 | cannot cut |
| `prop_coffeevending_C` | 1 | cannot buy |
| `prop_dreamplush_C` | 1 | physics prop only |
| `prop_duc_C` | 1 | physics prop only |
| `prop_emptyFillablePot_small_holyfuck_C` | 1 | not wired (a `frozen` subclass, dirtLevel 1): plain prop, takes no dirt |
| `prop_equipment_bikehelmet_C` | 1 | physics prop only |
| `prop_equipment_fallboots_C` | 1 | physics prop only |
| `prop_equipment_tinhat_C` | 1 | physics prop only |
| `prop_farmPot_small_C` | 1 | plantable `VotvFarmPot` since 2026-12-03 (compile-checked only) |
| `prop_fork_C` | 1 | physics prop only |
| `prop_fridge_C` | 1 | fridge body; doors hinge, no cooling or spoilage |
| `prop_fridgeDoor2_C` | 1 | static mesh |
| `prop_fridgeDoor_C` | 1 | static mesh |
| `prop_furfurPaltar_1_C` | 1 | physics prop only |
| `prop_furfurPaltar_2_C` | 1 | physics prop only |
| `prop_gdetec_C` | 1 | no detection |
| `prop_generatorP_C` | 1 | portable generator: sockets stay dead |
| `prop_headtrophy_boar_C` | 1 | static mesh |
| `prop_headtrophy_deer_C` | 1 | static mesh |
| `prop_headtrophy_goat_C` | 1 | static mesh |
| `prop_hexpillar_C` | 1 | physics prop only |
| `prop_leadpipe_C` | 1 | holdable physics prop, no tool action |
| `prop_librarian_C` | 1 | physics prop only |
| `prop_mailbox_C` | 1 | mailbox: no mail |
| `prop_medkit_m_C` | 1 | no healing |
| `prop_medkit_pack_C` | 1 | no healing |
| `prop_metalTable_C` | 1 | physics prop only |
| `prop_pickaxe_C` | 1 | cave veins break to the crowbar instead |
| `prop_plunger_C` | 1 | no action |
| `prop_radArgem_2_C` | 1 | static mesh |
| `prop_radArgem_3_C` | 1 | physics prop only |
| `prop_radArgem_C` | 1 | physics prop only |
| `prop_radDetec_C` | 1 | Geiger counter item inert (clicks come from proximity) |
| `prop_rifle_C` | 1 | cannot shoot |
| `prop_ritualKnife_C` | 1 | holdable physics prop, no tool action |
| `prop_safeDoor_C` | 1 | swinger, locked until the safe opens (docs/safe.md) |
| `prop_saw_C` | 1 | no action |
| `prop_signExit_C` | 1 | static mesh |
| `prop_signNoSmoke_C` | 1 | static mesh |
| `prop_signUnauthPers_C` | 1 | static mesh |
| `prop_slab_0_C` | 1 | static mesh |
| `prop_slab_1_C` | 1 | physics prop only |
| `prop_slab_2_C` | 1 | physics prop only |
| `prop_slab_3_C` | 1 | physics prop only |
| `prop_vending_C` | 1 | vending machine: cannot buy |
| `prop_vending_soda_C` | 1 | cannot buy |
| `prop_villageSign_C` | 1 | static mesh |
| `prop_wallclock_C` | 1 | hands do not move |
| `prop_wendSkull_C` | 1 | physics prop only |
| `prop_winch_C` | 1 | no winch |
| `prop_woodentable_S_C` | 1 | physics prop only |
| `radiotower_C` | 1 | drawn; no breakdown, lever reset, fuses or puzzle |
| `rorGraf_C` | 1 | meshes drawn, no logic |
| `roz_anim_C` | 1 | drawn |
| `sedanRiver_C` | 1 | meshes drawn, no logic |
| `signalDriveEraser_C` | 1 | drawn; does not erase drives |
| `sirenpost_C` | 1 | drawn; silent |
| `skullzone_C` | 1 | meshes drawn, no logic |
| `sobber_C` | 1 | drawn |
| `stolasProtectionVolume_C` | 1 | meshes drawn, no logic |
| `swings_C` | 1 | physics seat only |
| `telescope_C` | 1 | drawn; cannot look through (ui_telescope) |
| `TheDoor_C` | 1 | drawn; event not run |
| `toiletStall_stickers1_C` | 1 | meshes drawn, no logic |
| `toiletStall_stickers2_C` | 1 | meshes drawn, no logic |
| `toiletStall_stickers3_C` | 1 | meshes drawn, no logic |
| `treehouse_C` | 1 | drawn at one stage; no build stages, gifts or occupants |
| `villageGates_C` | 1 | drawn |
| `voidroom_C` | 1 | drawn |
| `vpcmg_controller_C` | 1 | drawn |
| `wallunit_console_C` | 1 | drawn |
| `wallunit_tapes_C` | 1 | tape wall unit drawn; reels do not load |

#### Completely skipped

| Class | Count | Note |
|---|---:|---|
| `propSpawner_editor_C` | 58 | 58 scripted props (treehouse/camp contents etc.) never spawn |
| `trigger_spawnProp_C` | 51 | previews hidden correctly; the prop never spawns |
| `trigger_lightRoot_C` | 42 | logic-only actor, not run |
| `wMannequinSpawn_C` | 29 | wandering mannequins are not spawned |
| `trigger_box_N_C` | 23 | logic-only actor, not run |
| `triggerBase_C` | 23 | logic-only actor, not run |
| `trigger_TBoxActivator_C` | 19 | logic-only actor, not run |
| `buriedItemsArea_C` | 15 | random buried-item areas not rolled (only authored dig spots exist) |
| `paranormalSpot_C` | 13 | EMF/paranormal spots have no logic |
| `AmbientSound` | 12 | level AmbientSound actors ignored (ambience comes from VotvAudio and room volumes) |
| `easterEggSpawn_C` | 12 | no easter egg spawns |
| `signalCam_C` | 11 | CCTV / signal camera views not built |
| `eventSpawnerPivot_C` | 8 | event anchor points unused |
| `trigger_forceObject_C` | 8 | logic-only actor, not run |
| `ambientLightCurve_C` | 7 | not run |
| `Emitter` | 7 | Cascade particle systems are not translated |
| `misc_box_C` | 7 | named room boxes unused |
| `NewBlueprint_C` | 7 | logic-only actor, not run |
| `CableActor` | 6 | cables not drawn |
| `svTargetObject_C` | 6 | sv.target objects not registered |
| `sugarcaneGrower_C` | 5 | no sugarcane growth |
| `portal_C` | 4 | no portal logic |
| `ragdoll_bodyBag_C` | 4 | ragdolls not built |
| `skyUfo_C` | 4 | placed sky UFOs filtered out; director spawns its own flyby |
| `trigger_delay_C` | 4 | logic-only actor, not run |
| `ghostcarSpawner_C` | 3 | logic-only actor, not run |
| `goreSlithersSpawner_C` | 3 | logic-only actor, not run |
| `stepperSpline_C` | 3 | entity path |
| `transformerMGPanel_C` | 3 | the transformer knob/slider minigame panel is not built |
| `trigger_achievement_C` | 3 | logic-only actor, not run |
| `trigger_breakDish_C` | 3 | logic-only actor, not run |
| `trigger_notif_C` | 3 | logic-only actor, not run |
| `trigger_sound_C` | 3 | logic-only actor, not run |
| `watchYourStepVolume_C` | 3 | nothing extracted |
| `autumnLeafSpawner_C` | 2 | logic-only actor, not run |
| `decalspline_C` | 2 | not drawn |
| `freezerAudioBox_C` | 2 | not run |
| `PaperSpriteActor` | 2 | sprites not drawn |
| `portal_phys_C` | 2 | no portal logic |
| `PostProcessVolume` | 2 | no post-process translation |
| `riverFlow_C` | 2 | no river current |
| `stepper_C` | 2 | entity not built |
| `trasher_C` | 2 | trash spawner not run |
| `trigger_alarm_C` | 2 | logic-only actor, not run |
| `trigger_box_C` | 2 | logic-only actor, not run |
| `trigger_spawnFollowingArir_C` | 2 | logic-only actor, not run |
| `triggerTimer_C` | 2 | logic-only actor, not run |
| `wineCellarChain_C` | 2 | not drawn |
| `3dPrinterProcessor_C` | 1 | 3D printer not built |
| `ABplushSpawner_C` | 1 | logic-only actor, not run |
| `airRuneBox_C` | 1 | logic-only actor, not run |
| `altarPortal_C` | 1 | nothing extracted |
| `arg_whspawn_C` | 1 | logic-only actor, not run |
| `argc_spawn_C` | 1 | logic-only actor, not run |
| `ariralNoTaker_C` | 1 | nothing extracted |
| `arirShip_tower_C` | 1 | hidden; event not run |
| `arirShipAppear_C` | 1 | hidden as at BeginPlay; ship event not run |
| `atvMap_C` | 1 | ATV digital map screen not built |
| `beginWarning_C` | 1 | nothing extracted |
| `birber_C` | 1 | nothing extracted |
| `birchSpawner_C` | 1 | logic-only actor, not run |
| `blackballSpawner_C` | 1 | logic-only actor, not run |
| `bs_spawner_C` | 1 | logic-only actor, not run |
| `bulkObjectMarker_C` | 1 | nothing extracted |
| `campfire_C` | 1 | no fire |
| `cookier_C` | 1 | entity not built |
| `countSigPrices_C` | 1 | nothing extracted |
| `directionalWind_C` | 1 | no wind |
| `earthRuneZone_C` | 1 | logic-only actor, not run |
| `easterZone_C` | 1 | logic-only actor, not run |
| `erieZone_C` | 1 | logic-only actor, not run |
| `event_arirStealsGun_C` | 1 | logic-only actor, not run |
| `fprints_C` | 1 | nothing extracted |
| `freezerErie_iKnowWhatYouAre_C` | 1 | nothing extracted |
| `furfurAltarSpawner_C` | 1 | logic-only actor, not run |
| `gearer_C` | 1 | nothing extracted |
| `gost_C` | 1 | nothing extracted |
| `grayBoarSpawner_C` | 1 | logic-only actor, not run |
| `grayEventController_C` | 1 | logic-only actor, not run |
| `greenfireChecker_C` | 1 | nothing extracted |
| `growthArea_C` | 1 | nothing extracted |
| `impostorPropsMaster_C` | 1 | not run |
| `initialServerUpgradeSpawn_C` | 1 | not run |
| `jellyfishPath_C` | 1 | nothing extracted |
| `kerfusPossessor_C` | 1 | not run |
| `keycardLooker_C` | 1 | not run |
| `lampBlinker_C` | 1 | nothing extracted |
| `mannequinTp_C` | 1 | nothing extracted |
| `meatEater_C` | 1 | not run |
| `midasufotest_C` | 1 | nothing extracted |
| `NewBlueprint10_C` | 1 | logic-only actor, not run |
| `NewBlueprint11_C` | 1 | logic-only actor, not run |
| `NewBlueprint14_C` | 1 | logic-only actor, not run |
| `NewBlueprint15_C` | 1 | logic-only actor, not run |
| `NewBlueprint16_C` | 1 | logic-only actor, not run |
| `NewBlueprint1_C` | 1 | logic-only actor, not run |
| `NewBlueprint23_C` | 1 | logic-only actor, not run |
| `NewBlueprint6_C` | 1 | logic-only actor, not run |
| `NewBlueprint7_C` | 1 | logic-only actor, not run |
| `NewBlueprint8_C` | 1 | logic-only actor, not run |
| `objectRenderer_C` | 1 | not run |
| `piramidSpawner_C` | 1 | logic-only actor, not run |
| `propProcessor_C` | 1 | no logic |
| `radarSpot_C` | 1 | nothing extracted |
| `shrimpEaterMaster_C` | 1 | logic-only actor, not run |
| `shroomCircle_C` | 1 | nothing extracted |
| `SkeletalMeshActor` | 1 | not drawn (only garage, buttons, drone skeletal meshes are) |
| `sleepingbagWrap_mattress_C` | 1 | nothing extracted |
| `spaceRenderer_C` | 1 | sky object renderer missing |
| `spooker_C` | 1 | nothing extracted |
| `spookpath_C` | 1 | nothing extracted |
| `teleBooth_C` | 1 | no teleport |
| `telescope_moon_C` | 1 | logic-only actor, not run |
| `telescopeMars_C` | 1 | logic-only actor, not run |
| `telescopeObject_jupiter_C` | 1 | logic-only actor, not run |
| `telescopeObject_mercury_C` | 1 | logic-only actor, not run |
| `telescopeObject_neptune_C` | 1 | logic-only actor, not run |
| `telescopeObject_pluto_C` | 1 | logic-only actor, not run |
| `telescopeObject_saturn_C` | 1 | logic-only actor, not run |
| `telescopeObject_uranus_C` | 1 | logic-only actor, not run |
| `telescopeObject_venus_C` | 1 | logic-only actor, not run |
| `tentacleBallsFollower_C` | 1 | nothing extracted |
| `ticker_beehiveSpawner_C` | 1 | logic-only actor, not run |
| `ticker_bushSpawning_C` | 1 | logic-only actor, not run |
| `tpBottom_C` | 1 | hole-bottom teleport missing |
| `trigger_agrav_C` | 1 | logic-only actor, not run |
| `trigger_arirEgg_C` | 1 | logic-only actor, not run |
| `trigger_bedEvent_C` | 1 | logic-only actor, not run |
| `trigger_bigmRoar_C` | 1 | logic-only actor, not run |
| `trigger_bloodSkeleton_C` | 1 | logic-only actor, not run |
| `trigger_box_AB_C` | 1 | logic-only actor, not run |
| `trigger_destroyByKeys_C` | 1 | logic-only actor, not run |
| `trigger_destroyInRadius_C` | 1 | logic-only actor, not run |
| `trigger_eventer_C` | 1 | logic-only actor, not run |
| `trigger_fakeLmaos_C` | 1 | logic-only actor, not run |
| `trigger_forestMoan_C` | 1 | logic-only actor, not run |
| `trigger_jamDoor_C` | 1 | logic-only actor, not run |
| `trigger_locationAmbience_C` | 1 | logic-only actor, not run |
| `trigger_lockerLooker_C` | 1 | logic-only actor, not run |
| `trigger_solarBoom_C` | 1 | logic-only actor, not run |
| `trigger_teleporter_C` | 1 | logic-only actor, not run |
| `trigger_tpChamberSpawn_C` | 1 | logic-only actor, not run |
| `trigger_vehtp_C` | 1 | logic-only actor, not run |
| `trigger_wispSwarm_C` | 1 | logic-only actor, not run |
| `triggerBase_skeleChair_C` | 1 | logic-only actor, not run |
| `triggerBase_unfreezeProp_C` | 1 | logic-only actor, not run |
| `triggerFallingSky_C` | 1 | logic-only actor, not run |
| `ufoshieldshader_C` | 1 | nothing extracted |
| `undergroundGarbageSpawner_C` | 1 | logic-only actor, not run |
| `untitled_1_C` | 1 | level Blueprint (level script logic not run) |
| `waterRuneTrigger_C` | 1 | logic-only actor, not run |
| `wellTp_C` | 1 | well teleport missing |
| `wendussy_C` | 1 | nothing extracted |
| `WindDirectionalSource` | 1 | no wind |

#### Engine / editor helpers (nothing to port)

| Class | Count | Note |
|---|---:|---|
| `pryingCrowbar_C` | 426 | pry-animation helper child actors |
| `ai_heavyObstacle_C` | 256 | AI nav helper |
| `NavModifierVolume` | 65 | navmesh |
| `navModifierBox_C` | 61 | nav helper |
| `navModifierBox_obs_C` | 58 | nav helper |
| `Actor` | 49 | empty folder/pivot actors |
| `NavLinkProxy` | 24 | navmesh |
| `CameraActor` | 2 | editor camera |
| `LandscapeGizmoActiveActor` | 1 | editor |
| `NavMeshBoundsVolume` | 1 | navmesh |
| `RecastNavMesh` | 1 | navmesh |
| `RuntimeVirtualTextureVolume` | 1 | RVT |
| `TriggerBox` | 1 | bare trigger |
| `WorldSettings` | 1 | - |

---

## 2. Prop and tool Blueprints across the pak

All 1,275 `prop_*` Blueprints, grouped by what they are for. Each group states what the mount does with it. A prop with no listed behaviour still spawns from the store as a physics prop (mesh, collision, mass, pickup) because `VotvPropCatalog` resolves any `list_props` id that has a mesh.

Item behaviours the mount has (`VotvItemKind` in `VotvPropMeta.cs`, actions in `VotvTools.cs`): paper/notes, containers, shovel, hook, rope, flashlight, drive, food, wrench, crowbar, hammer, desk/radar/ATV module, keycard, poster, garbage pile, metal detector, trash-bag roll, sponge, gas can. The `Tool` kind (screwdriver, axe, saw, pipe, broom, plunger, knife, rifle, fire extinguisher, welder, bucket, watering can, detectors) has a held pose and no action.

### Wiring & electronics (wire system) (43)

**Mount: Skipped.** Every wire part (gates, switches, pistons, lasers, magnets, jets, wireless, teleport beams) is an inert physics prop. `int_wire` has no counterpart.

<details><summary>All 43 Blueprints (prefix <code>prop_</code>)</summary>

`pistonhead`, `wire`, `wirebattery`, `wireComponent`, `wireComponent_axis`, `wireComponent_binary`, `wireComponent_bulb`, `wireComponent_button`, `wireComponent_capacitor`, `wireComponent_delay`, `wireComponent_delayInit`, `wireComponent_delayInv`, `wireComponent_dynamite`, `wireComponent_flipflop`, `wireComponent_floatie`, `wireComponent_gateAnd`, `wireComponent_gateOr`, `wireComponent_gripper`, `wireComponent_jet`, `wireComponent_laser`, `wireComponent_laserDir`, `wireComponent_laserReceiver`, `wireComponent_laserSensor`, `wireComponent_magnet`, `wireComponent_not`, `wireComponent_pendulum`, `wireComponent_piezo`, `wireComponent_piston`, `wireComponent_pixel`, `wireComponent_polarized`, `wireComponent_polarizedRef`, `wireComponent_pulsar`, `wireComponent_reader`, `wireComponent_route`, `wireComponent_rozgun`, `wireComponent_sequence`, `wireComponent_switch`, `wireComponent_tpBeam`, `wireComponent_tpOrb`, `wireComponent_transistor`, `wireComponent_turbine`, `wireComponent_wireless`, `wireSpark`

</details>

### Power, fuel, batteries & fuses (15)

**Mount: Partial.** Gas cans pour into the ATV and the cremator valve. Fuses, batteries, both battery chargers, the portable generator and the oil can are inert. `prop_corded` appliances have a working cord only when the appliance itself is translated (microwave, Kerfur).

<details><summary>All 15 Blueprints (prefix <code>prop_</code>)</summary>

`atvcarbattery`, `batteryCharger`, `batts`, `batts_acc`, `carBatteryCharger`, `corded`, `fuse`, `gasBottle`, `gascan`, `gascan_big`, `gascan_big_full`, `gascan_funny`, `gascan_mini`, `generatorP`, `oilcan`

</details>

### Hinged doors & lids (prop_swinger family) (9)

**Mount: Implemented.** Physics hinges with limits (`VotvHingeProp`, `VotvHingeDoor`).

<details><summary>All 9 Blueprints (prefix <code>prop_</code>)</summary>

`fridgeDoor`, `fridgeDoor2`, `microwaveDoor`, `safeDoor`, `swinger`, `swinger_crematorDoor`, `swinger_firedoor`, `swinger_transformerDoor`, `swinger_villageGate`

</details>

### Signal loop: drives, floppies, tapes, reels, server/desk modules (64)

**Mount: Partial.** Work: signal drives, drive slots, back panels, the 17 desk/radar `physModule` props (5 have an effect: global alert, auto-processing, auto-polarity, autosave, hot swap). Inert: floppy discs and `floppyBox`/`discBox`, log reels and `reelbox`, `driveRack`, `serverUpg_1..3`, `serverBreaker`, `transformerUpgrade`, `towerreceiver`, USB sticks, `portablePc`, `fax`, `gpu`, `aimodule`, `uncalibrator`, `passchanger`, `micRepeater`, and the explosive/unbreakable drive variants.

<details><summary>All 64 Blueprints (prefix <code>prop_</code>)</summary>

`aimodule`, `computerBackPanel`, `computerBackPanel_BL`, `computerBackPanel_BR`, `computerBackPanel_TL`, `computerBackPanel_TR`, `computerpanels`, `discBox`, `drive`, `drive_ae`, `drive_debug0`, `drive_debug1`, `drive_debug2`, `drive_debug3`, `drive_explosive`, `drive_unbreakable`, `driveRack`, `fax`, `floppyBox`, `floppyDisc`, `floppyDisc_B`, `floppyDisc_Bl`, `floppyDisc_G`, `floppyDisc_O`, `floppyDisc_R`, `floppyDisc_Wh`, `floppyDisc_Y`, `gpu`, `kerfusBody`, `micRepeater`, `passchanger`, `physModule`, `physModule_autopol`, `physModule_autosavesig`, `physModule_autosig`, `physModule_coordTriRot`, `physModule_coordTriVis`, `physModule_keyboardremote`, `physModule_lightning`, `physModule_radarAlarm`, `physModule_radarColors`, `physModule_radarRadial`, `physModule_radarRadius`, `physModule_radarTracking`, `physModule_serveralert`, `physModule_spectrogram`, `physModule_stormfilter`, `physModule_tapeCompression`, `portablePc`, `reel`, `reel_big`, `reel_small`, `reelbox`, `screwdriver`, `serverBreaker`, `serverUpg`, `serverUpg_1`, `serverUpg_2`, `serverUpg_3`, `towerreceiver`, `transformerUpgrade`, `uncalibrator`, `usb`, `usb_super`

</details>

### ATV & vehicle parts (30)

**Mount: Partial.** The 13 ATV upgrade modules install and the trunk works. Missing: wheel swapping and tire damage, physical battery swap and charger, car keys, radio stations, the digital map, every other vehicle (sled, minecart, floatie rings, paddle), scuba tank.

<details><summary>All 30 Blueprints (prefix <code>prop_</code>)</summary>

`atvUpgrade`, `atvUpgrade_aircontrol`, `atvUpgrade_alternator`, `atvUpgrade_belt`, `atvUpgrade_bigLights`, `atvUpgrade_bumper`, `atvUpgrade_container`, `atvUpgrade_floaties`, `atvUpgrade_fly`, `atvUpgrade_guns`, `atvUpgrade_map`, `atvUpgrade_overchargedEngine`, `atvUpgrade_radio`, `atvUpgrade_solar`, `atvWheel`, `buoy`, `carKeys`, `explodVehicle`, `FloatieRing_sit`, `FloatieRing_sit1`, `FloatieRing_sit2`, `funGun_atv`, `inventoryContainer_atv`, `kerfurWheel`, `minecart`, `paddle`, `radio_atv`, `scubaTank`, `sled`, `trampoline`

</details>

### Kerfur / Kerfur-Omega kits, parts & accessories (43)

**Mount: Partial.** Kerfur and Kerfur-Omega spawn and work. Blueprints read as notes only: nothing is crafted from them. Missing: Omega parts and assembly, 27 skins, accessories, gibs and repair.

<details><summary>All 43 Blueprints (prefix <code>prop_</code>)</summary>

`blueprint`, `blueprint_beebox`, `blueprint_emf`, `blueprint_geiger`, `blueprint_kerfurOmega`, `blueprint_metaldetec`, `blueprint_rad`, `blueprint_test_0`, `blueprint_xbow`, `container_oldbox_kerfurJoints`, `kerfurEquipment`, `kerfurGib`, `kerfuroAcc`, `kerfuroAcc_badge`, `kerfuroAcc_bow`, `kerfuroAcc_glasses`, `kerfuroAcc_jacket`, `kerfurOmega`, `kerfurOmega_0`, `kerfurOmega_1`, `kerfurOmega_2`, `kerfurOmega_ab`, `kerfurOmega_alien`, `kerfurOmega_arg`, `kerfurOmega_asmodena`, `kerfurOmega_bonerman`, `kerfurOmega_col`, `kerfurOmega_col_gamer`, `kerfurOmega_erie`, `kerfurOmega_erie1`, `kerfurOmega_erieV4`, `kerfurOmega_erieV4_1`, `kerfurOmega_furfur`, `kerfurOmega_igetis`, `kerfurOmega_keith`, `kerfurOmega_keljoy`, `kerfurOmega_mannequin`, `kerfurOmega_moniq`, `kerfurOmega_mynet`, `kerfurOmega_varg`, `thiccfus`, `tv2_kerfur`, `unotebook_kerfuro`

</details>

### Fishing (73)

**Mount: Skipped.** No fishing: rod, 22 fish, 22 steaks, 18 baits, bait boxes and the fish gun are props. Fish steaks are eatable through `list_food`.

<details><summary>All 73 Blueprints (prefix <code>prop_</code>)</summary>

`container_fishman`, `fish`, `fish_0`, `fish_1`, `fish_10`, `fish_11`, `fish_12`, `fish_13`, `fish_14`, `fish_15`, `fish_16`, `fish_17`, `fish_18`, `fish_19`, `fish_2`, `fish_20`, `fish_21`, `fish_3`, `fish_4`, `fish_5`, `fish_6`, `fish_7`, `fish_8`, `fish_9`, `fishbait`, `fishbait_cig`, `fishbait_mre_1`, `fishbait_mre_2`, `fishbait_mre_3`, `fishbait_mre_4`, `fishbait_omega`, `fishbait_shroom_1`, `fishbait_shroom_2`, `fishbait_shroom_3`, `fishbait_shroom_4`, `fishbait_shroom_5`, `fishbait_shroom_6`, `fishbait_shroom_7`, `fishbait_ultra_luck`, `fishbait_ultra_lure`, `fishbait_ultra_nobite`, `fishbait_ultra_ultimate`, `fishGun`, `fishingRod`, `fishSteak`, `fishSteak_0`, `fishSteak_1`, `fishSteak_10`, `fishSteak_11`, `fishSteak_12`, `fishSteak_13`, `fishSteak_14`, `fishSteak_15`, `fishSteak_16`, `fishSteak_17`, `fishSteak_18`, `fishSteak_19`, `fishSteak_2`, `fishSteak_20`, `fishSteak_21`, `fishSteak_3`, `fishSteak_4`, `fishSteak_5`, `fishSteak_6`, `fishSteak_7`, `fishSteak_8`, `fishSteak_9`, `food_shitfishSteak`, `ubaitBox`, `ubaitBox_0`, `ubaitBox_1`, `ubaitBox_2`, `ubaitBox_3`

</details>

### Farming, gardening & beekeeping (54)

**Mount: Skipped.** No planting, growth, watering, fertilizer, compost, sprinklers, hose or bee boxes. Wild mushrooms and pinecones do spawn (`VotvEcology`).

<details><summary>All 54 Blueprints (prefix <code>prop_</code>)</summary>

`beebox`, `birdnest`, `carrot`, `compostBucket`, `emptyFillablePot`, `emptyFillablePot_small`, `emptyFillablePot_small_holyfuck`, `farmPot`, `farmPot_flat`, `farmPot_small`, `faucet`, `fertilizer`, `food_funnyshroom`, `funnyShroomCap`, `growinator`, `hose`, `hose_grab`, `pot`, `pot_bigCacti`, `pot_plant_0`, `pot_plant_1`, `pot_plant_10`, `pot_plant_11`, `pot_plant_12`, `pot_plant_13`, `pot_plant_14`, `pot_plant_15`, `pot_plant_2`, `pot_plant_3`, `pot_plant_4`, `pot_plant_5`, `pot_plant_6`, `pot_plant_7`, `pot_plant_8`, `pot_plant_9`, `pot_s`, `pot_s_flower_0`, `pot_s_flower_1`, `pot_s_flower_2`, `pot_s_flower_3`, `pot_s_flower_4`, `pot_s_flower_5`, `pot_s_flower_6`, `pot_s_flower_7`, `puffballMature`, `rake`, `seed`, `sprinkler`, `stolasherb`, `stump`, `sugar`, `waspnest`, `waspnest_bee`, `waterCan`

</details>

### Cooking appliances & kitchen (61)

**Mount: Mostly skipped.** The microwave runs its timer, light and power but does not cook. No oven, mini oven, BBQ, cooking pad, coffee maker, vending machines, fridge temperature, the 21 `cookingFood` stages, churn, trays or jars.

<details><summary>All 61 Blueprints (prefix <code>prop_</code>)</summary>

`bakingtray`, `bbq`, `breadmold`, `breadmold_bread`, `burntFood`, `butterchurn`, `canopener`, `cfood_breadmold`, `cleanjar`, `coffeeMaker`, `coffeevending`, `container_minifridge`, `cookietray`, `cookinator`, `cookingFood`, `cookingFood_bread`, `cookingFood_cookiedough`, `cookingFood_cookietray`, `cookingFood_cucumber`, `cookingFood_doughBurger`, `cookingFood_doughHotdog`, `cookingFood_french`, `cookingFood_lemon`, `cookingFood_mango`, `cookingFood_orange`, `cookingFood_pineapple`, `cookingFood_pizzad`, `cookingFood_rawPatty`, `cookingFood_rawSausage`, `cookingFood_rawSteak`, `cookingFood_shrimp`, `cookingFood_shrimp1`, `cookingFood_shrimp_rad`, `cookingFood_tomato`, `cookingFood_watermelon`, `cookingPad`, `cooler`, `dirtyjar`, `doughball`, `flour`, `fork`, `freezerBurntFood`, `fridge`, `heater`, `jar_alc`, `jar_honey`, `kitchenKnife`, `marinade`, `microwave`, `minioven`, `openContainer_fridgeshelf1`, `openContainer_fridgeshelf2`, `openContainer_fridgeshelf3`, `papernote_sauce`, `rollingpin`, `sauce`, `spatula`, `thermometer`, `ucookingBook`, `vending`, `vending_soda`

</details>

### Food, drink & consumables (121)

**Mount: Implemented.** Eatable with `list_food` values per bite, MREs unpack, poison variants and smoking work. Missing: raw/cooked states, temperature, rot, tolerance and taste, the hallucination burger, empties.

<details><summary>All 121 Blueprints (prefix <code>prop_</code>)</summary>

`arirFoodbox`, `arirGamerYogur`, `bananaHusk`, `beerBottle`, `boof`, `burger`, `burgerHallucinate`, `cannedFood`, `cannedFood_0`, `cannedFood_1`, `cannedFood_2`, `cannedFood_3`, `ceilingstarsspawn`, `cfood_pizzad_mush`, `cfood_pizzad_pepp`, `cfood_pizzad_pine`, `cfood_pizzad_shri`, `cigar`, `cigpack`, `coffeeBag`, `cookiebox`, `donut`, `donutTp`, `emptyBottle`, `food`, `food_banana`, `food_blueBrainCheese`, `food_bryn`, `food_bun`, `food_butter`, `food_cake`, `food_candy`, `food_cheese`, `food_cheese_c`, `food_cheese_s`, `food_cheese_w`, `food_chnugg`, `food_choco`, `food_coffeeCup`, `food_cookie`, `food_cookie1`, `food_croissant`, `food_hotdog`, `food_longtrianglechocolate`, `food_mre`, `food_mre_AB`, `food_mreInfested_big`, `food_mreInfested_med`, `food_mreInfested_small`, `food_mrePoison_big`, `food_mrePoison_med`, `food_mrePoison_small`, `food_mushroom`, `food_mushroom7`, `food_pinecone`, `food_poison`, `food_poison_burger`, `food_poison_chocobar`, `food_poison_cookie1`, `food_poison_longtrianglechocolate`, `food_poison_shrimp`, `food_poison_SUPER`, `food_potato`, `food_potato_h`, `food_potato_q`, `food_potatoCooked`, `food_potatoCooked_h`, `food_potatoCooked_q`, `food_pumpkin`, `food_redshroom`, `food_root`, `food_showberry`, `food_shrimp`, `food_shrimp_rad`, `food_shrimpburger`, `food_shrimpCooked`, `food_snuskLoaf`, `food_soap`, `food_spng`, `food_superdeathShroom`, `food_taco`, `foodBox`, `gst`, `gstMaker`, `lemonade`, `llama`, `meatball`, `peanutbutter`, `pizza`, `pizza_1`, `pizza_2`, `pizza_3`, `pizza_nobox`, `pizza_nobox_mush`, `pizza_nobox_pepp`, `pizza_nobox_pine`, `pizza_nobox_shri`, `popcorn`, `pumpkinpie`, `rastabanana`, `shake`, `snack`, `snack_beer`, `snack_candy1`, `snack_candy2`, `snack_candy3`, `snack_candy4`, `snack_chips1`, `snack_chips2`, `snack_chips3`, `snack_milk`, `snack_sushi`, `snack_wine`, `snackSoda`, `soda_fanc`, `soda_meow`, `soda_pee`, `soda_penny`, `soda_shrimp`, `soda_wug`, `soda_xeta`

</details>

### Medical, drugs & status items (21)

**Mount: Skipped.** Medkits and bandages do not heal or stop bleeding. Sleeping pills, cancer meds, the vaccine item and the wall medkit box are props. (The effects themselves exist in `VotvEffects`.)

<details><summary>All 21 Blueprints (prefix <code>prop_</code>)</summary>

`bandageBag`, `bloodGib`, `bloodGib_arm`, `bloodGib_deer`, `bloodGib_deer_body`, `bloodGib_deer_leg_B`, `bloodGib_deer_leg_F`, `bloodGib_deer_leg_horn`, `bloodGib_leg`, `bloodPipe`, `cancermeds`, `medkit`, `medkit_bandage`, `medkit_big`, `medkit_m`, `medkit_pack`, `medkit_s`, `medkit_xs`, `sleeppills`, `vaccine`, `wallMedkitBox`

</details>

### Cameras, CCTV, video & photo (39)

**Mount: Skipped.** No photo cameras, video cameras, tripod, digital camera and printing, binoculars, handheld radar, RC drone, TVs or remotes.

<details><summary>All 39 Blueprints (prefix <code>prop_</code>)</summary>

`binocular`, `camera`, `camera_bad`, `camera_cursed`, `camera_deco`, `camera_good`, `camera_s`, `camera_ultra`, `digcam`, `digcam_print`, `effect_crt`, `handradar`, `minitv`, `motionLight`, `photo`, `picture_h`, `picture_s`, `picture_t`, `picture_v`, `pigeon`, `radarTest`, `rdrone`, `tv2`, `tv2_erie`, `tv2_floor`, `tv2_floor1`, `tv_Child`, `tv_OBSOLETE`, `tv_plasma`, `tvremote`, `tvremote_super`, `tvSpawner`, `vidcam`, `vidcam_high`, `vidcam_low`, `vidcam_mid`, `vidcam_superhigh`, `vidcam_supershit`, `vidcamTripod`

</details>

### Radio, audio & media (10)

**Mount: Mostly skipped.** A radio can loop one sound when toggled. No stations, internet/local radio, headphones or arcade.

<details><summary>All 10 Blueprints (prefix <code>prop_</code>)</summary>

`arcade`, `arirPhone`, `equipment_headphones`, `radio`, `radio_internet`, `radio_local`, `radioHL`, `radioNew`, `speen`, `speen_Child`

</details>

### Lighting: lamps, candles, glowsticks, flares, neon (60)

**Mount: Partial.** Flashlight, mine light, glowstick and lighter all act as one hand-light toggle; lamps toggle. Missing: glowstick crack and throw, flares and flare guns, candles and torches, neon signs, spotlights, UV light, xmas lights, battery drain.

<details><summary>All 60 Blueprints (prefix <code>prop_</code>)</summary>

`arirLamp`, `candle`, `cwreath_2candles`, `cwreath_3candles`, `deskLamp`, `equipment_flashlight`, `equipment_flashlight_b`, `equipment_flashlight_c`, `flare`, `flareGren`, `flaregun`, `flaregun1`, `flareTextureGlowStick`, `flareTextureGlowStick_notex`, `floorlamp`, `funGun_flaregun`, `glowstick`, `glowstick_B`, `glowstick_C`, `glowstick_col`, `glowstick_fs`, `glowstick_G`, `glowstick_ghost`, `glowstick_kelj`, `glowstick_M`, `glowstick_R`, `glowstick_rb`, `glowstick_Y`, `jacko`, `lamp`, `lamp_blinker`, `lasertest_lightsaber`, `lighter`, `lightIntWall1`, `lightIntWall2`, `lightningRod`, `minelight`, `neonSign`, `neonSign_0`, `neonSign_1`, `neonSign_2`, `neonSign_3`, `neonSign_4`, `neonSign_5`, `neonSign_6`, `neonSign_7`, `neonSign_vs`, `saltLamp`, `slampBase`, `spookylight`, `spookyPumpkin`, `spotlight`, `spotlightHead`, `spotlightHead_tripod`, `torch`, `torchHolder`, `uvDirLight`, `uvlight`, `xmaslights`, `xmaslights_nolight`

</details>

### Building, nails, planks, walls & welding (92)

**Mount: Partial.** Work: hammer and nails (the mount's own pins), crowbar, wrench, shovel, hook, rope, pryable planks. Inert: wall builder, wall fixer, wall foam, welder, nail gun and nail types, saws, axe, chainsaw, pickaxe (veins break to the crowbar), winch, glue, duct tape, padlocks, bolt cutters, boards and pens, workbenches, ores and ingots.

<details><summary>All 92 Blueprints (prefix <code>prop_</code>)</summary>

`axe`, `boltcutters`, `cementBag`, `chainsaw`, `chalkboard`, `charcoal`, `cinderblock`, `circularSaw`, `coal`, `coal_s`, `coalVein`, `concreteBucket`, `copperwire`, `corkboard`, `craftTest`, `craftTest1`, `crowbar`, `crystal`, `crystal_explode`, `crystal_projectile`, `ducttape`, `equipment_weldMask`, `glue`, `glue1`, `goldenIngot`, `hacksaw`, `hammer`, `hammertool`, `handsawtool`, `hook`, `hook_erie`, `hook_half`, `ironIngot`, `ironOre`, `ironVein`, `lifeCrystal`, `lithium`, `logcut`, `logcut_half`, `miner`, `nail`, `nail_ax`, `nail_ax_super`, `nail_ball`, `nail_long`, `nail_super`, `nailgun`, `officetape`, `padlock`, `papernote_wrenchTutCabinet`, `pencil`, `pickaxe`, `pin`, `plankLockLocker`, `powertool`, `pryablePlank`, `pryablePlank_edgesOnly`, `quartzShard`, `radCrystal`, `radCrystal_quartz`, `radCrystal_shard`, `rope`, `ruler`, `saw`, `scissors`, `shovel`, `stick`, `stickers`, `toolbox`, `wallAttachable`, `wallAttachable_pryable`, `wallbuilder`, `wallbuilder_Child`, `wallbuilder_water`, `wallfixer`, `wallfixer_Child`, `wallfoam`, `wallShelf`, `wbPen_B`, `wbPen_Bl`, `wbPen_er`, `wbPen_G`, `wbPen_R`, `welder`, `weldertool`, `whiteboard`, `winch`, `winder`, `workbench`, `workbench_cuttingboard`, `workbench_portable`, `wrenchtool`

</details>

### Cleaning & garbage (51)

**Mount: Partial.** Work: sponge scrubs grime, trash-bag roll bags piles, garbage clumps. Inert: broom, mop, vacuum, roomba, bucket and soap, bins and dumpster, shower, plunger, roaches and swatter.

<details><summary>All 51 Blueprints (prefix <code>prop_</code>)</summary>

`bigsoap`, `biotoilet`, `broom`, `broom_Child`, `broomspawner`, `bucket`, `bucket_mop`, `cockroachNest`, `container_garbagebin2`, `deadRoach`, `dirtball`, `funGun_poo`, `funGun_soappoopgrenadelauncher`, `garbageBag`, `garbageBin`, `garbageBin2`, `garbageBin_black`, `garbageBin_blue`, `garbageBin_brown`, `garbageBin_green`, `garbageBin_yellow`, `garbageClump`, `garbageClump_erie`, `garbageClump_flesh`, `garbageClump_leaves`, `garbageClump_wetConcrete`, `garbageContainer`, `garbageGun`, `garbBagFold`, `garbBagRoll`, `grenade_poop`, `mop`, `plunger`, `poo`, `poo_Child`, `poog`, `riflePlunger`, `roachRepel`, `roomba`, `roomba_mx`, `shitlog`, `shower`, `sponge`, `sponge_bucketPour`, `sponge_mega`, `sponge_p`, `sponge_solto`, `swatter`, `toiletPaperRoll`, `vacuum`, `vacuum2`

</details>

### Detection, navigation & measuring tools (18)

**Mount: Partial.** The metal detector works. Geiger counter, EMF reader, gas and smoke detectors, compass, map, beacons, clocks and name tag are props.

<details><summary>All 18 Blueprints (prefix <code>prop_</code>)</summary>

`beacon`, `equipment_compass`, `equipment_emf`, `equipment_metalDetec`, `gclock`, `gdetec`, `globe`, `globe_L`, `map`, `mdetect`, `nametag`, `radDetec`, `rozitalBeacon`, `smokeDetec`, `tableclock`, `timeclock`, `tkey`, `wallclock`

</details>

### Weapons, guns, explosives & fire (104)

**Mount: Skipped.** None work: 36 fun guns, rifle, physgun/gravgun/toolgun, grenades, pipe bombs, landmines, flamethrower, fire extinguisher, lasers and mirrors, explosive barrels. The crowbar damages breakables only.

<details><summary>All 104 Blueprints (prefix <code>prop_</code>)</summary>

`ammobox`, `ammobox2`, `amongusGun`, `arirGun`, `arirGun_weapon`, `bombBarrel`, `bombBottle`, `bombbox`, `coingun`, `comet`, `crematorFireball`, `dart`, `dart_b`, `dart_g`, `dart_r`, `equipment_firesuit`, `erieGun`, `explotano`, `fireball`, `fireExt`, `firetankBoxPart`, `firetankGastank`, `flamethrower`, `funGun`, `funGun_auto`, `funGun_auto_mc`, `funGun_autoshotgun`, `funGun_crossbow`, `funGun_crossbow_super`, `funGun_damaged`, `funGun_doohickey`, `funGun_egg`, `funGun_fireballgun`, `funGun_igetis`, `funGun_jumpershotgun`, `funGun_kavotia`, `funGun_kill`, `funGun_kill_Child`, `funGun_mc`, `funGun_minigun`, `funGun_minigun_mc`, `funGun_nerfgun`, `funGun_pistol`, `funGun_pistol_ammotest`, `funGun_pistol_mc`, `funGun_propgun`, `funGun_qweqwe`, `funGun_rpg`, `funGun_rpg_rapid`, `funGun_shotgun`, `funGun_shotgun_mc`, `funGun_slugpistol`, `funGun_stickyLauncher`, `funGun_turboshit`, `funGun_turboshit1`, `fungunAmmo`, `fungunAmmo_crossbow`, `fungunAmmo_nerf`, `gravgun`, `greenfireStone`, `grenade`, `grenade_a`, `grenade_soap`, `inator`, `itemLauncher`, `knife`, `landmine`, `laserMirror`, `laserMirror_ball`, `laserMirror_ballRefrac`, `laserMirror_lensRefrac`, `laserMirror_planar`, `laserMirror_refrac`, `lasertest`, `lasertest_lowLaser`, `lasertest_superLaser`, `lasertest_superLaser_safe`, `leadpipe`, `moabRocket`, `noCCD`, `physgun`, `physgun_s`, `physgun_soft`, `pipebomb`, `pipebomb_sticky`, `pulsar`, `rifle`, `rifleComet`, `ritualKnife`, `rocket`, `saltrocket`, `shArKnife`, `sleepinator`, `snowball`, `snowballRoll`, `sonicGun`, `stickybomb`, `toolgun`, `unotebook_pipebombs`, `waterShooter`, `waterShooter_arir`, `waterShooter_Child`, `yeeterDeleter`, `zerogun`

</details>

### Storage, containers, selling & mail (80)

**Mount: Partial.** Containers open with rolled loot, sealed supply crates smash open, the ATV trunk works. Missing: cardboard box packing, order box and mailbox, point sacks and physical money, backpack, drone sack, treasure chest and key, plates and bowls that hold items.

<details><summary>All 80 Blueprints (prefix <code>prop_</code>)</summary>

`arirContainer`, `arirContainer_in`, `arirContainer_v2`, `backpack`, `backpack1`, `barnshelf`, `bookshelf`, `box`, `boxCap`, `briefcase`, `container`, `container_barrel`, `container_bedsidetable`, `container_bin2`, `container_brickstack`, `container_cardboardBox`, `container_cardboardBox2`, `container_cardboardBox_2x2x2`, `container_cardboardBox_4x2x2`, `container_cardboardBox_4x4x2`, `container_cardboardBox_4x4x4`, `container_cardboardBox_8x4x4`, `container_cardboardBox_8x8x4`, `container_cardboardBox_8x8x8`, `container_crate`, `container_desk`, `container_drawers`, `container_ffDrawers`, `container_fileCabs`, `container_gembox`, `container_giftbox`, `container_itemBox`, `container_oldBarrel`, `container_oldBarrel_notap`, `container_oldBarrel_vert`, `container_oldbox`, `container_oldCrate`, `container_oldCrate_S`, `container_orderbox`, `container_pbasket`, `container_sbox`, `container_sbox_navmesh`, `container_singularity`, `container_suitcase`, `container_wardrobe`, `container_wbedtable`, `container_wboot`, `cubicle`, `dronesack`, `inventoryContainer_drone`, `inventoryContainer_player`, `mailbox`, `officeCubicleWall`, `officeCubicleWall_cornerL`, `officeCubicleWall_cornerR`, `officeCubicleWall_straight`, `openContainer`, `openContainer_bowl_L`, `openContainer_bowl_M`, `openContainer_bowl_S`, `openContainer_easterbasket`, `openContainer_ffWdL`, `openContainer_ffWdLS`, `openContainer_plate_L`, `openContainer_plate_S`, `openContainer_scrapbox`, `openContainer_wastebasket`, `orderBox`, `physmoney`, `physmoney_s`, `pointSack`, `pointSack_l`, `pointSack_m`, `pointSack_s`, `pointSack_xs`, `safe`, `safe_maid`, `shelf`, `treasureChest`, `treasureKey`

</details>

### Wearable equipment (34)

**Mount: Skipped.** No equipment slots; `list_equipment` is unused.

<details><summary>All 34 Blueprints (prefix <code>prop_</code>)</summary>

`bego`, `bego_B`, `bego_G`, `bego_R`, `bego_spikeball`, `bego_Y`, `equipment`, `equipment_bikehelmet`, `equipment_bodyprotection`, `equipment_brokenWatches`, `equipment_bunnyears`, `equipment_charhat`, `equipment_fallboots`, `equipment_fannypack`, `equipment_floorAngle`, `equipment_geiger`, `equipment_glasses`, `equipment_goldMedallion`, `equipment_hazmat`, `equipment_jetpack`, `equipment_krampushat`, `equipment_limbprotection`, `equipment_maid`, `equipment_mittens`, `equipment_nightGlasses`, `equipment_pearlBracelet`, `equipment_scuba`, `equipment_tinhat`, `equipment_watches`, `equipment_witchhat`, `equipment_woolboots`, `sitSwingSeat`, `umbrella`, `wing`

</details>

### Security, keycards & locks (20)

**Mount: Implemented.** Keycards, vents, the secret wall and signs work. `lobbyDoor` and the bunkhouse door are static.

<details><summary>All 20 Blueprints (prefix <code>prop_</code>)</summary>

`basementSecretWall`, `baseroomsign`, `baseroomsign_serv`, `bunkhouseDOor`, `keycard`, `lobbyDoor1`, `shSign`, `signExit`, `signNoSmoke`, `signUnauthPers`, `vent`, `ventStatic`, `ventStatic_scriptBreak`, `ventStatic_scriptBreakFall`, `villageSign`, `wallsign`, `wallsign2`, `wallsign3`, `wallsign4`, `wallsign5`

</details>

### Furniture, seats, beds & decor (120)

**Mount: Partial.** Seats, beds, posters and readable notes work. Rugs, curtains, mirrors, balloons and flags are static; notebooks are not editable, paper is not drawable, sleeping bags are not usable.

<details><summary>All 120 Blueprints (prefix <code>prop_</code>)</summary>

`ariralPillow`, `ariralPillow_sus`, `balloon`, `balloon_b`, `balloon_h`, `balloonPack`, `baskethoop`, `bunkbed`, `bunkbed_broken`, `bunkbedSleepable`, `chair`, `chair_couch_B`, `chair_couch_S`, `clipbook_crafts`, `curtains`, `curtains_s`, `cwreath_full`, `dumbell`, `flag`, `flag_L`, `flag_S`, `flamingo`, `headtrophy_boar`, `headtrophy_deer`, `headtrophy_goat`, `hexpillar`, `kt_chair`, `librarian`, `mannequin`, `mannequin1`, `metalTable`, `metalTable2`, `mirror`, `mirror1`, `mirror2`, `notebook`, `notebook_busterSpawner`, `notebook_halloween`, `notebook_paper`, `notebook_paper_enacros`, `notebook_paper_enasus`, `notebook_paper_fp`, `notebook_paper_INFO`, `notebook_paper_u`, `notebook_paperSheet`, `notebook_uneditable`, `obelisk`, `paper`, `paper_drawable`, `paperalien`, `pillow`, `poseableMannequin`, `poster`, `poster_0`, `poster_1`, `poster_2`, `poster_3`, `poster_4`, `poster_5`, `poster_6`, `poster_7`, `poster_8`, `poster_c`, `roadbarrier`, `rock`, `rug`, `rug_0`, `rug_1`, `rug_10`, `rug_11`, `rug_12`, `rug_13`, `rug_2`, `rug_3`, `rug_4`, `rug_5`, `rug_6`, `rug_7`, `rug_8`, `rug_9`, `rug_c`, `seat`, `sitBench`, `sitBreakroomTable`, `sitChair`, `sitChair1`, `sitCouchB`, `sitCouchL`, `sitCouchS`, `sitFoldChair`, `sitGardenChair`, `sitGizmo`, `sitLoungeChair`, `sitOfficeChair`, `sitPlasticChair`, `sitSeat`, `sitSturdyWoodChair`, `sitVillageBench`, `sitVillageChair`, `slab`, `slab_0`, `slab_1`, `slab_2`, `slab_3`, `sleepingbag`, `sleepingbag_blue`, `sleepingbag_brown`, `sleepingbag_mattress`, `sleepingbag_stolas`, `tunnelRock`, `wMannequin`, `woodentable_garden`, `woodentable_L`, `woodentable_M`, `woodentable_S`, `wreath`, `wreath_portal`, `xmasgift`, `xmasgift_pine`, `xmastree`

</details>

### Plushies, toys, easter eggs & entity props (88)

**Mount: Visual-only.** Physics props. None of their behaviours run (plush feeding, live erie plush, radiation props, runes and altars, teleport chamber, hole device).

<details><summary>All 88 Blueprints (prefix <code>prop_</code>)</summary>

`3cats`, `ABfriend`, `abplush`, `alien51`, `alienThing`, `argemmug`, `arirDisint`, `arirEgg`, `auuwoaa`, `berd`, `boarGray`, `carcass`, `cf_egg`, `deadDeer`, `dingus`, `dingus1`, `dingus2`, `dingus3`, `dingus4ugly`, `dingus5erie`, `dingusDies`, `dodec`, `dreamplush`, `duc`, `duende`, `easteregg`, `easteregg_bunnyOwn`, `egnops`, `erieHold`, `erieHold_evil`, `erieHold_good`, `eriePlush`, `eriePlush_superEater`, `fossCrys`, `furfurPaltar`, `furfurPaltar_1`, `furfurPaltar_2`, `furfurPlush`, `goose`, `grayFigure`, `grunt`, `h`, `holeDeviceCapsule`, `igp`, `impostor`, `jollyplush`, `kelCertificare`, `keldoll`, `kelplush`, `kelplush1`, `lambert`, `monikaPlush`, `moniquePlush`, `mothguy`, `partydemon`, `radArgem`, `radArgem_2`, `radArgem_3`, `radBarrel`, `radcube`, `rune`, `rune_0`, `rune_1`, `rune_2`, `rune_3`, `samplush`, `skypiece`, `soos`, `soos_norad`, `sskull`, `teleport`, `teleportChamber`, `unwiseArir`, `unwiseArir_2`, `unwiseArir_3`, `unwiseArir_4`, `unwiseArir_5`, `varg`, `wAlien`, `wAlien1`, `wAlien2`, `waShip`, `watoy`, `wendSkull`, `wgegg`, `wtotem_1`, `wtotem_2`, `wtotem_3`

</details>

### Other / test / uncategorised (25)

**Mount: Visual-only.** Test and helper Blueprints.

<details><summary>All 25 Blueprints (prefix <code>prop_</code>)</summary>

`arg`, `arg2`, `arg2_b`, `arg2_g`, `arg2_r`, `argbl`, `argc`, `argg`, `argm`, `argw`, `argy`, `asologoPiece`, `cargolift`, `Child`, `Child1`, `Child2`, `controllerVibroTest`, `dummy`, `focusTest`, `modelmanipulator`, `slitherUnderground`, `testboyforce`, `tutSec`, `underwaterTest`, `warparrow_0`

</details>

### Non-prop interactive Blueprints (machines and fixtures)

| Blueprint | VotV role | Mount |
|---|---|---|
| `woodchipper` | chips props into trash, gas-fuelled | Skipped (not placed in `untitled_1`; no component) |
| `trasher`, `baseCleaner*`, `undergroundGarbageSpawner` | trash/dirt generation and base cleanliness | Skipped |
| `sellBox`, `orderPlace`, `dronePoint` | selling and order drop points | Skipped (selling works only at the drone pad) |
| `atm` | withdraw physical money (`ui_atm`) | Visual-only |
| `3dPrinter_desktop`, `3dPrinterProcessor`, `printedObject` | 3D printer (`ui_printer`) | Skipped |
| `telescope`, `telescopeObject_*` (9) | look at planets (`ui_telescope`) | Visual-only |
| `radioBox`, `radiotower`, `coordRadarDish`, `windturbine` | infrastructure, see section 5 | Visual-only |
| `signalCam`, `securityTv`, `RCM_camera*`, `digcamMaster` | CCTV and camera rendering | Skipped |
| `fire`, `fire_white`, `greenfire`, `burningDebris`, `comp_flammable` | fire spread and burning | Skipped (only the player "burning" effect exists) |
| `nail*` (7), `weld`, `customWall*`, `customPlank` | nails, welds, built walls | Partial: hammer nails exist as the mount's own pins; no welds, no built walls |
| `cig*`, `effect_*` (8) | smoking and status effects | Implemented (`VotvEffects`) |
| `tool_*` (38) + `toolObject` | sandbox tool gun (remover, weld, spawn, resizer, ...) | Skipped (s&box's own tools stand in) |
| `minigame_platformer`, `mg_invaders` | arcade minigames | Skipped |
| `rgen_master`, `rgen_room` | room generator | Skipped |
| `teleBooth`, `tardis`, `portal*`, `wellTp`, `tpBottom`, `holeBottom` | teleporters and the hole | Skipped |

---

## 3. DataTables and the systems behind them

All 39 DataTables and 2 StringTables in the pak. Read = the mount parses the table from the pak at runtime.

| Table | Rows | Row struct | Mount | What is used / missing |
|---|---:|---|---|---|
| `list_breakableProps` | 182 | `struct_breakableProp` | Read | VotvCatalog/VotvBreakable: health, resistances, gibs |
| `list_caveSplines` | 12 | `struct_caveSplineSegment` | Read | CaveTable: procedural cave segments |
| `list_consoleText` | 7 | `RichTextStyleRow` | Read | UmgReader: console rich-text styles |
| `list_effects` | 8 | `struct_effect` | Read | VotvEffects: display name + stackable; the 8 effect actors are hand-ported |
| `list_food` | 155 | `struct_food` | Read | VotvSurvival: food/sleep/health per bite, uses (tolerance, taste, type, tick ignored) |
| `list_lootTable` | 13 | `struct_lootArray` | Read | VotvCatalog: container loot rolls |
| `list_props` | 2471 | `struct_prop` | Read | VotvCatalog: mesh, name, class, category, mass, heavy/canHold/canCollect. Ignored columns: description, price, craftTag, achievement, volumeMultiply, hidden, spoiler |
| `list_store` | 473 | `struct_store` | Read | VotvStore: laptop store rows, prices, categories, sizes (subcategory + achievementUnlock ignored) |
| `list_weightedObject` | 215 | `struct_objectProb` | Read | SignalCatalog: spawn weights (removeInAmbient ignored) |
| `list_objects` | 263 | `struct_spaceObject` | Partial | SignalCatalog: signalName, quality, frequency. Mesh/ring/asActor/rotation (sky objects, telescope) ignored |
| `list_shrooms` | 12 | `struct_shroom` | Partial | VotvEcology: ground-surface rows only; wall/mesh-surface rows and effectObject skipped |
| `list_signals` | 278 | `struct_signal_data` | Partial | SignalCatalog: size, price, unique, 4 audio levels. Images, text payloads, responses, polarity/location, special flags ignored |
| `list_events` | 69 | `struct_event` | Hard-coded subset | only the 16 ariralPrank rows are transcribed into VotvEventDirector.PrankRows; the other 53 story-day rows are unused |
| `list_physSound` | 55 | `struct_physSound` | Read at run time | step/impact/soft/damaged/destroyed by mesh slot-0 physmat ([physics-sounds.md](physics-sounds.md)); scrape/particles unused |
| `DT_RadioList` | 8 | `S_RadioChannel` | Ignored | 8 internet radio stations (obsolete radio plugin) |
| `DT_RadioList_obsolete` | 5 | `S_RadioChannel` | Ignored | obsolete |
| `Game` | 1 | `GameplayTagTableRow` | Ignored | gameplay tag table |
| `list_achievements` | 88 | `struct_achievement` | Ignored | 88 achievements: no tracking, popup or UI |
| `list_advancements` | 14 | `struct_achievement` | Ignored | 14 advancements: laptop Advancements tab is empty |
| `list_caveSegments` | 12 | `struct_caveSegment` | Ignored | old cave generator (caves2/list_caveSplines is the live one) |
| `list_charactersSignalResponse` | 3 | `struct_characterResponse_v21` | Ignored | Dr. Max/Ken/Ena email replies to sold signals not generated |
| `list_craftRecipes` | 189 | `struct_crafting` | Ignored | 189 recipes: no crafting at all |
| `list_customwalls` | 18 | `struct_customwall` | Ignored | 18 wall-builder materials |
| `list_emailCharacters` | 4 | `struct_characterEmailProfile` | Ignored | email avatars/profiles |
| `list_emailEmojis` | 36 | `RichImageRow` | Ignored | email rich-text emoji |
| `list_emailText` | 1 | `RichTextStyleRow` | Ignored | email text style |
| `list_equipment` | 34 | `struct_equipmentWear` | Ignored | 34 wearables: no equipment slots |
| `list_farmPlants` | 57 | `struct_farmPlant` | Ignored | 57 plants: no farming |
| `list_help` | 104 | `struct_help` | Ignored | 104 help topics: no help UI |
| `list_kerfurDrip` | 12 | `struct_kerfurDrip` | Ignored | 12 Kerfur accessories/outfits |
| `list_keybinds` | 75 | `struct_keybind` | Ignored | 3 binds mirrored by hand (fire/drop/rotate); no rebinding UI |
| `list_patreonText` | 7 | `RichTextStyleRow` | Ignored | credits styles |
| `list_signalEmailResponse_obsolete` | 15 | `struct_SignalEmailResponse` | Ignored | obsolete in VotV too |
| `list_specialResponses` | 7 | `struct_scientistSpecialResponse` | Ignored | 7 scripted scientist replies to special signals |
| `list_subtitles` | 18 | `struct_subtitle` | Ignored | tutorial subtitles |
| `list_tools` | 38 | `struct_toolData` | Ignored | 38 sandbox tool-gun tools |
| `list_UItext` | 1 | `RichTextStyleRow` | Ignored | UI text style |
| `list_weapons` | 62 | `struct_weapon` | Ignored | 62 melee weapon rows (montage, damage, reach, force) |
| `localizedTextStringTable` | ? | `` | Ignored | StringTable (not a DataTable); localisation not read |
| `SpeedUnitData` | 6 | `SpeedUnit` | Ignored | vehicle plugin |
| `stringtable_common` | ? | `` | Ignored | StringTable; not read |

Systems with no mount code at all, by the table that defines them:

| System | Defined by | Also needs |
|---|---|---|
| Crafting | `list_craftRecipes` (189) | `prop_workbench*`, `ui_crafting`, `uiwindow_craftingBook`, `craftTag` column of `list_props`, blueprints |
| Daily tasks | `daynightCycle.createNewTask`, `dailyTaskDriveSize`, `sendDriveBox` | drive boxes by drone, hashcode report, `list_help` topics `dailyTasks`, `dailySignalTask`, `failedDailyTask` |
| Scientist emails | `list_charactersSignalResponse`, `list_specialResponses`, `list_emailCharacters`, `list_emailEmojis` | the mount writes its own generic "Dr. Bao" mails |
| Achievements / advancements | `list_achievements` (88), `list_advancements` (14) | `ui_achievements`, `ui_achievementPopup`, laptop tab, `trigger_achievement` |
| Farming | `list_farmPlants` (57) | `growingPlant_*`, pots, watering, fertilizer, compost |
| Fishing | `prop_fish*`, `prop_fishbait*`, `fishingDropSpot`, `fishChartWeightsSpawn` | no table; weights are in Blueprints |
| Cooking | `prop_cookingFood_*`, `kitchen`, `UI_oven` | `list_food` taste/type/tick columns |
| Equipment | `list_equipment` (34) | `ui_playerInventory` equipment slots |
| Melee combat | `list_weapons` (62) | montages, damage, reach |
| Wall building | `list_customwalls` (18) | `prop_wallbuilder*`, `customWall*` |
| Kerfur cosmetics | `list_kerfurDrip` (12) | 27 Omega skins |
| Help | `list_help` (104) | `ui_help` |
| Keybinds | `list_keybinds` (75) | `ui_keybinds` |
| Saves | `saveSlot`, `save_main`, `save_settings`, `struct_save` | nothing in the mount persists between sessions |

---

## 4. Entities, NPCs, story days and random events

### What the mount has

| Mount piece | Covers |
|---|---|
| `VotvKerfur` | wheeled Kerfur: follows, fixes server racks, battery and charging cord |
| `VotvKerfurOmega` | Kerfur-Omega: follow, idle, patrol, fix servers, hashcode report, transformers |
| `VotvAriral` | one cloaked Ariral with 7 modes (prank, stalk, throw, slap, steal, lights, door) and reputation maths |
| `VotvNpcSync` | mannequin waves (map mannequins step when unobserved), one roaming deer, the den's night antibreather stand-in (spawned by VotvAntibreatherDen) |
| `VotvEventDirector` | ambient events `ufo`, `flicker`, `ariral`, `spooky`, `mannequin`, `prank`; the 16 Ariral prank time slots; 6 of the 41 distinct prank-pool entries can run (`arirFollower`, `susArir`, `falseEnter`, `lightswitch`, `rockThrow`, `alienSounds`) |

### Story-day events (`list_events`, 69 rows)

Format: event [day hh:mm]. **None of these run except the `arirInteraction_*` slots.**

| Days | Events |
|---|---|
| 1 to 7 | starRain [d1 00:17], solar [d3 00:10], ventCrawler [d4 23:27], peace [d5 23:14], picnic [d7 00:44], break_RomeoSierra [d7 01:44] |
| 8 to 14 | arirInteraction_0 [d8], arirSignal [d8 18:00], destroyPicnic [d9], arirSpk [d10], ventKnocker [d11 00:38], picSignal [d11 23:10], arirShip [d12 00:01], arirInteraction_1 [d13], wisps [d13 19:17], enasus [d14 08:49], arirBuster [d14 17:00] |
| 15 to 21 | arirInteraction_2 to _8, treehouse_0 to _5 [d16 to d21, midnight], agrav [d16 01:00], break_Victor [d16 01:11], enacros [d19 08:49], break_Victor2 [d19 01:02] |
| 22 to 28 | arirInteraction_9, _10, _14, _15, toeStab [d23 02:03], salt [d24 18:00], cookier [d24 05:30], obelisk [d24 15:40], arirSat_0 to _2 [d25 11:00 to 13:00], earthTp [d26 11:27], looker_0-1 to looker_4-1 [d27 20:00 to d28 04:00] |
| 29 to 35 | piramid_sig [d29 18:00], piramid [d30 18:00], dreambase [d30 18:00], arirInteraction_13 [d31], tentacleBalls [d32 18:00], arirInteraction_11 [d33], soltoClean [d34 19:00], arirInteraction_12 [d35] |
| 36 to 47 | morningGay [d36 10:50], borgRozital [d37 11:00], rozitalHole [d38], fallbody_0 [d39 23:11], fallbody_1 [d40 04:18], fallcar_0 [d41 22:28], graysforest [d42 17:01], graystank [d43 18:01], boarwar [d46 03:00], call0 [d47 00:01] |

Missing story pieces behind those rows: the Ariral ship arrival and tower visit (`arirShip*`, hidden but never played), the treehouse build stages (`treehouse.setStage`, 6 stages), the dish-break events (`trigger_breakDish`, 3 placed), anti-gravity (`trigger_agrav`), the wisp swarm, the obelisk and pyramid (`piramid2`, `obelisk`, camera shakes), tentacle balls, the Rozital borg and hole, falling bodies and car (`fallingBody`, `ufoDropper_*`), the grays (`grayboar`, `grayEventController`, `boarInvasion`), the scientist-triggered signals (`enasus`, `enacros`, `picSignal`, `arirSignal`, `piramid_sig`) and the final call.

### Creatures and NPCs not in the mount

| Group | Blueprints |
|---|---|
| Arirals (beyond the one follower) | `npc_ariral_pigBeater`, `npc_ariral_shooter`, `npc_arirGunStealer`, `arirSlapper`, `fuelingArir`, `arirTrasher`, `alienJump`, `ufoAlienDropper`, `ufoAbducter`, `event_arirTreehouseSleep`, `ariralRepEventHandler` (reputation events and gifts) |
| Base stalkers | `ventCrawler`, `insomniac`, `humpscare`, `noiser`, `lockerguy`, `lockerCorpse`, `screamingCorpse`, `figura`, `mann` (walking mannequin), `wMannequinSpawn` (29 placed), `fridge` (entity), `eriePlushLive` (good/evil), `murderKerfur`, `kocker`, `sobber`, `spooker` |
| Forest and night | `fossilhound`, `eyer`, `killerwisp`, `killerlamb`, `wisp` (9 colours), `stepper`, `walkingTree`, `cookier`, `goreSlither`, `funguy`, `orborb`, `drballsack`, `eg`, `rufus`, `thiccfus`, `poolwalker`, `jellyfish`, `ghostcar`, `gost`, `ominousBunny`, `superHolyShitAngryBunny`, `tomtenisse`, `nisse_soul`, `goat`, `deer_ded`, `birber`, bees/wasps (`waspSwarm`, hives), `cockroachMaster`, fireflies |
| Antibreathers | `antibreather` proper (the mount's is a roaming statue stand-in), `antibreather_angry`, `eriebreather` |
| Large and late-game | `piramid2`, `obelisk`, `tentacleBall` (+hostile), `kavotia` (+patrol controller), `kelura`, `igetis`, `rozitBorg`, `rozShip`, `centipedeHead` / `wolfgangJr` / `parentWolfgang`, `grayboar` (+overcharged), `firetank*`, `npc_krampus`, `superAlien` |
| Zombies and halloween | `npc_zombie` and 14 variants, `zombieHordeController`, `halloweenMaster`, `halloweenPumpkin` |
| Kerfur variants | 27 `kerfurOmega_*` skins, `skerfuroWalk*`, `kerfusPawn` (possessable Kerfur) |
| UFOs | `ufo_ballfo`, `ufo_boofo`, `ufo_joel`, `ufo_pillfo`, `ufo_trifo`, `morningUfo`, `hoelUfoAttack`, `skyUfo` (the director flies meshes across the sky; none abduct, drop or beam) |

### Random events, tickers and triggers

- **Tickers (31, all missing):** beehive, bush, deer, tree, firefly, wisp, yellow-wisp, fossilhound, insomniac, mannequin, sus-hole, hexahive, easter-egg and roach spawners; `ticker_disher` and `ticker_dishUncalib` (dish drift), `ticker_serverBreaker`, `ticker_flickerer`, `ticker_eyeburn`, `ticker_eyers`, `ticker_gost`, `ticker_kerf`, `ticker_surveilanceMaster`, the three food tickers (hallucination, sleep, tolerance). The mount replaces dish drift, server breaks and light flicker with its own timers.
- **Scripted events (missing):** `event_fleshRain`, `event_funnyGascans`, `event_lightsTurnoffer`, `event_passwordGuesser`, `event_trashPiles`, `event_vaccine`, `event_arirFuelsAtv`, `event_arirStealsGun`, `event_bottomHoleController`, `event_consoleWrite`, `event_fossilBoarWar`, `redSkyEvent`, `skyFallingEvent`, `badSun`, `blackFog`, `superFog`, `lightningStrike`, `moabMortar`, `artilleryMissle`, `generatorFuckuper`.
- **Triggers (72 Blueprints, 0 run):** in `untitled_1` alone: 51 `trigger_spawnProp`, 42 `trigger_lightRoot`, 23 `trigger_box_N`, 19 `trigger_TBoxActivator`, 8 `trigger_forceObject`, plus achievement, alarm, bed event, blood skeleton, big roar, forest moan, jam door, locker looker, solar boom, teleporter, vehicle teleport, wisp swarm, falling sky, Ariral egg and following-Ariral triggers.
- **Paranormal layer:** 13 `paranormalSpot`, `comp_paranormal`, `comp_emf`, EMF reader: missing.

### Dreams (all missing)

`dream_boulders`, `dream_burger`, `dream_climb`, `dream_dreambase`, `dream_fill`, `dream_jump`, `dream_mann`, `dream_room`, `dream_run`, `dream_ufo`, `dream_wend`, with `dreamer`, `ufoDreamer`, `wendigoDreamer`, `bedEvent`, `trigger_bedEvent` and `playerSleepingPawn`. Sleeping in the mount is a fade that restores stats.

The sublevels `sl_woid`, `sl_place`, `sl_alexpdim`, `sl_goop` and `sl_poopDim` are in the pak and never loaded by the mount (only `sl_caves` has a counterpart). What uses them was not checked.

---

## 5. Base rooms, infrastructure and world landmarks

### Alpha base

| Area | Works | Missing |
|---|---|---|
| Signal room desk | Coordinates, Download, Processing, Playback screens with 3D controls; drive slots; back panels; module slots; desk breakers | Module effects for most of the 17 modules (only Global alert, auto-processing, auto-polarity, autosave and hot swap change anything); spectrogram; storm filter; lightning prediction; log tape compression; keyboard remote |
| SAT terminal (root + 24 huts) | VotV command set, calibration, targeting, `sv.hash` | Hashcodes have no consumer: no daily report to fill or send |
| Radar console | 2D radar, filters, contact logs | The radar modules (colours, alarm, radius, path, radial ping) plug in but change nothing |
| Laptop (`ui_laptop`) | Boot, Upgrades (5 slots), Signals database with playback, Email, Store with cart and drone delivery, Components (lamps only) | Advancements tab, Cams tab (CCTV), Pics tab (photos), Floppy tab, video browser, shop subcategories and favourites, the remaining upgrade slots, breaker toggles from the laptop |
| Server room (30 `serverBox`) | Racks break at random, blink, math minigame repairs, Kerfur repairs | The other minigame types in `ui_serverMinigame` (pipes, Simon, sliders, maze, bit-fit, wires, hack symbols, number), floppy insert/eject/processing, rack damage and health, physical server upgrades (`prop_serverUpg_1..3`), `serverBox_dish` |
| Tape wall (`wallunit_tapes`, `wallunit_console`) | Mesh | Log tape reels (big/small), data reels, tape boxes |
| Power (`powerControl`, sockets, cords) | Breakers, 59 sockets, cords for translated appliances, shocks on hot module swap | 27 of 32 cords; portable generator; power cuts as events; `prop_serverBreaker` |
| Garage | Roller door and button, ATV, cargo lift | Workbench crafting, ATV repair and wheels, car battery charger, tool wall |
| Basement / cremator | Cremator burn, gas, valve; secret wall; water volumes | Basement flooding (`waterVolume_basementFlooder`, `burstWaterPipe`, `basementDrain`), fireballs, wine cellar |
| Bedroom / lockers | Beds (sleep), lockers open, personal lockers | Dreams, alarm clock (`ui_alarmClock`), `locker_death` |
| Kitchen / break room | Microwave timer, sink, fridge doors hinge, food eating | Oven and stove (`kitchen`, `UI_oven`, oven wire fix), coffee machine, vending machines, fridge cooling, cooking |
| Bathroom | Sinks, toilets | Shower (2 placed), soap washing, plunger |
| Security | Doors, keypads with real codes, keycards, pry | CCTV: 11 `signalCam`, 3 `securityTv`, alarm lamps (11), `trigger_alarm` |
| Roof / vents / balcony | Vents unscrew; ladders | Vent crawler, roof entities, lightning rods, `baseLightningRod` |
| Cleanliness | 802 grime decals drawn and scrubbable with the sponge; trash piles bag and throw | 392 `trashBitsPile` (broom/vacuum), 134 cracks (wall fixer), re-dirtying over time, dumpsters and bins, pay for cleaning |

### Infrastructure outside the base

| Landmark | VotV (0.9.0n) | Mount |
|---|---|---|
| 3 coordinate radar towers (`coordRadarDish`) | Health and breakdown (`breakdown`, `broken_fire`), reset lever, a switch puzzle (`genPuzzle`, `switchSwitch`, `switchNeighbors`, `Scramble Radar Dish`, `solvePuzzle`), fuses (`genFuses`, `insertFuseIn`, `countFuses`), broken light, explosion damage | Visual-only. `cr.check` prints a fixed health of 4. The 10 placed `prop_fuse` are inert |
| Radio tower (`radiotower`) | Breakdown, lever reset, the same puzzle and fuse set, blinking lights, drone goes offline when it is down | Visual-only. `tw.check` prints "Online, health 4"; the drone console never reads OFFLINE |
| 3 transformers (`generator`, `transformerMGPanel`, `generatorBuilding`) | Door, damage, upgrades, and the knob/slider minigame (`uiwindow_transformerScreens`) | Partial: charge drains, one button press restores 100% |
| 24 satellite dishes + huts | Calibration, breaks, repair | Implemented except break events |
| Delivery drone | Orders, sells, timer | Implemented (kinematic flight) |
| 4 wind turbines | Turn with wind, overlap logic | Static |
| Power poles (21), lightning rods (20) | Short-circuit effects, lightning strikes | Static |
| Sirens, alarm lamps | Sound and spin on events | Static |

### World landmarks

| Landmark | Mount |
|---|---|
| Caves (`sl_caves`, cave generator) | Implemented: procedural tunnels, veins, crystals, radiation, antibreather stand-in |
| Bunker (`bunkerHatch`, alpha bunker keypad) | Hatch drawn, does not open; stairwell hole cut |
| Ariral treehouse and camp | Drawn at one stage; its 58 scripted props, stages, gifts and occupants are missing |
| Stonehenge / altar (`altar`, `altarPortal`, rune zones) | Drawn; no ritual, runes or portal |
| Church, village, bunkhouses, gates | Drawn; doors mostly static |
| The hole (`holeBottom`, `tpBottom`, `event_bottomHoleController`) | No teleport or bottom event |
| Lake, river, sewers | Swimmable water; no current (`riverFlow`), no lake glow event, no fishing spots |
| Well, tele-booth, portals, `TheDoor` | Drawn or skipped; none teleport |
| Telescope hill | Drawn; cannot be used |
| Sky objects (`spaceRenderer`, `newsky`, planets) | Replaced by the s&box sky; no stars, moon phases or signal objects in the sky |
| Sandbox maps, tutorial | 15 maps load; tutorial hints and `triggerTutorial_*` do not run |

---

## 6. UI, audio, VFX and shaders

### UI (176 widget Blueprints)

Translated through `UmgPanel` today: `ui_consolesAtlas` (desk screens), `ui_console`, `ui_radar`, `ui_laptop`, and the slots `uicomp_emailSlot`, `uicomp_signalSlot`, `uicomp_signalMenuSlot`, `uicomp_shopSlot`, `uicomp_shopCartSlot`. The mount's HUD, hotbar, inventory, container, paper, admin and server-math windows are hand-built s&box panels, not the VotV widgets.

| Missing UI | Widgets |
|---|---|
| Menus | `ui_menu`, `ui_settings` (+7 settings slots), `ui_keybinds`, `ui_langs`, `ui_saveSlots`, `ui_quicksave`, `ui_resetSave`, `ui_gamemode`, `ui_gameRulesList`, `ui_credits`, `ui_disclaimer`, `ui_exitConfirm` |
| Player HUD | `ui_UI` (the real HUD), `ui_hint`, `ui_hints`, `ui_subtitles`, `ui_damageIndicator`, `ui_hovertext_*`, `ui_radialText`, `ui_objectActionButton` (action wheel), `ui_minimap`, `ui_coordArrow`, `ui_deathscreen`, `ui_gameoverScreen`, `ui_blackout`, `ui_flashbang`, `ui_bloodLossBlur` |
| Inventory | `ui_playerInventory` with equipment and container slots |
| Server and tower minigames | `ui_serverMinigame` (only the math type is rebuilt), `ui_serverMinigameNumber`, pipe/Simon/slider/maze/bit-fit/wire/hack components, `ui_boltMinigameTest`, `uiwindow_transformerScreens` |
| Crafting and cooking | `ui_crafting`, `ui_craftItem`, `uicomp_recipeItemSlot`, `uiwindow_craftingBook`, `UI_oven`, `ui_ovenWire` |
| Media | `ui_tvInterface`, `ui_radioInterface`, `ui_videobrowser`, `uicomp_videoSlot*`, `ui_vcam`, `ui_vcamOverlay`, `uicomp_camSlot`, `uicomp_photoSlot`, `ui_telescope` |
| Maps and navigation | `ui_carmap` (ATV map), `ui_minimap`, `ui_handradar`, `ui_atlasDishesStatus`, `ui_coordinates`, `ui_placeTp` |
| Progress | `ui_achievements`, `ui_achievementPopup`, `uicomp_advancementSlot`, `ui_stats`, `ui_help` (104 topics) |
| World devices | `ui_atm`, `ui_safe`, `ui_printer`, `ui_alarmClock`, `ui_notebook`, `ui_paperDraw`, `ui_objectUpgrades`, `ui_signalName` |
| Sandbox | `ui_spawnmenu`, `ui_cheatMenu`, tool parameter widgets, colour/texture pickers |
| Minigames | `ui_arcade_invaders`, `umg_invaders`, platformer |

### Audio

| System | Mount | Missing |
|---|---|---|
| One-shots, loops, signal audio | `VotvAudio`, `VotvSound` | - |
| Room ambience | 107 room volumes | Reverb (20 `ReverbEffect` presets; the room's preset name is read but not applied), sound mixes (`smix_rain`, `smix_underwater`, `smix_dream`, explosion deafness) |
| Outdoor ambience | forest day and night beds, river | birds, crows, bugs, wind hits, thunder, winter and halloween sets |
| Physics audio | `list_physSound` row per mesh physmat | scrape (no sliding-contact audio), particles, Blueprint physmat overrides |
| Footsteps | per-surface, guessed | landscape layers and per-mesh physical materials |
| Music | none | 31 tracks (`votv_0001`, the four `amb2_*` day-part tracks, menu and event themes) |
| Voices | none | subtitles (`list_subtitles`), `effects/voices` |
| 12 `AmbientSound` actors in the level | skipped | - |

### VFX, weather and shaders

| System | Pak | Mount |
|---|---|---|
| Weather | `daynightCycle` rain, lightning, fog, snow, seasons, wind (`causeRain`, `timerLightning`, `fogEvent`, `superFogEvent`, `updSeason`, `setWindParameters`); `weatherFogController`; `eff_rain`, `eff_snow`; `params_weather` | None. Clear sky always |
| Particles | 291 systems: fire, sparks, smoke, steam, bubbles, blood, breaks per material, exhaust, fireflies, aurora, beams | None translated (the 7 placed `Emitter` actors are dropped) |
| Decals | grime, blood, cracks, posters, murals | Drawn; sponge fades grime. No new decals at runtime: no footprints (`fprints`), blood drips (`bloodDecalMaster`, `blooder`), scorch marks, oil or puddles |
| Fire | `fire`, `comp_flammable`, extinguisher | None |
| Post-process | 30 materials: camera filters (`pp_camEffect_*`), radiation noise, dither, outline, `pp_megasun`, `pp_red`; `params_pp` | None. Status effects use the mount's own screen tints |
| CRT screens | `mat_tvscreen`, scanline instances, curved monitor meshes | Screens are flat WorldPanels on the glass; no scanlines, curvature or oscilloscope traces (`mat_frequency`, `mat_polarity` are forced dark) |
| Cameras and render targets | CCTV, TVs, video camera, photos, mirrors, telescope, `spaceRenderer` | None |
| Video | 29 `MediaPlayer`, 16 TV channels | None |
| Skeletal animation | 226 sequences, 73 anim Blueprints | Skeletal meshes are drawn rigid in bind pose (garage, drone, robots) |
| Ragdolls | player ragdoll, body bags, zombies | Local tumble only |

---

## 7. Prioritized roadmap

Ranked by player impact per unit of work. Each item names the pak pieces it needs.

### Tier 1: core VotV loop and immersion

1. **Daily task loop.** `daynightCycle.createNewTask` / `dailyTaskDriveSize` / `sendDriveBox`: a daily signal quota, the drive box by drone, hashcode report hand-in, pay and failure mail. The pieces around it already work (signals, drives, drone, `sv.hash`, email, credits).
2. **Scientist email replies.** Read `list_charactersSignalResponse` and `list_specialResponses` when a signal is sold. Small reader, large payoff: it is the game's narrative voice.
3. **Saving.** Nothing persists. At least credits, day, upgrades, signal database and inventory need a save, or no long loop is playable.
4. **Weather.** Rain, fog and lightning from `daynightCycle`, with `eff_rain`, thunder and `smix_rain`. It also unlocks the storm-filter and lightning-prediction modules.
5. **Coordinate towers and radio tower (0.9.0n).** Health, breakdown, lever, switch puzzle and fuses on `coordRadarDish` and `radiotower`, then real `cr.check` / `tw.check` and the drone going offline. Makes the placed `prop_fuse` useful.
6. **Server minigame types and transformer minigame.** The remaining `ui_serverMinigame` modes and `transformerMGPanel` / `uiwindow_transformerScreens`.
7. **Music and outdoor ambience.** The `amb2_*` day-part tracks, birds, wind, thunder, the event themes. Cheap and changes the mood more than anything else here.
8. **Medkits and bandages.** `prop_medkit_*` heal, bandages stop `bloodLoss`. The effect system already exists.

### Tier 2: iconic mechanics, tools and base life

1. **Laptop tabs:** Cams (11 `signalCam` + `securityTv`), Advancements, Floppy, Pics.
2. **Floppies, server floppy slots and log tapes:** `prop_floppyDisc*`, `serverBox.insertFloppy`, `wallunit_tapes` reels.
3. **Crafting:** `list_craftRecipes` + `prop_workbench` + `ui_crafting`. Unlocks Kerfur-Omega building, scrap, fuses and nails.
4. **Cleaning tools:** broom/vacuum for the 392 `trashBitsPile`, wall fixer for 134 cracks, bins and dumpsters, cleaning pay, re-dirtying.
5. **Cooking and kitchen:** oven, microwave cooking, coffee machine, vending machines, fridge spoilage.
6. **Lighting items:** glowsticks (crack, throw), flares, candles and torches, battery drain.
7. **Equipment slots:** `list_equipment` (backpack, night glasses, hazmat, compass, Geiger, EMF, jetpack).
8. **ATV extras:** digital map (`atvMap`, `ui_carmap`), wheels, battery swap, radio.
9. **Wall building and nails:** `prop_wallbuilder`, `list_customwalls`, nail types, welder.
10. **Remaining module effects** and the unused upgrade slots.
11. **Shower, ATM and physical money, mailbox, safe code lock, telescope.**

### Tier 3: entities, story events and world secrets

1. **Story-day scheduler** reading all 69 `list_events` rows (the prank scheduler already walks the clock).
2. **Ariral arc:** ship arrival, treehouse stages and the 58 `propSpawner_editor` props, reputation gifts, remaining prank-pool entries.
3. **Base stalkers:** vent crawler, insomniac, wandering mannequins, locker events, light-out events.
4. **Forest threats:** fossilhound, eyer, killer wisp, wisps, the real antibreather, gore slither.
5. **Scripted set pieces:** dish breaks, anti-gravity, falling bodies and car, obelisk and pyramid, tentacle balls, Rozital, grays and boar war.
6. **Spawn triggers:** `trigger_spawnProp` (51) and the trigger network that drives them.
7. **Dreams** and their sublevels.
8. **World secrets:** bunker hatch, the hole, altar and runes, well and portals, basement flood.
9. **Skeletal animation** (needed by nearly every creature above; today all skeletal meshes are rigid).

### Tier 4: polish, minigames and deep content

1. Particles (fire, sparks, smoke, steam, bubbles, break effects) and runtime decals (footprints, blood, scorch).
2. Fire and extinguishers (`fire`, `comp_flammable`).
3. CRT shader (scanlines, curvature), oscilloscope traces, post-process filters, radiation noise.
4. Menus: pause, settings, keybinds, help (104 topics), achievements (88).
5. Farming (57 plants) and beekeeping.
6. Fishing (rod, 22 fish, 18 baits).
7. Weapons and fun guns (104 Blueprints), melee table (62 rows).
8. Wiring system (43 `wireComponent` parts).
9. Cameras, photos, video camera, TVs with 16 channels, radio stations.
10. Kerfur cosmetics and the 27 Omega skins.
11. Arcade minigames, 3D printer, room generator, seasonal content (halloween, christmas, easter), zombies.
12. Turning wind turbines, working clocks, mirrors, curtains.
