# Asset Relationships, Naming Conventions & UE5 Parity Roadmap (`v44.10`)

> Concise, human- and AI-readable map of **how Fortnite's game files connect together** — so when something renders wrong, disappears, or needs a new feature, you immediately know which chain to inspect.

---

## 1. How a Fortnite Map Connects Together

```mermaid
flowchart LR
    Map["Main .umap (e.g. Vega_Terrain)"] --> L0["MainGrid_L0 Cells (_Generated_)"]
    Map --> EDL["EDL Overlay Cells (BrightCalm/EDL)"]
    Map --> HLOD["HLOD0 / HLOD1 (BaseFlattenMaterialAthena)"]
    Map --> Land["ALandscapeProxy (Heightmap + Weightmaps)"]
    Map --> Water["WaterBody* (Ocean / River / Lake / Slurp)"]
    Map --> Sky["DaySequenceActor / TODM"]
    Map --> BG["Background & Vista"]

    Land --> LGT["LGT_* GrassTypes (Wheat, Wildflowers, Leaves, Pebbles)"]
    Land --> OvrMat["OverrideMaterial (e.g. MI_Vega_LS_FarmLandPaint)"]
    BG --> Vista["VegaVista (TwinPeak / SinglePeak / CliffEdge)"]
    BG --> MP["MeshPartition (Start Island / CompiledSection)"]
    BG --> Clouds["ContinentalClouds_v2 + BakedClouds + Fortress_Sky"]
    BG --> Wall["BREnv_Sets_Vega_MegaWall"]
```

## 2. How the Frontend / Lobby Connects Together

```mermaid
flowchart LR
    FE["Content/Maps/Frontend.umap"] --> LobbyMap["Maps/UI/Frontend_Lobby_Default.umap"]
    LobbyMap --> BgMap["Maps/UI/Frontend_Lobby_Background.umap"]
    LobbyMap --> S44["Plugins/Season44_BRLobby/BP_Season4400Lobby"]
    S44 --> Plate["InfinityBackplateV8 + Starfields (4K)"]
    S44 --> Floor["CurvedFloor + FloorTextures (4K Stone/Slate)"]
    S44 --> Fog["FogVolume (SM_InfinityRibbon_* + M_VolFog_Inst)"]
    S44 --> Season["Winterfest4410 (Props + Sprites)"]
    FE --> SharedFE["Environments/FrontEnd (BackPlates, ItemPreview, LS_Camera_*)"]
```

## 3. Actor → Mesh → Material → Texture Chain (#1 Bug-Hunting Map)

When an object has the wrong color, missing snow, wrong UV, or turns purple/white, walk this exact chain in order:

```text
1. Actor (.umap export: BP_*, BSG_*, FortStaticMeshActor)
   ├── StaticMeshComponent (or *_GEN_VARIABLE child mesh in Blueprint SCS)
   │   ├── OverrideMaterials[]      <-- overrides mesh default slots
   │   ├── TextureData[0..3] (TD_*) <-- preset materials + TintColor / TintColorA / TintColorB
   │   ├── OverrideTextureDataSlot  <-- e.g. Secondary (uses TD[1]!)
   │   └── CustomPrimitiveData[]    <-- per-instance shader floats (colors, snow, emissive)
2. UStaticMesh (SM_*)
   ├── StaticMaterials[]            <-- default material slots
   └── RenderData LOD0..LOD2 + ImpostorLOD
3. UMaterialInstanceConstant (MI_*)
   ├── Parent chain (depth 1..4)    <-- walk up until root UMaterial!
   ├── StaticSwitchParameters       <-- gates features (e.g. SFX Layers (Tint), IsEnd, UseCropPattern)
   ├── Vector / Scalar / Texture parameters
   └── BasePropertyOverrides        <-- BlendMode, ShadingModel, TwoSided, OpacityMaskClipValue
4. Master UMaterial (M_* / P_*)
   └── e.g. P_FN_Base_2022, M_4Layer, M_4Layer_Vega_MegaWall, M_Apollo_Tree_Master, M_Vega_Roads_Base
5. UTexture2D (T_*)
   └── Format (DXT1/DXT5/BC5/BC7), SRGB (True vs False!), MipCount, .ubulk high-res mips
```

**Fastest way to inspect the full chain:**
```powershell
.\scripts\inspect-assets.ps1 -Assets "SM_MegaWall_Wall_Top_A_A" -Map Vega_Terrain
```

---

## 4. Texture Suffixes, Channel Packing & File Extensions

