# Achievements and advancements

Status of every row of `list_advancements` (14) and `list_achievements` (88) against the port, 2026-12-03. Source of truth is VotV's own bytecode: `progressAchievement(id, ...)` and `progressAdvancement(id, ...)` calls in `tools/kismet-dump/out/*.kismet.txt` (plus a scratch dump of the other Content blueprints whose name table holds an id). `@N` is the bytecode offset of the call inside the named blueprint. The producers live in `VotvAdvancements` (`votv/Code/Multiplayer/VotvAdvancements.cs`).

## How producers work in co-op

- Progress is the base's, not a player's: one host-side map of id -> count, saved with the world (`VotvSave.Advancements`), awards points through `VotvReceiver.AddPoints`, and toasts every player. VotV is single player, so there is no per-player attribution to copy.
- `VotvAdvancements.Record( scene, id, delta )` is host-only (it returns on a client). Use it where the host already decides the outcome (kitchen, spawners, the day clock, collect, ecology).
- `VotvAdvancements.Report( scene, id )` is for an event only one player's machine decides (their death, an item they used). The host records it directly; a client sends `RequestReport`, which the host accepts only for the ids in `ClientReportable`. shortcut: the host trusts those reports (one-shot unlocks, award at most the row's points once). A client could unlock them early by crafting the RPC.
- `burger` finishing (21 of 21) also unlocks `burgerFinder`, as in prop_burger @99.

## Dead ids fixed

| Old call | Where | What VotV does | Change |
|---|---|---|---|
| `Record( "fish" )` | `VotvFishing.Reel` | No row `fish`. The only fishing-adjacent rows are `fisherman` (no blueprint names it; only a `save_main` variable) and `char` (prop_charcoal) | Removed |
| `Record( "farm" )` | `VotvFarming.HostHarvest` | No farming row. `funguy` is mushroom pickups, not harvests | Removed |
| `Record( "craft" )` | `VotvWorkbench` | No crafting row | Removed |
| `Record( "getKerfur" )` on any craft output containing "kerfur" | `VotvWorkbench` | `getKerfur` is p_kerfus ReceiveBeginPlay. The old test also matched the `kerfurParts_0` output of taking a Kerfur apart | Moved to `VotvKerfur.HostSpawn` |

## Wired now

| Row | Seam |
|---|---|
| `getKerfur` | `VotvKerfur.HostSpawn` (wheeled Kerfur placed or restored) |
| `kerfuro` | `VotvKerfurOmega.HostSpawn` |
| `burger`, `burgerFinder` | `VotvWorldSync.HostCollect`, map burgers only |
| `funguy` | `VotvEcology.Tend`, a planted mushroom collected or moved |
| `sandbox`, `alphaFinish` | `VotvReceiver.OnNewDay` (VotV runs both on every new day, not weekly) |
| `vaccine` | `VotvSurvival.Mend` (reported) |
| `drown` | `VotvSurvival.TakeDamage` death by Drowning (reported) |
| `dream_mann` | `VotvDream.End` survived, Mannequins dream (reported) |
| `jackpot`, `rippedOff`, `robbed` | `VotvTools.Unpack` (reported) |
| `500cigs` | `VotvTools.Smoke` finishing a `cig` (reported) |

## Not done, and why

