# VotV cave generator

Recovered from the installed UE 4.27 cook in `VotV-WindowsNoEditor.pak` (v11, 8,170,868,477 bytes). Package and function names below identify cooked evidence. Kismet offsets are in-memory bytecode offsets, in decimal. Coordinates, radii, and lengths are Unreal centimeters. Rotation angles are degrees in Unreal's convention. This was an offline read of the cook and the shipping executable.

## Entry and growth

The growth loop is in `/Game/objects/caves2/caveSplineMaster`, in `ReceiveBeginPlay`, `genSeg`, `ExecuteUbergraph_caveSplineMaster` and `processSplines`. `/Game/maps/sublevels/sl_caves` exports `caveSplineMaster_2` and its `gen` arrow. The master has no cooked construction-script function.

```text
BeginPlay:                                             # ubergraph 4510
    segmentNames = list_caveSplines.rowNames()
    for name in segmentNames:
        if list_caveSplines.tryGet(name, out row):
            row.name = name
            allSegments.add(row)
    initial = Spawn(caveSplineSplit, gen.worldTransform) # class-default data
    leaves.addAll(initial.spawn())                      # left, forward, right
    genSeg()

genSeg:                                                # ubergraph 5637
    Delay(0)                                            # latent; resume at 15
    active = Cast<Point>(FindNearestActor(camera(0).location, leaves))
    if distance(camera(0).location, active.location) > 10000:
        genSeg()
        return
    leaves.remove(active)
    if !valid(active): return

    processSplines()                                    # reads old gen.worldZ
    row = activeSpline
    len = RandomFloatInRange(row.length.x, row.length.y)
    scale = RandomFloatInRange(row.scale.x, row.scale.y)
    gen.worldScale = (scale, scale, scale)
    zBias = clamp(gen.worldZ, 0, 1000) / 1000
    yaw = RandomFloatInRange(row.turn_yaw.x, row.turn_yaw.y)
    pitch = RandomFloatInRange(row.turn_pitch.x, row.turn_pitch.y)
    turn = MakeRotator(roll=0, pitch=pitch, yaw=yaw)
    aim = VectorToRotator(Forward(TransformRotation(active.transform, 2 * turn)))
    p = clamp(lerp(aim.pitch, -45, zBias), -90, 90)
    newPitch = lerp(p, -0.5 * p, abs(p) / 90 * 10)        # lerp extrapolates
    gen.worldPosition = active.location + Rotate(turn, active.forward) * len
    gen.worldRotation = MakeRotator(aim.roll, newPitch, aim.yaw)

    if RandomBoolWithWeight(0.25)
       and !SphereOverlapActors(gen.worldPosition, 5000, WorldStatic, caveSplineSplit):
        split = Spawn(caveSplineSplit, gen.worldTransform, data=row, parentSegment=active)
        branches = split.spawn()
        leaves.addAll(branches)                         # left, forward, right
        dummy = Spawn(row.segment, gen.worldTransform, data=row, skipColl=true)
        for branch in branches: branch.setSegs(next=null, prev=active)
        active.setSegs(next=dummy, prev=null)
        prev.upd(true, zero)                            # master.prev, can be null
        active.upd(true, zero)                          # blocked outputs ignored
        genSeg()
        DestroyActor(dummy)
        return

    child = Spawn(row.segment, gen.worldTransform, data=row, len=len)
    child.tangentStrength = len / 400 * row.tangentStrength
    active.setSegs(next=child, prev=null)
    child.setSegs(next=null, prev=active)
    s2 = prev.actorScale                                # previous master prev
    prev = active
    active = child
    blocked = prev.upd(true, s2 + 1)                    # plugSize has no downstream read
    genSeg()
    if blocked: DestroyActor(child)
    else: leaves.add(child)
```

