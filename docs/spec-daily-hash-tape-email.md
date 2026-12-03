# Daily task, hashcode, floppies, log tapes, emails and day tracker (VotV 0.9.0n)

Read-only pak research. Every number and string below comes from the cooked Blueprints, DataTables and `untitled_1.umap` in
`VotV-WindowsNoEditor.pak`, read with `tools/kismet-dump` (bytecode offsets are `ExecuteUbergraph_*` offsets). Nothing was
run in game. Cross-checks: `docs/computers.md` (console, laptop, serverBox), `docs/signals.md` (drone sale, dishes),
`docs/brains-and-power.md` (Kerfur-Omega `report`).

## 0. Premise corrections (read first)

The task brief assumed a Day 1..N "daily drive quota with processing levels 0..3, 6-char hashcodes, Dr. Bao grades the drive
box". The pak does not contain that. What 0.9.0n actually has:

| Brief assumed | 0.9.0n reality |
|---|---|
| Daily drive count and level ramp with the day number | One signal level only: the player's `upgrades.upg_processLvl` (0..3). Count = difficulty + 1 (1..5). No day ramp. `daynightCycle.dailyTaskDriveSize` (a 7-day `Lerp(1, n, Z/7)` ramp) exists but **nothing calls it** (dead code). |
| 6-char hashcode per satellite | `dish.hashcode` is a **706-char multi-line string**: `"NN\r\n" + 8 lines of Base64Url(64 random bytes)` (86 chars each). Random, not deterministic. Regenerated for every dish at each day rollover. Empty until the first rollover. |
| Player writes hashcodes on paper | Hashcodes go onto **floppy discs** via console `sv.request`, then onto a **ZIP disc** via the laptop's Floppy tab, then into the drone cargo. A paper "Satellite hashcode report form" exists in `ui_notebook` but is fed by the legacy `saveSlot.task` struct, which nothing fills any more. |
| Kerfur-Omega writes a paper report | Omega `Get_reports` needs a **held non-ZIP floppy**, walks to the day's `requiredDishes`, appends each dish's floppy block, then tosses the floppy back. No paper. |
| Drone pickup of a "drive box" grades the day | The drone sale (`droneSellLocation.sell`) pays per item and tracks task progress; the day is **graded at the next rollover** (`lib.setTaskNew` -> `lib.processTask`), or **immediately** if the sale completes all three parts. |
| Dr. Bao report with pass/partial/fail templates | Correct sender (`enum_emailChars` 0 = `Dr_Bao`), but the templates are code strings in `lib.processTask` (section 3.3). |
| Story emails Day 1..N | There is **no email DataTable with story text**. Emails are only (a) the default welcome in `saveSlot`, (b) strings inside Blueprints, (c) response rows (`list_charactersSignalResponse`, `list_specialResponses`). |
| Hash "bonus/penalty" | Hash is never compared at sale time (section 2.4). Penalty for failure is only a missing reward; the old fee system (`lib.add_task`) is dead code. |

## 1. Day tracker

### 1.1 Clock numbers (`objects/misc/daynightCycle`, instance `daynightCycle_2` at (-200, 0, -125))

| Property | Value | Source |
|---|---|---|
| `maxTime` | **4500.0** (day length in clock-seconds; `realtime` mode overrides to 24.0 and uses the PC clock) | CDO |
| `timescale` | 1.0 (set to -1.0 for 3600 s by `rewind`) | CDO + `rewind` @20496 |
| `diff_mult` (by `enum_difficulty`: Easy++, Easy, Normal, Hard, Hard++) | **0.75, 0.9, 1.0, 1.1, 1.25** | `intComs_settingsApplied` @23080 |
| `settingMultiplayer` | `gameRules.daySpeedMult` (CDO default 1.0) | @23248 |
| `sleepingTimeDilation` | 1.0 CDO; raised while sleeping | CDO |
| `dayAdd` / sun offset | 900 (non-realtime), 6 (realtime). Added only to the **sun `phase`**, not to the clock | ReceiveTick @17502 |
| tick | `day += dt * timescale * diff_mult * settingMultiplayer * sleepingTimeDilation`; `totalTime` accumulates the same value | @17936-18341 |

Real length of one game day = `4500 / (diff_mult * daySpeedMult * sleepDilation)` seconds: **75 min at Normal**, 100 min at Easy++,
60 min at Hard++. (Our `VotvDayNight.DayLengthSeconds = 1440` is 24 min, a mismatch.)

### 1.2 Time struct and clock formula

`timeZ` is an `IntVector`: **X = hour, Y = minute, Z = day number**. Computed every tick @2062:

```
frac   = ((day / maxTime) + 1.0) % 1.0
total  = frac * 1440
X(hour)= trunc(total / 60);  Y(min) = trunc(total % 60)
Z(day) = gamemode.saveSlot.savedtime.Z
```

`00:00` is `day == 0`. The day counter `Z` starts at **0** in a new game (`saveSlot.savedtime` CDO `{0,0,0}`, reset to `{0,0,0}` by
`saveSlot.reset`, which also sets `Z = day` argument). Our simulation starts at 08:00 **day 1** and `VotvDayNight` at TimeOfDay 0.35
**day 1**; both are off by one day against `list_events`, whose `time` column is `IntVector(hour, minute, day)` with days 1..47
(section 1.5).

### 1.3 Rollover (non-realtime)

`if day > maxTime` (ReceiveTick @2009 -> 1286):

