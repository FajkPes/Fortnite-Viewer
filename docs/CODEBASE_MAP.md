# Codebase & Architecture Map - Fajkpes 3D Viewer (`v4.2.54`)

Fast jump table from task/bug to exact split source file. For deeper explanations, see **[docs/INDEX.md](INDEX.md)**.

## Quick Jump: "I want to change X -> open Y"

### Core Engine, Profiler, VersionCompat & Shaders
| Task / Bug Area | Exact Location |
|---|---|
| UE-style `stat gpu` (+ Terrain / Textures / Mipmaps / DCs / RAM) | `src/FortnitePorting.Rendering/Core/GpuProfiler.cs` |
| Active Fortnite version (`v44.10` vs `IsPre44` `v43.12`) & `.usmap` check | `src/FortnitePorting.Rendering/Core/FortniteVersionCompat.cs` |
| GLSL compiler, `#include` expansion, ASCII check, **Hot-Reload (`Ctrl+Shift+R`)** | `src/FortnitePorting.Rendering/Data/Programs/ShaderProgram.cs` |
| Shared GLSL AO tag contract (4-level alpha: solid/tree/grass/crop) | `src/FortnitePorting.Rendering/Shaders/common_ao.glsl` |
| Shared GLSL Subsurface Scattering (`SS_HeroSkin_02`) & velvet sheen | `src/FortnitePorting.Rendering/Shaders/common_sss.glsl` |
| Shared GLSL cooked Lobby Spot/Point lights | `src/FortnitePorting.Rendering/Shaders/common_lights.glsl` |
| Shared GLSL PBR mask decode (`SMR`/`ORM`/`MRA`/`MRS`/`RMA`) & car lights | `src/FortnitePorting.Rendering/Shaders/common_material_decode.glsl` |
| Shared GLSL `ShadingModelId` (`MSM_Hair`, `MSM_Cloth`/Fur, `MSM_Eye`, `ClearCoat`) | `src/FortnitePorting.Rendering/Shaders/common_shading_models.glsl` |
| Shared GLSL 2-cascade shadow PCF (`calcCascadedShadow`) | `src/FortnitePorting.Rendering/Shaders/common_shadows.glsl` |
| Shared GLSL BRDF (`GGX`, `ClearCoat`, `sampleEnvIBL`) & ACES tonemap | `src/FortnitePorting.Rendering/Shaders/common_brdf.glsl`, `common_aces.glsl` |
| Universal `.umap`/BP PPV, LUT, `UTextureCube` IBL, fog, lights & camera loader | `src/FortnitePorting.Rendering/Systems/SceneEnvironmentLoader.cs` |
| Atmosphere, sky, clouds, fog (`AtmosphereUbo` + GLSL) | `src/FortnitePorting.Rendering/Shaders/common_atmosphere.glsl` |
| Half-res bilateral SSAO, bloom & FXAA/LUT/underwater post-process | `src/FortnitePorting.Rendering/Core/SceneFramebuffer.cs`, `Shaders/ssao*.frag`, `fxaa.frag` |
| Render settings (`RenderSettings`) & `ERenderViewMode` (`0..17`) | `src/FortnitePorting.Rendering/Core/RenderSettings.cs` |
| UE5-style two-pass `Lights & Cameras` 3D gizmos | `src/FortnitePorting.Rendering/Renderers/DebugGizmoRenderer.cs` |

### Rendering Systems, Materials & Assets
| Task / Bug Area | Exact Location |
|---|---|
| Core render loop, frustum/occlusion culling, `Render()`, `RenderShadows()` | `src/FortnitePorting.Rendering/Systems/MeshRender/MeshRenderSystem.cs` |
| Lobby planar mirror reflections (`M_Lobby_Pad_Floating`) | `src/FortnitePorting.Rendering/Systems/MeshRender/MeshRenderSystem.PlanarReflection.cs` |
| HLOD 128m/256m/Macro cell registration & tier switching | `src/FortnitePorting.Rendering/Systems/MeshRender/MeshRenderSystem.Hlod.cs` |
| MDI buckets (`CCW`/`CW`/`TwoSided`/`Masked`/`Translucent`/`Additive`) | `src/FortnitePorting.Rendering/Systems/MeshRender/MeshRenderSystem.Mdi.cs` |
| Universal water surface height sampling (`TryGetWaterSurfaceAt`) | `src/FortnitePorting.Rendering/Systems/MeshRender/MeshRenderSystem.Water.cs` |
| GPU Inspect picking (`R32i`), outline mask, `FormatInspectProbe` diff | `src/FortnitePorting.Rendering/Systems/MeshRender/MeshRenderSystem.InspectAndDebug.cs` |
| `Material` fields, `Clone()`, `GetRvtMode()`, `ComputeCanUseTreeWpo()` | `src/FortnitePorting.Rendering/Materials/Material.cs` |
| `Material` keyword arrays & texture parameter mappings | `src/FortnitePorting.Rendering/Materials/Material.Mappings.cs` |
| `UMaterialInstanceConstant` & `UMaterial` parsers | `src/FortnitePorting.Rendering/Materials/Material.InstanceParser.cs`, `Material.BaseParser.cs` |
| Universal Sidekick eyes, fur shells & multi-channel color baker | `src/FortnitePorting.Rendering/Materials/Material.CompanionTextures.cs` |
| `MaterialCache` & `BindlessTextureManager` (`GpuMaterialData`) | `src/FortnitePorting.Rendering/Cache/MaterialCache.cs`, `BindlessTextureManager.cs` |
| Texture cache, GPU BC1-7 uploads, mip/sync/fail counters | `src/FortnitePorting.Rendering/Cache/TextureCache.cs` |
| 3D Lobby Blueprint stage loader (`BP_Season4410Lobby`, `4400`, `4300`) | `src/FortnitePorting.Rendering/Actors/BlueprintActor.cs` |
| Facial `UPoseAsset` additive evaluator & dynamic bones/ears | `src/FortnitePorting.Rendering/Animation/Pose/FacialPoseEvaluator.cs`, `DynamicBoneSolver.cs` |
| Landscape 5-LOD mesh builder (`stride 24`) & farm texture binds | `src/FortnitePorting.Rendering/Renderers/StaticMeshRenderer.cs` |
| Chunked 3D grass, scatter (`LGT_*`), water & Niagara billboards | `src/FortnitePorting.Rendering/Renderers/TerrainFoliageRenderer.cs`, `GroundScatterRenderer.cs`, `WaterRenderer.cs`, `NiagaraBillboardRenderer.cs` |
| Actor/ISM/`UFastGeoContainer`/SCS/ICH & Niagara extraction | `src/FortnitePorting.Exporting/Context/ExportContext.Unreal.cs`, `ExportContext.Niagara.cs` |
| Native Rust AVX2+FMA culling & batching | `src/FortnitePorting.NativeRust/src/lib.rs` |

