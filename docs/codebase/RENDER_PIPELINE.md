# Render Pipeline & GPU Bindings (`v4.2.30`)

## Per-Frame Pass Order (`MeshRenderSystem.Render`)
1. **Update & Cull:** `UpdateHlodCellTiers`, `ExtractFrustumPlanes`, Rust AVX2+FMA `NativeCuller.CullScene` (frustum + small-prop + HLOD + impostor-size + linear-depth software occlusion).
2. **Batch & Sort:** `NativeCuller.BuildRenderBatches` -> `SplitFarImpostorBatches` -> `SplitFarWindowBatches` (distant glass becomes opaque light-blue Early-Z) -> route into MDI buckets -> `O(N)` 64-bin logarithmic front-to-back sort.
3. **Z-Prepass (depth-only, `ColorMask=false`):**
   - Terrain (`zprepass_terrain.vert`, `PolygonOffsetFill(1.5, 2.5)`)
   - Opaque MDI (`zprepass_mdi.vert`): CCW, CW (mirrored), **TwoSided** (`CullFace` disabled)
   - Masked MDI (`zprepass_mdi_masked.vert/.frag`) when `EnableSmartFoliageOverdrawReduction` is ON (`invariant gl_Position`)
4. **Opaque Color Pass (`DepthFunc.Lequal`, `DepthMask=false`):**
   - Terrain tiles (`landscape.vert/.frag`, single-bind pass)
   - Opaque MDI (`shader_mdi_opaque.frag`): CCW, CW, TwoSided
5. **Masked Foliage / Fences Pass (`shader_mdi.frag`):** `DepthFunc.Equal` when Z-prepass ran (`1.0×` overdraw).
6. **Sky Dome & Grid:** `GridRenderer` (dedicated, never in HLOD list) renders **before** SSR copy.
7. **3D Terrain Grass & Ground Scatter:** `TerrainFoliageRenderer` + `GroundScatterRenderer` (each with optional `invariant` alpha-cutout Z-prepass).
8. **SSR Snapshot:** `SceneFramebuffer.CopyOpaqueToSsrTextures()` captures opaque color+depth (`units 18/19`).
9. **Water Pass (`water.vert/.frag`):** Ocean + inland rivers/lakes/Slurp rivers with SSR, foam, and underwater Snell's window.
10. **Translucent & Additive MDI Pass (`DepthMask=false`):** Glass panes, `LowCloudCover`, volumetric overlays, spline dirt paths, additive VFX + soft-particle depth fade.
11. **Niagara VFX Billboards:** `NiagaraBillboardRenderer` (alpha-before-additive, max `4,096` sprites).
12. **Post-Process (`fxaa.frag`):** SSAO (skipped where `alpha == 0` for foliage!), FXAA, cel outlines, quarter-res bloom + streaks, radial God Rays, vignette, rain, **universal underwater overlay + Voronoi caustics**.

## GPU Texture Unit Map (Single Source of Truth)
| Unit(s) | Binding |
|---:|---|
| `0..12, 16..17` | Material diffuse / normal / specular / opacity / emissive / materialMask |
| `14` | World-space baked RVT (`1024×1024`, `Texture.InvalidateUnit(14)`) |
| `18..21` | SSR color/depth & water reflection bindings |
| `22` | `uFarmColorProjTex` (`FlowerColorProjection_Ch8`, CPU-cleaned `Rgba8`, `Linear`, `ClampToEdge`) |
| `23` | `uFarmFieldGuideTex` (`T_Vega_BiomeC_FieldGuide_512`, CPU-cleaned, `G=[0,π]`, `BA=centerUv`) |
| `24` | `uFarmWheatTex` (`T_Vega_Wheat_A_D`) |
| `25` | `uTileWeightArray` (lossless per-tile `mip-0` `RGBA8×3` weightmaps) |
| `26` | `uFarmCropDetailTex` (`T_Vega_CropDetail_256`) |
| `27` | `uFarmWheatNormTex` (`T_Vega_Wheat_A_N`) |
| Shadow | `ShadowMap.ShadowTextureUnitIndex` (`sampler2DArrayShadow`, 2 cascades) |

## `GpuMaterialData` Packed Bitfields (`BindlessTextureManager.cs`)
- `rawDrawMeta` (per-draw `uint`): bits `0..23` `matIdx`, `24..25` `hlodTier`, `26..27` `densityTier`, `28..29` `sizeTier`, `30..31` `lodTier`.
- `mat.flags`: bit `0` `useLayers`, `1` `IsMasked`, `2` `IsTranslucent`, `3` `HasOpacityMask`, `4..7` `maxLayer`, `8..11` `uAllowRvt`, `12..13` `opacityCh`, `14..17` `opacityLayers`, `18..19` `SfxLayer2Mode`, `20..21` `SfxEmissiveMode`, `22..23` `SpecLayout[1:0]`, `24` `hasEmissive`, `25` `unused`, `26` `IsAdditive`, `27` `IsImpostor`, `28` `IsVolumetricOverlay`, `29` `IsSplineRoad`, `30` `IsTwoSidedFoliage`, `31` `IsUnlit`.
- `mat.emissivePad.x`: bit `0` `SpecLayout[2]`, bit `1` `IsVehicleLightMask`, bit `3` `hasRealDiffTex`, bit `5` `TintAllLayers`, bit `7` `IsHlodFlatten`.
- `mat.emissivePad.y`: `0..7` reserved, `8..15` `coatWeight`, `16..23` `coatRough`, **bit `24` `CanUseTreeWpo`**, **bits `25..26` `DirtPathEndMode` (`0`=mid, `1`=End, `2`=End_Inverted)**.

## `AtmosphereUbo` (`62` vec4 slots)
- Managed by `AtmosphereUbo.cs` + `common_atmosphere.glsl`.
- Slot `61`: `uAtmExtra3.x = groundMistStrength` (`0.45` default).
- Underwater uniforms bound directly in `SceneFramebuffer.cs`: `uInvViewProj`, `uWaterLevel = Scene.ActiveWaterSurfaceY`, `uUnderwaterDepth`, `uUnderwaterIsSlurp`.
