# Safe (`prop_safe_C`, `prop_safeDoor_C`, `ui_safe`)

From the cooked Blueprints: `objects/prop_safe`, `objects/prop_safeDoor` (a `prop_swinger_C`), `objects/prop_safe_maid`
(only the CDO `objects: [kerfoout_maid]`), `umg/interfaces/ui_safe`, and `main/mainPlayer` for the wheel input. Offsets are
bytecode offsets in each function (`tools/probe bp-disasm`). Our code: `SafeDial` (`votv/Code/Unreal/SafeDial.cs`, pure,
self-checked by `probe safe`), `VotvSafe` (`votv/Code/Components/VotvWorldDevices.cs`), `VotvHingeProp.Safe`.

## How it opens, from the player's side

1. Look at the safe's door while it is locked: "Use mouse wheel to unlock the safe" (`prop_safeDoor.lookAt`). The only
   action offered is 4, use (`getActionOptions`).
2. Press use: `actionOptionIndex(4)` calls `ui_safe.enter(safe)`. It sets the door's `number` 0, `pass` "", `dir` false,
   shows the widget (eight "0" digits, a red marker under the first) and the hint "Use Mouse Wheel or Right and Left arrows".
3. Each wheel notch up (or Right) is `scrollUp`, down (or Left) is `scrollDown`. Every notch plays `tick1` (0.4, pitch 2)
   and turns the number by one, wrapping 0 to 9. When the number lands on the next password digit, a second, louder
   `tick1` (0.6, pitch 1.7) plays: the "click".
4. Turning the other way than the last notch first enters the number shown as the next digit (`pass += number`), plays
   `mechanicalssmaller1` (0.3, pitch 2) and moves the marker one slot right. `dir` starts false (down), so the first digit
   is entered by the first notch up.
5. At the eighth digit: wrong, the digits reset to 0 with `mechanicalssmaller2` (0.5, pitch 1.5) and the dial starts over;
   right, `mechanicalssmaller4` (0.5, pitch 1.5), the safe unlocks, its `objects` spawn inside, and the widget's handle
   spins once over 2.5 s with `rozdoor`, then the widget closes.
6. The door is now an ordinary `prop_swinger`: the player swings it open. Nothing in the safe opens the door by itself.

## Statement table

`WD` is `votv/Code/Components/VotvWorldDevices.cs`, `SD` is `votv/Code/Unreal/SafeDial.cs`, `HP` is
`votv/Code/Components/VotvHingeProp.cs`.

