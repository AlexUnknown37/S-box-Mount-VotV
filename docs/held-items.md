# Held items: VotV vs the mount

Two cases: an item **in hand** (taken from the hotbar) and a prop **carried** with the physics grab.
Units: Unreal is cm, +X forward, +Y right, +Z up. s&box is inches (1/2.54), +Y left. The mount mirrors Y
(`UnrealSpace`), so an Unreal quaternion (x, y, z, w) becomes (-x, y, -z, w) in s&box.
Rotators below are printed (pitch, yaw, roll).

## 1. In hand: what VotV does

Sources: `VotV/Content/main/mainPlayer` (`bp-disasm` function `updateHold`, `dump` component templates),
`main/datatables/list_weapons`, `meshes/viewmodel/*`.

- `updateHold` reads `saveSlot.hold[0]`. If `list_weapons` has a row for the prop name, it plays that row's
  `montage` on `arms` (`beginArmAnim`, offset 466). Otherwise it uses `FP_crowbar_Skeleton_Montage`
  (offset 2251; `armLength` 200, default `struct_weapon`).
- At offset 1023 it spawns the prop's class at `MakeTransform((0,0,0), (0,180,0), (1,1,1))`.
  At offset 1628 it attaches the spawned actor with `K2_AttachToComponent(@weapon, None, KeepRelative ×3)`.
  The actor keeps yaw 180 and scale 1 relative to `weapon`. Its collision is turned off (offset 2000).
- Component tree, from the SCS nodes:
  `CollisionCylinder → crouchRoot → lag (SpringArm, length 0, bUsePawnControlRotation, RelativeLocation (0,0,70))`.
  - `lag → cameraRoot → Camera` (FieldOfView 100). Camera and cameraRoot have no offset.
  - `lag → viewmodel` (RelativeLocation (0,0,-60)) `→ arms_lag` (SpringArm, length 0, rotation lag 25) `→ arms`.
    `arms` is a SkeletalMesh `FP_arms` with RelativeLocation (0,0,-85) and RelativeRotation (0,90,0),
    `bHiddenInGame` True: the arms are never drawn.
  - `arms → weapon` (StaticMesh, AttachToName `weapon_R`, RelativeRotation (0,180,0), `bHiddenInGame` True)
    `→ wSubmesh`.
- `weapon_R` is a bone of `FP_arms` (no socket assets). `FP_arms_Skeleton_AnimBlueprint` only feeds
  `DefaultSlot` (no IK). So the item's pose is the montage's first segment (`idle`) on the `FP_arms` reference
  skeleton.
- `list_weapons` montage per row:
  - crowbar for most rows.
  - `FP_shovel` for shovel and paddle.
  - `FP_fireExt` for fireExt, bucket, watercan, lanterns, lamp, toolbox and sleeping bags.
  - `FP_metalDetector` for mdetect.
  - `FP_digitalmap` for map_0, slab_* and handradar.
  - `FP_mop` for mop and broom.
  - `FP_rake`, `FP_ritualKnife` and `FP_suitcase` for their own rows.
- Result: the prop's own origin and axes sit exactly on `weapon_R`, because the two yaw-180 turns cancel.
  The only per-item data is the montage. VotV adds `arms_lag` rotation lag (speed 25) and a walk bob
  (`viewmodelBob`, ubergraph ~57400) on `arms_lag`.
- Base `prop_C` hold hooks (`playerHoldPre/Post`, `setPropProps`) do not move the actor.
  Subclass overrides were not checked.
- Third person: VotV has none. `playermodel` gets nothing attached.

## 2. Carried (physics grab): what VotV does

Sources: mainPlayer ubergraph offsets 94202–95541 (grab), 71075–71317 (tick), 44331/45450 (wheel),
48494–51609 (rotate), 96387–97587 (heavy); template `grabHandle`.

- Grab: `GrabComponentAtLocationWithRotation(comp, bone, GetCenterOfMass, comp rotation)`.
  - `grab_speed = clamp(1000 / mass, 5, 100)` becomes the handle's `InterpolationSpeed`.
    The `grab` timeline eases it in (offset 102855).
  - `grabLen = clamp(dist(bounds origin, Camera), 0, 150)`.
  - `grabrot` (child of the capsule, so it follows yaw only) takes the prop's world rotation.
    With the `grabKeepUp` setting it is snapped to 4 directions.