1. `day = (day + maxTime) % maxTime`; `saveSlot.savedtime.Z += 1` (@1415).
2. Broadcast `newDay`.
3. For every `gamemode.dishs[i]`: `dish.generteHashcode()` (@1685-2004).
4. `Delay(0)`, then in this order (@5184 chain):
   1. If `mainGameInstance.gamemode != 7` ("solar", `enum_gamemode`: 0 story, 1 infinite, 2 tutorial, 3 custom, 4 sandbox, 5 halloween, 6 ambient, 7 solar):
      `createNewTask()` -> `lib.setTaskNew(task)` (which first **grades the old task**, section 3), then `saveSlot.dailyDelivery = false`.
   2. Pops in reverse push order: achievements (`sandbox` if gamemode 0 and Z >= 30; `alphaFinish` if Z equals the last `list_events` row's day) ->
      `updateWeekDay()` (`weekDay = Z % 7`) and, if `weekDay == 0`, the weekly results (section 3.5) -> `sleeplessDays++` (7 -> `insomniac`) ->
      2.5 % `event_fossilBoarWar` at (0,0,25000) when Z >= 39 -> wind ease.
   3. After the chain: `stats.days_total++`; bad-sun roll (`badsun`).
5. `timeZ` rebuilt from the new `day`; `saveSlot.settime(timeZ)` runs (section 1.5).

Resulting email order at a rollover: **Daily task results -> Daily task -> Weekly results** (the last only on `Z % 7 == 0`).

`func_newHour(time)` fires at every new hour: `if hour >= 6 and !saveSlot.dailyDelivery` -> `Make Default Order` -> `laptop.makeAnOrder(order, true)`
(automatic: no cart; `drone.sendShop(orders[0])`) -> `dailyDelivery = true`. So the daily supply drone leaves at **06:00** each day
(reset to false at rollover, skipped in solar). Order contents (all price 0): `prop_reelbox`, `prop_reel_small`, `prop_reel_big`,
`prop_C asProp "reelcase_1"` (tape case lid), `prop_drive`, `prop_floppyDisc_Wh` (ZIP), `prop_food_mre`, plus a fresh `prop_box` **only if**
`sendDriveBox()` is true (no existing `prop_box` is still simulating physics, i.e. no loose drive box lying around).

Other tick facts: `newMinute` fires `func_newMinute` (stores `time`); music flags `saveSlot.musics[0..3]` re-arm at fractions 0, .25, .5, .75 of `maxTime`
(`amb2_night`, `amb2_morning`, then `amb2_day`, evening) with 50 % chance; per-hour rolls: blackfog 0.05 % (not gamemode 6), red sky 1 % at 12:00,
jellyfish 0.7 % at 18:00, flesh rain 0.01 %, eye 0.5 % at 12:00.

### 1.4 Display and consumers

| Consumer | Class / widget | Behaviour |
|---|---|---|
| Console `time` | `ui_console.enterCommand` @6693 | `Format("Current time: <c>{h}:{m}</>")`, `h`=X, `m`=Y, both 2-digit zero padded. No day number. (`SatTerminal.cs:291` appends `(day N)`: not in VotV.) |
| Wall clock | `prop_wallclock` (`-36855,70173,6579`, other base) | arrows from `timeZ.X/Y` (int), `Conv_IntToText` 2-digit text |
| Analog clocks | `clocks_C` x3 (`clocks2_5` 315,1725,6375 yaw 70 = desk; `clocks_2` -477,374,6876 pitch 38.3; `clocks3_3` -37125,70236,6464) | every 0.5 s sets dynamic material scalar `num` on `dynmat_hr` (`frac*1440/60`, float hours) and `dynmat_min` (`frac*1440 % 60`) |
| Table clock | `prop_tableclock` | `timeZ.X/Y`, `conv(h,m)` text, `lastDay` vs `timeZ.Z` change check |
| Grandfather clock | `prop_gclock` | pendulum timer; bell `gclock_bell` (vol 0.6) when `timeZ.X != hourChange`; sounds `gclock_tick-01..08`, `gclock_chime` |
| Alarm clock | `ui_alarmClock` | `Format("{hour}:{min}")` with `AM` / `PM` texts; sounds `alarmClockLoop`, `alarmClockFinish` |
| Laptop email | `uicomp_emailSlot` / `ui_laptop.selectEmail` | stamps (section 4) |
| HUD | none found | `ui_gamemode` / `ui_stats` do not read `timeZ`; `ui_stats` shows `days_total` |

### 1.5 `saveSlot.settime` and story events

`settime(newTime)` (`main/saveSlot`): if any of hour/minute/day differs from `savedtime`, store it, and **only in story (`gamemode == 0`)** walk
`allEvents`: every `list_events` row whose `time` (as a total via `conv`) is **less than** the current time and is not in `passEvents` is run
through `gamemode.eventer.runEvent(name, specialTrigger)` and added to `passEvents`. Outputs `new_min/new_hour/new_day` drive `newMinute`/`newHour`/`newDay` consumers.
`list_events` has 69 rows (day 1 `starRain` 00:17; day 3 `solar`; day 7 `picnic`, `break_RomeoSierra`; ariralPrank rows; ... day 47 `call0` 00:01).
`VotvEventDirector.HostAriralTick` compares `DayNumber*1440 + minutes` against those rows, so its rows are one day early until `DayNumber` starts at 0.

### 1.6 What exists in C#

| Piece | State |
|---|---|
| `VotvDayNight` | `DayLengthSeconds = 1440` (VotV 4500/diff), `DayNumber` starts 1 (VotV 0), `TimeOfDay` starts 0.35, no `newMinute/newHour/newDay` events, no `weekDay`, no difficulty multiplier. `Clock` string is right (`HH:MM`). Sun mapping not verified against the offset-900 phase; keep the current visuals and change only the numbers. |
| `SignalReceiver` | private `GameMinutes = 8*60 + clock` (1 game-min per real second, day 1 at 08:00): a **second, independent clock** that stamps emails and drives `Day`. |
| `VotvEventDirector` | uses `VotvDayNight.DayNumber` (fine once it starts at 0). |

## 2. Hashcodes, floppies, ZIP discs

### 2.1 Dish data (`objects/dish`, class `dish_C`, 22 placed in `untitled_1`)

Relevant fields: `index` (int), `nameDish` (text), `techName`, `hashcode` (string), `serverKey`, `server` (`serverBox_C`), `calibration`.
`lib.getSatelliteName(index)`: display = `b[index]`, tech = lower-case `t[index]`, where the 25-name list is
`Bravo, Charlie, Delta, Echo, Foxtrot, Golf, Hotel, India, Juliett, Kilo, Lima, Mike, November, Oscar, Papa, Quebec, Romeo, Sierra, Tango, Uniform, Victor, Whiskey, Xray, Yankee, Zulu`
(an unused list `Alexander..Zuna` also exists).

`dish.generteHashcode()`:

```
hashcode = Format("{a}\r\n{b1}\r\n{b2}\r\n{b3}\r\n{b4}\r\n{b5}\r\n{b6}\r\n{b7}\r\n{b8}")
  a  = Conv_IntToText(index, minDigits 2)            // "00".."24"
  bN = BytesToBase64Url(GenerateRandomBytes(64))     // fresh random bytes per line, 86 chars
```

Called only from the rollover loop (section 1.3) and restored by `dish.loadData` (`getData` stores `hashcode` in `strings[0]`). `ReceiveBeginPlay` does not
generate one, so a new game has **no hashcodes until Day 0 -> Day 1**.

`dish.getFloppyData()` returns the **floppy block**:

```
"$t\r\nServer data: /n name ; /d data\r\n/n {techName}\r\n/d {hashcode}"
```

(`$t` = text data type marker, section 2.3.) `{hashcode}` contains CRLFs, so the block has more than four lines.

Placed dishes (placements in `untitled_1`, `index` = value after `dishN`; only the root position given): `dish5` idx1 (0,-20000,8995), `dish4` 2 (10000,-20000,6658), `dish2` 3 (20000,-10000,7589),
`dish3` 5 (20000,10000,12320), `dish7` 6 (10000,20000,11228), `dish8` 7, `dish9` 8, `dish10` 9, `dish11` 10, `dish12` 11, `dish13` 12, `dish14` 13, `dish15` 14, `dish16` 15, `dish17` 16 (-50000,-50000,12422),
`dish23` 17, `dish18` 18, `dish22` 19, `dish19` 20, `dish24_FIX_ME` 21, `dish20` 22, `dish21_FIX_ME` 23; `dish6` has no explicit index (0). Positions are in `docs/signals.md`; these are the ones the task code depends on.

### 2.2 Console commands that touch hashcodes/floppies (`ui_console.enterCommand`; full table in `docs/computers.md` section 7)

| Command | Exact behaviour |
|---|---|
| `sv.hash` | `if @name in dishes_techNames`: empty hashcode -> `<r>No hashcodes found: try again next day</>`, else `>Hashcode {hash}`. Otherwise `<r>Cannot access to the satellite</>`. (`SatTerminal.cs:260` always prints an FNV hash: wrong.) |
| `sv.request` | `exportInfo` @11444: log `Server information request sent...`; wait 0.2 s. Need `activeDish.server.floppyType >= 0` else `<r>Floppy slot is empty. Terminating.</>`. If `checkFloppy(server.floppyData)` (any block `Contains` this dish's hashcode) -> `<r>Floppy already contains server information. Terminating.</>`. Else `<c>Floppy found</>`, wait 0.5 s, `<c>Exporting...</>`, `servProgress = 0`, `processing = true`. Every `RandomFloat(0.85, 1.10)` s: success with probability `Lerp(0.5, 1.0, server.upgrades / 3)` -> `servProgress++` and `<c>Packet {p} out of 10 in progress...</>`; failure -> `<r>Unexpected server error. Retrying...</>`. At 10: if `floppyReadwrites > 0` -> `<g>Export finished.</>`, `server.floppyData.Add(dish.getFloppyData())`, `floppyReadwrites--`; else `<r>Floppy read-write error occured. Terminating.</>`. A `serverBox.isBroken` target prints `<y>Server not responding</>`. |
| `sv.eject` | `floppyType >= 0` -> `<g>Eject successful</>` + `server.ejectFloppy()`; else `<r>Floppy slot is empty</>` (no server: `<r>Server not found</>`). |
| `time` | section 1.4 |

`serverBox.pocessFloppy(object)`: a `prop_floppyDisc` with `zip == true` is refused with hint `"This disc is not compatible with the server"` (type 1).

### 2.3 Floppy types (`lib.floppyFromType`, `lib.typeFromFloppy`)

| type | class | mesh | `typeName` | readWrites | default `data` | store row (`list_store`, price, category 6) | display (`list_props`) |
|---|---|---|---|---|---|---|---|
| 0 | `prop_floppyDisc_R` (inherits `prop_floppyDisc`: readWrites 32, name `floppy_0`) | `floppys_floppy_R` | `sv_hash_red` | 32 | empty | `floppy_0`, 10 | Floppy disc (red) |
| 1 | `_G` | `floppys_floppy_G` | `sv_hash_grn` | 32 | empty | `floppy_1`, 10 | green |
| 2 | `_Y` | `floppys_floppy_Y` | `sv_hash_ylw` | 32 | empty | `floppy_2`, 10 | yellow |
| 3 | `_Bl` | `floppys_floppy_Bl` | `data` | **512** | one `$t` help text (list of `$t $i $d $v $a $srv`) | n/a (not sold) | "Floppy disc (data)": non-standard, cannot hold server data |
| 4 | `_Wh` (`zip = true`) | `zipdrive` | `zip_drive` | **1024** | empty | `floppy_4`, 25 | "Zip drive": special duty drive |
| 5 | `_B` | `floppys2_floppys_floppy_B` | `sv_hash_blu` | **16** | 4 x `"$srv\r\nqwertyuiop"` | `floppy_5`, 50 | blue: server repair data blocks |
| 6 | `_O` | `floppys2_floppys_floppy_O` | `sv_hash_org` | 32 | empty | not in store (`floppy_6` prop only) | orange |

`prop_floppyDisc.getData/loadData`: `strings[0] = data` (array), `ints[0] = readWrites`. `prop_floppyBox` holds up to 15 discs (`list_props` text), 90 points, seven
stored types (`floppy_R/G/Y/Bl/Wh/B/O`). Data block markers: `$t` text, `$i` image (line 1 reference path), `$d` decode image (name, password, jpeg), `$v` video (name, password,
base64url mp4), `$a` application, `$srv` server repair cluster.

Placed in `untitled_1`: `prop_floppyDisc_G_2` (378.08, 1940, 6414.9) pitch 80, `prop_floppyDisc_R_2` (380, 1935, 6415) pitch 80, `prop_floppyDisc_Y_2` (376.15, 1945, 6415.7) pitch 80 (all on the desk beside `laptop_3`
at 320, 1800, 6352.5 yaw 90). No pre-placed ZIP, blue or box.

### 2.4 Laptop Floppy tab (`umg/interfaces/ui_laptop`, switcher page **10**)

Laptop state (`objects/laptop`): `floppyType`, `floppyData[]`, `floppyReadwrites`, `zip` (set by `lib.typeFromFloppy`), `floppyBuffer[]`, `floppyBufferUIDs[]`. Two slots: `floppyHitbox`
(normal discs) and `zipHitbox` (`pcpart_zip` cable part); `getFloppy` picks `floppyMesh/floppyMove` or `zipMesh/zipMove` by `zip`. Insert: `laptop.insertFloppy(floppy)`, "Floppy disc slot is busy" hint when occupied.

Widgets: `button_tab_floppy` (-> `updFloppy()`, `switcher.SetActiveWidgetIndex(10)`), `canvas_floppyBrowser`, `scrollbox_floppy`, `vbox_datablocks`, `scrollbox_floppyBuffer`, `vbox_floppyBuffer`,
`text_floppyName` (type name or `"no floppy in the slot"`), `text_floppyReadwrites`, `button_floppyEject` (-> `laptop.ejectFloppy()`), `vloppy_mediaplayer` / `vloppy_mediatex`
(video blocks), `switcher_media`, `switcher_mediaViewer`. Block widgets: `umg/components/ui_floppyDatablock` (`button_erase`, `button_moveBuffer`, `button_decodeImg`, `Button_50`;
header `data_block_0x{n}`; `$srv` shows "server repair cluster" with `in data: |{in}|\r\nreference: |{ref}|\r\nclass: |{cl}|`; invalid -> `INVALID_DATA_BLOCK`; erase needs a
confirm checkbox: hint `"Check the checkbox to confirm"`) and `umg/components/ui_bufferDatablock`.

Rules (`updFloppy`, `addFloppyBuffer`, `transferBuffer`, `removeBuffer`):

* The disc's blocks are clamped to **31** (`Clamp(len, 0, 31)`), each gets a UID (`progressUID`, global counter).
* Move block -> buffer (`addFloppyBuffer`): needs `floppyReadwrites > 0` else hint `"Floppy ran out of read-writes"`; costs 1 read-write; removes the block from the disc.
* Buffer -> disc (`transferBuffer`): needs read-writes > 0 (else the same hint) and a disc (`"No floppy"`); `UID conflict` hint if the UID is already on the disc; costs 1 read-write and appends the block.
* The buffer lives on the laptop (`floppyBuffer`), so a block can be carried from a red/green/yellow server disc to the ZIP disc.

### 2.5 Hand-in path

1. Server disc (type 0/1/2/6) in the server box -> `sv.request` per required satellite.
2. Laptop: insert server disc, move blocks to the buffer; insert ZIP disc (`prop_floppyDisc_Wh`), transfer blocks.
3. Put the ZIP disc in the drone cargo (prop_container/box) and call the drone.
4. `droneSellLocation.sell` (section 3.2): for the white floppy only, each block is split by `\r\n` (cull empty): `[0]="$t"`, `[1]="Server data: ..."`, `[2]="/n {name}"`, `[3]="/d {first hash line}"`.
   `name = ToLower(RightChop([2], 3))` -> index in `dishes_techNames`; **the hash is parsed (`zipdata_hashes`) and never compared**. The hash line captured is only the two-digit prefix.
   Any other floppy in the cargo (red/green/yellow/blue/orange/data) sets `dailyReport` and is **consumed without payment** (the loop falls to `data_floppy = ...` and continues).

Kerfur-Omega `Get_reports` (`objects/kerfurOmega`, `findTask`/`doTask`): hold a non-ZIP floppy (`"You need to hold a proper floppy disc"` otherwise); `findTask` picks the first `dish` in `gamemode.dishs` order whose `index` is
in `saveSlot.taskNew.requiredDishes` and not in `doneDishes` (not distance sorted); after the report montage `dish.getFloppyData()` is appended to Omega's `floppyData` while `floppyReadWrites > 0`; at the end Omega spawns the
disc (class from `floppyFromType`, `data`/`readWrites` set) and tosses it to the player. It does **not** mark `requiredDishes` complete; only the drone sale does.

## 3. Daily task and grading

### 3.1 Data (`structs/struct_taskNew`, `saveSlot.taskNew`)

```
active:bool  sigRequired:int[4]  sigCompleted:int[4]  requiredDishes:int[]  rewardSig:int  rewardSat:int  reel_big:float  reel_small:float
```

Index `i` in `sigRequired`/`sigCompleted` is the drive's decoded **level** 0..3. `requiredDishes[]` holds dish indices; completed entries are overwritten with **-1**.
`saveSlot` also has `dailyDelivery`, `totalCompletedTaskParts` (**CDO default 3**), `hasFailedWeek`, `points` (**default 10**), `orders[]`, `soldSignals[]`, `emails[]`.
Legacy `struct_task` (`active, points, level_0..3, pr_level_0..3, dishesCode, dishes, checkedDishes, completed, signalsCompleted, reportCompleted, fails`) is only used by
`lib.add_task` (never called) and the notebook form.

### 3.2 Creation (`daynightCycle.createNewTask`, once per rollover, not in solar)

```
buff = shuffle(copy of gamemode.dishs)
n    = difficulty + 1                     // enum_difficulty 0..4 -> 1..5
requiredDishes = [ buff[0].index .. buff[n-1].index ]
sigLvl = saveSlot.upgrades.upg_processLvl // 0..3
requiredSigs = [0,0,0,0]; requiredSigs[sigLvl] = difficulty + 1   // 1,2,3,4,5
sigCompleted = [0,0,0,0]; reel_big = reel_small = 0; active = true
```

`lib.setTaskNew(task)`:

```
oldTask = saveSlot.taskNew;  processTask(oldTask)             // grade yesterday (skipped if !active)
lvlPrice = [10, 20, 30, 40]; satellitePrice = 30
rewardSig = sum(requiredSigs[i] * lvlPrice[i]);  rewardSat = 30 * requiredDishes.Length
saveSlot.taskNew = task
email: addEmail(pfp, 0 /*Dr_Bao*/, "Daily task", <text>)
```

Email text (`{sigs}` = the non-zero level lines, `{sats}` = `- {techName}` lines):

```
New daily task

1) Gather this amount of signals:
{sigs}
2) Collect information about these satellites:
{sats}
30 reward points per dish

3) Send us the log tapes, 25 points reward each


Total reward for signals: {sigReward} points
Total reward for satellites: {satReward} points
```

Each `{sigs}` line: `- {n} signals of level {L}\r\n{price} points reward per signal\r\n`. (The dead `lib.add_task` has a different format: "There is a task for today:...", fee = `trunc(fails * 2) * k + k`,
`k` = 1/5/10/15/25 by difficulty, only if `settings.enableReportFees`.)

Max reward at difficulty D and level L: `(D+1)*price[L] + (D+1)*30 + 50`. Normal (D=2), level 0: 170.

### 3.3 Drone sale progress (`droneSellLocation.sell`, called by `drone` @9397)

Cargo is `saveSlot.GObjStack[drone.container.propInventory.index].obj[]`. It is walked three ways:

| Cargo class | Handling |
|---|---|
| `prop_box` (drive box) | `signals` appended; `hasBox = true`. (`canSell`: box must be closed and `VSize(vel + angVel) <= 10`; itembox container `prop_container_itemBox` also accepted; sounds `buttonlong6` accept / `buttonlong8` deny.) |
| `prop_floppyDisc_Wh` | ZIP data parsed (section 2.5). Sets `dailyReport = true`. |
| `prop_reelbox` | `reel_big = max(reel_big, floats[1][0])`, `reel_small = max(reel_small, floats[1][1])`, `hasTapes`, `dailyReport`; consumed |
| `prop_reel_small` / `prop_reel_big` / `prop_reel` | `floats[1][0]` into `reel_small` / `reel_big` (max), `hasTapes`, `dailyReport`; consumed, no points |
| other floppies | consumed, no points (section 2.5) |
| anything else | respawned and sold with `lib.sellObject`: `list_store` row -> `trunc(price/2)` times `getPriceMultiplier` when > 0; else `list_props` price; `price <= 1` and `onlyShop` -> not sold. Shown as `" - X{amount} |{item}|: for {points} points"`. |

For each signal (`size > 0`, id not already in `saveSlot.soldSignals`):

```
price     = getSignalPrice(sigData.price)               // enum_signalPrice: 15, 30, 45, 60, 75
levelMult = Lerp(0.4, 1.0, level / 3)
qualityMult[quality] = [rand(0.5..2.0), 0.6, 0.8, 1.0, 1.0, 1.2, 1.6, 1.8, 1.0]   // by `quality` byte
points    = Round( Round(price * levelMult) * qualityMult )
if taskNew.active and sigRequired[level] > 0: sigCompleted[level]++, sigRequired[level]--    // dailyReport = true
soldSignals.Add(id)
```

Satellites: for each parsed `zipdata_satellites` index found in `requiredDishes` -> `requiredDishes[pos] = -1` (only if `taskNew.active`).

Early completion: if **no uncompleted dishes** (`satsReq` empty), `sum(sigRequired) <= 0`, `reel_small > 0` and `reel_big > 0` -> `lib.processTask(taskNew)` immediately and `taskNew.active = false`.

Mail after the sale: if `dailyReport`: **"Daily task progress"** (`addEmail(pfp, 0, ...)`):

```
Daily task progress

Signals: {sigA} out of {sigB}

Satellites: {satA} out of {satB}
{tapes}
{sats}

{ifCompleted}
```

`{sats}` = `Required satellites:\r\n- name...` (only dishes still `>= 0`). `{tapes}` = `\r\nTapes: \r\n- {tapeTop}\r\n- {tapeBottom}\r\n{tapeRes}\r\n`; tape lines `Tape A is filled by {a} percent` / `Tape B ...`
(`reel_big` is A, `reel_small` is B; `a` printed with Conv_FloatToText, shown when < 100). `tapeRes` by average `avg = (big + small) / 2`: no reels in the package (`tapePercent = -1`) ->
`There are no tapes in the package, please provide us with tape information.` or `There are no tapes in the package.`; `avg <= 25` -> `The tapes are empty, please provide us with tape information next time.`;
`<= 50` -> `The tapes don't have enough information, please fill these tapes with information next time.`; `<= 90` -> `The tapes are not full, but we can work with that. Please fill these tapes with 'full' information next time.`;
else `The tapes are completely filled.` (`{ifCompleted}` text was not located in the Blueprint; treat as empty.)

Then (drone @9483-12914): `lib.addPoints(points)` if > 0 and the **"Package recieved"** email **from character 2 (`Auto`)**:

```
The package has been successfully delivered.

Selling list:
{list}
{points} points in total has been sent to your account balance.
```

Then if `responseEmail != 9`, after `RandomFloat(4, 10)` s, unless gamemode is solar or the cargo was an item box: `lib.getResponse(responseEmail, special)` -> `addEmail(avatar, character, topic, desc)`;
the radio tower broken blocks sending (1 s retry). The response is a random `enum_emailChars` in {Dr_Max, Dr_Ken, Dr_Ena} reading `list_charactersSignalResponse[char]` (rows `normal_raw`, `normal_low`...) or a
`"a\b:row"` special from `list_specialResponses` (`exp, calm4, earth, arirTalk, arirImage, wormhole, the_evil`, sender `Dr_Bao`). `\` in the text is replaced with CRLF.

### 3.4 Grading (`lib.processTask(task)`, runs only when `task.active`)

```
canRewardSigs  = all sigRequired[i] == 0
canRewardSats  = all requiredDishes[j] < 0
canRewardTapes = reel_small > 0 and reel_big > 0
failSig = sum(sigRequired); compSig = sum(sigCompleted); maxPoints = sum(required + completed)
maxPoints += requiredDishes.Length;  compSat = count(<0); failSat = count(>=0)
tapePoints = 2;  maxPoints += 2;  sentTapes = (reel_small>0) + (reel_big>0)
score = compSig + compSat + sentTapes
grade = (score == maxPoints) ? 4 : floor(score / maxPoints * 4)          // 0..4
tapeRewardA = round(reel_big/100*25); tapeRewardB = round(reel_small/100*25)
reward = (canRewardSigs ? rewardSig : 0) + (canRewardSats ? rewardSat : 0) + (canRewardTapes ? tapeRewardA + tapeRewardB : 0)
addEmail(pfp, 0 /*Dr_Bao*/, "Daily task results", ...); addPoints(reward)
saveSlot.totalCompletedTaskParts += canRewardSigs + canRewardSats + canRewardTapes
```

`{quality}` by grade 4..0: `You did excellent`, `You did good`, `You did alright`, `You did mediocre`, `You did bad`. `{lastPhrase}` by grade 4..0: `Very good job Dr. Kel, keep the pace`,
`Okay job, but you can do better`, `Keep going`, `Not good`, `You must fix yourself`. Body:

```
Hello Dr. Kel, the daily task results are in.
{quality}

{compSigs}/{maxSigs} completed signals
{compSats}/{maxSats} completed satellites
{compTapes}/{maxTapes} log tapes

Tape A: {tapeA}%
Tape B: {tapeB}%

Total score: {scoreA}/{scoreB}

{rewardText}
{lastPhrase}
```

`{compSigs}` = compSig, `{maxSigs}` = compSig + failSig, `{compSats}`/`{maxSats}` likewise, `{compTapes}` = sentTapes, `{maxTapes}` = 2, `{scoreA}`/`{scoreB}` = score/maxPoints.
`{rewardText}` by (signals, satellites, tapes) pass flags:

| sigs | sats | tapes | text |
|---|---|---|---|
| Y | Y | Y | `You have completed all three parts of the daily task, good job, your reward: {reward} points` |
| Y | N | Y | `You couldnt send satellite information in time, you only get a reward for signals and log tapes: {reward} points` |
| N | Y | Y | `You couldnt send signals in time, you only get a reward for satellites and log tapes: {reward} points` |
| Y | Y | N | `You did 2 parts out of 3 of the daily task correctly, your reward: {reward} points\r\nSend us log tapes next time.` |
| N | N | Y | `You failed two parts of the daily task, you only gave us log tapes, you get the reward only for tapes.` |
| Y | N | N | `You couldnt send satellite information and log tapes in time, you only get a reward for signals: {reward} points` |
| N | Y | N | `You couldnt send signals and log tapes in time, you only get a reward for satellites: {reward} points` |
| N | N | N | `You failed all 3 parts of the daily task, no reward for you this time.` |

There is **no negative points consequence and no streak** in the live system.

### 3.5 Weekly results (`daynightCycle`, rollover when `Z % 7 == 0`, after `processTask`)

`parts = saveSlot.totalCompletedTaskParts` (max 21 per week, class default starts at 3):

| `parts` | email (`addEmail(pfp, 0, "Weekly results", ...)`) | points |
|---|---|---|
| >= 21 | `Dr Kel, your performance was quite pleasant this week, 800 bonus points has been sent to your account balance as a reward.` | +800 |
| <= 0 | `Dr Kel, unfortunately your performance wasnt good enough, i cannot send you a reward this week. Try better next time.` | 0 |
| 1..20 | `Dr Kel, your performance wasnt the best, so we cannot give you the complete reward. There are your {p} points as a bonus, and be more efficient next time.` with `p = parts * 20` | +parts*20 |

Then `totalCompletedTaskParts = 0`, `hasFailedWeek = false`.

### 3.6 Legacy paper form (`umg/interfaces/ui_notebook`, clipboard)

Report page text `Satellite hashcode report form\r\n\r\n` + one `{name} XXXX` line per entry of `saveSlot.task.dishes` (empty in 0.9.0n); `proc2` (the "complete" button)
fills `{name} {hashcode}`. Also a `Loan request` page: Plan A 25 pts back 30 in 1 day, B 50/60 in 2, C 75/90 in 3, D 100/120 in 4. 32 line limit: hint `"Line limit reached (32 lines)"`.

## 4. Log tapes (reels)

### 4.1 Objects

| Object | Class | Data |
|---|---|---|
| Tape machine | `wallunit_tapes_C`, one placed: `wallunit_tapes_2` at **(60, 2415, 6255)**, yaw 180 (child of a static mesh; meshes `wallpcunit_tapes_left/right/tapes`, anim `wallpcunit_tapes_anim`) | `reelBig` (default **1.0**), `reelSmall` (default unset = 0.0), `active` (default **true**), `speed` (default **30.0**); `-1.0` means empty slot; tick interval 1.0 s |
| Big tape (A) | `prop_reel_big` (`reel_1`, "Data tape A") | `progress` 0..100 |
| Small tape (B) | `prop_reel_small` (`reel_0`, "Data tape B") | `progress` 0..100 |
| Tape case | `prop_reelbox` (`reelcase_0`, "Data tape case", store row price 10) | `reeltop`, `reelBottom` (-1 = empty); lid `reelcase_1` (price 5) |
| Store | `reel_0`, `reel_1` price 20, category 6 (essentials) | |
| Upgrade module | `prop_physModule_tapeCompression` (`physmodule_tapecompress`, 400, category 10 upgrades): "Compresses the log tapes data and increases the tapes speed" | speed 10 instead of 30 (`docs/signals.md`) |

### 4.2 Machine rules (`wallunit_tapes`)

* Drop a big/small reel on the matching trigger (`reelbox_big` / `reelbox_small`): `setBigReel/setSmallReel` copy `progress` into the slot and destroy the prop; occupied slot -> hint `"The tape slot is occupied"`.
* `playerUsedOn` action 4 (use): looking at the use box (`lookat_usebox`): both slots `>= 0` -> toggle `active` (`upd`), else hint `"Cannot activate the machine, the tapes are not in the slot"`.
  While `active`, taking a tape is refused with `"The tapes are in motion"`. Looking at a tape slot with a tape (and inactive) spawns the reel prop at the player, sets `progress`, slot = -1, `Hold Object`; empty slot -> `"The slot is empty"`.
* `ReceiveTick` (1 s interval, only if `active`): `reelBig += dt / speed`, `reelSmall += dt / speed`, clamp 0..100. At speed 30: **100 % after 3000 s (50 min)**, with compression 1000 s. Both slots progress at once.
* `upd()`: anim visible only when both slots occupied; reel meshes show per slot; anim paused when inactive; `SetActorTickEnabled(active)`.
* Save: `getData` floats `[reelBig, reelSmall]` + bool `[active]`.

Task relation: the percentages are read at sale time; reward per tape `round(percent/100*25)` (max 25 each, 50 total) and 1 task point per tape present (`> 0`).
The tapes text is in section 3.3.

## 5. Emails

### 5.1 Struct and storage

`struct_email`: `new:bool`, `pfp:Texture2D`, `username:enum_emailChars`, `date:IntVector (X hour, Y minute, Z day)`, `topic:text`, `text:text` (rich text).
`saveSlot.emails[]` (no cap). Default `emails` = `emailsDef` = one email: **new = true, `username = Prof_Lea`, date `(8, 11, 0)` (08:11 day 0), topic `Welcome` (text transform `ToLower`, so shown as "welcome"), body:**

```
Congratulations on your recent appointment to the ASO Alpha site facility, Dr. Kel. My name is Prof. Lea, and I will be your supervisor and project coordinator. You've most likely already completed your initial induction and training course, but allow me to give you a brief refresher: Your primary duty is to search for evidence of advanced, extraterrestrial life via detection of potential communication signals from deep space, process said data and transport it back to the secondary analysis team for further research. Each drive we receive will award you with "points" based on meeting daily duty requirements and quality of data processed. In addition to this, server operational information and system diagnostics from the reel tape computer will also be required, to be sent back with any and all research materials relating to the primary task at hand.

Your secondary task is to maintain the equipment at Alpha site, including the satellite dish arrays and their servers, and power generation and distribution systems. This includes regular calibration of dish detection hardware and on site server repair when malfunctions occur, and general maintenance of the auxiliary site systems and janitorial duties.

That should be about everything, Dr. Kel. Scan for signals, send research materials back and keep the site running. On project completion, you will be recovered and financial reimbursement for your time and efforts will be processed and awarded. Good luck.      Prof. Lea
```

`enum_emailChars`: 0 `Dr_Bao`, 1 `Prof_Lea`, 2 `Auto`, 3 `Dr_Max`, 4 `Dr_Ken`, 5 `Dr_Ena`, 6 `Dr_Ula`, 7 `Dr_Ler`, 8 `user`, 9 `Dr_Noa`. The shown name is the friendly enum name (underscore included).
`list_emailCharacters` (4 rows) gives avatars only for `Dr_Max` (`tex_avaMax`), `Dr_Ken` (`tex_avaKen`), `Dr_Ena` (`tex_avaEna`) and `user` (none); every other sender uses the (unset) `pfp` argument,
i.e. no avatar. `list_emailEmojis` (36 `RichImageRow`, 64x64: alien, angry, beer, boy, bheart, cat, cloud, coffee, confused, cool, corpse, cry, dog, email, ghost, gift, girl, gross, heart, hugL, hugR,
idea, money, note, pc, pizza, rolleyes, sad, shock, skulls, smile, star, tdown, tup, ufo, wink); `list_emailText` has a single `default` row (font `font_terminal`).
`list_signalEmailResponse_obsolete` (15 rows) is unused by the live `getResponse` (priority helper only).

### 5.2 Delivery (`lib.addEmail(pfp, character:byte, topic, text)` -> `mainGamemode.addEmail(item)`)

1. `item.new = true`; `item.date = daynightCycle.timeZ` (the **current** `IntVector`).
2. `laptop.addEmail(item)`: `saveSlot.emails.Add`, create `uicomp_emailSlot`, add to `vb_emails`, `slots_emails.Add`, `upd`, `lib.recountChildren`.
3. **Sound:** `PlaySoundAtLocation(audio/effects/email, laptop.location + (0,0,10), volume 0.25, pitch 1, attenuation att_small)`.
4. If `laptop.switcher.ActiveWidgetIndex != 2` (Email page not open): `button_tab_email.SetColorAndOpacity` and `SetBackgroundColor` = `(0, 1, 1, 1)` (cyan unread marker). On opening the tab they are set to `(1, 1, 0, 1)` (yellow).
   `updEmails()` (called after load) re-applies the cyan tint. There is no separate HUD toast for emails in `mainGamemode.addEmail`.

### 5.3 UI (`ui_laptop` page 2, `canvas_email`)

* List: `scrollbox_emails` > `vb_emails` of `uicomp_emailSlot` (`Button_a` select, `Button_del` delete, `Image_67`, `txt_summ`, `txt_user`, `txt_time`).
  `txt_summ` = topic cut at 32 chars + `...`, colour white when `new`, `(0.15,0.15,0.15)` when read. `txt_user` = friendly enum name. `txt_time` = `HH:MM` (X:Y, 2 digits).
* Detail: `Img_pfp`, `txt_pfp` (`user` when nothing is selected), `txt_emailtime` = `HH:MM D:DD` (`X:Y D:Z`), `txt_emailtopic`, `rtb_emailText` in `scrollbox_emailtxt`.
  `selectEmail(i)` sets `new = false`; `delEmail(i)` removes slot and entry, `recountChildren`, re-select -1. `button_clearEmails` first removes every slot widget (@3340-3620; the rest of the handler was not read, `docs/computers.md` calls it "Clear all").
* Slot list is built newest at the end; the VBox is flipped so newest shows at the bottom of the scroll (our `VotvScreens` shows newest first).

### 5.4 Complete list of code-generated emails

| When | Sender (enum) | Subject | Source |
|---|---|---|---|
| New game | `Prof_Lea` | `Welcome` | `saveSlot` CDO |
| Each rollover (not solar), if yesterday's task was active | `Dr_Bao` (0) | `Daily task results` | `lib.processTask` (section 3.4) |
| Each rollover (not solar) | `Dr_Bao` (0) | `Daily task` | `lib.setTaskNew` (section 3.2) |
| Rollover with `Z % 7 == 0` | `Dr_Bao` (0) | `Weekly results` | section 3.5 |
| Drone sale with task items | `Dr_Bao` (0) | `Daily task progress` | section 3.3 |
| Drone sale | `Auto` (2) | `Package recieved` | section 3.3 |
| Drone sale +4..10 s | `Dr_Max/Ken/Ena` (random) or special `Dr_Bao` | table topics | `list_charactersSignalResponse`, `list_specialResponses` |
| Drone cannot triangulate (`drone` @13548) | `Dr_Bao` (0) | `Cannot determine location` | `We cannot triangulate your location Dr.Kel, please check that all the systems are working properly: servers, consoles, radio tower\r\nThe drone will be sent out eventually when we determine your location.` |
| A server goes down (`panel_SATconsole` @598) | `Auto` (2, no pfp) | `Server Alert!` | `AUTOMATIC SERVER ALERT SYSTEM\r\n\r\nServer "{ser}" is down!` (`docs/computers.md`) |
| Console radio tower / coordinate radar / server broken (`ui_console` @12907, 15883, 18959) | `Auto` (2) | `!!!Automatic Alert System!!!` | alert text with the `lib.addHint` copy |
| (dev only) `ui_laptop` random-bytes test email behind `FileExists('C:\VPCMG\VPCMG_test2\run.func')` | none | random | ignore |

There is no per-day story email in the pak; "Day 1..N" content in VotV is scripted events, not mail.

## 6. Placed actors (`untitled_1`, UE units)

| Actor | Location | Notes |
|---|---|---|
| `laptop_3` | (320, 1800, 6352.5) yaw 90 | floppy + ZIP slots, email, floppy tab |
| `droneConsole_2` | (-2400, 325, 6380) yaw -90 | call / `leaveAfter5min` |
| `droneSellBox_5` (`droneSellLocation_C`) | (-2200, -695, 6250) | `sell` |
| `drone_2` | (76373, 218086, 33125) | `speed 40000`, `dist 1000`, `leaveAfter5min` true |
| `spline_2` (`droneSpline_C`) | (48750, 182000, 28925) | 128 points |
| `wallunit_tapes_2` | (60, 2415, 6255) yaw 180 | |
| `prop_floppyDisc_G_2` / `R_2` / `Y_2` | (378.1, 1940, 6414.9) / (380, 1935, 6415) / (376.2, 1945, 6415.7) pitch 80 | desk |
| `prop_box` x12, `prop_drive` x41 + 1 `prop_drive_ae` | e.g. `prop_box10_2` (-1819, 2180, 6326), `prop_box12_11` (-2310, 480, 6363) | |
| `clocks2_5` / `clocks_2` / `clocks3_3` | see section 1.4 | |
| `daynightCycle_2` | (-200, 0, -125) | |
| `panel_SATconsole` x25, `serverBox_C` x ~22 + `serverBox_dish` | on each dish hut | |

## 7. Existing C# vs what is missing

| Item | File | Status | Required change |
|---|---|---|---|
| Hashcode | `Signals/SatTerminal.cs:105` (`Hashcode`) | FNV-1a 8 hex, deterministic per dish/day | Per-dish `string Hashcode` set at rollover (random, 706 chars, section 2.1), empty at game start. `sv.hash` empty message. |
| `sv.request` / `sv.eject` | `SatTerminal.cs` `case` list | missing | Add per section 2.2, needs floppy state on `VotvServerRack`/server box. |
| `time` | `SatTerminal.cs:291` | extra `(day N)` | `Current time: <c>HH:MM</>` only. |
| Daily task | `SignalReceiver.cs` | no `TaskNew`; `AddPoints` default `Points = 10` is right | New `DailyTask` type + rollover hook (sections 3.1-3.5). |
| Mail | `SignalReceiver.cs:139` | `Mail(string from, ...)`, newest first, cap 20, sender "Dr. Bao" welcome, "Store: Order confirmed", "Base Supply: Upgrade installed" (none exist in VotV) | Store `Character` enum, `IntVector` date, `New` flag, no cap; welcome from `Prof_Lea` as in 5.1; drop invented emails or mark them as additions. |
| Clock | `SignalReceiver.cs:136` (`GameMinutes`) | independent 1 min/s clock starting 08:00 day 1 | Read `VotvDayNight` (single source of truth). |
| Drone sale | `VotvDrone.cs:255-285` | sells drives + props; "Package recieved" from `Dr. Bao`; no floppy/reel/task, no response email, no progress email | Sender `Auto`; add section 3.3; add response email via `list_charactersSignalResponse`. |
| Drone console | `VotvDroneConsole.cs` | door/call/leave toggle correct | none |
| Omega report | `VotvKerfurOmega.cs:276` | paper report of 3 nearest dishes with `sim.Hashcode` | Requires held non-ZIP floppy; targets `requiredDishes` (first match in `dishs` order); writes floppy blocks; no paper. |
| Floppy tab | `VotvScreens.cs:764` (button index 10 present) | no content | Section 2.4 widgets. |
| Email tab | `VotvScreens.cs:922-944` | binds `vb_emails`, `txt_emailtime`, `txt_emailtopic`, `rtb_emailText` from `EmailRow {From,Subject,Body,Time}` | Add `txt_pfp`, `Img_pfp`, per-slot `txt_user/txt_time/txt_summ` colour for unread; unread tab tint `(0,1,1,1)`; `email` sound at 0.25. |
| Day tracker | `VotvDayNight.cs` | section 1.6 | Constants and events. |

## 8. File-level implementation plan

1. **`votv/Code/Signals/DailyTask.cs` (new, engine-free):** `TaskNew` record (`Active, SigRequired[4], SigCompleted[4], RequiredDishes List<int>, RewardSig, RewardSat, ReelBig, ReelSmall`),
   `Create(difficulty, processLevel, dishCount, Random)`, `Process(task) -> (reward, subject, body, partsCompleted)` using the strings in 3.2-3.4, `WeeklyResult(parts) -> (points, body)`.
   Add a small offline check (assert max reward 170 at Normal, level 0; grade 4 when score == max) in the same offline sim the repo already uses.
2. **`SignalReceiver.cs`:** replace `Mail(string from, ...)` with `Mail(Sender who, string topic, string body)`; keep `Points`; add `Task`, `DishHashcode[]`, `OnNewDay(day)` (regenerate hashcodes, grade old, create new, weekly) and `OnNewHour`
   (06:00 daily order); delete `GameMinutes`, take time from `VotvDayNight` (inject a clock interface so the offline sim still works).
3. **`SatTerminal.cs`:** `sv.hash` / `time` fixes; `sv.request` / `sv.eject` with floppy state from the server box.
4. **`VotvDayNight.cs`:** `DayLengthSeconds = 4500 / (DiffMult * DaySpeedMult)` (diff 0..4 -> 0.75, 0.9, 1.0, 1.1, 1.25), start `DayNumber = 0`, `TimeOfDay = 0`, `NewMinute`/`NewHour`/`NewDay` events, `WeekDay = Z % 7`; `VotvEventDirector` needs no change after the start fix.
5. **`VotvFloppy` (new, `Components/`):** item data `Type`, `Data[]`, `ReadWrites`, `Zip`; spawn defaults from section 2.3; slot logic on `VotvServerRack` (refuse ZIP) and on the laptop (`VotvScreens` laptop: `FloppyType/Data/ReadWrites/Zip/Buffer/BufferUids`).
6. **`VotvScreens.cs`:** Floppy tab per 2.4; Email tab metadata per 5.3; unread tint and `email` sound at 0.25 via `VotvAudio`.
7. **`VotvReelMachine` (new):** `wallunit_tapes_2` at (60, 2415, 6255) yaw 180 (convert like other 3D desk controls in `VotvDeskControls.cs`): section 4.2, with `VotvModuleSlot` speed 10 when `tapeCompression` module is installed.
8. **`VotvDrone.cs`:** extend the sale scan to ZIP floppies, reels, reelbox; call `DailyTask` progress; "Daily task progress" + "Package recieved" (Auto) + delayed response email.
9. **`VotvKerfurOmega.cs`:** switch `report` to the floppy flow in section 2.5.
10. **Daily order at 06:00:** add the item list in 1.3 to the existing `VotvReceiver.OrderStoreItems` flow (price 0, `dailyDelivery` flag in sim state).

## 9. Not verified / gaps

* Nothing was run in game; offsets are cooked bytecode reads.
* `ifCompleted` text in "Daily task progress" and the last `qualityMult` slot (index 8) were not located.
* Sun-vs-clock mapping with the 900 s offset is documented only as formulas.
* `clearEmails` button handler (@13029) was not read; `docs/computers.md` says "Clear all".
* `wallunit_tapes_2` placement overrides beyond `key` were not present; defaults above apply.
* The unread tab tint colours are the values set in code; the widget default tint was not compared.
