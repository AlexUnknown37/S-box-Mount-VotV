# Audit: food, trash scatter, pile jitter and mount gaps (VotV Alpha 0.9.0n)

Date: 2026-12-01. Read-only research. No code was changed and nothing was verified in game.

**Evidence sources**
- Pak: `D:\_Games\Voices_of_the_Void\WindowsNoEditor\VotV\Content\Paks\VotV-WindowsNoEditor.pak`, read with `tools/probe` (`classes`, `allclasses`, `actorsof`, `placed`, `piles`, `decals`, `datatable`, `dump`).
- Kismet disassembly: `tools/kismet-dump` run from a scratch folder, plus the existing dumps in `tools/kismet-dump/out`.
- A throwaway net10 console built against `votv/Code/Unreal/*.cs`. It has since been deleted.
- s&box engine behaviour comes from the decompiled engine on disk (`/tmp/eng_decomp/Sandbox/Rigidbody.cs`, `PlayerController.cs`).

Coordinates are Unreal cm. "Placed ×N" means N level actors of that class in `maps/untitled_1`.

---

## 1. Food and consumables

### 1.1 How VotV 0.9.0n eats

**`prop_food_C` → `mainPlayer.addFood`** (`objects/prop_food`, `main/mainPlayer`)

- **Data.** Per-bite values come from `main/datatables/list_food`: 155 rows with `food_`, `sleep_`, `health_`, `uses_`, `tolerance_`, `taste_`, `type_` and `tick_`. `@uses` starts at `uses_`. Each bite runs `uses -= 1` and calls `addFood(food', sleep, health')`, then destroys the item at 0.
- **Temperature.** `@temperature` is in Kelvin and defaults to 293.
  - In air it drifts toward 293–294 at lerp 0.003 per tick. Underwater it drifts toward 288–289 at 0.025.
  - `microwave`, `addTemperature` and `accumulateTemperature` move it.
  - `food' = food_ × Lerp(1, 1.2, (°C − 20)/40)`, so warm food gives up to +20 %.
  - `isTooCold` refuses the bite with a hint (frozen food; `prop_burger` CDO has `frozen=True`).
  - `isTooHot` gives a hint and calls `mainPlayer.ignite(0)`, which burns the player.
- **Spoilage.** `@ripeness` defaults to 7200 s (`prop_foodBox` 36000, `prop_food_soap` 1e9) and `@spoilageRate` to 0.2.
  - Each tick: `ripeness -= RandomFloat()·0.2 / (°C<20 ? |°C|·2+1 : 1)`, so cold storage slows rot.
  - The setting `lib.Is Food Spoilage` gates it, and `tick_ = False` rows (wild mushrooms, organics) never tick.
  - A spoiled item (`ripeness ≤ 0`, and the player not `isStrong`) gives `food/1.25` and **health −3** (sent as `ateShit`). It also shows the `eff_spoiled` flies effect.
- **Poison.** `@poison_strength` and `@poison_delay` call `addEffect('foodPoison', str, delay)`. Poison MREs set 4–6 and 10–15 s.
- **`mainPlayer.addFood`** (`main~mainPlayer.kismet.txt` ≈ lines 6130–6240):
  - **Tolerance.** Each food has its own multiplier in `saveSlot.food_tolerance[]`.
    - It starts at 1, gains `tolerance_` per bite, and is clamped to [0, 2.5].
    - Above 2 the bite is refused with a hint (`full=true`).
    - Every *other* remembered food loses `taste_` per bite and is forgotten at ≤ 1.
  - **Full.** At `food ≥ 100` the bite is refused unless `health ≠ 0 && HP ≤ 80`.
  - **Gains.**
    - `isStrong` gives food ×1.1.
    - Sleep gain is `Lerp(sleep, 0, saveSlot.coffeePower)`, so coffee wears off.
    - Food gain is ×`Lerp(1, .5, coffeePower)`.
    - Negative health calls `ateShit(|h|)`; positive health calls `heal(h)`.
  - **Sound.** The eat sound comes from `type_`: 0 soft, 1 juicy, 2 crunchy, 3 drink.

**Prop families that do *not* use list_food values** (CDO defaults, `objects~*.uasset.json`):