`Spawn` here is Blueprint deferred spawn with the class-default collision handling override (0). The supplied properties are set before `FinishSpawningActor`. The tangent-strength assignment on a linear child is after finish. `genSeg()` above queues its latent continuation, so the following array add or actor destruction happens before that continuation. There is no explicit generation budget, maximum depth or terminal count in this graph. It stops scheduling on the invalid-active guard and keeps checking a distant valid frontier. The built-in `FindNearestActor` and Kismet null-context rules apply on an empty or stale frontier. The master fills `allSegments` at startup, and `processSplines` reads the data table directly. Initial arrow position is `(2600, 1300, 0)`, with identity rotation and uniform scale 2.5.

### Row selection and random draws

`caveSplineMaster.processSplines` (5–832, 833–1089, 1164–2148):

1. For a valid tip, enumerate the keys and corresponding values of `tip.data.childSegments` in map order. Resolve each key in `list_caveSplines` and skip missing rows.
2. Test the candidate row against the **previous** position of the master arrow. `both` always passes. With `z = gen.worldZ` and `(point, extend) = row.spawnHeight_point-extend`, `up` requires `z > point && (z < z + extend || extend == 0)`. `down` requires `z < point && (z > z - extend || extend == 0)`. The second comparison really uses `z ± extend`; every shipped extend is zero. Height direction filters candidates. Pitch draws use the row's pitch range.
3. Pass the eligible weights to `weightedRandomV2` and use its output as the index into the parallel eligible names array. On successful lookup copy the row into `activeSpline` and set that copy's `name` to the key. On lookup failure retain the previous `activeSpline`. The invalid-tip branch explicitly fetches the table's `default` row, although the normal generation caller checks validity first.

The Kismet draws above, in the scatter actors, and in the stalagmite actor use ordinary global random functions. There is no `FRandomStream`, seed assignment, save-slot seed read, or seed argument in these functions. Exact layouts depend on draw order, prior users of the global RNG, traversal order and collision. A port-owned seed is an implementation choice.

The native picker `/Script/VotV.bpCodeLib.weightedRandomV2` is in `VotV-Win64-Shipping.exe` SHA-256 `ad478218ec5513cc4c1682937db3214cbf2694d1dcd0583eb423447c049dd3ae`. Reflection registration table RVA `0x3BF5610` maps the name to thunk `0x112C100`, which calls the implementation at `0x11276A0`. It sums float weights, draws `r = float(rand() & 0x7fff) * float(1/32767) * total`, and returns the first index with `weight >= r`; otherwise it subtracts the weight and continues. It leaves the output untouched on no match, including an empty list. It still draws when the list is empty. For bit parity on 8+ elements, the native sum accumulates successive groups of eight in two four-float vectors, adds those vectors, reduces lanes as `(lane0 + lane2) + (lane1 + lane3)`, then adds the remaining elements in order. The 15-bit draw and inclusive comparison quantize the probabilities. Treat `weight / total` as an approximation, particularly with the flesh weight of 999999.

### Segment data table

`/Game/objects/caves2/list_caveSplines` is a cooked `DataTable` with 12 rows. `struct_caveSplineSegment` fields below omit Unreal's generated suffixes. `name` is FName, `segment` is an actor class reference, `childSegments` is `Map<FName,float>`, `heightDirection` is `enum_caveHeightDirection` (both=0, up=1, down=2), and `tangentStrength` is float. `spawnHeight_point-extend`, `length`, `turn_pitch`, `turn_yaw` and `scale` are Vector2D. The stored name in each row is None, every extend is 0, and every tangent strength is 1. Each class below is `/Game/objects/caves2/caveSplinePoint{suffix}.caveSplinePoint{suffix}_C`.

