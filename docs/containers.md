# Containers, bins and the dumpster

What VotV's Blueprints do (read from the pak with `tools/probe bp-disasm` / `dump` / `datatable`), then what the port does.

## VotV's rules

**Two families.** `prop_container_C` has a `propInventory` (a list of saved objects, `saveSlot.GObjStack[propInventory.index]`).
`prop_openContainer_C` has none: it only tracks what physically lies in its `Box`.

| Class | Parent | What it is |
|---|---|---|
| `prop_garbageBin_C`, `_blue/_brown/_green/_yellow/_black_C` (no code) | `prop_container_C` | wheelie bins: storage |
| `prop_container_suitcase_C` (no code) and the other `prop_container_*` | `prop_container_C` | storage |
| `prop_garbageContainer_C` (the big dumpster) | `prop_openContainer_C` | open box, no storage |
| `prop_openContainer_wastebasket_C` | `prop_openContainer_C` | open box, no storage |
| `prop_garbageBin2_C` | `prop_C` | plain prop |

**Putting things in a `prop_container_C`.**
- Thrown in: `overlap` begin-overlap (`ExecuteUbergraph` 3740) waits a frame, then `putObjectIn_overlap` (0-697) stores the actor
  if it is not the container, the container is not `@locked`, the touching component simulates physics, the actor is not
  `ignoreSave`, and `prop_C.canPickup` (= `propData.canHold_ && !static && !frozen`). Then `propInventory.addObject`, the actor
  is destroyed and the `Audio` component (`inventory_Cue`) plays.
  - Base `prop_container` `overlap` is `NoCollision` (10,10,5 at z 45); only `dingus` (3861, after a put or take) switches it on.
    `prop_garbageBin` overrides it to `QueryOnly`, BoxExtent (22,22,5) at (0,0,84): the bin's mouth. Its body collision fills
    the inside up to z 79 (`garbagebin2_garbbody` hull 0), so things thrown in rest in that box.
  - `prop_garbageBin`'s own `Box` begin/end overlap events (`ExecuteUbergraph` 101 / 168) are empty.
- Used on while held: `playerUsedOn` (4324) with sprint held (`player.input_run`) calls `addObject` on the held actor, else
  nothing; a failed add hints "Not enough space". `mainPlayer` calls `playerUsedOn` on the aimed actor with `@holding_actor`.
- `propInventory.addObject` (0-3857): refuses a class in `@filter` ("canNOT be transferred"), a prop without `canCollect_`
  ("not a prop") or one that is `heavy_`; only a `prop_mailbox_C` refuses containers. Room: `Get Volume` + `currVol <= maxVol`
  (unless `@infinite`). The object's full `getData` is stored, so a container stored in a container keeps its contents.
- Capacity: `propInventory.init` (38-421) `maxVol = (2·@volume).x·y·z · volumeMult²`, or `@customVolume`. Bins `@volume`
  (20,20,55), suitcase (25,15,40), base (25,25,25).

**Taking things out.** `extract` / `getObject` (`propInventory.takeObj`, spawn at the player, `putObjectInventory2`). `broken`
(3795) and `broken_fire` spill every stored object around the container.

**Opening.** `getActionOptions` returns action 4 only (bin: only when looking at `overlap`); `actionOptionIndex` (4210) action 4
→ `openContainer` (4802 → 3920): `@locked` hints "Cannot open", else `gamemode.openPropInv`. `playerHandUse_RMB` (4309) opens a
held one. `lookAt`: "Use to view contents".

**Holding and stashing.** No container-specific rule: `list_props` `canHold_`, `canCollect_`, `heavy_` (the row is the CDO
`@name`). `suitcase` true/true/false (holdable, stashable), `garb_b` false/true/false (not holdable), `garbContainer`
true/true/true (heavy: dragged). Stashed, a container's `getData` carries `propInventory.index`, so contents stay.

**Bin lid.** `cap` is a `ChildActorComponent` on the bin's `StaticMesh`, a `prop_swinger_C` (`axis` X, vertical, `axisLocation`
(0,-32.73,96.045), `swingLimitAngle` 135, `swingOffset` 265), dragged open by the player on its physics constraint.
`prop_garbageBin.init` paints body and cap with `@type`'s colour.

**`prop_openContainer_C` (dumpster).** On tick, props resting still in `Box` are collected into `itemsInside`; while held
(`playerHoldPre` → `isHolding`) or tilted they are glued (`setPropProps` + attach, 2940-3678) and released when it tips
past dot 0.25 or is destroyed (3886). `checkPickup` sets `canHold_` / `canCollect_` to "nothing inside".

**Points.** None of `prop_garbageBin`, `prop_container`, `prop_openContainer`, `prop_garbageContainer` or `prop_garbageBag`
touches points. (Trash rows have a `price_`, e.g. `garbBag` 2; selling goes through the drone, not checked here.)

**Placed bins.** In `untitled_1` the base's black bin (`prop_garbageBin3`) is placed already tipped over (its `axis` billboard
sits at (24,3343,6220), not above the root); the blue and green ones stand upright at z 6170 over `garbagePileSpawner33`.

## The port (2026-12-03)

- `VotvMap.KindOf`: `prop_garbageBin_*` are containers; `prop_garbageContainer_C` and `prop_openContainer_*` no longer are.
- `VotvGarbageBin` (`VotvWorldDevices.cs`) on each bin: the host checks the mouth box every 0.1 s (`@overlapDelay`). A
  moving loose prop that `VotvInventory.CanCollect` allows and that `VotvItem.Fits` is hidden (`SetHidden`) and added to the
  bin's `VotvStorage`, then `RestoreContainer` broadcasts it (late joiners get it from `storageEdits`). Open, take out and save
  are the existing container code. The invented "dispose trash for points" `VotvDumpster` is gone.
- Dumpster: nothing attached; things thrown in lie on its hollow collision.
- `VotvInteract`: containers get "Hold" when `CanCollect` allows it (suitcase yes, bins no); contents ride with the item.
- `BuildHinges`: a swinger whose root actor is a loose body (the bin lids) is parented to it, so it rides the bin.
- `VotvSave.RestoreWorld`: an older save's storage in a dumpster or wastebasket is spilled back into the world there, and a
  saved map dumpster is not spawned again.

## Gaps

- No sprint+use "put held item in" (`playerUsedOn`); the container window does that job.
- Capacity is the mesh-bounds estimate (`VotvInventory.ContainerVolume`), not `@volume` (bin 176 L, suitcase 120 L), and item
  volume ignores `list_props volumeMultiply_` (`garbBag` 0.01), so a filled bag counts as its mesh box.
- Thrown-in storage is only on the bins; other containers' `overlap` starts `NoCollision` and the `dingus` re-enable is not ported.
- Mouth test is the box's world AABB, a little wide on a tipped bin. Lid stays a keyframed swing, not a dragged constraint.
- Dumpster glue-on-hold is not ported (it is a static fixture here). Bins only show "Open" anywhere on the body, not only at the mouth.
- Bins tipping at load: not proven without running the game. Evidence: the old code built the lid as a separate keyframed
  collider at the bin's rim, overlapping the bin's own loose body (now one body); the base bins also sit on
  `garbagePileSpawner33`'s kinematic mounds; the black one is tipped in VotV's own data.