| Blueprint | Defaults (per use) | Behaviour |
|---|---|---|
| `prop_snack` (candy `sn_candy_0..3`, chips `sn_chips_0..2`) | uses 4, food 5 | leaves trash `e_candy_N` / `e_chips_N` |
| `prop_snackSoda` (`sn_soda_*`) | uses 3, food 2, sleep 5 | leaves can `sn_soda_0` |
| `prop_snack_beer` (placed ×32) | uses 8, food 4, health −1 | `dontEat=True` until `openBottle` (name → `beer_o`). Each sip runs `addEffect('nausea', 2, 10)`. Leaves trash `beer_e` and spills grunge. |
| `prop_snack_wine` | uses 10, food 10 | opened `wine`, trash `wine_e` |
| `prop_snack_milk` | uses 12, food 2, health +1 | — |
| `prop_snack_sushi` | uses 13, food 20, sleep 5 | trash `sushi_e` |
| `prop_cannedFood` (+ `_0.._3`, placed ×16) | `foods=4`, can health 100 | "Use tool to open" / "Cannot open". States `fcan_p` → `fcan_po` (opened) → `fcan_pe` (empty). |
| `prop_pizza` (`pizza_b`, placed ×1) | CDO `health=6` (likely slices) | "Open to eat": box open/close, then `addFood` |
| `prop_foodBox` (placed ×6) | list_food `foodbox`: f5 ×8 uses, ripeness 36000 | finished → trash `g_foodbox` |
| `prop_food_coffeeCup` (×20) | list_food `cup_c`: f0.5 s15 ×2 | "Too much coffee!" (coffeePower). Empty → `cup`. |
| `prop_food_shrimp` (pack) | — | "Take" splits it into `shrimp_s` (f10 ×1), leaving `shrimp_e` |
| `prop_food_potato` | — | cooks into `potato_c` (f25 ×2). Halves and quarters `_h` / `_q` also exist. |
| `prop_food_soap` (×3) | list_food `soap`: f5 h−1 ×2; `soapAmount=10` | "Use with wet sponge to make it soapy" |
| `prop_jar_honey` | own `addFood` call | — |
| `prop_medkit*` | medkit heal 100 ("Heal wounds" / "I do not need it right now"); bandage 10; `pills_b` (medkit_m) 30; `pills_bt_0` (s) 20; `pills_bt_1` (xs) 10 | `prop_medkit_pack` "Unpack" → bandage_p, pills_b ×2, pills_bt_0 ×2, pills_bt_1 ×4, sn_soda_5, mrefood_0 |
| `prop_cigpack` / `prop_lighter` | 20 cigs; lighter 100 uses | the lighter calls `ignite` on its target |
| `prop_coffeeBag` / `prop_coffeeMaker` / `prop_coffeevending` | bag 10 servings; vending "Coffee {price} points" (price 15) → `cup_c` | — |
| `prop_vending` / `prop_vending_soda` | coins `pmoney_c_1/2/5`, `pmoney_b_10`, stock and price | "Not a coin", "Out of stock" |
| `prop_donut` (×5) | **not food** | its use action calls `teleportWObackrooms` (backrooms exit), `static=True` |

### 1.2 What our mount does

- **Eating** is `Player/VotvSurvival.cs` `Eat()` (lines 247–286).
  - It reads list_food `food_/health_/sleep_/uses_/type_` (`FoodTable()` 183–207).
  - It ignores `tolerance_`, `taste_` and `tick_`, and there is no temperature, spoilage, `isStrong` or coffeePower.
- **Kind.** Map props go through `Resources/VotvMap.cs` `KindOf()` (1471–1491, substring match on the class). Catalog and spawned props go through `VotvPropCatalog.KindOf` (`VotvMap.cs` 1732: list_props category 4 → Food).
- **Menus.** E-menu "Eat (n left)" / "Unpack MRE" are in `VotvInteract.cs` 344–348. Hotbar LMB eat is in `VotvTools.cs` 234 and 511. MRE unpack (`VotvTools.cs` ~590–640) matches `prop_food_mre.spawn` weights. Cigarettes work (`VotvEffects.Smokable`).
- **Microwave.** `Components/VotvMicrowave.cs:21` says `shortcut: food isn't cooked yet`.

### 1.3 Item-by-item gaps

Counts are placed instances in untitled_1. "Ours" is what our code produces today.