- Tick: target = `Camera.loc + Camera.forward * grabLen`, rotation = `grabrot`.
  Handle settings: LinearStiffness 100, LinearDamping 25, AngularStiffness 1000, AngularDamping 50.
- Wheel: `grabLen ± 10`, clamped 50..150. RMB + mouse turns `grabrot`.
- Heavy: a prop's `switchToHeavyDrag` returns true for heavy props.
  - These attach to a soft `heavyGrab` constraint to `grabComp` (on the camera, drive stiffness 15, damping 10).
  - With sprint they attach to `heavyPull` / `heavyPull_loc` instead.
  - A heavy prop is dropped past 200 cm of flat distance (offset 99289).

## 3. The mount before this change

- In hand (`VotvTools.ShowHeld` / `Pose` / `PlaceHeld`): our own per-kind table of turns, grip fractions of the
  mesh bounds and a shrink-to-size (10–26 in). A per-kind hand spot (16–20 in forward, 7.5–9 in right,
  7–9 in down), framed at an 88° view. Hand-made swing curves per tool. Nothing was read from the pak.
  Other players saw nothing in anyone's hand.
- Carried (`VotvInteract`): already a port of section 2. Mass centre, eye + forward × distance, 50–150 cm
  (`HoldMin/HoldMax` 19.7–59 in, step 3.9 in), yaw-relative rotation, follow `clamp(1000/mass, 5, 100)` with
  the 0.5 s ease-in, heavy drag. It is velocity-driven instead of a stiffness-100 handle.

## 4. After

- **Non-tool items, first person** (`VotvTools.VotvHandPose`): computed at run time from the pak, exactly as in
  section 1. Steps:
  - Read the `list_weapons` row's montage; with no row, use the crowbar montage.
  - Its first `AnimSegments` entry gives the idle sequence. Sample it at `AnimStartTime` on `FP_arms`'s
    reference skeleton.
  - Take `weapon_R` in component space, then `ArmsYaw` (yaw 90) and drop 145 cm.
  - Cache the result per montage.
  - The item is drawn at scale 1 with no shrink. A non-tool swing still rocks it about that point.
  - It is framed for VotV's camera FieldOfView 100 (half-angle 50°, the old code used 44°).
  - Constants in code, from the Blueprint: viewmodel -60, arms -85 / yaw 90, the `FP_arms` mesh and the
    crowbar montage path.
- **Swung tools** (`VotvItemKindExtensions.Swings`, next to `VotvItemKind`):
  - These are Crowbar, Hammer, Wrench, Shovel and Tool, i.e. what `StartMelee` swings.
  - The user asked that they follow s&box's crowbar instead of VotV, so first person rebuilds Sandbox's
    `weapons/crowbar/crowbar_vm.prefab`. It is `models/weapons/sbox_melee_crowbar/v_crowbar.vmdl` (animgraph)
    with `models/first_person/v_first_person_arms_human.vmdl` bone-merged (body groups 21).
    It is framed like Sandbox `ViewModel` (FieldOfView 90).
  - `v_crowbar` has the crowbar mesh baked in. Its renderer is therefore kept off both render layers: it still
    animates, so only the arms draw. The VotV tool is parented to its `hold_R` bone object.
  - On each swing (`StartMelee`) the rig gets `b_attack_has_hit` (a reach-105 aim trace) and `b_attack`,
    as Sandbox `MeleeWeapon.OnShootEffects` does.
  - Our swing timing, hit and dig logic are unchanged. If the Sandbox assets do not load, the tool falls back
    to the VotV placement.
- **On the hold bone** (`OnHoldBone`): the item is turned yaw 180, the rotation Sandbox's `crowbar_wm` uses on
  `hold_r`. Its **grip** is put at the bone. The grip is VotV data: the palm is where the crowbar idle has
  `weapon_R` relative to `hand_R` (10, -3, 0 cm in `hand_R` space). The same `hand_R` offset in the item's
  montage gives the grip in item space. It is 0 for every crowbar-montage item, and a point on the shaft for
  the shovel.
