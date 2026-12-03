# VotV brains and power: Ariral, Kerfur, Kerfur-Omega, plugs and electricity

Recovered offline from the installed UE 4.27 cook (`VotV-WindowsNoEditor.pak`, v11). Class defaults came from `tools/kismet-dump` (CUE4Parse + UAssetAPI). `mainGamemode`, `mainPlayer`, `lib`, `saveSlot` and `untitled_1` were dumped with full bytecode and properties by renaming them inside a throwaway mini-pak, which bypasses the dumper's function filter.

Conventions are the same as in `docs/cave-generator.md` and `docs/atv.md`: cm, seconds, degrees, UE axes. Paths are under `/Game/` unless noted. **inferred** means reasoned, or read from bytecode that was not traced end to end. Positions are `untitled_1` world coordinates.

---

# 1. Plugs, cables and electricity

There are only two plug classes: **`objects/cordSocket`** (`cordSocket_C`, the port) and **`objects/cord`** (`cord_C`, the plug plus cable). No power strip or extension cord asset exists. `cablePin` and `prop_plug` do not exist. The `prop_wire*` family and `int_wire` are the separate player logic-wire toy and do not touch base power.

## 1.1 `cordSocket_C` (one slot)

| component | detail |
|---|---|
| `root` | `meshes/elecCord/elecCord_socketBase` |
| `Sphere` | r=5, object type GameTraceChannel2. This is what the plug searches for |
| `dir` (Arrow) | local (3.8, 0, -6.2). The plug head snaps to its transform |
| `head` | `elecCord_socketHead`, hidden |
| `Audio` | `audio/effects/sparkSh_Cue`, `att_default`, not auto-activated |

State: `powered` (class default **true**), `baseSocket`, `cord` (the single occupant), `parent` (set only when the socket is a child actor of another prop).

* At gamemode BeginPlay, a `baseSocket` adds itself to `gamemode.baseSockets`.
* `setActiveTrigger(_, active)` sets `powered=active`. If true it plays `Audio`. It then calls `setActiveCord`, which sends `cord.parent.cordPlugged(cord, socket)` (and plays the spark) or `cordUnplugged`.
* Capacity is 1. If an occupied socket is targeted, the incoming cord calls `disconnect()` on itself and aborts. A wall "double outlet" is two actors 10 cm apart.

### `untitled_1`: 59 `cordSocket_C`

* **53 base sockets** (`baseSocket=true`, controlled by the breaker panel). Each entry is x,y,z. `×2` means a pair 10 cm apart in the axis shown.
  * Ground floor, z≈6260..6295: (-40,172,6285); (-320,172,6260/6270)×2; (-880,172,6260/6270)×2; (-2400,985,6270/6280)×2; (-2400,1165..1175,6270)×2; (-1165,433,6270/6280)×2; (-710..-700,1150,6280)×2; (85,1150,6285); (75,1100,6265); (-300,1100,6270); (-1000,3011,6275/6285)×2; (-1495,1600,6265); (-2119,1601,6265/6275)×2; (-1465,1945,6280/6290)×2; (383,1705,6285); (383,1725,6285); (383,1920,6365); (-135,2453,6285/6295)×2; (-2195,1718,6281/6291)×2; (-2195,1768,6281/6291)×2; (-2196,2032,6286)
  * Raised, z≈6335..6366: (-2192,2327,6356/6366)×2; (-1927,2377,6356/6366)×2; (250,2550..2570,6335)×3
  * Upper floor: (-410,295,6595/6605)×2; (-360,365,6595); (-990,1045,6595); (-1500,810..820,6700)×2; (-1495..-1485,2402,6780)×2; (-1510,1252,6775/6785)×2
  * Basement: (-1670,1902,5800/5810)×2; (-1135,2695,5780)
* **4 non-base** sockets (always `powered`): (2380,4020,5775), (2380,4020,5785), (1695,3100,5775), (2430,3070,5775).
* **2** are child sockets `socket0` and `socket1` of the portable generator `prop_generatorP_2` (parked out of the map at (-62304,-2641,17293)).

## 1.2 `cord_C` (plug + cable)

It is always a **ChildActorComponent named `cord`** on an appliance; `parent` is that appliance.

| component | detail |
|---|---|
| `head` | `elecCord_socketHead`, mass override 10 kg |
| `Sphere` | r=4, at +Z 5. Use trace target ("Retract" on the sphere, "Pickup" on the head) |
| `Cable` | `CableComponent` to `head`, `CableLength 0`, **1 segment**, width 1.5, `materials/unsorted/inst_cableWire`. It is a straight line with no sag |
| `PhysicsConstraint` | linear XYZ limited to `cordMaxLength`, soft, stiffness 100, damping 10 |
| `Audio` | `sparkSh_Cue` |

`cordMaxLength` is **300** by default; desk lamp, floor lamp and mini oven use **500**; UV light **1000**.

* **Grab** (action `Use`): `disconnect()`, bind the player's E, set `drag`, tick every frame. The head follows the look hit (or trace end) minus (0,0,5), with player yaw+180.
* **Release** (E): `tryToConnect`. It sphere-overlaps radius **5** around the cord sphere, takes the nearest `cordSocket_C` and calls `connect`. Otherwise it disconnects. Loading a save uses radius 50.
* **connect**: set `socket.cord`. If the socket's owner simulates physics, constrain appliance mesh to owner mesh. Otherwise constrain appliance mesh to `socket.root` and attach the head to `socket.dir`. Set `prop_corded.socket`. **Only if `socket.powered`**: play the spark and call `parent.cordPlugged`.
* **disconnect**: always call `parent.cordUnplugged`; spark if the socket was powered; head returns to the appliance at relative (0,0,0), rotation pitch -20.
* **Pull-out**: the tick stays on while connected. When `|head - root| >= cordMaxLength*1.2 + 100` (460 cm at length 300) it calls `disconnect()`. This applies to dragged and plugged cords. At or beyond `cordMaxLength` the constraint also enables weak drives (linear 1.0, angular 0.5).
* There are no plug particles. The only plug/unplug feedback is `sparkSh_Cue`.

