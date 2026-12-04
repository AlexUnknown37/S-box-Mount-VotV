# Item base rules: `prop_C`, its components, and the player side

Read this before any per-class note in this folder. Every VotV item is a `prop_C` subclass (or a class spawned in
its place), and most per-class behaviour is an override of a stub described here.

Sources: VotV 0.9.0n Blueprint bytecode from the user's pak. `fn@N` means statement offset N in function `fn`.
`UG@N` is `ExecuteUbergraph_prop`. `PI@N` is `ExecuteUbergraph_comp_physicsImpact`. `FL@N` is
`ExecuteUbergraph_comp_flammable`. `MP@N` is `ExecuteUbergraph_mainPlayer`. Other player functions are named.
Listings: scratchpad `items/disasm/prop.txt`, `mainPlayer.txt` and `items/base/*.txt` (`int_objects`,
`comp_physicsImpact`, `comp_flammable`, `propThrown`, `propInventory`, `ui_UI`, `lib`, `mainGamemode`, `explosion`).
Native maths is taken from [physics-impact.md](../physics-impact.md).

## 0. Shape of the base class

- Components (SCS in the `prop` dump): `StaticMesh` is the **root** (ObjectType PhysicsBody, CCD, hit events on).
  `physicsImpact` (`comp_physicsImpact_C`) holds health, damage, sounds, gibs and scraping. `propThrown`
  (`propThrown_C`) holds the thrown-prop hit logic. `comp_flammable_C` (fire) and `comp_nametag_C` are added at
  runtime.
- Interfaces: `int_save_C` (getData/loadData), `int_player_C` (player-facing events), `int_objects_C` (world and
  tool events), `cppInterface` (events the C++ calls), `int_coms_C` (gamemode broadcasts).
- **Nearly every event on `prop_C` is an empty stub.** `UG@393..474` is a run of bare `pop`s. Each of these entry
  points returns at once: playerStepped 474, beginHoldingObject 473, playerHoldPre 472, unequpped 471,
  playerHitWith 470, playerHoldPost 469, playerUnequip 468, updateStrAgl 467, damageByPlayer 466, thrown 465,
  broken_fire 464, broken 463, kicked 462, player_use 461, driveDetached 460, reachedByLightning 459,
  crowbarOpen 458, driveBrokenNearby 457, craftDepleted 456, lookedAt 455, sendTag 454, padlock_unlock/lock 453/452,
  upgradeTake 451, playerUsedOn_delay 450, playerUnsit/Sit 449/448, insertBattery 447, hookTension 446,
  cleanSponge 445, crafted 444, hooked 443, attemptIgnite 442, playerUsedOn 441, slice 440, bitten 439,
  reachedByExplosion 438, playerLookAway 437, stepped 436, actionName 435, accumulate/addTemperature 434/433,
  microwaveElec 432, playerHandAnyKey/Mouse/MouseWheel 431/430/429, playerHandRelease_LMB/RMB 428/427,
  exploded 426, playerHandUse_LMB/RMB 425/424, actionOptionIndex 423, receivedPhyiscsDamage 422, microwave 421,
  steppedOn 420, unhook 419, digUp 418, physPreDestroyed/physDestroyed 417/416, virus 415, eaten 414,
  leave/enterWaterOrigin 413/412, leave/enterWater 411/410, **impactDamage 409**, impactSquishCPP 408,
  exitTheWater/enteredTheWater 407/406 and the intComs_* hooks 393..405.
- Events with real base code: BeginPlay, Destroyed, addDamage, impactDamageCPP, fireDamage, ignite,
  extinguishFire, setPropProps, setKey, setIgnoreSave, sendName, playerGrabbed_pre, intComs_settingsApplied,
  intComs_gamemodeBeginPlay, the sleep-wake hit, plus the functions `init`, `getData`, `loadData`, `lookAt` and the
  `can*`/`as*` answers.

## 1. The item interface (what an item receives or answers)

"Base" is what `prop_C` does unless a subclass overrides it. Callers are the call sites found in the scanned
Blueprints. "No BP caller found" means no caller in the object listings, `mainPlayer`, `lib`, `mainGamemode`, `ui_UI`
or `explosion`. It may still be called from a widget or native code.

### 1a. Player looks, uses, opens the menu