| Item | VotV | Ours | Problem |
|---|---|---|---|
| `prop_foodBox_C` ×6 | f5 × **8** bites (list_food `foodbox`) | hardcoded **f8 × 5** (`VotvSurvival.cs:226-227`, checked *before* the table) | wrong values; no `g_foodbox` trash |
| `prop_snack_beer_C` ×32 | must be opened; 8×(f4, h−1, nausea 2/10 s); trash `beer_e` | no list_food row → default **f5 × 5**, drinkable sealed | no open step, no nausea or health hit, no empty bottle |
| `prop_cannedFood*` ×16 | needs a tool to open (or damage it), 4 uses, then empty can | "canned" → Food, default f5 × 5, no tool needed | missing open-with-tool, no empty can |
| `prop_donut_C` ×5 | backrooms "Go back" teleporter | "donut" → **Food**, f5 × 5 | **misclassified**: should be a use → teleport |
| Sodas `sn_soda_0..4,6` | 3×(f2, s5) | lookalike `soda`/`sn_soda` → list_food `wug_c` = **f5 s25 × 1** | 5× too much sleep per can; only `sn_soda_5` (WUG) should use `wug_c` |
| Candy `sn_candy_0..3` | 4×(f5) | estimate 5×(f4, s2) | wrong values (gives sleep); no `e_candy_N` trash |
| Chips `sn_chips_0..2` | 4×(f5) | estimate 5×(f6) | wrong; no `e_chips_N` trash |
| Milk `milk_n` | 12×(f2, h+1) | estimate 5×(f5, s3) | wrong |
| Sushi / wine | 13×(f20, s5) / 10×(f10) | default 5×(f5) | wrong; wine needs opening |
| Empty bags `e_candy_0..3`, `e_chips_0..2` (list_props cat 4) | trash | cat 4 → **Food**, default 5×(f5) | **misclassified**: you can eat empty wrappers |
| `carrot_seed`, `partydemon`, `carrot`/`carrot_cut` (WIP), `arirYog`, `longtrianglechocolate` (cat 4, no list_food row) | seed / toy / special | Food, default 5×(f5) | misclassified or unvalued |
| 69 list_food rows **outside** cat 4 (`cup_c` cat 2, berries `berry_0..3`, `steak_c`, `sausage_c`, `patty_c`, `hotdog`, `egg_c`, `flatbread`, `bread_sl`, all `*_sl*` slices, `blueBrain_s`, `g4_organic_*`, `banana_p`, `butter`, `cheesew`, `mrefood_*`, `mre_jerky`…) | edible: `Prop To Object` spawns any list_food row as `prop_food_C` | `VotvPropCatalog.KindOf` → `VotvMap.KindOf(class/id)` → mostly **Generic** | **not edible** when spawned from catalog, store, drone or loot (MRE contents are patched in `VotvTools.cs:627`) |
| `prop_medkit_xs/s/m/bandage/pack` (6+2+1+4+1 = 14) | heal 10/20/30/10, medkit 100, pack unpack | Generic | **no healing items at all** (no "Heal wounds") |
| `prop_lighter_C` ×1 | ignite tool, 100 uses | `KindOf` "lighter" → **Flashlight** | partial: no ignite or uses |
| `prop_food_soap_C` ×3 | edible (ok) + soap for sponge/bucket | Food | missing soapy sponge |
| `prop_food_coffeeCup_C` ×20 | f0.5 s15 ×2, coffeePower diminishing, refill | table row ok | no coffeePower; no maker/vending to refill |
| `prop_burger_C` ×21 | `burger_c` row; spawns `frozen` | row ok | no temperature: frozen and too-hot rules ignored |
| `prop_food_shrimp` (pack) | "Take" → `shrimp_s` ×N | eaten whole as list_food `shrimp` (8 bites) | missing split |
| Pumpkin, bread, watermelon, french, cucumber, lemon, mango, orange, pineapple, tomato | slice to `*_sl*` rows | eaten whole | no slicing (knife) |
| `prop_food_potato*`, `prop_fishSteak_N`, raw shrimp `shrimp_r*` | cook → `potato_c`, `fishsteakC_N`, `shrimpa_c` | raw fish = half of the cooked row (`VotvSurvival.cs:231`); no cooking | **no cooking anywhere** (microwave, `cookier_C`, `kitchen_C`, `campfire_C`) |
| `prop_pizza_C` ×1 | open box, then eat | estimate 6×(f8), box always edible | no open/close |
| `prop_jar_honey_C` ×1 | own `addFood` | default 5×(f5) | values unknown here (not extracted) |
| Too-full rule | refuse at `food ≥ 100` unless (`health ≠ 0` and HP ≤ 80) | refuse at ≥ 99 unless (sleep > 0 and Sleep < 95) or (health > 0 and HP ≤ 80) (`VotvSurvival.cs:260`) | coffee and sodas are drinkable when full in ours, not in VotV |

**Missing interactions by object:**

- Open / close: beer, wine, pizza box, cans (tool).
- Split: shrimp pack "Take", medkit pack "Unpack".
- Slice with a knife.
- Heat or cook: microwave `microwave` event, oven `cookier`, `campfire`.
- Cool: `fridge_C` and `prop_fridge_C` cool food through temperature. Their shelves (`prop_openContainer_fridgeshelf1..3`) already open as containers.
- Coffee: maker + bag (10 servings), and coffee vending (15 points → `cup_c`).
- Snack and soda vending with coins.
- Medkit "Heal wounds".
- Soap → sponge.
- Bucket: fill at sink or water, soap uses, pour. `prop_bucket` texts include "Volume: {am}|{perc}%{soap}", "No water" and "Not enough liquid".
- Water can (uses).
- Toilet paper: 24 sheets.

**Hover text missing:** "Uses: {a}", "Eat [{a}]", "Cigs left: {c}", "Volume …", "Coffee {price} points".

### 1.4 Smallest fixes, in order

1. **`VotvPropCatalog.KindOf`** (`VotvMap.cs:1732`): set Kind = Food when the id has a list_food row. Set Generic for `e_candy_*`, `e_chips_*`, `*_seed`, `partydemon`. Remove `"donut"` from `VotvMap.KindOf` (1488) and make `prop_donut_C` a use → teleport (or Generic for now).
2. **Lookup.** In `VotvSurvival.Lookup`, delete the hardcoded foodbox branch (226–227) so the table row wins. Replace the lookalike estimates for `sn_candy`/`sn_chips`/`sn_soda`/`milk`/`sushi`/`wine`/`beer` with the CDO values in §1.1. Map only `sn_soda_5` to `wug_c`. Better still, read the CDO `uses`/`food`/`sleep_`/`health` of the actor class the same way `InheritedValue` reads CDO fields.
3. **Medkits** (`heal`, "Heal wounds"; refuse at full HP) and **medkit pack unpack**. Reuse the MRE `Unpack` path with the pack's `drop` list.
4. **Beer** open → nausea effect (`VotvEffects` already has effect rows), plus empty-bottle and empty-wrapper trash spawns. One helper: when the last bite is eaten, spawn the `trash` id at the item's position.
5. **Microwave heats food**, plus the temperature and spoilage fields on `VotvPropMeta`. Then cooking swaps: `potato` → `potato_c`, `fishsteak_N` → `fishsteakC_N`, `shrimp_r` → `shrimpa_c`.
6. **Tolerance, taste and coffeePower** as per-player state in `VotvSurvival` (three arrays and one float, a direct port of `addFood`).