**Rule for a moving appliance (re-read from `objects/cord` and `objects/p_kerfus` bytecode, 2026-12-02).** These three points settle how a plugged-in robot behaves:

1. A plug that is neither carried nor in a socket is reeled in. `disconnect()` attaches the head to the cord's own root on the appliance at relative (0,0,0), pitch -20. Letting go of a carried plug anywhere but on a socket also ends in `disconnect()`.
2. While plugged in, the appliance is constrained to the socket by the soft linear limit at `cordMaxLength` (300 cm). It can move freely inside that distance and is pulled back beyond it. The pull is weak: stiffness 100 and damping 10.
3. The cord's tick keeps running at 24 Hz. Once the head and the cord root are `cordMaxLength × 1.2 + 100` apart (460 cm), it calls `disconnect()`: the plug leaves the socket and reels back to the appliance.

`p_kerfus.cordPlugged` only sets `charging`, and `cordUnplugged` clears it. Nothing in the wheeled Kerfur's tick reads `charging` except the energy gain and the look text. A switched-on Kerfur therefore keeps following the player while it charges. Its wheel torque is applied as an acceleration (`AddTorqueInDegrees(..., bAccelChange = true)`), which the soft limit cannot hold, so it pulls its own plug out when the player walks more than about 4.6 m from the socket. Switched off, it stays where it is and keeps charging.

**Only the wheeled Kerfur has a cord.** `p_kerfus_C` extends `prop_corded` (cord at local (0,-21,11), length 300). `kerfurOmega_C` is a `Character` with no cord component, no battery and an empty `insertBattery` stub.

`prop_corded` saves the socket's key (or the key of the socket's owner) plus the head location and rotation. On load it calls `connect(socket, true)`.

**`untitled_1` has 32 placed cords.** No instance carries a saved socket link, so on the raw map nothing is physically plugged in. Real links come from the save (**inferred**). Visible cords: fridge (-1451,530,6569), microwave `prop_microwave_5` (-2145,2300,6345), two vending machines, and some out-of-map props. The others are **hidden, collisionless cords** on wall fixtures: 10 base room signs, 8 torch holders, exit / no-smoking / unauthorized signs, security camera, clock and trophies.

## 1.3 Breaker panel `objects/powerControl` (the only one: `powerControl_5`, (-1300,2694,5752), yaw 180)

There are five breakers, all **ON by default**. Using a lever component toggles it. Levers rotate roll ±45° over 0.25 s. Sounds are `audio/effects/turnon` and `turnoff`. The mesh is `meshes/powerblock2/powerblock2` + `powerblock2lever`; bulbs are `inst_powerblockBulb_0/1`.

| breaker | lever | `powerblock` bulb slot | load | effect |
|---|---|---|---|---|
| `press_coord` | lever_0 | 5 | 300 | coordinate desk |
| `press_downl` | lever_1 | 4 | 400 | download desk |
| `press_play` | lever_2 | 6 | 200 | playback desk |
| `press_calc` | lever_3 | 3 | 500 | all `serverBox_C` `setActive` + `serversSound` |
| `press_light` | lever_4 | 7 | 100 | light roots, base sockets, wall fixtures |

`gamemode.setPower` stores the five flags. `usedPower` = sum of enabled loads; `totalPower` = 1500; `powerRatio = used/total`; `powerUsage = lerp(1.0, 0.333, powerRatio)`. It then broadcasts `powerChanged(calc, downl, coord, play, light)`. Listeners include `serverBox`, `ceilingLamp`, `laptop`, `passwordLock`, `kitchen`, the console UI and the remote-breaker UI.

When `press_light` changes:

1. Each of the 14 `trigger_lightRoot_*` listed on the panel gets `runTrigger(self, 2)` and `setActive(light)`. The roots are balcony, basement, bathroom, bedroom, breakroom, contr, garage, lobby1, lobby2, outside, signalroom, staircase, topcorr and toplift. Each drives its lamps and ambient lights; turning on flickers them 1–4 times at 0.02–0.1 s steps (**inferred** pairing of the on direction).
2. Each of `gamemode.baseSockets` gets `setActiveTrigger(panel, light)`. This is how every wall-plugged appliance loses and regains power.
3. `wallMounts[]` and `miscObjects[]` get `cordPlugged(null,null)` or `cordUnplugged(null,null)` directly, bypassing sockets. `prop_wallAttachable` joins `wallMounts`. `prop_spotlightHead`, `prop_tv_plasma` and (conditionally) `prop_fridge` join `miscObjects`. Each also calls `powerControl.setPowered(self)` on registration.

The panel also holds `doorsOpen` = `alphaBunkerDoor` and `alphaBunkerDoor_in`. On `powerChanged` with light=false they open, unless the door has `ignoreBlackout`.

The panel does nothing when `disabled` or when `lib.isGeneratorsFine` is false (any of `gamemode.generators` has `isBroken`). Then panel text and lights are hidden and material `isOn` is 0. `virus_pb` sets `disabled`, turns servers off, and re-enables after **60 s** with `stationTurnon`. The laptop's `ui_breakerComp` flips the same booleans unless `waterlogged`.