| Event / function (args → out) | Who calls it, when | Base `prop_C` |
|---|---|---|
| `lookAt(player, hit → return, text, boundObjectReplace, number)` | `LookAtFunction@3381` on every look trace. `useAction@2442`, grab `MP@100546` and `selectedAction@79` gate on it. | `return = IsSimulatingPhysics ∨ attached ∨ frozen ∨ sleep ∨ returnLookAt`. text "", no replace, 0 (`lookAt@0..340`). Static, unfrozen props are not "lookable". |
| `playerLookAway(player)` | `LookAtFunction@2291` when the look target changes | stub |
| `lookedAt(player, hit, comp)` | no BP caller found | stub |
| `getName(→ displayName, propName)` | `LookAtFunction@5223` hover name | Looks up `propRenderer.objectDispNames` by `name` (`getName@0..311`). |
| `playerGrabbed_pre(player, hit)` | E release, before `useAction` (`MP@91869`) | `UG@2115`: `SetLifeSpan(0)` (cancels any despawn timer), `touched.Broadcast`. If frozen or asleep → `awakeUnfreeze` (`UG@526`: frozen = sleep = false, detach, `init()`, `awoken.Broadcast`). **This is how a sleeping prop wakes before E acts on it.** |
| `player_use(player, hit)` | `useAction@3472` (E on a lookable target that is not simulating physics) and `MP@102505` | stub |
| `playerGrabbed(player, hit)` | E release, after `useAction` (`MP@92019`, also `MP@114889`) | stub |
| `kicked(kick)` | `useAction@2143/3118` with false when E grabs a physics prop. `kick@4499` with true when the player walks into it. | stub |
| `getActionOptions(player, comp, actor, numberIn → options[], options_enum[], optionsNamesOverlay[], number, lookAtCenter)` | `buildActionList@280` when E is held ≥ `holdDelay` | Returns empty lists (`getActionOptions@61..177`). The local `["Pickup","Hold","Collect"]` is dead. Empty means "Cannot use" (`MP@92816`). |
| `actionOptionIndex(player, hit, action:byte, comp)` | `useSelectedAction@999` when an enum option is chosen | stub |
| `actionName(player, hit, name)` | `useSelectedAction@383` when a string option is chosen | stub |
| `skipRadial(→ skip)` | `skipGrabRadial@475` | false |
| `canBeUsedHold(→ return)` | RMB with item in hand (`MP@38375`) | true |
| `isButtonUsed(→ failed)` | no BP caller found | false |

The option bytes are `enum_interactionActions`. Display names in stored order: Grab, Hold, Collect, Put, Use,
Toggle, Pat, Take, Activate, Sit, Open, Close, Equip, Create, Edit. The UI names them with
`GetEnumeratorUserFriendlyName` (`ui_UI.buildActions@2012`). Subclasses that offer Grab/Hold/Collect implement them
by calling back into the player (`pickupObjectDirect`, `Hold Object`, `putObjectInventory2`; 24 listings do,
e.g. `candle@1558`, `prop_drive@366/418`).

### 1b. Take, hold, carry, throw

| Event / function | Who calls, when | Base |
|---|---|---|
| `playerTryToGrab(player → collected)` | `MP@102632`, before the physics-handle grab | false. **true = the item handled it, so the player does not grab.** |
| `playerTryToHold(player → collected)` | R tap, before `Hold Object` (`MP@13703/14005`) | false (true skips the default) |
| `playerTryToCollect(player → collected)` | R hold, before `putObjectInventory2` (`MP@13201/13469/115818`) | false (true skips the default) |
| `canBePickedUp(→ ignore)` | `Hold Object@364` | false. true refuses with a hint. |
| `canBeCollected(→ ignore)` | `putObjectInventory2@156` | false. true refuses. |
| `canPickup(→ return)` | only `prop_container` | `propData.canHold ∧ ¬(static ∨ frozen)` |
| `canBePutInContainer(→ return)` | only `prop_garbageBin2` | `canHold ∧ ¬heavy ∧ ¬static ∧ ¬ignoreSav` |
| `beginHoldingObject(player, hit)` | `Hold Object@782` | stub |
| `playerHoldPre(player)` / `playerHoldPost(player)` | `updateHold@1334/3289`, around respawning the held copy | stubs |
| `playerUnequip(player)` | `updateHold@897`, on the old held copy before it is destroyed | stub (`unequpped` has no BP caller found) |
| `switchToHeavyDrag(→ isHeavy)` | `MP@97396` heavy-drag path | false |
| `thrown(player)` | LMB throw of a grabbed prop (`MP@16005`), throw from hand (`MP@16639`), `throwHoldingProp@395` | stub. `propThrown.throw()` has **no Blueprint caller**: the base "thrown prop punches a player" logic (`propThrown_C`) is dormant. |
| `landedOn(player → ignoreFallDamage)` | `MP@104377/108866` when the player lands on it | false |
| `steppedOn(player, hit)` | `stepOn@1957` (sphere trace under the feet) | stub |

