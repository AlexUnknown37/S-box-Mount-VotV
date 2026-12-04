# Antibreather den (`antibreatherSPawner_C`)

VotV never time-gates the cave mouth. `subAreaTransition` checks only the active event, `requiredItems` and the save slot. The night behaviour near the caves is the antibreather den, `antibreatherSPawner_2` in `untitled_1`, at UE (-65344,-59837,9004), about 36 m from the cave mouth. At night, from day 3 on, it can let an antibreather out. While one is out, the rock plug over its nest is open.

Source: `tools/kismet-dump/out/objects~antibreatherSPawner.kismet.txt`. Offsets are bytecode offsets in `ExecuteUbergraph_antibreatherSPawner`.

## Ported (`votv/Code/Components/VotvAntibreatherDen.cs`)

`VotvMap.BuildDens` creates one networked den object at the actor root, which is the position of `renderCheck_spawn`. It also passes in `blockRock` (`rocks_rock_L`, export #39121) and `blockRock1` (`abNest2`, #39122). Both are single placed meshes, so `CellPlan.Mergeable` never merges them into a static cell, and no exclusion is needed.

| VotV | Offsets | Port |
|---|---|---|
| BeginPlay runs the loop at once, then loops on `Delay 10` | 2722 -> 30, 222 | Host `Tick` at 0 s, then every 10 s |
| Night test `NearlyEqual(sun_height, 0, 0.5)` | 81 | `VotvDayNight.IsNight` (`SunHeight <= 0.5`). `SunHeight = (1 + sin elevation) / 2` is the sun arc that `Apply()` draws. `sun_height` is `(1 - dot(sun fwd, up)) / 2` (daynightCycle 14325-14597). |
| Night, no `@brether`: skip if `renderCheck_spawn.WasRecentlyRendered(0.2)` | 894 | Skip if `VotvMannequin.Seen` is true for any player |
| Line trace from the den 10000 cm toward the camera must hit static world | 956-1383 | Must hit for every player. The trace uses `IgnoreDynamic` and skips players, NPCs and, like VotV's `bIgnoreSelf`, the den's own rock and nest. |
| `RandomBoolWithWeight(0.1)` | 1393 | 10% roll |
| `box.checkForFriend()` | 1428 | Result unused in VotV, so it is skipped |
| 0.2% roll, or a `prop_food_pumpkin_C` within 2000 cm, calls `cencipede()` | 1474, 1518-1688 | The spawn is skipped (shortcut, see below) |
| `daynightCycle.timeZ.Z >= 3` | 1739 | `DayNumber >= 3`. `timeZ.Z` is `saveSlot.savedtime.Z` (daynightCycle 2506), and `DayNumber` mirrors it from 0. |
| Spawn `antibreather_C` at the spawner transform into `@brether` | 1836-1972 | `VotvNpcSync.SpawnAntibreather(den position)` |
| Day with `@brether`: destroy when it is not rendered, the player is more than 5000 cm from the den and more than 2500 cm from the creature | 277-701 | The same test for every player |
| `block()` every 5 s: if a creature is out, `canPlay = true` and the rock opens. Otherwise, if the player is more than 5000 cm away, the rock closes and `canPlay = false` | 2782-2805, 3069-3321 | Host `Block()`. The host-synced `[Sync] RockOpen` and `CanPlay` apply on every peer, late joiners included. |
| Open hides `blockRock` and its children (propagate) and sets collision 0 on `blockRock` | 2079, 2113, 3249, 3283 | Renderers of both rock and nest are toggled. Only the rock's colliders are toggled, so the nest keeps its collision as in VotV. |
| 0.2 s after BeginPlay, open if the player overlaps `caveEntryCheck` (r = 1000 cm at (-65600,-56826,8248)) | 2858 -> 1992-2113 | Checked from 0.2 s, kept open 2 s so players can finish spawning. See the cave return below. |
| `musicTrigger` (r = 500 cm at (-65450,-60031,9147)) is enabled 1 s after load. On overlap, if the player is outside `caveEntryCheck` and `canPlay` is set, `locationAmbience_cave` plays as `PlaySound2D` under a DoOnce | 2727 -> 2152, 3333-3510, 2466-2542 | Per peer, for the local player: edge-triggered once per load, played as a 2D sound through `VotvAudio.Play` |

**Returning from the caves.** VotV reloads `untitled_1`, so BeginPlay runs again. The port teleports instead. `VotvAreaTransition` (Exit) calls `VotvAntibreatherDen.ReturnedFromCaves`, which does three things:
- It resets the local DoOnce.
- It holds the music trigger for 1 s again.
- It sends `RequestEntryCheck` to the host. The host re-arms the `caveEntryCheck` test at 0.2 s and keeps it open for 2 s to allow for transform replication. The RPC is harmless from anyone, because it opens the rock only if a player really stands in the sphere.

**The creature.** It is the existing `VotvNpcSync` stand-in, unchanged: a statue mesh with a skinned idle, walk and run cycle that roams and flees. It used to spawn 400-900 in from the cave mouth at any hour and never despawned. That always-on spawn is gone, and only the den spawns or removes it now.

**Debug.** The host-only console command `votv_den [status|tick|spawn|despawn]` takes these actions:
- `tick` runs the 10 s loop without the 10% roll. All other gates still apply.
- `spawn` forces a creature out.
- `despawn` removes it.

Every action except `status` then runs `block()`, and every action prints `Out`, `RockOpen`, `CanPlay`, `SunHeight`, `Night` and `Day`.

## Not ported (shortcuts)

- **The real antibreather AI** (`objects~antibreather.kismet.txt`, 636 lines: chase, `lib.setEvent`, 60 s timer), and `antibreather_angry` and `eriebreather`. The den spawns the roaming stand-in instead.
- **`cencipede()`**: `wolfgangEggs_C` at (-68544,-57287,8344) when `eggyWolfgang_C` exists, else `centipedeHead_C` at the den. This covers the night 0.2% roll, the night pumpkin check, and the day pumpkin check (713-879). The night branches only skip the spawn, and the day pumpkin check is not run.
- **The `gameInstance.gamemode != 6` gate on BeginPlay** (2649) is not modelled.
- **Multiple players.** VotV checks player 0 only. The port requires every player to be unseen, far away and behind cover.
- **Host migration.** `@brether` is host memory. A new host forgets the creature and may spawn a second one.
- **The creature is not saved.** A reload starts with none, as a fresh BeginPlay would.
- **`caveEntryCheck` and `musicTrigger` centres** are untitled_1's measured world positions, hard-coded in `VotvMap.BuildDens`.
- **Not in the den:** the `sl_caves` sleep kick-out (`antibreatherKickout` and `cavesleep`, sl_caves 1410-2460, mainGamemode 4425-4896), and the cave transition's event, `requiredItems` and save gates. The cave mouth keeps no time gate, as in VotV.