## 1.4 Transformers (`generator_C`, 3 in the map, each with a `generatorBuilding_C`)

`generator_C` sites: (39612,20012,16879), (-54618,23397,10844), (-39668,-47998,14409). Each has a `transformerMGPanel_C` and `prop_swinger_transformerDoor_C`. Mesh `meshes/generator/2/transformer2`, loop `transformerLoop` ×3 volume, pitch 2.

* `cycle` starts at 100. `damage()` decrements it and re-randomizes the sine targets; at 0 it calls `break()`.
* `break()`: set `isBroken`, play 2D `stationTurnoff`, randomize the minigame targets. `upd()` then calls **`powerControl.solar()`** and `sendPower()`. `solar()` turns **all five breakers off** and sends false to light roots and base sockets.
* `fullFix()`: solve all panel values, `cycle=100`, `isBroken=false`. Breakers stay off until the player flips them.
* `generatorFuckuper` (1 placed) runs every 30 s when rule `enableTransformerDecay` is on. It targets one random transformer index (re-rolled with 5%). With all transformers fine and `cycle>0`, it requires three rolls: `p=powerRatio`, then `p=lerp(0.35, 0.05, upgradeLevel/6)`, then `p=clamp(day/7)`. If all pass, it calls `damage()`. Roll order is as listed.
* `trigger_fuckUpTransformer` and `trigger_eventer` call `break()` for scripted events.
* The 10 `prop_fuse` actors are **not** part of the base panel. Only `radiotower` and `coordRadarDish` use that class.

## 1.5 Appliances

`prop_corded` subclasses: baseroomsign, batteryCharger, camera_bad, carBatteryCharger, coffeeMaker, cookingPad, deskLamp, floorlamp, fridge, lightIntWall1/2 (via wallAttachable), microwave, miner, miniOven, miniTv, motionLight, neonSign, picture_h, rdrone, smokeDetector, torchHolder, tv2 (+erie, floor, floor1, kerfur, plasma), uvLight, vending (+soda), wallAttachable, whiteboard, and **`p_kerfus`**.

Pattern: `cordPlugged` sets `powered` (coffee maker `hasPower`, car charger `plugged`, spotlight `power`) and `cordUnplugged` clears it; then the visuals update. **`prop_radio*` and `prop_lamp` are not corded** (parent `prop_C` or the radio chain). `securityTv_C` (3 placed) has no cord.

### Microwave (`prop_microwave`, mesh `meshes/microwave/2/*`)

* Cord at local (40,-27,15), yaw -90. Door is a `prop_microwaveDoor` child with `microwave_open`/`microwave_close`.
* Action **Use** cycles the timer **5 → 10 → 15 → 30 → 60 s** (default 5). Action **Activate** starts it, only when `powered` and the door is closed. Light on, `microwave_loop` (0.5 volume), contents get `microwave(self)` after 0.5 s.
* While active, each frame: decrement time, rotate the plate pivot 60°/s, and call `microwaveElec()` on contents of the interior box (extent 31.5/22/23).
* Contents with physical material metal, device, battery or doohickey: 10% roll per check gives `sparkLong_Cue`, `eff_metalWaveEff` and spin velocity 1000°/s.
* At 0: `microwave_ding`, light and loop off. Opening the door or damage ≥10 forces it open.
* Unplug: `powered=false`, loop stops, light hidden. `active` stays set and the countdown **pauses**; replugging restarts the loop and the countdown continues. Look text shows "No power".

### Battery charger (`prop_batteryCharger`)

* 4 slots `b1..b4`, -1 = empty. Use inserts a held `prop_batts_acc` (stores `energy`) or takes one out. `plugged` counts inserted batteries.
* Powered tick: **every** slot with 0 ≤ b < 100 gains `dt / 3 / plugged` %, so one battery takes 300 s.
* Slot material is `inst_batteryCharger`, `...Glow1` or `...Glow2` by powered/full state. Cord at (-7,9,2.5).

### Car battery charger (`prop_carBatteryCharger`)

* Action `Take` drags the red or blue clamp (E to release).
* Tick interval 5 s. With red-to-red and blue-to-blue on a `prop_atvcarbattery`: `battery += dt/60` (≈1%/min). Done turns the bulb green (`eff_glow_blue/green/red`).
* The wrong-polarity path spawns an `explosion_C` (force 1000, damage 20). `spark_Cue` plays on clamps, `sparkLong_Cue` on the explosion, `drive_in`/`drive_out` on plug audio.

### TV, lamps, fridge, generator

* TV `upd`: material params `active = powered` and `static = !picture`; pauses the media player when unpowered. Use opens the TV UI.
* Fridge: powered turns on the loop audio (separate open/closed loops per door) and the light when the bottom door is open. Its tick calls `accumulateTemperature(268 K, 0.02, dt)` on fridge contents; freezer contents have a separate loop.
* `prop_generatorP`: action Activate toggles it if `fuel>0`. Fuel drains `dt/40`. `activateOutlets()` sends `setActiveTrigger(isActive)` to its two sockets. A `prop_gascan` overlap refuels it.

---

# 2. Kerfur (wheeled) and Kerfur-Omega