---

## 2. How VotV scatters trash, and what we build

### 2.1 VotV's sources of trash and grime

| Source (untitled_1) | Count | Mechanism (pak evidence) | Ours |
|---|---|---|---|
| `garbagePileSpawner_C` | 65 spawners, **837** piles | `@spawnTrashAt` / `@spawnTypes` are baked into the umap. BeginPlay spawns `actorChipPile_C` at each point, then `K2_DestroyActor` (`objects~misc~garbagePileSpawner.kismet.txt`). | Read (`WorldReader.ReadPileSpawner`). **Only 3 per spawner are built** (`VotvMap.cs:122-123 PilesPerSpawner = 3`), giving 221 of 871 piles (about 25 %). |
| `actorChipPile_C` placed | 34 | **Static** mound. `init` runs `@StaticMesh.SetMobility(0)` and `@collision.SetMobility(0)`; the mesh is `NoCollision`. The collision mesh is `meshes/chipsPile/garbageCollider`: one convex hull, 66 cm wide, z −15..+18. Grab runs `toClump` and spawns `prop_garbageClump_C`, which `pickupObjectDirect` puts in the hand. The clump turns back into a pile on landing. | Built as dynamic `VotvGarbagePile` (see §3). |
| `trashBitsPile_C` | **392** | Junk heaps made of 252 mesh variants (`meshes/trashBitsPiles/trashBitsPiles_{N,W,C}_{a}-{b}`; `shape` 0 no-wall / 1 wall / 2 corner; `typeA`/`typeB` from `enum_trashType`). <br>`init` picks the mesh from shape + types. The construction script can snap to the floor and align to the normal (`@snapToSurface`, `@alignToNormal`) and randomize yaw and types. <br>**Interactive:** `amountA` = 2–3 and `amountB` = 3–6 items (0 when the type is None). `playerGrabbed`, `broomed` and `vacuumed` each call `getTrashProp` → `trashToProp(type)`, which picks a random list_props id per type (plastic `g2_plastic_0..6`, paper `g2_paper_0..9`/`g3_cardb_0..1`/`g_paper_0..2`, metal `g2_metal_*`/`g3_tcan_*`/`g3_can_0`/`d_metal_*`, rubber `g4_rubber_0..7`, elec `trElec_0..5`, glass `g5_glass_0..3`, wood `trWood_0..3`, organic `g4_organic_0..3`/`banana_p`, bags `g3_bag_0..6`, bottles `g3_bottle_*`/`g_bottle_*`). It spawns that item into the hand (grab) or at a random point in its bounds (broom/vacuum). The pile is destroyed after the last item. | Rendered as static meshes, **no collision and no interaction** (`probe placed` gives `vis True col False sim False`). No class handling at all. |
| `trasher_C` | 2 | BeginPlay `create` spawns `@amount` weighted random trash props within ±50 cm, with random rotation and velocity `RandomUnitVector·@force` (CDO amount 10, force 500, `SetLifeSpan(@garbageLifespan)`). <br>`trasher2_2` (−33190, −53815): amount 25, force 0, no organics or cardboard. <br>`trasher_2` (−37156, 70078): amount 20, everything off except `spawn_smallPaper`. | Not read. |
| `undergroundGarbageSpawner_C` | 1 | A looping timer (`@duration`, CDO 1.0 s) picks weighted items from the gamemode's nearest `buriedItemsArea_C` (15 placed). It traces to the landscape 2500–25000 cm around the player (or anywhere in an 85000 cm box) and spawns `dirthole_item_C` with `time=600`. This is buried junk for the metal detector. The per-tick gating in `timer` was not fully traced. | Placed `dirthole_item_C` (216) and `dirthole_rake_C` (154) are read. The runtime spawner is not. |
| `event_trashPiles` | event | Throws 1 + 20 `prop_garbageClump_C` (random `chipType` 0–2, `Max` 4) from (−1528, 1341, 6463) and (224, 701, 6356) into the base, with linear velocity 50–200. | `VotvEventDirector.cs:428-430` lists `trashPiles`/`trashBase` in the pools, but they are **not in `Runnable`** (line 446). |
| `propSpawner_editor_C` | 58 | Spawns a list_props row (shrimp ×10, `g_paper_1` ×7, pillows ×12, heaters, Arir items, posters…) **only if `@autoSpawn`**. The CDO is false and no instance sets it, so these are event-driven (e.g. the Arir house at ~36500, 38800, 17700). | Correctly not spawned at load. Hidden (`bHidden`), so nothing renders. |
| Grime decals `grime_*_C` | dyn 259, leaky 198, dusty 189, crack 134, grainy 67, leaky_rusty 39, light 27, leaky_wet 13, poo 7, blood2/oil 1–2 | `grime` base: `@process`/`@maxProcess` drive the material `@cleanParameter`. `clean(sub)` runs `process -= sub·cleanStrength·1.2` and destroys the decal below 0. The material comes from `lib_getFunc.getGrunge_dirt(@type)`. The prop_mop calls `clean`; the sponge calls `cleanSponge`. | All rendered (`probe decals`). Sponge scrubbing is in (`VotvTools.cs:459-497`; host `VotvWorldSync.HostScrub`). **No mop, bucket water or soap.** |
| `prop_garbBagFold_C` | 5 | Folded empty trash bags (`playerHandUse_LMB`). | Generic prop. |
| Bins `prop_garbageBin*` (blue 7, brown 4, green 4, yellow 4, black 3), `prop_container_garbagebin2` 11, `prop_openContainer_wastebasket` 11, `prop_garbageContainer` 9 | — | The bin's `Box` overlap destroys dropped props into a saved slot list and gives them back on use (`garbage_put` / `garbage_use`). | Generic props (wastebaskets and bins open as containers only via the "container" substring). |
| `autumnLeafSpawner_C` | 2 | Tick-spawned leaves on slopes ≥ `minSlope`. | Not read. |
| `decalspline_C` | 2 | Spline decals. | Not read. |
| `baseCleaner*` | 0 placed | Sandbox and cheat helpers: box-overlap destroy of `@cleanObjects` classes. | n/a |