- `system missing` rows need a system the port does not have (plush, woodchipper, roaches, trigger volumes, ATV airtime and flips, wisps, holiday modes, the cremator killing players). Building them was out of scope.
- The fixtures `cleanToilet`, `cleanSink` and `cleanShower` look wirable but are not: VotV tracks a `@clean` scalar per fixture that sponge events raise (0.005, 0.007, 0.003 each); the port's sponge only scrubs grime decals and `VotvFixture` has no dirt state.
- `n/a` rows have no producer in any VotV blueprint (legacy build markers, tutorial markers, or ids only a datatable or save variable names). `arirShipEvent` and `rozShip` are in this state too, but the port already awards them from events; they are kept and flagged.
- Store rows gated by `achievementUnlock` (`hasAchievement` in ui_laptop @2107) are still all buyable: the port ignores that column. Gating ids: `murderfur`, `jolly`, `liveErie`, `killRuf`, `kerfuro`, `halloween13st`, `halloween13`, `burgerFinder`, `christmas`, `krampus`, `maid`, `char`, `easterComplete`. Wiring `kerfuro` and `burgerFinder` makes that gate possible later.
- Approximations: `burger` and `funguy` count a collect or a mushroom leaving the ground, not VotV's physical grab. `piramid` fires at event start, VotV after the walk timeline. The Mannequins dream lasts 40 s in the port (VotV text says 120 s). `sandbox` skips the story-mode check. Nothing was run in game.

## Table

Columns: id, kind (adv or ach), target / award points, VotV source, port status, note.