Neither is placed in `untitled_1`. Related placements: `kerfusPossessor_C` (380,-205,11485), `prop_blueprint_kerfurOmega` (1705,3995,5750), `prop_unotebook_kerfuro` (1882,3409,5850), 6 `prop_container_oldbox_kerfurJoints` (around (-53000,-47500,10000)), 2 each of `prop_kerfuroAcc_badge/bow/glasses/jacket`.

## 2.1 Acquisition

Store (`main/datatables/list_store`, category machines, size 25): `kerfus` (`p_kerfus`) **500**, `kerfus_0` (`p_kerfus_p`) **500**, `kerfus_1` (`p_kerfus_r`) **500**, `kerfus_2` (`p_kerfus_y`) **400**, which needs achievement `murderfur`. Parts `kerfsp_0/1/2` cost **300 / 25 / 20** (achievement `kerfuro`). Maid outfit `kerfoout_maid` 250.

Wheeled disassembly recipes: `kerfurToParts_N` ↔ 3× `kerfurParts_0` + `kerfusWheel` + `kerfCol_N`. `kerfus_g` = all three colors.

**Omega** (`list_craftRecipes`; the five part recipes need blueprint `kerfurOmanual`):

| result | ingredients |
|---|---|
| head `kerfognc_5` | 2 scrap_plastic, scrap_metal, 2 scrap_elec, kerfsp_0, scrap_glass, kerfurParts_0 |
| torso `kerfognc_2` | 3 plastic, metal, 2 elec, cam_b_1, kerfurParts_0 |
| pelvis `kerfognc_1` | plastic, metal, elec, rad, kerfurParts_0 |
| arms 2× `kerfognc_0` | 4 plastic, 2 metal, elec, 2 kerfsp_2, 4 kerfsp_1, kerfurParts_0 |
| legs 2× `kerfognc_6` | 4 plastic, 2 metal, 2 elec, 2 kerfsp_2, 4 kerfsp_1, kerfurParts_0 |
| `kerfurO_nc` | kerfognc_5, _2, _1, 2×_0, 2×_6 |
| `kerfurO` / `_p` / `_r` | kerfurO_nc + kerfCol_0 / 1 / 2 |
| `kerfurO_g` | kerfurO + _p + _r |

Gib sets `kerfogb_*`, `kerfogr_*` and `kerfogp_*` rebuild blue, red and pink. Hidden skin recipes include keith, mannequin, skeleton, varg, mynet, asmodena, erie, alien, monique and others.

The crafted result is the **prop** `prop_kerfurOmega` (row `kerfurO`). Action **Activate** runs `spawnKerfuro()`: it spawns `spawnKerfur` (an Omega class) 50 cm above the prop and destroys the prop. If spawning fails it shows "Spawn error! Try again". `Turn_off` does the reverse (`dropKerfurProp`; also drops a held floppy). Skins are subclasses `objects/kerfurOmega_*` with matching `prop_kerfurOmega_*`. There is no `kerfurOmega_v1` class; `kerfurOmegaV1` is the mesh.

## 2.2 Wheeled Kerfur `p_kerfus_C` (extends `prop_corded`)

**Body:** a physics body (hidden StaticMesh) plus a separate `prop_kerfurWheel` on a constraint. `SkeletalMesh` is `meshes/kerfus/kerfus` (anim `kerfus_Anim`). Pathing uses a hidden `grayboarPawn_kerfurOnly` proxy driven by `AIMoveTo` (acceptance 100), and has a NavigationInvoker (10000/15000).

**Drive:** torque on the wheel, `wheelSpeed` **75000** times steering, distance, upright and wall factors; -10% counter-torque on the body; `makeTurn()` is a PD-style yaw/upright torque toward the next path point. Path updates every 0.1 s. The base steer factor selects -1 when the player is more than 100 cm away and 5 otherwise; a forward wall trace (r15, 50 cm) swaps in a distance-based value in -1..1 (**inferred** from the select chain).

**Jump/unstuck** (checked every 1 s): if speed <50, player distance >150, active, not jumping/backing and not RC, back up 0.4–0.75 s, wait 0.4–0.75 s, then apply wheel impulse `doorStuck forward*500 + (0,0,2000)` with `kerfurJump`. A 0.5 s timeline moves the constraint by (0,0,-10). Doors within 100 cm get `doorOpen(false)`.

**Menu** (`enum_interactionActions`): active shows **Activate** (toggle power; needs energy >0), **Use** (fix servers), **Pat**. Inactive shows only Activate. There is no follow, patrol or report mode.

**Follow:** with no `moveTo` it targets the player. Possession targets a location instead.

**Fix servers:** candidates are broken servers behind `panel_SATconsole` dishes, otherwise any broken `serverBox`. Entries in `gamemode.kerfusPendingServers` are excluded; take the nearest and drive to `server.kerfFix`. Within 75 cm, `task()` plays `kerfus_Anim` for 5 s, calls `fix()` and looks for the next. None gives the hint "Kerfur cannot find broken server".

**Battery:** `energy` 0..100, starts 100. Drains `dt/30` while active (**3000 s** full to empty). At 0 it deactivates. Charges `dt/5` (**500 s**) while `charging`; set by `cordPlugged`, cleared by `cordUnplugged`. It has no auto-return or docking: the player plugs its own rear cord (local (-0,-21,11), length 300) into a socket. Look text shows "Energy: N" plus "Charging...".

**On/off physics:** active has angular damping 30 and center of mass (0,0,-50); inactive has 0 and (0,0,0).

**Pet:** each pat while active raises the meow pitch toward 2.0; more than **50** pets (the counter resets after a 0.25 s gap) gives `car_damage`, an explosion (damage 20) and deactivation.

