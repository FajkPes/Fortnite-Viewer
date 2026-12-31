using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Dto;
using FortnitePorting.Exporting.Context;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Materials;
using FortnitePorting.Shared.Extensions;
using Serilog;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private static async Task RunSnapshotVerifyAsync(string? mapFilter, string? assetFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "snapshot_verify");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void SLog(string msg)
        {
            sb.AppendLine(msg);
            Log.Information("[SNAPSHOT_VERIFY] {Msg}", msg);
        }

        try
        {
            var mode = (assetFilter ?? "all").ToLowerInvariant();
            var wantMat = mode.Contains("turtle", StringComparison.OrdinalIgnoreCase) || mode.Contains("mat", StringComparison.OrdinalIgnoreCase);
            var wantZip = mode.Contains("zip", StringComparison.OrdinalIgnoreCase) || mode.Contains("all", StringComparison.OrdinalIgnoreCase);
            var wantUi = mode.Contains("ui", StringComparison.OrdinalIgnoreCase) || mode.Contains("all", StringComparison.OrdinalIgnoreCase);

            if (wantMat)
            {
                await RunMaterialCrashProbeAsync(assetFilter!, SLog);
            }

            if (wantUi)
            {
                await RunSnapshotUiFlowProbeAsync(SLog);
            }

            if (wantZip)
            {
                await EnsureLatestInstalledProfileAsync(SLog);
                await RunZiplineAuditProbeAsync(string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter!, SLog);
            }

            File.WriteAllText(Path.Combine(scopeDir, "report.txt"), sb.ToString());
        }
        catch (Exception ex)
        {
            SLog($"ERROR: {ex}");
            File.WriteAllText(Path.Combine(scopeDir, "report.txt"), sb.ToString());
            Environment.Exit(1);
        }
    }

    private static async Task RunMaterialCrashProbeAsync(string needle, Action<string> log)
    {
        await EnsureLatestInstalledProfileAsync(log);
        var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized.");
        var cleanNeedle = needle.Contains(',') ? needle.Split(',')[0].Trim() : needle.Trim();
        var targets = provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && Path.GetFileNameWithoutExtension(k).Equals(cleanNeedle, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[..^7])
            .ToList();
        if (targets.Count == 0)
        {
            targets = provider.Files.Keys
                .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            && k.Contains(cleanNeedle, StringComparison.OrdinalIgnoreCase))
                .Select(k => k[..^7])
                .Take(5)
                .ToList();
        }
        log($"MAT_PROBE: needle='{cleanNeedle}' matches={targets.Count}");

        foreach (var path in targets)
        {
            log($"MAT_PROBE_TARGET: {path}");
            try
            {
                var matObj = await provider.SafeLoadPackageObjectAsync<UMaterialInterface>(path);
                log($"  Step 1 SafeLoad: {(matObj is null ? "NULL" : $"{matObj.GetType().Name} '{matObj.Name}'")}");
                if (matObj is null) continue;

                // Reproduce exact WorldStreaming PredecodeMaterialInstanceTextures sequence
                MaterialCache.BeginParentMaterialBatch();
                try
                {
                    if (matObj is UMaterialInstanceConstant startMic)
                    {
                        UUnrealMaterial? cur = startMic;
                        var depth = 0;
                        while (cur is UMaterialInstanceConstant mic && depth++ < 10)
                        {
                            log($"  Walk depth={depth}: {mic.GetType().Name} '{mic.Name}' texParams={mic.TextureParameterValues.Length}");
                            foreach (var tp in mic.TextureParameterValues)
                            {
                                var capOverride = TextureCache.ResolveNonDiffuseMaxSize(tp.Name);
                                try
                                {
                                    var tex = tp.ParameterValue?.Load<UTexture2D>();
                                    log($"    TexParam '{tp.Name}' -> {(tex is null ? "null" : $"{tex.Name} {tex.PlatformData?.SizeX}x{tex.PlatformData?.SizeY} fmt={tex.Format}")}");
                                    if (tex is not null)
                                        TextureCache.Predecode(tex, maxSizeOverride: capOverride, waveId: depth > 1 ? 0 : 1);
                                }
                                catch (Exception ex)
                                {
                                    log($"    [FAIL_TEXPARAM] '{tp.Name}': {ex}");
                                }
                            }
                            if (!MaterialCache.TryLoadParentCached(mic.Parent?.ResolvedObject, out var parentMat) || parentMat is null)
                            {
                                log($"    Parent load returned null/false");
                                break;
                            }
                            cur = parentMat;
                        }

                        if (cur is UMaterial rootMat)
                        {
                            log($"  Step 2 RootMat: '{rootMat.Name}' exports={rootMat.Owner?.GetExports().Count() ?? 0} exprs={rootMat.Expressions?.Length ?? 0}");
                            try
                            {
                                var prof = Ue5MaterialAnalyzer.GetProfile(rootMat);
                                log($"  Step 2a GetProfile OK: blend={prof.BlendMode} sm={prof.ShadingModel} mask={prof.ShadingModelsMask}");
                            }
                            catch (Exception ex)
                            {
                                log($"  [FAIL_GETPROFILE] {ex}");
                            }

                            try
                            {
                                var info = RenderMaterial.ExtractBaseMaterialInfo(rootMat, predecodeTextures: true, waveId: 1);
                                log($"  Step 2b ExtractBaseMaterialInfo OK: diff={info.BestDiffusePath} fb={info.FallbackDiffusePath} norm={info.BestNormalPath} spec={info.BestSpecPath}");
                            }
                            catch (Exception ex)
                            {
                                log($"  [FAIL_EXTRACT_BASE] {ex}");
                            }

                            try
                            {
                                var p2 = new CMaterialParams2();
                                rootMat.GetParams(p2, EMaterialDepth.AllLayersNoRef);
                                log($"  Step 2c GetParams(AllLayersNoRef) OK: tex={p2.Textures.Count} col={p2.Colors.Count} scl={p2.Scalars.Count}");
                            }
                            catch (Exception ex)
                            {
                                log($"  [FAIL_GETPARAMS_DIRECT] {ex}");
                            }
                        }
                    }

                    // Also test direct GL-less MaterialCache / RenderMaterial.GetParams if possible
                    try
                    {
                        var p2m = new CMaterialParams2();
                        matObj.GetParams(p2m, EMaterialDepth.AllLayersNoRef);
                        log($"  Step 3 matObj.GetParams OK: tex={p2m.Textures.Count}");
                    }
                    catch (Exception ex)
                    {
                        log($"  [FAIL_MAT_GETPARAMS] {ex}");
                    }

                    // Test CUE4Parse Material.GetParams legacy & Decode on all ReferencedTextures
                    if (matObj is UMaterialInstanceConstant micRef && micRef.Parent?.TryLoad<UMaterial>(out var rMat) == true)
                    {
                        var rTex = rMat.ReferencedTextures;
                        log($"  Step 4 ReferencedTextures={rTex.Count} Expressions={rMat.Expressions?.Length ?? 0}");
                        if (rMat.Expressions is not null)
                        {
                            for (var ei = 0; ei < rMat.Expressions.Length; ei++)
                            {
                                try
                                {
                                    var expObj = rMat.Expressions[ei]?.Load();
                                    if (expObj is UMaterialExpressionTextureBase tb && tb.Texture is not null)
                                        _ = tb.Texture.Name;
                                }
                                catch (Exception ex)
                                {
                                    log($"    [FAIL_EXPR[{ei}]] {ex}");
                                }
                            }
                        }
                    }
                }
                finally
                {
                    MaterialCache.EndParentMaterialBatch();
                }

                // Also test loading all UTexture2D referenced by the parent directly through TextureCache.Predecode
                if (matObj is UMaterialInstanceConstant mic2 && mic2.Parent?.TryLoad<UMaterial>(out var parent2) == true)
                {
                    var pkgExports = parent2.Owner?.GetExports().ToList() ?? [];
                    var exprCount = 0;
                    foreach (var exp in pkgExports)
                    {
                        if (exp is UMaterialExpressionTextureBase tb && tb.Texture?.Load<UTexture2D>() is { } ut)
                        {
                            exprCount++;
                            try
                            {
                                TextureCache.Predecode(ut, waveId: 2);
                            }
                            catch (Exception ex)
                            {
                                log($"  [FAIL_PARENT_TEX] {ut.GetPathName()}: {ex}");
                            }
                        }
                    }
                    log($"  Step 5 ParentTexBaseScanned={exprCount}");
                }

                // Finally test actual MaterialCache.GetOrCreate on the viewer GL thread!
                var viewer = await Windows.ModelPreviewWindow.GetOrOpenForStreamingAsync();
                var glTcs = new TaskCompletionSource<string>();
                viewer.WindowModel.Context?.EnqueueCommand(() =>
                {
                    try
                    {
                        var rm = MaterialCache.GetOrCreate(matObj);
                        glTcs.TrySetResult($"OK: Source={rm.SourceName} Base={rm.BaseMaterialName} Diff0={rm.Diffuse[0]?.AssetPath ?? "null"} SM={rm.ShadingModelId}");
                    }
                    catch (Exception ex)
                    {
                        glTcs.TrySetResult($"FAIL: {ex}");
                    }
                });
                var glRes = await glTcs.Task;
                log($"  Step 6 GL MaterialCache.GetOrCreate: {glRes}");
            }
            catch (Exception ex)
            {
                log($"[FAIL_OUTER] {path}: {ex}");
            }
        }
    }

    private static async Task RunSnapshotUiFlowProbeAsync(Action<string> log)
    {
        var savedAuto = AppSettings.Application.AutoLoadSnapshots;
        var savedProvider = UEParse.Provider;
        var savedOffline = UEParse.IsOfflineMode;
        var savedProfile = AppSettings.Installation.CurrentProfile;
        var savedLobbySel = AppSettings.Application.GameSelectedLobbyPath;
        var savedMapSel = AppSettings.Application.GameSelectedMapPath;
        var savedFdatSel = AppSettings.Application.GameSelectedFdatPath;

        var offlineProf = AppSettings.Installation.Profiles.FirstOrDefault(p => p.FortniteVersion == EFortniteVersion.None);
        var onlineProf = AppSettings.Installation.Profiles.FirstOrDefault(p =>
            p.FortniteVersion == EFortniteVersion.LatestInstalled
            || (p.ArchiveDirectory?.Contains(@"\Fortnite\FortniteGame\Content\Paks", StringComparison.OrdinalIgnoreCase) == true
                && !(p.ArchiveDirectory?.Contains("43.20", StringComparison.OrdinalIgnoreCase) == true)));

        void Assert(bool cond, string label, string detail)
        {
            log($"  [{(cond ? "PASS" : "FAIL")}] {label}: {detail}");
            if (!cond) throw new InvalidOperationException($"Assertion failed: {label} ({detail})");
        }

        try
        {
            log($"UI_FLOW_START: SavedMaps={AppSettings.Application.ImportedMapSnapshots.Count} SavedLobbies={AppSettings.Application.ImportedLobbySnapshots.Count} SavedFdats={AppSettings.Application.ImportedFdatSnapshots.Count} InitialAutoLoad={savedAuto}");

            // Phase 1: Simulate Offline startup with AutoLoadSnapshots = false
            AppSettings.Application.AutoLoadSnapshots = false;
            await TaskService.RunDispatcherAsync(() =>
            {
                if (offlineProf is not null)
                {
                    foreach (var p in AppSettings.Installation.Profiles) p.IsSelected = ReferenceEquals(p, offlineProf);
                }
                UEParse.Provider = null;
                UEParse.IsOfflineMode = true;
                MapVM.Reset();
                LobbiesVM.Reset();
                GameVM.Reset();
            });

            await MapVM.Initialize();
            await LobbiesVM.Initialize();
            await GameVM.RefreshEntriesAsync();
            for (var i = 0; i < 40 && (MapVM.IsLoading || LobbiesVM.IsLoading); i++) await Task.Delay(100);

            Assert(MapVM.Maps.Count == 0, "OFFLINE_MAPS_ZERO_AUTOLOAD", $"count={MapVM.Maps.Count}");
            Assert(LobbiesVM.Lobbies.Count == 0, "OFFLINE_LOBBIES_ZERO_AUTOLOAD", $"count={LobbiesVM.Lobbies.Count}");
            Assert(GameVM.LobbyEntries.Count == 0 && GameVM.MapEntries.Count == 0 && GameVM.FdatEntries.Count == 0,
                "OFFLINE_GAME_ZERO_AUTOLOAD",
                $"lobbies={GameVM.LobbyEntries.Count} maps={GameVM.MapEntries.Count} fdats={GameVM.FdatEntries.Count}");
            if (AppSettings.Application.ImportedMapSnapshots.Count > 0)
                Assert(MapVM.HasSavedSnapshots, "MAPS_HAS_SAVED", $"n={MapVM.SavedSnapshotCount}");
            if (AppSettings.Application.ImportedLobbySnapshots.Count > 0)
                Assert(LobbiesVM.HasSavedFlobbies, "LOBBIES_HAS_SAVED", $"n={LobbiesVM.SavedFlobbyCount}");
            if (AppSettings.Application.ImportedMapSnapshots.Count + AppSettings.Application.ImportedLobbySnapshots.Count + AppSettings.Application.ImportedFdatSnapshots.Count > 0)
                Assert(GameVM.HasSavedSnapshots, "GAME_HAS_SAVED", $"n={GameVM.SavedSnapshotsTotalCount}");

            // Phase 2: Manual Load Saved on all 3 views (must NOT auto-select in Game!)
            await MapVM.LoadSavedSnapshots();
            await LobbiesVM.LoadSavedFlobbies();
            await GameVM.LoadSavedSnapshotsAsync();
            log($"  LOADED_SAVED: Maps={MapVM.Maps.Count} (sel='{MapVM.SelectedMap?.MapInfo.Name}') Lobbies={LobbiesVM.Lobbies.Count} (sel='{LobbiesVM.SelectedLobby?.Name}') Game(L={GameVM.LobbyEntries.Count},M={GameVM.MapEntries.Count},F={GameVM.FdatEntries.Count})");
            Assert(MapVM.Maps.Count == AppSettings.Application.ImportedMapSnapshots.Count(File.Exists),
                "MAPS_LOAD_SAVED_COUNT", $"actual={MapVM.Maps.Count}");
            Assert(LobbiesVM.Lobbies.Count == AppSettings.Application.ImportedLobbySnapshots.Count(File.Exists),
                "LOBBIES_LOAD_SAVED_COUNT", $"actual={LobbiesVM.Lobbies.Count}");
            Assert(GameVM.SelectedLobby is null && GameVM.SelectedMap is null && GameVM.SelectedFdat is null,
                "GAME_LOAD_SAVED_NO_AUTOSELECT",
                $"selL={GameVM.SelectedLobby?.Name} selM={GameVM.SelectedMap?.Name} selF={GameVM.SelectedFdat?.Name}");

            // Phase 3: Select + Clear buttons in Game
            await TaskService.RunDispatcherAsync(() =>
            {
                if (GameVM.LobbyEntries.Count > 0) GameVM.SelectedLobby = GameVM.LobbyEntries[0];
                if (GameVM.MapEntries.Count > 0) GameVM.SelectedMap = GameVM.MapEntries[0];
                if (GameVM.FdatEntries.Count > 0) GameVM.SelectedFdat = GameVM.FdatEntries[0];
                GameVM.ClearLobbySelection();
                GameVM.ClearMapSelection();
                GameVM.ClearFdatSelection();
            });
            Assert(GameVM.SelectedLobby is null && GameVM.SelectedMap is null && GameVM.SelectedFdat is null,
                "GAME_CLEAR_SELECTIONS", "all cleared cleanly");

            // Phase 4: Switch Offline -> Online via real App.ReloadInstallationAsync()
            if (onlineProf is not null)
            {
                // Release local reference to previous provider so GC can reclaim it during ReloadInstallationAsync!
                savedProvider?.Dispose();
                savedProvider = null;
                await TaskService.RunDispatcherAsync(() =>
                {
                    foreach (var p in AppSettings.Installation.Profiles) p.IsSelected = ReferenceEquals(p, onlineProf);
                });
                var sw = Stopwatch.StartNew();
                await App.ReloadInstallationAsync();
                sw.Stop();
                for (var i = 0; i < 80 && (MapVM.IsLoading || LobbiesVM.IsLoading); i++) await Task.Delay(200);
                if (MapVM.Maps.Count == 0) await MapVM.Initialize();
                if (LobbiesVM.Lobbies.Count == 0) await LobbiesVM.Initialize();
                for (var i = 0; i < 80 && (MapVM.IsLoading || LobbiesVM.IsLoading); i++) await Task.Delay(200);

                var snapMapsAfterSwitch = MapVM.Maps.Count(m => m.MapInfo.IsSnapshot);
                var snapLobbiesAfterSwitch = LobbiesVM.Lobbies.Count(l => l.IsSnapshot);
                Assert(!UEParse.IsOfflineMode && UEParse.Provider is not null, "ONLINE_SWITCH_PROVIDER_READY", $"{sw.ElapsedMilliseconds}ms");
                Assert(snapMapsAfterSwitch == 0 && MapVM.Maps.Count > 0, "ONLINE_MAPS_LIVE_ONLY", $"live={MapVM.Maps.Count} snap={snapMapsAfterSwitch}");
                Assert(snapLobbiesAfterSwitch == 0 && LobbiesVM.Lobbies.Count > 0, "ONLINE_LOBBIES_LIVE_ONLY", $"live={LobbiesVM.Lobbies.Count} snap={snapLobbiesAfterSwitch}");
                Assert(GameVM.LobbyEntries.Count == 0 && GameVM.MapEntries.Count == 0 && GameVM.FdatEntries.Count == 0,
                    "ONLINE_GAME_RESET_CLEAN",
                    $"L={GameVM.LobbyEntries.Count} M={GameVM.MapEntries.Count} F={GameVM.FdatEntries.Count}");
                var activeViewer = WindowManager.FindOpen<Windows.ModelPreviewWindow>();
                Assert(!(activeViewer?.WindowModel.HasActiveFdat ?? false), "ONLINE_NO_STALE_FDAT", "HasActiveFdat=false");
                log($"  UI_FLOW_ALL_PASSED: ReloadMs={sw.ElapsedMilliseconds} | LiveMaps={MapVM.Maps.Count} | LiveLobbies={LobbiesVM.Lobbies.Count} | RAM={GetRamMb()}MB");
            }
        }
        finally
        {
            AppSettings.Application.AutoLoadSnapshots = savedAuto;
            AppSettings.Application.GameSelectedLobbyPath = savedLobbySel;
            AppSettings.Application.GameSelectedMapPath = savedMapSel;
            AppSettings.Application.GameSelectedFdatPath = savedFdatSel;
            if (savedProfile is not null)
            {
                foreach (var p in AppSettings.Installation.Profiles) p.IsSelected = ReferenceEquals(p, savedProfile);
            }
            if (UEParse.Provider is null && savedProvider is not null)
            {
                UEParse.Provider = savedProvider;
                UEParse.IsOfflineMode = savedOffline;
            }
        }
    }

    private static async Task RunZiplineAuditProbeAsync(string mapName, Action<string> log)
    {
        var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized.");
        await MapVM.Initialize();
        for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++) await Task.Delay(250);

        var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Equals(mapName, StringComparison.OrdinalIgnoreCase)
                                                       || m.MapInfo.Name.Contains(mapName, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"Map '{mapName}' not found.");
        await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
        for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++) await Task.Delay(250);

        var cellPaths = targetMap.Grids
            .SelectMany(g => g.Maps.Select(m => m.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!string.IsNullOrEmpty(targetMap.MapInfo.MapPath))
            cellPaths.Add(targetMap.MapInfo.MapPath);
        foreach (var sub in targetMap.AlwaysLoadedSublevelPaths)
            if (!cellPaths.Contains(sub, StringComparer.OrdinalIgnoreCase))
                cellPaths.Add(sub);

        log($"ZIPLINE_AUDIT: Scanning {cellPaths.Count} cells in '{targetMap.MapInfo.Name}'...");
        var totalActors = 0;
        var totalSubSmc = 0;
        var atOrigin = 0;
        var atReal = 0;
        var exportMeta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
        exportMeta.WorldFlags = EWorldFlags.Actors;
        var ctx = new ExportContext(exportMeta);

        foreach (var cp in cellPaths)
        {
            UObject? pkgObj;
            try { pkgObj = await provider.SafeLoadPackageObjectAsync(cp); }
            catch { continue; }
            if (pkgObj?.Owner is null) continue;
            var exports = pkgObj.Owner.GetExports().ToList();
            var bpZips = exports.Where(e =>
                e.ExportType.Contains("ZipLine_Spline", StringComparison.OrdinalIgnoreCase)
                || (e.Name.Contains("ZipLine_Spline", StringComparison.OrdinalIgnoreCase) && !e.ExportType.Contains("Component", StringComparison.OrdinalIgnoreCase))).ToList();
            if (bpZips.Count == 0) continue;

            foreach (var actor in bpZips)
            {
                totalActors++;
                var expMeshes = ctx.Actor(actor);
                var allFlat = new List<ExportMesh>();
                void Flatten(IEnumerable<ExportMesh> list)
                {
                    foreach (var em in list)
                    {
                        allFlat.Add(em);
                        if (em.Children.Count > 0) Flatten(em.Children);
                    }
                }
                Flatten(expMeshes);

                var rootLoc = actor.GetAbsoluteTransformFromRootComponent().Translation;
                var poleA = actor.GetOrDefault<FVector>("PoleASocketLocation");
                var poleB = actor.GetOrDefault<FVector>("PoleBSocketLocation");
                var hiEnd = actor.GetOrDefault<FVector>("HigherEndLocation");
                var loEnd = actor.GetOrDefault<FVector>("LowerEndLocation");

                var bpComps = actor.GetOrDefault("BlueprintCreatedComponents", Array.Empty<FPackageIndex>());
                var actorLine = $"  ACTOR[{totalActors}] '{actor.Name}' ({actor.ExportType}) cell='{Path.GetFileNameWithoutExtension(cp)}' root=({rootLoc.X:0},{rootLoc.Y:0},{rootLoc.Z:0}) poleA=({poleA.X:0},{poleA.Y:0},{poleA.Z:0}) poleB=({poleB.X:0},{poleB.Y:0},{poleB.Z:0}) hi=({hiEnd.X:0},{hiEnd.Y:0},{hiEnd.Z:0}) lo=({loEnd.X:0},{loEnd.Y:0},{loEnd.Z:0}) bpComps={bpComps.Length} exported={allFlat.Count}";
                var anyOrigin = false;
                var subDetails = new List<string>();
                foreach (var em in allFlat)
                {
                    if (em.IsEmpty) continue;
                    totalSubSmc++;
                    var isOrig = em.Location.IsNearlyZero(1f);
                    if (isOrig) { atOrigin++; anyOrigin = true; }
                    else atReal++;
                    subDetails.Add($"    EXP '{em.Name}' loc=({em.Location.X:0.0},{em.Location.Y:0.0},{em.Location.Z:0.0}) rot=({em.Rotation.Pitch:0.0},{em.Rotation.Yaw:0.0},{em.Rotation.Roll:0.0}) path='{em.Path}'");
                }
                log(actorLine);
                if (anyOrigin || allFlat.Count == 0)
                {
                    foreach (var sd in subDetails) log(sd);
                    // Dump interesting actor properties
                    foreach (var prop in actor.Properties)
                    {
                        var pn = prop.Name.Text;
                        if (pn.Contains("Loc", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("Pos", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("End", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("Pole", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("Start", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("Spline", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("Attach", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("Cable", StringComparison.OrdinalIgnoreCase)
                            || pn.Contains("Parent", StringComparison.OrdinalIgnoreCase))
                        {
                            log($"    PROP {pn} = {prop.Tag?.GenericValue}");
                        }
                    }
                    foreach (var compRef in bpComps)
                    {
                        if (compRef?.Load() is not { } compObj) continue;
                        if (compObj is USplineMeshComponent smc)
                        {
                            var sp = smc.SplineParams;
                            var attach = smc.GetOrDefault<FPackageIndex>("AttachParent")?.ResolvedObject?.Name.Text ?? "-";
                            var relLoc = smc.GetOrDefault<FVector>("RelativeLocation");
                            log($"    SMC '{smc.Name}' rel=({relLoc.X:0.0},{relLoc.Y:0.0},{relLoc.Z:0.0}) attach='{attach}' start=({sp.StartPos.X:0.0},{sp.StartPos.Y:0.0},{sp.StartPos.Z:0.0}) end=({sp.EndPos.X:0.0},{sp.EndPos.Y:0.0},{sp.EndPos.Z:0.0})");
                        }
                        else if (compObj.ExportType.Contains("Spline", StringComparison.OrdinalIgnoreCase)
                                 || compObj.ExportType.Contains("Scene", StringComparison.OrdinalIgnoreCase))
                        {
                            var relLoc = compObj.GetOrDefault<FVector>("RelativeLocation");
                            var attach = compObj.GetOrDefault<FPackageIndex>("AttachParent")?.ResolvedObject?.Name.Text ?? "-";
                            log($"    COMP '{compObj.Name}' ({compObj.ExportType}) rel=({relLoc.X:0.0},{relLoc.Y:0.0},{relLoc.Z:0.0}) attach='{attach}'");
                        }
                    }
                }
            }
        }

        log($"ZIPLINE_SUMMARY: actors={totalActors} subMeshes={totalSubSmc} atOrigin={atOrigin} atReal={atReal}");
    }
}
