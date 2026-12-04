# Physics sounds (impact, grab, damage, break, scrape, step)

VotV 0.9.0n. Offsets are Kismet bytecode offsets from `probe bp-disasm`: `PI@` is
`objects/components/comp_physicsImpact`, `MP@` is `ExecuteUbergraph_mainPlayer`, other functions are named.
The native impact maths is in [physics-impact.md](physics-impact.md).

## Where the sound set comes from

1. `comp_physicsImpact.getComponentPhysmat` (@0..374): the component's `physmat_override` if set, else `physmat`
   when `customPhysmat`, else `hitComponent.GetMaterial(0).GetPhysicalMaterial()`. UE returns
   `/Engine/EngineMaterials/DefaultPhysicalMaterial` when no material in the parent chain sets one (BaseEngine.ini;
   VotV's DefaultEngine.ini does not change it).
2. `setPhysSoundData` (@5..659) stores `lib.physSound(that)` in `physSoundData`. `pTypes_destroy` (keyed by the
   prop's static mesh), `custom_effectBreak` and `custom_effectDamage` only swap the particles. Init runs it at
   `PI@4742`; a component with `noSounds` gets the default struct (`PI@4767`).
3. `lib.physSound(physMat)` (`main/lib`, @0..572): `GetDisplayName(physMat)` as a row name of
   `main/datatables/list_physSound`. Found: that row, return true. Not found, or no physMat: return false and
   `{step = foot_def_Cue, particles_damage = eff_woodDamage, staticSound = true}`, every other field None. So a prop
   whose physical material is not a row makes **no** impact, grab, damage, break or scrape sound.

`list_physSound` (`struct_physSound`, 55 rows: grass, plastic, metal, silent, wood, vehicle, concrete, paper, food,
cup, bag, battery, gravel, ball, sball, device, gold_s, body, metal_grate, slide, glass, gold, balloon,
concrete_massive, flesh, concrete_slide, dirt, metal_hollow, can, kerfusWheel, rubber, concrete_massive_float,
concrete_float, plastic_hollow, coal, fruit, snow, sand, goop, soft, wood_crate, cardboard, rock, chainlink,
metal_small, metal_sheet, paintcan, doohickey, drywall, tile, metal_barrel, wood_log, rock_float, bottle, carpet).
Columns: `step`, `impact`, `soft`, `damaged`, `destroyed`, `scrape` (sound assets, mostly SoundCues),
`particles_damage`, `particles_destroy`, `staticSound` (bool), `pTypes_destroy` (map static mesh to particles).

## Which column plays

| Column | Who plays it | Rule |
| --- | --- | --- |
| `impact` | native `bpCodeLib.processPhysImpact`, called from `hitCpp` (`PI@11599`) | `\|NormalImpulse\| > 10` (`PI@10891..10962`) and `canHit_0`; plays at the hit gate `20(0.05X)^4 >= 40` at `hit.Location + 10·Normal`, volume `clamp(sqrt(0.0025X), 0.01, 1)`, pitch 1, `att_default`, `physicsConc`. A counted hit clears `canHit_0` (`PI@11835`), `restoreHit` re-arms it after 0.1 s (`PI@6030..6053`). |
| surface `impact` (`staticSound`) | `PI@6170..7162`, after a counted hit | Only when the camera is within 85 m (`dist`, `PI@11407..11526`). If the struck component is **not** simulating physics and this prop's row has `staticSound`, `lib.physSound(hit.PhysMat)` of the struck surface; if that is a row, its `impact` plays at `hit.Location + 10·Normal`, volume 1, pitch 1. |
| `soft` | `mainPlayer.pickupObject` grab (`MP@99610..100337`) | `lib.physSound(hit.PhysMat)` of the grab trace; if a row, `soft` at `hit.Location + 10·Normal`, volume 0.5, pitch 1, `att_default`. Nothing otherwise. |
| `damaged` | `impactDamage`, still alive (`PI@9989`) | At the bounds centre, volume 1, pitch 1, `att_default`, plus `particles_damage`. |
| `destroyed` | break (`PI@8437`) | At the bounds centre, volume 1, pitch 1, plus `particles_destroy`. |
| `scrape` | `hitCpp` while sliding (`PI@11851..13066`, native `bpCodeLib.scrapingMath`) | A looping sound attached to the component; target volume `clamp((\|Δspeed\|/2000)^0.5, 0.3, 2)` interpolated at speed 10 (`PI@1389..1705`), played at `vol·1.5`, pitch `(vol/2)^3 + 1` (`PI@1732..1941`); optional `eff_scrapeDust`. |
| `step` | `mainPlayer.stepOn` (@895..1159) | Trace under the feet, `lib.physSound(hit.PhysMat).step`, 2D, volume `clamp(MaxWalkSpeed/400, 0, 2)`. |

Also seen but not ported here: `mainPlayer.kick` (@865..1615) plays the kicked prop's `impact` at volume
`(v/800)^5·800/1600`, `att_small`; `mainPlayer.attack` (@2637..2919) plays the struck surface's `impact` at volume 1.

## What the port does (2026-12-03)

- `VotvModel.Build` records each built mesh's material index 0 package; `VotvModel.PhysicalMaterial(model)` walks it
  and its parents (`WaterBuoyancy.PhysicalMaterial`) once per material and caches the name; `VotvModel.PhysSound(model)`
  returns the `list_physSound` row (`VotvCatalog.PhysSounds`, read from the pak) or `VotvCatalog.DefaultPhysSound`.
  `VotvBuoyancy` uses the same lookup.
- `VotvPhysicsAudio` (impact): the row's `impact`, plus the struck surface's `impact` at volume 1 when the other body
  is not dynamic and the row has `staticSound`. Pitch 1, `att_default`. The hit gate and loudness are still the
  port's closing-speed ramp (45 to 350 in/s, volume 0.25 to 1), not X; re-arm 0.1 s. The simulating machine plays it
  for everyone, as before.
- Grab (`VotvInteract`): the row's `soft` at volume 0.5. Silent for the default row, as in VotV.
- `VotvBreakable`: the row's `damaged` and `destroyed`, volume and pitch 1 (prop_vent keeps its own
  `metal_heavy_impact`). Host plays for everyone, as before.
- Footsteps (`VotvMovement.Step`): a mount-built mesh with a row uses its `step` cue; everything else (landscape,
  merged scenery, BSP, water) keeps the name table in `VotvFootsteps`.
- Self-check: `probe physsounds [filter]` prints the physical material and the `impact`/`soft`/`scrape` paths per
  list_props mesh and fails unless garbageBin2 is a metal row, the wastebasket, safe, crate, cardboard box and beer
  bottle all resolve to rows, and every row sound is a pak asset under `/Game/audio/`.

## Left out

- `scrape`: the port has no sliding-contact audio.
- Particles (`particles_damage`, `particles_destroy`, `pTypes_destroy`, scrape dust).
- `physmat_override` / `customPhysmat` set by a Blueprint, UE override materials on placed components, and the
  BodyInstance physmat the grab trace would see. 166 of 2471 list_props rows resolve to no row (no mesh, or a physmat that is not a row) (server,
  telescope, toilet and sink are `marble` or none) and are silent unless one of those overrides applies in VotV.
- The impact loudness from X (needs the native strength on the simulating machine; today only the host computes it
  for damage), the 85 m camera gate, `physicsConc` concurrency, kick and melee impact sounds.
- Footsteps on landscape layers and merged static scenery.