**Possession** (`kerfusPossessor`): after day 7, a 2.5% roll on a 1800–2000 s timer sends a random wheeled Kerfur to a nav point 20000 cm away (`possess`). Energy is forced to 66.61 until it gets within 400 cm, then it turns off. May spawn `grime_blood2`.

**Face/sound/camera:** `kerfusFace` captures `meshes/kerfus/face/kefrus_face` (anims blink, meow, pleasing; montage section `meow`) into a 256×256 render target and puts it in material slot 1. Off shows `Inst_kerfusFace`; face tints are blue, red, green, pink, plus `stare` on April 1. Capture runs only while active. Types 0..4 select `inst_kerfus`, `1`, `2`, `_col`, `3`; meow pitch 1.0/1.1/1.2 for types 0..2. Sounds: `kerfur2meow_Cue` (0.5), `corrds_loop` roll (0.1, pitch lerp 0.5..1.5 by wheel speed), `kerfurJump`. It carries a hidden `prop_camera_good` child at (0,-27,60), active with the robot; the laptop references the class (CCTV/remote-control UI, **inferred**). Remote control uses `RC_vector`.

## 2.3 Kerfur-Omega `kerfurOmega_C` (Character)

**There is no battery, drain or charging.** `insertBattery` is an empty interface stub.

**Movement:** CharacterMovement + navmesh (`CreateMoveToProxyObject`). Capsule r20 half-height 80, step 66, walkable 75°. `speed_walk` **200**, `speed_run` **800**. Speed is `lerp(walk, run, clamp(distToTarget-250, 0..750)/750)`; patrol uses walk; murder mode run; spooky **60**; remote control 400. Actor scale multiplies it. Every 0.5 s doors within 50 cm get `doorOpen(false)`.

**States** (`enum_kerfurCommand`): 0 follow, 1 idle, 2 patrol, 3 fix, 4 report, 5 transformer, 6 sitOnAtv. Menu strings: `Turn_off, Follow, Idle, Patrol, Fix_servers, Get_reports, Fix_transformers, Take_object, Pat, Equipment`. In states 3, 4 and 5 only `Turn_off` and `Equipment` are offered.

| state | behaviour |
|---|---|
| follow | move to player, acceptance 100; repeat after 0.2 s. Clears `serverIgnores` |
| idle | no movement |
| patrol | random nav point within **2000** of the player, acceptance 50, then wait 2–5 s |
| fix | same server selection as wheeled, also skipping `serverIgnores`; go to `kerfFix` (acc 25). Within 500: if a static trace to `server.cen` is blocked, ignore it; else montage `fixSer…` whose notifies `servOff` → `visual(false)`, `servOn` → `visual(true)`, `fix()`. Then 1 s and next. None → follow |
| report | needs a floppy: the player must hold `prop_floppyDisc`/`_Wh` ("You need to hold a proper floppy disc"); it takes it. For each dish in `saveSlot.taskNew.requiredDishes` not yet done: walk to the console +25 Z (acc 25); within 100 play montage `report…` ×1.25; 1 s after completion append `getFloppyData()` while `readWrites>0`. When done: follow, hint "Finished"; within 200 of the player a subaction montage notify `toss` spawns the disc 25 up with velocity `(fwd+(0,0,4))*100` |
| transformer | first broken `generator_C`, go to `kerfSpot` (acc 25); within 200 montage, notify `fix` → `break_drive_cue` + `fullFix()`; wait 2 s, repeat. None → follow |
| sitOnAtv | only from state 0: walk to ATV (acc 20), movement off, attach, collision off, anim `isOnAtv`, mesh yaw -90 |

**Pat:** montage `pat`, `StopActiveMovement`. A meter gains 0.02 per meow notify and resets after 0.15 s idle. Above 1.0 it ragdolls the player and spawns 5 explosions (force 2000, damage 10).

**Take_object / Equipment:** Take_object holds the player's held prop (kept as save data on `grabPivot`). Equipment uses `list_kerfurDrip` rows: bucket, kerfoacc_pant/jacket/glasses/badge/bowtie, cone, charhat, cigp, witch_hat, krampushat, kerfoout_maid. One per bone; `kerfoacc_pant` calls `lib.end` (quits).

**Death/destruction:** damage >1, ignite fuel >1 or explosion >20 → `death()`: play `kerfuroFUCKINGDIES` + `sparkLong_Cue`, spawn its listed items/gibs and floppy, destroy.

**"Haunted" states:**
* **Spooky** (200 s timer, only while the player sleeps, only states 0–2): destroys `ticker_kerf`, spooky face `Inst_kerfusFace_`, creeps at 60 to the camera's nav point, deals 25 damage to objects in a capsule while asleep; on waking restores head look, teleports to a random reachable point (20000) and patrols.
* **Murder** (`startKill`): `kerfurEXE` loop (pitch 1.25 near → 1.0 far), knife mesh shown, angry face, runs at 800 and follows. Within 200 of a non-ragdolled player it plays a 2× attack montage; notify `fix` deals **50** damage and punches `(fwd+(0,0,1))*5000`, with `SUPERBOOM` + `fard`.
* On death, if 6 `actorChipPile` of `chipType 5` lie within 500, they are consumed and the possessor spawns `murderKerfur`.
* After day 7, from 18:00 to 06:00, a 5% roll on a 1800–2000 s timer calls `skerfuro()`: a random Omega is moved to the flesh room and a `skerfuroWalk*` variant appears at a base window (**inferred** from the branch).
* **Sentient:** glow texture `tex_kerfurOmega256_glow1`, joint particles `eff_life*`, light, `kerfur2meowSentient_Cue`.

