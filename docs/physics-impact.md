# Physics impact in VotV 0.9.0n

## Binary and Blueprint evidence

The inspected file was `VotV-Win64-Shipping.exe`, SHA-256
`ad478218ec5513cc4c1682937db3214cbf2694d1dcd0583eb423447c049dd3ae`.
Addresses below are preferred image VAs (base `0x140000000`). REA identified the PE and hash.
REA's deep analysis call returned `provider_unavailable`, so the native evidence is from an offline
PE string/pointer scan and x64 disassembly with pefile and Capstone. The real game was never launched.

| Location | Evidence |
| --- | --- |
| `0x143bf2708`, `0x143bf5540` | Reflected name `processPhysImpact` and its name/function pair in the native registration table. |
| `0x141128150`, `0x14112ab90` | UFunction construction helper and native exec thunk, respectively. The thunk reads the arguments in Blueprint order, then calls the implementation at `0x14112b122`. |
| `0x141122bd0` | Implementation entry. Sets `isHit=false` and validates the owner, its hit component and the other hit component. |
| `0x141122d97`–`0x14112302d` | Component type dispatch. A skinned mesh resolves a bone at the hit location, and a static mesh retrieves the asset's bounds and selects an optional branch. |
| `0x14112306d`–`0x1411232b8` | Physics linear and angular speed reads, pairwise speed-magnitude differences, velocity factor and impulse divided by owner mass. |
| `0x1411232c6`–`0x141123786` | Optional geometry adjustment. The import called at `0x14112370d` is `fmaxf`. |
| `0x141123794`–`0x14112396f` | Impact threshold, sound, nearby interface event and `isHit=true`. |
| `0x14112398e`, `0x141123a16`, `0x141123a93`, `0x141123b24` | Resistance division and the owner's `impactDamageCPP` call, followed by the outbound damage multiplier and the other actor's call. The wrapper is `0x14112c7b0`. Interface and function names are present at `0x143bf5862` and `0x143bf58c0`. |

Disassembly is in [native-process.txt](../build/verification/impact/native-process.txt),
[native-thunks.txt](../build/verification/impact/native-thunks.txt) and
[native-helpers.txt](../build/verification/impact/native-helpers.txt).

## Hit and damage rules

The Blueprint component caches **its own** `GetMass()` at 4660/5493 and binds `hitCpp` to
`hitComponent.OnComponentHit` at 4619/5438. At 10890–11598 it requires
`|NormalImpulse| > 10` and `canHit_0`. The normal impulse is in kg·cm/s.

For the normal native branch, with A the owner and B the component in the hit result:

```text
L = |speed(A) - speed(B)|        if speed(A) >= 15 cm/s, else 0
W = |spin(A) - spin(B)|          if spin(A) >= 15 deg/s, else 0
g = clamp(0.002 * sqrt(L² + W²), 0, 1)
X = |NormalImpulse| / mass(A) * g
```

`speed` and `spin` are individual vector magnitudes read from each physics body at the time of the
callback. The native code does not use the magnitude of their vector difference or previous-frame
samples. Blueprint `geLens` at 421 and 1348 calculates magnitude differences separately for scraping.

The optional branch is selected when at least two of the three stored mesh extents differ from the
stored radius by at most 2 cm. The extent/radius names are inferred from the seven-float layout of
the static-mesh accessor at `0x142ec16d0`. The native code keeps the scalar (g) above and adjusts it:

```text
P = L * projectOnPlane(normalize(A.linear.xy0), hit.Normal)
Q = W * radius * 0.02 * projectOnPlane(normalize(A.linear), normalize(A.angular))
g = clamp(g * (|P - Q| / max(|P|, |Q|))^2.5, 0, 1)
```

These projections express the double cross products at `0x141123335`–`0x1411233dc` and
`0x1411235e2`–`0x1411236be`. A zero input to normalization or a zero denominator gives zero after
the native unordered comparison. The skinned branch uses the first formula with the bone resolved
on the owner. The procedural-mesh bounds path was identified by class but its bounds inputs remain
unverified.

1. **Hit gate.** The native function requires `20 * (0.05 * X)^4 >= 40`. It plays the impact sound
   at `hit.Location + 10 * hit.Normal` with volume `clamp(sqrt(0.0025 * X), 0.01, 1)`.
   The nearby query at `0x141123909` uses a radius of 10 cm at the impact point and calls
   `impactSquishCPP` on results implementing `cppInterface`. It then sets `isHit=true`, even if
   no damage reaches health. The cooked dump declares `hitOverThreshold` but has no invocation
   of it. Blueprint broadcasts `hitEvent` at 6105.
2. **Self damage.** If the owner implements `cppInterface` and `X / impactResistance >= 1`,
   the native function calls `impactDamageCPP(X / impactResistance, ...)` on the owner.
   The generic prop forwards the payload to its physics-impact component at prop ubergraph 1994/2036.
3. **Outbound damage.** After that self gate, a hit actor implementing the same interface receives
   `X * source.damage` if that product is at least 1. For generic props without a breakable row,
   prop ubergraph 666 sets `damage=0.002` and `impactResistance=100`.
4. **Health.** Blueprint 10415–10651 rejects impact damage when the receiver is unbreakable or
   its current health is depleted. It applies `payload / receiver.damageResistance` only when
   the result is strictly greater than 1, then breaks at remaining health ≤ 0. The native
   function reads neither its base-health argument nor its damage-resistance argument.
5. **Cooldown.** Blueprint sets `canHit_0=false` on `isHit=true` at 11824/11834 and restores it
   with the one-shot 0.1 s timer at 6029/6052/10703. No native cooldown was found.

The cooked `wbox` row is health 200, impact resistance 100, damage resistance 1 and outgoing
multiplier 0.002. [Cooked rows](../build/verification/impact/cooked-rows.log) ·
[Component dump](../tools/kismet-dump/out/objects~components~comp_physicsImpact.kismet.txt) ·
[Generic prop dump](../tools/kismet-dump/out/objects~prop.kismet.txt)

## s&box mapping

Unreal 4.27 reports zero normal impulse for sweep-generated blocking hits. That includes the
movement sweep of a character capsule. Physics can still push a crate into another object and
produce a separate qualifying physics contact. Applying the movement-sweep rule to direct
s&box `PlayerController` contacts is a port inference. [Unreal 4.27 OnComponentHit documentation](https://dev.epicgames.com/documentation/en-us/unreal-engine/python-api/class/BoxComponent?application_version=4.27)

The host uses s&box's summed contact normal impulse and the owning dynamic body's mass. The
length conversion is inches to centimetres, mass stays in kg, and angular velocity converts from
radians to degrees. Damage and breaking use the existing host/sync path. The model loader
reconstructs the optional branch's local extents and radius from LOD0 vertices. The numbers match
the seven-float cooked bounds found in both relevant assets. The dirtball radius is 17.686 cm and
its closest extent is 14.942 cm, so it uses the regular branch. The wbox mesh also uses the
regular branch. Reconstructed bounds can differ if a mesh has authored bounds extensions. Non-breakable prop sources
enter through the physics-audio listener already attached when grabbed or spawned. The port evaluates
collision starts. Native bone selection, nearby squish and impact sound selection are outside the
breakable damage path.