| VotV (function @ offset) | Statement | Ours |
| --- | --- | --- |
| `prop_safe` CDO | `locked: True`, `password` "", `objects` [] | `WD:155` `Locked = true`; map values `VotvMap.cs:803`, read in `WorldReader.cs:1249-1253` |
| `prop_safe.ReceiveBeginPlay` → ubergraph @25-@986 | if `password` empty, 8 × `RandomIntegerInRange(0, 9)` concatenated | `WD:177` (host) → `SD:52-57`; also lazily `WD:245` |
| ubergraph @1014-@1111 | `doorObj` = the `door` child actor | `VotvMap.cs:1190` (`hinge.Safe`), `WD:164` `Door` |
| `updLock` @0 | `doorObj.locked = locked` | the door reads `Safe.Locked` (`HP:35`) |
| `prop_safeDoor.ReceiveBeginPlay` @119-@214 | `safe` = parent actor | `VotvMap.cs:1190` |
| `prop_safeDoor.lookAt` @64-@299 | `SelectString("Use mouse wheel to unlock the safe", swinger text, safe.locked)` | `HP:56` |
| `prop_safeDoor.getActionOptions` @91-@172 | options `[4]` while `safe.locked`, else the swinger's | `HP:61` (use dials while locked), `HP:104` (host refuses to swing it) |
| ubergraph @234 | `actionOptionIndex`: only if `safe.locked` | `WD:229` |
| ubergraph @266-@312 | only action 4 → `ui_safe.enter(safe)` | `HP:61` → `WD:181-195` |
| ubergraph @379-@530 | bind `scrollDown`, `scrollUp` to the player's wheel and `uiQuit` to `ui_safe.eventQuit` | `WD:208-214` (polled while the dial is open) |
| `ui_safe.enter` @46-@99 | `setActiveInterface(self)`, visible | `WD:187` `OpenModal` |
| `ui_safe.enter` @134-@265 | door `number` 0, `pass` "", `dir` false | `WD:230` → `SD:20` |
| `ui_safe.enter` @320-@334 | `setScrollAngle()`, `reset()` | `WD:186`: a fresh widget is that state |
| `ui_safe.enter` @348 | `addHint("Use Mouse Wheel or Right and Left arrows")` | `WD:192` |
| `ui_safe.OnMouseWheel` @47-@281 | delta > 0 `scrollUp`, < 0 `scrollDown`, then `setScrollAngle()` | `WD:210-212` (one request per notch), angle `WD:290-293` |
| `ui_safe.OnKeyDown` @47-@311 | Right `scrollUp`, Left `scrollDown` (no `setScrollAngle`) | `WD:213-214`, `wheel` false skips `WD:290-293` |
| `ui_safe.OnKeyUp` @47-@207 | Tab or Escape → `quit()` | `VotvPlayerSystem.cs:488` (Tab), `UpdateModal` (Escape) |
| `mainPlayer` @44439 / @45488 | the wheel input actions broadcast `input_scrollDown` / `input_scrollUp` even with an interface open | not needed: the widget's `OnMouseWheel` is the one path ui_safe's UIOnly input mode leaves |
| `scrollDown` → @814, `scrollUp` → @1152 | `tick_next()`: `PlaySound2D(tick1, 0.4, 2)` | `WD:271` |
| @833-@863, @1171-@1201 | if `dir` is already this way, skip to `addNum` | `SD:29` |
| @898 / @1216 | `dir = false` / `true` | `SD:31` |
| @909-@992, @1227-@1310 | `pass = pass + Conv_IntToString(number)` | `SD:32` |
| @1019 / @1337 | `checkPass()` | `SD:33` |
| @1033 | `PlaySound2D(mechanicalssmaller1, 0.3, 2)` | `WD:284` |
| @1093 | `ui_safe.setPos()`: `img_numberPos` to (len(pass) × 50, 0) | `WD:285` |
| @878 / @1356 | `addNum(-1)` / `addNum(1)` | `SD:36` |
| `addNum` @0-@121 | `number = (number + add + 10) % 10` | `SD:36` |
| `addNum` @148 | `checkNum()` | `SD:38` |
| `addNum` @162-@199 | `ui_safe.setNumber(len(pass), number)` | `WD:289` |
| `ui_safe.setNumber` @0-@88 | `text_num_<id>` = number (ids 0-7; others hit no widget) | `WD:289` (`length < 8`) |
| `checkNum` @11-@229 | `GetSubstring(password, len(pass), 1) == Conv_IntToString(number)` → `tick_correct()` | `SD:38` → `WD:287` |
| `tick_correct` @0 | `PlaySound2D(tick1, 0.6, 1.7)` | `WD:287` |
| `checkPass` @5-@139 | only when `len(password) == len(pass)` | `SD:45` |
| `checkPass` @149 | `ui_safe.reset()`: every `text_num` "0", `img_numberPos` to 0 | `WD:274-275` (the marker by `WD:285`) |
| `checkPass` @212-@272 | `password == pass` | `SD:46` |
| `checkPass` @282 | `PlaySound2D(mechanicalssmaller4, 0.5, 1.5)` | `WD:278` |
| `checkPass` @342-@375 | `safe.locked = false`, `safe.updLock()` | `WD:249` → `WD:307` |
| `checkPass` @411 | `safe.opened()` | `WD:308-313` |
| `checkPass` @447 | `openAnim()` → ubergraph @76 `openAnimationTL.PlayFromStart()` | `WD:279` |
| `checkPass` @462-@553 | else `pass = ""`, `PlaySound2D(mechanicalssmaller2, 0.5, 1.5)`, `dir = false`, `number = 0` | `SD:47`, `WD:283` |
| `openAnimationTL` template | `TimelineLength` 2.5; track `a`: cubic key (0, 0, tangent 0.5) to (2, 1, tangent 0) | `SD:60`, `SD:62-71` |
| `openAnimationTL__soundOpen__EventFunc` → @15 | event key at 0: `PlaySound2D(rozdoor, 1, 0)` | `WD:281` (pitch 0.4: UE clamps pitch to its 0.4 minimum) |
| `openAnimationTL__UpdateFunc` → @1381-@1513 | `canvas_handle` and `canvas_handle_shadow` angle = `Lerp(0, 360, a)` | `WD:200-205` |
| `openAnimationTL__FinishedFunc` → @1641 | `ui_safe.quit()` | `WD:206` |
| `uiQuit` → @1636, @745, @594 | unbind the wheel and quit delegates | closing the modal ends the polling (`WD:173` `Dialing`) |
| `ui_safe.setScrollAngle` @0-@206 | `canvas_scroll`, `canvas_scroll_shadow` angle = number / 10 × 360 | `WD:292-293` |
| `prop_safe.opened` @51-@1487 | for each row of `objects` | `WD:309` |
| `opened` @456-@1000 | at `RandomPointInBoundingBox(spawnbox.RelativeLocation (0,0,58), BoxExtent (20,16,30))` in actor space, actor rotation, scale 1 | `WD:311-312` |
| `opened` @249-@2913 | `Prop To Object(row)`: the row's class (`init`, `name`), `prop_food_C` with `foodData`, or `prop_C` with `name` | `VotvPropCatalog.Spawn(row, …)` (`WD:312`), which builds any list_props row |
| `prop_safe.broken` → @1161, `prop_safeDoor.broken` → @1599 | `hacked()` | `WD:320-323` `Hacked()` |
| `hacked` @0-@39 | if `locked`: `locked = false`, `updLock()`, `opened()` (no sound, no `openAnim`) | `WD:322` |
| `prop_safe.getData` | saves `password` (strings slot 0), `locked` (bools slot 1), `objects` (names slot 1) | `VotvSave.World.cs:122-126` |
| `prop_safe.loadData` @43-@457 | restores `locked`, `updLock()`, `objects`, `password` | `VotvSave.World.cs:254-258` |
| `prop_swinger.playerGrabbed` @2714-@2779 | a locked door can't be dragged | `HP:61`, `HP:104` |
| `prop_safeDoor` CDO | `isLockable`, `isBackwards`, `locked`, `swingLimitAngle` 60, `rotateAxis` -90, `audio_open` `metalContainerOpen`, `audio_close` `doorClosed` | `WorldReader.cs:1255` now reads it as a swinger, so `BuildHinges` hangs it (swing 0 to -120 about Z) and parents it to a loose safe |