**Face/camera:** same `kerfusFace` actor; slot `faceMaterialIndex` (1). Every 0.15 s, if the `vis` proxy was rendered in the last 0.2 s it shows the live face, else static `Inst_kerfusFace_`. Mesh `meshes/kerfurAnthro/sk/kerfurOmegaV1`, AnimBP `AnimBlueprint_kerfurOmega_regular`, montages `kerfurOmegaV1_Skeleton_Montage` and `…subactions…`. Anims are in `sk/anim/` (idle, walk, run, serverFix, serverFixNormal, gatherReport, givePaper, a2_pat, sitOnAtv, hoverLookDown). A `prop_camera_good` child sits on the head. Footsteps use `notify_kerfurStep`.

---

# 3. Ariral

There is no single "invisible alien brain". It is split across a reputation value, a daily prank dispatcher and several actors. No picnic asset or blueprint exists in the pak.

## 3.1 Reputation

`saveSlot.arirReputation`, clamped -100..100 (starts 0, **inferred**). `ariralRepEventHandler.calcRep()` tier: **0** ≤-75, **1** ≤-25, **2** between, **3** ≥25, **4** ≥75. Changes are broadcast as `reputationChanged`.

`lib.addAriralRep(r)` adds `r / D`, with `d = |rep/100|`:

| current rep | r < 0 | r ≥ 0 |
|---|---|---|
| ≥ 0 | D = lerp(1.5, 0.75, d) | D = lerp(1, 4, d) |
| < 0 | D = lerp(1, 2, d) | D = lerp(1, 5, d) |

Optional debug hint: "They will remember that."

| source | r (before D) |
|---|---|
| treehouse consumes: arir gun / shrimp / any `prop_food` | +50 / +5 / +0.5 (shrimp also counts as food, **inferred**) |
| treehouse consumes: `grime_poo` / spy camera `prop_camera_bad` (also thrown back toward `throwLoc` (-375,-1590,6310)) / `prop_poo` | -10 / -15 / -25 |
| gift enters / leaves treehouse 500 radius: water shooter, night-vision goggles | +5 / -5, +15 / -15 |
| follower takes shrimp / other food | +20 / +3 |
| follower picks up poo (`argemusScream`) | -20 (**inferred** branch) |
| player swings within 500 of follower | -2 |
| moving a guarded item (see 3.5) | pillow -25, container -30, container_in -20, lamp -20, phone -20, foodbox -15 |
| `arirShipAppear` witness | +15 |
| sleep visit, tier 4 / tier 0 | +5 / -5 |

## 3.2 Spawn schedule (`list_events`; time as day hh:mm)

`ariralPrank` rows: d8 06:00, d13 17:25, d15 22:00, d16 23:00, d17 19:13, d18 02:00, d19 02:00, d20 18:00, d21 20:00, d22 21:27, d24 03:30, d26 01:11, d28 00:11, d31 02:33, d33 01:44, d35 03:33 (16). The column order hour, minute, day is **inferred** from the struct values. Other rows: arirSignal d8 18:00, arirSpk d10 00:02, arirShip d12 00:01, arirBuster d14 17:00, arirSat_0..2 d25 11:00/12:00/13:00.

`trigger_eventer.summonArirPrank()` takes the pool for the current tier, picks a random entry, runs `runSpecialEvent(name)` and **removes that entry from the saved pool**. The pools (`saveSlot.arirPranks_*`; repeats are weight):

* **mean (0):** arirFollower, poisonFood×6, expDrive×5, begos, gascans, atvExplode, bombBox, trashBase, oil, arirGraff_1×2, trashPiles, rockThrow×2, alienJump×2, hillRoller×2, fakeGrays, paperGray, mann, console, keypadGuess, alienSounds
* **inconvenient (1):** bedEvent, susArir, vehtp, agrav, oil, expDrive×2, rockThrow×2, alienJump×2, hillRoller×2, arirGraff_1×2, trashPiles, paperGray×2, keypadGuess×2, falseEnter, fakeGrays, vent, mann, crys, console, lightswitch, alienSounds
* **neutral (2):** keypadGuess
* **good (3):** food×2, drive×2, rockThrow, hillRoller, alienJump×2, mann, arirGraff_1, arirGraff_2, paperGray×2, falseEnter, fakeGrays, crys, lightswitch, keypadGuess
* **flirty (4):** food×6, drive×6, atvFuel, atvFix, cookiebox, vaccine, arirGraff_0..6, treehouseSleep, keypadGuess, alienJump

Key effects: `poisonFood`/`expDrive` call a random bad thrower with type 0/1. `food`/`drive` call a random good thrower with type 2/3. `atvExplode` sets `car.trap`. `bombBox` spawns `prop_bombbox` near (294,696,6238) (**inferred** transform use). `trashBase` → `arirTrasher` (spawns `prop_garbageClump`). `atvFuel`/`atvFix` → `event_arirFuelsAtv[_toolbox]` (spawns a fueling Ariral only while unobserved). `arirFollower` fires `trigger_spawnFollowingArir_2`. `treehouseSleep` → `event_arirTreehouseSleep` at `treehouse.spawnPillow4_5`.

* **Lights off** (`event_lightsTurnoffer`): waits until `interBaseDoor` and `garageEntrDoor` are shut, calls `doorOpen(true)` on `interBaseDoor`, then 4 s later `lightswitch_baseCorridor.use()`.
* **rockThrow** (`rockThrower`): 4–6 `prop_rock`, one every 2–6 s after a 1–5 s lead-in, velocity `fwd*1500..2500 + rand*300`, spin 100°/s. The count drops only while the player is inside its box (**inferred**).