There is **no time-based trash accumulation** in `mainGamemode`: no trash, garbage, grime or pile functions. Scatter is the placed/baked set above, plus trashers, events, clump throws, and what players make. Breaking props leaves gibs and scrap (`list_breakableProps`), which the mount already does through `VotvBreakable`.

### 2.2 How to replicate it faithfully (smallest path)

1. **Build all 871 piles.** This only becomes cheap after §3, once mounds are static colliders and not dynamic networked bodies. Drop `PilesPerSpawner` or raise it to all.
2. **`trashBitsPile_C` → new `VotvTrashBits` component.**
   - In `WorldReader.Read`, emit a record per actor: transform, `typeA`, `typeB`, `shape`, mesh, `amountA`/`amountB` when stored, and a stable seed from `key`.
   - VotV fills unset amounts at BeginPlay, so roll them from the seed: 2–3 for A, 3–6 for B, 0 for None.
   - Give the mesh an interact-only trigger or Pressable box. Keep the player walk-through.
   - On "Grab": the host pops `trashToProp(type)` into the hand, using the existing `VotvWorldSync.HostSpawn`. Copy the per-type id lists from §2.1 verbatim.
   - Destroy the heap after the last item.
3. **Trashers.** Read 2 actors and their `amount`/`force`/`spawn_*` flags. At host start, spawn that many random props from the same per-type lists within ±50 cm.
4. **Event `trashPiles`.** Make it runnable: spawn 21 balls (`VotvGarbagePile` with `IsBall = true`) at the two points with a random 50–200 velocity.
5. **Bins.** Add an overlap box that despawns collectable props into `ContainerItems`. `VotvPropMeta` and `VotvContainerUi` already exist.
6. Later: `undergroundGarbageSpawner` (reuse `VotvDigSpot`), mop + bucket + soap cleaning (`VotvTools`), and leaf spawners.

---

## 3. Why the piles keep moving or jittering

### 3.1 Evidence

- **VotV's piles never simulate.** `actorChipPile_C.init` sets both components to Mobility Static. The visual mesh has `CollisionProfileName NoCollision`, and the collider (`garbageCollider`) has Custom responses that ignore WorldStatic, WorldDynamic, Destructible, sound, water and trigger, with a 60° walkable slope. Piles only move by becoming a `prop_garbageClump_C` when grabbed.
- **We give every pile a dynamic body.** `VotvMap.cs:150-163`:
  - `go.AddComponent<BoxCollider>()`
  - `AddComponent<SphereCollider>().Enabled = false`
  - `AddComponent<Rigidbody>()` with `StartAsleep = true` and `MassOverride = 10`
  - `NetworkMode.Object`
- **Neighbouring piles overlap.** Measured over the 221 built piles (scale 1.21–1.50, mounds 78–93 cm wide):
  - **194 pairs** of mound boxes (75 % footprint) overlap a neighbour at spawn. VotV packs spawner piles as one heap, which is harmless while they are static.
  - **44** piles are tilted, but `Apply()` forces them upright (`VotvGarbagePile.cs:159`).
