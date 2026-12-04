# Water buoyancy (props in lakes and rivers)

Report that started this: a metal safe (`prop_safe_C`) bobbed on the lake. In VotV it sinks.

## What VotV does

The code that runs is **native C++**, not the `waterVolume_C.boy` Blueprint. `boy` (and `waterFloatMaster.bo`) have no
callers anywhere in the pak. They are leftovers of an older Blueprint version. The `0.975` velocity damping and the
`mass * b * 200 * clamp(depth / r)^3` corner force exist only in that dead code.

1. **Entering.** `waterVolume_C`'s Box begin-overlap (`ExecuteUbergraph_waterVolume` @3367 → @1886) calls
   `waterFloatMaster.addObj(@depth_w, actor)`. `@depth_w` is the world Z of the `surfacePlane` component (@1558-1731),
   which sits at relative Z 50 on a box of extent 50, so it is the top of the box.
   `addObj` (@26-1497) keeps only actors whose root primitive simulates physics, plus pawns. It adds them to
   `actorsInWater`, `actorsDepth` and `actorsBoyoancy` (-1 for now), calls `extinguishFire`, and sets
   **LinearDamping 2 and AngularDamping 3** (@1521-1632). Skeletal meshes get angular damping per socket instead
   (@869-1416). `Remove Obj` puts back 0.01 and 0 (@1368, @1409).
2. **Choosing b.** `waterFloatMaster.makeBoyancy` (@0-1384) works out b for each actor:
   - First, `int_objects.overlayBoyancy` can override it (@439). Only `prop_fish` uses this: a live fish gets 0.
   - Otherwise the root's `BodyInstance.PhysMaterialOverride` is used (@893-967).
   - Otherwise it is `GetMaterial(0).GetPhysicalMaterial()` (@1018-1205). For a material instance, Unreal returns the
     instance's own PhysMaterial, or failing that its parent's.
   - The physical material then goes through `lib.getBoyoancy(phys, component)`, a map literal:

   paper 0.5, wood 1.2, ball 3, plastic 0.75, cup 1, bag 1, metal_barrel 2, vehicle_floatie 2, rubber 0.6,
   concrete_massive_float 1, concrete_float 1, plastic_hollow 2.5, wood_crate 1.2, wood_log 1.2, cardboard 0.5,
   drywall 1, fruit 1, rock_float 1, flesh 0.5, body 0.5. Any other physical material gives **0**. A
   SkeletalMeshComponent gives 1.

   `prop_wireComponent_floatie` writes into `actorsBoyoancy` directly.
3. **Every tick.** `waterFloatMaster` ReceiveTick (@2000-2135) calls the native
   `bpCodeLib.boyoancy(actorsInWater, actorsSurface, actorsBoyoancy, boxes, centerUnderwaterCompare/Copy,
   powerDepth = 3, maxPower = 300, riverSplines, riversRadiusIn/Out, riversForce, damping = 1 + 3·dt, floatTimers)`.
   It is in `VotV-Win64-Shipping.exe` (image base 0x140000000), exec thunk 0x141129560, body 0x14111E2A0. For each actor
   it does the following:
   - It fires the enter/leave-origin events when the bounds centre crosses into a water box.
   - **If b == 0 it skips the actor** (0x14111E64E): no force at all, so the body only has the damping from `addObj`.
   - It skips the actor if it is a duplicate or does not simulate physics.
   - **River push** (0x14111E710-0x14111E933). For each river spline it takes the distance from the bounds origin to
     the spline. Inside `radius_out` it adds
     `spline direction · MapRangeClamped(1, 0,1, 0, rOut/(rOut-rIn)) · force · mass · 0.5`. It averages these over the
     rivers and calls `AddForce`.
   - It then calls `boyoancyForce(root, b·mass, surfaceZ, 3, 300, damping)` (0x14111EAF0).
4. **`boyoancyForce` on a static mesh** (0x14111EB80-0x14111EFDD). It takes the 8 corners of `StaticMesh->GetBounds()`
   (local extent), scaled and rotated by the component and centred on the component's world bounds origin. For each
   corner, with `d = surfaceZ - corner.Z` in cm:

   ```
   f = trunc(clamp(d³ / 3², 0, 300)) + d          // the int clamp is cvttss2si + clamp to [0, maxPower]
   F = clamp(trunc(f · b · m), 0, trunc(100 · m)) · (b + 1)
   if F > 1: AddForceAtLocation((0, 0, F), corner)
   ```

   There is no velocity damping on static meshes here. Their damping is the 2 and 3 from `addObj`.
   - For a skeletal mesh (0x14111F0A0-0x14111F274), each bone gets an acceleration of
     `(0.0004·b·m + 0.04) · clamp(trunc(f·b·m), 0, 10000) · N` at the bone's Z. N is an int read from the SkeletalMesh
     asset (+0x1D8, not identified). After that, the bone's linear and angular velocity are divided by `1 + 3·dt`.

### What this means

- A body of mass m with every corner deep gets at most `8 · 100m(b+1)`, which is `0.816 (b+1)` times its weight
  (`m · 980`). Any b above about 0.23 floats, so every value in the table floats.
- The safe body's material resolves to `metal_grate`, which gives b = 0, so it sinks.
- Probe results (`probe buoyancy`):

  | Item | Physical material | b |
  | --- | --- | --- |
  | Wooden crates (`crate`, `wbox`, `oldcrate`) | `wood_crate` | 1.2 |
  | Garbage plastic bottles (`g_bottle_*`, `g3_bottle_*`) | `cup` | 1 |
  | Gas can | `metal_barrel` | 2 |
  | Soccer ball | `ball` | 3 |
  | Glass beer bottles and molotov | `bottle` (not in the table) | 0, they sink |

