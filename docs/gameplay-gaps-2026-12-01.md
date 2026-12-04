# VotV gameplay gaps · 2026-12-01

The comparison uses the installed 0.9.0n pak. I ran `tools/probe classes` on `untitled_1` and `tutorial3`, enumerated the full `_C` placement inventory with `allclasses`, and used `tools/kismet-dump` on the named Blueprints and data tables. Rows group related Blueprint actors into work items. S is a local change, M crosses a few subsystems, and L requires substantial new simulation, networking, or state persistence. Multiplayer relevance reflects the effect on co-op play.

| Gap and pak evidence | Size | Multiplayer relevance |
| --- | --- | --- |
| Dated story orchestration (`list_events`, `trigger_eventer.runEvent`, `eventSpawnerPivot`) has 69 scheduled rows, but the picnic, treehouse stages, Ariral sabotage, looker chain, dreams, and other beats still use generic effects or partial handlers. | L | High · shared triggers, world changes and late-join state |
| Encounter scripting (`grayEventController`, `piramidSpawner`, `tentacleBallsFollower`, `roz_anim`, `antibreatherSPawner`) needs the encounters' actors, movement, targeting, consequences, and cleanup. | L | High · host-owned threats and shared outcomes |
| Kerfur possession (`kerfusPossessor` timer and spawn functions) is missing from the working Kerfur/Kerfur-Omega repair and control loops. | M | High · shared robot state and encounter |
| Bad Sun and other lethal anomalies (`trigger_solarBoom`, `bs_spawner`, `greenFireSpawner`) have portions of their lighting/audio represented, with their exposure, hazard, and recovery rules still missing. | L | High · territory, damage and survival |
| Spatial event and reward triggers (`trigger_achievement`, `trigger_eventer`, `trigger_spawnFollowingArir`, `trigger_wispSwarm`, `trigger_jamDoor`) need specific overlap conditions and per-trigger repetition rules. | M | High · simultaneous triggers and replicated consequences |
| Secret routes and puzzles (`earthRuneZone`, `airRuneBox`, `waterRuneTrigger`, `altarPortal`, `wellTp`, `warpbox`) need progression rules and transitions beyond the working cave entry. | L | High · shared unlocks and individual or group transport |
| Seasonal and ending content (`easterZone`, `easterEggSpawn`, `halloweenPumpkinLocation`, ending and seasonal entries in `list_achievements`) lacks the hunt, encounters, and completion flow. | L | Medium · shared rewards and encounters |
| Mode and tutorial progression (`mainGamemode`, `ui_saveSlots`, `tutorialHint_C` in `tutorial3`) needs mode-specific rules, tutorial hint triggers and session completion. | L | Medium · onboarding and session rules |
| Full world and player persistence (`saveSlot`, `struct_save`) needs slot management, per-peer inventories, moved/spawned props, device settings, vehicles, plants, signals, and pending work beyond today's shared state and host inventory. | L | High · shared progress and reconnects |
| Achievement and advancement producers (`list_achievements`, `list_advancements`, `trigger_achievement`) need authoritative hooks for discoveries, catches, purchases, stunt counters, chores, and mode completions. | L | High · attribution and shared cash awards |
| Inventory transactions and construction (`propInventory`, `pryingCrowbar`, `comp_wallAttachable`) still need authoritative ownership, conflict handling for simultaneous pickups, and shared nail/attachment state. | L | High · shared props and persistent builds |
| Base flooding and plumbing (`burstWaterPipe`, `basementDrain`, `waterVolume_basementFlooder`) need mutable water level, blockage, breaker and repair behavior. | M | High · shared access and hazards |
| Fixture cleaning (`sink`, `toilet`, `prop_shower`, `prop_biotoilet`) has basic use but lacks persistent grime removal, cleaning completion, and the associated awards. | M | Medium · shared chores and rewards |
| Retail device parity (`atm.withdraw`, `prop_vending`, `prop_vending_soda`, `prop_coffeevending`) needs the original denomination selection, product controls, and device-specific inventory. | M | Medium · shared economy |
| Kitchen and refrigeration (`kitchen`, `fridge`, `prop_container_minifridge`) need separate cooking zones, appliance damage/repair and persistent food cooling. | M | Medium · shared supplies and appliance state |
| Woodchipper and waste processing (`trasher`, `actorChipPile`, `list_advancements.chipper`) need item intake and material output beyond bin disposal. | M | High · consumes and produces shared items |
| Beekeeping (`ticker_beehiveSpawner`, `prop_waspnest`, `prop_jar_honey`) needs hive spawning, bees, upkeep and harvest. | M | Medium · shared production and hazards |
| Farming and ecology parity (`growingPlant`, `sugarcaneGrower`, `prop_compostBucket`) needs crop-specific and compost cycles beyond planting, generic growth and harvest. | M | Medium · persistent shared resources |
| Wildlife and carcass behavior (`deer`, `goat`, `prop_carcass`, `meatEater`) needs wildlife AI, ecological interactions, and persistent carcass consequences. | L | Medium · shared roaming actors and loot |
| Held detectors and photographic anomalies (`comp_emf`, `comp_paranormal`, `paranormalSpot`, `comp_photographic`, `prop_camera_cursed`, `prop_gdetec`) need field readings and trigger/photo behavior beyond radiation, digging detectors, and CCTV. | M | Medium · local displays, shared anomaly evidence |
| Telescope optics (`telescope`, `telescopeObject_*`, `spaceRenderer`) need a steerable sky view with visible celestial objects beyond the modal's receiver returns. | M | Low · local view of shared time |
| Drive eraser (`signalDriveEraser.driveIn/driveOut`) needs the physical drive slot, erase cycle, and ejection. | S | Medium · shared inventory and signal records |
| Standalone power and charging (`prop_generatorP`, `prop_carBatteryCharger`, `baseLightningRod`) need independent circuits, battery charging, and lightning interactions beyond current transformers, sockets, and ATV battery drain. | M | High · shared infrastructure |
| ATV recovery and rewards (`prop_winch`, `atvMap`, stunt entries in `list_achievements`) need the winch and verified stunt recognition beyond riding, upgrades, cargo and dashboard functions. | M | Medium · vehicle ownership and towing |
| Robot navigation parity (`kerfusPossessor`, Kerfur repair actors, and nav placements) needs pathfinding around scenery and recovery beyond Kerfur's current hop when stuck. | M | Medium · consistent host AI paths |
| Arcade (`mg_invaders`, `umg_invaders`, `vpcmg_controller`) needs the standalone input, scoring and session flow. | M | Low · local play, optional shared score |
| Custom asset preview/printing (`3dPrinterProcessor`, `propProcessor`, `objectRenderer`) needs the model preview, queue, and output pipeline. | L | Medium · local authoring, replicated outputs |
| Help browser parity (`ui_help.search`, `generateList`, `list_help`) needs search and source formatting for the grouped text list, which currently hides six spoiler rows. | S | Low · local help |

The class inventory includes generic prop, mesh, and helper instances. The list groups those by observable behavior and excludes purely decorative variants.

The event switch has 27 named cases and 16 rows that share the Ariral prank handler. The 26 rows that still reach the generic spooky effect are `peace`, `picnic`, `destroyPicnic`, `arirSpk`, `arirBuster`, `treehouse_0`–`treehouse_5`, `toeStab`, `salt`, `cookier`, `arirSat_0`–`arirSat_2`, `earthTp`, `looker_0-1`–`looker_4-1`, `dreambase`, `soltoClean`, and `morningGay`.

Store purchases: [store-parity.md](store-parity.md) maps all 473 `list_store` rows to what the port gives the bought copy. Seven rows whose machines are not ported (woodchipper, wall builder, both battery chargers, both 3D printers, compost bucket) are hidden from the laptop until their systems exist.