- **Our box is not VotV's collider shape.** Our box spans from the pivot to `bounds.Maxs.z·scale` (about 40–45 cm tall with a flat top, `VotvGarbagePile.cs:135-138`). The mound meshes reach 25–31 cm *below* the pivot. VotV's walkable collider is a 33 cm dome sunk 15 cm into the ground.
- **The engine wakes them** (decompiled s&box):
  - `StartAsleep` only sets `_body.Sleeping` when the body is created (`Rigidbody.cs:1029, 1058`). Anything that touches it wakes it.
  - Any transform write calls `OnLocalTransformChanged`, which sets `_body.Transform` and `MarkActive()` (`Rigidbody.cs:1189-1199`).
  - The player's own body is a **500 kg dynamic Rigidbody** (`PlayerController.cs:707` `BodyMass = 500`, applied at 2417). Walking into a 10 kg pile shoves it.
- **Our state machine amplifies small moves** (`VotvGarbagePile.cs:64-105`).
  - A mound becomes a ball when `bodySpeed > 80`, `moved > 4 && speed > 28`, or it is airborne.
  - The ball is a **sphere**. It rolls downhill on any slope and only settles below 12 u/s on a floor with normal·z > 0.75, so on hillsides it never meets that.
  - On settling, `Apply()` teleports the pivot to the floor hit, forces upright yaw, zeroes velocity and sets `Sleeping = true` (`VotvGarbagePile.cs:158-165`).
  - On a slope or next to another pile that leaves the box penetrating. The next touch makes the solver depenetrate it, which reads as speed, which turns it back into a ball. This is the "keeps moving" loop.
- **The world sync is not the cause.** `VotvWorldSync` never moves piles. It only replaces them (`RequestBag` / `HostBag`, `VotvWorldSync.cs:432-468`). Transforms replicate through `NetworkMode.Object`. Proxies are keyframed bodies driven by `Transform.TargetWorld` (`Rigidbody.cs:762-776`, `PrePhysicsStep` 1156). They only *show* the host's jitter.

### 3.2 Root causes, ranked

1. **A static actor is ported as a dynamic body.** This is the root of the problem. Every other cause below needs an awake dynamic body.
2. **Overlapping dynamic boxes.** 194 pairs means waking one pile depenetrates its whole cluster. This is the chain jitter right after load or the first touch.
3. **Wake sources everywhere.**
   - The player's 500 kg capsule.
   - `VotvMovement.HitLowProp` (trip check on bodies with `MotionEnabled` and mass ≥ 3).
   - Loose props spawned awake (`VotvMap.cs:702 StartAsleep = !falls`).
   - The ATV, Kerfur, Ariral throws.
   - Collider resizing in `OnStart → Apply()`: the BoxCollider first exists at its 50³ default, centred on the pivot (half underground), and is then resized.
4. **Wrong collider shape.** A tall flat box sits on our rebuilt terrain, where heights differ by a few cm from VotV's trace, and on slopes. It starts in light penetration or hovering. VotV's sunk dome would not.
5. **Ball/mound feedback loop.** The sphere rolls forever on slopes, and the upright-snap re-penetrates on settle.

### 3.3 Fix: frozen mounds that only thaw on purpose

Keep one networked GameObject per pile, so the existing RPCs (bag, shovel, grab) keep their ids. Make the **mound kinematic** and only the **ball dynamic**.

```csharp
// VotvMap.BuildGarbagePiles (VotvMap.cs:153-157): mound collider = VotV's garbageCollider dome on the Visual child
var dome = visual.AddComponent<ModelCollider>();        // scaled with the mound (transform.Scale)
dome.Model = Model.Load( Host.MountUrl( "/Game/meshes/chipsPile/garbageCollider", ".vmdl" ) );
go.AddComponent<SphereCollider>().Enabled = false;       // the ball
var body = go.AddComponent<Rigidbody>();
(body.MotionEnabled, body.MassOverride) = (false, 10);   // a mound never simulates (actorChipPile is Mobility Static)
```

**`VotvGarbagePile`:**

- **`Apply()`** (every machine, driven by the synced `IsBall`):
  - `body.MotionEnabled = IsBall;`
  - Enable the `dome` / disable the `ball` (instead of `mound` and `ball`). Delete the BoxCollider sizing code.
  - When becoming a mound on the simulating machine: trace down, set the pivot to the hit point (as now), keep yaw only, and set `Support = hit.GameObject?.GetComponentInParent<Rigidbody>()` (null for world or static geometry). Record `supportAt = Support.WorldPosition`. Drop the `Sleeping = true` line, since kinematic bodies have nothing to sleep.
- **`OnFixedUpdate`** (host, mound state):
  - Remove the observed-speed and "airborne" flip logic. A kinematic mound cannot move by itself.
  - Thaw only when:
    - `Support` is not null and either `!Support.IsValid()`, `!Support.GameObject.Active`, `Support.WorldPosition.Distance(supportAt) > 1`, or `Support.Velocity.Length > 5`; or
    - an explicit `Thaw()` is called.
  - `Thaw()` does: `IsBall = true; Apply(); body.Sleeping = false;`.
- **Ball state:** keep the settle logic. Add `body.AngularDamping = 2` and `LinearDamping = .5` while a ball, so it stops rolling on gentle slopes. Optionally, when `slow > 1.5 s` on any floor with normal·z > 0.5, settle anyway. VotV's clump settles at `@slope` 0.75; add the extra rule only if hillsides still roll.

**`VotvInteract`:**

