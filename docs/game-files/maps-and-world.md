# Maps, World Partition, Terrain & Background Elements

> **Version note:** Detailed `Vega` paths below are verified from **`v44.10`** (`++Fortnite+Release-44.10`, `UE 6.0.0`, `CL 61568780`). Older backup **`v43.10`** uses the **`Delilah`** map (`Scene.ActiveIsDelilahMap`) with its own map/HLOD/EDL plugin set — verify paths in `VfsExplorer` when switching profiles.

## Where Battle Royale Maps Live
Modern Fortnite maps are split into **two paired GameFeature plugins**:
1. **`<Map>_Map` plugin** (`.umap` World Partition cells, HLODs, DataLayers, Levels):
   - `FortniteGame/Plugins/GameFeatures/Vega_Map/` (`1,571` files, **`1,283` `.umap`** — Chapter 8 `Vega_Terrain`)
   - `FortniteGame/Plugins/GameFeatures/VegaMapTest/` (`1,383` files, `1,371` `.umap`)
   - `FortniteGame/Plugins/GameFeatures/BRMapCh6/` (`1,625` files, `1,075` `.umap` — Chapter 6)
   - `FortniteGame/Plugins/GameFeatures/Hera_Map/` (`1,061` files, `915` `.umap` — Chapter 6/7 `Hera_V2`)
   - `FortniteGame/Plugins/GameFeatures/Figment/` (`10,405` files, `1,075` `.umap` — Reload)
   - `FortniteGame/Plugins/GameFeatures/WildEstate/` (`22,045` files, `644` `.umap`)
2. **`<Map>` content plugin** (terrain textures, foliage, props, building sets, audio):
   - `FortniteGame/Plugins/GameFeatures/Vega/` (`1,544` files — `Terrain(440)`, `Foliage(424)`, `Audio(254)`, `Environment(207)`, `Props(151)`)
   - `FortniteGame/Plugins/GameFeatures/Hera/` (`64,228` files — `Sets(27,644)`, `Props(26,918)`, `NaniteDisplacement(3,521)`, `Foliage(2,611)`)
   - `FortniteGame/Plugins/GameFeatures/Hermes/` (`53,296` files — `Sets(22,996)`, `Props(22,277)`, `NaniteDisplacement(3,655)`, `Foliage(1,952)`)
   - `FortniteGame/Plugins/GameFeatures/BrightCalm/` (`1,437` files — **`EDL(165)`** overlay cells for `Vega_Terrain`, `DataTables(47)`)
   - `FortniteGame/Plugins/GameFeatures/BREnv_Sets/` (`8,832`) & `BREnv_Props/` (`5,998`)

> **Important:** Always pair base map cells (`Vega_Map/.../_Generated_/`) with co-located **`EDL`** overlay plugins (e.g. `BrightCalm/EDL/`). Loading only the base cell hides HLODs and leaves holes!

## Core Shared Environment Directories (`FortniteGame/Content/`)
| Folder | Files | Contents |
|---|---:|---|
| `Environments/Helios/` | `47,341` | Chapter 5 sets (`11,653`), props (`9,400`), foliage (`502`), terrain (`364`). |
| `Environments/Asteria/` | `35,152` | Chapter 4 props (`7,563`), sets (`7,387`), foliage (`1,648`), terrain (`438`). |
| `Environments/Apollo/` | `30,414` | Chapter 2 sets (`11,408`), foliage (`760`), props (`339`). |
| `Environments/Sets/` | `16,685` | Shared modular buildings (`Neo`, `PrincessCastle`, `ArtDeco`, `Transylvania`, `Oak`, `MilitaryBase`, `Pirate_Cove`). |
| `Environments/Props/` | `15,888` | Shared interior/exterior props (`Trees`, `Mansion`, `WildWest`, `Industrial`, `Military`, `Street`). |
| `Environments/Artemis/` | `12,689` | Chapter 3 sets (`3,585`), props (`1,679`), suburban (`323`). |
| `Building/ActorBlueprints/` | `3,972` | Placeable building Blueprints (`Prop`, `Wall`, `Transylvania`, `Player`). |
| `Building/TextureData/` | `660` | Legacy `UBuildingTextureData` (`TD_*`). |
| `Packages/Fortress_Sky/` | `153` | Sky dome meshes, cloud noise, sky LUTs. |
| `TimeOfDay/BakedClouds/` | `192` | Chapter 8 baked cloud cards (`T_BakedCloud_Ch8_*`, `SM_Cloud_Ch8_*`). |
| `TimeOfDay/DaySequence/` | `159` | `DaySequenceActor` / `TODM` assets (`DSA_BR_*`, `DS_BR_*`). |
| `ImpostorBaker/ImpostorLODs/` | `303` | Core octahedral tree impostor atlases. |
| `Packages/DS_Fortnite_Terrain_NoLOD/` | `454` | Shared terrain cliff/foundation/cave materials. |