## 3.3 Window throwers `ariralThrowStuff` (16 in `untitled_1`)

An invisible sphere with no collision. It throws **newly spawned props**, not existing ones, along its own forward vector. It waits while it was rendered in the last 1 s (retry 1–3 s), so you do not see throws appear. It aims along fixed placement rotation, not at the player.

| type | count (`i <= rand(a,b)`, from 0) | velocity | item (weights) |
|---|---|---|---|
| 0 poison | rand(0,1) → 1–2 | fwd*1500 + rand*250 | mrePoison_small 100, poison_chocobar 40, poison_burger 25, poison_longtrianglechocolate 20, poison_shrimp 10 |
| 1 explosive | rand(3,4) → 4–5 | fwd*1500 + rand*250 | `prop_drive_explosive` (random fake signal: 65% blank) |
| 2 good | rand(4,5) → 5–6 | fwd*500 + rand*150 | shrimpburger 50, shrimp 40, root 25, potato 25, choco 20, pumpkin 5, bryn 2 |
| 3 drives | 4 | fwd*500 + rand*150 | `prop_drive` |

The random bound is re-rolled every loop pass. Spawn jitter ≤25 cm. Positions as x,y,z (pitch,yaw,roll):

* **Good** (`isGood`): 9 (-1698,167,6899)(-35,135,0); 10 (-2184,167,6899)(-35,55,0); 11 (-2184,640,6899)(-35,-40,0); 12 (-1731,640,6899)(-35,-135,0); 13 (214,701,6825)(-12.6,162.9,73); 16 (-510,1832,6766)(-20,5,0)
* **Bad:** _2 (-1698,167,6852)(-35,135,0); 2 (-2184,167,6852)(-35,55,0); 3 (-2184,640,6852)(-35,-40,0); 4 (-1731,640,6852)(-35,-135,0); 5 (657,411,6218)(38.8,158,64.7); 6 (-1431,-1023,6218)(38.8,113,64.7); 7 (657,1045,6218)(38.8,-132,64.7); 8 (214,701,6772)(-12.6,162.9,73); 14 (1098,1271,6218)(20.4,152,69.2); 15_18 (-510,1825,6766)(-20,5,0)

## 3.4 The cloaked follower `objects/npc/npc_arirFollower` (the "invisible" one)

Spawned by `trigger_spawnFollowingArir` ((-559,1286,6847) and (32305,-4145,12105)). None is pre-placed.

**Look:** `meshes/kerfurAnthro/sk/kerfurOmega_ariralSuitSkin` with `materials/basic/mat_arirCloak` on all 4 slots, AnimBP `AnimBlueprint_kerfurOmega_regular`. The cloak is a **translucent refraction/distortion material** (blend Translucent, `bUsesDistortion`); there is no visibility toggle (`mat_arirAppearAir` is built the same way). Hidden `FP_arms` (`FP_crowbarNoSound_Skeleton_Montage`: idle, attack) carries and throws items. It has a `comp_radarPoint` with no template override, so it has a **radar blip**. Capsule r25 half-height 80, step 70.

**Observation rule** (0.5 s loop): `canMove = (not rendered for 5 s OR ignoreRender OR player speed >10 OR distance >5000) AND its path is not partial`. So it freezes only while you watch it standing still.

**Speed:** with a `specificTarget`, 450 within 500, else 900 (**inferred** guard). Otherwise **800** if the player moves >500, or it has slapped, or it is stealing a Kerfur; else by tier 0→800, 1→400, 2–4→350.

**Contact** (0.5 s loop, 100 cm sphere, player not ragdolled, no static blocker, carrying nothing): if you hold something it takes it. Otherwise, once, it plays 2D `impact_bodyH_slap_Cue` and calls `player.punch(fullBody = fwd*I, chest = fwd*I/2, 'chest', damage)`; then `slapped=true` and it flees. By tier 0..4: **I = 1500, 1000, 500, 200, 100**; **damage = 25, 10, 0, 0, 0**. `punch` ragdolls the player, sets every bone's velocity, then the chest velocity, then applies damage. (The order of snatch and slap is **inferred**.)

**Grabbing and throwing:** every 0.01–0.05 s while idle and unslapped it overlaps r50 at its `eyes` point (height jittered -50..100) for a `prop_C` that **simulates physics, is not `heavy_` and is not a child actor**. It disables the prop's physics and carries it (0.5 s timeline), waits 0.5 s (food) or 0–3 s, then:

* **Food:** `eat` + `swing` sounds, prop destroyed. `fed` starts at 8; shrimp -4, other food -1. At ≤0 it drops a leftover (`shrimp_e` after shrimp).
* **A wheeled Kerfur:** `kerfur2meow-02` at 1.35, carries it to the treehouse (if stage >1, else near it) and teleports it there.
* **Anything else:** throws it at **you with target lead**. `h = max(playerZ - startZ + 50, 0)`; flight time = distance / (0.8 × |ballistic velocity|); aim = player position + player velocity direction × speed × time, sphere-traced from the camera and smoothed (`VInterpTo` 10). Velocity is the ballistic solution if |v| >1000, otherwise 2000 along the aim. Spin comes from the player-relative cross term. It sets `propThrown.throw()` and flees.