- `CanGrab` (`VotvInteract.cs:414`): return true for `target.Meta?.Kind == VotvItemKind.GarbagePile` even when `MotionEnabled` is false.
- In `Grab()`, before using the body, call the host to thaw it: a one-line `[Rpc.Host] RequestThaw(Guid)` on `VotvWorldSync` beside `RequestBag`, or a direct call when you are the host. Then `Own(body)` as now.
- Shovel and bag paths already go through the host (`HostBag` destroys the pile), so they are unchanged.
- `VotvMovement.HitLowProp` already ignores `!MotionEnabled` bodies, so mounds stop being trip hazards. VotV piles do not trip you either.

**Why this settles once and stays still:**

- Kinematic bodies are not pushed by the 500 kg player and not solved against each other, so the 194 overlapping pairs become inert. The terrain and slope mismatch can no longer cause motion.
- A pile only moves when its support moves (a pile on a crate or table you pick up), when it is grabbed, shovelled or bagged, or when an event throws it (balls start dynamic).
- The walkable dome lets players step over piles, as in VotV.
- It also makes building all 871 piles affordable. If per-object network cost matters, a later step can make spawner piles `NetworkMode.Never` with a host-synced "removed / thawed" set, the same pattern as posters and breakables.

**Verify in game** (not done here):

1. Load untitled_1 and count `VotvGarbagePile` bodies with `MotionEnabled` true after 10 s. Expect 0.
2. Walk through a cluster near (−900, 2275, 6155): nothing should move.
3. Put a ball on a crate, lift the crate: the pile falls as a ball and re-settles.
4. Run the bag and shovel paths as host and as client.

---

## 4. What else the mount is missing vs VotV 0.9.0n (prioritised)

**Method:** 551 distinct `*_C` level-actor classes in untitled_1, minus 113 our code names somewhere, leaves **438 classes with no class-specific handling**. Many `prop_*` still work as generic physics props through `ReadProp` and the `KindOf` substrings. The list below is what changes gameplay.

### P0: broken or missing core loop, visible every session

