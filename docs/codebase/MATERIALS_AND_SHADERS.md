# Materials & Shaders (`v4.2.30`)

## `Material` Partial Modules (`src/FortnitePorting.Rendering/Materials/`)
- `Material.cs` — data fields, `Clone()`, `GetRvtMode()`, `ComputeCanUseTreeWpo()`, `SetUniformsCached()`, `Bind()`.
- `Material.Mappings.cs` — parameter name tables (`DiffuseMappings`, `NormalMappings`, `SpecularMappings`), keyword classifiers.
- `Material.InstanceParser.cs` — full `UMaterialInstanceConstant` hierarchy walker (up to 12 parent levels).
- `Material.BaseParser.cs` — `UMaterial` base extractor (`ExtractBaseMaterialInfo`, `ApplyBaseMaterialParams`).

## Critical UE5 Material Rules & Traps (Proven from Live Paks)
1. **CUE4Parse struct unwrapping:** Always use `obj.TryGetValue(out FColor fc, "PropName")` / `FLinearColor` (never `prop.Tag?.GenericValue is FColor` — wrapped in `FScriptStruct`).
2. **`UBuildingTextureData` v2 (`M_4Layer`) `TintMaskContrast < 0`:** flips selection from `TintColorA` (often placeholder purple `#7A34FF`) to `TintColorB` (real color). Filter trailing stub exports (`000000`/`FFFFFF`).
3. **`P_FN_Base_2022` `HasSfxTint` gate (`MaterialCache.cs`):** Legacy `TD.TintColor` (e.g. `#FFB0F3` pink on `TD_ChainLink_Fence_A/B`) MUST only apply when static switch `SFX Layers (Tint)` is ON.
4. **Blueprint SCS child `TextureData` (`ExportContext.Unreal.cs`):** Skip parent TD propagation onto `Tarp`, `Cloth`, `Banner`, `Flag`, `Awning`, `Curtain`, `Sign`, `Poster`, `Decal`, `Wire`, `Cable`, `Vine`, `Foliage`, `Plant`. Honor `Modulate Base Color` + `Base Color Multiplier` (fixes blue `S_ChainLink_Tarp`).
5. **`WorldGridMaterial` + `Secondary` TD slot:** Always check `layerIdx > 0` `OverrideMaterial` fallback and clear `IsShadowProxy = false` once real diffuse is applied.
6. **Two-sided opaque materials:** `IsTwoSided = true` only works if routed to `_mdiOpaqueTwoSidedCmds` (`CullFace` disabled in Z-prepass & color pass). `BaseFlattenMaterial*` sets both `IsHlodFlatten = true` and `IsTwoSided = true`.
7. **`AsphaltRoad1_rgb` spline roads:** `PM_Diffuse` is fallback scree; composite real `Road Line Mask` (`G`=4 stripes, `R`=yellow/white, `B`=asphalt+wear) + `Road Line Normal`.
8. **Dirt-road caps (`DirtPathEndMode`):** `M_DirtPath_*_End` (`IsEnd=true` -> `1`), `_End_Inverted` (`InvertEnd=true` -> `2`).
9. **WPO eligibility (`ComputeCanUseTreeWpo()`):** Tree/bush/foliage canopies only — NEVER trunks/bark (unless explicit `*Leaf*` material name overrides shared bark texture name), impostors, tarps, fences, signs, `P_FN_Base`, `M_4Layer`, or VFX (`Splash`/`Flipbook`).
10. **Vista `tripo_mat_*`:** Epic assigns diffuse `tripo_image_*_0` into `PM_SpecularMasks` — stripped in `Material.InstanceParser.cs` to keep mountains matte.

## Paired Shader Contract (Always Update Together!)
Whenever modifying `g_mipBias`, `uBaseColorTint`, `alphaCutoff`, `uEnableTreeWpo`/`uWpoMaxDist`/`uWpoTime`, or sRGB unpacking, update **all paired passes** in the same edit to prevent `DepthFunc.Equal` pinholes:
- **Opaque MDI:** `zprepass_mdi.vert` ↔ `shader_mdi.vert` + `shader_mdi_opaque.frag`
- **Masked MDI:** `zprepass_mdi_masked.vert/.frag` ↔ `shader_mdi.vert/.frag` ↔ `shadow_mdi.vert/.frag`
- **Terrain:** `zprepass_terrain.vert` ↔ `landscape.vert/.frag`
- **3D Grass:** `foliage.vert` + `foliage_zprepass.frag` ↔ `foliage.vert` + `foliage.frag` / `foliage_alpha.frag`
- **Scatter:** `ground_scatter.vert` + `ground_scatter_zprepass.frag` ↔ `ground_scatter.vert` + `ground_scatter.frag`

## GLSL Shader Inventory (`src/FortnitePorting.Rendering/Shaders/`, 39 files)
| Group | Shaders |
|---|---|
| Shared includes | `common_aces.glsl`, `common_atmosphere.glsl`, `common_brdf.glsl` |
| Main MDI & Legacy | `shader_mdi.vert`, `shader_mdi.frag`, `shader_mdi_opaque.frag`, `shader.vert`, `shader.frag`, `skinned.vert` |
| Terrain & Grass | `landscape.vert`, `landscape.frag`, `foliage.vert`, `foliage.frag`, `foliage_alpha.frag`, `ground_scatter.vert`, `ground_scatter.frag` |
| Water, Sky, VFX | `water.vert`, `water.frag`, `sky.vert`, `sky.frag`, `grid.vert`, `grid.frag`, `niagara_billboard.vert`, `niagara_billboard.frag` |
| Z-Prepass | `zprepass_mdi.vert`, `zprepass_mdi_masked.vert`, `zprepass_mdi_masked.frag`, `zprepass_terrain.vert`, `foliage_zprepass.frag`, `ground_scatter_zprepass.frag` |
| Shadows | `shadow.vert`, `shadow.frag`, `shadow_mdi.vert`, `shadow_mdi.frag`, `shadow_mdi_opaque.frag` |
| Post-Process | `bloom_extract.frag`, `bloom_blur.frag`, `fxaa.vert`, `fxaa.frag` |