### 1c. Held-item input (item in hand)

| Event | When (`mainPlayer`) | Base |
|---|---|---|
| `playerHandUse_LMB(player)` / `playerHandRelease_LMB` | LMB press `MP@18030` / release `MP@18786` | stubs |
| `playerHandUse_RMB(player)` / `playerHandRelease_RMB` | RMB press if `canBeUsedHold` (`MP@38593`) / release `MP@40381` | stubs |
| `playerUsedOn(player, hit, comp, holdObject, holdPropName)` | LMB on a looked-at `int_objects` actor (`MP@17734`). Sent to the **target**, with the hand item (may be None). | stub |
| `playerUsedOn_delay(...)` same args | LMB held `holdDelay` (0.2 s) on the target (`MP@18900`) | stub |
| `playerHitWith(hit, player)` | the **held item** during a melee swing (`attack@302`) | stub |
| `canHit(→ noHit)` | target check before the melee swing (`MP@18544`) | false |
| `playerHandAnyKey / playerHandMouse / playerHandMouseWheel` | no BP caller found | stubs |

### 1d. Damage, fire, world events

| Event | Caller | Base |
|---|---|---|
| `impactDamageCPP(damage, hit, actor, impact)` (cppInterface) | native `bpCodeLib.processPhysImpact` on a qualifying physics hit | `UG@1994`: `physicsImpact.impactDamage(damage, hit, actor, impact/100)` |
| `addDamage(actor, damage, hit, impact, skipSetting)` | melee `attack@2184`, `explosion@3498`, cremator, antibreather, kerfurOmega, basementDrain, cubicle… | `UG@1046`: the same forward to `physicsImpact.impactDamage`. `skipSetting` is ignored. |
| `impactDamage(...)` (int_objects) | — | **stub** (`UG@409`). The live path is the two events above. |
| `damageByPlayer(player, hit, damage)` | `attack@1772`, called before `addDamage` | stub |
| `receivedPhyiscsDamage(damage, hit)` (sic) | `PI@9831`, after health is reduced | stub (subclass hook) |
| `broken()` / `broken_fire()` | `PI@9404` / `PI@9241` when health ≤ 0 | stubs. See §3 for what the component does around them. |
| `fireDamage(damage)` | each burning tick of its own flame (`FL@4367`). Also `prop_atvcarbattery`, `prop_gascan_big`. | `UG@1685`: `physicsImpact.fireDamage(damage)` |
| `ignite(fuel)` | spreading fire (`FL@7134`), explosion (`explosion@4681`), cremator, gascans, prop_container, lifeCrystal, mainPlayer | `UG@1731`: adds `comp_flammable` if missing (`UG@1779..1894`, emitter `eff_burning`), calls `ignited()` (empty hook, first ignite only), then `flameBase.ignite_s(fuel)` |
| `extinguishFire()` | — | `UG@1918`: `flameBase.extinguish()` if present |
| `attemptIgnite()` | a nearby flame's spread trace (`FL@6247`) | stub (overridden by candle, bbq, lighter, torch) |
| `reachedByExplosion(loc, dmg, explosion)` / `exploded(dmg, loc, explosion)` | `explosion@1626` / `@2595` | stubs |
| `reachedByLightning(lightning)` | `lightningStrike@74` (it also calls `setPropProps`) | stub |
| `microwave(mw)` / `microwaveElec()` | `prop_microwave` (elec also `prop_vidcam`) | stubs |
| `slice(clean)` | knives (kitchenKnife, knife, ritualKnife, shArKnife) | stub |
| `eaten(player)` / `bitten(player)` | food classes (`prop_food_poison`; `prop_food_shitfishSteak`, `prop_puffballMature`) | stubs. Eating logic lives in `prop_food`, not here. |
| `enterWater/leaveWater/…Origin(water)` | `waterVolume@72..96` on overlap | stubs |
| `enteredTheWater` / `exitTheWater` (cppInterface) | native | stubs |
| `accumulateTemperature(t, speed, dt)` / `addTemperature(t)` | `prop_fridge` / no BP caller found | stubs |
| `cleanSponge`, `hooked`/`hookTension`/`unhook`, `insertBattery`, `crafted`/`craftDepleted`, `padlock_lock/unlock`, `crowbarOpen`, `digUp`, `virus`, `sendTag`, `upgradeTake`, `driveBrokenNearby`, `driveDetached`, `playerSit/Unsit`, `updateStrAgl`, `physDestroyed`/`physPreDestroyed`, `impactSquishCPP` | the named tool or peer (sponge, hook, batteries, workbench, padlock, pryingCrowbar, dirthole, tutorialHint, dumbbell/punchingBag, `sit@1573`/`unsit@1333`, native) | all stubs |
| `toolboxFix`, `toolboxCanFix`, `toolboxFixTime`, `wallFixer_fix`, `isNotSawable`, `gascanFuel`, `crematorAction`, `crematorTimeMultiplier`, `lightningInfluence`, `overlayBoyancy`, `ignoreHook`, `getUpgradesList` | the matching tool or system asks | false / 0 / empty |
| `getPriceMultiplier(→ mult)` | `lib.sellObject@378` | 1 |
| `asProp` / `asFood` / `asCookedFood` / `asContainer` / `asFarmPlant` | casts used everywhere | self / None… |