Multiplayer: the password and the dial (`number`, `dir`, `pass`) live only on the host (`WD:159`, `WD:167`). A player's use
(`RequestEnter`) and each notch (`RequestScroll`) go to the host, checked with `VotvRpcGuard.CallerNear` (250). The host
answers that player only (`WD:251-253`, `Turned`): the new number, the digit count and the step flags (entered a digit,
correct tick, reset, opened). That is what the player hears and sees in VotV. `Locked` is synced, so every player and late
joiners see the door unlock; spawned objects are network props; the door's `Open` is the swinger's own sync.

## Left out, and why

- **The open door's drag.** VotV swings an unlocked `prop_swinger` by dragging it; our `VotvHingeProp` swings it with use,
  as every other swinger in the port does (docs/swinger-doors.md).
- **`hacked()` has no caller.** VotV calls `broken` from the hacksaw finishing a cut (`prop_hacksaw` @4243) and from
  `comp_physicsImpact` breaking a prop with a `list_breakableProps` row. There is no `safe` row and the port has no
  hacksaw, so `Hacked()` is written but nothing calls it yet.
- **`@objects` is not saved.** It comes from the map on every load and `opened()` never changes it.
- **Two players at one safe** share one dial, as they would share VotV's door variables; each hears only their own notches.
- **A bought or spawned safe** (not sold in the store) gets `VotvSafe` but no door, so nothing opens its dial.
- **The `setActiveInterface` input lock.** VotV's UIOnly mode stops all game input; our modal frees the mouse and stops
  look and use as other port windows do.