| id | kind | target / pts | VotV source | port status | note |
|---|---|---|---|---|---|
| `arirShipEvent` | adv | 1 / 25 | none found in any Content package (name only in the table) | **already wired** | Port-only: VotvEventDirector `arirship` event records it (UFO flyover). Kept; VotV never unlocks it. |
| `burger` | adv | 21 / 0 | prop_burger `playerGrabbed` @15 (target 21) | **wired now** | VotvWorldSync.Inventory `HostCollect`, map-placed burgers only (placement tag), each object once (a dropped burger reuses it). Collect stands in for the grab. |
| `argemDoll` | adv | 3 / 100 | prop_arg2 `actionOptionIndex` @41 (first use of each of 3 plushies) | **system missing** | No Argemia plush props or use. |
| `funguy` | adv | 1000 / 500 | prop_food_mushroom `playerGrabbed` @242 (static, unparented mushroom) | **wired now** | VotvEcology.Tend: a planted mushroom collected or moved. Host sees it leave the ground, not the grab. |
| `chipper` | adv | 1000 / 250 | woodchipper @4062 (item chipped) | **system missing** | Woodchipper unported (store row hidden). |
| `roachEater` | adv | 1000 / 300 | cockroachMaster @4223 (eat a roach) | **system missing** | No roach NPCs. |
| `piramid` | adv | 1 / 0 | piramid2 @7321 (after the walk timeline, before destroy) | **already wired** | VotvEventDirector `piramid` records at event start, earlier than VotV. |
| `getKerfur` | adv | 1 / 0 | p_kerfus ReceiveBeginPlay -> @7653 | **wired now** | VotvKerfur.HostSpawn. Replaces the workbench call, which also fired when a Kerfur was taken apart (`kerfurParts`). |
| `cleanToilet` | adv | 1 / 40 | toilet @6589 when @clean >= 1 (sponge clean +0.005 per event) | **system missing** | VotvFixture has no clean state; the sponge scrubs grime decals only. |
| `cleanSink` | adv | 1 / 25 | sink @1302 when @clean >= 1 (+0.007) | **system missing** | Same. |
| `cleanShower` | adv | 1 / 50 | prop_shower @1021 when @clean >= 1 (+0.003) | **system missing** | Same. |
| `baker_pizza` | adv | 1 / 45 | prop_cfood_pizzad_{mush,pepp,pine,shri} `cookItem` @10 | **already wired** | VotvKitchen; only `pizzad`/`cfood_pizzad_pepp` cook (mush, pine, shri are not cookable). |
| `baker_bread` | adv | 1 / 25 | prop_cfood_breadmold `cookItem` @10 | **already wired** | VotvKitchen (`breadmold`/`doughball`). |
| `baker_cookies` | adv | 1 / 35 | prop_cookingFood_cookietray `cookItem` @10 | **already wired** | VotvKitchen (`cookietray`/`cookiedough`). |
| `launch` | ach | 1 / 10 | none found (`launch` is an FName in ui_menu, spooker, propProcessor, not a call) | **n/a (no VotV producer)** | Platform/first-launch marker. |
| `demo030` | ach | 1 / 5 | none found | **n/a (no VotV producer)** | Legacy build marker. |
| `demoFinish030` | ach | 1 / 0 | lib.uasset name table only (lib bodies not dumped) | **n/a (no VotV producer)** | Legacy build marker. |
| `counter` | ach | 10 / 5 | none found | **n/a (no VotV producer)** | Test row (target 10). |
| `argemFeed` | ach | 100 / 2001 | prop_arg2 hit by a shrimp @712 | **system missing** | No Argemia plush. |
| `rozShip` | ach | 1 / 15 | none found (name only in ui_cheatMenu switch) | **already wired** | Port-only: VotvEventDirector records it on the graysforest/graystank/boarwar/... events. That does not match "find the brass object"; kept as found, flagged. |
| `arirShip` | ach | 1 / 15 | trigger_achievement placed in untitled_1, achiv=arirShip (`runTrigger` -> progressAchievement(@achiv) @10) | **system missing** | trigger_* actors are not run (docs/votv-missing-inventory.md). |
| `hole` | ach | 1 / 15 | trigger_achievement placed in untitled_1, achiv=hole | **system missing** | Same. |
| `where` | ach | 1 / 0 | trigger_achievement placed in untitled_1, achiv=where | **system missing** | Same. |
| `driveKick` | ach | 1 / 5 | signalDriveEraser @824 when the drive was @kicked | **system missing** | No drive eraser. |
| `tutorial` | ach | 1 / 0 | none found | **n/a (no VotV producer)** | Tutorial map marker. |
| `dream_burger` | ach | 1 / 50 | dream_burger @2089 (all burgers collected) | **system missing** | Port dreams are Base/Run/Mannequins/Fill; no burger dream. |
| `dream_mann` | ach | 1 / 50 | dream_mann `naturalWakeup` -> @1381 | **wired now** | VotvDream.End(survived) for the Mannequins dream; reported by the dreamer. Port dream lasts 40 s, VotV text says 120 s. |
| `halloween_e` | ach | 1 / 0 | none found | **n/a (no VotV producer)** |  |
| `halloween_c` | ach | 1 / 0 | none found | **n/a (no VotV producer)** |  |
| `ending_evil` | ach | 1 / 0 | theEvil @1168 | **system missing** | No ending. |
| `sandbox` | ach | 1 / 0 | daynightCycle new-day continuation @8551 (gamemode 0, savedtime.Z >= 30) | **wired now** | VotvReceiver.OnNewDay. Story-mode gate not checked (port is story only). |
| `secretArir` | ach | 1 / 0 | prop_radArgem @804 (69 shrimps) | **system missing** | No nuclear plush. |
| `burgerFinder` | ach | 1 / 0 | prop_burger @99 once the burger advancement finishes | **wired now** | VotvAdvancements.HostRecord chains it from `burger`. |
| `piramidMiracle` | ach | 1 / 0 | killerwisp @2485 (saved from the wisp before damage) | **system missing** | No killer wisp. |
| `badsun` | ach | 1 / 0 | badSun @1392 | **system missing** | No bad sun object (sky preset only). |
| `badsun_0` | ach | 1 / 0 | none found | **n/a (no VotV producer)** |  |
| `prealpha` | ach | 1 / 5 | none found | **n/a (no VotV producer)** | Legacy build marker. |
| `vaccine` | ach | 1 / 250 | prop_vaccine use @341 | **wired now** | VotvSurvival.Mend (VaccineShot); the user reports to the host. |
| `prealphaFinish` | ach | 1 / 0 | none found | **n/a (no VotV producer)** | Legacy build marker. |
| `greenfiregone` | ach | 1 / 300 | greenfire @2626 | **system missing** | No green fire. |
| `kwispDeath` | ach | 1 / 0 | killerwisp @3480 | **system missing** | No killer wisp. |
| `instaDeath` | ach | 1 / 0 | none found | **n/a (no VotV producer)** | "Get 100 fall damage"; no BP names it. |
| `killRuf` | ach | 1 / 0 | rufus @5981 | **system missing** | No Rufus. |
| `killThic` | ach | 1 / 0 | rufus @5914 | **system missing** | No Rufus. |
| `dunk` | ach | 1 / 0 | none found | **n/a (no VotV producer)** |  |
| `drown` | ach | 1 / 0 | mainPlayer drowning tick @26914 when @dead | **wired now** | VotvSurvival.TakeDamage death with reason Drowning; the victim reports to the host. |
| `efork` | ach | 1 / 0 | prop_fork @1445 (fork into a socket) | **system missing** | No fork/socket electrocution. |
| `lambert` | ach | 1 / 0 | altar @974 | **system missing** | No altar/lamb. |
| `wildone` | ach | 1 / 0 | outsideBaseAchievement @387 (4500 s in the zone at time dilation 1) | **system missing** | No outside-base zone timer. |
| `insomniac` | ach | 1 / 0 | daynightCycle new-day @6434 (sleeplessDays == 7; counter @6294, reset site not in the dumps) | **system missing** | No sleepless-day counter. |
| `maxwell` | ach | 1 / 0 | prop_dingus @5878 (used, @argemwell false) | **system missing** | No dingus props. |
| `argemwell` | ach | 1 / 0 | prop_dingus @5878 (used, @argemwell true) | **system missing** | No dingus props. |
| `hellportal` | ach | 1 / 0 | skullzone @540 | **system missing** | No skull zone. |
| `deadFossil` | ach | 1 / 0 | fossilhound @2486 | **system missing** | No fossilhound. |
| `ripFossil` | ach | 1 / 0 | fossilhound @5315 | **system missing** | No fossilhound. |
| `deerEater` | ach | 1 / 0 | prop_deadDeer @1010 | **system missing** | No dead-deer eating. |
| `treasureHunter` | ach | 1 / 0 | none found (save_main variable only) | **n/a (no VotV producer)** |  |
| `fisherman` | ach | 1 / 0 | none found (save_main variable only) | **n/a (no VotV producer)** | The old `fish` call mapped here in spirit; VotV never unlocks it. |
| `kerfuro` | ach | 1 / 0 | prop_kerfurOmega ReceiveBeginPlay -> @108 | **wired now** | VotvKerfurOmega.HostSpawn. The port has no separate prop stage. |
| `microSkull` | ach | 1 / 0 | prop_wendSkull @15 | **system missing** | No wend skull. |
| `capsule` | ach | 1 / 0 | prop_holeDeviceCapsule @20 | **system missing** | No hole device capsule. |
| `murderfur` | ach | 1 / 0 | murderKerfur @26670 | **system missing** | No abandoned Kerfur. |
| `fallingSky` | ach | 1 / 0 | triggerFallingSky @300 | **system missing** | No falling-sky trigger. |
| `murderfurNoDmg` | ach | 1 / 0 | murderKerfur @26737 | **system missing** | No abandoned Kerfur. |
| `jolly` | ach | 1 / 0 | none found | **n/a (no VotV producer)** |  |
| `atvair_1` | ach | 1 / 20 | ATV @1934 (airtime > 1 s) | **system missing** | VotvAtv has no airtime tracking. |
| `atvair_2` | ach | 1 / 50 | ATV @2031 (> 3 s) | **system missing** | Same. |
| `atvair_3` | ach | 1 / 100 | ATV @2152 (> 5 s) | **system missing** | Same. |
| `atvair_4` | ach | 1 / 500 | ATV @2249 (> 10 s) | **system missing** | Same. |
| `atvStunts` | ach | 100 / 500 | ATV @1822 (airtime > 1 s, target 100) | **system missing** | Same. |
| `cavesleep` | ach | 1 / 25 | sl_caves @647 (after the antibreather attack) | **system missing** | Den antibreather does not attack players. |
| `gnarpy` | ach | 1000 / 25 | prop_dingus4ugly @10 (kick) | **system missing** | No Gnarpy prop. |
| `liveErie` | ach | 1 / 25 | prop_eriePlush @4133 | **system missing** | No erie plush. |
| `cremator` | ach | 1 / 25 | cremator @6327 (player inside, health < 10) | **system missing** | VotvCremator ignores players. |
| `500cigs` | ach | 500 / 1 | cig @2595 (lit cigarette burns out, target 500) | **wired now** | VotvTools.Smoke, `cig` only; the smoker reports to the host. |
| `wearth` | ach | 1 / 25 | treehouse @289 | **system missing** | Treehouse is an event stub (VotvEventDirector), no gift logic. |
| `back2send` | ach | 1 / 25 | obelisk @7462 (isFunny, trampoline hit) | **system missing** | No obelisk/trampoline. |
| `halloween13` | ach | 1 / 0 | none found (store gate id only) | **n/a (no VotV producer)** |  |
| `halloween13st` | ach | 1 / 0 | halloweenMaster @15 | **system missing** | No Halloween event. |
| `ovenfix` | ach | 1 / 50 | UI_oven @65 | **system missing** | No oven repair UI. |
| `christmas` | ach | 1 / 0 | mainGamemode @7107 (@isChristmas) | **system missing** | No Christmas mode. |
| `krampus` | ach | 1 / 199 | npc_krampus @2766 | **system missing** | No Krampus. |
| `snowman` | ach | 1 / 50 | snowman @314 | **system missing** | No snowman. |
| `erieboss` | ach | 1 / 0 | npc_angryErieFlesh @1284 | **system missing** | No Erie miniboss. |
| `maid` | ach | 1 / 0 | prop_equipment_maid @86 (isFunny) | **system missing** | No maid outfit logic. |
| `bronzedog` | ach | 1 / 5000 | prop_coingun @766 | **system missing** | No coin/sell gun. |
| `snusklord` | ach | 1 / 0 | prop_food_snuskLoaf @15 | **system missing** | No snusk loaf logic. |
| `frontflip` | ach | 100 / 1000 | ATV @40846 (frontflip, target 100) | **system missing** | VotvAtv has no flip detection. |
| `backflip` | ach | 100 / 1000 | ATV @40846 (backflip, target 100) | **system missing** | Same. |
| `char` | ach | 1 / 0 | prop_charcoal @10 (also lib name table) | **system missing** | No charcoal fish. |
| `12piece` | ach | 1 / 19 | none found | **n/a (no VotV producer)** |  |
| `alphaFinish` | ach | 1 / 0 | daynightCycle new-day continuation @8959 (savedtime.Z == last list_events row day) | **wired now** | VotvReceiver.OnNewDay; last row is call0, day 47. |
| `tutorial09` | ach | 1 / 0 | none found | **n/a (no VotV producer)** | Tutorial map marker. |
| `horde` | ach | 1 / 0 | zombieHordeController @997 | **system missing** | No zombie horde. |
| `alphaStart` | ach | 1 / 5 | none found | **n/a (no VotV producer)** | Legacy build marker. |
| `cooklivefish` | ach | 1 / 0 | prop_fish @5201 (cook while alive) | **system missing** | Caught fish are props, not live fish. |
| `halloween13_pt1` | ach | 1 / 0 | halloweenMaster @872 | **system missing** | No Halloween event. |
| `easterComplete` | ach | 1 / 1000 | ominousBunny @3671 | **system missing** | No Easter event. |
| `easterBegin` | ach | 1 / 1 | none found | **n/a (no VotV producer)** |  |
| `rippedOff` | ach | 1 / 50 | prop_food_mre @1848 (exactly one cracker, mrefood_4, and nothing else; two crackers do not count) | **wired now** | VotvTools.Unpack; the opener reports to the host. |
| `robbed` | ach | 1 / 100 | prop_food_mre @1901 (nothing came out) | **wired now** | Same. |
| `jackpot` | ach | 1 / 50 | prop_food_mre @1767 (every entry came out) | **wired now** | Same. |