### 1e. Save and identity

- `getData(→ struct_save)` (`getData@0..553`): class, transform, `key`, bools[0] = [static, removeWOrespawn,
  frozen, sleep], floats[0] = [remaining lifespan], names[0] = [name, nametag]. **Health and fire are not saved.**
- `loadData(data)` (`loadData@0..1209`): sets scale only (the spawner places it), key, the four flags, lifespan,
  nametag and name, then `init()`, `physicsImpact.init()`, `setNametag()`.
- Other save/key functions: `getKey` (`lib.assignKey`), `setKey` `UG@1182`, `getOnlyKey` None, `processKeys`
  false, `gatherDataFromKey` false/false, `ignoreSave` = `ignoreSav ∨ IsChildActor`, `skipPreDelete` = `ignoreSav`,
  `noRespawn(b)` sets `removeWOrespawn`, `setPath` false.
- `setPropProps(static, frozen, active, sleeping)` `UG@974`: sets three flags (`active` is unused), then `init()`.
- `sendName(name)` `UG@2164`: `name = …; init()`.
- BeginPlay `UG@598`: caches gamemode, `gamemodeValid()` hook, `propThrown.init`, adds itself to
  `gamemode.allProps`, then one tick later `physicsImpact.init()` if needed, `afterplay()` hook and `setNametag()`.
  Destroyed `UG@860` removes itself from `allProps`.

## 2. The player's side

Keys (`DefaultInput.ini`): use = E, drop = R, fire = LMB, rotate = RMB, throwPath / alt = LeftAlt, lockObject = MMB,
inventory = Tab. Defaults (`mainPlayer` CDO): `holdDelayInit` 0.1 s, `holdDelay` 0.2 s, `armLength` 200 cm,
`grabLen` 100, `canKick` true.

**Look.** `LookAtFunction` sphere-traces (radius 2) from the camera to `armLength` (`arm`). The arm length comes
from the held weapon row, else 200 (`LookAtFunction@129`). It then checks a 10 cm sphere at the hit for physics
bodies (`@1160`). The hit actor becomes `lookAtActor` only when its `lookAt` returns true (`@3381`, `@4960`,
`@5134`). An item whose `propData.ignoreInteractions` is set gets the deny sound on E (`useAction@1305/1350`).

**E tap = grab with the physics handle.** E press (`MP@92202`): if something is grabbed, drop it
(`dropGrabObject`). Otherwise start the `holdDelay` timer (`MP@92911`). E release before the timer (`MP@91500`)
runs, in order, `playerGrabbed_pre`, `useAction(false)` and `playerGrabbed`. `useAction` does this:
- The target simulates physics and `lookAt` is true → `pickupObject(hit)` + `kicked(false)` + use sound
  (`useAction@2620..3156`).
