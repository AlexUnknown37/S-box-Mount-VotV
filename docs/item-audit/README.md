# Item audit (2026-12-03)

Every VotV item class, read from VotV's own Blueprint bytecode and compared with our port in `votv/Code`.

- `all.tsv`: the merged result, one row per class, sorted by priority then gap. Columns: class, parent, item, VotV behaviour, ours, gap, priority.
- `chunk01.tsv` to `chunk12.tsv`: the same rows as each audit agent wrote them.
- `00-base-rules.md`: what every item shares (pick up, hold, throw, stash, damage, breaking, fire). Written separately.
- Containers (`prop_container_*`, `prop_openContainer_*`, bins) are in `docs/containers.md`, not here.

The rows were written by Sonnet agents from the listings. They are a map of where to look, not verified facts: before porting a class, re-read its listing. Entries the agents could not settle say `unclear:`.

## Totals

VotV has 1,288 item classes that derive from `prop_C`. 697 have no code of their own and only reuse a parent. 573 with their own code were audited here (the 17 container classes were audited separately).

| Gap | Classes |
|---|---|
| missing | 386 |
| partial | 141 |
| none | 30 |
| not a player item | 16 |

| Priority | Meaning | Classes |
|---|---|---|
| 1 | a common item fails at its main job | 6 |
| 2 | noticeable | 122 |
| 3 | rare, joke or cosmetic | 445 |

## Priority 1

| Class | What is wrong |
|---|---|
| `prop_fireExt_C` | One puff that only puts out the player. VotV: 60 s of gas, held spray, puts out fires on objects, bursts and flies when damaged. |
| `prop_lighter_C` | Treated as a flashlight. VotV: lid, 100 uses, ignites things, lights cigarettes. |
| `prop_pipebomb_C` | Swung as a melee tool. VotV: RMB arms a 6 s fuse, LMB throws. |
| `prop_toolbox_C` | Opens as storage. VotV: a 10-use held repair kit. |
| `prop_vending_C` | Invented menu paid from desk points. VotV: coins and bills, stock, change. |
| `prop_medkit_bandage_C` | Heals but never stops bleeding. |

## Missing shared systems

Most gaps come from a few systems the port does not have. Each one unlocks many items at once.

| System | Items waiting on it |
|---|---|
| Fire on objects (ignite, burn, spread, extinguish) | fire extinguisher, lighter, torch, flamethrower, molotov, grill, flare, smoke detector, gas cans burning, big gas tank thruster, bomb barrel fuse, crypto miner overheating, totems, mannequin anger |
| Powered devices on a cord (`prop_corded_C`, 43 classes) | desk and floor lamps, TVs, fridge cooling, coffee maker, hot plate, mini oven, portable generator, battery chargers, UV light, crypto miner |
| In-hand actions (hold LMB or RMB, uses left) | pipe bomb and grenade arming, hacksaw, vacuum, water gun, nail gun, camera, binoculars, toolbox, wall fixer, watering can, office tape, crank flashlight, batteries in the flashlight |
| Stepped on | banana peel, soap, rake, landmine |
| Slicing with a knife | fish to steaks, potato, cheese, lemon, orange, steak |
| Food state | spoiling, cooling back to room temperature, fridge and freezer, raw food not edible, coffee spilling |
| Dragged doors (`prop_swinger_C`) | every hinged door and lid: VotV drags them with the mouse and kicks them open |
| Item racks | drive box (8), drive rack (16), floppy box (15) |
| Removing a status effect | bandage and bleeding, milk and radiation |
| Wire parts (35 classes) and novelty guns (16 classes) | all missing; VotV forbids the guns in story mode, so low priority |

## Confirmed wrong in existing code

Checked against the pak by the coordinator, not only reported by an audit agent.

- `VotvKitchen.CookedRow` and `VotvMicrowave` use raw-food ids that do not exist (`rawpatty`, `rawsausage`, `rawsteak`, `pizzad`). The real rows are `patty_r`, `sausage_r`, `steak_r`, `pizzad_0`, so these never cook; `shrimp_r` cooks into the wrong row.

## Direction

Hand-porting about 500 classes is the approach the project decided to leave (see `docs/blueprint-translation.md`). The item classes all hang off `prop_C` and the player's item interface, so running that base through the Blueprint translation layer would give most of these items their real behaviour without a port each. The shared systems above (fire, cords, in-hand use) are what the layer's engine side would need to supply.
