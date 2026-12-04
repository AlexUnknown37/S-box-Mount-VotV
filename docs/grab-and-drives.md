# Grab, hand, stash; drives; letting go on a fall

VotV 0.9.0n Blueprint bytecode from the user's pak. `MP@N` is `ExecuteUbergraph_mainPlayer` offset N, other names are
functions (`fn@N` = statement offset N). Base item rules are in [item-audit/00-base-rules.md](item-audit/00-base-rules.md) §2
and §4. Everything here is compile-checked only, not tested in game.

## 1. Which objects can be grabbed, held, stashed or dragged

### VotV

The data is the prop's `@static` / `@frozen` / `@sleep` flags and its `list_props` row (`heavy_`, `canHold_`,
`canCollect_`). `prop_C.init` replaces `propData` with the row (`init@1809..1892`) unless `ingoreFix` is set, so a placed
prop's own saved `propData` does not count when it has a row.

- **Physics.** `init@773..878`: `SetSimulatePhysics(!(static ∨ frozen ∨ sleep))`. `heavy_` (or static) switches the
  collision to the heavy profile with no CCD (`init@923..1116`).
- **Grab (E tap).** `lookAt@0..290` is true for a simulating, attached, frozen or sleeping prop. `playerGrabbed_pre`
  (`UG@2115`) wakes a frozen or sleeping one (`awakeUnfreeze`). `useAction@2620` then grabs anything simulating
  (`pickupObject`, `MP@102953`), after `playerTryToGrab` (`MP@102632`) had its say. So every prop that is not `@static`
  can be grabbed. `prop_wallAttachable` (`@doStick`) unsticks in `playerGrabbed_pre` (`UG@1131`).
- **Heavy drag.** `pickupObject` sends a `heavy_` prop to the heavy-drag joint (`MP@101065` → `MP@97784`) unless
  `hulkMode`. There is no mass rule.
- **Hand (R tap).** `Hold Object`: `canBePickedUp` veto (`@364`), frozen wakes (`@1080`), `ignoreSave` refuses, then the
  body must simulate and `heavy_ ∨ ¬canHold_` refuses (`@1296..2269`, `@2126`, `@2186`).
