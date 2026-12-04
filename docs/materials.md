# Materials: roughness and tint

How `votv/Code/Resources/VotvMaterial.cs` maps VotV (UE 4.27) materials to s&box, for the "props look glossier than VotV" report.

## Roughness (2026-12-03)

**VotV:** the base materials `mat_object`, `mat_object_inst`, `mat_object_sk`, `mat_map`, `mat_triplanar`, `mat_object_wAO`, `mat_foliage` and `mat_foliageLeaves` are cooked with `bFullyRough: True`. For example, `probe dump VotV/Content/materials/basic/mat_object` lists it as a tagged property of the `Material` export. UE then forces roughness to 1, whatever the graph says. This covers 108,432 of the 108,624 placed material slots in `untitled_1`. Only 13 instances set a `roughness` scalar, and all of them are water.

**s&box, default path** (`materials/default.vmat` copied, `complex.shader`):
- The shader computes `roughness = pow( g_tNormal.b, g_flRoughnessScaleFactor )`. Sources: `core/shaders/vr_shared_standard_ps_code.fxc:500` in the install, and `game/core/shaders/sbox/standard_pixel_processing.slangh` in Facepunch/sbox-public. The installed `complex.shader_c` carries the same parameter shape (`g_flRoughnessScaleFactor` Default 1, Range 0-2; `TextureRoughness` Default 0.5, packed with `HemiOctIsoRoughness_RG_B`).
- `default.vmat`'s roughness texel is `core/materials/default/default_rough.tga`, a 1x1 texture of `0x80` (about 0.5). An untouched copy therefore renders at roughness 0.5, the glossy look.
- The old code wrote the *target roughness* into the exponent. That made glass's 0.05 come out as 0.5^0.05 ≈ 0.97 (milky, the opposite of what was meant) and the CRT placeholder's 0.18 come out as about 0.88.

**s&box, custom shaders:** `votv_surface.shader` (two-sided and masked: foliage, fences, papers) and `votv_triplanar.shader` use `g_flRoughnessScaleFactor` directly as roughness, with shader defaults of 0.75 and 0.85.

**Changed:**
- `MaterialInfo.FullyRough` reads `bFullyRough` from the root `UMaterial` of the parent chain. It is a UMaterial-only property, so instances cannot override it.
- `MaterialInfo.SurfaceRoughness( placeholderScreen )` is the one priority for all three paths: explicit `roughness` scalar, then glass 0.05 (`IsGlass`), then CRT placeholder 0.18, then fully rough 1. `votv_surface` and `votv_triplanar` take it as-is from C# (glass such as `inst_lobbyWindow_glass` on `votv_surface` used to get 1). Their shader defaults and `.shader_c` files are untouched, so there is no recompile and no drift between source and binary.
- Default path: the same value is converted with `ComplexRoughnessExponent(r) = -log2(r)` (1 -> 0, 0.18 -> 2.47, 0.05 -> 4.32). Glass and placeholder screens now actually get their intended sharp reflections, which is a visible change from before.
- Water (`votv_water`) keeps its own settings and is not affected.

**Remaining / limits:**
- `shortcut:` the exponent assumes the stock 0.5 texel. A material with a decoded normal map (`LoadNormal`) puts Z (about 1) in `.b`, so it stays fully rough whatever is asked for. That is right for the fully rough roots, but wrong for the few normal-mapped non-rough materials (2 slots in `untitled_1`, `inst_keljoy`).
- The 192 non-fully-rough slots still use s&box's 0.5 default. Their graphs' roughness inputs are not evaluated.
- **The visual result still needs an in-game side-by-side against VotV.** The game was not launched for this change. Compare the garage walls, the ATV, a pine or bush, and a window.

## Tint colour space (checked, no change)

Unreal vector parameters are linear.
- The default path (`complex.shader`) decodes `g_vColorTint` and `g_vSelfIllumTint` with `SrgbGammaToLinear` (`standard_vertex_processing.slangh`, `vr_shared_standard_vs_code.fxc:77`), so `ShaderTint`'s linear-to-sRGB encode is correct.
- `votv_surface` and `votv_triplanar` compute `tex.rgb * g_vColorTint.rgb` with a raw `float4` (no `UiType(Color)`, no decode), so they correctly receive the linear value.

The two paths look inconsistent in C#, but each matches its own shader.