| Gap | Evidence | Where to fix |
|---|---|---|
| Piles jitter, slide and roll | §3 | `VotvGarbagePile.cs`, `VotvMap.cs:130-165`, `VotvInteract.cs:414` |
| No healing items (medkit 100, bandage 10, pills 10/20/30, pack unpack); 14 placed | §1.1 CDOs | new `VotvItemKind.Medkit` + `VotvSurvival.Heal`, `VotvInteract` menu |
| Food misclassification and values: foodbox, donut, empty wrappers, sodas, candy, chips, beer, cans, and 69 list_food rows not edible from the catalog | §1.3 | `VotvMap.cs:1488,1732`, `VotvSurvival.cs:216-233` |
| `trashBitsPile_C` ×392 not interactive (VotV's main "grab junk out of the heap" loop) | §2.1 | `WorldReader` + new `VotvTrashBits` |
| Microwave doesn't heat or cook; no cooking anywhere (potato, fish, shrimp) | `VotvMicrowave.cs:21` shortcut | `VotvMicrowave` + food temperature field |
| Only 221 of 871 trash piles built | `VotvMap.cs:122` | after the §3 fix |

### P1: important systems absent

- **Food systems:** temperature, spoilage (`ripeness`, `tick_`), tolerance/taste, coffeePower, `isStrong`, warm-food bonus, spoiled health −3, frozen burgers.
- **Appliances and stations:**
  - Coffee: maker + bag, `prop_coffeevending` (15 points), snack and soda vending (`prop_vending`, `prop_vending_soda`, coins `pmoney_*`), `atm_C` ×4.
  - Fridge cooling (`fridge_C`, `prop_fridge_C`).
  - Kitchen and oven `cookier_C`, `kitchen_C`, `campfire_C`.
  - Sink fill / drink, bucket (water, soap, alcohol, pour), water can (uses).
  - `prop_compostBucket` ×2 (fertilizer), garbage bins swallowing props.
- **Cleaning and maintenance:** mop (`prop_mop`, `clean` on `grime_C`), broom (`broomed` on trash bits), soap → sponge, bucket. Grime is only scrubbable with the sponge today. `burstWaterPipe_C` ×9, `basementDrain_C`, `waterVolume_basementFlooder`.
- **Trash runtime:** `trasher_C` ×2 (45 props), event `trashPiles` (in the pools, not runnable), `undergroundGarbageSpawner_C` (buried junk over time), `autumnLeafSpawner_C`.
- **Tools and items:**
  - Lighter ignite (100 uses) and fire spreading (`fireDamage`, `ignite` on props). Fire extinguishers: `prop_fireExt_C` ×16 and `fireExtHolder_C` ×10 are unhandled.
  - Knife slicing (`*_sl` rows).
  - Chainsaw, axe, pickaxe, saw, circular saw, rifle and ammo boxes are generic Tools.
  - Equipment: weld mask, tin hat, fall boots, bike helmet.
  - Toilet paper, toolbox repair (`toolboxFix`).
- **Farming:** `growingPlant_C` ×13, `prop_emptyFillablePot*` 17, `prop_farmPot_small`, `sugarcaneGrower_C` ×5, seeds (`carrot_seed`), compost. `ticker_bushSpawning`/berries feed it.
- **Weather and environment:** snow (`propProcessor` `intComs_triggerSnow`, `snowness`), lightning (`lightningRod_C` ×20, `baseLightningRod_C`, `reachedByLightning`), `directionalWind_C`, `windturbine_C` ×4.
- **Entities and events:**
  - Pranks not runnable: trashPiles, trashBase, poisonFood, expDrive, gascans, atvExplode, bombBox, oil, arirGraff_*, hillRoller, fakeGrays, paperGray, mann, console, keypadGuess, vent, crys, bedEvent, vehtp, agrav (`VotvEventDirector.cs:446` `Runnable` has 6).
  - Wildlife and NPCs: `goat_C`, `deer_C`, `grayBoarSpawner_C`, `birber_C`, `boneman_C`, `gost_C`, `sobber_C`, `spooker_C`, `ghostcarSpawner_C` ×3, `goreSlithersSpawner_C` ×3, `tentacleBallsFollower_C`, `wMannequinSpawn_C` ×29, `prop_mannequin_C` ×15.
- **Paranormal and science:** `paranormalSpot_C` ×13, `comp_paranormal_C` ×32, `comp_emf_C`, `signalCam_C` ×11, `svtarget_C` ×47 and `svTargetObject_C` ×6, telescopes (`telescope_C`, moon, Mars, 7 planet objects).
- **UI/HUD:** VotV `lookAt` hover lines are missing: "Uses: n", "Eat [n]", "Cigs left", bucket volume, vending stock and price, grime clean %. Also tolerance hints ("too full", "sick of it", "Too much coffee!", "too hot" / "too cold").
- **Coop sync:** food state (uses, temperature, ripeness, opened) must live on the item (host-owned, `[Sync]` on `VotvPropMeta` or a food component), not on the eater. Tolerance and coffeePower are per player (local, like `VotvSurvival` now). Piles need a host thaw RPC (§3.3). Trash-bit heaps need host-side counts.
- **Persistence:** VotV saves every prop through `getData` / `loadData` (saveSlot). The mount has no world save; a reload re-rolls from the umap. This is acceptable for the current milestone, but grime `@process`, piles taken and heaps emptied all reset.

### P2: secrets, flavour and polish

- **Secrets and locations:** `altar_C`/`altarPortal_C`, rune zones (`earthRuneZone_C`, `waterRuneTrigger_C`, `airRuneBox_C`), `furfurAltarSpawner_C` + `prop_furfurPaltar_1/2`, `church_C`/`outsideChurch_C`, `voidroom_C`, `basevoid_C`, `wellTp_C`, `teleBooth_C`, `TheDoor_C`, `piramidSpawner_C`, `skullzone_C`, `wendussy_C`, `fleshroom_C`, `gayBabyJail_C`, backrooms exit `prop_donut_C` ×5, `easterEggSpawn_C` ×12, `halloweenPumpkinLocation_C` ×13, `prop_kerfuroAcc_*` accessories, `ABplushSpawner_C`, `prop_dreamplush_C`, `trigger_achievement_C` ×3, `mg_invaders_C`.
- **Decor and ambience:** `alarmLamp_C` ×11, `sirenpost_C`, `lightOut_*`, `lampBlinker_C`, `ambientLightCurve_C` ×7, `riverFlow_C` ×2 (flow push), `decalspline_C` ×2, `toiletStall_stickers*`, `prop_wallclock_C`, `clocks_C`, headtrophies.
- **Navigation and AI helpers:** `navModifierBox*` 119, `ai_heavyObstacle_C` 256, `velocityStuck_C` 24. These are only needed once NPCs path-find.
- **Audio:** eat, slurp and open cues exist (`audio/ui/eat_*`, `mreopen_Cue`, `garbage_put`/`garbage_use`, `microwave_*`). The missing ones belong to the missing interactions above (vending, coffee, bucket `water_splash_Cue`/`wade_Cue`, beer `fuel1`, toilet `supershart`).

---

## Appendix: reproduce

```
cd tools/probe
dotnet run -c Release --no-build -- piles   VotV/Content/maps/untitled_1      # 871 piles, 837 from 65 spawners
dotnet run -c Release --no-build -- allclasses VotV/Content/maps/untitled_1   # class counts used above
dotnet run -c Release --no-build -- actorsof VotV/Content/maps/untitled_1 '^trashBitsPile_C$'
dotnet run -c Release --no-build -- placed  VotV/Content/maps/untitled_1 -411 350 6564 60   # trash bits: col False
dotnet run -c Release --no-build -- datatable VotV/Content/main/datatables/list_food
dotnet run -c Release --no-build -- dump VotV/Content/meshes/chipsPile/garbageCollider    # 1 convex, z -15..18
# Blueprint bytecode: run tools/kismet-dump/bin/Debug/net10.0/kismet-dump.exe from an empty scratch folder with
# substrings (e.g. objects/trashBitsPile trasher undergroundGarbageSpawner prop_food prop_snack prop_medkit),
# then a copy of disasm.py whose root points at <scratch>/tools/kismet-dump/out.
```