- **Stash (R hold).** `putObjectInventory2`: `canBeCollected` veto (`@156`), then `propInventory.addObject` wants
  `canCollect_` (`@707`), not `heavy_` (`@752`) and the volume to fit (`currVol + vol ≤ maxVol`, `@3195..3378`; the
  volume is the mesh's convex volume × `volumeMultiply_`). It never asks `canHold_`.
- **Into a container.** `canBePutInContainer` = `canHold_ ∧ ¬heavy_ ∧ ¬static ∧ ¬ignoreSav`; `canPickup` = `canHold_ ∧
  ¬(static ∨ frozen)`.

The pure part is `ActorRules.PropRules(static, heavy, canHold, canCollect)` (`votv/Code/Unreal/WorldReader.cs`):
grab = ¬static, drag = grab ∧ heavy, hold = grab ∧ ¬heavy ∧ canHold, collect = grab ∧ ¬heavy ∧ canCollect (+ volume).

### What the port did

- `VotvInventory.CanCollect` was the one gate for both the hand and the pockets, and it refused `heavy_ ∨ ¬canHold_`,
  plus anything over 150 L or 80 kg. So a `canCollect_`-only prop (the crate, `garb_b`, torch holders) could not be
  stashed, and a `canHold_`-only one (the briefcase) could not be held.
- `IsHeavy` dragged anything at or over 40 kg VotV mass (body mass × `massMultiply_`) as well as `heavy_`, except
  `orderBox` and the mannequins.
- `WorldReader.ReadBody` treated `@frozen` and `@doStick` like `@static`: no body, and `VotvMap.Describe` set
  `CanCollect = canCollect ∧ loose`, so the 71 frozen or wall-stuck props (20 burgers, signs, trophies, notes, the
  keycard, the shovel, the rifle, torch holders) could not be taken at all.

### What changed

- `VotvInventory.CanHold` (new) and `CanCollect` follow `PropRules` with the row's flags; `CanTake(go, mode)` picks one
  for `CollectFor` (modes 1 hold and 3 use: hand; 0 collect and 2 wear: pockets) and for the host's `HostCollect`
  check (`VotvWorldSync.Inventory.cs`). `Free` is the shared "may be taken at all" part (not a player, vehicle,
  hinge, station or seat; `VotvPropMeta.CanCollect`). A prop without a row keeps the old size and mass guess.
- `IsHeavy` reads only `heavy_`. The orderBox and mannequin exceptions are gone (orderBox is `heavy_` in the table, so
  it drags; `VotvMass` still uses its unmultiplied mass, so the drag is at full strength).
- The interaction menu offers Hold from `CanHold` and Collect from `CanCollect`; the "Use" row needs `CanHold`. The
  wheelie bin's mouth takes what passes `CanHold ∧ CanCollect` (`canPickup` + `addObject`).
- A bodyless prop the map lets go of (`VotvPropMeta.CanCollect`) can be grabbed whatever its hold and collect flags,
  as VotV grabs anything not static (`VotvInteract.CanGrab`).
- `WorldData.Prop` gained `Static` and `Frozen` (`@frozen` or `@doStick`). `VotvMap.Describe` makes a frozen or stuck,
  non-static prop takeable without a body (grab gives it one through `MakeDynamic`, as before for bodyless props);
  its `VotvPropMeta.CanCollect` now means "may be taken" and the row decides hand and stash. Catalog-built props
  (`VotvPropCatalog.Build`) and items rebuilt from a name (`VotvItem.FromName`) no longer copy `canCollect_` into
  `CanCollect` / `NoCollect`, because the rule reads the row itself.

### Size of the effect (main map, `probe grabrules`)

1887 placed props, 1823 with a row and a mesh: 125 static, 71 frozen or stuck. Category changes ("old" models the
port's rule on the data, without the engine's own pins for enclosed, oversized or non-convex props; the 40 kg rule
uses the map builder's size-based mass estimate):

| Props | Old → new | Examples |
|---:|---|---|
| 1621 | unchanged | |
| 63 | static → carry + hold + stash | burgers, signs, trophies, notes, `cam_s` |
| 53 | drag → carry + stash | `crate`, `garb_b`, `microwave2_0`, `palete` |
| 40 | drag + hold + stash → carry + hold + stash | `bedtable`, `bucket`, `chair`, `pot`, `rock` |
| 28 | carry → carry + stash | `fpot_1`, `garb_c`, `microwave2_1`, `minelight_1` |
| 9 | carry → carry + hold | `briefcase`, lounge chair and table |
| 8 | static → carry + stash | `torch_h` |
| 1 | static → carry | `mann1` |

On top of that the 42 placed drives move from "station, carried by script" to carry + hold + stash (section 2).

## 2. Drives

### VotV

- `driveSlot_C` has a `drivePort` box (extent 5 × 12 × 5 cm at the actor origin, collision on 0.2 s after BeginPlay).
- **Physical insert.** Begin overlap (`UG@266 → 54`): unless `isRecentlyDetached` or a drive is already in, `putDriveIn`
  (`UG@1358`): cast to `prop_drive`, `drive.driveInSlot(self)`, port collision off, `driveIn` broadcast,
  `drive.setPropProps(frozen = true)` (physics off), snap to the port transform (`@473`), **the player's
  `dropGrabObject()`** (`@590`), `drive.slot = self`, `audio_in`.
- **From the hand.** `playerUsedOn` (LMB on the slot, `UG@1098`): `simulateDrop(false, place = true, false)` puts the
  hand item down, then `putDriveIn(lastDroppedItem)`; if nothing was dropped, the hint "drive insert error".
- **Taking it back.** The drive is frozen, so E tap first wakes it (`playerGrabbed_pre`), then `prop_drive.playerTryToGrab`
  calls `slot.drivePulledOut()` and the grab goes on: **the drive ends up physically grabbed**. R tap / R hold go
  through `playerTryToHold` / `playerTryToCollect` → `driveAction` (`UG@600`): unfreeze, 8 cm up along its own Z,
  `drivePulledOut`, physics on, then `Hold Object` (**in the hand**) or `putObjectInventory2` (**stashed**).
- `drivePulledOut` (`UG@929 → 812`): `drive.slot = None`, `driveOut` broadcast, `isRecentlyDetached = true`, port
  collision back on, `audio_out`. End overlap clears `isRecentlyDetached` (`UG@1031`), so the drive is not swallowed
  again until it has left the port.
- Otherwise a drive is an ordinary prop: `drive` row `heavy_` False, `canHold_` and `canCollect_` True.

### What the port did, and the "cannot put the drive down" bug

Placed drives were desk stations (`VotvComputer` with `Station "Drive"`), never loose props. E on a drive set
`VotvComputer.Carrier`, and the host then moved the drive every frame to the carrier's eye + right 16 + forward 6 −
18 down, in the eye's own rotation. E on a slot inserted the carried drive; E on a loaded slot ejected it straight
back into `Carrier`. The only way to let go was E on the drive itself ("take" → `PutDown`).

**Cause:** the carried drive rides about 76° off the crosshair and turns with the view, so it can never be aimed at,
and no other key (R, G, a fall) touched `Carrier`. A drive taken back out of a slot (or picked up at all) could only be
put into a slot again, never put down. A drive in the inventory went in as a fresh blank copy cloned from a map drive
(`insertheld` / `BlankDrive`), losing the recording.

### What changed

- `Carrier` is gone (`VotvComputer`, `VotvReceiver`, `VotvDriveSlot`, `VotvDrone`). A free drive is a loose prop:
  `VotvMap` lets `Station "Drive"` placements become rigid bodies (and pin candidates), so it is grabbed, held, stashed
  and dropped like anything else (`VotvInventory.Free` lets drives through). Its recording stays on its
  `VotvComputer.Media` through all of these, because a stashed item keeps its hidden object.
- **Physical insert:** `VotvDriveSlot.OnUpdate` (host) looks for a free drive touching the port box (10 × 24 × 10 cm)
  and calls `VotvReceiver.Insert`: the host takes the body back (`DropOwnership`), turns its motion off, snaps it to the
  port, sets `Dock` / `Inserted` and the synced `VotvComputer.Docked`. The grabbing player lets go by itself
  (`VotvInteract.FixedUpdate` releases a body that stops moving or becomes a proxy), which is VotV's `dropGrabObject`.
  `VotvDriveSlot.Detached` is `isRecentlyDetached`. The slot's use box is now a "votv-usable" trigger so a drive can
  pass into it.
- **From the hand:** use (E) on the slot with a drive in hand → `VotvWorldSync.InsertHeldDrive` →
  `RequestDrive` → `HostDrive` (host, `CallerNear`-checked): the item is put down at the port through `HostSpawn` (the
  very drive that was collected) and inserted; a drive with no recording object only lands there ("drive insert
  error"). Bought or dropped `prop_drive_*` copies get their own `VotvComputer` (`VotvMap.AttachWorldDevice`).
- **Taking it back:** use on the slot or on the drive ("Pull out drive") → `VotvReceiver.Eject`: 8 cm up, physics
  back on, `Docked` false, the slot's `Detached` set. The drive is then a loose prop next to the port.
- A docked drive cannot be grabbed, held or stashed until it is pulled out (`VotvInteract.CanGrab`,
  `VotvInventory.Free`), since only the host knows its frozen body.

## 3. Letting go on a fall

`ragdollMode(true, …)` (`@595..689`): after `gamemode.wakeup()` and `faint`, `input_rotate = input_fire = false`,
`simulateDrop(dontWakeup false, place false, dontCollect true)` puts the hand item down in the world, and
`dropGrabObject()` releases the physics grab. Punches (`punch@566`) and death (its `death` argument) come through
`ragdollMode` too.

The port's `VotvRagdoll.Begin` (every trip, hard landing, slap, faint and the ragdoll key go through it) released the
grab but only holstered the hand item. It now drops it with `VotvInventory.Drop` (host-authoritative: the host spawns it
for everyone and the hand model clears for others through `ShowHeldItem`).

## 4. The Help Manual against the bytecode

- grabHold / heavyObjects: the manual's Shift + E pivot pull (the white line) is the `heavyPull` / `heavyPull_loc`
  constraints in `dropGrabObject` (`MP@96087..97052`). The bytecode also drags every `heavy_` prop on a plain grab
  (`MP@101065`); the manual says tables and supply crates are moved with Shift + E. Not ported: the Shift pivot grab.
- storage: Shift + E with an item in hand to put it into the looked-at container is not ported.
- floppyZip_2 says discs can be thrown into their slots; drives work that way now, floppies still need the hand.
- signalProcessing says to put the drive "into the slot"; the bytecode does that from the hand with LMB on the slot
  (`playerUsedOn`). The port uses E on the slot, as it does for floppies.

## 5. Not done, or to check in game

- In game: a drive pushed or thrown into each desk port goes in and the grab ends (host and client); a drive in hand goes
  in with its recording; pulling it out leaves it free and it is not swallowed again while it lies in the port; the
  docked drive faces the right way (shortcut in `VotvReceiver.Insert`); burgers, signs and other frozen props come off
  when grabbed, held or stashed; a fall drops the hand item for everyone.
- VotV pulls a slotted drive out and grabs, holds or stashes it in one press; the port pulls it out first, then the
  player takes it.
- A bodyless (frozen) prop can be physically grabbed only by the host (`MakeDynamic` is host-only, as before); clients
  can hold and stash it.
- Engine pins stay: props enclosed in another hull, over 3 m, or with mesh collision stay static although VotV
  simulates them.
- Stash volume is one item's bounds × `volumeMultiply_` against a fixed 150 L, not the convex volume against free room.
- A placed prop without a row still uses its saved `propData.canCollect`; one with `ingoreFix` should too.
- Drive recordings are not saved (they were not before either).
- Shift pivot grab, Shift + E into containers, `hulkMode`.