## Background, Vista Mountains, Clouds, Sky & Trees (`Vega` `v44.10`)
| Element | Exact VFS Location | Key Assets / Notes |
|---|---|---|
| **Vista Mountains (`51` files)** | `GameFeatures/Vega/Content/Props/Vista/VegaVista/` | Master: `M_VegaVistaMountain_Prop2`. Subfolders: `TwinPeak/` (`SM_Tripo`, `tripo_mat_3fa69eda*`, `T_FarmlandTile_Seamless_06`), `SinglePeak/` (`SM_MountainConcept03_01`, `SM_MountainB_cleaned`, `tripo_mat_44cbcc23*`), `CliffEdge/` (`SM_CoastIsland_B_Meshy*`, `M_LandmassCliffEdge_01_Inst_New*`). |
| **Low Valley Fog & Clouds (`55` files)** | `GameFeatures/Vega/Content/Environment/Techart/ContinentalClouds_v2/` | `SM_LowCloudCover_Vega`, `SM_LowCloudUnderFog_Valley` (cook with tiny `r=0.5 m` bounds — always exempt from frustum culling!). |
| **Baked Sky Clouds (`192` files)** | `FortniteGame/Content/TimeOfDay/BakedClouds/` | `T_BakedCloud_Ch8_Medium_01_A/_B`, `SM_Cloud_Ch8_Medium_01`, `MI_Cloud_Ch8_Medium_01`. |
| **Sky Dome (`153` files)** | `FortniteGame/Content/Packages/Fortress_Sky/` | `FortniteSkyDome_Highpoly`, `CloudShape2_N`, `T_Cubemap_Skylight_FlatValue1`. |
| **MegaWall Architecture** | `GameFeatures/BREnv_Sets/Vega/BREnv_Sets_Vega_MegaWall/` | `SM_MegaWall_Wall_Top_A_A`, `MI_MegaWall_Master_3Layer`, `M_4Layer_Vega_MegaWall`, `T_MegaWall_Trim_A_*`. |
| **Tree Species + Impostors** | `GameFeatures/Vega/Content/Foliage/Trees/` | `MegaBanana(105)`, `CypressTree(81)`, `StranglerFig(47)`, `Pine(27)`, `StranglerFig_Slurp(17)`, `Willow_Slurp(12)`, `HolmOak_Slurp(11)` — each pairs with an `Impostor/` subfolder (`T_SM_Vega_*_Impostor_BaseColor/_Normal`). |
| **Rocks & Cliffs** | `GameFeatures/Vega/Content/Terrain/Rocks|Cliffs/` | `Rocks/` (`Textures(81)`, `Meshes(20)`, `Blueprints(18)`, `TextureData(15)`), `Cliffs/` (`Textures(42)`, `Blueprints(28)`, `Meshes(20)`, `TextureData(19)`, `Materials(18)`). |
| **Landscape Materials & Scatter** | `GameFeatures/Vega/Content/Terrain/Landscape/` | `Materials(62)` (e.g. `MI_Vega_LS_FarmLandPaint`), `LandscapeGrassTypes(55)` (`LGT_*`, `T_Vega_Furrow_A/B`). |
| **Roads & Splines** | `GameFeatures/Vega/Content/Terrain/Roads/Material/` | `M_Vega_Roads_Base`, `MI_Vega_Roads_TwoLane_Straight`, `M_DirtPath_Vega_End(_Inverted)`. |
| **Slurp VFX & Water** | `GameFeatures/Vega/Content/FXEnvironment/SlurpRibbon/` + `Environment/Water/` | `T_Vega_SlurpRibbons_Flow`, `Mobile(18)`, `Water(5)` (note Epic typo **`SlrupWater`**). |

## Terrain, Water & Lighting Mechanics
- **Main Island Terrain:** `ALandscapeProxy` + `ULandscapeComponent` heightmaps/weightmaps + `OverrideMaterial` (e.g. `MI_Vega_LS_FarmLandPaint` referencing `FlowerColorProjection_Ch8` and `T_Vega_BiomeC_FieldGuide_512`).
- **Start Island & Vista Mountains:** `MeshPartition` (`CompiledSection`) — NOT `ALandscapeProxy`.
- **Water:** `FortniteGame/Plugins/FortWater/` (`699` files) + `WaterBodyOcean` / `WaterBodyRiver` / `WaterBodyLake`. Watch for Epic's typo **`SlrupWater`**.
- **Grass/Scatter:** `ULandscapeGrassType` (`LGT_*`, `78` total across VFS/VKTemplates; e.g. `LGT_Wheat`, `SM_Hermes_Wildflower_A_A`, `SM_Hermes_LeavesScatter_A_A`, `SM_Hermes_Gravel_A_B`).

## Quick Search Commands
```powershell
.\scripts\vfs-query.ps1 -Tree "FortniteGame/Plugins/GameFeatures/Vega/Content/Props/Vista" -Depth 3
.\scripts\vfs-query.ps1 -Search "FieldGuide" -Plugin "Vega" -Class texture
.\scripts\find-asset.ps1 -Plugin "Vega_Map" -Class map -Limit 40
.\scripts\find-asset.ps1 -Path "FortniteGame/Content/TimeOfDay" -Depth 2
```
