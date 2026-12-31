# World Partition, Terrain, Scatter & Water (`v4.2.30`)

## World Partition & HLOD Tiers (`MeshRenderSystem.Hlod.cs`)
- **Detail cells (`L0`, `128×128 m`)** ↔ **`HLOD0` (`128 m`)** ↔ **`HLOD1` (`256 m`)** ↔ **Persistent Macro HLODs** (`MegaWall`, `LargeIndestructible`, `Waterfall`, `Dam`).
- Strict `explicitDetailBounds` safety: never suppress a cell's `HLOD0` up close from a stray prop; only suppress when overlapping an explicitly loaded L0 spatial detail cell (or matching height for macro walls).
- **Hollow-arch monument check:** On `Vega_Terrain` (`SlurpFalls`, `800.1, 69.0, -119.7`), `StaticMesh_LargeIndestructible_HLOD_0` bakes the hollow archway; the enclosed secret vault lives in `MainGrid_L0` cells (`8U9BCNABJYZMAMNIWYTVW89QU`, `3HTJLE1BMMPJQ8C7G4Z9NAYL3`, `5X2PEKVNF9TGKCL7B3Q6YG92G`, `3ZM7OTRQV7EF2ST4OEV48UBDU`).
- **Start Island & Vista Mountains:** Use UE5 `MeshPartition` (`CompiledSection`), not `ALandscapeProxy`. Duplicate `FarFieldMeshComponent` / `VirtualTextureFallbackMeshComponent` are skipped.

## Landscape Terrain (`StaticMeshRenderer.cs`, `landscape.frag`)
- **Vertex layout (`stride 24` floats):** `0..2` pos, `3..5` normal, `6..7` uv, `8..11` snow/meta, `12` Grass, `13` Gravel, `14` Sand, `15` Mud, `16` BiomeA, `17` BiomeC, `18` Snow, `19` BiomeB, `20` Asphalt, `21` Slurp, `22` Farmland, `23` BlueBell.
- **5-LOD Auto LOD (`Mip 0..4`):** single Mip-0 VBO + 4 crack-free IBOs + geomorphing deltas.
- **Spline road offsets (`ModelPreviewWindowModel.WorldStreaming.cs`):** paved asphalt `+0.38 m` vs secondary dirt paths `+0.12 m` so dirt never pokes through asphalt.
- **`Vega_Terrain` MapInfo calibration:** API copies `Hera_V2` `(0.0146, -80, 0)`; calibrated projection is **`(0.013580, -122.0, -2.0)`**.

## Farmland CPU Cleaners (`ModelPreviewWindowModel.FarmTextures.cs`)
- `FlowerColorProjection_Ch8` (`unit 22`, stored **linear**!): 3-pass morphological hole closing repairs 236+ DXT1 `(0,0,0)` interior holes/bleeds before uploading `Rgba8`/`Linear`/`ClampToEdge`/`MaxLevel=0`.
- `T_Vega_BiomeC_FieldGuide_512` (`unit 23`): `G` holds an **undirected axis angle in `[0, π]`**, `BA` holds per-field center UV; 4-connected BFS repairs baked ridge pixels & wavy horizontal seams.
- **Stacked weightmap rule:** `Asphalt_LayerInfo` sits **over** `Gravel` (`baseW.y = 1.0`). Always compute `gravelPathCut = 1 - smoothstep(0.16, 0.44, baseW.y - wSampleMeta.x * 1.15)` in **both** `landscape.frag` and `GroundScatterRenderer.cs`.

## Ground Scatter (`GroundScatterRenderer.cs`, `ModelPreviewWindowModel.Scatter.cs`)
- Uses **real cooked UE5 LOD pairs** via `TryExtractScatterMeshPair(...)` — NEVER procedural `UV=(0..1)` crossed cards (`SM_Hermes_Wildflower_A_A` only uses atlas top half `V=[0.01..0.50]`!).
| Layer | UE5 Asset | Cooked LOD0 → LOD1 | Switch Dist (Smart / Off) |
|---|---|---|---:|
| `Wheat` | `SM_Vega_Grass_Wheat_A_A` | `L1=177t → L2=84t` | `58 m / 78 m` |
| `Wildflowers` | `SM_Hermes_Wildflower_A_A` | `L1=173t → L2=51t` | `34 m / 48 m` |
| `FallenLeaves` | `SM_Hermes_LeavesScatter_A_A` | `L0=115t → L1=63t` | `34 m` |
| `GravelPebbles` / `SandPebbles` | `SM_Hermes_Gravel_A_B` | `L1=268t → L2=134t` | `24 m` |
- **`FoliageOcclusionGrid` (`ModelPreviewWindowModel.Terrain.cs`):** excludes tall overhanging farm equipment (`Harvester`, `Irrigator`, `Sprinkler`, `Windmill`, `Sign`, `Arch`, `Gate`, `Banner`) while explicitly allowing raised `DirtMound`/`PepperPuzzle_Mound` even when `IsTerrainRock == true`.

## Universal Water & Underwater (`WaterRenderer.cs`, `MeshRenderSystem.Water.cs`)
- Local water bodies retain compact `_localSurfVerts`/`_localSurfIndices` for O(1) AABB reject + exact 2D XZ barycentric `TrySampleSurfaceY(...)`.
- Checked every frame against all `_waterRenderers` (ocean + elevated inland rivers/lakes/pools), `_waterStaticRenderers`, and global ocean `rs.WaterLevel` -> writes `Scene.ActiveWaterSurfaceY`, `ActiveUnderwaterDepth`, `ActiveUnderwaterIsSlurp`.
- `fxaa.frag` renders blue/Slurp overlay + radial vignette + Beer-Lambert depth fog + world-space Voronoi seabed caustics (`0.00 ms` above water). Note Epic's folder typo `SlrupWater`!