| Suffix / Ext | Meaning | Typical Space / Format | Watch Out For |
|---|---|---|---|
| `_D` / `_BaseColor` | Albedo / Diffuse color | sRGB (`DXT1`/`DXT5`/`BC7`) | Check `SRGB=False` on lookup/projection textures (e.g. `FlowerColorProjection_Ch8`). |
| `_N` / `_normal` | Tangent-space normal map | Linear (`BC5`/`RGTC2`) | Never apply sRGB; blue channel reconstructed in shader. |
| `_S` / `_SMR` / `_ORM` / `_MRO` / `_RMA` | Packed Specular / Metallic / Roughness / AO | Linear (`DXT1`/`BC7`) | Channel order differs per master shader (`SpecularMaskLayout`!). |
| `_OSSR` | Opacity / Specular / Subsurface / Roughness | Linear | Used on foliage leaves (`CypressTree_Leaves_OSSR`). |
| `_M` / `_Mask` | Tint / blend / layer / emissive mask | Linear (`BC4`/`DXT1`) | Negative `TintMaskContrast` flips `TintColorA` ↔ `TintColorB`! |
| `_E` | Emissive glow mask/color | sRGB or Linear | Check `Emissive` scalar multiplier in parent MIC chain. |
| `_Flow` | UV distortion flowmap | Linear | Animated rivers, Slurp ribbons, clouds. |
| `_LUT` | Color grading lookup texture | Linear | Time-of-day & post-process color palettes. |
| `.uasset` | Package metadata + inline mips | Cooked UE asset | Strip `.uasset` before calling `provider.LoadPackageAsync(...)`. |
| `.ubulk` | Bulk streaming mip data (high-res textures / mesh buffers) | Paired with `.uasset` | Shown in `VfsExplorer` as related siblings. |
| `.uptnl` | Optional high-res texture payload (Ultra/4K mips) | Paired with `.uasset` | May not exist on lower-quality installs. |

---

## 5. UE5 Naming & Path-Mapping Conventions

| Token | Meaning |
|---|---|
| `_C` | Blueprint generated class (e.g. `BP_PepperPuzzle_Pepper_C`) |
| `_GEN_VARIABLE` | SCS child component template inside a Blueprint (e.g. `TarpMesh_GEN_VARIABLE`) — protect from parent `TextureData` overwrite! |
| `UAID_` | World Partition unique actor instance ID in `.umap` cells |
| `_Generated_` | Auto-generated World Partition cell & HLOD packages |
| `_BuiltData` | Baked lighting / reflection capture data paired with a `.umap` |
| `L10N/<lang>/` | Localized string/texture overrides (`.locres` or localized assets) |
| `/Game/<Path>` | Maps to `FortniteGame/Content/<Path>.uasset` |
| `/Engine/<Path>` | Maps to `Engine/Content/<Path>.uasset` |
| `/<Plugin>/<Path>` | Maps to `FortniteGame/Plugins/GameFeatures/<Plugin>/Content/<Path>.uasset` **OR** direct plugin `FortniteGame/Plugins/<Plugin>/Content/<Path>.uasset` (e.g. `Season44_BRLobby`, `FortWater`, `FortUILibrary`) |

---

## 6. UE5 Feature Parity Roadmap (For Future Development)

| UE5 Subsystem | Where It Lives in Files | Current Viewer Status | High-Value Next Step |
|---|---|---|---|
| **World Partition & HLODs** | `<Map>_Map/.../_Generated_/`, `BrightCalm/EDL/` | Strong (`HLOD0`/`HLOD1`, persistent macro walls, `EDL` support) | Auto-discover & pair `EDL` plugins for every map |
| **Landscape & RVT** | `ALandscapeProxy`, `OverrideMaterial`, `LGT_*` | Strong (`uTileWeightArray`, baked RVT, farm beds, cooked scatter LODs) | Better height-blend transitions between dirt roads & terrain |
| **Materials & `TextureData`** | `TD_*`, `M_4Layer`, `P_FN_Base_2022` | Strong (v1/v2 `TD`, `TintMaskContrast`, `SFX Layers (Tint)`) | Implement `BC7` chroma analysis (removes `(false, 0.5f)` fallback) |
| **Vista / `MeshPartition`** | `Vega/Props/Vista/`, `CompiledSection` | Partial (procedural blend fallback) | Add `MeshPartition` / `ChannelDescs` binary parser in `CUE4Parse` |
| **Foliage, Trees & WPO** | `Vega/Foliage/`, `ImpostorBaker/` | Strong (opt-in WPO, `WpoDebug`, real scatter LOD pairs, impostors) | Expand species-specific impostor tint/snow accuracy |
| **Water, SSR & Underwater** | `FortWater/`, `Vega/Environment/Water/` | Strong (ocean + inland rivers + Slurp + universal underwater Voronoi caustics) | Fix `shader.frag` SSR distance cutoff & shore blending |
| **Atmosphere, Sky & Clouds** | `TimeOfDay/`, `ContinentalClouds_v2/`, `Fortress_Sky/` | Strong (`DaySequenceActor`/`TODM`, God Rays, bloom, mist, weather) | Reduce `sky_only` horizon/cloud triangle count |
| **Niagara VFX** | `Content/Effects/`, `FNGameplayCues/` | Basic–Good (`NiagaraBillboardRenderer`, max `4,096` sprites) | Parse more emitter ribbon/mesh renderers & color curves |
| **PCG & Landscape Splines** | `.umap` cells | Pending (`ExportCount=0` in `CUE4Parse`) | Add/update `CUE4Parse` export serializers |
| **Lobby / Frontend Stages** | `Content/Maps/UI/`, `Plugins/Season44_BRLobby/` | Documented & searchable | Add dedicated Lobby stage loader preset |
| **Characters & Animations** | `BRCosmetics/`, `AS_*`, `AM_*`, `PA_*` | Strong (SSS, AO/Cavity, Drag mode, facial/cloth bones) | Keep verifying new `v44.10` outfit shader params |