**Other pranks:** every 10 s, 100 cm sphere, 50% per object: trash piles become clumps with a 250–500 fling, objects get 5 damage with their impact sound, custom walls are hit. Random `outsideAlien_Cue` vocal. Doors: 100/150 cm loops open them; every 10 s it may walk to the closest closed door within 1000. It also moves toward props within 2500.

**Flee:** `runAway()` sets `slapped` and moves to a random nav point within 10000. It despawns 1 s after arriving. **It cannot be damaged**: all damage, impact, fire and explosion handlers are empty. Hitting at it only costs reputation.

**Sounds:** footsteps via `lib.step` (surface footsteps), `outsideAlien_Cue`, `eat`, `swing`, `argemusScream`, `kerfur2meow-02`, `impact_bodyH_slap_Cue`. It has **no breathing or laughing loop**. `ariral_purr` and `ariral_sneeze` belong to `prop_unwiseArir` and the sus pillow; `arirHover` to `trigger_agrav`.

Subclasses: `arirSlapper` (3.5) and `npc_ariral_pigBeater` (spawned by the treehouse). `npc_arirGunStealer` (via `event_arirStealsGun` (370,-460,5925)) punches within its sphere every 0.5 s (**5** damage) and smashes props (50%, 5 damage). It vanishes only when it and the gun are unrendered for 3 s (**inferred**). `npc_ariral_shooter` (scale 1.27, gun `arirGun2`) fires `arirGun_shoot` at a target.

## 3.5 Guarded items, `slapperSummoner` + `arirSlapper`

The component sits on arir pillow(s), containers, foodbox, lamp, phone, backpack1 and heater. It ticks every 2 s; home = spawn location +80 Z, `radius` default **10000**. When the item leaves the radius and `gamemode.slappers <= 0`: if the camera is within 5000 of the item or of home, it spawns `arirSlapper` at home and applies the penalty. Otherwise it silently teleports the item back (also the `boarInvasion` case, **inferred**). The slapper reuses the follower brain; on finishing it unhooks the item and puts it back at `placeReturn`.

## 3.6 Sleep visits (`mainGamemode`)

While the player sleeps, by tier:

| tier | every | chance | result |
|---|---|---|---|
| 0 | 30 s | 50% | wake + `punch` forward*100, **20** damage |
| 1 | 30 s | 25% | wake + punch, **0** damage |
| 3, 4 | 300 s | 10% | food (`prop_cookingFood_shrimp1`) by the bed; tier 4 with health <50 also leaves a medkit at bed +100 Z |

After a punch wake-up an `arirSlapper` is spawned within 100 cm of the bed; `arirHit` decides whether it flees at once (**inferred** direction), then the ±5 reputation applies.

## 3.7 Shrimp offerings and treehouse

`treehouse` (1 placed, `treehouse_prot_5`, **(36655,38870,17355)**; `campfire_2` at (39423,39122,17254)). Meshes: `meshes/treehouse/treehouse_prot`, `…_door`, `stages/treehouse_stage_0..4`, selected by saved `stage` (set by `runTrigger(index)`). Components: `eaterRadius` r1500 at local (520,0,265), `antiStealer` r500, `check` r5000, main sphere r10000.

* Every **60 s**, with stage >0 and player >5000 away, it consumes the offerings inside `eaterRadius` with the rep values in 3.1. Offerings are never eaten while you are near.
* Every 20 s, stage >1: if no hunter is alive and `grayboar`s are within 10000, spawn `npc_ariral_pigBeater` (count ≤1) or `npc_ariral_shooter` (count >1) 2500 out, +5000 Z.
* Every 10 s, tier 4: a shooter targets a `firetank` within 5000.
* Stage ≥3 with low tier closes the door, windows and roof collision while you are >5000 away (**inferred**: tier below a threshold not recovered).
* Followers ignore the treehouse door's collision.

**`shrimpEaterMaster`** ((270,-113,11550)), every 15 s, takes registered shrimp (`gamemode.shrimps`) nearest its last location. Attempts by tier: 0 → two; 1 → one plus 50% another; 2 → one; 3 → 50%; 4 → none. A shrimp is eaten only if it is 0–60 °C, not underwater, not rendered for 5 s, the last eat spot is ≥10000 from the player, and day >10 (the distance/day test is **inferred**). It plays `eat` and leaves a spinning `shrimp_e` prop.

The one placed `prop_food_shrimp` is `prop_food_shrimp_5` (-1440,555,6700). Store row `shrimp` (35) buys a `shrimpIrradiator`, not a food shrimp.

## 3.8 Other `untitled_1` Ariral actors

`ariralNoTaker_2` (-17756,-51030,7798), `arirShip_tower_2` (1975,-3150,15175), `arirShipAppear_2` (27253,-3391,20165), `trigger_arirEgg_2` (305,705,6275), `trasher_2`/`trasher2_2` (out-of-base trash actors), `event_arirStealsGun_2`, 7 `ESP_ariralGraffiti_*` spawn pivots, event trigger boxes `TB_event_arir{Appear,Egg,Passlock,Ship,Toe}`, and `trigger_forceObject_arir{Msg,Sat0,Sat1,Sat2}`. Graffiti uses `grime_arirGraffiti` with `textures/decals/graffiti/inst_graffitiArir_0..6`.

---

## Not recovered

Follower wall-damage detail, the treehouse stage progression driver and its window-closing tier, the `bedEvent`/`susArir`/`vent`/`mann`/`crys` event internals, the transformer minigame rules, Kerfur-Omega's gib list, the `murderKerfur` brain, and the lamp-level behaviour of `ceilingLamp`. Nothing here was verified by running the game.