- Otherwise → `player_use(player, hit)` (`@3472`).
- A non-`int_player` physics body is grabbed directly (`@1572..1645`).

`pickupObject` (`MP@102953`) refuses the seat you are on and non-simulating parts. It calls `playerTryToGrab`; if
that returns false it grabs (`MP@99610`):
- It plays the physmat `soft` sound.
- A `propData.heavy` prop (unless `hulkMode`) goes to the **heavy drag** at `MP@97784`. That is a physics
  constraint, and walk speed drops to crouch speed (`updateSpeed@599`).
- Anything else is grabbed by `grabHandle` at the centre of mass. Interp speed is `clamp(1000/mass, 5, 100)` and the
  hold distance is `clamp(dist, 0, 150)` (`MP@94761..95514`).

**E hold = action menu.** After 0.2 s with E still down, `selectingAction` is set (`MP@93228`). An empty option
list gives the hint "Cannot use" (`MP@92816`). A single option is used directly. Otherwise the radial list opens
(`buildActionList`). Releasing E or pressing LMB runs `useSelectedAction` → `actionOptionIndex` or `actionName`.
`buildActionList` also passes `simulating ∨ frozen ∨ sleep` to the UI (`@865..962`), but `ui_UI.buildActions` does
not add any default entries.

**R = hand / inventory** (`MP@12835` release, `MP@14187` press). The setting `hotkeyAction_swapR` swaps the tap and
hold rows below.
- Tap R:
  - grabbing → `Hold Object(false, grabbed)` puts the grabbed prop in your hand.
  - holding → `simulateDrop(false, true, true)` puts the hand item down.
  - looking → `Hold Object(false, lookAt)`.
- Hold R (0.1 s + 0.2 s, `MP@115638 → 114484`):
  - grabbing or looking → `putObjectInventory2` stashes it in the inventory.
  - holding → `simulateDrop(false, false, false)` sends the hand item to the inventory (`MP@118776 → 119289`).

**Hold in hand** (`Hold Object`, `mainPlayer` function):
1. `canBePickedUp` true → refuse.
2. Drop the current hand item.
3. Frozen → `awakeUnfreeze`. A frozen prop skips the next checks (`@1080 → 1152`).
4. `ignoreSave` true → refuse.
5. The root must simulate physics, the actor must not be a child actor, and `heavy ∨ ¬canHold` → refuse
   (`@1296..2269`).
6. `getData` → `addEquip` (`saveSlot.hold[0]`) → **the world actor is destroyed** (`@1754`).

`updateHold` then respawns a copy of `data.class` attached to the `weapon` socket with all collision off
(`updateHold@1090..2000`), calling `playerUnequip` (old copy), `playerHoldPre`, `loadData` and `playerHoldPost`. If
`list_weapons` has a row with the prop's name, that row sets reach, damage, force and montage (`@320..466`; 62 rows,
e.g. crowbar 10 dmg / 2500 force). Otherwise any held prop is a default weapon: damage 10, reload 0.5, length 200,
force 1000, crowbar montage (`@2146..2251`).

**Inventory** (`putObjectInventory2`):
1. `canBeCollected` true → refuse. A child actor → refuse.
2. Frozen → wake. A non-prop that is attached, or a body that is not simulating → refuse.
3. `propInventory.addObject` checks:
   - the class must not be filtered, and containers are refused;
   - `canCollect` is required (else "not a prop");
   - `heavy` refuses;
   - **volume**: `currVol + volume ≤ maxVol` (`addObject@3195..3378`). The volume comes from `lib.Get Volume` (the
     per-mesh `prop_volumes` cache). `propProcessor` fills it with native `meshConvexVolume2(mesh) ×
     volumeMultiply` (`propProcessor@8721..8758`).
4. Success → inventory sound, `getData` is stored, the actor is destroyed.

Taking an item out is `propInventory.takeObj`: deferred spawn of the stored class, then `loadData`
(`takeObj@381..846`). `canHold` is **not** checked by collect, only by hold.

**Throw** (LMB):
- While grabbing (`MP@15701..16117`): `traceThrow` speed = camera forward × 1000 / (max(mass, 10)/15) + player
  velocity, fitted by `SuggestProjectileVelocity`. `throwShit` sets that velocity and a random spin of
  100–300 / (max(m, 10)/15) °/s. Then `thrown(player)` and release.