| Row | Class suffix | Length | Pitch | Yaw | Scale | Height rule |
| --- | --- | --- | --- | --- | --- | --- |
| default | base | 2000–4000 | −15 to 10 | −35 to 35 | 3–5 | both |
| dark | _dark | 2000–3000 | −20 to 10 | −35 to 35 | 3–5 | down −5000 |
| dark_rad | _darkRad | 2000 | −5 to 5 | −35 to 35 | 1.5–5 | both |
| flesh | _flesh | 2000–2500 | −15 to 0 | −35 to 35 | 1.5–2 | down −150000 |
| lifeCrys | _lifeCrys | 2000–4000 | −15 to 10 | −35 to 35 | 1.5–5 | down −15000 |
| default_thin | base | 1500–2000 | −15 to 0 | −10 to 10 | 1 | both |
| default_big | base | 3500–4000 | −15 to 15 | −15 to 15 | 7–8 | both |
| dark_rad_big | _darkBigRad | 3500–4000 | −15 to 15 | −15 to 15 | 7–8 | both |
| default_q | _quartz | 2000–4000 | −15 to 15 | −15 to 15 | 4–5 | down −2500 |
| default_q_big | _quartz_big | 3000–4000 | −15 to 15 | −15 to 15 | 7–8 | down −2500 |
| default_coal | _coal | 2000–4000 | −15 to 15 | −15 to 15 | 4–5 | down −1500 |
| default_iron | _iron | 2000–4000 | −15 to 15 | −15 to 15 | 4–5 | down −2000 |

| Parent row | Child weights in cooked order |
| --- | --- |
| default | default 150, dark 100, flesh 999999, lifeCrys 5, default_thin 15, default_big 15, default_q 25, default_coal 85, default_iron 40 |
| dark | default 10, dark 125, dark_rad 15, flesh 999999, dark_rad_big 1 |
| dark_rad | dark 100, dark_rad 5 |
| flesh | flesh 999999, dark 0.01 |
| lifeCrys | default 100 |
| default_thin | default 25, default_thin 100 |
| default_big | default 100, default_big 25 |
| dark_rad_big | dark 100 |
| default_q | default 100, default_q 15, default_q_big 3 |
| default_q_big | default_q 100 |
| default_coal | default 100, default_coal 50 |
| default_iron | default 100, default_coal 25, default_iron 40 |

The struct/class default used by the initial split and points differs from the table's `default` row. It has name None, base class, children `{default:100}`, both, height pair (0,0), length (2000,4000), pitch (−35,20), yaw (−35,35), scale (1.5,5), row tangent strength 1. Base point actor tangent strength is 5, with `canSpawn=true`. The variant CDOs inherit the base actor properties. Their component overrides and spawn behavior are listed below.

## Junctions and tunnel surfaces

Junction evidence comes from `/Game/objects/caves2/caveSplineSplit.spawn` and its SCS templates. `ReceiveBeginPlay` only returns. `spawn` tries to copy material slot 0 from the parent point's `splineMesh` to the junction's `StaticMesh` component. This is the old `caveSegment_cross` mesh at local (250,0,0), scale 1.25. The same actor also has `StaticMesh2` using `3/newCaveSegment1_cross` at its root origin. Both templates are present in the SCS. Each arrow spawns the row's point class with that row as `data` and `noSeam=true`, retaining arrow world scale. The incoming arrow at (−300,0,0) is unused by `spawn`. The initial `spawn` has no parent. Its three tips get no `prev` until later linking.

| Arrow | Relative position | Relative yaw |
| --- | --- | --- |
| left | (250, −250, 0) | −90 |
| forward | (500, 0, 0) | 0 |
| right | (250, 250, 0) | 90 |

`seam1`, `seam4` and `seam3` attach to right, forward and left respectively. `seam2` attaches to the root. All four use `2/caveSplineSeam` and `/Game/materials/basic/inst_splineRock` in the templates. The normal junction updates its parent tunnel toward a temporary point at the split origin. The three branches link back to the original parent, and the dummy gets destroyed once the mesh has been shaped.

Point evidence comes from `/Game/objects/caves2/caveSplinePoint`, `UserConstructionScript`, `ReceiveBeginPlay`, `ReceiveTick`, `setSegs`, `upd`, `plug`, `checkOverlap`, `makeCapsuleCollision`. `setSegs` writes each reference only if the supplied actor is valid. The construction script calls `upd(false, zero)`; BeginPlay disables actor collision if `skipColl`; Tick calls `checkOverlap` and discards its result, with tick initially disabled in the base CDO.

