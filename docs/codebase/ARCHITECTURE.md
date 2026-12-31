# Architecture Overview (`v4.2.30`)

## Solution Projects (`FortnitePorting/src/`)
| Project | Role |
|---|---|
| `FortnitePorting` | Avalonia desktop UI, ViewModels, `ModelPreview/` partial classes, `CUE4ParseService`, `SelfTest/` CLI tools, `MapAtmosphereExtractor`. |
| `FortnitePorting.Rendering` | OpenGL 4.6 MDI + Bindless engine, `MeshRender/` partial system, `Material` parsers, Renderers, `Cache/`, 39 GLSL shaders. |
| `FortnitePorting.Exporting` | UE5 asset/actor/ISM/Blueprint/Niagara extraction (`ExportContext.Unreal.cs`), USD & Blender export pipelines. |
| `FortnitePorting.CUE4Parse` | Fortnite-specific extensions & custom export helpers wrapping `external/CUE4Parse`. |
| `FortnitePorting.NativeRust` | `fortnite_viewer_native.dll` — AVX2+FMA frustum, small-prop, HLOD, software occlusion, foliage chunk culling, and batch builder. |
| `FortnitePorting.Shared` | Cross-project options, enums, extensions, shared helpers. |

## Data Flow: Pak -> GPU
1. **`CUE4ParseService`** mounts Fortnite `.pak`/`.utoc`/`.ucas` archives (VFS). Always prefer `vfs.Path` sorting + `SHA256` deterministic cache keys (never .NET `HashCode`).
2. **`ExportContext.Unreal.cs`** walks World Partition cells, Actors, `UInstancedStaticMeshComponent`, `UFastGeoContainer`, Blueprint SCS/ICH templates, `UBuildingTextureData`, and Niagara emitters.
3. **`ModelPreviewWindowModel.WorldStreaming.cs`** streams geometry first (fast placeholder pass), then **`LoadDeferredWorldMaterialsAsync`** resolves real materials/textures in parallel batches.
4. **`LoadMapTerrain`** builds `ALandscapeProxy` 5-LOD tiles, cleans `FlowerColorProjection_Ch8` & `FieldGuide_512` on CPU, uploads `uTileWeightArray`, spawns `GroundScatterRenderer` layers, bakes the `1024×1024` world-space RVT, and loads `WaterRenderer` ocean + inland rivers/lakes.
5. **`MeshRenderSystem`** packs SoA arrays, runs `NativeCuller` in Rust, sorts MDI buckets front-to-back with a 64-bin counting sort, and executes Z-prepass + Color + Shadow + Foliage + Water + Post-Process.

## Threading & Heavy-Load Coordination
- **UI Thread (Avalonia Dispatcher):** owns view-model properties and `RenderingXControl` creation (`InitializeContext()` must run on Dispatcher!).
- **GL Render Thread (`RenderingXContext`):** owns all OpenGL objects; background tasks marshal GL calls via `Context.EnqueueCommand(...)` and read back via `TaskCompletionSource`.
- **`_glHeavyLoadGate` (`SemaphoreSlim(1,1)`):** serializes `LoadMapTerrain` and `LoadDeferredWorldMaterialsAsync` so they never starve the single GL command queue.

## Memory, LOH & Disk Efficiency
- **Bounded GC headroom:** `CompactLohFast()` / `CompactLohAdaptive()` keep LOH spikes bounded (`450–700 MB` headroom), followed by `TrimWorkingSet()` after terrain load.
- **CPU cleanup after upload:** `LandscapeMipCache.Clear()` runs right after GPU terrain upload; `WaterRenderer` frees full mesh arrays immediately, retaining only compact `_localSurfVerts`/`_localSurfIndices` for inland underwater detection.
- **Texture caps:** Always pass `TextureCache.ResolveNonDiffuseMaxSize(...)` to non-diffuse texture loads to avoid `@256` vs `@512` duplicate cache entries. Pin parent MIC textures (`depth > 1`) with `waveId = 0`.
- **Atomic writes:** Configs, JSON baselines, and reports write to `.tmp` then `File.Move(..., overwrite: true)`.

## Known Parser / Engine Gaps (`v4.2.30`)
- `external/CUE4Parse` lacks binary parsers for `MeshPartition` (`CompiledSection`/`ChannelDescs`), `PCGPartitionGridActor` (`ExportCount=0`), and `LandscapeSplineActor` (`ExportCount=0`).
- `BC7` chroma analysis returns `(false, 0.5f)` fallback.
- `NiagaraMeshRendererProperties` and `NiagaraRibbonRendererProperties` are not yet rendered (currently GPU sprite billboards via `NiagaraBillboardRenderer`).