- From the hand while R or Alt is held (`MP@16129..16886`): the item is dropped at the camera, then `thrown` and
  `throwShit` run as above.

**LMB otherwise:** `playerUsedOn` on the looked-at object (`MP@17734`) and `playerHandUse_LMB` on the hand item
(`MP@18030`). Unless the target's `canHit` returns `noHit = true` (`MP@18590`), and if the weapon can attack
(montage valid, reload ≤ 0, `weaponData.attack`), the swing runs `attack` (`MP@169..387`):
- Line trace to the arm length; `playerHitWith` goes to the held item.
- `dmg = weaponData.damage × matEffDmg[physmat]`.
- `damageByPlayer` and `addDamage(player, dmg, hit, camFwd × force)` go to the target.
- An impulse of `camFwd × min(mass, 1) × force × lerp(1, 2, str)` goes to the hit body (`attack@5..3799`).

**RMB:** grabbing → rotate the grabbed prop. Holding → `canBeUsedHold` → `playerHandUse_RMB`. Release →
`playerHandRelease_RMB`. Holding R + RMB runs precision placement (`MP@37660`, `@38246`).

**Walking into props:** while `canKick`, the tick calls `kick()` (`MP@75925`). It sphere-traces along the movement
and pushes the physics body with an impulse that scales with `(speed/800)^5` (`kick@1170..3355`), then calls
`kicked(true)`. If that body is the one you are grabbing, the grab drops (`MP@75793`).

## 3. Damage and breaking

**Which props can break.** `init@428..772`:
- If the prop's `name` is a `list_breakableProps` row (182 rows), `physicsImpact.damage = true` and
  `damageData = row`.
- Otherwise `damageData = {health 0, damage 0.002, impactResistance 100, damageResistance 1}`.
- `physicsImpact.init` sets `health = damageData.health` (`PI@5575`). Health 0 means the prop never takes damage
  (every path tests `health > 0`).
- `init` runs again on load, `setPropProps`, `sendName`, waking and `intComs_settingsApplied` (`UG@15`), so **health
  resets** on any of these. It is never saved.

**Impact damage** (native, see [physics-impact.md](../physics-impact.md)):
1. `hitCpp` is bound to `OnComponentHit` only when the save's physics-sound setting `M_physSnd` is on
   (`PI@5349 → 5961` unbinds it). Turning that setting off turns off collision damage too.
2. `hitCpp` needs `|NormalImpulse| > 10` and `canHit_0`, the 0.1 s re-arm timer (`PI@10891..11846`, `@6030`).
3. `processPhysImpact` computes X from the speed and spin difference and the impulse divided by mass. It plays the
   impact sound at the hit gate. If X / impactResistance ≥ 1 it calls `impactDamageCPP(X / impactResistance)` on
   the owner, and `X × damage` (outbound multiplier) on the other actor when ≥ 1.
4. `impactDamage` on the component (`PI@10719`): if `unbreakable`, stop. Otherwise, if health > 0 and
   `d = damage / damageResistance > 1`: health −= d (`PI@10416..10652`), then `receivedPhyiscsDamage(d)`
   (`PI@9831`).
5. Still alive → the `damaged` sound plus the `particles_damage` emitter at the hit (`PI@9939..10341`).

**Tool, weapon and explosion damage** take the same `impactDamage` route through `addDamage`, so only
`damageResistance` applies (not `impactResistance`), with the same "> 1" floor. Explosion damage =
`damage × clamp(1 − dist/(radius × scale), 0, 1)^3` (`explosion@1209..1580`). The explosion also calls
`reachedByExplosion`, `exploded`, `addDamage` and, with chance `falloff × fireStrength`, `ignite(falloff × fireFuel)`.

**No decay or regeneration** of health exists in the base class or component.

**Break** (health ≤ 0; `PI@8387..9288`), in order:
1. The `destroyed` sound at the bounds centre.
2. The `particles_destroy` emitter, sized by the bounds and velocity.
3. The hitting actor keeps its velocity (`@8771..9088`), so heavy hitters pass through.
4. `stats.object_broken += 1` (`@9446..9638`).
5. `broken_fire()` if the last damage was fire, else `broken()` (`@9148..9404`).
6. Gibs: for each `propGibs` entry, spawn `prop` via `gamemode.spawnPropThroughGamemode` at the owner transform ×
   `relativeTransform`, plus a random offset inside `gibsScatter_box` and within `gibsScatter_radius`. Each gib gets
   `randomAngularVelocity`/`randomLinearVelocity` ranges added to the parent's velocity (`@2559..4426`).
