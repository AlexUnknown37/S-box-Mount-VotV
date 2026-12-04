# Blueprint translation: running VotV's own logic in s&box

Status: M1-M6 (reader, VM, host runtime, map seam, live single-player and duo runs) and coverage batches B1-B4 (build and headless) done and reviewed 2026-12-03; the default set now also runs doors, the wine rack and Easter egg spots, verified live 2026-12-03 ([Coverage status](#coverage-status--2026-12-03--default-set-widened-verified-live)). See [Status](#status). Written 2026-12-03 from the
read-only research and design round.

## In plain English

Today every VotV object that does something (a light switch, a door, the antibreather den) is rewritten by hand in C#.
Those rewrites are about 64% of the mount's code. They also drift: each one skips or changes details, and when VotV
updates, nobody notices.

VotV's behaviour is stored in its pak as Blueprint "bytecode", a compact list of instructions that Unreal runs in a
small virtual machine. The plan is to **build that virtual machine into the mount**. The mount would read the
instructions from the player's own copy of VotV each time a map loads, and run them. Anything the instructions ask the
engine to do ("play this sound", "swap this mesh", "turn this light off") goes to a small C# helper (a "shim") that does
the s&box equivalent.

What this buys:

- **Updates:** when VotV patches an object, the mount runs the new instructions automatically. It only needs new
  shims when VotV starts using an engine feature we have not mapped yet, and the mount tells us which ones are missing.
- **Faithfulness:** the object behaves the way VotV wrote it, not the way someone remembered it.
- **Legal hygiene:** no VotV code is ever copied into this repo or the release zip. It is read from the player's pak
  at run time and kept only in memory.
- **Multiplayer:** only the host runs the virtual machine. Clients just receive the results (this mesh, that light,
  that sound), which is how the hand ports already work.

What it does not buy, at least not soon: VotV calls about 1,900 different engine functions. A handful cover most
calls, but the long tail is long, so most objects keep their hand ports for a long time. Each object is switched over
only when every function it needs has a shim. Otherwise it keeps using the hand port, with one warning in the log.

**Proof of concept:** the base light switch. The press is followed through VotV's own chain: switch, then the room's
light controller, then each ceiling lamp, read and run from the pak. The test is a side-by-side comparison with
today's hand port (`VotvLightSwitch.cs`). Estimated 15-20 hours of work.

---

## Status

### M1 · 2026-12-03 · Kismet reader: done

- `votv/Code/Unreal/KismetReader.cs` (clean rewrite, no CUE4Parse code, no Sandbox/reflection/`Encoding`): the
  UStruct/UFunction/UClass tails, FField/FProperty (`KField`), and every UE4.27 `EExprToken` into one `KExpr` node type
  with in-memory `Offset`/`End`. Each `KStruct` has `Statements` and `StatementAt` (offset to index). `KismetReader.Check`
  returns invariant failures (jump/push targets on statement starts, Context and Skip sizes, SwitchValue offsets);
  `Canonical` + `Fingerprint` (FNV-1a 64) give the drift hash. `UnrealPackage.Export.ObjectFlags` is kept.
- `probe kismet-check`: 23,488/23,488 `.uasset` functions and 172/172 level-script (`.umap`) functions decode,
  0 invariant failures, 0 bad event-stub entries (`EventGraphCallOffset` is an ubergraph statement start), 1,557/1,557
  BlueprintGeneratedClass tails parse exactly to the export end, 10.4 MB of script in about 2.5 s.
- `probe bp-disasm <pkg> [function]`: class header, vars, and a per-function listing with offsets and fingerprint.
  lightswitch `use` is `ExecuteUbergraph_lightswitch(575)`; lightswitch_C (1,025 bytes) and door_C (4,386 bytes) tails
  end exactly at the export end.
- Fingerprint diff against UAssetAPI 1.1.0 (`kismet-dump --fingerprint [temp dir]`, decodes the pak twice and compares
  canonical text per function): 23,660 functions, 23,653 identical, 7 differ **in statement offsets only**. Each of
  the 7 is a UAssetAPI quirk: `EX_MapConst.GetSize` is 1 byte short. The offset shift equals the number of MapConsts in
  the previous statement every time (1, 4, 1, 4, 4, 8, 8 = all 30 MapConsts in the pak), and our offsets are the ones
  that match `ScriptBytecodeSize` and the jump targets. Details go to the gitignored
  `tools/kismet-dump/out/fingerprint-mismatches.txt`.
- Not done: nothing in the mount calls the reader yet (M2-M4). Mount builds: trusted 0 warnings, 0 errors; editor-style
  (`-p:DefineConstants=""`) 0 errors (the one existing `installLogged` warning).

### M2 · 2026-12-03 · VM, shims, census, headless tests: done

- `votv/Code/Unreal/KismetVm.cs` (no Sandbox references): `BpClass` (loaded from the pak, super across packages, lazy
  function decode, CDO defaults, SCS component names), `BpInstance` (vars, persistent ubergraph frames), and a tree
  walker covering every token the PoC uses: flow stack, `goto *EntryPoint`, `LetValueOnPersistentFrame`, assignable
  refs, context/interface/virtual/final/static calls with out-param copy-back, casts, delegates and multicast
  delegates, and a latent scheduler (`Delay`, `RetriggerableDelay`, `K2_SetTimerDelegate`; `Advance(dt)` resumes in due
  order). Guards: 1,000,000 statements, depth 64, Accessed None logs once per site, an exception faults the instance.
  Virtual engine calls resolve through `KismetLib.NativeParents` (`@Cube.SetStaticMesh` is a VirtualFunction).
- `votv/Code/Unreal/KismetLib.cs`: pure shims (math op families, array, string/text, IsValid, random, latent
  registration, LowEntry key generation, editor-only checks = false) plus the key lists bp-census sorts against:
  `EngineKeys` (the M3 host shims), `NoopKeys`, `BridgeKeys`, `Hubs`.
- `votv/Code/Unreal/KismetCensus.cs`: control-flow census from the live entries (both branch arms, pushed flow
  addresses, ubergraph entry offsets, latent resume linkages; editor-only branches and `@debugView` pruned). Per callee:
  core, engine, noop, bridge, bp, actor, dynamic, hub, missing. M4 preflight can call it.
- `probe bp-census [--entry a,b] [--map <umap>] [--all] <pkg>...`, `probe bp-callers <function>`, `probe kismet-test`
  (26 checks, all pass). The tests run the real bytecode from the pak against recording fakes.
- **Census, all five targets CLEAN** (0 missing, 0 unsupported opcodes):

  | Class | Engine shims needed (M3) | Bridges | Notes |
  |---|---|---|---|
  | lightswitch_C | PlaySound2D, SetStaticMesh | getMainGamemode, getObjectFromKey | `runTrigger` on `@objects` (interface, dynamic) |
  | trigger_lightRoot_C | none | getMainGamemode, getObjectFromKey | calls `setActive` on lamps and ambs (actor) |
  | ceilingLamp_C | IsChildActor, PlaySoundAtLocation, SetIntensity, SetAttenuationRadius, SetMaterial, K2_GetComponentLocation, SetVisibility | same | noops: SetIESTexture, ActorComponent.SetActive |
  | triggerBase_C | none | same | lib_C.assignKey/generateRandomKey interpreted |
  | ambientLight_C | SetActorHiddenInGame, SetIntensity, SetAttenuationRadius, RectLight SetSourceHeight/Width, K2_SetRelativeLocation, SetVisibility | same | interpretable: no bridge needed |

  Whole pak (`--all`, own Final/CallMath callees only): 1,505 of 2,473 Blueprint classes have bytecode; 261 (17.3%)
  need only core shims, 287 (19.1%) core plus the planned engine/noop/bridge set. Top blockers: deferred spawn (515
  classes), MakeTransform (442), K2_GetActorLocation (433), BreakHitResult (354), vector math.
- **Test results** (`probe kismet-test`): a lightswitch press flips `@a` and traces Array_Get, runTrigger(switch, 0),
  PlaySound2D(lightswitch), SetStaticMesh(lswitch_on/off). lightRoot `runTrigger(0)` reaches `setActive(@isActive)` on
  every lamp, is gated by `@active`, and 1/2 force on/off. `flick` schedules Delays with linkages 88 and 1092 and
  settles with every lamp back on. The full chain (switch, root, two real ceilingLamps, a real ambientLight) presses
  through to SetVisibility, SetMaterial(inst_lightInt_on/off) and the rect lights, with no latent scheduled.
  `powerChanged(light=false)` through the bound delegate turns both lamps off with a spark. 0 faults, 0 Accessed None,
  0 unbound natives.

**Plan corrections found in M2:**

- A placed actor's construction script does **not** run in a cooked game. Its results are saved in the map
  (`lights_keys`, `objects_keys`, `BlueprintCreatedComponents` are in untitled_1's exports). M4 seeds vars from the map
  and runs UCS only for runtime-spawned actors (section 3.4 changed).
- mainGamemode's start sequence calls `getKey` on every `int_objects` actor (fills `keyObj_key`/`keyObj_obj`), then
  `processKeys` on every one, then `intComs_gamemodePostKeys` (census of mainGamemode reaches all three; that no save
  check sits on the path is inferred). The KGamemode bridge must do the same, and `getObjectFromKey` must be a real
  lookup in those two arrays (the test bridge is 4 lines).
- lightRoot `processKeys` appends to `@lights` without clearing it (VotV keeps duplicate lamps; harmless), then
  `loadAft` waits 0.2 s and sets `@isActive = @buffIsActive`. The CDO has `buffIsActive = false` and no placed root
  overrides it, so **base lights start off on a fresh map** (inferred, check in M5). The hand port starts them on.
- `bp-callers` and the census show which calls are dynamic. Static BP-library calls (`Default__lib_C.getMainGamemode`)
  are `LocalVirtualFunction` inside a Context, and Local* calls run on the context object, not on self.

**Open questions answered (section 8):**

1. `triggerBase_C`: UCS destroys `@routes` components (an editor-only branch rebuilds them, `genObj`). BeginPlay sets
   `@gamemode = lib_C.getMainGamemode(self)` (plus `genObj` only `WithEditor`). It implements `getKey`:
   `lib_C.assignKey(@key, self)`, which generates a 22-character key when `@key` is None and registers the actor in
   `gamemode.keyObj_key/keyObj_obj`. Its default `runTrigger` runs `runAll` and `fireTrigger` (route particles only when
   `@debugView`).
2. untitled_1 has 15 placed lightswitches, 15 lightRoots, 10 ceilingLamps and 13 ambientLights (plus 27-29 child-actor
   templates per class). The 15 roots' `@lights` hold 19 lamps: ceilingLamp_C 10, lightOut_ceil_C 5,
   ceilingLamp_hanging_C 2, lightOut_floor_C 1, lightOut_wall_C 1. All four other classes are ceilingLamp_C children:
   hanging overrides nothing, the lightOut ones override only `setVis` (inst_lightExt materials, no audio). `@ambs`
   holds 13 ambientLight_C. ambientLight_C is interpretable (census clean).
3. `flick`: only `ticker_flickerer_C` (spawned by mainGamemode at ug@49036). Every 30-60 s it rolls
   `(1 - min)^3 + 0.02`, where `min` comes from the generators' `@cycle`, and calls `flick()` on every
   trigger_lightRoot_C. `blink`: the UFO event actors (ufoAbducter, ufoDropper, ufoAlienDropper, ufo_trifo) call
   `blink(weight)` on every lamp in `gamemode.@allCeilingLights` (and `@allLampPosts`); lampBlinker_C blinks its own
   `@lamps`, another lamp class. Neither runs in the PoC; `votv_kismet_flick` stays the M3 debug hook, and a
   flickerer bridge is a later step.
4. `processKeys` runs on a fresh map too (see the corrections above), so `getObjectFromKey` needs the real registry.
5. lightswitch `actionOptionIndex` ignores the action index and goes straight to `use()`.

### M1+M2 review · 2026-12-03 · fixed

- Reader re-checked: `kismet-check` 23,488/23,488 + 172/172, 0 invariant failures; lightswitch ubergraph statement
  offsets equal UAssetAPI's `offsets.json`. Clean rewrite (no CUE4Parse code), so no Apache NOTICE is needed.
  `DoubleConst` now reads with `BitConverter.ToDouble` (the ByteReader API set; no pak function uses it).
- VM fixes: `StructMemberContext` on vectors, rotators, colors and transforms (`float[]`; the pak has 668 X/Y/Z member sites,
  which read as None before; int[] IntPoint/IntVector still do); `Vector2D`/`LinearColor`/`Quat` `StructConst` build `float[]` like `Default` and PropertyReader;
  Blueprint casts walk the native parents (`Cast<Actor>` on a Character BP failed); `AddMulticastDelegate` keeps an
  existing binding's position (UE `AddUnique`); `K2_SetTimerDelegate` replaces the delegate's running timer, a time
  of 0 or less only clears it, and the initial start delay is applied; a latent cleared by an earlier callback in the
  same `Advance` no longer fires; an exception now faults the instance whose bytecode was running (before: the outer
  entry's target, so a broken lamp disabled the switch) and calls into a faulted instance are skipped everywhere;
  parameter lists are cached per function.
- `kismet-test`: 30 checks pass (4 new: vector members, timer replacement, native cast chain, fault attribution).
  Census of the five targets unchanged (CLEAN). Both mount builds compile.

### M3 · 2026-12-03 · s&box host runtime: done (build only)

- `votv/Code/Components/VotvBlueprintActor.cs`: the networked component. `ClassPath`, `ActorName`, and the
  host-only `MapPackage`/`Export` (placed properties) plus `Targets` (SCS variable to GameObject) and `LightIntensity`
  (authored UE intensity per light variable) are left for M4 to fill. It implements `IPressable`: `Press` sends
  `[Rpc.Host] RequestUse(option)`. The host checks `CallerNear(200)` and an option of 0-15, then runs
  `VotvKismet.Use`. `[Rpc.Broadcast(HostOnly)] Fx(kind, path, pos, volume, pitch)` is skipped for the first second
  after build. Both RPCs have the trusted `__rpc_Wrapper` block, and the class has the `IUpdateSubscriber` partial.
- **Effects use the plan's fallback:** `[Sync(FromHost | Poll)] string Effects`, made of sorted `key=value` lines.
  `NetDictionary` is not used in this repo and nobody has run it in the trusted DLL. A Poll'd string is the
  mechanism the hand ports already use, and when the string changes the engine sees it, so no revision counter is
  needed. Every peer, including the host, splits the blob and applies only the keys that changed:
  - `<var>.mesh`: `ModelRenderer.Model`;
  - `<var>.mat<i>`: a material override on slot i;
  - `<var>.vis`: the target's `Enabled`; on the actor's own object only its renderers are toggled;
  - `<var>.int`: `Light.Intensity` as built, times value / authored;
  - `<var>.rad`: point or spot `Radius`;
  - `@hidden`: all targets;
  - `@tooltip`: read by `GetTooltip`/`CanPress`. An empty tooltip means not usable, matching VotV when `lookAt`
    returns false.
- `votv/Code/Components/VotvKismetShims.cs`, `VotvKismet` (host only, one VM per scene):
  - **First host frame:** spawns every `VotvBlueprintActor`'s class. It seeds vars from the placed export, resolving
    ObjectRefs to other placed actors' instances through a new optional `KismetVm.Resolve(pkg, v, local)` lookup.
    Then it sets the SCS component vars to `KComponent`s and runs `ReceiveBeginPlay`, `intComs_gamemodeBeginPlay`,
    `getKey`, `processKeys` and `intComs_gamemodePostKeys` on all.
  - **Later frames:** `Advance(Time.Delta)`.
  - **Engine shims:** every `EngineKeys` entry. They write effects or send Fx, and `K2_GetComponentLocation` reads the
    bound target. Logged no-ops: `NoopKeys`, the rect light size and `K2_SetRelativeLocation`.
  - **Bridges:** `lib_C.getMainGamemode` returns a gamemode object with `keyObj_*`, `allCeilingLights`,
    `allLampPosts`, `powerChanged` (bound, not fired until M6) and `getObjectFromKey`. `lib_C.getMainPlayer`,
    `GetPlayerCharacter` and `GetPlayerPawn` return the player: during a use event, the one who used the actor;
    otherwise the player nearest the actor.
  - **Use:** calls `getActionOptions` and sends `options_enum[option]` as the `actionOptionIndex` action. This is the
    enum value, not the index, which is how `mainPlayer.useSelectedAction` sends it; the lightswitch offers `[4]`.
    After every use or fire, `lookAt` is re-evaluated on all actors.
- Console:
  - `votv_kismet [status | off | class...]`: status shows instances per class, faulted, Accessed None, unbound keys,
    pending latents, effects without a target, VM ms/frame and trace. A new set applies at the next map load. The
    map cache is evicted on scene unload already, so no explicit `Evict` is needed.
  - `votv_kismet_trace [on|off]`.
  - `votv_kismet_fire <actor|class|all> <event>`, e.g. `trigger_lightRoot_C flick`; this replaces `_flick`.
  - `votv_kismet_use <actor>`.
  - `votv_kismet_census <pak path>`.
- `kismet-test` passes 31/31; the new check confirms that lightswitch `getActionOptions` gives `[4]`. Trusted build:
  0 warnings, 0 errors. Editor-style build: 0 errors, with the existing `installLogged` warning.
- **Not done or limited:**
  - Nothing builds a `VotvBlueprintActor` yet. That is M4, and so nothing has run in s&box.
  - VotV's 2D sounds play 2D only for peers within 400 units of the actor.
  - Actors spawned after the first host frame are not started.
  - The opt-in set is per peer, not host-dictated.
  - `IKismetCallable` (references to hand-port actors) is left for M4. Those references resolve to a `KAsset` for now.

### M4 · 2026-12-03 · map seam: done (build and headless only)

- **Default changed:** the PoC chain is now on by default (`KCensus.DefaultClasses` = lightswitch_C,
  trigger_lightRoot_C, ceilingLamp_C), wherever preflight passes. `votv_kismet off` plus a map reload brings back every
  hand port for comparison; `votv_kismet on` restores the default; a class list sets it. A named class covers its
  Blueprint subclasses, so the roots' lightOut_ceil/floor/wall_C and ceilingLamp_hanging_C lamps follow ceilingLamp_C.
- **Host decides:** the host publishes its set as lobby data (`Networking.SetData("votv_kismet", csv)`, "off" when
  empty) from `votv_kismet` and about once a second from `VotvPlayerSystem.OnUpdate`. A client builds with
  `Networking.GetData` (default set if absent) and cannot change it. Not verified live that the data reaches a joining
  client before its scene builds (M6 duo run).
- `WorldReader`: `WorldData.Blueprints` holds every placed Blueprint actor (outer Level, not `_GEN_VARIABLE_` child-actor
  templates): name, class, class pak path, export index, transform, and `Refs` (level actors named by its top-level
  object and object-array properties). `WorldData.Light.Authored` keeps the raw `Intensity` for SetIntensity ratios.
- **Preflight** (`KCensus.Plan`, engine-free, same on every peer): loads the named classes and the classes their actors
  reference, keeps those whose chain contains a named class, runs `RunSet` over them, and logs one line per failing
  class (`[kismet] door_C: preflight failed, missing Actor.GetActorRightVector, ...; hand port kept`). Fallback spreads
  along `Refs` both ways, so a switch, its root and their lamps fall back together. References to actors outside the
  set (the roots' ambientLight_C fills, which the mount does not build) are logged once and stay inert.
- `VotvMap`: `VotvKismet.Preflight` runs right after `LoadWorld` and fills `WorldData.Interpreted`, which
  `CellPlan.Plan` excludes from merged cells. Translated lamps get light holders and no `VotvToggleProp`; a translated
  switch keeps its plate, network mode and collider but gets no `VotvLightSwitch`. `BuildBlueprints` (after
  `BuildInteractives`) adds a `VotvBlueprintActor` on the actor's main object (plate, lamp mesh) or a new object under
  "Blueprints" (roots), and binds SCS variables: meshes by `actor|component`, light components to the first holder.
- `VotvBlueprintActor`: bindings and the seed source are now `[Property]`s that survive the scene serialize/reload
  (`MapPath`, `Export`, parallel `TargetVars`/`TargetObjects`/`TargetIntensity`). The host reads the placed properties
  from `VotvMount.LoadWorld(MapPath).Package`.
- **Checks:** `probe bp-plan VotV/Content/maps/untitled_1` (new): 4,759 placed Blueprint actors; 49 translated
  (15 lightswitch_C, 15 trigger_lightRoot_C, 10 ceilingLamp_C, 5 lightOut_ceil_C, 2 ceilingLamp_hanging_C,
  1 lightOut_floor_C, 1 lightOut_wall_C), 0 fallbacks. Adding `door_C` logs its missing list and leaves the 49 alone.
  `kismet-test` 32/32 (new: an unreadable root drops its switch and lamp, the other room still translates). Trusted
  build 0 warnings 0 errors; editor-style 0 errors (the existing `installLogged` warning). With an empty set the plan
  is empty and every changed branch is a no-op, so the scene matches the old one by construction (not diffed live).
- **Not done or limited** (M5 checks these live):
  - Nothing ran in s&box yet.
  - While translated, the switch state is not saved (`VotvSave.World` reads `VotvLightSwitch`), and base power
    (`VotvReceiver.RefreshPower`) no longer darkens the lamp panels (it still turns the lights off through the
    `votv-base-light` objects). `KGamemode.powerChanged` is M6.
  - lightRoot `loadAft` sets `@isActive = @buffIsActive` (false in the CDO), so the base may start dark on a fresh map
    with the default set (M2 note; check in M5).
  - A light variable binds the actor's first holder; refs inside structs are not followed by preflight.

### M3+M4 review · 2026-12-03 · fixed

- Checked: clients never run the VM (Tick, Use, Fire and the shims are host-gated; clients only decode for preflight);
  effects reach late joiners through the synced blob; `RequestUse` keeps `CallerNear(200)` and the 0-15 option range;
  trusted wrappers match the VotvLightSwitch/VotvExplosive pattern; with an empty set every changed map branch is the
  old code; `bp-plan` still translates 49 actors with 0 fallbacks; kismet-test 32/32.
- **Map reload:** VotV maps load through `MapInstance` into the same `Scene`, so the old "new scene" check never fired
  and a reloaded map's actors were never started (the `votv_kismet off`/`on` + reload workflow). `VotvBlueprintActor.OnDestroy`
  now calls `VotvKismet.Forget`: the instance is faulted, its Delays and timers are dropped (`KismetVm.Forget`), and when
  none is left the runtime lets go of the scene and VM, so the next map starts afresh.
- **Late joiners:** the host published the *pending* set right away, so a client joining after `votv_kismet off` but
  before the host reloaded built a different scene. The host now publishes the set its live map was built with
  (recorded in `Preflight`, published there and once a second).
- `RequestUse` also needs the host's own `lookAt` tooltip to be non-empty (a client could press a switch VotV says is
  not usable). `_born` resets in `OnStart` as in VotvLightSwitch. A translated switch's `VotvBlueprintActor` always goes
  on the pressable plate (`_owners[name] = plate`, was `TryAdd`). `ReadBlueprint` runs last in the per-export `try`, so a
  bad Blueprint export cannot skip `ReadMachinePart`/`ReadDroneSpline`.
- Still open (unchanged, M5/M6): a root that references an untranslated *lamp* class would leave that lamp's holder
  undriven (none on untitled_1); `WorldData.Interpreted` only matters for mergeable meshes, and no PoC mesh is mergeable.

### M5 · 2026-12-03 · live single-player test and parity diff: done

Two private untitled_1 sessions, worktree DLL built into `build/votv`: session 1 with the default set (VM), session 2
started with `votv_kismet off` before the map load (hand ports). Scripts, logs, JSON and screenshots are in the
gitignored `build/verification/kismet-poc/` (`kp.cs` probe, `parity-diff.py`, `parity-{kismet,hand}.json`,
`parity-diff.txt`, `sbox-session{1,2}.log`, `{kismet,hand}-lobby1-{before,after}.png`). Each session was torn down with
closegame (lobbies 1 then 0) and `quit`, and the pid exited. The master DLL was rebuilt afterwards.

- **Preflight log:** `[kismet] translating 10 ceilingLamp_C, 2 ceilingLamp_hanging_C, 5 lightOut_ceil_C, 1 lightOut_floor_C,
  1 lightOut_wall_C, 15 lightswitch_C, 15 trigger_lightRoot_C`, 0 fallbacks, and one line saying the roots reference
  untranslated `ambientLight_C`. The first host frame logs `started` with the same 49. `votv_kismet status`: faulted 0,
  accessed none 0, effects without a target 0, pending latents 0. The only unbound call is `ambientLight_C.setActive`
  (the 13 ambient fills; the mount does not build them, the same as the hand port).
- **Press (lobby, `lightswitch4` to `trigger_lightRoot_lobby1` to ceilingLamp8 and 7), through `IPressable.Press`:**
  tooltip "Toggle lights" from `lookAt`. The trace is `actionOptionIndex(4)`, `use`, `runTrigger(lightswitch4, 0)`,
  `updLig`, `setActive(true)` x4 (VotV's duplicated `@lights`), `SetVisibility`, `SetMaterial(0, inst_lightInt_on)`,
  `PlaySound2D(lightswitch)`, `SetStaticMesh(lswitch_on)`. The plate goes to lswitch_on, both holders turn on and slot 0
  goes to inst_lightint_on. Light radius (394/591) and intensity match the hand port. The screenshots
  `kismet-lobby1-after.png` and `hand-lobby1-before.png` (both lit) look the same.
- **Flick** (`votv_kismet_fire trigger_lightRoot_lobby1 flick`, holders sampled every frame for 4 s): 1-2 off pulses of
  about 20-110 ms, then the lights settle on, in 5 of 6 runs. In the other run the single pulse lasted only one frame and
  the sampler missed it, but the trace shows it. Delays run 0.02-0.1 s. A Delay set from the console resumes after the
  next full frame delta, so it can be up to one frame early, which matches UE's latent tick.
- **Parity table** (all 15 switches; press, state, press, state, in each mode; `Light.Enabled` is left out of the diff
  because `VotvLightCuller` sets it from player distance):

  | Switches | Rooms | VM vs hand port | Notes |
  |---|---|---|---|
  | 8 (lightswitch10_30, 4, 5_15, 6_2, 7_21, 8_24, _5, vending) | interior lamps (inst_lightInt) | **identical** in both the on and off states | plate mesh, holder on/off, light radius and intensity, lamp slot material |
  | 7 (lightswitch11_33, 12_36, 13_39, 14_42, 15_2, 2_8, 9_27) | lightOut_ceil/floor/wall lamps (inst_lightExt) | off: identical. on: the VM sets `inst_lightext_on`, the hand port leaves `inst_lightext_off` | **The gap is in the hand port.** VotV's lightOut `setVis` swaps inst_lightExt, and `VotvLightSwitch` only swaps inst_lightInt slots. Not fixed, because the hand port is the fallback. |
  | all 15 | | initial state: VM off, hand port on | documented difference. VotV's mainGamemode BeginPlay sequence calls `processKeys` on every int_objects actor with no save check, and lightRoot `processKeys` then `loadAft` sets `@isActive = @buffIsActive` (CDO false), so **base lights start off on a fresh map**, as the bytecode says. The hand port hard-codes on. |
  | all 15 | | click: VM 2D `/Game/audio/effects/lightswitch` (peers within 400 in), hand port positional, same asset | documented difference. Playback was seen in the trace only, not heard. |
  | all 15 | | tooltip: VM "Toggle lights" (lookAt), hand port "Light switch / Turn the lights off" | expected |

  Each switch toggles and comes back in both modes. In both modes 107 VotvToggleProps were built. Scene objects
  (counting disabled ones): 11,111 with the VM, 11,087 with hand ports; about 16 of the difference are the new "Blueprints"
  root objects for the 15 roots (not diffed further).
- **Frame time:** the VM costs 0.002-0.003 ms/frame (`votv_kismet status`, smoothed). Whole frames at the lobby: about
  10.9 ms average (VM, most base lights off) against about 15.0 ms (hand port, all base lights on). The difference is
  the lit lights, not the VM, so this is not a VM comparison.
- **Errors:** 0 exceptions and 0 `[kismet]` warnings in either session's log. The only errors are the known
  pre-existing missing cell files (`cells/9_10` and the others).
- **Product bug fixed:** `votv_kismet off` plus a map reload did **not** apply in the same session. s&box's
  `SceneLoader` keeps the built `SceneFile` and reuses it on a reload, so `BuildScene` (and preflight) does not run
  again, and nothing public invalidates it (`ResourceLoader.InvalidateCachedResult` is internal). The M3 note that
  "the map cache is evicted on scene unload" covers the mount's parsed `WorldData` only. The reload did confirm the
  M3+M4 restart fix: the reused scene restarted all 49 actors with a fresh VM. `votv_kismet` now says the set applies
  when the map is next built (restart s&box), with a `shortcut:` comment. The next launch printed the new message.
  Published-set logic is unaffected: it publishes the set the live map was built with.
- **Plan criteria:** 1 (0 decode faults, 0 fallbacks), 2, 3 (the press itself; flicker-free), 4, 5 (diff shows only the
  documented differences plus the lightOut hand-port gap), 7 and 8 (unchanged since M4) hold. For 6, the hand ports
  come back with identical behaviour after a **restart** with `votv_kismet off`, not after a same-session reload.
- **Still open:** switch save state and base-power darkening while translated (M6 `powerChanged`); `ambientLight_C` fills
  are neither built nor driven; the 2D click distance rule; client and late-join (M6 duo run).

### M6 · 2026-12-03 · duo run and powerChanged: done

Two sessions, each a private untitled_1 host (`kp-launch.sh`, the cycle.sh copy without its rebuild) plus a `-joinlocal`
client (the `scratchpad/duo.sh` launch), worktree DLL built into `build/votv`. The driver is `kd.sh`
(`client-up | step | run | con | down`), the probe is `kd.cs` (one signature line per switch: plate | holders | lamp
slot 0 | tooltip). Evidence is in the gitignored `build/verification/kismet-poc/` (`late-*.json`, `client-press-*.json`,
`after-press-*.json`, `flick-{host,client}-*.json`, `power-*`, `s2-*`, `rejoin-*`, `far-press.json`, `duo-*-session*.log`).
Every instance was torn down with closegame (host lobbies 1 then 0, clients 0 then 0) and `quit`, and each pid exited.
The master DLL was rebuilt afterwards.

- **The host runs the VM, the client does not:** host status lists 49 instances, `Vm` set. Client: 49
  `VotvBlueprintActor`s, all proxies, `Vm` null, 0 instances, status "client (the host runs the VM)". The client's own
  preflight logged the same `translating ...` line: the host's lobby data reached it before its scene built.
- **Late join:** the host pressed lightswitch4 (interior) and lightswitch11_33 (lightOut) before any client existed. The
  client joined and all 15 switch lines matched the host's, both pressed rooms lit. A second client joined after a
  blackout (plates on, lamps dark, a state a fresh build never has) and also matched on all 15.
- **Client press:** `IPressable.Press` on the client (player moved next to the switch) changed the switch on both peers
  within about 50-150 ms (lightswitch5_15 on, lightswitch4 off, then on). All 15 lines matched afterwards. A press from
  583 units away returned true locally, but the host's `CallerNear(200)` dropped it and nothing changed.
- **Flick reaches the client:** `votv_kismet_fire trigger_lightRoot_lobby1 flick` on the host, with both peers sampling
  the holders every frame. In 5 of 5 runs the client saw the same off pulse as the host (host 47-66 ms, client 45-62 ms,
  0-35 ms later). In an earlier run fired from inside a `run_csharp` script, the client saw three pulses. In two more
  runs of that kind nothing changed; the host was not sampled then, so it is unknown whether the host pulsed (the
  console-fired runs were the clean test).
- **powerChanged:** `VotvKismet.PowerChanged(breakers)` fires the gamemode bridge's `powerChanged` multicast from
  `VotvReceiver` whenever the light breaker flips (host only). It fires once more after the lamps have bound the
  multicast, if the base is already dark; the lamps bind after BeginPlay's Delay(0). The lamps then run their own
  `@hasPower = light`, `solar()`, `off()`: a random 0-1 s Delay, then `isActive` false, `setVis`, and a spark sound.
  Live on both peers: power off turns every lit translated lamp dark (holder off, inst_lightint_off or inst_lightext_off),
  and the plates stay `lswitch_on`. Power back on leaves them dark, as VotV's bytecode does (only `@hasPower` changes).
  The switch must then be flipped off and on again; the client did that and the room lit on both peers.
- **Product bug fixed (pre-existing, also on master):** `VotvReceiver` toggled `Scene.GetAllObjects(true)` objects tagged
  `votv-base-light`. That skips disabled objects, so after a blackout the base lamps never came back (33 of 35 tagged
  objects still off with power on). s&box tags are inherited, so the loop also hit every switch's "Switched" holder.
  That was the light switch's own state, and the old loop disabled it on power loss. It now walks disabled objects
  too and only the objects that carry the tag themselves (18 on untitled_1). Session 2: 18/18 off on power loss,
  0/18 off after power returns, and the switch holders are left to the switch or the VM.
- **Errors:** 0 exceptions and 0 `[kismet]` warnings in all five session logs. VM cost 0.002-0.09 ms/frame (the peak is
  the power-off frame).
- **Plan criterion 9 holds:** a client press changes the lights on both peers, and a late joiner sees the current state.
  Its join plays no click, because `Fx` goes only to peers connected at the time.
- **Not done or limited:**
  - The switch state is still not saved while translated (`VotvSave.World` reads `VotvLightSwitch`).
  - `powerChanged` fires only when the light breaker flips (a `shortcut:` in `PowerChanged`).
  - A client that disconnects keeps the stale scene, and with networking inactive it counts as the host, so its VM
    starts (seen at teardown). That matches the repo's other `IsHost` gates.
  - The hand-port side of the receiver fix (switched rooms come back after a blackout) follows from the code. It was
    not run with `votv_kismet off`.
  - Only a loopback `-joinlocal` join was tested, not a Steam join from another machine.

### Coverage analysis · 2026-12-03 · done (analysis only, no product code)

- New probe command `bp-cover [--bridge a,b] <umap>`: one TSV row per placed Blueprint class with its placement count,
  chain, the census over the standard entries (what preflight gates on) and the census over **every** function in the
  chain except the construction script, which placed actors do not run. It also prints the engine-driven entries the
  runtime would have to dispatch itself (timelines, component-bound events, `Receive*` events, timers). `--bridge` is a
  what-if that counts extra keys as bridged for one run. Output is gitignored scratch, not committed.
- Run on untitled_1 with the current shims, plus the what-if bridges named below. 4,759 placed actors fall into 506
  classes. **32 classes (229 placed) are fully clean today.** Preflight passes 59 classes (396 placed), but 33 of those
  (190 placed) still reach missing calls through other entries. Most of those calls are on VotV's own save path
  (`triggerBase_C.getTriggerData` needs `Actor.GetTransform` and `GameplayStatics.GetObjectClass`).
- Engine-driven features across the placed classes: timelines in 43 classes (211 placed), component-bound
  overlap/hit events in 105 classes (827 placed), `ReceiveTick` in 172 classes (1,025 placed), `MoveComponentTo` in
  2. None of these is dispatched today. Example: `lampPost_C` x75 is census-clean but ticks.
- Census bugs found, not fixed (product code is out of scope here; both are the first item in batch 1):
  - `GameplayStatics.GetPlayerPawn` and `GetPlayerCharacter` are registered by the host shims
    (`VotvKismetShims.cs:325`) but are in no key list, so the census reports them missing.
  - `SceneComponent.K2_SetRelativeLocation` is listed in `EngineKeys` (counted as supported) but the host shim is a
    logged no-op.
- The UMG blocker is mostly one helper. `lib_C.addHint` (a hint popup) accounts for `WidgetBlueprintLibrary.Create` and
  `PanelWidget.AddChild` in 157 of the 172 classes that call them. With `addHint` bridged, only 15 classes (18 placed)
  still need real UMG.
- mainGamemode spawns about 40 classes at run time (tickers, event masters). `bp-census` of the tickers:
  - `ticker_foodSleeper_C` and `ticker_roachSummoner_C` are clean;
  - `ticker_flickerer_C` (the `flick` driver for light roots, M2 question 3) needs only `SetActorTickInterval` and
    `GetAllActorsOfClass`;
  - `ticker_dishUncalib_C` and `ticker_serverBreaker_C` need 3 keys each;
  - `ticker_disher_C` needs 4 keys, `ticker_tick_C` 5;
  - most of the rest need deferred spawn plus navmesh projection (AI, deferred).
- Plan and numbers: [Coverage plan](#coverage-plan).

### B1 · 2026-12-03 · doors: transforms, vector math, timelines, collision, audio, overlaps, narrow spawn: done (build and headless only)

Nothing new is opted in: the default set is still the PoC chain. `votv_kismet door_C triggerBase_C ...` plus a restart
runs the new classes; that was not run in s&box.

- **Census, untitled_1 (`bp-cover`, full census without the construction script):** 32 classes / 229 placed clean
  before, **57 / 397 after** (4.8% to 8.3% of the 4,759 placed Blueprint actors). Newly clean are exactly the plan's 25
  classes / 168 placed: door_C 22, door_pryable_C 4, triggerBase_C 23, trigger_TBoxActivator_C 19, trigger_forceObject_C
  8, rockcandle_C 8, trigger_delay_C 4, trigger_notif/achievement/breakDish_C 3 each, triggerTimer_C 2,
  trigger_spawnFollowingArir_C 2, campfire_C, wallunit_console_C, trigger_solarBoom_C, trigger_fakeLmaos_C,
  trigger_bedEvent_C, and the PoC chain (lightswitch 15, lightRoot 15, ceilingLamp 10, lightOut_* 7, ceilingLamp_hanging
  2, ambientLight 13) including its `getTriggerData` save path. **Whole pak (`bp-census --all`, own callees):** core +
  planned 287 of 1,505 scripted classes (19.1%) before, **332 (22.1%)** after; all 2,473 classes still load (timeline
  and binding parsing included).
- **Preflight** (`bp-plan`): default set unchanged (49 actors, 0 fallbacks). With `door_C triggerBase_C ambientLight_C
  rockcandle_C campfire_C wallunit_console_C` added it translates 129 actors, including 19 door_C; 6 trigger classes
  fail on calls of later batches and 21 linked actors keep their hand ports. Preflight now skips the construction script
  of placed actors (`KCensus.Run(placed: true)`), which never runs for them (M2); spawned classes keep it.
- **Pure shims (KismetLib):** `Add/Subtract_VectorVector`, `Multiply_VectorFloat`, `Dot_VectorVector`, `Normal`
  (GetSafeNormal), `VSize`, `Vector_Distance`, `VLerp`, `VInterpTo`, `Ease` (all 14 EEasingFunc), `BreakRotator`,
  `MakeTransform`, `SelectFloat`; `Actor.GetTransform/K2_GetActorLocation/K2_GetActorRotation/GetActorRightVector` read
  a new `KObject.Pose` (UE FTransform): the placed actor's matrix (`VotvBlueprintActor.ActorMatrix`), a player's live
  position, the camera's eye; `GetObjectClass` returns a `KClassOf`, and `MetaCast` now checks the class (door_C's
  `cast<Pawn>/cast<prop_C>(GetObjectClass(OtherActor))`); `SetNamePropertyByName` (declared name properties only).
- **Timeline runtime (`KismetTimeline.cs`):** `TimelineTemplate` float and event tracks with their CurveFloat keys
  (`RichCurveData`, cubic Hermite), length and LengthMode, loop, direction property, Update/Finished/event functions.
  `Play`, `PlayFromStart`, `Reverse`, `SetNewTime`. Order per tick: the actor's latents, then its timelines (UE ticks an
  actor's latent actions in its own tick, components after). `SetPlaybackPosition` writes direction and tracks, fires
  the event keys crossed, then Update; Finished after the end. **SetNewTime fires Update, not events or Finished**, and
  PlayFromStart runs Update at once. Both are recalled UE 4.27 behaviour (`FTimeline::SetPlaybackPosition`), not
  checked against the engine: the event boundaries are (old, new] forward and [new, old) in reverse (`// shortcut:`).
  Weighted tangents are not in any door curve and are evaluated unweighted; vector and colour tracks are not run and
  the census reports them as `TimelineVectorTrack` (blocks preflight).
- **Overlaps:** `BpClass.Bindings` from `ComponentDelegateBinding`; `KismetVm.Overlap(inst, component, other, begin)`
  runs the bound functions. The census adds timeline and bound functions as entries and reports any bound delegate
  other than Begin/EndOverlap as missing (`bound <class>.<component>.<delegate>`). Host: `VotvBlueprintActor.Sense`
  (~10 Hz) tests players (chest point, grown 16 in as VotvDoor does) and hand-port props (`FindInPhysics`, every
  `VotvPropMeta` counts as a `prop_C`) against each overlap-bound shape's box; a sensor with `.col=0` ends its overlaps.
  Actors already inside at start get their begin overlap, as UE does when a component registers.
- **Component effects:** `<var>.pos` (K2_SetRelativeLocation; the VM keeps `@RelativeLocation`, seeded from the map),
  `<var>.col` (SetCollisionEnabled; 0 turns the target's colliders off, 1-3 on), `<var>.snd` (AudioComponent Play,
  Activate, Deactivate, SetActive: a play serial or "0"; loops keep playing and a late joiner starts the loops it finds
  on, one-shots that already played are skipped). The map seam reads each placed Blueprint's components
  (`WorldData.Part`: class, world matrix, attach parent, RelativeLocation, shape extent, blocking, sound) and, on an
  actor's own object (doors, new "Blueprints" objects), builds a pivot per scene component and re-hangs the parts as
  Unreal attaches them, so moving `door_L_root` carries the leaf. Blocking shapes that bind no overlap become solid
  boxes there (only door_C `coll` on untitled_1). Reading parts costs about 0.24 s per untitled_1 load (bp-plan 1.46 to
  1.70 s).
- **Narrow spawn:** `BeginDeferredActorSpawnFromClass` makes an unstarted instance at the transform; `FinishSpawningActor`
  hands it to `VotvKismet.Spawn`: a `prop_C` goes to the hand-port item spawner by its `@name` (door_C's `fakeGray_0`;
  counted unbound when the catalog does not know the id); a census-clean class (`esparkEffect_C`) runs as a VM-only
  actor (construction script, BeginPlay; its sounds go out through the spawner; its component effects are dropped);
  anything else is counted as `unbound spawn <class>` in `votv_kismet status`. The census lists literal targets as kind
  `spawn`.
- **Bridges and no-ops:** `GetPlayerCameraManager` (the acting player during a use, else the nearest; UE means player 0),
  `GetPlayerPawn/Character` now in the key lists, `lib_C.addHint` (a toast for the player the bytecode means, Fx kind 2),
  `mainPlayer_C.punch` (counted in `unbound`, not run: the host cannot ragdoll a client's player yet; door_C passes damage
  0), `NavModifierComponent.SetAreaClass` (documented no-op: the mount's NPCs read VotvDoor, not navmesh costs). Child
  actors get an unstarted instance (`@navmod.@ChildActor`, so door_C's `cast<navModifierBox_C>` works). The gamemode
  bridge carries `@usesp_calc/downl/coords/play/light` from the receiver's breakers (door_C closes only while
  `usesp_light`; in a blackout its doors stay open and locked ones can be used, as VotV does).
- **VotvDoor facade:** a translated door keeps its `VotvDoor`, with `Translated` set. The host mirrors `@isOpened`,
  `@active`, `@jammed` into IsOpen, Unlocked, Jammed; a reader's write to Unlocked (VotvSave restore, keypads) goes to
  `runTrigger` 3/2; `HostSetUnlocked(true)` (Arirals, Kerfurs, keypads) is runTrigger(3) then `doorOpen(false)`; a press
  is the Blueprint's use; a crowbar pry keeps the hand-port cadence and snap stress and ends in
  `door_pryable_C.crowbarOpen`. The Blueprint moves the leaves and plays the door sounds.
- **Checks:** kismet-test 61/61 (29 new: every pure shim, rotator/quat/matrix round trips, the cubic Timeline_0 sample
  against a hand Bezier, door_C templates and bindings, child actor, use opens with `move` (EaseIn halfway, roots at
  +/-openDoor), Finished then doorImpact's Timeline_0, sensor overlaps by class, autoclose after RetriggerableDelay(5)
  once the sensor empties, Reverse back to the frame, `setTime(true)` via SetNewTime, openJammed jam1/jam2 once each,
  the alienated fakeGray spawn, door_pryable `crowbarOpen`, placed-vs-spawned census). Trusted build 0 warnings 0
  errors; editor-style 0 errors (the existing `installLogged` warning).
- **Bytecode facts found:** door_C opens on use, not by proximity: the sensor only keeps an open door open
  (`checkSensor` re-arms RetriggerableDelay(5) while `@sensorOverlaps` is non-empty). The hand port's proximity opening
  is a difference. The alienated fake gray spawns on the far side of the door from the camera (`SelectFloat(-50, 50,
  dot > 0)`).
- **Not done or limited:**
  - Not run in s&box; no class is opted in by default.
  - A moving leaf rewrites `<var>.pos` in the blob every host frame for 0.8 s; the upgrade is to sync the timeline start
    and evaluate the curve on clients.
  - Clients get collider changes a sync late, so one can briefly walk through a closing door; sweep is ignored.
  - Overlaps: 10 Hz, players and hand-port props only (not other translated actors), every shape tested as its box.
  - Audio components with `bAutoActivate` do not start by themselves (ceilingLamp_C's hum, the hand port has none either).
  - Subclasses still follow a named class only through references (`door_pryable_C` must be named).
  - The switch state is still not saved while translated; `getTriggerData` now runs, VotvSave does not call it yet.

### B2 · 2026-12-03 · ticking actors, actor movement, runtime tickers: done (build and headless only)

Nothing new is opted in: the default set is still the PoC chain. `votv_kismet <classes>` plus a restart runs the new
classes, and naming a `ticker_*_C` class starts that ticker; none of it was run in s&box.

- **Census, untitled_1 (`bp-cover`, full census without the construction script):** 57 classes / 397 placed clean
  before, **71 / 478 after** (8.3% to 10.0% of the 4,759 placed Blueprint actors). Newly clean are exactly the plan's 14
  classes / 81 placed: wMannequinSpawn_C 29, easterEggSpawn_C 12, alarmLamp_C 11, fireExtHolder_C 10, burstWaterPipe_C 9,
  freezerAudioBox_C 2, lampBlinker_C, fprints_C, villageGates_C, trigger_bloodSkeleton/destroyByKeys/forestMoan/wispSwarm_C,
  triggerFallingSky_C. Standard entries only (what preflight gates on): 58 / 398 to 70 / 430. All 12 runtime tickers are
  census clean as spawned actors (10 were blocked). **Whole pak (`bp-census --all`):** 332 of 1,505 scripted classes
  (22.1%) to **384 (25.5%)**; all 2,473 classes still load.
- **Preflight** (`bp-plan`): the default set is unchanged (49 actors, 0 fallbacks). With the 15 B2 placed classes named
  (lampPost_C included) it translates 156 actors with 0 failures. The census now also enters `ReceiveEndPlay` and
  `ReceiveDestroyed`, which the runtime dispatches on destroy.
- **Ticks (KismetVm):** `KismetVm.BeginPlay` registers an actor and then runs ReceiveBeginPlay, as AActor::BeginPlay does.
  PrimaryActorTick is merged member by member from the CDO chain; a class can tick when it implements ReceiveTick (the
  Blueprint compiler sets bCanEverTick). An enabled tick runs on the next frame and then every TickInterval, with the
  time since its last tick. `SetActorTickEnabled` (only for a class that can tick), `IsActorTickEnabled`,
  `SetActorTickInterval` (reschedules a full interval from now) and `GetWorldDeltaSeconds` (the frame delta) are
  shims. Each frame runs ticks, then latents, then timelines. The recalled UE 4.27 behaviour (first tick on the next
  frame, reschedule on an interval change) is marked `// shortcut:`.
- **Actors in play:** `GetAllActorsOfClass` walks the begun actors in begin order: placed, then spawned. UE leaves the
  order unspecified, so bytecode that takes `[0]` may pick a different actor. Only VM actors are found, not hand-port
  ones. `K2_DestroyActor` runs ReceiveEndPlay(Destroyed) and then ReceiveDestroyed. It drops the actor's latents,
  timelines and tick, skips later calls and makes `IsValid` false. A scene actor is hidden and made inert on every peer
  through the synced `@destroyed` effect. Map objects are built by every peer, so it is not `GameObject.Destroy()`ed.
  A hand-port prop is destroyed on the host as a networked object.
- **Transforms:** `K2_SetActorTransform` sets the VM pose. A scene actor gets `@pos`/`@rot` (scale kept), and every peer
  moves the actor's object and the bound objects outside it by the change from the placed transform. A hand-port prop
  (fireExtHolder_C snapping an extinguisher) is moved on the host. `K2_GetComponentToWorld`, `GetForwardVector` and
  `GetScaledBoxExtent` read a component pose. On the host that is its bound object, or else its placed world matrix
  (`PartVars`/`PartWorld`, new on `VotvBlueprintActor`) carried with the actor. `K2_GetRootComponent` returns the SCS
  root of the base-most class. `K2_SetRelativeRotation` and `K2_AddRelativeRotation` keep `@RelativeRotation`; the add
  applies in the parent's space (Delta * Current), as USceneComponent::AddRelativeRotation does. On the host they become
  `<var>.rot` (the turn from the placed RelativeRotation, which the map seam now reads). An add made inside a per-frame
  ReceiveTick becomes `<var>.spin`, a rate in degrees per second that every peer applies each frame. That is the planned
  shortcut for alarmLamp_C, whose 11 lamps would otherwise rewrite the blob every frame. Component templates
  (`BpClass.Templates`) seed component vars (freezerAudioBox_C's `box_inner` BoxExtent); placed values win.
- **Pure shims (KismetLib):** `Array_Random` (an empty array gives -1 and None), `RandomPointInBoundingBox`,
  `RotateAngleAxis` (FVector::RotateAngleAxis on the safe-normal axis), `GetValidValue` (the value if the enum has it,
  else its max), `SetBool/SetStringPropertyByName`, and `VictoryFloatPlusEquals/MinusEquals` (edit the referenced float
  in place and return it through FloatOut).
- **Enums:** user enum values that PropertyReader gives as names (`enum_gamemode::NewEnumerator4`) now resolve to their
  byte through the imported enum asset's `UEnum::Names` (`KismetVm.EnumValues`). Before this, CDO and placed enum vars
  read as 0 in byte compares. An enum the package does not import falls back to NewEnumeratorN = N (`// shortcut:`).
- **Bridges:** `GetGameInstance` returns an unstarted mainGameInstance_C with its CDO values and `@gamemode` = 0, story,
  the only mode the mount plays (the CDO holds 4, sandbox). The gamemode bridge now also reads mainGamemode_C's class
  defaults for every var it does not set (empty `@allMannsSpawns`, `@difficulty`, ...). Object vars such as
  `@daynightCycle` and `@saveSlot` stay None, so a ticker reading through them counts Accessed None, as planned.
  `@generators` holds three generator_C proxies whose `@cycle` is the receiver's transformer charge, which
  ticker_flickerer_C reads. **Tickers:** at map start the gamemode bridge reads mainGamemode's literal `ticker_*`
  spawns from its bytecode (`KismetLib.GamemodeTickers`, 24 classes). It starts the ones named in the built opt-in set
  whose census is clean as VM-only actors: construction script, then BeginPlay. That happens before the gamemodeBeginPlay
  loop, as mainGamemode orders it, so ticker_flickerer_C fills `@roots` there. A ticker's own sounds are dropped (no scene
  object). Its spawns go through the B1 narrow spawn, so the fossilhound is an `unbound spawn`.
- **WasRecentlyRendered (engine key):** a host has no single view, so it is approximated as some player's eye within
  100 m facing the actor (a 100° cone), with occlusion ignored. An actor behind a wall counts as seen, so the mannequin
  spawners err toward not spawning (`// shortcut:`).
- `votv_kismet status` also shows ticking actors, destroyed actors and the VM-only spawns by class.
- **Checks:** kismet-test 80/80 (19 new). Pure shims; enum_gamemode's 9 names and GetValidValue; GetGameInstance in
  story mode; the ticker list from mainGamemode's bytecode; the 12 tickers and 9 placed classes census clean;
  PrimaryActorTick for lampPost (5 s), lampBlinker (off, 0.5 s) and door_C (no tick). Real bytecode runs: alarmLamp
  spins `@speen` 90° in 15 frames at 1/60 s. lampBlinker stays off until its 3 s timer sees 3:35, then blinks random
  lamps on 0.25-0.5 s ticks; past 3:39 it resets them and stops. freezerAudioBox moves `audio_snow` inside box_inner's
  175x450x150 extent and plays it every 5-10 s. fireExtHolder snaps an entering prop_fireExt_C to `@attach` and lets it
  go. ticker_flickerer finds 2 live roots (not a destroyed third) and flickers both at generator cycle 0, then re-arms
  30-60 s. ticker_dishUncalib makes a random dish lose precision. ticker_foodTolerance lowers tolerances in place and
  drops one at 1 or below. wMannequinSpawn registers, spawns prop_wMannequin_C where it stands, and unregisters on destroy.
  K2_GetRootComponent returns ticker_base's DefaultSceneRoot. Trusted build 0 warnings 0 errors; editor-style 0 errors
  (the existing `installLogged` warning).
- **Bytecode facts found:** mainGamemode spawns its tickers synchronously in BeginPlay, before its gamemodeBeginPlay
  loop: the Delay(60) and Delay(10) next to the spawns resume other code. The first group is skipped in ambient mode
  (6). ticker_tick_C rolls `RandomIntegerInRange(INT_MIN, INT_MAX) == 0`; UE's int32 range overflows there and always
  returns INT_MIN, so it never spawns its Blueprint (the VM does the same).
- **Not done or limited:**
  - Not run in s&box; no class or ticker is opted in by default.
  - The map seam builds component pivots only on an actor's own object. alarmLamp_C and lampPost_C live on a mesh part,
    so `speen` may have no target there, and its `.spin` then counts as an effect without a target. Check this in the first
    live run.
  - `@pos`/`@rot` rest transforms are taken at OnStart. A late joiner whose networked object already arrived moved would
    be moved twice (`// shortcut:`).
  - fireExtHolder's `setPropProps` does not reach the hand-port prop, so a snapped extinguisher keeps its physics.
  - There is no daynightCycle or saveSlot bridge yet, so the mannequin, server-breaker, fossilhound and food tickers read
    None through them and mostly idle.

### B3 · 2026-12-03 · interaction feedback: hit results, text, DataTable, sound/particle/material params, collision profiles: done (build and headless only)

Nothing new is opted in: the default set is still the PoC chain. `votv_kismet <classes>` plus a restart runs the new
classes; none of it was run in s&box.

- **Census, untitled_1 (`bp-cover`, full census without the construction script):** 71 classes / 478 placed clean
  before, **96 / 1,166 after** (10.0% to 24.5% of the 4,759 placed Blueprint actors). Newly clean are exactly the plan's
  25 classes / 688 placed: trashBitsPile_C 392, indoorAmbienceVolume_C 59, cordSocket_C 57, trigger_spawnProp_C 51,
  winerack_C 28, sign_C 25, trigger_box_N_C 23, passwordLock_C 14, locker_C 14, locker_personal_C 4, sink_C 4,
  trigger_sound_C 3, trigger_box_C 2, and 12 single placements (droneConsole, hallwayDoor, locker_death, trigger_box_AB,
  trigger_arirEgg, carDropperFence, propSpawner_editor, ABplushSpawner, darkrock, generatorFuckuper, NewBlueprint6/10).
  Standard entries only (what preflight gates on): 70 / 430 to 90 / 731. **Whole pak (`bp-census --all`):** 384 of
  1,505 scripted classes (25.5%) to **494 (32.8%)**; all 2,473 classes still load.
- **Preflight** (`bp-plan`): the default set is unchanged (49 actors, 0 fallbacks). With the 13 top B3 classes named it
  translates 651 actors with 0 failures. trigger_box_N_C, locker_personal_C and locker_death_C must be named themselves
  (subclasses still follow a named class only through references).
- **Hit results.** `BreakHitResult` reads a `HitResult` bag by UE's FHitResult member names; a default-constructed one
  is FHitResult::Init (zeros, Time 1). `RequestUse(option, point)` now carries where the client's look ray landed. The
  host traces from the caller's eye to that point and keeps it only when the trace lands on this actor within 3 units,
  else it traces the caller's own view; a miss is the empty hit. The component comes from the bound object hit
  (`VarOf`). `VotvKismet.Use` then does what mainPlayer_C does: the hit becomes the player's `@hitResult` (droneConsole,
  hallwayDoor and sink read that), `lookAt(player, hit)` runs first (VotV runs it every frame, so passwordLock_C picks its
  key there), and the hit's component goes to `getActionOptions` and `actionOptionIndex`.
- **Per-component tooltips.** For a class whose `lookAt` breaks its hit, the host writes `@tooltip.<var>` per hittable
  bound component (keypad keys show "1".."9", "Enter", "Cancel"). A client shows the one its own look trace lands on,
  and the host checks the re-traced component's tooltip before a use.
- **Keypad input.** `RequestInput(kind, key, alt, point)` is validated on the host: kind range, CallerNear, a 16-char key
  from a fixed FKey list (number row, numpad digits, + - * / . Enter, Backspace). Kind 3 is a look start (`lookAt` then
  `getActionOptions`, which runs passwordLock's `focusOn`, binding `playerAnykey` to the player's `@anyKeyEvent`). Kind 2
  is a look end (`playerLookAway` unfocuses). Kinds 1/0 are key press and release: the host sets `@input_alt` and calls
  the player's `@anyKeyEvent`, but only when this actor is bound there. The host publishes `@keys` while a player has
  the actor bound, and the local player's client then sends s&box `0-9`, `kp_0-9`, `kp_plus/minus/enter` as UE FKeys.
  Keypads now reach doors through VotV's own `setActive`/`runTrigger`.
- **Pure shims (KismetLib.B3):** `Text.Format` (named args, backtick escape, Int/Float as FText::AsNumber),
  `Conv_FloatToText` (all FNumberFormattingOptions and ERoundingMode). `Conv_IntToText` now groups digits, as UE's
  default `bUseGrouping` does; it was ungrouped before. `GetDisplayName`, `Contains`, `FindSubstring` (FString::Find,
  incl. from the end), `Left`, `RightChop`, `IsNumeric` (FCString), `Conv_StringToInt` (Atoi, clamped), LowEntry
  `RegexReplace` (literal replacement), `Key_GetDisplayName` (EKeys text: "Num 1", "1", "Num +"), `SelectString/Int/Vector`,
  `Conv_BoolToByte`, `GetEnumeratorValueFromIndex`, `RLerp` (per axis, or quaternion slerp with bShortestPath),
  `RandomRotator` (UE's draw order), `Divide_VectorFloat` (0 for a zero divisor), `Multiply_VectorVector`,
  `Multiply_IntFloat`, `SetStructurePropertyByName`, `GetDistanceTo`, `GetParentActor` (None), `GetMaterials` (mesh
  slots with OverrideMaterials), `GetComponentBounds` (headless; the host measures the built object). Collision state:
  `SetCollisionEnabled` now also keeps `@CollisionEnabled`. `GetCollisionEnabled` reads it, else the template
  BodyInstance (CollisionEnabled or a DefaultEngine.ini profile), else the class default (shapes QueryOnly).
  `SetCollisionObjectType` keeps `@ObjectType`; `SetCollisionResponseToAllChannels/ToChannel` keep a 32-channel table.
  `SetRelativeScale3D`, `K2_AddWorldOffset` (the delta in the parent's space) and `SetTemplate` keep their vars.
- **DataTable rows.** `GetDataTableRowFromName` reads the table through `WorldReader.DataTableRows` (cached per table,
  values resolved). A missing row returns false and leaves OutRow as it was, as UE does; for a function's fresh local
  that is the row struct's defaults.
- **Engine shims (host effects; every peer applies them, late joiners included).** `<var>.text`/`.halign` (K2_SetText,
  SetHorizontalAlignment) go to the bound VotvTextSign; the map seam now builds text signs before Blueprints and binds
  `owner|component`. `<var>.sound`/`.vol`/`.pitch` (SetSound restarts a playing component, as UAudioComponent::SetSound
  does; multipliers apply to the playing loop at once and are rounded to 0.001, so a fade changes the blob in steps).
  The blob now applies `.snd` last, so a restart hears the sound and multipliers that came with it. `SpawnSoundAttached`
  is an Fx one-shot at the component (EAttachLocation offsets). `<var>.fx` is a Cascade system through VotvParticle:
  SetTemplate activates when the component auto-activates or was active, Deactivate clears. `<var>.p_<name>`
  (SetScalarParameterValueOnMaterials) becomes a renderer attribute. `<var>.obj` (SetCollisionObjectType): object types
  a pawn blocks against stay solid; VotV's custom trigger, fire and water types make the colliders triggers. `<var>.scale`
  (the ratio to the pre-bytecode scale). `K2_AddWorldOffset` writes `.pos`. `PrimitiveComponent.WasRecentlyRendered`
  uses the actor rule. Overlap sensing honours bytecode-set responses (Pawn for players, PhysicsBody for props).
- **Bridges:** `mainPlayer_C."Hold Object"` and `pickupObjectDirect` put a hand-port prop into the acting player's hand
  through a new `VotvWorldSync.HostGive(player, object, mode)` (the VM's acting player, not Rpc.Caller, since it can run
  from a Delay). Anything else is counted in `unbound` with the reason.
- **Documented no-ops:** `SceneComponent.SetMobility` (static vs movable only matters to UE lighting and move warnings),
  `GameplayStatics.Activate/DeactivateReverbEffect` (audio colour, no gameplay state; upgrade: an s&box DSP preset per
  room), `KismetSystemLibrary.QuitGame` (an easter-egg object; the host must not close its game).
- **Checks:** kismet-test 103/103 (23 new). Pure shims: Format, Conv_FloatToText, Conv_IntToText, string shims, key
  names, RegexReplace, selects, RLerp both ways, RandomRotator, enum_trashType values, distance, display name. Real
  bytecode runs:
  - propSpawner_editor's list_props lookup, hit row and missing row;
  - passwordLock: key_5's hit shows "5" and the empty hit the entry hint; a use focuses it and types 5; numpad 2 types
    and the number row only with Alt; numpad + with the right code sets it and its door active with the success sound;
  - trigger_box_N: setColls responses, QueryOnly start, the last count SetCollisionEnabled(0)s the box;
  - cordSocket's updateCollision restores the collision state;
  - locker: object type 15, SetSound(locker_open), the axis swings to yaw -100 by RLerp;
  - winerack: spawns the wine at the player, hands it over with Hold Object, one bottle fewer;
  - trashBitsPile's "Trash pile: 3";
  - indoorAmbienceVolume: pitch, reverb no-op, then the timeline fade up to 0.7;
  - the 25 classes census clean as placed.

  Trusted build 0 warnings 0 errors; editor-style 0 errors (the existing `installLogged` warning). New probe command
  `probe cat <pak path>` prints a pak text file (`VotV/Config/DefaultEngine.ini` gave the collision channels).
- **Bytecode facts found:**
  - passwordLock_C's `lookAt` has side effects: it sets `@num`, `@isAcc`, `@isDeny` and `@isCard` from the hit
    component, and `actionOptionIndex` reads them, so a use must pass the real hit through lookAt first.
  - The keypad focuses on `getActionOptions` (on look, not on use) and types from mainPlayer's `@anyKeyEvent`. The number
    row needs `@input_alt`.
  - trigger_box_C overlaps only the `@colls` channels (setColls at gamemodeBeginPlay ignores everything else).
  - locker_C's open door becomes VotV's custom "trigger" object type (GameTraceChannel2, a pawn overlaps it) so it stops
    blocking the player.
- **Not done or limited:**
  - Not run in s&box; no class is opted in by default.
  - Material parameters change nothing on screen: the mount's converted materials read none of them yet (keypad
    digits, sink grime).
  - `pickupObjectDirect` puts the prop in the hand slot instead of VotV's physical grab in front of the player.
  - A translated trashBitsPile only answers use. VotV pulls trash on `playerGrabbed`, which the mount's grab
    (`VotvShared.PullTrashHeap`) still sends to the hand port. Route the grab to the VM and do an M5-style parity run
    before opting the 392 piles in.
  - The look follows `PlayerController.Hovered`; VotV asks lookAt and getActionOptions every frame.
  - Numbers format with en separators; FText would use the player's culture.
  - GetDisplayName for components (`Owner.Component`) and SetTemplate's re-activation are recalled UE 4.27 behaviour,
    not checked against the engine.
  - Only bytecode-set responses filter overlaps (template responses are not read). The object-type rule assumes the
    player capsule keeps VotV's channel defaults.
  - SpawnSoundAttached does not follow a moving component. `.scale` applies mirroring as its absolute value.

### B4 · 2026-12-03 · world queries, decals and dynamic materials, JSON trigger data, procedural state: done (build and headless only)

Nothing new is opted in: the default set is still the PoC chain. `votv_kismet <classes>` plus a restart runs the new
classes (grime subclasses must each be named: `grime_C` alone reaches none of them); none of it was run in s&box.

- **Census, untitled_1 (`bp-cover`, full census without the construction script):** 96 classes / 1,166 placed clean
  before, **122 / 2,355 after** (24.5% to 49.5% of the 4,759 placed Blueprint actors). Newly clean: 26 classes /
  1,189 placed, the plan's 24 / 1,185 plus two singles. The grime family (936: grime_dyn 259, grime_leaky 198,
  grime_dusty 189, grime_crack 134, grime_grainy 67, grime_leaky_rusty 39, grime_light 27, grime_leaky_wet 13, grime_poo 7,
  grime_blood2, grime_blood2_drip, grime_oil), dirthole_rake_C 154, actorChipPile_C 34, serverBox_C 30, dish_C 23,
  dish_Child_C, ghostcarSpawner_C 3, and the singles argc_spawn, furfurAltarSpawner, gost, greenFireSpawner, piramidSpawner,
  tpBottom, trigger_teleporter and wallunit_tapes. No class regressed. Standard entries only (what preflight gates on):
  90 / 731 to 115 / 1,919. **Whole pak (`bp-census --all`):** 494 of 1,505 scripted classes (32.8%) to **623 (41.4%)**.
- **Preflight** (`bp-plan`): the default set is unchanged (49 actors, 0 fallbacks). Naming the 12 grime classes
  translates 936 actors; naming the other 14 B4 classes translates 252; both with 0 failures.
- **Opcode `MapConst`:** TMap literals evaluate to a `KMap` (insertion-ordered, keys compared as UE does: FString/FName
  case-insensitive). MapProperty defaults are empty maps; maps copy by value.
- **Math (KismetLib.B4):** `BreakTransform`, `ComposeTransforms` (A then B, FTransform::Multiply), `MakeRelativeTransform`
  (GetRelativeTransform with safe scale reciprocals), `TransformLocation`, `IsPointInBoxWithTransform` (inclusive),
  `ComposeRotators` (B·A quaternions), `TLerp` (QuatInterp: FQuat::FastLerp renormalised; EulerInterp per axis),
  `RInterpTo_Constant` (FMath::RInterpConstantTo), `EqualEqual_RotatorRotator` (normalised axes), `Conv_VectorToRotator`
  (FVector::Rotation), `Conv_VectorToLinearColor`, `Conv_ByteToFloat`, `ToLower`, `Conv_ObjectToText` (the name, "None").
  `RyRuntimeProjectHelpers.IsWithEditor` is constant false. `Set{Byte,Int,Float,Object,Class}PropertyByName` and
  `SetArrayPropertyByName` set only declared properties, as the B2 setters do.
- **Transforms:** `K2_SetActorLocation`/`K2_SetActorRotation` build the new pose and go through `K2_SetActorTransform`,
  whose host shim now also moves players: Fx kind 4 is applied only by the owning client (tpBottom_C,
  trigger_teleporter_C). A prop or player proxy keeps its live pose; before this, a move froze the proxy's pose (a B2 bug).
  `K2_SetRelativeTransform`, `K2_SetWorldTransform` and `K2_SetWorldRotation` turn into relative location, rotation and
  scale through the existing relative shims (so `.pos`/`.rot`/`.scale` effects). The parent is the component's world pose
  with its relative transform taken out. `GetActorScale3D`, `GetActorForwardVector`, `K2_GetComponentRotation`.
  `ToggleVisibility` flips `bVisible` (the host's SetVisibility now keeps it).
- **Dynamic materials:** `CreateDynamicMaterialInstance` makes a MID object (parent, parameters, the components using it).
  `SetScalarParameterValue`/`SetVectorParameterValue` reach every user as `<var>.p_<name>` / `<var>.c_<name>`.
  `SetDecalMaterial` and `SetMaterial` with a MID register the user and send its parameters. `StaticMesh.GetMaterial` reads
  the mesh's slot. On a decal target, `p_alpha` × `p_opacity` is the VotvDecal's opacity, the way WorldReader reads a
  placed one. So a translated grime fades on every peer as its `clean()` lowers `alpha` = process/100. The map seam now
  binds a decal to its actor's component (`WorldData.Decal.Component`).
- **Grime parity (opacity steps):** VotV's `clean(Sub)` takes `Sub × cleanStrength × 1.2` off `process` and sets `alpha` to
  `process/100`. grime_dyn starts at 110 (alpha 1.1, clamped to 1); most grime start at 100, poo and scorch at 50. The hand
  port takes a flat 0.34 per wipe. The sponge's `Sub` is not read yet, so the two are not compared step for step. The
  hand-port scrub (`VotvWorldSync.HostScrub`) still writes the same decal, so with grime opted in both paths change it.
- **Queries:** `LineTraceSingleForObjects`, `SphereTraceSingleForObjects` and `SphereOverlapActors` map EObjectTypeQuery to
  collision channels from VotV's DefaultEngine.ini (0-5 are the engine object types, 6 is "trigger" = GameTraceChannel2,
  7 is "portalFrame"). Headless, they test the VM actors' box and sphere components by object type (the last
  SetCollisionObjectType, the template BodyInstance, its profile, else WorldDynamic). On the host, `TraceHook`/`OverlapHook`
  ask the scene and sort what they hit: players are Pawn, props PhysicsBody, translated actors their component's type,
  "trigger" colliders the trigger channel, everything else WorldStatic. ActorsToIgnore, bIgnoreSelf and the class filter apply.
- **Runtime components and instances:** `Actor.AddComponent` builds the component from the class's `NODE_Add*` template
  (a Blueprint component class becomes a VM instance with the template's values, owned by the actor).
  `FinishAddComponent` begins its play only when its census is clean, otherwise it is counted as `unbound component
  <class>` (comp_flammable_C today). HISM `AddInstance`/`ClearInstances` keep the instance list in the VM.
- **JSON (KismetJson):** the JSONParser plugin's SJsonObject is one JSON value. `MakeJson_Object` builds an object from the
  maps, or an array from the arrays when every map is empty. `BreakJson_Object` sorts by type, numbers as float.
  `JsonObjectToString`/`JsonStringToObject` use a small reader and writer in UE's format: pretty tabs and CRLF, value
  arrays inline as `[ a, b ]`, numbers with %.17g. VotV's saves were checked: 6,357 grime and chip-pile strings in the
  local saves are all `[ n ]` or `[ n, n ]`, and a float reads `68.799980163574219`. grime_dyn's own `getPrimitiveData`
  produces exactly VotV's `[ -1, 110 ]`. `StructToJsonObject`, `PrepareStructToFillItWithJson` and `FillStructWithJson`
  follow FJsonObjectConverter: user-struct members by authored name (StandardizeCase on write, case-insensitive on read),
  Vector/Rotator/Transform as objects, object references as `Class'/Game/path.Name'`. Struct members come from the
  UserDefinedStruct asset (`KismetReader.ReadUserStruct`, `KismetVm.StructFields`), the type from the argument's
  declaration (`KCall.ArgField`).
- **Bridges:** `itemBuried` broadcasts `@theItemWasBuried(dirthole, actor)`. `calcServerEff` and
  `getRandomServerMinigameType` run mainGamemode's own bytecode on the bridge object (`KismetVm.CallAs`), so the
  minigame comes from the game instance's gameRules. `checkFordDishes` does nothing while any dish moves, then broadcasts
  `@dishesStop`; the signal render it starts is counted unbound (the hand-port receiver does that). On the host,
  `isExhausted` uses VotV's rule (health ≤ 25, sleep ≤ 15, food ≤ 10) and its hint on the host player's survival, and
  `launchServerMinigame` opens the hand-port `VotvServerRack` with the same name on the server's `@minigame`
  (`OpenTerminal` takes the kind now). `SpawnEmitterAtLocation` is Fx kind 3 (VotvParticle at the point).
- **Checks:** kismet-test 126/126 (23 new). Pure shims: transform composition and its inverse, the point-in-box test,
  rotator compose, interpolation and equality, TLerp, the conversions, %.17g, and the JSON reader and writer. Real bytecode:
  - grime_dyn BeginPlay: a MID of @material on the Decal, alpha 1.1, scale 3, a quarter-turn roll;
  - `getPrimitiveData` gives `[ -1, 110 ]`; `loadPrimitiveData` reads a VotV save string; a malformed one gives VotV's hint;
  - `clean(10)` gives alpha 0.98, and scrubbed below 0 the grime is destroyed;
  - traces and overlaps on grime's trigger-type Box;
  - dish `buildRailing` through `TraceHook`: 44 posts with no floor, 0 over floor, WorldStatic only;
  - actor and world moves;
  - actorChipPile's `NODE_Addcomp_flammable-0`;
  - `lib_C.stringToSaveData` fills a struct_save from JSON, and the `StructToJsonObject` round trip;
  - the gamemode bridges and the isExhausted rule;
  - the 26 classes census clean as placed.

  Trusted build 0 warnings 0 errors; editor-style 0 errors (the existing `installLogged` warning). `probe bp-disasm` now
  prints typed locals (struct names, map key/value types).
- **Bytecode facts found:**
  - grime_C saves `[ type, process ]` as a JSON array (MakeJson_Object with only NumberArray filled).
  - `clean()` with `noSound` returns false: its "return true" is on the sound branch.
  - dish_C rebuilds its railing at BeginPlay. A post goes wherever a WorldStatic trace down finds no floor.
  - serverBox's minigame comes from mainGamemode's gameRules (enableMG_*), which the game instance CDO enables.
- **Not done or limited:**
  - Not run in s&box; no class is opted in by default.
  - **Lossy object types:** VotV's water, fire and vehicle channels have no s&box tag. Map geometry counts as WorldStatic.
    Translated grime has no collider, so a host trace on the trigger channel cannot find its Box (dirthole's
    dirthole_item_C query depends on that hand port's colliders).
  - **JSON layout:** the object layout (key, then `{` on the next line, empty `{}`/`[]`) and the struct format for floppies
    are recalled UE 4.27. No saved floppy string exists to check them against. Agree it with the save work before a
    translated save writes these strings.
  - **serverBox:** the terminal opens only for the host's own player, and solving it repairs through the hand-port receiver,
    not the translated `fix()`. `isExhausted` knows only the host's survival; a remote player reads as not exhausted
    (counted unbound).
  - **Decals:** a decal keeps its built texture (`.dmat` is recorded, not re-textured). The random quarter-turn roll is
    applied about the built decal's own axis; check its direction live. `.c_` vector parameters only reach model
    renderers.
  - **HISM:** dish railing instances change only in the VM. The built railing stands for them (same traces, same world).
  - SpawnEmitterAtLocation drops rotation and non-uniform scale. Component ticks use the actor tick rules.

### B1-B4 review · 2026-12-03 · fixed (build and headless only)

An independent review of `5be35be..1a3d301`. The checks covered UE 4.27 fidelity, the UE/s&box conversion (Y mirror,
cm/inch), host authority and syncing, and timeline semantics.

- **Checked and correct:** FRotator/FQuat conversions both ways (gimbal case included), matrix to quat, Compose,
  MakeRelative, (Inverse)TransformPosition, ComposeRotators, RLerp, TLerp (FastLerp blend; Euler lerp), RInterpTo_Constant,
  VInterpTo, EaseAlpha (all 14 EEasingFunc), RotateAngleAxis, AddRelativeRotation (delta in the parent's space), and
  BreakRotator's (Roll, Pitch, Yaw) out order. Out-param indices for every sweep/teleport setter, the traces and overlaps,
  BreakHitResult, SpawnSoundAttached, Hold Object (`manual` is argument 1) and FinishSpawningActor are right. On
  conversion, `UeTransform`/`SboxRotation` (quat x and z negated) match `VotvMap.ToTransform`'s mirrored basis, and
  normals and points mirror Y and scale by 2.54. On authority, every visible change goes through `SetEffect` or `SendFx`:
  text, sound, fx, collision, scale, decals, material parameters, `@pos`/`@rot`, `@destroyed`. Clients only send
  RequestUse/RequestInput, which the host range-checks, and a player move is applied by its owner. Destroy runs EndPlay
  and then ReceiveDestroyed, as AActor::Destroyed does.
- **Fixed: timeline event bounds.** Event keys fired in (old, new] going forward and [new, old) in reverse. UE fires
  forward keys in [old, new) and reverse keys in (new, old]. It adds KINDA_SMALL_NUMBER at the end (forward) and at 0
  (reverse) so those keys also fire. Before the fix, a key at 0 never fired after PlayFromStart, and a key at the length
  never fired on Reverse from the end.
- **Fixed: timeline end and loop.** A step that landed exactly on the length finished one tick early; UE stops only past
  it. A looping wrap now plays to the end with events, then jumps back with `SetPlaybackPosition(start, false)`, which
  runs Update as UE does. It also wraps a step longer than the length with a loop, where the old code wrapped only once.
- **Fixed: AutoPlay timelines.** They never started. `bAutoPlay` makes the timeline component auto-activate (Activate
  plays it), so `KismetVm.BeginPlay` now plays them before ReceiveBeginPlay.
- **Fixed: prop pose.** A hand-port prop's VM pose went through yaw/pitch angles and lost roll and scale. It now uses
  `UeTransform` of the prop's world transform, the same path translated components use.
- **Checks:** kismet-test 132/132 (6 new, on a hand-made template with keys at 0, 0.5 and 1: forward bounds, the end
  nudge and Finished, reverse bounds, the loop wrap, AutoPlay). kismet-check: 23,488/23,488 functions, 0 failures.
  Trusted build: 0 warnings, 0 errors. Editor-style build: 0 errors.
- **Left open (all visible or documented):**
  - TimelineComponent Stop, ReverseFromEnd, SetPlayRate and SetLooping are not shimmed. They show as missing in the
    census, so the play rate is always 1.
  - The bounds are recalled from UE 4.27, not checked against the source. A forward step landing exactly on the length,
    followed by a later play, fires the end key again; I recall UE doing the same.
  - `.rot` assumes the build's correction sits on the parent side of the rotation.
  - A player's actor location is its feet, not the capsule centre.
  - A K2_DestroyActor call made from inside EndPlay is not guarded against re-entry.

### Coverage status · 2026-12-03 · default set widened, verified live

The default set (`KCensus.DefaultClasses`) is now the PoC chain plus **door_C, door_pryable_C, winerack_C and
easterEggSpawn_C**. Each was run live on untitled_1 with the worktree DLL in `build/votv` (five sessions: VM doors,
hand ports, VM doors with keypads, the final set single-player, the final set as host plus a late `-joinlocal` client).
Every instance was torn down with closegame (host lobbies 1 then 0) and `quit`, and every pid exited. The master DLL
was rebuilt afterwards. Evidence is in the gitignored `build/verification/kismet-coverage/`: the probes `kc.cs` (doors:
`doors | cycle | lock | pry | hold | press | leave | watch | sig | shot`), `kk.cs` (keypads), `wr.cs` (wine rack), the
JSON traces `kc-*.json`/`kk-*.json`, screenshots `{kismet,hand}-door13-*.png`, and `sbox-s1..s5-*.log`.

**Translated by default on untitled_1 (115 placed actors, 0 preflight failures):**

| Class | Placed | Hand port it replaces |
|---|---|---|
| lightswitch_C, trigger_lightRoot_C, ceilingLamp_C (+ lightOut_ceil/floor/wall, ceilingLamp_hanging) | 15 + 15 + 19 | VotvLightSwitch, VotvToggleProp (M5/M6) |
| door_C | 22 | VotvDoor (kept as a facade) |
| door_pryable_C | 4 | VotvDoor + crowbar (the pry stays the facade's) |
| winerack_C | 28 | none (new: take a bottle) |
| easterEggSpawn_C | 12 | none (new: seasonal egg spawns, inert outside Easter) |

The 31 `door*_GEN_VARIABLE_*` doors are child actors inside other Blueprints, not placed actors, so they keep VotvDoor.

**Door parity (door13, door_pryable_2 and the keypad doors; single-player A/B, then duo):**

| Behaviour | VM (door_C bytecode) | Hand port (VotvDoor) | Verdict |
|---|---|---|---|
| What opens it | use only; the sensor only holds an open door open (`checkSensor`) | walking into the sensor | VM is VotV's; the hand port's proximity opening was a guess |
| Opening | `move` timeline 0.8 s (EaseIn/Out), then the `doorImpact` bounce; IsOpen flips when the move ends | 0.7 s smoothstep, IsOpen at once | VM faithful |
| Autoclose | RetriggerableDelay(5) from the end of the opening, re-armed while anyone is in the sensor; closing 0.8 s | 5 s after the press, 1.5 s after the sensor empties | VM faithful |
| Collision while moving | the leaves keep keyframed colliders; door_C's `coll` box blocks the doorway from the start of a close | the leaves only; the doorway is passable until a leaf is about 7 in from shut | VM faithful (VotV enables `coll` in doorClose) |
| Locked door, used | nothing happens while the base has power; tooltip stays "Open\Close" | `door_locked` sound, "Locked door" tooltip | VM faithful (actionOptionIndex pops when `!@active && usesp_light`) |
| Lock / unlock at a (hand-port) keypad | CLR locks (runTrigger 2); the code unlocks and opens (runTrigger 3 + doorOpen), autoclose after 5 s | same outcome | parity |
| Entrance at map start | locked (after the fix below) | locked | parity |
| Pry a door_pryable_C | 10 pries at 0.5 s, no snap, then crowbarOpen forces the leaves (36.7) and the door works normally | 10 pries, no snap | parity (after the fix below) |
| Sounds | doorSlide loop while moving, doorOpened + doorstop at the end of an opening, doorClosed at the end of a close (VotV's audio components) | `door_open`/`door_close` one-shots at the start | VM faithful |
| Duo | a client press goes to the host; both peers open within 1.1-1.5 s; a late joiner matched the host on all 57 doors (one held open, the entrance and garage locked) and followed the next autoclose | | parity |

**Wine rack (new):** use spawns `prop_snack_wine_C` through the hand-port item spawner and `Hold Object` puts it in the
player's hand (held kind Food); the tooltip counts down ("Wines in the rack: 6" to 5) and the bottles mesh steps to
`winerackWine_XS2`. A late joiner had the same blob and mesh.

**Product bugs found and fixed:**
- **Late joiners saw an open door's leaves at twice the travel** (52.4 in for 26.2). The network snapshot already carries
  the moved pivot, and `.pos` took its rest from the live object. `VotvBlueprintActor.TargetRestPos/TargetRestRot` now
  record each target's built local pose (`RecordRest`, after the map re-hangs parts on pivots) and `.pos`/`.rot`
  offset from that. After the fix all 57 doors matched.
- **A translated pryable door snapped the crowbar** on the 10th pry: the facade only eased snap stress in the hand-port
  branch. It now eases on every host frame, and the pry matches the hand port pry for pry.
- **The entrance started unlocked when translated.** The map locks `basedoor_entrance` for the hand-port keypad, but the
  facade seeded its last-seen VM lock from that value, so it never reached door_C. It now pushes it with the first sync.
- **A translated keypad also got a hand-port VotvKeypad** (`BuildInteractives` built one for every keypad). It now skips
  translated ones (only matters when `passwordLock_C` is named).

**Not opted in, and why:**
- `passwordLock_C` (14, hand port): runs correctly (numpad digits, `+` submits, `-` clears; code 1234 unlocked door3 with
  the green glow), but its display is material parameters on `Cube` (`p_num`, `p_showNum`), which reach no target, so
  the player sees no digits. Its key boxes have no colliders on a part-hosted actor, so keys cannot be clicked, and the
  number row needs Alt (VotV's own rule). That is worse than VotvKeypad's LCD. Also, the bytecode leaves the entrance
  **unlocked** at map start: each keypad copies its door's placed `@active` (true) at BeginPlay before `processKeys`
  pushes it back. The hand port's "entrance locked in a new save" is not in any Blueprint; it may come from VotV's
  new-game save. Upgrade: material parameters to a visible display, colliders on key boxes.
- `rockcandle_C`, `fireExtHolder_C`, `burstWaterPipe_C` (27, no hand port): clean and ran with 0 faults in session 3, but
  what they do (a visibility toggle, an extinguisher holder, a component destroy) was not seen live.
- `trigger_box_N_C`, `trigger_TBoxActivator_C` (42): most targets are untranslated event triggers (calls on them do
  nothing), and the ones that reach the hand ports could double VotvEventDirector's events.
- Hand-ported batch classes that need their own A/B: trashBitsPile_C 392 (the grab is not routed to the VM), the grime
  family about 935 (scrub parity), lampPost_C 75, indoorAmbienceVolume_C 59, cordSocket_C 57, trigger_spawnProp_C 51,
  serverBox_C 30, wMannequinSpawn_C 29, sign_C 25, dish_C 23, locker_C family 19, alarmLamp_C 11.
- Deferred as before: physics (`prop_C` family), UMG, AI, SaveGame, AnimMontage.

**Coverage:** untitled_1 census clean 122 of 506 placed classes, 2,355 of 4,759 placed actors (49.5%); translated by
default 115 placed (2.4%). Whole pak (`bp-census --all`): 623 of 1,505 scripted classes (41.4%) core + planned, 485
(32.2%) core only; unchanged, since no shim was added. `kismet-test` 133/133 (new: the default set preflights on
untitled_1 with 22 + 4 doors, 28 racks, 12 egg spots and the PoC chain, no failures); `kismet-check` 23,488/23,488,
0 failures. Trusted build 0 warnings 0 errors; editor-style 0 errors (the existing `installLogged` warning).
0 exceptions, 0 faults and 0 Accessed None in all five sessions.

**Limits:** door A/B on door13, door_pryable_2/3_8, door3, door4 and door_2 only (the other doors share the class and
placed values); sounds were checked in the effect blob and trace, not heard; the client press was a `-joinlocal`
loopback; every input re-runs lookAt on all translated actors (`RefreshTooltips`), which is visible in a trace but costs
about 0.01 ms/frame here.

## Coverage plan

**How it was chosen.** It is a greedy weighted set cover over the full-fidelity census of untitled_1. Weights:

- a class's value is its placement count, +20 if the mount has no hand port for it (new behaviour), and +25 for core
  interactables (doors, switches, lockers, keypads, lamps, consoles, sockets, signs, fixtures);
- doors are forced first;
- a missing key costs by kind: pure math 0.25, data, text or transform 0.5, effects 1, spawn, collision or bridge 1.5,
  timeline or opcode 2, and physics, UMG, AI or SaveGame 50, which defers them;
- `lib_C.addHint` is assumed bridged from batch 1 on.

Hand-port status was checked by grepping the mount for the class name. "port" means a hand port exists, "partial" means
some handling exists (grime scrubbing, sign text), and "NEW" means nothing in the mount runs it today. Placement counts
are untitled_1 only. "Clean" means every reachable call and opcode is supported: the full census, not just preflight.

| After | Keys added | Classes newly clean | Placed newly clean | Cumulative classes / placed |
|---|---|---|---|---|
| today | 0 | 32 | 229 | 32 / 229 |
| B1 doors | 33 + runtime features | 25 | 168 | 57 / 397 |
| B2 tick, actor movement, spawned tickers | 23 | 14 (+12 runtime tickers) | 81 | 71 / 478 |
| B3 interaction feedback | 52 | 25 | 688 | 96 / 1,166 |
| B4 world queries, decals, procedural state | 56 | 24 | 1,185 | 120 / 2,351 |

Everything after B4 is mostly hard: 386 classes (2,408 placed), 1,741 of them the `prop_C` physics item family.

### B1 · doors: transforms, vector math, timelines, collision, audio components, overlap events, narrow spawn

- **Calls (33):**
  - transform reads: `Actor.GetTransform`, `K2_GetActorLocation`, `K2_GetActorRotation`, `GetActorRightVector`;
  - class: `GameplayStatics.GetObjectClass`;
  - vector math (pure): `Add`, `Subtract` and `Multiply_VectorFloat`, `Dot`, `Normal`, `VSize`, `Vector_Distance`,
    `VLerp`, `VInterpTo`, `Ease`, `BreakRotator`, `MakeTransform`, `SelectFloat`;
  - timelines: `TimelineComponent.Play`, `PlayFromStart`, `Reverse`, `SetNewTime`;
  - collision: `BoxComponent`/`StaticMeshComponent.SetCollisionEnabled`;
  - audio components: `AudioComponent.Play`, `Activate`, `Deactivate`;
  - spawn: `BeginDeferredActorSpawnFromClass`, `FinishSpawningActor`, `SetNamePropertyByName`;
  - bridges: `GetPlayerCameraManager` (the acting player's eye), `mainPlayer_C.punch` (the door's face smasher, routed
    to host damage);
  - documented no-op: `NavModifierComponent.SetAreaClass` (the mount's NPCs read door state, not navmesh area costs).
- **Runtime features (not calls):**
  - **Timeline runtime.** It reads each class's `TimelineTemplate` exports (length, float and event tracks,
    `PropertyName`, `DirectionPropertyName`, Update/Finished/Event function names) and their `CurveFloat` keys. All of
    this already decodes with PropertyReader (door: `move` 0.8 s linear, `openJammed` 1 s with event tracks at 0.25
    and 0.75, `Timeline_0` 0.5 s cubic). Each host tick it advances, writes the track and direction vars, fires the
    event tracks it crossed, then Update, then Finished at the end.
  - **Component-bound events.** It reads `ComponentDelegateBinding` (door: `sensor` Begin/EndOverlap, `faceSmasher`
    BeginOverlap) and builds host-only s&box triggers from the SCS shape templates. It calls the bound function with an
    OtherActor proxy: the player bridge, or a hand-port prop proxy whose class chain lets `cast<prop_C>`/`cast<Pawn>`
    work. `SetCollisionEnabled(0)` on a sensor ends its overlaps.
  - **Component effects.** `K2_SetRelativeLocation` becomes real (`<var>.pos`), together with `<var>.col`
    (collision 0-3) and `<var>.hid`. Audio components are built from SCS templates as Fx sources, and looping ones get
    a synced on/off state so late joiners hear them.
  - **Narrow spawn.** `FinishSpawningActor` routes a `prop_C` class to the hand-port item spawner (the door's
    `fakeGray_0`). It runs a clean effect-only class (`esparkEffect_C`, census clean) in the VM with UCS and then
    BeginPlay. Anything else counts as "unbound spawn <class>" in `votv_kismet status`. The census should list literal
    spawn targets as their own kind.
  - **`VotvDoor` facade on translated doors.** Six hand-port readers use `VotvDoor`: `VotvKeypad`, `VotvAriral`,
    `VotvKerfur`, `VotvEventDirector`, `VotvSave` and `VotvTools` (pry). The facade reads `isOpened`, `active` and
    `jammed` from VM vars and forwards open, close, unlock and pry to `doorOpen`, `doorClose`, `runTrigger` and
    `crowbarOpen`. The alternative is a preflight rule that keeps the hand port on any door a hand-port reader needs.
  - **Census hygiene.** Add GetPlayerPawn/Character to the key lists; make `K2_SetRelativeLocation` honest; add
    timeline callbacks, bound events and `getTriggerData`/`loadTriggerData` to the preflight entries once the runtime
    dispatches them.
- **Newly clean (25 classes, 168 placed):**
  - doors: `door_C` x22 (port), `door_pryable_C` x4 (port);
  - generic triggers: `triggerBase_C` x23, `trigger_TBoxActivator_C` x19, `trigger_forceObject_C` x8,
    `trigger_delay_C` x4, `trigger_notif_C`/`trigger_achievement_C`/`trigger_breakDish_C` x3 each, `triggerTimer_C` x2,
    `trigger_spawnFollowingArir_C` x2, and 3 more single placements (all NEW);
  - `rockcandle_C` x8, `campfire_C` x1, `wallunit_console_C` x1 (NEW);
  - the PoC chain: lightswitch, lightRoot, ceilingLamp, lightOut and ambientLight (62 placed) become *fully* clean. Their
    save path `getTriggerData` now works, which is the route to saving switch state while translated (M6 open item).
- **Effort:** 14-18 h, in this order: math and transforms, then timelines, effects, overlaps, spawn, then the facade.
  kismet-test checks for each pure shim; door `move` opens to `openDoor` and `Reverse` returns; `openJammed` fires
  jam1/jam2 once each; a cubic `Timeline_0` sample matches a hand calculation; a fake sensor enter opens the door and an
  exit closes it after RetriggerableDelay(5).
- **Fidelity risks:**
  - **Timeline order and `SetNewTime`.** Recalled UE behaviour: SetNewTime moves the playhead without firing event
    tracks. Event, Update and Finished order needs checking against UE docs.
  - **Weighted cubic tangents** are not in any door curve. Mark them with a `// shortcut:`.
  - **Initial overlaps.** UE generates overlaps for actors already inside a sensor when it registers, so a player
    standing in the doorway at load opens the door.
  - **Per-frame effect churn.** A moving leaf rewrites `<var>.pos` every host frame for 0.8 s. That is fine for a few
    doors. The upgrade is to sync the timeline start time and direction and evaluate the curve on clients (a curve, not
    the VM).
  - **Client collision lag.** Clients get leaf collider changes with latency, so a client can briefly walk through a
    closing door.
  - **Sweep is ignored.** Door calls do not sweep.
  - **`GetPlayerCameraManager(0)`** is player 0 in UE; here it is the acting or nearest player.

### B2 · ticking actors, actor movement, runtime tickers

- **Calls (23):**
  - tick control: `Actor.SetActorTickInterval`, `SetActorTickEnabled`, `IsActorTickEnabled`,
    `GameplayStatics.GetWorldDeltaSeconds`;
  - actor and component transforms: `Actor.K2_SetActorTransform`, `K2_GetRootComponent`,
    `SceneComponent.K2_GetComponentToWorld`, `K2_SetRelativeRotation`, `K2_AddRelativeRotation`,
    `BoxComponent.GetScaledBoxExtent`, `SceneComponent.GetForwardVector`;
  - queries: `GetAllActorsOfClass`, `Actor.WasRecentlyRendered`;
  - lifecycle: `Actor.K2_DestroyActor` (VM-only actors are dropped; scene actors are destroyed on the host as networked objects);
  - small helpers: `KismetArrayLibrary.Array_Random`, `RandomPointInBoundingBox`, `RotateAngleAxis`, `GetValidValue`, `SetBoolPropertyByName`,
    `SetStringPropertyByName`, `VictoryFloatPlusEquals`/`MinusEquals` (in-place add on a ref);
  - bridge: `GetGameInstance`.
- **Runtime features:**
  - **`ReceiveTick` dispatch.** An interval of 0 means every frame. Otherwise the event gets the time since the last
    tick. Disabled actors do not tick.
  - **Gamemode spawn bridge.** It starts the VM-only tickers that mainGamemode spawns at map start (host only, no scene
    object).
  - **Actor-level transform effects** (`@pos`, `@rot`).
- **Newly clean (14 classes, 81 placed, plus runtime tickers):**
  - `wMannequinSpawn_C` x29 (port), `easterEggSpawn_C` x12 (NEW), `alarmLamp_C` x11 (port), `fireExtHolder_C` x10 (NEW),
    `burstWaterPipe_C` x9 (NEW), `freezerAudioBox_C` x2, `lampBlinker_C`, `fprints_C`, `villageGates_C` and 5 single-placement
    triggers (NEW);
  - 12 runtime tickers:
    - `ticker_flickerer_C`: VotV's own flicker of translated light roots;
    - `ticker_dishUncalib_C`, `ticker_serverBreaker_C`, `ticker_disher_C`, `ticker_tick_C`, `ticker_foodTolerance_C`;
    - `ticker_mannequinSpawner_C`, `ticker_surveilanceMaster_C`, `ticker_treeSpawner_C`, `ticker_fossilhoundSpawner_C`;
    - `ticker_foodSleeper_C` and `ticker_roachSummoner_C`, which are census-clean already and wait only for spawn and
      tick.

    What a ticker spawns is checked when it runs. Spawning an AI creature such as the fossilhound counts as an
    unbound spawn until AI exists;
  - `lampPost_C` x75 (port) gets its tick, so it can be opted in.
- **Effort:** 5-7 h.
- **Fidelity risks:**
  - **`WasRecentlyRendered`** has no single viewer in multiplayer. Approximate it as "any player within range and
    facing", since mannequins spawn only where unseen.
  - **`GetAllActorsOfClass` order** is unspecified in UE, and bytecode that takes `[0]` may pick a different actor.
  - **Bridge vars are not in the census.** The flickerer reads the generators' `@cycle`, and generators are hand-ported,
    so it needs a proxy that exposes that var. A ticker reading a gamemode var the bridge lacks reads None and logs
    Accessed None.
  - **Alarm lamps rotate every tick**, which means per-frame effect churn for 11 lamps. Sync a rotation rate instead.
    That is a shortcut until the B1 curve-sync upgrade exists.

### B3 · interaction feedback: hit results, text and strings, sound/particle/material params, collision profiles

- **Calls (52):**
  - `GameplayStatics.BreakHitResult`;
  - `DataTableFunctionLibrary.GetDataTableRowFromName`;
  - text and strings: `KismetTextLibrary.Format`, `Conv_FloatToText`, `KismetSystemLibrary.GetDisplayName`,
    `KismetStringLibrary` `Contains`, `Left`, `RightChop`, `FindSubstring`, `IsNumeric` and `Conv_StringToInt`,
    LowEntry `RegexReplace`, `KismetInputLibrary.Key_GetDisplayName`;
  - selects and conversions: `SelectString`, `SelectInt`, `SelectVector`, `Conv_BoolToByte`,
    `GetEnumeratorValueFromIndex`;
  - text render: `TextRenderComponent.K2_SetText`, `SetHorizontalAlignment`;
  - audio: `AudioComponent.SetSound`, `SetVolumeMultiplier`, `SetPitchMultiplier`, `SpawnSoundAttached`;
  - materials and particles: `MeshComponent.SetScalarParameterValueOnMaterials`, `StaticMeshComponent.GetMaterials`,
    `ParticleSystemComponent.SetTemplate`, `Deactivate`;
  - collision profiles: `SetCollisionObjectType`, `SetCollisionResponseToChannel`/`ToAllChannels`,
    `PrimitiveComponent.SetCollisionEnabled`/`GetCollisionEnabled`, `K2_AddWorldOffset`;
  - more math: `RLerp`, `RandomRotator`, `Divide_VectorFloat`, `Multiply_VectorVector`, `Multiply_IntFloat`;
  - bridges: `mainPlayer_C.Hold Object` and `pickupObjectDirect` (into the hand-port inventory, host-authoritative);
  - documented no-ops: `SetMobility`, `Activate`/`DeactivateReverbEffect` (audio colour only, no gameplay state;
    upgrade to an s&box DSP preset later), `QuitGame` (ignored on the host; an easter-egg object calls it).
- **Runtime features:**
  - `RequestUse`/`lookAt` must carry the player's real look-trace hit (component, location, normal), re-traced and
    checked on the host. Today it passes an empty `HitResult`.
  - A DataTable row reader (rows are tagged structs; missing rows return false and a default row, as in UE).
  - Keypad input routing: `passwordLock_C` reads typed keys (`Key_GetDisplayName`), so client key presses during an
    interaction go to the host through a validated RPC.
- **Newly clean (25 classes, 688 placed):**
  - `trashBitsPile_C` x392 (port), `indoorAmbienceVolume_C` x59 (port), `cordSocket_C` x57 (port),
    `trigger_spawnProp_C` x51 (port);
  - `winerack_C` x28 (NEW), `sign_C` x25 (partial), `trigger_box_N_C` x23 (NEW);
  - `passwordLock_C` x14 (port). Keypads then talk to translated doors through VotV's own `runTrigger`, and the B1
    facade is no longer needed for them;
  - `locker_C` x14, `locker_personal_C` x4, `locker_death_C` x1 (port);
  - `sink_C` x4, `droneConsole_C` x1 (port);
  - `hallwayDoor_C` x1, `trigger_sound_C` x3, `trigger_box_C` x2, and 9 more single placements (7 NEW).
- **Effort:** 8-10 h.
- **Fidelity risks:**
  - **`Text.Format`** has culture-dependent number grouping.
  - **Particle templates are Cascade.** The mount has no general particle conversion, so `SetTemplate` maps to known Fx
    or is counted per asset.
  - **Translating `trashBitsPile` replaces a 392-actor hand port.** It needs its own parity run, like M5.

### B4 · world queries, decals and dynamic materials, JSON trigger data, procedural state

- **Calls (56):**
  - queries: `LineTraceSingleForObjects`, `SphereTraceSingleForObjects`, `SphereOverlapActors` (object types mapped to
    s&box tags);
  - dynamic materials: `KismetMaterialLibrary.CreateDynamicMaterialInstance`, MID `SetScalarParameterValue` and
    `SetVectorParameterValue`, `DecalComponent.SetDecalMaterial`, `StaticMesh.GetMaterial`, `SpawnEmitterAtLocation`;
  - JSON: the JSONParser plugin set (`JsonStringToObject`, `JsonObjectToString`, `MakeJson_Object`, `BreakJson_Object`,
    `StructToJsonObject`, `FillStructWithJson`, `PrepareStructToFillItWithJson`). `grime_C.loadPrimitiveData` and
    `lib_C.stringToSaveData` use them for saved state;
  - the **`MapConst` opcode** (TMap literals, 30 in the pak);
  - components and instances: `Actor.AddComponent`/`FinishAddComponent` (runtime components from the class's `NODE_Add*`
    templates), HISM `AddInstance`/`ClearInstances`;
  - transforms: `K2_SetWorldTransform`, `K2_SetWorldRotation`, `K2_SetRelativeTransform`, `K2_SetActorLocation`,
    `K2_SetActorRotation`, `GetActorScale3D`, `K2_GetComponentRotation`, `ToggleVisibility`;
  - transform and rotator math: `BreakTransform`, `ComposeTransforms`, `MakeRelativeTransform`, `TransformLocation`,
    `ComposeRotators`, `TLerp`, `RInterpTo_Constant`, `EqualEqual_RotatorRotator`,
    `IsPointInBoxWithTransform`;
  - property setters: `Set{Byte,Int,Float,Object,Class}PropertyByName`, `SetArrayPropertyByName`;
  - bridges: `mainGamemode_C` `itemBuried`, `checkFordDishes`, `calcServerEff`, `getRandomServerMinigameType` and
    `launchServerMinigame` (to `VotvServerRack`), and `mainPlayer_C.isExhausted`.
- **Newly clean (24 classes, 1,185 placed):**
  - the grime decal family, about 935 placed, partial port (today the mount only scrubs them in `VotvWorldSync`):
    `grime_dyn_C` x259, `grime_leaky_C` x198, `grime_dusty_C` x189, `grime_crack_C` x134, `grime_grainy_C` x67,
    `grime_leaky_rusty_C` x39, `grime_light_C` x27, `grime_leaky_wet_C` x13, `grime_poo_C` x7, plus 2;
  - `dirthole_rake_C` x154, `actorChipPile_C` x34, `serverBox_C` x30, `dish_C` x23 (port);
  - 9 single placements (7 NEW).
- **Effort:** 10-12 h.
- **Fidelity risks:**
  - **Trace object types to s&box tags** is a lossy mapping.
  - **JSON numbers and field order** must round-trip VotV's own save strings. This ties in with VotV's save format, so
    agree it with the save work first.
  - **`serverBox` minigames are UMG in VotV.** The bridge drives the existing `VotvServerRack` port, so the screen
    stays the hand port's.
  - **Translated grime replaces the hand-port scrub.** It needs a parity check of opacity steps.

### Deferred (mostly hard)

- **Physics.** The `prop_C` family is 224 classes and 1,741 placed (`SetSimulatePhysics`, `AddForceAtLocation`,
  `SetMassScale`, velocities, `IsSimulatingPhysics`). About 356 more placed actors are gated by a physics call, for
  example `dirthole_item_C` x216 (dug-up items start simulating) and `garbagePileSpawner_C` x65. These are hand-ported
  networked items, and translating them needs a host-owned rigidbody model.
- **Real UMG beyond `addHint`:** `UserWidget.AddToViewport` and `RemoveFromParent`, `WidgetBlueprintLibrary.Create`
  (15 classes, 18 placed).
- **AI and navigation:** `NavigationSystemV1.K2_ProjectPointToNavigation`, `GetPlayerController` and AI controllers.
  That covers 14+ placed classes and the deer, fossilhound, dish and food spawner tickers.
- **SaveGame and file IO:** `FileFunctionsRealTimeImport`, LowEntry byte and image helpers.
- **AnimMontage:** `buttons_C`, `garage_C` (`CreateProxyObjectForPlayMontage`).
- **Cable, procedural mesh, spline and instanced scenery:** `eelecPole_C` x21, `logFence_C` x72, `splineFence_C` x8,
  `instancedArray_C` x8. These are static scenery whose hand ports are adequate.
- **Hub functions:** every other `mainGamemode_C`/`mainPlayer_C` call needs its own bridge.

## 1. Goal

A proof of concept that translates VotV Blueprint logic (Kismet bytecode in the pak) into behaviour s&box runs, so:

1. VotV updates are followed by re-reading the pak, not by rewriting C#.
2. It is host-authoritative multiplayer from day one, with the repo's existing model: the host simulates, state goes
   through `[Sync]` and RPCs, and late joiners get a snapshot (`VotvLightSwitch.cs:32,58-67`, `VotvDoor.cs:276-290`).
3. No VotV code (bytecode, decompiled or generated source, IR caches) is written into the repo or shipped.

## 2. Decision

**Chosen: a host-run Kismet interpreter (tree walker) inside the mount, with per-class opt-in next to the hand ports.**
This is the "mp-first" design. It takes the census and test tooling from the "interpreter" design, plus two ideas from
the "transpile" design: drift hashes, and an offline readable dump.

### Scores (0-10 per criterion; higher is better; risk 10 means low risk)

| Criterion | Interpreter (A) | Transpile with in-process Roslyn (B) | MP-first interpreter (chosen) |
|---|---|---|---|
| Feasibility in s&box | 8: pure managed code, no unknown engine APIs | 5: in-process Roslyn load from a mount is unproven; editor build excluded | 8: same as A |
| Faithfulness to VotV | 8 | 8 | 8 |
| Path to host-authoritative MP | 7: relies on a ConVar the repo has never used | 7 | 9: opt-in decision derived from pak plus shim table, so host and client agree with no message |
| Update story | 9 | 8: plus compile cost, plus compiler-pipeline coupling | 9 |
| PoC size | 7 | 5: extra M0 gate, emitter, compiler, wrappers | 8 |
| Risk | 7 | 4 | 7 |
| **Total / 60** | **46** | **37** | **49** |

### Why not the alternatives

- **Transpile to C# and compile with Roslyn at load (B).** Roslyn is in the install (`bin/managed/Microsoft.CodeAnalysis.CSharp.dll`),
  but three things are unproven: a mount loading a generated assembly into its own load context, resolving the mount's
  image as a reference, and how this interacts with hotload. It only works in the trusted DLL, so the whitelisted editor
  build gets nothing. It also adds compile time to map load (unmeasured). Its real advantages are speed and readable
  stack traces. The VM keeps the speed option open: a later closure compiler over the same AST needs no Roslyn. It also
  gets readable traces through `votv_kismet_trace`, which prints bytecode offsets matching the `tools/kismet-dump`
  listings.
- **Offline transpile into the build (C).** It puts VotV-derived logic in the DLL and the release zip, which breaks the
  no-VotV-code rule, and every VotV patch would need a regenerate, rebuild and redistribute.
- **s&box script system, `.csx` through `Game.Scripting` (D).** It is public API, but the host replicates script source
  to clients (Sandbox.Engine.xml:83835-83900). That would send VotV-derived text to players who may not own VotV.
  Whether a mount may use it at all is also unverified.
- **ActionGraphs** (`Facepunch.ActionGraphs.dll`) are the closest first-party analogue, but they are not evaluated. A
  graph built from bytecode is more translation work than interpreting the bytecode directly.

### Facts checked during judging (contested or load-bearing)

| Claim | Result | Evidence |
|---|---|---|
| probe can link a reader placed in Unreal/ | Confirmed. The glob does not recurse, so the reader and VM stay flat in `votv/Code/Unreal/`. | `tools/probe/probe.csproj:9` (`..\..\votv\Code\Unreal\*.cs`) |
| `[ConVar]` is unused in the repo | Confirmed (grep finds none). `[ConCmd]` is used. | `VotvAntibreatherDen.cs:212` |
| Export ObjectFlags are discarded | Confirmed | `UnrealPackage.cs:130` (`r.U32(); // ObjectFlags`) |
| Map eviction exists, so a reload picks up an opt-in change | Confirmed | `VotvMount.cs:336` (`Evict`) |
| Lightswitch seam and `switched` holder set | Confirmed | `VotvMap.cs:41-44`, `VotvMap.cs:1646-1666` |
| "Pass 2 translators" hook | Confirmed (comment only) | `WorldReader.cs:506-510` |
| **"Pressing the switch makes the lights flicker"** (all three designs) | **Wrong.** `runTrigger(index 0)` goes to ug@1853 then 2050: `if !@active pop`, `@isActive = !@isActive`, `updLig()`. There is no Delay on that path. The flicker is a separate `flick` event (ug@2178, goto 1092), plus `loadAft` (ug@2123, Delay 0.2, resume 40). | `out/objects~triggers~trigger_lightRoot.kismet.txt` (ubergraph 1853-2178; stubs `flick`, `loadAft`, `runTrigger`) |
| lightRoot needs `getObjectFromKey` to find its lamps | No, not for a fresh map. `@lights`/`@ambs` are placed ObjectRefs (the hand port already reads them, `WorldReader.cs:1205`). `getObjectFromKey` is used only in `processKeys` (lightRoot 277, 747), which rebuilds the lists from saved keys. That it runs only after a save load is inferred. | lightRoot dump `processKeys`, `loadTriggerData` |
| lightRoot's construction script needs the lamps to answer `getKey` | Yes. UCS 345/704: an `InterfaceContext` getKey on each `@lights`/`@ambs` entry. `getKey` is probably on `triggerBase_C`, which is not dumped, so this is inferred. | lightRoot dump `UserConstructionScript` |
| Lamps react to base power through their own bytecode | Yes. ceilingLamp BeginPlay goes 691, Array_Add to `@gamemode.@allCeilingLights`, then Delay(0) resuming at 159, then BindDelegate and AddMulticastDelegate `powerChanged`. `powerChanged` (877) sets `@hasPower = active_light`; if false, `off()` waits a random Delay and then turns the lamp off with a spark. | `out/objects~ceilingLamp.kismet.txt` 159-237, 661-690, 877-974 |
| Lamp `setActive` is a mesh and light swap | Yes. `setActive` sets `@isActive` and calls `setVis()`, which does `PointLight.SetVisibility`, `mesh.SetMaterial(0, inst_lightInt_on/off)` and `Audio.SetActive`. | ceilingLamp dump `setActive`, `setVis` |

## 3. Architecture

```
user's pak ──> UnrealPackage (exists) ──> KismetReader (new) ──> BpClass cache (memory only)
                                                                  │
host only:   VotvBlueprintActor ──> KismetVm ──> shims ──> Effects (synced dictionary)
                                       │                       │
                                       └─ bridges (lib_C, mainGamemode_C, player)
every peer:  apply Effects in OnUpdate (mesh, material, holder.Enabled, light values) + Fx broadcast for sounds
```

### 3.1 Reading bytecode (`votv/Code/Unreal/KismetReader.cs`, about 450 lines, no Sandbox references)

- **Reuse what exists:** `UnrealPackage` (exports, imports, `ExportReader` at UnrealPackage.cs:179,
  `ImportPackagePath` at :170), `PropertyReader.ReadTagged` and `SkipObjectGuid` (Properties.cs:50, :213) for the CDO,
  SCS_Node, InheritableComponentHandler and TimelineTemplate exports, and `RichCurveData.Evaluate` (CurveReader.cs:12-84)
  for timeline tracks. The `/Game/x` to `VotV/Content/x` mapping is at CurveReader.cs:111.
- **One-line change:** keep `ObjectFlags` on `Export` (UnrealPackage.cs:130).
- **New code:**
  - UStruct, UFunction and UClass tail reader. Order: None-tag, guid flag, SuperStruct, Children, ChildProperties
    (FFields), ScriptBytecodeSize, ScriptStorageSize, script, FunctionFlags (+RepOffset if FUNC_Net),
    EventGraphFunction and CallOffset. Classes then add FuncMap ... ClassDefaultObject.
  - FField/FProperty reader (name, type, PropertyFlags, inner types).
  - Expression decoder into one node type, `KExpr { Token, payload, Children[], MemOffset }`. Each function also gets
    a statement array and an in-memory-offset to statement-index map.
- **Offsets are in-memory units**: package index 8 (4 on disk), FName 12 (8 on disk), FFieldPath 8. Jump targets,
  flow-stack addresses and Context skip offsets all use these units. The Context skip excludes the 8-byte RValue
  pointer.
- **Already verified on real data** by a scratch prototype (345 lines, in the session scratchpad, not the repo): 23,488
  Function exports in 1,730 packages, 0 failures, about 1.3 s for 10.36 MB of script. Walked size equals the header
  size for every function, every jump and flow target lands on a statement start, and all 44,465 Context skips match.
- **Clean rewrite, not a port.** CUE4Parse (Apache-2.0, `ref/CUE4Parse/LICENSE`) is used as a format reference only.
  None of its code is copied, so no NOTICE is needed.
- **Whitelist-safe:** no reflection, no `Emit`, no `System.Text.Encoding`, the same rule `ByteReader.cs:7` follows.
- **Lazy and in memory:** one `BpClass` per package, cached per pak with a `ConditionalWeakTable`, the same way
  `VotvCatalog.For` does (VotvCatalog.cs:143). Function bodies are decoded on first call, so hub classes cost nothing
  until used. Nothing goes to disk.

### 3.2 Execution model (`votv/Code/Unreal/KismetVm.cs`, about 400 lines, no Sandbox references)

- **BpClass:** name, super `BpClass` (resolved across packages through imports, for example lightswitch_C to
  `/Game/objects/triggerBase`), functions by name from the FuncMap, the variable schema, CDO defaults (parent first,
  then child), SCS component names and classes, timeline templates, and component delegate bindings.
- **BpInstance:** `Vars` (type defaults, then the CDO chain, then the placed actor's tagged properties from the
  `.umap`), components (SCS name to a host-side target), the persistent ubergraph frame (which lives in `Vars`), the
  latent list, timers and delegates.
- **Interpreter:** `Run(instance, function, frame, startOffset)` walks statements.
  - Jump and JumpIfNot go through the offset map.
  - A per-frame flow stack handles `PushExecutionFlow` and `PopExecutionFlow(IfNot)`.
  - `ComputedJump` handles `goto *EntryPoint`, so event stubs like `use()` → `ExecuteUbergraph_lightswitch(575)` just
    work.
  - `LetValueOnPersistentFrame` writes the instance vars, so a latent resume is a fresh call at the linkage offset,
    exactly as UE does it.
  - `EvalRef` returns an assignable reference (local, out, instance, Context var, struct member, `ArrayGetByRef`), and
    every `Let*` assigns through it.
- **Values** stay in UE form and units:
  - bool, int, byte, float, string (FName and FText as string; shortcut).
  - `float[]` for vectors and rotators, the shape `PropertyReader` already returns.
  - `PropertyBag` for structs, cloned on Let to keep value semantics.
  - `List<object>` for arrays.
  - Object refs.
  - `AssetRef(pak path)` for ObjectConst.

  Conversion to s&box space happens only inside shims, through the existing `ToTransform` conventions.
- **UE "Accessed None":** a Context on null logs once per site, takes the skip offset and yields the default value.
- **Guards:**
  - 1,000,000 statements per entry (modelled on UE's runaway-loop guard; the number is inferred).
  - Recursion depth 64.
  - Any exception marks that one instance `Faulted` and logs class/function/offset. The instance keeps its last
    applied state, and the map never crashes.

### 3.3 Object model (UE to s&box)

| UE | s&box |
|---|---|
| Placed actor of an opted-in class | One networked root GameObject (`Networked()`, VotvMap.cs:1721) with `VotvBlueprintActor`. Lightswitch: the existing plate object (VotvMap.cs:1650-1652). Lamp: `OwnerObject(owner)`. |
| StaticMeshComponent (SCS name) | `_components["owner|component"]` (VotvMap.cs:859, 988), bound at build time on every peer |
| PointLightComponent | The actor's "Switched" holder list from `BuildLights` (VotvMap.cs:429-470). Shortcut: `world.Lights` carries no component name, so it is one light per actor. Upgrade by recording the component name in the light reader. |
| Component merged into a cell or dropped as hidden | Null target. Shims on it are counted as "no target", not as errors. Opted-in owners are excluded from `CellPlan.Mergeable` (CellPlan.cs:23-32) with a one-line check. |
| Object reference to another level actor (`@trigger`, `@lights[]`) | Resolved by export ObjectName through a `KismetWorld` registry: to a `BpInstance`, or to a hand-port component implementing `IKismetCallable` |
| Hub Blueprint (`lib_C`, `mainGamemode_C`, `mainPlayer_C`, `daynightCycle_C`) | **Bridged**, not interpreted: a C# object answering the same variable, function and delegate names, backed by existing C# (VotvDayNight, VotvReceiver, PlayerController). The census recommends this hybrid: interpret leaf Blueprints, bridge the hubs. |
| Blueprint interface message | Lookup by name on the target; a missing implementation is a silent no-op, as in UE |
| VM variables | Host memory only. Clients never see them, only effects. |

### 3.4 Event dispatch (host only)

- **Build:** create every instance and seed its vars from the map (UCS ran in the editor; a placed actor's UCS results
  are saved in the map, M2). Run `UserConstructionScript` only for runtime-spawned actors. On the first host update of
  the single `KismetWorld` runner, fire `ReceiveBeginPlay` for all, broadcast `intComs_gamemodeBeginPlay`, then do what
  mainGamemode does after it: `getKey` on all, `processKeys` on all, `intComs_gamemodePostKeys` on all. Cross-actor
  refs exist first.
- **Tick:** `ReceiveTick` runs from `OnFixedUpdate`, only for classes whose chain defines it. No PoC class does.
- **Use:**
  1. `VotvBlueprintActor` implements `Component.IPressable`. `Press` keeps the hand ports' guard
     (`e.Source is PlayerController { IsProxy: false }`) and sends one `[Rpc.Host] RequestUse(int action)`.
  2. On the host, after `VotvRpcGuard.CallerNear` (VotvDoor.cs:288), it calls
     `actionOptionIndex(player, null, action, null)`. Here `player` is a bridge wrapping the caller.
  3. The host accepts only that fixed entry from the wire, never a function name.
- **Tooltip:** the host evaluates `lookAt()` (lightswitch returns 'Toggle lights') after BeginPlay and after each
  event, and syncs it as effect key `@tooltip`. `GetTooltip` reads it, so `VotvInteract.BuildMenu`
  (VotvInteract.cs:309-339) is unchanged.
- **Overlaps (door phase):** component delegate bindings from the class map collider events to function names. A
  trigger listener forwards them to the host VM.

### 3.5 Latent actions, timers, timelines

- **Delay / RetriggerableDelay** carry `LatentActionInfo{linkage, uuid, function, target}`.
  - The native adds or keeps `{uuid, linkage, TimeUntil}` on the instance. A pending uuid ignores a second Delay;
    RetriggerableDelay resets the time. Both rules are inferred from UE and need the parity test.
  - Execution simply continues after the call, as the compiled ubergraph expects.
  - The scheduler drains in `OnFixedUpdate` and calls `ExecuteUbergraph_X(linkage)`. Delay(0) resumes on the next
    tick (inferred).
- **No async Task:** pending state is plain data, which keeps it inspectable and snapshot-able later.
  `TimeUntil` polling is already how the hand ports work (VotvAntibreatherDen.cs:36-37).
- **K2_SetTimerDelegate** becomes a `{delegate(object, fn), interval, looping, TimeUntil}` entry and returns a handle.
  `ClearAndInvalidateTimerByHandle` removes it.
- **Timelines** (door phase): a `KTimeline` per TimelineTemplate export (TimelineLength, FloatTracks pointing at
  CurveFloat, VariableName, UpdateFunctionName, FinishedFunctionName). Each tick evaluates `RichCurveData`, writes the
  track variable, fires event tracks, and calls the update and finished stubs.

### 3.6 Calls and the shim library

- Own and parent Blueprint functions are interpreted. `VirtualFunction`/`LocalVirtualFunction` resolve by name up the
  target's class chain.
- An import owned by a `/Game/...` package loads and interprets that Blueprint, unless a bridge override is
  registered for `Class.Function`; bridges win.
- An import owned by `/Script/*` goes to the shim table, keyed `Owner.Function` (`KismetMathLibrary.Not_PreBool`,
  `StaticMeshComponent.SetStaticMesh`, later `bpCodeLib.weightedRandomV2`).
- **Shim signature:** `delegate object Native(KCall c)`. `KCall` gives the evaluated args, `Out(i, value)`, Self, the
  context object and the caller instance.
- **Pure shims** live in `votv/Code/Unreal/KismetLib.cs` (math, array, string/text, IsValid, Random*, Delay
  registration) and are testable headless in probe. **Engine shims** live in
  `votv/Code/Components/VotvKismetShims.cs`.
- **Engine shims never touch the scene.** They write effects (section 4), so the host and clients apply them through
  one code path.
- **Unbound calls:** the return value and outs are left at default. The mount logs once per (class, key)
  (`[kismet] ceilingLamp_C: unbound LightComponent.SetIESTexture @73, skipped`) and counts it.
- **Natives that have no bytecode at all** must be hand-written:
  - VotV's own `/Script/VotV.bpCodeLib`: 12 functions, 19 sites. Prior analysis is in `docs/physics-impact.md` and
    `tools/kismet-dump/native.py`.
  - Plugins: VictoryBPLibrary, LowEntry, TKMath, file and OS libraries.

  None of these are needed for the PoC.

### 3.7 Opt-in, preflight, fallback

- **Opt-in set:** `VotvKismet.Classes`, a static set, **empty by default**, so the hand ports win.
  - `votv_kismet <classes...>` (ConCmd) sets it and evicts the cached map (`VotvMount.Evict`, VotvMount.cs:336). The
    change applies on the next map load. `votv_kismet off` clears it.
  - `[ConVar]` is avoided because nothing in the repo uses it yet.
- **WorldReader.Read** (WorldReader.cs:638-694) gets one branch: an opted-in class whose outer is Level goes into
  `WorldData.Blueprints`.
- **VotvMap.BuildScene** (VotvMap.cs:29-70) calls `BuildBlueprints` after `BuildInteractives`.
  - The lightswitch loop skips opted-in owners: `if (VotvKismet.Owns(c.Class)) continue;` at VotvMap.cs:1646.
  - The lamp toggle builder does the same for lamp owners.
  - The `switched` holder set (VotvMap.cs:41) is unchanged, so bridges and shims have their holders, and base power
    (`votv-base-light`) and `VotvLightCuller` still never fight the switch (VotvLightSwitch.cs:14-16).
- **Preflight** runs per class at build time, on host and clients alike. It uses only the pak and the shim table, so
  both sides make the same decision with no network message. A class falls back to its hand port, with one log line,
  if any of these hold:
  - it or a parent fails to decode;
  - an unknown token is found;
  - a call statically reachable from its live entry events (UCS, BeginPlay, gamemodeBeginPlay, actionOptionIndex,
    lookAt, runTrigger, and what those call) hits a missing shim marked **Required**;
  - it references an actor whose class is neither opted in nor `IKismetCallable`.

  Non-required unbound calls are logged and skipped at run time.
- **Drift alarm for hand ports:** each hand port records an FNV-1a hash of the bytecode it was written against. That
  is a fingerprint, not code. At load the mount warns "VotV changed door_C.ExecuteUbergraph; re-check VotvDoor.cs".

## 4. Multiplayer path

- **Host:** owns all `BpInstance`s, the VM, the scheduler, RNG, timers and overlaps. RNG runs only there, so there is
  no desync.
- **Clients:** run no bytecode and decode nothing beyond preflight. They build the same scene from their own pak, so
  component bindings exist on every peer at build time, just as `VotvLightSwitch.Lights` does (VotvMap.cs:1655-1662).
- **State:** `VotvBlueprintActor` has
  `[Sync(SyncFlags.FromHost | VotvSyncFlags.Poll)] NetDictionary<string,string> Effects`, keys like `Cube.mesh`,
  `PointLight.visible`, `mesh.mat0` and `@tooltip`. Every peer, host included, applies changes in `OnUpdate` through a
  small applier table:
  - mesh: `Model.Load(Host.MountUrl(path, ".vmdl"))`, as at VotvMap.cs:1642;
  - material override;
  - holder `Enabled`;
  - light values.

  Late joiners get the whole dictionary for free. Fallback if a `NetDictionary` with `Poll` misbehaves in the trusted
  build: one `[Sync] string` blob plus a revision counter, the same mechanism as the existing string and bool syncs.
- **One-shots** (PlaySound2D, PlaySoundAtLocation, later particles): one `[Rpc.Broadcast] Fx(kind, path, pos)`,
  skipped while `_born < 1 s` (the VotvLightSwitch.cs:38,62 rule).
- **Trusted-build boilerplate:** `RequestUse` and `Fx` each need the hand-written `WrappedMethod`/`__rpc_Wrapper` block
  (pattern in VotvAtv.cs:244-259 and VotvLightSwitch.cs:84-99), plus the `IUpdateSubscriber` partial
  (VotvLightSwitch.cs:7). That is written **once for every translated class**, instead of once per hand port.
- **Player 0:**
  - Inside an RPC-started event, `GetPlayerPawn/Controller/CameraManager(0)` and `lib_C.getMainPlayer` return the
    instigator.
  - Otherwise (Delay or Tick resumes) they return the player nearest the actor.
  - The policy can be overridden per class, for example "all players" as the den port chose (docs/antibreather-den.md).
  - VotV calls player-0 functions 258 times in the dumped corpus, plus `getMainPlayer` 73 times, so this policy
    matters beyond the PoC.
- **Not handled**, the same as the hand ports: host migration, and replicating pending latents (they are host memory).
  The opt-in set must match on host and clients. Later the host should dictate it.

## 5. Proof of concept

### Targets

| Blueprint | Role | Why |
|---|---|---|
| `lightswitch_C` (objects/lightswitch) | Executes | Replaces `VotvLightSwitch.cs` (105 lines). `use()` (ug@575 → 388-565, 119, 179-284): Array_Get(@objects,0), interface cast, runTrigger(self,0), PlaySound2D, `@a = !@a`, SetStaticMesh(select). |
| `trigger_lightRoot_C` (objects/triggers/trigger_lightRoot) | Executes | Interface message target; arrays; push/pop loops; `updLig` → `setActive` on each lamp; latent Delays in `flick` and `loadAft` (1033, 1738, 2123) |
| `ceilingLamp_C` (objects/ceilingLamp) | Executes | `setActive` → `setVis` (SetVisibility, SetMaterial, Audio.SetActive); BeginPlay Delay(0) plus BindDelegate and AddMulticastDelegate on the gamemode bridge |
| `triggerBase_C` | Loaded as parent | Parent of all three. Not in the offline dumps, so it is read straight from the pak; that is the point of the exercise. Its census is the first job of M2. |
| `ambientLight_C` | Executes if its census is clean, otherwise bridged | `@ambs` entries get `setActive` too. The fallback bridge toggles the same Switched holder the hand port uses (`ReadControl` already adds `ambs`, WorldReader.cs:1205). |
| `door_C`, `antibreatherSPawner_C` | Decode and census only | Proves the reader on timelines, latent actions and spawns, and produces their missing-shim lists as the next work queue |

Why this chain: it is one visible behaviour with a hand port to compare against. It exercises cross-package
inheritance, interface messages, the flow stack, latent resume, delegates and a hub bridge. It needs no physics, AI,
UMG or spawning. `buttons_C` was rejected because it plays an AnimMontage (`CreateProxyObjectForPlayMontage`, offset
10).

### Shims (about 36)

- **Pure (KismetLib):** Not_PreBool, Add_IntInt, Less_IntInt, Greater_IntInt, GreaterEqual_IntInt, NotEqual_IntInt,
  Multiply_FloatFloat, Subtract_FloatFloat, MultiplyMultiply_FloatFloat, RandomFloatInRange, RandomIntegerInRange,
  RandomBoolWithWeight, Array_Get, Array_Set, Array_Add, Array_Append, Array_Clear, Array_Length, Array_LastIndex,
  Array_RemoveItem, IsValid, MakeLiteralText, Conv_TextToString, Delay.
- **Engine (VotvKismetShims):** StaticMeshComponent.SetStaticMesh, PrimitiveComponent.SetMaterial,
  SceneComponent.SetVisibility, SceneComponent.K2_GetComponentLocation, LightComponent.SetIntensity,
  LocalLightComponent.SetAttenuationRadius, GameplayStatics.PlaySound2D, GameplayStatics.PlaySoundAtLocation,
  Actor.IsChildActor (returns false).
- **Logged no-ops:** LightComponent.SetIESTexture, AudioComponent.SetActive (lamp audio components are not built).
- **Bridges:**
  - `lib_C.getMainGamemode` returns `KGamemode`, which has:
    - `allCeilingLights` (a list);
    - `usesp_light`;
    - the `powerChanged` multicast, recorded but not fired in the PoC;
    - `getObjectFromKey`, a registry lookup by `@key` that returns null when the key is unknown;
    - the `intComs_gamemodeBeginPlay` broadcast.
  - A player bridge for the `actionOptionIndex` caller.
  - Plus whatever lib_C helpers the `triggerBase_C` census turns up.

### Success criteria: live s&box comparison against the hand port

Setup: untitled_1, trusted DLL from `tools/build-mount`, `votv_kismet lightswitch_C trigger_lightRoot_C ceilingLamp_C`
(plus `ambientLight_C` if its census is clean), then reload the map. Use the HANDOFF test loop.

1. The load log shows the translated instance count per class, **0 decode faults and 0 preflight fallbacks**.
2. Aiming at a base switch shows **'Toggle lights'**, taken from the `lookAt` bytecode.
3. A press plays the click (2D, as VotV does it), swaps the plate to `lswitch_off`, disables the room's PointLight
   holders, and sets the lamp material slot to `inst_lightInt_off`. A second press restores all of it. **Neither
   press flickers**: in VotV a press does not flicker either (section 2 table).
4. `votv_kismet_flick <root>` (a debug ConCmd that calls lightRoot's own `flick` event) produces 1-4 random off/on
   pulses of 20-100 ms, then the lights settle in their prior state. This is the latent-scheduler check.
5. **Parity script:** a `run_csharp` probe presses every `lightswitch_C` (via Press or `votv_kismet_use <actor>`) in
   hand-port mode and in translated mode. For each switch it dumps the holder Enabled set, the plate model and the lamp
   slot material, then diffs the two runs. Only these documented differences are allowed:
   - initial state: from the pak (`@a`, root `@isActive`), where the hand port hard-codes `On = true`
     (VotvLightSwitch.cs:32);
   - 2D versus positional click;
   - the root's `@active` gate.
6. `votv_kismet off` plus a reload brings back `VotvLightSwitch` with identical behaviour. With the set empty, the
   scene object counts in the log match today's.
7. Idle VM time is under 0.1 ms per frame (`votv_kismet` stats). The trusted DLL and the whitelisted editor build
   both compile.
8. Offline: `probe kismet-check` reports 23,488 functions with 0 failures, and `probe kismet-test` passes.
9. Stretch (duo.sh): a client press changes lights on both peers, and a late joiner sees the current state with no
   click.

## 6. Milestones

| # | Step | Effort | Done when |
|---|---|---|---|
| M1 | `KismetReader.cs` plus ObjectFlags; `probe kismet-check`, `probe bp-disasm` | 3-4 h | 23,488/23,488 functions, 0 size, jump or skip mismatches, no unknown tokens. lightswitch use decodes to LocalFinalFunction(ExecuteUbergraph_lightswitch, 575). Class tails parse exactly to the export end (lightswitch_C 1025/1025, door_C 4386/4386). |
| M2 | `KismetVm.cs` plus `KismetLib.cs`; `probe bp-census` (reachable calls per class: core, bridged, BP, missing) and `probe kismet-test` with recording fakes | 4-5 h | lightswitch `actionOptionIndex` flips `@a` and records the trace Array_Get → runTrigger(self,0) → PlaySound2D(lightswitch) → SetStaticMesh. lightRoot `runTrigger(0)` reaches `setActive(@isActive)` on the fake lamps. `flick` schedules Delays with linkages 1092 and 88 and settles after the clock advances. The census of the PoC classes plus `triggerBase_C` and `ambientLight_C` lists every reachable key. |
| M3 | `VotvBlueprintActor.cs` and `VotvKismetShims.cs`: IPressable, `RequestUse` and `Fx` RPCs (trusted wrappers), Effects dictionary plus appliers, scheduler, engine shims, KGamemode and player bridges, ConCmds `votv_kismet`, `_census`, `_trace`, `_use`, `_flick` | 3-4 h | Both builds compile with 0 warnings and 0 errors |
| M4 | Map seam: `WorldData.Blueprints`, `BuildBlueprints`, component binding, Vars seeding, preflight and fallback, hand-port skips, Mergeable exclusion | 2-3 h | Empty set: identical scene. PoC set: N switches, roots and lamps translated, 0 fallbacks, no `VotvLightSwitch` on those plates |
| M5 | Live single-player test and parity diff; write a HANDOFF checkpoint; results in `build/verification/kismet/` | 2-3 h | Criteria 1-8 hold. The diff shows only the documented differences. |
| M6 (stretch) | duo.sh client press and late join; then wire `KGamemode.powerChanged` from VotvReceiver base power | 2-3 h | Criterion 9 holds. Base-power loss darkens translated lamps through their own `powerChanged` → `off()` bytecode. |

Total: about 15-19 h for M1-M5, plus 2-3 h for the stretch.

**After the PoC:** door_C, with timelines, RetriggerableDelay, overlaps and a deferred spawn, driven by its census list.
Then antibreatherSPawner_C, but only once the antibreather AI (636-line dump) is worth interpreting.

## 7. Risks

- **`triggerBase_C` and `ambientLight_C` are unread** (not dumped). Their UCS and BeginPlay may pull in more of lib_C or
  mainGamemode than planned. Mitigation: the M2 census runs before any s&box work, and any hub function it turns up is
  bridged.
- **Component addressing is the weakest seam.** Lights carry no component name. Merged and hidden meshes have no
  GameObject (CellPlan.cs:23-32, WorldReader.cs:991-997). Lamp audio components are never built. Shims on those are
  counted no-ops; check the counters in M5.
- **UE latent semantics are recalled, not verified:** same-uuid Delay ignored, RetriggerableDelay reset, Delay(0) runs
  next tick, timeline finish order. A parity difference may be a VM bug rather than a VotV difference.
- **Trusted build:** `NetDictionary` plus `Poll` is untested, and an RPC without its hand-written wrapper silently runs
  locally on a client. There is a fallback for each (string blob; the existing wrapper pattern).
- **Losses while opted in:** switch save state (VotvSave.World.cs:101,216), `RefreshPower` (VotvReceiver.cs:577), and
  readers in VotvAriral, VotvKerfur, VotvEventDirector and VotvKeypad do not see translated objects. The fix later is
  VotV's own `getTriggerData`/`loadTriggerData` (present in lightRoot and ceilingLamp) and `KGamemode.powerChanged`.
  Until then the opt-in set stays empty by default.
- **Opt-in mismatch:** if host and client have different sets, they build different scenes and the networked objects
  differ (inferred). Later the host should dictate the set.
- **Performance:** a tree walker with dictionary locals is fine for event-driven actors. 70 dumped Blueprints use
  `ReceiveTick`, so slot locals or a closure compiler are needed before scaling. Not measured yet.
- **Coverage is a long tail** (census below). Most classes stay hand-ported for a long time; strict preflight is the
  safety net.
- **Rules:** decoded ASTs exist in memory only. Census TSVs and traces contain names, counts and offsets, and stay
  under gitignored `build/` (as with `tools/kismet-dump/out/`). They must never be added to
  `tools/package-release.ps1`. Do not paste CUE4Parse code.

## 8. Open questions

Questions 1-5 are answered in the [M2 status](#m2--2026-12-03--vm-shims-census-headless-tests-done).

1. What does `triggerBase_C` do in UCS and BeginPlay, and does it implement `getKey`? (Answered by the M2 census.)
2. On untitled_1, are lightRoot `@lights` entries all `ceilingLamp_C`, or also other lamp classes? Is `ambientLight_C`
   interpretable?
3. Who fires lightRoot `flick` and ceilingLamp `blink` in VotV? It is probably mainGamemode or events, which are not
   dumped. That decides whether a bridge must call them.
4. Does `processKeys` run only after a save load? This is inferred from `loadTriggerData` filling `@lights_keys`. If
   it also runs on a fresh map, `getObjectFromKey` needs a real implementation in the PoC.
5. Which action index does the player send to `actionOptionIndex` for "use"? Check `getActionOptions` and the player
   Blueprint before M3.
6. Does `NetDictionary` with `SyncFlags.Query` work in the trusted DLL? (A Sandbox.Engine.xml:47891 entry exists;
   behaviour is untested.)
7. Should the opt-in set become a host-replicated value, and through which mechanism, given that no `[ConVar]` is
   used yet?

## 9. Census summary

Sources:

- A whole-pak walk by the scratch prototype.
- Statistics over 251 Blueprints with bytecode in `tools/kismet-dump/out`. That is about 10% of the pak's 2,473
  Blueprint classes (docs/votv-missing-inventory.md:23), biased toward objects, caves, umg and lib. Hub dumps are
  filtered (tools/kismet-dump/Program.cs ~100-104), so hub calls are under-counted.

**Whole pak:**

- 23,488 functions, 10.36 MB of script.
- Tokens 0x00-0x6B observed; none unknown.
- 1,218 distinct native import callees (78,623 calls).
- 204 other import functions (14,989 calls, mostly parent Blueprints).
- 2,646 distinct virtual function names (17,909 calls).
- By owner: KismetMathLibrary 294 functions and 35,174 calls; KismetArrayLibrary 20 and 9,080; GameplayStatics 56 and
  7,141; KismetSystemLibrary 73 and 6,903; Actor 57 and 5,245.

**Dumped corpus (251 BPs, 36,030 call sites):**

| Bucket | Sites |
|---|---|
| Engine | 26,386 |
| Own Blueprint | 5,840 |
| Other VotV Blueprints (lib, interfaces, objects) | 2,998 |
| Plugin natives | 498 |
| Unresolved | 199 |
| Delegates | 90 |
| `/Script/VotV` native (bpCodeLib) | 19 |

**Distinct functions needed to cover a share of call sites:**

| Scope | Distinct | 50% | 80% | 95% | 99% |
|---|---|---|---|---|---|
| External (all but own BP and delegates), 30,100 sites | 1,911 | 46 | 207 | 787 | 1,610 |
| Engine only, 26,386 sites | 898 | 34 | 135 | 370 | 665 |
| All, including own BP | 3,019 | 69 | 344 | 1,481 | 2,659 |

**Whole-Blueprint coverage curve:** a BP counts as covered when every one of its external calls is supported; calls
into other VotV Blueprints count as free.

| Top-N functions supported | BPs fully covered |
|---|---|
| 25 | 10% |
| 100 | 13% |
| 200 | 23% |
| 400 | 34% |
| 800 | 57% |
| 1,600 | 90% |

By difficulty tier (a rule-based classifier, so treat as rough): trivial only, 43 BPs (17%); plus moderate, 139 (55%);
plus hard, 217 (86%); plus plugin file/OS, 239 (95%). External sites by difficulty:

| Tier | Sites | Distinct | Examples |
|---|---|---|---|
| Trivial | 71% | 414 | math, array, string and text libraries; transform getters and setters; visibility; sounds; Delay |
| Moderate | 12% | 385 | deferred spawn, Text Format, timers, traces, GetAllActorsOfClass, DataTable lookups, timelines |
| VotV Blueprint | 10% | 845 | transitive translation or bridge cost, not new engine mappings |
| Hard | 5% | 170 | UMG, physics constraints, AnimMontage, AI and navigation, SaveGame, MediaPlayer, particles |

**Latent and async sites:**

- Delay 440, RetriggerableDelay 62, MoveComponentTo 12, DelayFrames 6.
- K2_SetTimerDelegate 99.
- Timeline calls 86.
- Deferred spawn 369.

**Per PoC target:**

| Target | Distinct opcodes | Native functions |
|---|---|---|
| lightswitch | 35 | 7 |
| ceilingLamp | 38 | about 15 |
| door | 46 | 57 |
| antibreatherSPawner | 40 | 30 |

The four together use 49 distinct opcodes; the whole corpus uses 60.

**Takeaway:** build the shim table on demand, driven by the classes we want to switch over, with `votv_kismet_census`
naming the gap for each class. A VM that "supports everything" is not a realistic first goal.