### Viewer Window, Lobby UI & CMS Cache
| Task / Bug Area | Exact Location |
|---|---|
| Viewer settings, `InitializeContext`, `SyncRenderSettingsToScene`, `ReloadShaders`, `ToggleGpuStats` | `src/FortnitePorting/WindowModels/ModelPreview/ModelPreviewWindowModel.cs` |
| Transparent Win32 overlay hosting `LobbyUiOverlay` + `STAT GPU` | `src/FortnitePorting/Windows/LobbyUiOverlayWindow.cs` |
| Custom Lobby UI XAML (`PLAY`, `LOCKER`, modular `Controls/Lobby/` templates) | `src/FortnitePorting/Controls/LobbyUiOverlay.axaml`, `Controls/Lobby/Lobby{Theme,TopNav,BottomBar,EmoteWheel,CosmeticPicker,StylePicker}.axaml` |
| Lobby UI state, emote wheel, loadouts & visual style picker | `src/FortnitePorting/WindowModels/ModelPreview/ModelPreviewWindowModel.Lobby{Ui,EmoteWheel,Loadouts,Styles}.cs`, `Services/LobbyCosmeticHelper.cs` |
| 4K CMS lobby background downloader & local archive fallback | `src/FortnitePorting/Services/FortniteCmsCache.cs` |
| `LoadMapTerrain`, RVT foliage, `FoliageOcclusionGrid` | `src/FortnitePorting/WindowModels/ModelPreview/ModelPreviewWindowModel.Terrain.cs` |
| `FlowerColorProjection_Ch8` & `FieldGuide_512` cleaners | `src/FortnitePorting/WindowModels/ModelPreview/ModelPreviewWindowModel.FarmTextures.cs` |
| `LGT_*` scatter loader (`Gravel`, `Sand`, `Wildflowers`, `Wheat`, `FallenLeaves`) | `src/FortnitePorting/WindowModels/ModelPreview/ModelPreviewWindowModel.Scatter.cs` |
| World streaming, `LoadDeferredWorldMaterialsAsync`, `SpawnExportMesh` | `src/FortnitePorting/WindowModels/ModelPreview/ModelPreviewWindowModel.WorldStreaming.cs` |
| ToD/Atmosphere resets, telemetry UI, storage monitor | `src/FortnitePorting/WindowModels/ModelPreview/ModelPreviewWindowModel.AtmosphereAndUi.cs` |
| Character/outfit `LoadScene`, drag/shake, lobby poses, USD export | `src/FortnitePorting/WindowModels/ModelPreview/ModelPreviewWindowModel.CharacterAndAnimation.cs` |
| CUE4Parse mount, keys, `.usmap` & `FortniteVersionCompat.Configure` | `src/FortnitePorting/Services/CUE4ParseService.cs` |

### Tests, Automation & Version Sync
| Task / Bug Area | Exact Location |
|---|---|
| CLI runner flags & dynamic `TestOutput` resolution | `src/FortnitePorting/Services/SelfTest/SelfTestRunner.cs` |
| `--test-scope=...` dispatcher, `pak-catalog`, `asset-render`, `perf-bench` | `src/FortnitePorting/Services/SelfTest/SelfTestRunner.{ScopedDispatcher,PakCatalogAndSearch,AssetRender,PerfBench}.cs` |
| World & historical audits | `src/FortnitePorting/Services/SelfTest/SelfTestRunner.{WorldAudits,LegacyAudits}.cs` |
| Build + ASCII GLSL guard + version sync | `../Scripts/build-release.ps1 -CheckVersionSync` |
| Missing/fallback asset + VFS coverage report | `../Scripts/missing-report.ps1` |
| World benchmark & standalone asset render | `../Scripts/perf-bench.ps1`, `../Scripts/test-asset.ps1` |

## Version Sync Files (All 5 Code Manifests Must Match)
1. `FortnitePorting/src/Directory.Build.props`
2. `FortnitePorting/src/FortnitePorting/FortnitePorting.csproj`
3. `FortnitePorting/src/FortnitePorting/Application/app.manifest`
4. `FortnitePorting/src/FortnitePorting.NativeRust/Cargo.toml`
5. `_VFS explorer/VfsExplorer/VfsExplorer.csproj`

Verify automatically with `Scripts/build-release.ps1 -CheckVersionSync`.