```text
upd(callFromPrev, plugSize):
    update = false
    this.callFromPrev = callFromPrev
    next.prev = self                         # if next valid
    splineMesh = splineMeshCave
    tanPos.worldScale = tangentStrength.xxx  # uniform; changes no direction
    if valid(next):
        splineMeshCave.worldRotation = LookAt(self.location, next.location)
        F = Transform(self.location, splineMeshCave.worldRotation, unitScale)
        t0 = inverseDirection(F, tanPos.forward * tangentStrength * 500)
        t1 = inverseDirection(F, next.tanNeg.forward * next.tangentStrength * -500)
        p1 = inverseLocation(F, next.location)
        splineMesh.SetStartAndEnd(zero, t0, p1, t1, updateMesh=false)
        splineMesh.SetStartScale(self.scale.x repeated twice, false)
        splineMesh.SetEndScale(next.scale.x repeated twice, false)
        splineMesh.UpdateMesh()
        # spline child of splineMeshCave, first point stays at local zero
        spline.SetLocationAtSplinePoint(1, p1, Local, false)
        spline.SetTangentAtSplinePoint(0, t0, Local, false)
        spline.SetTangentAtSplinePoint(1, t1, Local, false)
        spline.SetScaleAtSplinePoint(0, self.scale, false)
        spline.SetScaleAtSplinePoint(1, next.scale, true)
        makeCapsuleCollision()
        canSpawn = true
        seam.worldRotation = spline.GetRotationAtTime(0, World, false)
        if noSeam: destroy(seam)
        else: seam.material[0] = splineMeshCave.material[0]

        if !callFromPrev and valid(prev): prev.upd(true, zero)
        block = checkOverlap()                # remove self, next and prev from set
        if block: cap()
        splineMeshCave.SetCollisionEnabled(QueryAndPhysics)
        seam.SetCollisionEnabled(QueryAndPhysics)
        if !block and !isSpawned:
            spawned()                        # virtual dispatch
            isSpawned = true
        splineMesh.SetMobility(Static)
        seam.SetMobility(Static)
    else if valid(prev):
        if !callFromPrev: prev.upd(true, zero)
        cap()
    return block                             # false by default

cap():
    destroy(stat)
    destroy(splineMesh)
    if noDeadEnd: return
    stat = addStaticMeshComponent("NODE_AddStaticMeshComponent-0")
    stat.relativeLocation = (100, 0, 0)
    stat.worldScale = self.scale
    stat.material[0] = splineMeshCave.material[0]
    destroy(seam)
```

`tanPos` aligns with actor forward and its child `tanNeg` is yawed 180°, so the negative multiplier on the end tangent makes it point along the next actor's forward. The tunnel's skin comes from the **current** point's class. The selected row determines the **next** point's class and endpoint parameters. A rejected normal extension caps the current point and destroys the candidate. `plugSize` is copied into an unused local. The separate `plug()` function destroys the old cap and spline mesh and adds the same dead-end mesh via `NODE_AddStaticMeshComponent-1`, at local (75,0,0) and absolute scale 4. The master has no call to `plug()`.

