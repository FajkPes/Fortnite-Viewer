# Documentation Index - Fajkpes 3D Viewer (`v4.2.39`)

> **Session Start & Post-Compact Rule:** Read **[PROJECT_MEMORY.md](PROJECT_MEMORY.md)** FIRST. Then open **only** the 1 focused doc matching your task — never scan monoliths or run blind VFS searches.

## 1. Project Memory & Codebase Architecture (`docs/codebase/`)
| File | Read this when... |
|---|---|
| **[PROJECT_MEMORY.md](PROJECT_MEMORY.md)** | **Always read first** (verified findings, gotchas, `v44.10` vs `v43.10` notes, known gaps). |
| **[PLAN_TOMORROW.md](PLAN_TOMORROW.md)** | **4-Phase Roadmap (`v4.2.38 → v5.0`):** P1 modularity/naming/GLSL `#include`/hot-reload/`FortniteVersionCompat`/diagnostics, P2 true UE5 `ShadingModel`+maps+lighting+`4400`/`v43.12` lobbies, P3 rig/cosmetics/styles+modular Lobby UI, P4 Niagara VFX translation layer + test pack. |
| **[PERF_HISTORY.md](PERF_HISTORY.md)** | **Versioned benchmark log** (`v4.2.30`, `v4.2.31` FPS/P50/P95/P99/DC/Tris/RAM tables + culprit notes). |
| **[ARCHITECTURE.md](codebase/ARCHITECTURE.md)** | Solution layout, threading (`_glHeavyLoadGate`), memory/LOH strategy, caching, split `partial class` locations. |
| **[RENDER_PIPELINE.md](codebase/RENDER_PIPELINE.md)** | Render passes, MDI buckets, texture units (`0..27`), `GpuMaterialData` bitfields, SSBOs, `AtmosphereUbo` (`62` slots). |
| **[MATERIALS_AND_SHADERS.md](codebase/MATERIALS_AND_SHADERS.md)** | Tints, `M_4Layer`, `P_FN_Base_2022`, `UBuildingTextureData`, `IsHlodFlatten`, WPO, 39 GLSL shaders. |
| **[WORLD_AND_TERRAIN.md](codebase/WORLD_AND_TERRAIN.md)** | World Partition HLODs, `ALandscapeProxy`, `uTileWeightArray`, farm CPU cleaners, `GroundScatterRenderer`, `WaterRenderer`. |
| **[DEBUG_AND_TOOLS.md](codebase/DEBUG_AND_TOOLS.md)** | PowerShell scripts, `--test-scope=...` CLI flags, UI Debug ViewModes (`0..16`), GPU Inspect (`I`), log locations. |

| **[CODEBASE_MAP.md](CODEBASE_MAP.md)** | **Updated `v4.2.39`** compact jump table (including `GpuProfiler`, `FortniteVersionCompat`, `common_*.glsl`, `PlanarReflection`, Lobby UI, Companion, Blueprint, FacialPose). |

## 2. Fortnite Game-Files Atlas (`docs/game-files/`)
> **Active Build:** Fortnite **`v44.10`** (`++Fortnite+Release-44.10`, `UE 6.0.0`, `CL 61568780` — `Vega_Terrain`, `3,069,085` files, `1,331` plugins).
> **Older Backup Profile:** Fortnite **`v43.10`** (`Delilah` map — older engine/UI/VFX/plugin layout; verify paths against active profile before assuming parity).

| File | Read this when... |
|---|---|
| **[INDEX.md](game-files/INDEX.md)** | Version table (`v44.10` vs `v43.10`), VFS totals, mount roots, asset prefix cheat-sheet. |
| **[asset-relationships.md](game-files/asset-relationships.md)** | **Human + AI visual map:** how maps & lobby connect, Actor→Material→Texture chain, texture suffixes, naming conventions, UE5 parity roadmap. |
| **[maps-and-world.md](game-files/maps-and-world.md)** | `.umap` cells, HLODs, `EDL`, `ALandscapeProxy` vs `MeshPartition`, background/Vista (`VegaVista`, clouds, sky, `MegaWall`), trees, `WaterBody*`, `TODM`. |
| **[cosmetics-and-characters.md](game-files/cosmetics-and-characters.md)** | Outfits, `CharacterParts`, Backpacks, Hats, Capes, Shoes, Companions, VehicleCosmetics, Animations. |
| **[lobby-and-ui.md](game-files/lobby-and-ui.md)** | Detailed Frontend/Lobby anatomy (`Content/Maps/`, `Season44_BRLobby`, `Environments/FrontEnd`), `UI/`, `HUD/`, `MiniMap`, `.locres`. |
| **[gameplay-items-weapons.md](game-files/gameplay-items-weapons.md)** | Weapons, Consumables, Traps, Gadgets, Vehicles, Creative/UEFN, AI/NPCs, Abilities, `DataTables`/`CurveTables`. |
| **[vfx-materials-audio.md](game-files/vfx-materials-audio.md)** | Niagara (`NS_`/`NE_`), `Effects/Fort_Effects`, master materials, `MaterialFunctions`, `ImpostorBaker`, Sounds/MetaSounds. |
| **[gamefeatures-plugins.md](game-files/gamefeatures-plugins.md)** | `GameFeatures/*` vs direct `Plugins/*` mount mappings & top plugins across all 14 categories. |

## 3. Zero-Data VFS Browser & Reusable Scripts
| Tool / Script | Usage |
|---|---|
| `../../Start VfsExplorer.bat` | **VfsExplorer v2:** 20 bookmarks, multi-version switcher, instant filename links, **real UE Reference Viewer & live Texture Gallery** (no `FortnitePorting` needed!). |
| `../../scripts/vfs-query.ps1` | Instant CLI (`-Info`, `-Profiles`, `-Bookmarks`, `-Bookmark`, `-Tree`, `-Search`, `-Related`, plus real `-Refs`, `-PreviewTex`, `-BuildIndex`). |
| `../../scripts/build-release.ps1` | `[-Rust] [-CheckVersionSync]` — sandbox-safe Release build (`FortnitePorting` + `VfsExplorer`) + version sync guard. |
| `../../scripts/backup-source.ps1` | `[-Version X.Y.Z]` — clean source backup (includes `scripts/` & `tools/`) to `backups/vX.Y.Z/`. |
| `../../scripts/update-pak-catalog.ps1` | Regenerate `pak_catalog.{txt,json}` + compressed zero-data `vfs_index.txt.gz` (with UE build version!). |
| `../../scripts/find-asset.ps1` | Live CUE4Parse VFS search (`-Query`, `-Path`, `-Depth`, `-Class`, `-Plugin`, `-Limit`). |
| `../../scripts/inspect-assets.ps1` | Deep pak property dump (`-Assets <csv>`, `-Map`, `-Pos`). |
| `../../scripts/test-asset.ps1` | Standalone or world-pose visual render check (`-Assets`, `-Pos`, `-Views`). |
| `../../Scripts/perf-bench.ps1` | 6-scenario uncapped GPU benchmark + JSON baseline diff + culprit breakdown. |
| `../../Scripts/missing-report.ps1` | Top 20 missing/fallback materials, version warnings, shader errors + VFS coverage summary. |

## 4. Reference Screenshots
- Real Chapter 8 reference frames: `../../docs/references/chapter8_vega/` (`01`..`08`).