- **Third person, everyone** (`VotvWorldSync.Held.cs` + `VotvTools.ShowInHand / SwingInHand / PlaceInHands`):
  - On equip, unequip and every 5 s while holding (for late joiners), the holder broadcasts
    `ShowHeldItem(model path, prop id, swings)` through the `VotvWorldSync` hub. This is the same relay as
    `TieRope` / `MeleeContact`; offline it is a local call.
  - Every machine, including the sender, keeps one game-layer `ModelRenderer` per player. Each frame it is placed
    on that player's citizen `hold_R` and the body gets holdtype `melee_weapons` (tools) or `holditem`
    (anything else). These are the citizen options the engine's `CitizenHoldTypes` maps Swing/Item to.
  - It is set the way `PlayerController.UpdateWeaponHold` does for both graph kinds.
  - `StartMelee` broadcasts `SwingHeldItem()`, which triggers the body's `b_attack`.
  - The model path is accepted only for `mount://votv/` or `models/`. Our own body shows it only in third person.

## 5. Differences that remain

| | VotV | Mount |
|---|---|---|
| Arms in first person | hidden; the item floats | non-tools: same; tools: s&box arms (by request) |
| Tool pose and swing | montage idle/attack on `weapon_R` | s&box crowbar graph on `hold_R` (by request) |
| `arms_lag` rotation lag 25 and walk bob | yes | not ported |
| Depth | world geometry, clips walls | overlay layer, never clips; framed for FOV 100 / 90 |
| Item scale | actor scale 1 | model at scale 1 (a stashed prop's own world scale is ignored) |
| Animated montage idles | 2-frame idles | frame 0 only |
| Carry | physics handle, stiffness 100 / damping 25 | velocity drive at the same follow speed |
| Carry start distance | `clamp(d, 0, 150)` from bounds origin | `clamp(d, 50, 150)` from mass centre |
| `grabKeepUp` setting | snaps to 4 directions | not ported |

## 6. Worked example: `orderBox` (no list_weapons row, so the crowbar montage)

1. `FP_crowbar_crowbar_idle`, frame 0, on the `FP_arms` reference skeleton, gives `weapon_R` in `arms` component
   space: (26.750, -35.311, 118.836) cm, quaternion (0.04959, -0.06945, -0.67744, -0.73061).
   `hand_R` is at (26.624, -34.028, 108.476).
2. `weapon` yaw 180 and the actor's yaw 180 cancel, so the item equals `weapon_R`.
3. `arms` yaw 90 maps (x, y, z) to (-y, x, z), giving (35.311, 26.750, 118.836).
   Then `arms` z -85 and `viewmodel` z -60 are added.
4. Camera-local Unreal: **(35.311, 26.750, -26.164) cm**, quaternion **(0.08418, -0.01405, -0.99564, -0.03759)**.
   That is 35.3 cm ahead, 26.75 cm right and 26.2 cm below the eye. The item's +X faces back at the camera,
   (-0.983, 0.072, -0.169), and its +Z points up, (-0.167, 0.034, 0.985). It is yawed about 180° and tipped
   back about 10°.
5. s&box camera-local (mount): **(13.902, -10.532, -10.301) in**, Rotation **(-0.08418, -0.01405, 0.99564, -0.03759)**.
   The item's forward is (-0.983, -0.072, -0.169) and its up is (-0.167, -0.034, 0.985). The grip is (0, 0, 0).
6. On screen it sits at the lower right, front face toward the player. Depth is scaled by
   `tan(50°)·(9/16) / tan(vfov/2)` (or `tan 50° / tan(hfov/2)` for a horizontal-FOV camera). At an s&box
   horizontal FOV of 100 the scale is 1 and the numbers above are exact.

Shovel (tool) for comparison:

- `FP_shovel_shovel_idle` puts `weapon_R` at camera-local (25.931, 5.551, -27.452) cm. This is only for the
  fallback; the s&box rig is used.
- The grip in shovel space is (-0.944, 10.286, -19.493) cm, which is (-0.372, -4.050, -7.675) in.
- On `hold_R` the shovel's origin goes to `-(yaw180 · grip)` = (-0.372, -4.050, 7.675) in, turned yaw 180.

## Needs an in-game look

- The tool rig:
  - whether `v_crowbar`'s mesh really stays hidden while it animates;
  - whether the arms bone-merge and draw;
  - whether `hold_R` bone objects appear;
  - whether the yaw-180 grip orientation looks right per tool (hammer face, crowbar hook, shovel blade).
- Non-tools at VotV's spot (lower right, front facing the player). Bucket-type items hang far below the hand,
  as in VotV's fireExt idle.
- Third person: the item on another player's hand, holdtype `melee_weapons` / `holditem` taking effect, and
  `b_attack` swings. Test host to client, client to host and client to client, plus a late joiner within 5 s.