7. `K2_DestroyActor` (`@9288`).

Sounds and particles come from `physSoundData`, which `setPhysSoundData` picks per physical material (`lib.physSound`).
**Base contents: none.** Containers, food and other classes add their own drops in `broken`.

**Scraping** (sliding contact) plays the physmat `scrape` sound, plus dust when that setting is on
(`PI@11851..12820`, native `bpCodeLib.scrapingMath`). It is sound only, with no damage.

**Sleeping props:** `createSleepingHit` (`UG@1517`) binds `OnActorHit`. The first hit wakes the prop
(`sleep = false`, `init()` turns physics back on) and re-applies the hit impulse (`UG@1210..1449`).

**Fire** (`comp_flammable`, defaults `fuelSpeed` 1, `igniteChance` 0.25, `igniteScale` 1, `fireSize` 1, tick
interval 0.9–1.1 s):
- `ignite_s(fuel)` (`FL@1001`): refused under water. `fuel = min(max(fuel, new), 60)`. If not burning yet it starts
  the burning sound and emitter (sized to the mesh bounds) and a spread timer every 0.9–1.1 s (`FL@1072..3662`).
- Tick: `fuel −= dt × fuelSpeed`; at ≤ 0 → `extinguish` (`FL@8070..8234`). The longest burn is about 60 s.
- Each spread tick (`FL@4250`):
  - the owner takes `fireDamage(rand 4..5)`;
  - if fuel > 1, a box trace (bounds extent × igniteScale + 10, from the flame up 25 cm) finds actors;
  - each actor found gets `attemptIgnite()`;
  - with probability 0.25 and a flammable physmat (`lib.isFlammable`), the actor gets `ignite(fuel × 0.9..1)`
    (`FL@4413..7814`).
- `isFlammable` physmats: wood, paper, metal_barrel, body, flesh, bag, coal, cardboard, rubber, wood_log,
  wood_crate, drywall, soft, food, grass, sand.
- Fire damage on the component (`PI@8220`): `health −= damage` with **no resistance and no `unbreakable` check**.
  At ≤ 0 → break, with `broken_fire`. A non-breakable prop (health 0) burns until its fuel runs out with no damage.
- `extinguish` (`FL@3682..4230`) stops the timer and tick, removes the component, takes the prop off
  `gamemode.allBurningObjects` and broadcasts `extinguished`.

## 4. Per-item data

