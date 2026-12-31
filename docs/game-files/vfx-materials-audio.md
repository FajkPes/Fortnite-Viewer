# VFX, Master Materials & Audio

> **Version note:** Counts & paths reflect **`v44.10`** (`++Fortnite+Release-44.10`, `UE 6.0.0`, `CL 61568780`). Older backup **`v43.10`** (`Delilah`) uses an earlier UE build and may have slightly different Niagara emitter serializations and seasonal `Effects/` paths.

## VFX & Niagara (`NS_` `19,357` · `NE_` `55`)
| Location | Files | Notes |
|---|---:|---|
| `FortniteGame/Content/Effects/Fort_Effects/` | `7,034` | Core gameplay VFX: `Materials(1,309)`, `Effects(620)`, `Textures(544)`, `Mesh(524)`, `Gameplay(484)`, `World(479)`. |
| `FortniteGame/Content/Effects/Niagara/` | `1,491` | Niagara **`MasterMaterials(704)`**, shared water/contrail/spark systems (`NS_*`). |
| `Engine/Plugins/FX/` | `1,853` | Engine Niagara scripts, modules, and default sprite materials. |
| `FortniteGame/Content/Athena/Effects/` | `817` | BR-specific VFX (`Materials(339)` — steam, cooling towers, water glow). |
| `FortniteGame/Content/VisualThreatManager/StormVisuals/` | `196` | Storm wall visuals, wind streaks, cloud shaders. |
| `FortniteGame/Plugins/GameFeatures/FNGameplayCues/` | `6,118` | Shared GameplayCue effects (`405`) & sounds (`2,709`). |
| `FortniteGame/Content/Athena/LinearColorCurves/` | `293` | Color ramps for contrails, flames, beams, shields. |

- Viewer support: GPU-instanced sprite billboards via `NiagaraBillboardRenderer.cs` (max `4,096` particles, soft-particle depth fade, alpha-before-additive sort). Inspect any Niagara system/emitter via `scripts/inspect-assets.ps1 -Assets "NS_..."`.

## Master Materials, Functions & Global Textures (`FortniteGame/Content/`)
| Location | Files | Notes |
|---|---:|---|
| `Global/Materials/` | `498` | Core shared utility shaders & noise/Voronoi textures. |
| `Global/Textures/` | `722` | `Default(443)` placeholders, cloud noise, flowmaps, swirl masks. |
| `Global/MaterialFunctions/` | `157` | Shared `MF_*` shader subgraphs. |
| `Packages/Fortress_SharedMaterials/` | `401` | Architectural doors/walls/eye shared material parents. |
| `Packages/Fortress_Walls_Generic/` / `Floors_Generic/` | `559` / `347` | Generic tiling brick/siding/wood/concrete textures. |
| `Packages/Fortnite_UniqueMaterials_1/` | `201` | Special surface & crosswalk materials. |
| `Engine/Plugins/BaseMaterial/` | `161` | Base engine materials. |
| Key masters used by viewer | — | `P_FN_Base_2022`, `M_4Layer`, `M_4Layer_Vega_MegaWall`, `M_Apollo_Tree_Master`, `M_FoliageMaster_2023`, `M_Vega_Roads_Base`, `BaseFlattenMaterialAthena`. |

## Audio (`SC_` `11,984` · MetaSounds)
| Location | Files | Notes |
|---|---:|---|
| `Sounds/Fort_Player/` | `22,947` | `Footsteps(10,748)`, `Clothing(1,005)`. |
| `Athena/Sounds/` | `12,673` | `Emotes(3,160)`, `Vehicles(945)`, `Items(724)`, `Weapons(597)`, `Character(595)`, `LTMs(322)`. |
| `Sounds/Fort_Weapons/` | `6,977` | `Impacts(592)`, `AutoRifle(469)`, `Launchers(444)`, `pistol(433)`. |
| `Sounds/Artemis/` / `Helios/` / `Asteria/` / `Apollo/` | `1.8k–3.5k` ea. | Biome & POI ambient loops and spot cues. |
| `Sounds/Creative/` | `2,080` | `Gadgets(849)`, `Toys(325)`. |
| `Sounds/Fort_UI_Sounds/` | `1,401` | UI & Frontend cues (`538`). |
| `Sounds/Foley_Loot/` | `1,376` | Container search/loot foley (`765`). |
| `Plugins/GameFeatures/AmbientAudioContent/` | `10,616` | `Waves(9,290)`, `SoundCues(1,124)`, `Banks(198)`. |
| `Plugins/FortMetasound/` | `184` | MetaSound graph utilities. |

> Note: Modern Fortnite ships audio as **cooked `SoundWave` / MetaSound** inside `.uasset`/`.ubulk` (legacy `.bnk` count is `0` in `pak_catalog`).