- Example: a wooden crate, b = 1.2. Each fully deep corner gives `220m`, so the 4 bottom corners give `880m`, which is
  less than the weight `980m`. The top corners must supply `25m` each:
  `trunc(f · 1.2 · m) · 2.2 = 25m` gives `f ≈ 9.5`, which gives `d ≈ 3.7 cm`.
  So the crate floats with its top about 4 cm under the surface.

## What ours does (2026-12-03)

`VotvMap.BuildWater` still makes each water box a `"water"`-tagged trigger box, so the player still swims. It no longer
adds s&box's `WaterVolume`. Instead, the `Water` root gets `votv/Code/Components/VotvBuoyancy.cs`, which runs on fixed
update over the bodies touching any water box. It skips proxies, so it runs on the host or on the client that owns a
carried body.

- **VotV props.** A body counts as a VotV prop when it has a non-skinned `ModelRenderer` on the same object, is not
  the ATV, and its material 0 is a pak material. Material 0 is the slot-0 override, else `MaterialOverride`, else the
  model's first material.
  - On entering, it gets VotV's damping 2 and 3. The body's own damping is restored when it leaves.
  - b is `WaterBuoyancy.Of(WaterBuoyancy.PhysicalMaterial(pak, material))`, in `votv/Code/Unreal/WaterBuoyancy.cs`.
    That reads the instance → parent chain's `PhysMaterial` and the one table. It is cached per material.
  - Each tick, if b > 0, the force above is applied at the 8 corners of `Model.Bounds` with VotV's truncations. The
    surface is the top of the highest water box the body touches.
- **Everything else** (players, kerfurs, the ATV, skinned bodies, non-pak models) gets exactly what `WaterVolume` gave
  before: `Rigidbody.ApplyBuoyancy(plane at the box centre, 1000, 0.1, 0.5)` once per box.
- **No per-frame allocation per body.** Bodies are tracked in one dictionary with a tick stamp, materials are cached by
  `ResourcePath`, and corner maths runs only for bodies touching water.

### Units

- Depth: `d_cm = (surface_in - corner_in) / UnrealSpace.Scale`, which is `Δz · 2.54`.
- Mass: kg on both sides. We use the s&box body mass (capped at 35 kg, `VotvModel.MaxPropMass`). VotV's force is
  proportional to m, so the acceleration does not depend on mass, apart from the integer truncations.
- Force: VotV's F is in kg·cm/s², and its gravity is 980 cm/s². A plain unit change would be
  `F_in = F_cm / 2.54 = 0.3937 F_cm` kg·in/s². Props here fall under the scene's gravity, which is s&box's 800 in/s²
  unless something changes it; only the player is scaled to VotV's 385.8 in/s².
  - With the plain conversion, a crate (b = 1.2) would get at most `0.816 · 2.2 · 385.8/800 = 0.87` of its weight, and
    every table value under about 1.54 would sink.
  - So the force is scaled to the scene's gravity: `F_sbox = F_cm · g_scene / 980`. At `g_scene = 800` this is
    `0.816 F_cm`. At VotV's `385.8 in/s²` it is `0.3937 F_cm`, the exact unit conversion.
  - This keeps VotV's float or sink outcome and its float depth. Bobbing and sinking happen about 2× faster under
    s&box gravity. With damping 2, the terminal sink speed is `g / 2`: 400 in/s here, 193 in/s in VotV.

## Not done

- **River push.** It needs `riverFlow_C` splines (`radius_in`, `radius_out`, `force`, defaults 500, 1000 and 1000) read
  into `WorldData`, plus closest-point and direction on the spline. That is not small, and the river carries nothing yet.
- **Skeletal and ragdoll per-bone rule.** Bodies with a skinned renderer keep `WaterVolume`'s buoyancy, as before.
  `ModelPhysics` ragdoll bones have no `Rigidbody`, so neither the old nor the new code puts water forces on them.
- **`BodyInstance.PhysMaterialOverride`.** It is set only in about 30 Blueprints (sled, scrapbox, laptop, roomba, ATV,
  firetank…). It is not read, so those use their material slot 0.
- `overlayBoyancy` (a live fish = 0), the floatie wire component, `extinguishFire` on entering, splash and wade sounds,
  and the centre-underwater events.
- When a body is in two water boxes, VotV uses the depth of the first box that added it; we use the highest surface.
- The physical material comes from the mesh's material index 0 as the mount built it (`VotvModel.PhysicalMaterial`,
  shared with the physics sounds); renderer material overrides are not read.
- Bodies that are not VotV props still float about the **box centre**, which is where `WaterVolume` put the plane. This
  behaviour is unchanged.
- `VotvPhysicsAudio` uses the same lookup for `list_physSound` ([physics-sounds.md](physics-sounds.md)).

## Checks

- `probe buoyancy [filter]` lists `list_props` meshes with their physical material and b. It self-checks the safe (0),
  crate (1.2), plastic bottle (1), gas can (2) and soccer ball (3), and exits 1 on a mismatch.
- Compile-checked only. In game, check that:
  - the safe sinks and a crate floats nearly submerged;
  - Sandbox props and the player behave as before;
  - mount props get VotV buoyancy (a model not built by `VotvModel.Build` keeps s&box buoyancy).