`list_props` (2471 rows, struct `struct_prop`, row name = the prop's `name`):

| Column | Read by |
|---|---|
| mesh | `init@1621` SetStaticMesh; held weapon mesh `updateHold@582/2357`; precision-placement ghost `@3405`; volume cache |
| displayName / description | hover name (`propProcessor.genDispNames` → `getName`), `lib.propDescription`; `init@1206` blanks them in editor worlds only |
| spawnAsObject | `lib.Prop To Object@83/211`: spawn this class instead of `prop_C` |
| parseNameToObject | `mainGamemode.spawnPropThroughGamemode@392`: after spawning `spawnAsObject`, set `name` = row and `init()` |
| category (`enum_spawnmenuTabs`) | spawn-menu tab; no reader found in the scanned BPs |
| price | `lib.sellObject@868..1002`. Sell value = `list_store` price/2 if listed, else this price (≤ 1 and shop-only → unsellable), then × `getPriceMultiplier` if > 0 (`@378..686`) |
| massMultiply | `init@1685` SetMassScale |
| achievement_unlock / hidden | spawn-menu gating (`lib.achievementObjects`, `lib.hiddenSpawnMenu`) |
| craftTag | `prop_workbench` recipes |
| volumeMultiply | `propProcessor@8758` → inventory volume |
| heavy | `init@923..1116`: collision WorldDynamic instead of PhysicsBody, CCD off. Heavy drag `MP@101065`; refused by hold `Hold Object@2186`, inventory `addObject@752` and `canBePutInContainer`; bigger shadow setting `shadows@60` |
| canHold | hand (`Hold Object@2126`), `canPickup`, `canBePutInContainer` |
| canCollect | inventory (`addObject@707`) |
| ignoreInteractions | E denied (`useAction@1305`), hover (`LookAtFunction@5304`) |
| spoiler | no reader found |

`init` only replaces `propData` with the row when `ingoreFix` (sic) is false (`init@1809..1892`). With `ingoreFix`
true it copies only `mesh` and keeps the subclass defaults (`init@307..390`). Default literal: `struct_prop{None,
"", "", None, false, 0, 1, 1, None, "", 1, false, true, true, false, false, false}`.

`list_breakableProps` (`struct_breakableProp`): health, `damage` (outbound impact multiplier), impactResistance,
damageResistance, `propGibs[]` (`struct_propGib`: prop name, relativeTransform, randomLinearVelocity range,
randomAngularVelocity range), gibsScatter_radius, gibsScatter_box. Read only in §3.

Per-instance flags on the actor:
- `static`: no physics, heavy collision.
- `frozen` / `sleep`: no physics until woken. Both still count as lookable.
- `removeWOrespawn`, `ignoreSav`, `returnLookAt`, `customShadows` / `doCastShadow`, `key`, `nametag`.

## 5. What the mount most likely needs (in the order a player notices)

1. **E / R / LMB semantics:**
   - E tap grabs a physics prop (physics handle; interp `clamp(1000/m, 5, 100)`); E again drops it.
   - R tap moves the prop into or out of the hand; R hold stashes it.
   - LMB throws (`1000/(max(m,10)/15)`).
   - The `playerTryTo*`, `canBePickedUp`, `canBeCollected` and `ignoreInteractions` vetoes all apply.
   - Holding destroys the world actor and respawns a collision-less copy with `loadData`.
2. **`lookAt` gating:** static, unfrozen props are not grabbable. They get `player_use` instead.
3. **Sleeping and frozen props** wake on `playerGrabbed_pre`, on hold or collect, and on any physics hit.
4. **Action menu:** E held 0.2 s builds the menu from `getActionOptions` (an empty list shows "Cannot use"). Most
   items' real behaviour is in `actionOptionIndex` / `player_use` / `playerUsedOn` / `playerHandUse_*`, so those
   events are what the Blueprint translation layer must dispatch first.
5. **Collect rules:** VotV allows `canCollect ∧ ¬heavy ∧` volume fits, **not** `canHold`. `votv/Code/Player/
   VotvInventory.CanCollect` also refuses `!CanHold` (line 425), and `IsHeavy` adds a ≥ 40 kg rule VotV doesn't
   have (line 457). Worth reconciling.
6. **Melee:** a default 10 dmg / 1000 force for any held prop, `list_weapons` overrides, and the per-physmat damage
   multiplier.
7. **Breaking:** the existing `VotvBreakable` matches the `damage / damageResistance > 1` rule. Check that break
   spawns `propGibs` with the scatter and velocities, fires `broken` / `broken_fire`, and that health resets on load
   rather than being saved.
8. **Prop fire:** no prop flammable component was found in `votv/Code`; `VotvExplosive` ignites only the player.
   VotV fire spreads at 25 % per tick to flammable physmats, does 4–5 unresisted damage per tick, and lasts at most
   60 s.
9. **Kick on walk-in** and `steppedOn` / `landedOn` hooks.
10. **Sell value:** the `list_store`/`list_props` price × `getPriceMultiplier`.

**For the translation layer**, the base needs these natives:
- `bpCodeLib.processPhysImpact`, `scrapingMath`, `meshConvexVolume2`;
- `VictoryBPFunctionLibrary.VictoryFloatMinusEquals`, `WorldType__InEditorWorld`;
- `TKMathFunctionLibrary.SetVectorLength`;
- plus `lib`'s `assignKey`, `physSound`, `isFlammable`, `safeAsProp`, `getMainGamemode`.

Everything else in the base is plain Kismet. Because nearly all `prop_C` events are empty stubs, a subclass can be
translated on its own once these shared functions and the three components exist.

Not determined: `processPhysImpact` internals beyond [physics-impact.md](../physics-impact.md); the player
container's `maxVol` (the `propInventory` default is 1000); callers of the stubs marked "no BP caller found"; the
heavy-drag joint tuning (`MP@97784` onward was not read in full).