For deformation, the template uses a single X-forward spline mesh per edge, absolute component rotation and scale, local up +Z, no authored roll, section offset or custom boundary. The base template has start/end cross-section scale (3,3) until `upd` writes them. With source X bounds of approximately 0 and 500, set `u=(vertex.x-minX)/(maxX-minX)`. Evaluate cubic Hermite `H(u) = (2u³−3u²+1)*p0 + (u³−2u²+u)*t0 + (−2u³+3u²)*p1 + (u³−u²)*t1`. Obtain `f=normalize(H'(u))`, `side=normalize(cross(localZ,f))`, and `up=normalize(cross(f,side))`. The deformed point in the mesh frame is `H(u) + lerp(scale0,scale1,u) * (vertex.y*side + vertex.z*up)`. Apply the mesh component's world transform at the end. This is an implementation derivation from UE's spline-mesh contract and the unmodified defaults. The seam on a normal point sits at relative (0,0,5), scale (1,1.15,1.15), inherits actor scale, and receives world rotation from the start of the spline. [Epic UE 4.27 SplineMeshComponent reference](https://dev.epicgames.com/documentation/en-us/unreal-engine/python-api/class/SplineMeshComponent?application_version=4.27)

### Meshes and collision

Package paths in this table are relative to `/Game/meshes/caves/`. Bounds are measured from cooked LOD0 positions and rounded here.

| Mesh | X range | Y range | Z range | Cooked BodySetup |
| --- | ---: | ---: | ---: | --- |
| 3/newCaveSegment1_straight | 0 to 500 | −236.69 to 186.86 | −169.51 to 213.34 | Complex as simple |
| 3/newCaveSegment1_cross | 0 to 500 | −250 to 250 | −120.47 to 142.63 | Complex as simple |
| 2/caveSplineSeam | −128.55 to 111.75 | −164.01 to 157.11 | −169.92 to 154.75 | Complex as simple |
| caveSegment_cross | −243.72 to 243.93 | −192.51 to 241.89 | −204.41 to 205.53 | 16 convex elements, default trace flag |
| caveSegment_deadend | −156.01 to −42.51 | −129.35 to 154.82 | −133.82 to 132.85 | 6 convex elements, default trace flag |
| caveSegment_straight | −143.63 to 254.08 | −167.87 to 164.67 | −178.45 to 202.71 | Complex as simple, used in the map's authored approach |

The visible spline mesh supplies the interior wall/floor collider and gets rebuilt by `UpdateMesh`. There is no separate straight-tunnel collision mesh referenced by the point templates. The trace calls use the WorldStatic object list returned by `/Game/main/lib_obj.obj_static` and `bTraceComplex=false`. Complex-as-simple makes the mesh triangles available to these queries. The seam template starts with collision disabled and `upd` enables query and physics for retained seams. The point's 150-radius sphere is also disabled. Split `collseg1` has radius and half-height 300 at local (150,0,0) and is disabled in its template.

`makeCapsuleCollision` handles overlap volumes separately from wall collision. It destroys and clears the previous capsule array, and sets `n=max(2,trunc(splineLength/2000))`. For index `i∈[0,n)`, sample world spline positions `a` and `b` at times `i/n` and `(i+1)/n` with constant velocity off. Create an absolute-scale capsule at the chord midpoint, with its Z along `a-b`, radius `200*splineScaleX((i+0.5)/n)`, and half-height `(|b-a|-50)/2` passed to UE's capsule sizing routine. The custom capsule template is `ECC_GameTraceChannel2` and ignores the listed ordinary blocking channels, including Pawn, WorldStatic and WorldDynamic. `checkOverlap` reads the actor's aggregate overlaps, excludes self and direct neighbors, and flags any remaining actor. For the port, generate triangle collision from the deformed mesh and use separate overlap volumes for rejection. Native overlap timing and channel responses still govern exact rejection parity.

## Variant materials and scatter

Evidence comes from the point templates and each `/Game/objects/caves2/caveSplinePoint_{suffix}.spawned` override. All point variants inherit the straight mesh, seam and cap templates. Variant CDOs have no tagged property overrides of their own. The material changes are inherited component overrides on `splineMeshCave`; seam and ordinary cap copy that material at runtime. Material basenames below are under `/Game/materials/basic/`. Scatter prop classes are under `/Game/objects/`, with a `_C` class suffix.

| Point | Material slot 0 | `spawned()` result | Attempts, radius, normal alignment |
| --- | --- | --- | --- |
| base | inst_splineRock | stalagSpawner | See below |
| _dark | inst_splineRock_dark | Empty override | — |
| _flesh | inst_splineFlesh | Empty override | — |
| _coal | inst_splineRock | prop_coalVein | 1–3, 2500, X |
| _iron | inst_splineRock | prop_ironVein | 1–3, 2500, X |
| _quartz | inst_splineRock | prop_radCrystal_quartz | 2–3, 2500, Z |
| _quartz_big | inst_splineRock | prop_radCrystal_quartz | 20–24, 5000, Z |
| _darkRad | inst_splineRock_dark | prop_radCrystal | 1–4, 2500, Z |
| _darkBigRad | inst_splineRock_dark | prop_radCrystal | 20, 5000, Z |
| _lifeCrys | inst_splineRock_dark | prop_lifeCrystal | 1, 5000, Z |

The overrides replace the parent's `spawned` call, so these rows do not add the base stalagmites on top. There are no light components on the point classes. The spawned `prop_radCrystal` template has a green point light RGB (149,255,0), intensity 2, attenuation 2500, at local (0,0,50). `prop_lifeCrystal` has a pink point light RGB (255,156,255), intensity 10, attenuation 5000, also at local (0,0,50). No custom light template was found on the quartz or vein classes. The cave level contains five authored `prop_minelight_C` actors (exports #131–135).

The spawned prop CDOs point by `name` to `/Game/main/datatables/list_props`. The cooked rows give these default meshes.

| Row | Mesh package | Default material basename |
| --- | --- | --- |
| coalvein | /Game/meshes/coalvein/coalvein | inst_coaltex |
| ironVein | /Game/meshes/coalvein/ironvein | inst_ironvein |
| quartzCrystalC_0 | /Game/meshes/caves/meshes/crystals/quartzCrys1 | inst_quartzcrys_1 |
| radCrystalC_0 | /Game/meshes/caves/meshes/crystals/radCrys1 | inst_radcrys_1 |
| lifeCrystalC | /Game/meshes/caves/meshes/crystals/lifeCrys1 | inst_lifecrys_1 |

Each material is adjacent to its mesh package. The ore mesh bounds at LOD0 are X −115.34 to 33.64, Y −83.96 to 84.96, Z −82.81 to 80.51 for both veins. The three crystal meshes share X −43.36 to 49.44, Y −42.40 to 48.26, Z −27.39 to 175.19.

### Ore and crystal placement

Evidence comes from `/Game/objects/caves2/caveSplineObjectScatter.ReceiveBeginPlay` → ubergraph 2573, attempts at 15–2572. CDO defaults are prop_radCrystal, amount (0,0), radius 2500, normal axis Z, `flipAxis=false`, `evenSpacing=false`. The variant sets the target class, amount and other table overrides before finishing the scatter actor's spawn, plus the spline and expected spline mesh. Scatter actor scale is (1,1,1).

```text
N = RandomIntegerInRange(amount.x, amount.y)   # inclusive
for j = 0 .. N-1:
    randomT = RandomFloatInRange(0, spline.Duration)
    p = spline.LocationAtTime(randomT, World, false)
    if evenSpacing: p = spline.LocationAtTime(j/(N-1)*spline.Duration, World, false)

    frameT = RandomFloatInRange(0, spline.Duration)   # independent of position
    right, up = spline.WorldRightAndUpAtTime(frameT, constantVelocity=false)
    radial = RotateAngleAxis(up, RandomFloatInRange(0,360), cross(right,up))
    hit = LineTraceForObjects(p, p+radius*radial, [WorldStatic], traceComplex=false)
    if hit && hit.component == splineMesh:
        normal = flipAxis ? -hit.normal : hit.normal
        rot = MakeRotFromAxis(normalAxis, normal)      # cases X/Y/Z = 0/1/2
        Spawn(object, Transform(hit.location, rot, unitScale))
```

Every attempt uses the configured class with no extra probability gate or retry. Each integer in a variable attempt range is nominally equiprobable. The chance of successful attempts depends on the rays, wall geometry and blockers. Actual output is between zero and the drawn attempt count. The Blueprint evaluates both candidate position times, even in random spacing mode. Its safe divide helper handles `N=1`. The shipped point callers leave both scatter booleans at their defaults.

### Stalagmites and stalactites

Evidence comes from `/Game/objects/caves2/caveSplinePoint.spawned` and `/Game/objects/caves/stalagSpawner`, `UserConstructionScript`, `gen`, `getPoint`. This helper lives under the older cave directory and is used by the current base point. It receives the spline and spline mesh, subAmount 4 and subRadius 500. Its own amount=5 and radius=5000 remain in effect.

- `gen` clears four instanced meshes and makes six seed rays (`0..amount` inclusive). With a spline, `getPoint` draws a uniform radial angle first, then a uniform spline time for both the position and frame. The ray goes from the centerline to radius 5000. Use the hit location for a blocking hit, otherwise its trace end, and keep the returned normal.
- Each seed makes five sub-attempts (`0..subAmount` inclusive). Each samples one unit vector and scales it by UE `Ease(0,500,U, EaseOut, exponent=3, steps=2)`. The origin is seed position plus `50*seedNormal` plus that offset. Trace 1000 vertically twice from that same origin with opposite signs, first +1000 if seed normal Z > 0 or −1000 otherwise, then the opposite direction (`gen` offsets 1560–2098 and 4365).
- Keep a blocking hit only if it hits the expected spline mesh, differs from the trace start by Unreal vector tolerance 1, and `abs(hit.normal.z) >= 0.5`. Each accepted hit draws mesh weights 100/75/50/25 for L/M/S/XS respectively (nominally 40%/30%/20%/10%). The asset paths are `/Game/meshes/caves/meshes/stalags/stalag_stalag_{L,M,S,XS}`. After mesh selection, draw X scale (1–5), embed distance (10–25), shared Y/Z scale (1–5), and yaw (0–360), in that order. Embed along the negative hit normal. Pitch is +90 for positive normal Z and −90 otherwise. There are up to 60 sub-rays per base segment. Both directions can yield an instance.

## Entering and leaving the cave

`/Game/objects/subAreaTransition.getActionOptions` exposes one action, `Enter`. `lookAt` moves its `look` marker to the hit location and returns the interaction text and marker. The working callback is the interface function `actionName`, which dispatches to ubergraph offset 368. The `player_use` callback has an empty path. The interaction uses the actor's hittable Box, whose template half-extents are (50,50,50). Level travel is bound to the action callback.

For the name `Enter`, reject an active event unless `skipEvent=true`. If `requiredItems` is populated, accept a matching held item or any matching inventory item from `hasItems`. Both actual cave transition actors use the empty default list. Require a valid save slot, call `saveSlot.save(false,false,false)` and `save_main.save()`, then wait 0.1 s. The destination is the placed `subArea` value, with `saveSlot.mainMap` as the fallback for None. Call `/Game/main/lib.Load Level as Sub Area(destination, option, self)`. The helper sets `gameInstance.subArea` to the destination or None if the destination equals the slot's main map. It then sets `loadObjects=true` and calls `loadLevel`. `loadLevel` displays the loading UI and calls `/Game/main/mainGamemode.transition`. That event unpauses, delays zero, then calls `OpenLevel(destination, absolute=true, options="")` at ubergraph offset 7160. This is full map travel in both directions.

| Map and object | Placement in that map | Parameters |
| --- | --- | --- |
| `/Game/maps/untitled_1`, `subAreaTransition_2` (#49009, root #35572) | (−64962.91, −56410.13, 7882.234), pitch 0, yaw −60°, roll ≈30°, scale (5,1,5) | `subArea=sl_caves` |
| `/Game/maps/sublevels/sl_caves`, `subAreaTransition_2` (#250, root #154) | (−1250, 0, 150), identity rotation, scale (1,5,5) | `subArea=untitled_1`, `skipEvent=true`, `exit=true` |
| `/Game/maps/sublevels/sl_caves`, `mainPlayer_2` (#97, root #71) | (−300, 0, −100), identity rotation | Authored pawn at cave arrival |
| `/Game/maps/sublevels/sl_caves`, `caveSplineMaster_2` (#72, root #149, arrow #14) | (2600, 1300, 0), identity rotation | Initial junction is here at arrow scale 2.5 |

The return transition's local position (−750,0,150) is relative to the anchor `Actor_1` (root #148) at (−500,0,0). The main-map transition is the overworld entrance. The nearby `antibreatherSPawner_2` (#399) sits at (−65344.36, −59836.746, 9003.617), and its `caveEntryCheck` (#36862) is at approximately (−65599.86, −56826.42, 8247.98) after applying its relative offset. Its overlap checks operate on the rock blocker and event logic. The action callback on `subAreaTransition_2` handles the travel. Sources are the two maps' placed exports and `/Game/objects/antibreatherSPawner.ExecuteUbergraph_antibreatherSPawner` at 1992 and 3333.

`untitled_1` names `sl_caves` on the transition actor. Its cooked export/import inventory has no `LevelStreaming` object or import for the cave world package. `sl_caves` has its own World and PersistentLevel, with the positions above in its own origin. There is no authored cave-to-overworld placement transform to reproduce. The transition box centers do not form a teleport pair. The cave map includes an authored approach with fourteen `caveSegment_straight` actors and a seam at the master location, in addition to the runtime network. Keep the approach when importing the map.

`/Game/main/lib.isSublevelAllowed` admits sandbox maps and the explicit names None and `sl_saveTest_0`; ordinary cave travel uses the non-saveable sub-area path. In `/Game/main/mainGamemode.saveObjects` (371–473, 2764–2883), the main map save records `saveSlot.playerTransform`. `playerPositionToTransform` stores pawn location, control rotation and velocity in the transform's translation, rotation and scale fields respectively. The cave's sub-area status prevents its save-objects path from overwriting that transform. `loadObjects` (4938, 6027–6152) restores a nonzero saved main-map player transform through `transformToPlayer` → `mainPlayer.teleportWObackrooms` on return. Expect arrival back at the player's saved overworld position, typically next to the interaction box, with the map's authored pawn position as the fallback if no transform is restored. Cave arrival uses the cave's authored pawn, without mapping the overworld approach position to cave coordinates.

The level script `/Game/maps/sublevels/sl_caves.ExecuteUbergraph_sl_caves` includes independent sleep and depth effects. Its CDO threshold `lvl=-150500` drives the antibreather effect, with ramped sound and damage at greater depth. The sleep branch can load the main map or menu. This threshold is separate from the generator's height filter and does not cap generation.

## Verification notes and open questions

- The dump verified the cooked branch order, twelve table keys, native picker, component defaults, asset bounds, map exports, and map travel call chain. The generator was not run in either engine.
- Exact topologies still depend on UE collision/overlap timing, actor initialization and unrelated global RNG consumers. The bytecode explicitly reuses the master arrow's previous Z for row choice. A port should carry that state to preserve the shipped filters.
- Prop meshes and lights are the shipped template and table defaults. The scatter table gives attempted placement counts because realized yields require the generated mesh and a trace.
- Reproduce the package evidence from the repository root with `dotnet run --project tools/kismet-dump` and `python tools/kismet-dump/disasm.py`. Use `VOTV_PAK` to point to another installed pak. Output under `tools/kismet-dump/out` includes CUE4Parse property JSON, UAssetAPI bytecode JSON, function offsets, readable disassemblies and both maps' placement inventories.

## Port notes

- The core uses a seed-owned Mulberry32 stream and picks the nearest tip across all supplied viewers, with ties resolved by tip insertion order. The row picker retains the last selection when no candidate wins. That state starts with the struct default (`None`). The height filter uses the last proposed Z, even when overlap rejects that proposal.
- Linear growth tests analytic capsule distances against existing tunnel chains and estimates spline length with 32 chords. It omits authored geometry and engine overlap events. Junction spacing uses a 5000 cm center distance. The Blueprint keeps the split and its arms even if the incoming point's update reports a block. The port keeps the incoming edge too. A split node stands in for the temporary spline endpoint and serves as the arms' graph parent. Overlap checks treat the incoming tunnel as their previous segment.
- Tunnel deformation adds an interpolated twist to the look-at frame to match the shared node pose at both rims. A cap is emitted for a rejected tip. Open tips stay as points while they await growth. `Parts` returns geometry and transforms. The caller assigns skins using the current point's row and the incoming point's material for the old junction mesh. Props, lights, traces, and runtime collider creation are outside this core.
