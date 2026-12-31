using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Animation.CurveExpression;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse_Conversion.Textures;
using FluentAvalonia.UI.Controls;
using FortnitePorting.Application;
using FortnitePorting.CUE4Parse.Models.Fortnite.Enums;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Extensions;
using FortnitePorting.Framework;
using FortnitePorting.Models.Map;
using FortnitePorting.Models.Rendering;
using FortnitePorting.Models.Viewers;
using FortnitePorting.Rendering;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Animation.Montage;
using FortnitePorting.Rendering.Animation.Pose;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.Services;
using FortnitePorting.Windows;
using Material.Icons;
using OpenTK.Mathematics;
using Serilog;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.WindowModels;

public partial class ModelPreviewWindowModel
{
    private int ResolveAdaptiveTextureMaxSize(int uniqueMaterialCount)
    {
        var userCap = SelectedTextureResCap?.MaxSize ?? 0;
        if (userCap > 0) return userCap;

        if (SystemStorageMonitor.IsConstrainedRamMachine)
        {
            return uniqueMaterialCount > 450 ? 128 : 256;
        }

        return uniqueMaterialCount > 350 ? 512 : 1024;
    }

    private static readonly System.Threading.SemaphoreSlim _glHeavyLoadGate = new(1, 1);
    private static readonly object _gcCompactLock = new();
    private static long _lastCompactingGcTick;

    private void LoadDeferredWorldMaterialsAsync()
    {
        if (PreviewRoot is null || _ueParse.Provider is null) return;

        var renderers = new List<(FortnitePorting.Rendering.Renderers.StaticMeshRenderer Smr, bool IsImpostorOnly)>();
        void CollectRenderers(Actor actor)
        {
            foreach (var comp in actor.Components)
            {
                if (comp is MeshComponent mc && mc.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer { HasDeferredMaterials: true } smr)
                    renderers.Add((smr, mc.IsImpostorOnly));
            }
            foreach (var child in actor.Children)
                CollectRenderers(child);
        }
        CollectRenderers(PreviewRoot);

        var uniquePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueTdPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (r, isImpOnly) in renderers)
        {
            if (r.DeferredMaterialPaths is not null)
            {
                if (isImpOnly && r.SharedGeometry?.ImpostorLodGeometry is { Sections.Count: > 0 } impG)
                {
                    var impIdx = Math.Clamp(impG.Sections[0].MaterialIndex, 0, Math.Max(r.DeferredMaterialPaths.Length - 1, 0));
                    var impPath = impIdx < r.DeferredMaterialPaths.Length ? r.DeferredMaterialPaths[impIdx] : null;
                    if (!string.IsNullOrWhiteSpace(impPath))
                        uniquePaths.Add(impPath);
                }
                else
                {
                    foreach (var p in r.DeferredMaterialPaths)
                    {
                        if (!string.IsNullOrWhiteSpace(p))
                            uniquePaths.Add(p);
                    }
                }
            }
            if (!isImpOnly && r.DeferredTextureDataPaths is { Count: > 0 })
            {
                foreach (var (tdPath, _) in r.DeferredTextureDataPaths)
                {
                    if (!string.IsNullOrWhiteSpace(tdPath))
                        uniqueTdPaths.Add(tdPath);
                }
            }
        }

        if (uniquePaths.Count == 0)
        {
            _hasDeferredMaterials = false;
            return;
        }

        var pathList = uniquePaths.ToList();
        var tdPathList = uniqueTdPaths.ToList();
        var totalMatCount = pathList.Count;
        var totalTdCount = tdPathList.Count;
        var totalSteps = totalTdCount + totalMatCount;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        IsLoading = true;
        IsLoadingWorld = true;
        LoadCount = 0;
        TotalCount = Math.Max(1, totalSteps);
        LoadName = "Loading Textures...";
        LoadProgressDetail = $"0% • 0 / {totalSteps:N0} • 0:00";

        Context?.Pause();

        TaskService.Run(async () =>
        {
            await _glHeavyLoadGate.WaitAsync();
            TextureCache.PackageTextureLoader ??= path => _ueParse.Provider?.SafeLoadPackageObject<UTexture2D>(path);
            MaterialCache.BeginParentMaterialBatch();
            // Predecode real soil diffuse + normal before deferred material compile (LoadMapTerrain runs later!)
            // so DirtMound / PepperPuzzle_Mound never fall back to flat 1x1 untextured brown.
            try
            {
                var providerFiles = _ueParse.Provider.Files.Keys;
                string? FindSoilKey(params string[] patterns)
                {
                    foreach (var pat in patterns)
                    {
                        var hit = providerFiles.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains(pat, StringComparison.OrdinalIgnoreCase));
                        if (hit is not null) return hit;
                    }
                    return null;
                }
                var soilDiffKey = FindSoilKey("T_Hermes_ForestFloor_A_D.uasset", "T_Vega_Mud_", "T_Hermes_Mud_");
                if (soilDiffKey is not null && soilDiffKey.Contains("_D.uasset", StringComparison.OrdinalIgnoreCase)
                    && _ueParse.Provider.SafeLoadPackageObject<UTexture2D>(soilDiffKey[..^7]) is { } soilDiffObj)
                {
                    TextureCache.Predecode(soilDiffObj, maxSizeOverride: 512, waveId: 0);
                    RenderMaterial.FallbackSoilDiffusePath = soilDiffObj.GetPathName();
                }
                else if (FindSoilKey("T_Hermes_ForestFloor_A_D.uasset") is { } hfdKey
                         && _ueParse.Provider.SafeLoadPackageObject<UTexture2D>(hfdKey[..^7]) is { } hfdObj)
                {
                    TextureCache.Predecode(hfdObj, maxSizeOverride: 512, waveId: 0);
                    RenderMaterial.FallbackSoilDiffusePath = hfdObj.GetPathName();
                }
                var soilNormKey = FindSoilKey("T_Hermes_ForestFloor_A_N.uasset", "T_Vega_Mud_N.uasset", "T_Hermes_Mud_N.uasset");
                if (soilNormKey is not null && _ueParse.Provider.SafeLoadPackageObject<UTexture2D>(soilNormKey[..^7]) is { } soilNormObj)
                {
                    TextureCache.Predecode(soilNormObj, maxSizeOverride: 512, waveId: 0);
                    RenderMaterial.FallbackSoilNormalPath = soilNormObj.GetPathName();
                }
            }
            catch (Exception soilEx)
            {
                Log.Debug("[TERRAIN] Optional soil fallback predecode skipped: {Msg}", soilEx.Message);
            }
            try
            {
                var loadedByPath = new Dictionary<string, RenderMaterial>(totalMatCount, StringComparer.OrdinalIgnoreCase);
                var preparedTdByPath = new Dictionary<string, PreparedBuildingTextureData>(totalTdCount, StringComparer.OrdinalIgnoreCase);

                var isConstrainedRam = SystemStorageMonitor.IsConstrainedRamMachine;
                var workerThreads = isConstrainedRam
                    ? Math.Clamp(Environment.ProcessorCount - 1, 4, 8)
                    : Math.Clamp(Environment.ProcessorCount, 6, 16);
                var waveSize = isConstrainedRam ? 40 : 128;
                var lohHeadroom = isConstrainedRam ? 260L * 1024 * 1024 : 550L * 1024 * 1024;
                var nextLohThreshold = GC.GetTotalMemory(false) + lohHeadroom;
                var syncFallbacksAtStart = TextureCache.GlSyncFallbackLoads;
                var tdSw = new System.Diagnostics.Stopwatch();
                var stage2CpuMs = 0L;
                var stage2GlWaitMs = 0L;
                var glExecMs = 0L;
                var walkedParents = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

                // Smart RAM-aware adaptive texture resolution cap (prevents 16 GB swap while staying sharp on all PCs)
                TextureCache.MaxTextureSize = ResolveAdaptiveTextureMaxSize(totalMatCount);

                static bool ShouldSkipPredecodeParam(string? paramName)
                {
                    if (string.IsNullOrEmpty(paramName)) return false;
                    // Never skip Road_Mask / NoiseTexture / SmokeTexture / CloudTexture / Emissive needed by Material.cs!
                    if (paramName.Equals("Road_Mask", StringComparison.OrdinalIgnoreCase)
                        || paramName.Equals("RoadMask", StringComparison.OrdinalIgnoreCase)
                        || paramName.Equals("EdgeMask", StringComparison.OrdinalIgnoreCase)
                        || paramName.Equals("Noise", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("NoiseTexture", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("SmokeTexture", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("CloudTexture", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Emissive", StringComparison.OrdinalIgnoreCase))
                        return false;
                    return paramName.Contains("Noise", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Macro", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Detail", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Curvature", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Ambient", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Wind", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Wave", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Flow", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("LUT", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Ramp", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Gradient", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Dirt", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Grunge", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Scratch", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Breakup", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Height", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Bump", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Displacement", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Lichen", StringComparison.OrdinalIgnoreCase)
                        || paramName.Equals("Position", StringComparison.OrdinalIgnoreCase)
                        || paramName.Equals("X-Axis", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Pivot", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Weather", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Wetness", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Caustic", StringComparison.OrdinalIgnoreCase)
                        || paramName.Contains("Cloud", StringComparison.OrdinalIgnoreCase);
                }

                var lastUiPostTick = 0L;

                void PostProgress(int doneSteps, string title, bool force = false)
                {
                    var now = Environment.TickCount64;
                    if (!force && now - lastUiPostTick < 75) return;
                    lastUiPostTick = now;
                    var clampedDone = Math.Clamp(doneSteps, 0, Math.Max(1, totalSteps));
                    var pct = totalSteps > 0 ? (int)(clampedDone * 100L / totalSteps) : 100;
                    var elapsed = sw.Elapsed.ToString(@"m\:ss");
                    var ramMb = Environment.WorkingSet / (1024 * 1024);
                    TaskService.PostDispatcher(() =>
                    {
                        LoadCount = clampedDone;
                        LoadName = title;
                        LoadProgressDetail = $"{pct}% • {clampedDone:N0} / {totalSteps:N0} • {elapsed} • {ramMb:N0} MB";
                    });
                }

                void PredecodeMaterialInstanceTextures(UMaterialInterface matInterface, int waveId)
                {
                    if (matInterface is UMaterial directRootMat)
                    {
                        FortnitePorting.Rendering.Materials.Ue5MaterialAnalyzer.GetProfile(directRootMat);
                        MaterialCache.GetOrExtractBaseMaterialInfo(directRootMat, m => RenderMaterial.ExtractBaseMaterialInfo(m, predecodeTextures: true, waveId: waveId));
                        return;
                    }
                    if (matInterface is not UMaterialInstanceConstant startMic) return;
                    UUnrealMaterial? cur = startMic;
                    var depth = 0;
                    while (cur is UMaterialInstanceConstant mic && depth++ < 10)
                    {
                        foreach (var tp in mic.TextureParameterValues)
                        {
                            if (ShouldSkipPredecodeParam(tp.Name)) continue;
                            var resolved = tp.ParameterValue?.ResolvedObject;
                            var resolvedName = resolved?.GetPathName();
                            // Match exact maxSizeOverride rule in TextureCache.ResolveNonDiffuseMaxSize (eliminates 100% @512/@256 cache-miss!)
                            var capOverride = TextureCache.ResolveNonDiffuseMaxSize(tp.Name);
                            if (!string.IsNullOrEmpty(resolvedName) && TextureCache.IsCachedOrPredecoded(resolvedName, capOverride))
                                continue;
                            try
                            {
                                if (tp.ParameterValue?.Load<UTexture2D>() is { } tex)
                                {
                                    // Pin shared parent MIC textures (depth > 1) until end of Stage 2 so earlier waves never evict them!
                                    var effWaveId = depth > 1 ? 0 : waveId;
                                    TextureCache.Predecode(tex, maxSizeOverride: capOverride, waveId: effWaveId);
                                }
                            }
                            catch (Exception ex) { DebugSessionLogger.Log("MAT_PREDECODE_ERR", $"{tp.Name}: {ex.Message}"); }
                        }
                        if (!MaterialCache.TryLoadParentCached(mic.Parent?.ResolvedObject, out var parentMat) || parentMat is null)
                            break;
                        var parentPath = parentMat.GetPathName();
                        if (!string.IsNullOrEmpty(parentPath) && !walkedParents.TryAdd(parentPath, 0))
                        {
                            cur = parentMat;
                            break;
                        }
                        cur = parentMat;
                    }
                    if (cur is UMaterial rootMat)
                    {
                        FortnitePorting.Rendering.Materials.Ue5MaterialAnalyzer.GetProfile(rootMat);
                        MaterialCache.GetOrExtractBaseMaterialInfo(rootMat, m => RenderMaterial.ExtractBaseMaterialInfo(m, predecodeTextures: true, waveId: waveId));
                    }
                }

                // =========================================================================
                // STAGE 1: Double-buffered bounded wave loading of UBuildingTextureData -> GPU textures
                // Immediately releases every UBuildingTextureData IoPackage after each wave!
                // =========================================================================
                var tdDone = 0;
                var tdWaveSize = isConstrainedRam ? 32 : 64;
                var nextWaveId = 1;
                Task pendingTdUpload = Task.CompletedTask;
                tdSw.Start();
                if (totalTdCount > 0)
                {
                    PostProgress(0, $"Loading Building Textures (0 / {totalTdCount:N0})...", force: true);
                    for (var start = 0; start < totalTdCount; start += tdWaveSize)
                    {
                        var count = Math.Min(tdWaveSize, totalTdCount - start);
                        var waveId = nextWaveId++;
                        var waveObjs = new (string Path, UBuildingTextureData? Obj)[count];

                        await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = Math.Min(count, workerThreads) }, async (i, _) =>
                        {
                            var tdPath = tdPathList[start + i];
                            try
                            {
                                var tdObj = await _ueParse.Provider.SafeLoadPackageObjectAsync<UBuildingTextureData>(tdPath);
                                if (tdObj is not null)
                                {
                                    var tdNsCap = TextureCache.MaxTextureSize <= 512 ? (int?)256 : null;
                                    if (tdObj.Diffuse.TryLoad(out UTexture2D dTex)) TextureCache.Predecode(dTex, waveId: waveId);
                                    if (tdObj.Normal.TryLoad(out UTexture2D nTex)) TextureCache.Predecode(nTex, maxSizeOverride: tdNsCap, waveId: waveId);
                                    if (tdObj.Specular.TryLoad(out UTexture2D sTex)) TextureCache.Predecode(sTex, maxSizeOverride: tdNsCap, waveId: waveId);
                                    if (!tdObj.OverrideMaterial.IsNull && tdObj.OverrideMaterial.TryLoad(out UMaterialInterface ovMat))
                                        PredecodeMaterialInstanceTextures(ovMat, waveId);
                                    waveObjs[i] = (tdPath, tdObj);
                                }
                            }
                            catch (Exception ex) { DebugSessionLogger.Log("TD_LOAD_ERR", $"{tdPath}: {ex.Message}"); }

                            var curTd = System.Threading.Interlocked.Increment(ref tdDone);
                            PostProgress(curTd, $"Loading Building Textures ({curTd:N0} / {totalTdCount:N0})...");
                        });

                        // Backpressure: wait for previous TD wave upload only after CPU finishes next wave!
                        await pendingTdUpload;
                        CompactLohAdaptive(ref nextLohThreshold, lohHeadroom);

                        // Upload wave to GPU and store ONLY lightweight GPU-backed PreparedBuildingTextureData (ZERO UObject retention!)
                        var capturedWaveObjs = waveObjs;
                        var capturedTdWaveId = waveId;
                        var tdUploadTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        Context?.EnqueueCommand(() =>
                        {
                            try
                            {
                                for (var i = 0; i < capturedWaveObjs.Length; i++)
                                {
                                    var (tdPath, tdObj) = capturedWaveObjs[i];
                                    capturedWaveObjs[i] = default;
                                    if (tdObj is null) continue;
                                    try
                                    {
                                        var tdNsCap = TextureCache.MaxTextureSize <= 512 ? (int?)256 : null;
                                        FortnitePorting.Rendering.Data.Textures.Texture2D? diffGl = null;
                                        string? diffName = null;
                                        var dPath = tdObj.Diffuse.ResolvedObject?.GetPathName();
                                        if (TextureCache.TryGetOrCreateByPath(dPath, rejectNonDiffuse: true, out var cachedDiff))
                                        {
                                            diffGl = cachedDiff;
                                            diffName = tdObj.Diffuse.ResolvedObject?.Name.Text;
                                        }
                                        else if (tdObj.Diffuse.TryLoad(out UTexture2D dTex)
                                                 && !FortnitePorting.Rendering.Materials.MaterialMappings.IsLikelyNonDiffuseTexture(dTex))
                                        {
                                            diffGl = TextureCache.GetOrCreate(dTex);
                                            diffName = dTex.Name;
                                        }
                                        FortnitePorting.Rendering.Data.Textures.Texture2D? normGl = null;
                                        var nPath = tdObj.Normal.ResolvedObject?.GetPathName();
                                        if (TextureCache.TryGetOrCreateByPath(nPath, rejectNonDiffuse: false, out var cachedNorm, tdNsCap))
                                            normGl = cachedNorm;
                                        else if (tdObj.Normal.TryLoad(out UTexture2D nTex))
                                            normGl = TextureCache.GetOrCreate(nTex, tdNsCap);
                                        FortnitePorting.Rendering.Data.Textures.Texture2D? specGl = null;
                                        var sPath = tdObj.Specular.ResolvedObject?.GetPathName();
                                        if (TextureCache.TryGetOrCreateByPath(sPath, rejectNonDiffuse: false, out var cachedSpec, tdNsCap))
                                            specGl = cachedSpec;
                                        else if (tdObj.Specular.TryLoad(out UTexture2D sTex))
                                            specGl = TextureCache.GetOrCreate(sTex, tdNsCap);
                                        RenderMaterial? ovMatGl = null;
                                        string? ovMatPath = null;
                                        if (!tdObj.OverrideMaterial.IsNull && tdObj.OverrideMaterial.TryLoad(out UMaterialInterface ovMat))
                                        {
                                            ovMatGl = MaterialCache.GetOrCreate(ovMat);
                                            ovMatPath = ovMat.GetPathName();
                                        }
                                        var (tdTint, tdHasV2Tint) = MaterialCache.ExtractBuildingTextureDataTint(tdObj);
                                        preparedTdByPath[tdPath] = new PreparedBuildingTextureData(
                                            tdPath, diffGl, diffName, normGl, specGl, tdTint, ovMatGl, ovMatPath, tdHasV2Tint);
                                    }
                                    catch (Exception ex) { DebugSessionLogger.Log("TD_UPLOAD_ERR", $"{tdPath}: {ex.Message}"); }
                                }
                            }
                            finally
                            {
                                TextureCache.ClearPredecodedForWave(capturedTdWaveId);
                                tdUploadTcs.TrySetResult();
                            }
                        });
                        pendingTdUpload = tdUploadTcs.Task;
                    }
                    await pendingTdUpload;
                }
                tdSw.Stop();

                // =========================================================================
                // STAGE 2: Double-buffered bounded wave loading of unique UMaterialInterface
                // Max 2 waves (96-128 materials) in flight at any moment -> FLAT RAM + 100% CPU/GPU overlap!
                // =========================================================================
                var matDecodedCount = 0;
                var matUploadedCount = 0;
                Task pendingGlUpload = Task.CompletedTask;

                for (var start = 0; start < totalMatCount; start += waveSize)
                {
                    var count = Math.Min(waveSize, totalMatCount - start);
                    var waveId = nextWaveId++;
                    var waveItems = new (string Path, UMaterialInterface? Mat)[count];

                    // CPU parallel load + predecode wave N (overlaps with GL uploading wave N-1!)
                    var cpuWaveSw = System.Diagnostics.Stopwatch.StartNew();
                    await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = Math.Min(count, workerThreads) }, async (i, _) =>
                    {
                        var path = pathList[start + i];
                        try
                        {
                            var matObj = await _ueParse.Provider.SafeLoadPackageObjectAsync<UMaterialInterface>(path);
                            if (matObj is not null)
                            {
                                PredecodeMaterialInstanceTextures(matObj, waveId);
                                waveItems[i] = (path, matObj);
                            }
                        }
                        catch (Exception ex)
                        {
                            var topFrame = ex.StackTrace?
                                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                                .FirstOrDefault()?.Trim() ?? "-";
                            DebugSessionLogger.Log("MAT_LOAD_ERR", $"{path}: {ex.GetType().Name}: {ex.Message} | {topFrame}");
                        }

                        var curDecoded = System.Threading.Interlocked.Increment(ref matDecodedCount);
                        // Smooth progress interpolation between decoded & uploaded counts!
                        var blendedDone = totalTdCount + ((curDecoded + System.Threading.Volatile.Read(ref matUploadedCount)) / 2);
                        PostProgress(blendedDone, $"Loading Textures ({curDecoded:N0} / {totalMatCount:N0} materials)...");
                    });
                    cpuWaveSw.Stop();
                    stage2CpuMs += cpuWaveSw.ElapsedMilliseconds;

                    // Backpressure: wait for wave N-1 GL upload before queuing wave N!
                    var glWaitSw = System.Diagnostics.Stopwatch.StartNew();
                    await pendingGlUpload;
                    glWaitSw.Stop();
                    stage2GlWaitMs += glWaitSw.ElapsedMilliseconds;

                    // Adaptive LOH compaction with advancing high-water mark (never stalls, never leaks RAM!)
                    CompactLohAdaptive(ref nextLohThreshold, lohHeadroom);

                    var capturedItems = waveItems;
                    var capturedWaveId = waveId;
                    var capturedCount = count;
                    var glTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Context?.EnqueueCommand(() =>
                    {
                        var gsw = System.Diagnostics.Stopwatch.StartNew();
                        try
                        {
                            for (var i = 0; i < capturedItems.Length; i++)
                            {
                                var (p, matInterface) = capturedItems[i];
                                capturedItems[i] = default;
                                if (matInterface is null) continue;
                                try
                                {
                                    loadedByPath[p] = MaterialCache.GetOrCreate(matInterface);
                                }
                                catch (Exception ex) { DebugSessionLogger.Log("MAT_UPLOAD_ERR", $"{p}: {ex.Message}"); }
                            }
                        }
                        finally
                        {
                            gsw.Stop();
                            System.Threading.Interlocked.Add(ref glExecMs, gsw.ElapsedMilliseconds);
                            TextureCache.ClearPredecodedForWave(capturedWaveId);
                            var uploadedNow = System.Threading.Interlocked.Add(ref matUploadedCount, capturedCount);
                            PostProgress(totalTdCount + uploadedNow, $"Loading Textures ({uploadedNow:N0} / {totalMatCount:N0} materials)...", force: true);
                            glTcs.TrySetResult();
                        }
                    });
                    pendingGlUpload = glTcs.Task;
                }

                var finalGlWaitSw = System.Diagnostics.Stopwatch.StartNew();
                await pendingGlUpload;
                finalGlWaitSw.Stop();
                stage2GlWaitMs += finalGlWaitSw.ElapsedMilliseconds;

                // =========================================================================
                // STAGE 3: Apply materials to all renderers (pure in-memory, ZERO .utoc loads!)
                // =========================================================================
                var applySw = System.Diagnostics.Stopwatch.StartNew();
                PostProgress(totalSteps, $"Applying Textures to {renderers.Count:N0} meshes...", force: true);
                var applyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Context?.EnqueueCommand(() =>
                {
                    try
                    {
                        var tdListBuf = new List<(PreparedBuildingTextureData Data, int LayerIndex)>(4);
                        RenderMaterial? ResolveWithPreparedTextureData(string matPath, int slotIndex, List<(string Path, int Index)> tdPaths)
                        {
                            if (!loadedByPath.TryGetValue(matPath, out var baseMat))
                                return null;

                            tdListBuf.Clear();
                            for (var i = 0; i < tdPaths.Count; i++)
                            {
                                var (tdPath, tdIdx) = tdPaths[i];
                                if (preparedTdByPath.TryGetValue(tdPath, out var prepTd))
                                    tdListBuf.Add((prepTd, tdIdx));
                            }
                            if (tdListBuf.Count == 0)
                                return null;

                            return MaterialCache.GetOrCreateWithPreparedTextureData(matPath, baseMat, tdListBuf, allowOverrideMaterial: slotIndex == 0);
                        }

                        var hasPreparedTd = preparedTdByPath.Count > 0;
                        foreach (var (r, _) in renderers)
                            r.ApplyLoadedMaterials(loadedByPath, hasPreparedTd ? ResolveWithPreparedTextureData : null);
                        // Pre-register all bindless materials + upload Material SSBO ONCE here to eliminate mid-flight panning hitches!
                        var uniqueApplied = new HashSet<RenderMaterial>(loadedByPath.Values);
                        foreach (var (r, _) in renderers)
                        {
                            for (var mi = 0; mi < r.Materials.Length; mi++)
                                uniqueApplied.Add(r.Materials[mi]);
                        }
                        BindlessTextureManager.PreRegisterMaterials(uniqueApplied);
                        var ms = Scene?.ActorManager.GetSystem<MeshRenderSystem>();
                        ms?.MarkDirty();
                        ms?.FlushPendingSort();
                        OpenTK.Graphics.OpenGL.GL.Flush();
                    }
                    finally
                    {
                        TextureCache.ClearPredecoded();
                        preparedTdByPath.Clear();
                        applyTcs.TrySetResult();
                    }
                });
                await applyTcs.Task;
                applySw.Stop();
                MaterialCache.EndParentMaterialBatch();

                var glSyncTexDelta = TextureCache.GlSyncFallbackLoads - syncFallbacksAtStart;
                LastDeferredMaterialsTimingSummary = $"Td={tdSw.ElapsedMilliseconds}ms, Cpu={stage2CpuMs}ms, GlWait={stage2GlWaitMs}ms, GlExec={glExecMs}ms, Apply={applySw.ElapsedMilliseconds}ms, GlSyncTex={glSyncTexDelta}";
                _hasDeferredMaterials = false;
                Log.Information("3D Viewer loaded {Unique} unique materials ({Td} building TDs) for {Instances} meshes in {Ms} ms ({Summary}, MaxTex={Cap}px)",
                    loadedByPath.Count, totalTdCount, renderers.Count, sw.ElapsedMilliseconds, LastDeferredMaterialsTimingSummary, TextureCache.MaxTextureSize);
                DebugSessionLogger.LogSnapshot("LoadDeferredWorldMaterials", sw.ElapsedMilliseconds,
                    $"UniqueMats={loadedByPath.Count} | TDs={totalTdCount} | Instances={renderers.Count} | {LastDeferredMaterialsTimingSummary} | MaxTex={TextureCache.MaxTextureSize}px | TexFails={TextureCache.FailedTextureLoads}");
                // Record up to 25 white/1x1 diffuse materials so we can diagnose any remaining missing LOD0 building textures
                var whiteLogged = 0;
                var defDiff = RenderMaterial.DefaultDiffuse.Value;
                foreach (var kv in loadedByPath)
                {
                    var lm = kv.Value;
                    if (!lm.IsShadowProxy && (lm.Diffuse[0] is null || ReferenceEquals(lm.Diffuse[0], defDiff) || (lm.Diffuse[0]!.Width == 1 && lm.Diffuse[0]!.Height == 1)))
                    {
                        if (whiteLogged < 25)
                            DebugSessionLogger.Log("WHITE_MAT", $"{lm.SourceName} (Base={lm.BaseMaterialName}) Path={kv.Key} Tint=({lm.BaseColorTint.X:0.00},{lm.BaseColorTint.Y:0.00},{lm.BaseColorTint.Z:0.00}) Masked={lm.IsMasked} Trans={lm.IsTranslucent}");
                        whiteLogged++;
                    }
                }
                if (whiteLogged > 0)
                    DebugSessionLogger.Log("WHITE_MAT_SUMMARY", $"Total unique materials with 1x1 DefaultDiffuse: {whiteLogged} / {loadedByPath.Count}");
                if (_terrainRoot is not null)
                    _ = RebuildRvtSurfaceFoliageAsync();
                FortnitePorting.Exporting.Context.ExportContext.ReleaseViewerDecalMaterialRefs();
                loadedByPath.Clear();
                walkedParents.Clear();
                // Single compacting LOH sweep right as loading finishes (before user flies around):
                // reclaims ~1.5-2.1 GB of transient material/decode garbage with zero mid-flight stutter!
                TrimWorkingSet(aggressive: true);
                _ = Task.Run(RefreshStorageMonitorAsync);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to load deferred world materials");
            }
            finally
            {
                MaterialCache.EndParentMaterialBatch();
                Context?.Resume();
                _glHeavyLoadGate.Release();
                TaskService.PostDispatcher(() =>
                {
                    IsLoading = false;
                    IsLoadingWorld = false;
                });
            }
        });
    }
    partial void OnUseNormalMapsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableTextureAoChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnTextureAoStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnCavityStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnSkinBoostStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnSubsurfaceStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableSubsurfaceChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableRimLightChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnRimLightStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableSkyCloudsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnCloudDensityChanged(float value) => SyncRenderSettingsToScene();
    partial void OnSelectedObjectLodModeChanged(ObjectLodModeOption value) => SyncRenderSettingsToScene();
    partial void OnLodDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnSelectedTargetFpsChanged(TargetFpsOption value) => SyncRenderSettingsToScene();
    partial void OnEnableAlphaMaskChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableShadowsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnFarShadowDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnShadowPcfScaleChanged(float value) => SyncRenderSettingsToScene();
    partial void OnShadowBiasScaleChanged(float value) => SyncRenderSettingsToScene();
    partial void OnShadowLiftScaleChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableContactShadowsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnContactShadowStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnContactShadowDistanceScaleChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableAmbientOcclusionChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableFoliageAmbientOcclusionChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableGrassAmbientOcclusionChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableCropAmbientOcclusionChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnAmbientOcclusionStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnShowGroundFoliageChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnShowGeneratedTerrainFoliageChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableGrassStructureExclusionChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnTerrainFoliageDensityChanged(float value) => SyncRenderSettingsToScene();
    partial void OnGroundFoliageDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnEnableFoliageWpoChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableTreeWpoChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnWpoMaxDistanceChanged(float value) => SyncRenderSettingsToScene();
    partial void OnShowWaterChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnEnableTranslucentWindowsChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnShowVfxParticlesChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnWaterLevelChanged(float value) => SyncRenderSettingsToScene();
    partial void OnWaterSaturationChanged(float value) => SyncRenderSettingsToScene();
    partial void OnWaterBrightnessChanged(float value) => SyncRenderSettingsToScene();
    partial void OnWaterHueShiftChanged(float value) => SyncRenderSettingsToScene();
    partial void OnWaterClarityChanged(float value) => SyncRenderSettingsToScene();
    partial void OnWaterFoamStrengthChanged(float value) => SyncRenderSettingsToScene();
    private bool _suppressTimePresetSync;

    partial void OnEnableFogChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnFogStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnFogHeightMistScaleChanged(float value) => SyncRenderSettingsToScene();
    partial void OnGroundMistStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnFarHorizonHazeStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnWallCloudMistStrengthChanged(float value) => SyncRenderSettingsToScene();
    partial void OnFogStartDistOffsetChanged(float value) => SyncRenderSettingsToScene();
    partial void OnFogMaxOpacityChanged(float value) => SyncRenderSettingsToScene();
    partial void OnFogColorPresetIndexChanged(int value) => SyncRenderSettingsToScene();
    partial void OnWeatherPresetIndexChanged(int value) => SyncRenderSettingsToScene();
    partial void OnAtmosphereQualityIndexChanged(int value) => SyncRenderSettingsToScene();
    partial void OnSunAzimuthDegChanged(float value) => SyncRenderSettingsToScene();
    partial void OnAutoCycleTimeOfDayChanged(bool value) => SyncRenderSettingsToScene();
    partial void OnTimeOfDayCycleSpeedChanged(float value) => SyncRenderSettingsToScene();

    partial void OnTimeOfDayPresetIndexChanged(int value)
    {
        var preset = (ETimeOfDayPreset)Math.Clamp(value, 0, (int)ETimeOfDayPreset.Custom);
        if (!_suppressTimePresetSync && preset != ETimeOfDayPreset.Custom)
        {
            var mapHrs = Scene.ActiveAtmosphere.InitialMapTimeOfDayHours;
            _suppressTimePresetSync = true;
            TimeOfDayHours = AtmosphereController.PresetToHours(preset, mapHrs);
            TimeOfDayLabel = AtmosphereController.FormatHours(TimeOfDayHours);
            _suppressTimePresetSync = false;
        }
        SyncRenderSettingsToScene();
    }

    partial void OnTimeOfDayHoursChanged(float value)
    {
        TimeOfDayLabel = AtmosphereController.FormatHours(value);
        if (!_suppressTimePresetSync)
        {
            _suppressTimePresetSync = true;
            TimeOfDayPresetIndex = (int)ETimeOfDayPreset.Custom;
            _suppressTimePresetSync = false;
        }
        SyncRenderSettingsToScene();
    }



    private int _streamMeshCount;
    private long _streamTriCount;
    private UObject? _streamFirstPreviewObj;
    private MapInfo? _streamMapInfo;
    private System.Diagnostics.Stopwatch? _streamSw;
    public static long StreamStageAMs;
    public static long StreamStageAUniqueCount;
    public static long StreamStageBMs;
    public static long StreamStageBSpawnMs;
    public static long StreamStageBFlushMs;
    public static long StreamStageBActorCount;
    public static int StreamChunkCount;

    public void SetLoadedDetailCellBounds(IReadOnlyList<(float MinX, float MinZ, float MaxX, float MaxZ)> bounds)
    {
        var copy = bounds.ToArray();
        Context?.EnqueueCommand(() =>
        {
            Scene?.ActorManager.GetSystem<MeshRenderSystem>()?.SetLoadedDetailCellBounds(copy);
        });
    }

    public Task BeginStreamingWorldLoadAsync(int totalCells, MapInfo? mapInfo)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context?.EnqueueCommand(() =>
        {
            try
            {
                Context?.Pause();
                ClearSceneAndReleaseMemory(clearCaches: true);
                StaticMeshGeometryCache.ResetLoadStats();
                StaticMeshMegaBuffer.ResetStats();
                FortnitePorting.Exporting.Context.ExportContext.ResetViewerLoadStats();
                var cacheCap = SystemStorageMonitor.IsConstrainedRamMachine ? 1536 : 8192;
                (_ueParse.Provider as global::CUE4Parse.FileProvider.Vfs.AbstractVfsFileProvider)?.BeginScopedIoPackageCache(cacheCap);
                StreamStageAMs = 0;
                StreamStageAUniqueCount = 0;
                StreamStageBMs = 0;
                StreamStageBSpawnMs = 0;
                StreamStageBFlushMs = 0;
                StreamStageBActorCount = 0;
                StreamChunkCount = 0;
                FortnitePorting.Exporting.Context.ExportContext.ViewerIsStaticMeshCached = static path => StaticMeshGeometryCache.Contains(path, 0) || StaticMeshGeometryCache.Contains(path, 1);
                _hasDeferredMaterials = true;
                TextureCache.MaxTextureSize = ResolveAdaptiveTextureMaxSize(totalCells * 3);
                _streamMeshCount = 0;
                _streamTriCount = 0;
                _streamFirstPreviewObj = null;
                _streamMapInfo = mapInfo;
                _streamSw = System.Diagnostics.Stopwatch.StartNew();

                TaskService.PostDispatcher(() =>
                {
                    IsLoading = true;
                    IsLoadingWorld = true;
                    LoadCount = 0;
                    TotalCount = Math.Max(1, totalCells);
                    LoadName = "Streaming Map Cells...";
                    LoadProgressDetail = $"0% • 0 / {totalCells} cells • 0:00";
                    _suppressUseTexturesHandler = true;
                    UseTextures = false;
                    _suppressUseTexturesHandler = false;
                    ApplyMapTerrainDefaults(mapInfo?.Name);
                });
                tcs.TrySetResult();
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public void UpdateStreamingProgress(int doneCells, int totalCells)
    {
        var pct = totalCells > 0 ? (int)(doneCells * 100L / totalCells) : 100;
        var elapsed = _streamSw?.Elapsed.ToString(@"m\:ss") ?? "0:00";
        var mc = _streamMeshCount;
        var ramMb = Environment.WorkingSet / (1024 * 1024);
        TaskService.PostDispatcher(() =>
        {
            LoadCount = doneCells;
            LoadName = $"Streaming Map Cells ({mc:N0} meshes)...";
            LoadProgressDetail = $"{pct}% • {doneCells} / {totalCells} cells • {elapsed} • {ramMb:N0} MB";
        });
    }

    public async Task AppendStreamingWorldChunkAsync(MeshExport[] chunkExports, int doneCells, int totalCells)
    {
        const int worldLodLevel = 1;

        // Stage A (Background CPU threads — OFF the GL thread!):
        // Extract & pack ONLY newly seen UStaticMesh geometries in parallel across all CPU cores!
        var stageASw = System.Diagnostics.Stopwatch.StartNew();
        var chunkUniqueCount = 0;
        await Task.Run(() =>
        {
            var uniqueMeshes = new Dictionary<string, (UStaticMesh Mesh, int Lod)>(StringComparer.OrdinalIgnoreCase);
            void CollectUnique(ExportMesh em)
            {
                if (!em.IsEmpty && em.SourceMesh is UStaticMesh sm && !ShouldSkipWorldMesh(em.Name, sm.Name))
                {
                    var targetLod = (em.HlodLevel > 0 && !em.IsImpostorOnlyProxy) ? 0 : worldLodLevel;
                    var meshPath = sm.GetPathName();
                    if (!StaticMeshGeometryCache.Contains(meshPath, targetLod))
                        uniqueMeshes.TryAdd(meshPath, (sm, targetLod));
                }
                foreach (var ch in em.Children)
                    CollectUnique(ch);
            }
            foreach (var me in chunkExports)
            {
                foreach (var em in ResolveEffectiveMeshes(me))
                    CollectUnique(em);
            }
            chunkUniqueCount = uniqueMeshes.Count;

            if (uniqueMeshes.Count > 1)
            {
                // Cap Stage A pack threads to half the logical cores so overlapped Export workers stay hot without thrashing!
                var workers = Math.Clamp(Environment.ProcessorCount / 2, 3, 6);
                Parallel.ForEach(uniqueMeshes.Values, new ParallelOptions { MaxDegreeOfParallelism = workers }, item =>
                {
                    try { StaticMeshGeometryCache.GetOrCreate(item.Mesh, item.Lod); } catch { }
                });
            }
            else if (uniqueMeshes.Count == 1)
            {
                foreach (var item in uniqueMeshes.Values)
                {
                    try { StaticMeshGeometryCache.GetOrCreate(item.Mesh, item.Lod); } catch { }
                }
            }
        });
        stageASw.Stop();
        System.Threading.Interlocked.Add(ref StreamStageAMs, stageASw.ElapsedMilliseconds);
        System.Threading.Interlocked.Add(ref StreamStageAUniqueCount, chunkUniqueCount);

        // Stage B (Fast GL thread): upload new MegaBuffer vertices & attach lightweight actors!
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context?.EnqueueCommand(() =>
        {
            var stageBSw = System.Diagnostics.Stopwatch.StartNew();
            var spawnT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                UObject? dummySkel = null;
                foreach (var meshExport in chunkExports)
                {
                    _streamFirstPreviewObj ??= meshExport.SourceAsset;
                    Dictionary<string, UMaterialInterface>? swapMaterials = null;
                    if (meshExport.OverrideMaterials.Count > 0)
                    {
                        swapMaterials = new Dictionary<string, UMaterialInterface>(StringComparer.OrdinalIgnoreCase);
                        foreach (var ov in meshExport.OverrideMaterials)
                        {
                            if (ov.Material?.SourceMaterial is not null && !string.IsNullOrWhiteSpace(ov.MaterialNameToSwap))
                                swapMaterials[ov.MaterialNameToSwap] = ov.Material.SourceMaterial;
                        }
                    }

                    var exportRoot = new Actor(meshExport.Name);
                    exportRoot.Components.Add(new SpatialComponent("ExportRoot", new Transform { Position = Vector3.Zero }));
                    var maxExtentX = 0f;

                    foreach (var exportMesh in ResolveEffectiveMeshes(meshExport))
                    {
                        SpawnExportMesh(
                            exportMesh,
                            exportRoot,
                            swapMaterials,
                            null,
                            worldLodLevel,
                            skipMaterials: true,
                            isWorldScene: true,
                            ref _streamFirstPreviewObj,
                            ref dummySkel,
                            ref _streamMeshCount,
                            ref _streamTriCount,
                            ref maxExtentX);
                    }

                    // Release managed CUE4Parse references from this cell immediately so GC keeps RAM flat!
                    meshExport.Meshes.Clear();
                    meshExport.OverrideMaterials.Clear();
                    meshExport.SourceAsset = null;

                    PreviewRoot.Children.Add(exportRoot);
                }

                var spawnDone = System.Diagnostics.Stopwatch.GetTimestamp();
                var invMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                StreamStageBSpawnMs += (long)((spawnDone - spawnT0) * invMs);
                StreamStageBActorCount = _streamMeshCount;

                OpenTK.Graphics.OpenGL.GL.Flush();
                var flushDone = System.Diagnostics.Stopwatch.GetTimestamp();
                StreamStageBFlushMs += (long)((flushDone - spawnDone) * invMs);
                stageBSw.Stop();
                StreamStageBMs += stageBSw.ElapsedMilliseconds;
                StreamChunkCount++;
                UpdateStreamingProgress(doneCells, totalCells);
                tcs.TrySetResult();
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        await tcs.Task;
    }

    public Task FinishStreamingWorldLoadAsync(int totalCells)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Context?.EnqueueCommand(() =>
        {
            try
            {
                var meshSystem = Scene.ActorManager.GetSystem<MeshRenderSystem>();
                DrainPendingViewerVfxEmitters(meshSystem);
                var (worldCenter, worldRadius) = meshSystem?.GetWorldBounds() ?? (Vector3.Zero, 1f);
                Log.Information("3D Viewer streamed {Cells} cells: center={Center}, radius={Radius:0.0}m, meshes={Meshes}, tris={Tris}",
                    totalCells, worldCenter, worldRadius, _streamMeshCount, _streamTriCount);
                Scene.ActiveCamera?.FrameBounds(worldCenter, worldRadius);

                var autoCameraSpeed = worldRadius > 25f ? Math.Clamp(worldRadius * 0.35f, 15f, 350f) : 5f;
                if (Scene.ActiveCamera is not null)
                    Scene.ActiveCamera.Speed = autoCameraSpeed;

                var capturedMeshCount = _streamMeshCount;
                var capturedTriCount = _streamTriCount;
                var capturedFirstObj = _streamFirstPreviewObj;
                var mapInfoForTerrain = _streamMapInfo ?? MapVM?.SelectedMap?.MapInfo;
                var ramNowMb = Environment.WorkingSet / (1024 * 1024);

                FortnitePorting.Exporting.Context.ExportContext.ViewerIsStaticMeshCached = null;
                FortnitePorting.Exporting.Context.ExportContext.ClearViewerBlueprintCaches();
                (_ueParse.Provider as global::CUE4Parse.FileProvider.Vfs.AbstractVfsFileProvider)?.EndScopedIoPackageCache();
                Context?.Resume();
                var trimTask = Task.Run(() =>
                {
                    TrimWorkingSet(aggressive: true);
                    _ = RefreshStorageMonitorAsync();
                });
                if (mapInfoForTerrain is not null)
                {
                    _ = Task.Run(async () =>
                    {
                        var atm = await MapAtmosphereExtractor.ExtractAsync(mapInfoForTerrain);
                        Context?.EnqueueCommand(() => Scene.ActiveAtmosphere = atm);
                    });
                }

                TaskService.PostDispatcher(() =>
                {
                    _isWorldSceneActive = true;
                    _isCustomLobbyEnvActive = false;
                    _isInfinityLobbyEnvActive = false;
                    _isDesert4300LobbyEnvActive = false;
                    IsLobbySceneActive = false;
                    ShowLobbyUi = false;
                    IsGameSessionActive = false;
                    IsGameInMatch = false;
                    GameSessionLobbyPath = null;
                    GameSessionMapPath = null;
                    GameSessionFdatPath = null;
                    IsEmotePlaying = false;
                    SetActiveFdat(null);
                    NotifySnapshotButtonsChanged();
                    ShowGrid = false;
                    if (SelectedBackground.Label == "Studio Dark" && BackgroundPresets.Length > 1)
                        SelectedBackground = BackgroundPresets[1];
                    _currentMapInfo = mapInfoForTerrain;
                    HasMapTerrainSource = !string.IsNullOrWhiteSpace(mapInfoForTerrain?.MapPath);
                    _suppressTerrainToggle = true;
                    ShowTerrain = false;
                    _suppressTerrainToggle = false;
                    SyncRenderSettingsToScene();
                    _characterSignatureMontage = null;
                    CustomDisplayName = $"Map ({totalCells} cells)";
                    CustomTypeName = "World Partition Map";
                    PrimaryObject = capturedFirstObj;
                    HasPreviewContent = capturedMeshCount > 0;
                    CurrentAnimation = null;
                    MeshCount = capturedMeshCount;
                    TriangleCount = capturedTriCount;
                    SceneStatsText = $"{FormatStats(capturedMeshCount, capturedTriCount)} • {ramNowMb:N0} MB";
                    CameraSpeed = autoCameraSpeed;
                    RebuildLobbyPoses(null);
                    SyncFromPose(forceSectionRefresh: true);
                    IsLoadingWorld = false;
                    IsLoading = false;
                    _ = trimTask.ContinueWith(_ =>
                    {
                        var trimmedMb = Environment.WorkingSet / (1024 * 1024);
                        TaskService.PostDispatcher(() =>
                            SceneStatsText = $"{FormatStats(capturedMeshCount, capturedTriCount)} • {trimmedMb:N0} MB");
                        tcs.TrySetResult();
                    }, TaskScheduler.Default);
                });
            }
            catch (Exception ex)
            {
                Context?.Resume();
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    public void LoadExports(IEnumerable<MeshExport> exports)
    {
        var exportList = exports.ToArray();
        Context?.EnqueueCommand(() =>
        {
            var isWorldScene = exportList.Length > 0 && exportList.All(e => e.Type is EExportType.World);
            var showWorldProgress = isWorldScene || exportList.Any(e => e.Meshes.Count > 25);
            var totalItems = exportList.Sum(e => Math.Max(1, e.Meshes.Count));
            var loadSw = System.Diagnostics.Stopwatch.StartNew();

            Context?.Pause();

            TaskService.PostDispatcher(() =>
            {
                IsLoading = true;
                IsLoadingWorld = showWorldProgress;
                LoadCount = 0;
                TotalCount = totalItems;
                LoadName = isWorldScene ? "Loading Map Geometry (No Textures)..." : "Loading 3D Model...";
                LoadProgressDetail = $"0% • 0 / {totalItems} • 0:00";
                if (isWorldScene)
                {
                    _suppressUseTexturesHandler = true;
                    UseTextures = false;
                    _suppressUseTexturesHandler = false;
                }
            });

            try
            {
                TextureCache.PackageTextureLoader ??= path => _ueParse.Provider?.SafeLoadPackageObject<UTexture2D>(path);
                MaterialCache.BeginParentMaterialBatch();
                ClearSceneAndReleaseMemory(clearCaches: true);
                _hasDeferredMaterials = isWorldScene;
                TextureCache.MaxTextureSize = isWorldScene
                    ? (totalItems > 1000 ? 256 : 512)
                    : 0;

                UObject? primarySkeletalObject = null;
                UObject? firstPreviewObject = null;
                UAnimationAsset? firstAnimation = null;

                var meshCount = 0;
                long triangleCount = 0;
                var placementOffset = Vector3.Zero;

                var currentItem = 0;
                var worldLodLevel = isWorldScene ? 1 : 0;
                // World scenes ALWAYS load geometry-first without decoding textures for max speed & min RAM!
                var skipMaterials = isWorldScene;

                // Pre-decode all unique static mesh LOD geometries in parallel across all CPU cores!
                if (isWorldScene && totalItems > 30)
                {
                    var uniqueMeshes = new Dictionary<string, (UStaticMesh Mesh, int Lod)>(StringComparer.OrdinalIgnoreCase);
                    void CollectUniqueMeshes(ExportMesh em)
                    {
                        if (!em.IsEmpty && em.SourceMesh is UStaticMesh sm && !ShouldSkipWorldMesh(em.Name, sm.Name))
                        {
                            var effLod = worldLodLevel >= 2 && IsTreeMesh(em.Name, sm.Name) ? 1 : worldLodLevel;
                            var k = $"{sm.GetPathName()}@LOD{effLod}";
                            uniqueMeshes.TryAdd(k, (sm, effLod));
                        }
                        foreach (var ch in em.Children)
                            CollectUniqueMeshes(ch);
                    }
                    foreach (var me in exportList)
                    {
                        foreach (var em in ResolveEffectiveMeshes(me))
                            CollectUniqueMeshes(em);
                    }

                    if (uniqueMeshes.Count > 1)
                    {
                        var workers = Math.Clamp(Environment.ProcessorCount - 1, 2, 12);
                        Parallel.ForEach(uniqueMeshes.Values, new ParallelOptions { MaxDegreeOfParallelism = workers }, item =>
                        {
                            try
                            {
                                StaticMeshGeometryCache.GetOrCreate(item.Mesh, item.Lod);
                            }
                            catch { }
                        });
                    }
                }

                foreach (var meshExport in exportList)
                {
                    firstPreviewObject ??= meshExport.SourceAsset;
                    var exportAnimation = meshExport.Animation?.SourceAnimation;
                    firstAnimation ??= exportAnimation;

                    var swapMaterials = new Dictionary<string, UMaterialInterface>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ov in meshExport.OverrideMaterials)
                    {
                        if (ov.Material?.SourceMaterial is not null && !string.IsNullOrWhiteSpace(ov.MaterialNameToSwap))
                            swapMaterials[ov.MaterialNameToSwap] = ov.Material.SourceMaterial;
                    }

                    var effectiveMeshes = ResolveEffectiveMeshes(meshExport);

                    OutfitSpawnContext? outfitCtx = null;
                    if (!isWorldScene)
                    {
                        outfitCtx = new OutfitSpawnContext();
                        PopulateOutfitContext(outfitCtx, meshExport, effectiveMeshes);
                    }

                    var exportRoot = new Actor(meshExport.Name);
                    exportRoot.Components.Add(new SpatialComponent("ExportRoot", new Transform { Position = isWorldScene ? Vector3.Zero : placementOffset }));

                    var maxExtentX = 0f;
                    var isCharacterStyle = meshExport.Type is EExportType.Outfit or EExportType.Backpack
                        or EExportType.CharacterPart or EExportType.FallGuysOutfit or EExportType.SideKick
                        or EExportType.Kicks or EExportType.Pet;

                    foreach (var exportMesh in effectiveMeshes)
                    {
                        currentItem++;
                        if (showWorldProgress && (currentItem == 1 || currentItem % 25 == 0 || currentItem == totalItems))
                        {
                            var c = currentItem;
                            var n = exportMesh.Name;
                            var pct = totalItems > 0 ? (int)(c * 100L / totalItems) : 100;
                            var elapsed = loadSw.Elapsed.ToString(@"m\:ss");
                            TaskService.PostDispatcher(() =>
                            {
                                LoadCount = c;
                                LoadName = $"Loading Geometry: {n}";
                                LoadProgressDetail = $"{pct}% • {c} / {totalItems} • {elapsed}";
                            });
                        }

                        if (currentItem % 250 == 0)
                        {
                            OpenTK.Graphics.OpenGL.GL.Flush();
                        }

                        SpawnExportMesh(
                            exportMesh,
                            exportRoot,
                            swapMaterials,
                            isCharacterStyle ? exportAnimation : null,
                            worldLodLevel,
                            skipMaterials,
                            isWorldScene,
                            ref firstPreviewObject,
                            ref primarySkeletalObject,
                            ref meshCount,
                            ref triangleCount,
                            ref maxExtentX,
                            outfitCtx);
                    }

                    if (outfitCtx is not null)
                    {
                        if (outfitCtx.PrimaryBodyActor?.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent bodyComp)
                        {
                            // Share body/head collider spheres across all outfit parts (hair/hat/cape collide cleanly with head & chest!)
                            Func<IReadOnlyList<(Vector3 Center, float Radius)>> colliderProvider = () =>
                            {
                                _sharedBodyColliders.Clear();
                                bodyComp.Renderer.Pose.AppendBodyColliders(bodyComp.WorldMatrix, _sharedBodyColliders);
                                return _sharedBodyColliders;
                            };
                            var headPoseWs = (outfitCtx.PrimaryHeadActor?.MeshComponent as FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent)?.Renderer.Pose;
                            var pendingActorsWs = new HashSet<MeshActor>(outfitCtx.PendingAttachments.Select(p => p.Actor));
                            foreach (var skActor in _skeletalActors)
                            {
                                if (!ReferenceEquals(skActor, outfitCtx.PrimaryBodyActor)
                                    && skActor.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent partComp)
                                {
                                    partComp.Renderer.ExternalColliderProvider = colliderProvider;
                                    // Skip GroundOffsetSource on socket-attached parts (their MeshComponent.Transform already inherits
                                    // the ground-shifted socket from Body/Head — applying it again doubles vertical offset!).
                                    if (!pendingActorsWs.Contains(skActor))
                                    {
                                        partComp.Renderer.Pose.GroundOffsetSource = bodyComp.Renderer.Pose;
                                        bodyComp.Renderer.AfterAnimationUpdate += _ => partComp.Renderer.RefreshGroundOffsetFromSource();
                                    }
                                }
                            }

                            if (outfitCtx.PendingAttachments.Count > 0)
                            {
                                foreach (var (attachActor, sockName, attachMeta) in outfitCtx.PendingAttachments)
                                {
                                    var isBpAttach = attachActor.Name.Contains("Backpack", StringComparison.OrdinalIgnoreCase)
                                                     || sockName.Contains("backpack", StringComparison.OrdinalIgnoreCase)
                                                     || sockName.Contains("cape", StringComparison.OrdinalIgnoreCase);
                                    void UpdateAttach()
                                    {
                                        if (TryResolveAttachmentTransform(
                                                bodyComp.Renderer.Pose,
                                                attachMeta,
                                                sockName,
                                                isBpAttach,
                                                attachMeta is ExportHatMeta || !isBpAttach,
                                                outfitCtx.BodyGender,
                                                outfitCtx.BodyType,
                                                out _,
                                                out var tf,
                                                headPoseWs))
                                        {
                                            attachActor.MeshComponent.Transform = new Transform(tf);
                                        }
                                    }
                                    UpdateAttach();
                                    bodyComp.Renderer.AfterAnimationUpdate += _ => UpdateAttach();
                                    outfitCtx.SocketAttachments++;
                                }
                            }
                        }
                        LastOutfitStats = (outfitCtx.ParamOverrides.Count, outfitCtx.MorphsApplied, outfitCtx.SocketAttachments);
                    }

                    // Immediately release managed CUE4Parse references from this cell/export so GC can reclaim them
                    meshExport.Meshes.Clear();
                    meshExport.OverrideMaterials.Clear();
                    meshExport.OverrideParameters.Clear();
                    meshExport.OverrideMorphTargets.Clear();
                    meshExport.SourceAsset = null;

                    PreviewRoot.Children.Add(exportRoot);

                    if (!isWorldScene && exportList.Length > 1)
                    {
                        placementOffset.X += MathF.Max(maxExtentX, 1.5f) + 1.0f;
                    }
                }

                var meshSystem = Scene.ActorManager.GetSystem<MeshRenderSystem>();
                DrainPendingViewerVfxEmitters(meshSystem);
                var (worldCenter, worldRadius) = meshSystem?.GetWorldBounds() ?? (Vector3.Zero, 1f);
                Log.Information("3D Viewer framed bounds: center={Center}, radius={Radius:0.0}m, meshes={Meshes}, tris={Tris}",
                    worldCenter, worldRadius, meshCount, triangleCount);
                Scene.ActiveCamera?.FrameBounds(worldCenter, worldRadius);

                var autoCameraSpeed = worldRadius > 25f
                    ? Math.Clamp(worldRadius * 0.35f, 15f, 350f)
                    : 5f;
                if (Scene.ActiveCamera is not null)
                    Scene.ActiveCamera.Speed = autoCameraSpeed;

                var displayName = exportList.Length == 1
                    ? exportList[0].Name
                    : isWorldScene
                        ? $"Map ({exportList.Length} cells)"
                        : $"{exportList.Length} Exported Assets";
                var typeName = exportList.Length == 1
                    ? exportList[0].Type.Description
                    : isWorldScene
                        ? "World Partition Map"
                        : "Combined Scene";

                var primaryObject = primarySkeletalObject ?? firstPreviewObject;
                var hasPreviewContent = meshCount > 0 || firstPreviewObject is not null;
                var capturedMeshCount = meshCount;
                var capturedTriCount = triangleCount;
                var capturedSpeed = autoCameraSpeed;
                var mapInfoForTerrain = isWorldScene ? MapVM?.SelectedMap?.MapInfo : null;

                TaskService.PostDispatcher(() =>
                {
                    _isWorldSceneActive = isWorldScene;
                    _isCustomLobbyEnvActive = false;
                    _isInfinityLobbyEnvActive = false;
                    _isDesert4300LobbyEnvActive = false;
                    IsLobbySceneActive = false;
                    ShowLobbyUi = false;
                    NotifySnapshotButtonsChanged();
                    if (isWorldScene)
                    {
                        ShowGrid = false; // Hide studio floor grid on World Maps so it never shows through underwater rocks!
                        if (SelectedBackground.Label == "Studio Dark" && BackgroundPresets.Length > 1)
                            SelectedBackground = BackgroundPresets[1]; // Auto-switch world maps to Fortnite Daylight Sky atmosphere!
                    }
                    else
                    {
                        ShowGrid = true;
                        if (!UseTextures)
                        {
                            _suppressUseTexturesHandler = true;
                            UseTextures = true;
                            _suppressUseTexturesHandler = false;
                        }
                        if (SelectedBackground.Label == "Fortnite Daylight Sky" && BackgroundPresets.Length > 0)
                            SelectedBackground = BackgroundPresets[0]; // Crisp Studio Dark backdrop for individual models/cars/outfits!
                    }
                    _currentMapInfo = mapInfoForTerrain;
                    HasMapTerrainSource = !string.IsNullOrWhiteSpace(mapInfoForTerrain?.MapPath);
                    _suppressTerrainToggle = true;
                    ShowTerrain = false;
                    _suppressTerrainToggle = false;
                    SyncRenderSettingsToScene();
                    _characterSignatureMontage = firstAnimation as UAnimMontage;
                    CustomDisplayName = displayName;
                    CustomTypeName = typeName;
                    PrimaryObject = primaryObject;
                    HasPreviewContent = hasPreviewContent;
                    CurrentAnimation = firstAnimation;
                    MeshCount = capturedMeshCount;
                    TriangleCount = capturedTriCount;
                    SceneStatsText = FormatStats(capturedMeshCount, capturedTriCount);
                    CameraSpeed = capturedSpeed;
                    RebuildLobbyPoses(firstAnimation);
                    SyncFromPose(forceSectionRefresh: true);
                });

                // Reclaim temporary export DTOs in background AFTER the 3D scene is already rendered and interactive (zero 95-100% freeze!)
                _ = Task.Run(TrimWorkingSet);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "3D Viewer failed while loading exported scene");
            }
            finally
            {
                MaterialCache.EndParentMaterialBatch();
                Context?.Resume();
                TaskService.PostDispatcher(() =>
                {
                    IsLoadingWorld = false;
                    IsLoading = false;
                });
            }
        });
    }

    private void PopulateOutfitContext(OutfitSpawnContext outfitCtx, MeshExport meshExport, IReadOnlyList<ExportMesh> effectiveMeshes)
    {
        foreach (var ovParam in meshExport.OverrideParameters)
        {
            var texList = new List<(string Name, UTexture2D Texture)>(ovParam.Textures.Count);
            foreach (var tp in ovParam.Textures)
            {
                var texObj = tp.Texture.SourceTexture ?? _ueParse.Provider?.SafeLoadPackageObject<UTexture2D>(tp.Texture.Path);
                if (texObj is not null)
                    texList.Add((tp.Name, texObj));
            }
            var vecList = ovParam.Vectors.Select(v => (v.Name, v.Value)).ToList();
            var scList = ovParam.Scalars.Select(s => (s.Name, s.Value)).ToList();
            if (texList.Count > 0 || vecList.Count > 0 || scList.Count > 0)
                outfitCtx.ParamOverrides.Add(new MaterialOverrideParamSet(ovParam.MaterialNameToAlter ?? string.Empty, texList, vecList, scList));
        }
        foreach (var om in meshExport.OverrideMorphTargets)
            outfitCtx.OverrideMorphs[om.Name] = om.Value;

        foreach (var em in effectiveMeshes)
        {
            if (em is ExportPart ep)
            {
                if (ep.Type == EFortCustomPartType.Body)
                {
                    outfitCtx.BodyGender = ep.GenderPermitted;
                    outfitCtx.BodyType = ep.BodyTypesPermitted;
                }
                if (ep.Meta is ExportHatMeta { HatType: { Length: > 0 } ht }
                    && Enum.TryParse<ECustomHatType>(ht, true, out var parsedHat))
                    outfitCtx.ActiveHatType ??= parsedHat;
                if (ep.Meta is ExportHeadMeta { SkinColor: var sc }
                    && (sc.R > 0.01f || sc.G > 0.01f || sc.B > 0.01f))
                    outfitCtx.HeadSkinColor ??= sc;
            }
        }
    }

    private static List<ExportMesh> ResolveEffectiveMeshes(MeshExport meshExport)
    {
        var result = new List<ExportMesh>(meshExport.Meshes);
        if (meshExport.OverrideMeshes.Count == 0)
            return result;

        foreach (var overrideMesh in meshExport.OverrideMeshes)
        {
            if (overrideMesh is ExportPart overridePart)
            {
                var existingIndex = result.FindIndex(m => m is ExportPart p && p.Type == overridePart.Type);
                if (existingIndex >= 0)
                    result[existingIndex] = overridePart;
                else
                    result.Add(overridePart);
            }
            else
            {
                result.Add(overrideMesh);
            }
        }

        return result;
    }

    private static readonly string[] IgnoredWorldActorKeywords =
    [
        "BlockingVolume",
        "TriggerVolume",
        "KillZVolume",
        "PainCausingVolume",
        "NavMeshBoundsVolume",
        "PostProcessVolume",
        "RVTVolume",
        "WaterBodyExclusionVolume",
        "WaterDisplacementMask",
        "AnalyticNoiseFog",
        "ExponentialHeightFog",
        "FogSheet",
        "SkyAtmosphere",
        "SkySphere",
        "LevelBounds",
        "CullDistanceVolume",
        "LightmassImportanceVolume",
        "S_Chest_FX",
        "SmokeSheet",
        "SM_Motes_",
        "SimpleCollision",
        "JumpCollision",
        "Ambient_Cone",
        "Lightshaft",
        "LightShaft",
        "LightCone",
        "UrbanLightCone",
        "Geyser_FX",
        "WaterSpout",
        "Whirlpool",
        "Vortex_Mesh",
        "Updraft_Mesh",
        "S_Elevation_Ground",
        "FlopperSpawn",
        "FishingHole",
        "FishingSpot",
        "FishRipple",
        "WaterRipple",
        "FoamRing",
        "WaterRing",
        "FogPlane",
        "MistSheet",
        "SteamSheet",
        "DustMote",
        "Sunbeam",
        "GodRay",
        "Volumetric",
        "VFX_",
        "_VFX",
        "DistantFog",
        "FogMesh",
        "HologramIndicatorBeam",
        "LightBeam",
        "Light_Pillar",
        "UnderOceanPlane",
        "TallPlane",
        "LowAltitudeClouds",
        "LowCloudMist",
        "CloudSheet",
        "CloudCard",
        "CloudMesh"
    ];

    private static bool IsSkippedWorldMaterialPath(string? matPath)
    {
        if (string.IsNullOrEmpty(matPath)) return false;
        return matPath.Contains("DistantFog", StringComparison.OrdinalIgnoreCase)
            || matPath.Contains("Generic_LightBeam", StringComparison.OrdinalIgnoreCase)
            || matPath.Contains("Light_Pillar", StringComparison.OrdinalIgnoreCase)
            || matPath.Contains("UnderOceanPlane", StringComparison.OrdinalIgnoreCase)
            || matPath.Contains("LowCloudMist", StringComparison.OrdinalIgnoreCase)
            || matPath.Contains("CloudSheet", StringComparison.OrdinalIgnoreCase)
            || matPath.Contains("CloudCard", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldSkipWorldMesh(string? actorName, string? meshName)
    {
        if (!string.IsNullOrEmpty(meshName)
            && (meshName.Equals("Cube", StringComparison.OrdinalIgnoreCase) || meshName.EndsWith("/Cube", StringComparison.OrdinalIgnoreCase))
            && !string.IsNullOrEmpty(actorName)
            && actorName.StartsWith("FortStaticMeshActor", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var kw in IgnoredWorldActorKeywords)
        {
            if (!string.IsNullOrEmpty(actorName) && actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meshName) && meshName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly string[] TreeMeshKeywords =
    [
        "Tree", "Pine", "Oak", "Birch", "Palm", "Cherry", "Maple", "Willow", "Spruce", "Cedar", "Bamboo", "Cypress",
        "Alder", "Banyan", "Bush", "Hedge", "Shrub"
    ];

    private static readonly string[] ShadowProxyMeshKeywords =
    [
        "ShadowProxy", "Shadow_Proxy", "ShadowVolume", "ShadowCaster", "ShadowOnly"
    ];

    private static bool IsShadowProxyMeshName(string? actorName, string? meshName)
    {
        foreach (var kw in ShadowProxyMeshKeywords)
        {
            if (!string.IsNullOrEmpty(actorName) && actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meshName) && meshName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly string[] GroundFoliageKeywords =
    [
        "MeshGrass", "Grass", "Weed", "Flower", "Clover", "Fern", "Reed", "Cattail",
        "GroundCover", "MossPatch", "Dandelion", "Wildflower", "GrassBlade", "TallGrass"
    ];

    private static bool IsTreeMesh(string? actorName, string? meshName)
    {
        foreach (var kw in TreeMeshKeywords)
        {
            if (!string.IsNullOrEmpty(actorName) && actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meshName) && meshName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string LastTreeLeafDiag = string.Empty;

    private void DrainPendingViewerVfxEmitters(MeshRenderSystem? meshSystem)
    {
        if (meshSystem is null) return;
        var vfxList = new List<FortnitePorting.Rendering.Renderers.VfxBillboardEmitter>();
        var uniqueSpritePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (FortnitePorting.Exporting.Context.ExportContext.PendingViewerVfxEmitters.TryDequeue(out var rawVfx))
        {
            if (!string.IsNullOrEmpty(rawVfx.SpriteTexturePath))
                uniqueSpritePaths.Add(rawVfx.SpriteTexturePath);
            vfxList.Add(new FortnitePorting.Rendering.Renderers.VfxBillboardEmitter(
                new Vector3(rawVfx.X, rawVfx.Y, rawVfx.Z),
                new Vector3(rawVfx.ColorR, rawVfx.ColorG, rawVfx.ColorB),
                new Vector2(rawVfx.SubUvX, rawVfx.SubUvY),
                rawVfx.SpriteTexturePath,
                rawVfx.Kind,
                rawVfx.BaseScaleMeters,
                rawVfx.SpreadMeters,
                rawVfx.ParticlesPerEmitter,
                rawVfx.IsAdditive,
                rawVfx.EmissiveGain,
                rawVfx.Opacity,
                rawVfx.RateScale,
                rawVfx.StretchAspect));
        }
        if (vfxList.Count > 0)
        {
            meshSystem.VfxBillboards.AddEmitters(vfxList);
            Log.Information("3D Viewer VFX Billboards queued {Count} Niagara emitters ({TexCount} unique sprite textures)", vfxList.Count, uniqueSpritePaths.Count);
            if (uniqueSpritePaths.Count > 0 && _ueParse.Provider is not null)
            {
                var pathsToLoad = uniqueSpritePaths.Where(p => !TextureCache.IsCachedOrPredecoded(p)).ToArray();
                if (pathsToLoad.Length > 0)
                {
                    var prov = _ueParse.Provider;
                    var capturedMs = meshSystem;
                    var capturedCtx = Context;
                    _ = Task.Run(() =>
                    {
                        var decodedAny = 0;
                        foreach (var sp in pathsToLoad)
                        {
                            try
                            {
                                var pkgPath = sp.Contains('.') ? sp[..sp.IndexOf('.')] : sp;
                                var texObj = prov.SafeLoadPackageObject<UTexture2D>(pkgPath)
                                             ?? prov.SafeLoadPackageObject<UTexture2D>(sp);
                                if (texObj is not null)
                                {
                                    TextureCache.Predecode(texObj, maxSizeOverride: 512, waveId: 0);
                                    decodedAny++;
                                }
                            }
                            catch (Exception ex)
                            {
                                Log.Debug("[VFX] Sprite texture predecode skipped for '{Path}': {Msg}", sp, ex.Message);
                            }
                        }
                        if (decodedAny > 0)
                        {
                            Log.Information("[VFX_DIAG] Predecoded {Decoded}/{Total} Niagara sprite textures; refreshing billboard batches", decodedAny, pathsToLoad.Length);
                            DebugSessionLogger.Log("VFX_PREDECODE", $"Predecoded {decodedAny}/{pathsToLoad.Length} Niagara sprite textures");
                            capturedCtx?.EnqueueCommand(() => capturedMs.VfxBillboards.MarkDirty());
                        }
                    });
                }
            }
        }
        var vfxDiagLine = $"Seen={FortnitePorting.Exporting.Context.ExportContext.VfxDiagActorsSeen} Comps={FortnitePorting.Exporting.Context.ExportContext.VfxDiagCompsFound} Assets={FortnitePorting.Exporting.Context.ExportContext.VfxDiagAssetsFound} Metas={FortnitePorting.Exporting.Context.ExportContext.VfxDiagMetasResolved} Enqueued={FortnitePorting.Exporting.Context.ExportContext.VfxDiagEnqueued} QueuedNow={vfxList.Count} UniqueTex={uniqueSpritePaths.Count}";
        Log.Information("[VFX_DIAG] {Line}", vfxDiagLine);
        DebugSessionLogger.Log("VFX_DIAG", vfxDiagLine);

        var decalList = new List<FortnitePorting.Rendering.Renderers.DeferredDecalEntry>();
        while (FortnitePorting.Exporting.Context.ExportContext.PendingViewerDecals.TryDequeue(out var rawDecal))
        {
            var xf = new Transform(new global::CUE4Parse.UE4.Objects.Core.Math.FTransform(rawDecal.Rotation, rawDecal.Location, rawDecal.Scale));
            var halfSizeMetersUe = new Vector3(rawDecal.DecalSizeCm.X, rawDecal.DecalSizeCm.Y, rawDecal.DecalSizeCm.Z) * 0.01f;
            decalList.Add(new FortnitePorting.Rendering.Renderers.DeferredDecalEntry(
                xf, halfSizeMetersUe, rawDecal.MaterialPath, rawDecal.SortOrder, rawDecal.MaterialObject));
        }
        if (decalList.Count > 0)
        {
            meshSystem.Decals.AddDecals(decalList);
            Log.Information("3D Viewer Deferred Decals queued {Count} UDecalComponent projections", decalList.Count);
        }
        var decalDiagLine = $"Seen={FortnitePorting.Exporting.Context.ExportContext.DecalDiagActorsSeen} Comps={FortnitePorting.Exporting.Context.ExportContext.DecalDiagCompsFound} Mats={FortnitePorting.Exporting.Context.ExportContext.DecalDiagMatsResolved} Enqueued={FortnitePorting.Exporting.Context.ExportContext.DecalDiagEnqueued} QueuedNow={decalList.Count}";
        Log.Information("[DECAL_DIAG] {Line}", decalDiagLine);
        DebugSessionLogger.Log("DECAL_DIAG", decalDiagLine);
    }

    private static bool IsGroundFoliageMesh(string? actorName, string? meshName)
    {
        if (IsTreeMesh(actorName, meshName)) return false;
        // Never hide farm crops (e.g. SM_Vega_Grass_ScatterPepper_B/C) under the optional GroundFoliage toggle!
        if ((!string.IsNullOrEmpty(actorName) && (actorName.Contains("ScatterPepper", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("CropRow", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("PepperFarm", StringComparison.OrdinalIgnoreCase)
                || actorName.Contains("PepperPuzzle", StringComparison.OrdinalIgnoreCase)))
            || (!string.IsNullOrEmpty(meshName) && (meshName.Contains("ScatterPepper", StringComparison.OrdinalIgnoreCase)
                || meshName.Contains("CropRow", StringComparison.OrdinalIgnoreCase)
                || meshName.Contains("Wheat_A", StringComparison.OrdinalIgnoreCase))))
            return false;
        foreach (var kw in GroundFoliageKeywords)
        {
            if (!string.IsNullOrEmpty(actorName) && actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meshName) && meshName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void SpawnExportMesh(
        ExportMesh exportMesh,
        Actor parent,
        Dictionary<string, UMaterialInterface>? swapMaterials,
        UAnimationAsset? animation,
        int lodLevel,
        bool skipMaterials,
        bool isWorldScene,
        ref UObject? firstPreviewObject,
        ref UObject? primarySkeletalObject,
        ref int meshCount,
        ref long triangleCount,
        ref float maxExtentX,
        OutfitSpawnContext? outfitCtx = null)
    {
        var meshAssetName = exportMesh.SourceMesh?.Name ?? (string.IsNullOrEmpty(exportMesh.Path) ? null : exportMesh.Path[(exportMesh.Path.LastIndexOf('.') + 1)..]);
        if (isWorldScene && ShouldSkipWorldMesh(exportMesh.Name, meshAssetName))
            return;
        var fTransform = new FTransform(exportMesh.Rotation, exportMesh.Location, exportMesh.Scale);
        var localTransform = new Transform(fTransform);

        var overrideMaterials = skipMaterials ? null : BuildSlotOverrides(exportMesh);
        var overrideMaterialPaths = skipMaterials ? BuildSlotOverridePaths(exportMesh) : null;
        if (isWorldScene && overrideMaterialPaths is not null)
        {
            foreach (var mp in overrideMaterialPaths.Values)
            {
                if (IsSkippedWorldMaterialPath(mp))
                    return;
            }
        }
        var textureData = skipMaterials ? null : BuildTextureData(exportMesh);
        var deferredTextureDataPaths = skipMaterials ? BuildTextureDataPaths(exportMesh) : null;

        // Convert UE5 linear CustomPrimitiveData / Blueprint Color (+ optional Color_2) to sRGB once per actor
        Vector3? customSrgbTint = null;
        var customSnowAmount = 0f;
        if (exportMesh.CustomPrimitiveColor is { } c1)
        {
            var r = c1.R;
            var g = c1.G;
            var b = c1.B;
            customSnowAmount = Math.Clamp(c1.A, 0f, 1f);
            if (exportMesh.CustomPrimitiveColor2 is { } c2)
            {
                r = r * 0.55f + c2.R * 0.45f;
                g = g * 0.55f + c2.G * 0.45f;
                b = b * 0.55f + c2.B * 0.45f;
            }
            customSrgbTint = new Vector3(
                MathF.Pow(Math.Clamp(r, 0.002f, 1.5f), 1f / 2.2f),
                MathF.Pow(Math.Clamp(g, 0.002f, 1.5f), 1f / 2.2f),
                MathF.Pow(Math.Clamp(b, 0.002f, 1.5f), 1f / 2.2f));
        }

        void AttachCustomColorToActor(MeshActor targetActor)
        {
            if (!customSrgbTint.HasValue || targetActor.MeshComponent.Renderer is not FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr)
                return;
            if (smr.HasDeferredMaterials)
            {
                smr.DeferredCustomPrimitiveColor = customSrgbTint.Value;
                smr.DeferredCustomPrimitiveAlpha = customSnowAmount;
                smr.DeferredCustomPrimitiveColorIsInstance = exportMesh.CustomPrimitiveColorIsInstance;
            }
            else if (smr.Materials is { Length: > 0 } mats)
            {
                var updated = new RenderMaterial[mats.Length];
                for (var mi = 0; mi < mats.Length; mi++)
                {
                    var m = mats[mi];
                    updated[mi] = MaterialCache.GetOrCreateWithCustomColor(m.SourceName, m, customSrgbTint.Value, exportMesh.CustomPrimitiveColorIsInstance, customSnowAmount);
                }
                FortnitePorting.Rendering.Renderers.StaticMeshRenderer.PropagateSnowOverrideToFoliageSlots(updated);
                smr.Materials = updated;
            }
        }

        void AttachWorldHlodMeta(MeshComponent targetComp, Vector3 worldPos)
        {
            var isMeshPartitionTerrain = exportMesh.Name.Contains("CompiledSection", StringComparison.OrdinalIgnoreCase)
                                         || exportMesh.Name.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase)
                                         || (!string.IsNullOrEmpty(exportMesh.Path) && exportMesh.Path.Contains("MeshPartition", StringComparison.OrdinalIgnoreCase));
            targetComp.NeverDistanceCull = exportMesh.NeverDistanceCull || isMeshPartitionTerrain;
            targetComp.HasExplicitHlodGrid = exportMesh.HasExplicitHlodGrid;
            targetComp.HlodGridX = exportMesh.HlodGridX;
            targetComp.HlodGridZ = exportMesh.HlodGridZ;
            targetComp.HlodGridSizeMeters = exportMesh.HlodGridSizeMeters;
            targetComp.HlodGridLayer = exportMesh.HlodGridLayer;
            targetComp.IsImpostorOnly = exportMesh.IsImpostorOnlyProxy;
            if (!isWorldScene || isMeshPartitionTerrain)
            {
                targetComp.HlodCellId = -1;
                return;
            }

            var hlodMs = Scene?.ActorManager.GetSystem<MeshRenderSystem>();
            if (hlodMs is null) return;

            var hLvl = exportMesh.IsImpostorOnlyProxy ? (byte)1 : (byte)Math.Clamp(exportMesh.HlodLevel, 0, 2);
            targetComp.HlodLevel = hLvl;
            // EnsureSortedRenderList() calls ResetHlodCells() and rebuilds all cells from final world AABBs;
            // avoid 218K redundant dictionary insertions during streaming.
            targetComp.HlodCellId = -1;
        }

        Actor nodeActor;

        if (!exportMesh.IsEmpty && exportMesh.SourceMesh is ALandscapeProxy landscapeProxy)
        {
            firstPreviewObject ??= landscapeProxy;
            try
            {
                var actor = new MeshActor(landscapeProxy, localTransform, mipLevel: 3)
                {
                    Name = exportMesh.Name
                };
                var size = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                maxExtentX = MathF.Max(maxExtentX, size.X * 0.01f);
                meshCount++;
                triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                nodeActor = actor;
            }
            catch (Exception ex)
            {
                Log.Warning("3D Viewer skipped landscape {Name}: {Message}", landscapeProxy.Name, ex.Message);
                nodeActor = new Actor(exportMesh.Name);
                nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
            }
        }
        else if (!exportMesh.IsEmpty && exportMesh.SourceMesh is global::CUE4Parse.UE4.Assets.Exports.Component.SplineMesh.USplineMeshComponent splineComp)
        {
            var splineGeom = StaticMeshGeometryCache.CreateFromSplineMesh(splineComp);
            if (splineGeom is not null)
            {
                var overridePaths = overrideMaterialPaths ?? BuildSlotOverridePaths(exportMesh);
                var roadHint = (exportMesh.Name ?? string.Empty) + " " + (overridePaths is not null ? string.Join(" ", overridePaths.Values) : string.Empty);
                var isDirtPath = roadHint.Contains("DirtPath", StringComparison.OrdinalIgnoreCase)
                                 || roadHint.Contains("Dirt_Path", StringComparison.OrdinalIgnoreCase)
                                 || roadHint.Contains("TwoLane_Fade", StringComparison.OrdinalIgnoreCase)
                                 || roadHint.Contains("Trail", StringComparison.OrdinalIgnoreCase);
                var isPavedRoad = !isDirtPath && (roadHint.Contains("Vega_Roads", StringComparison.OrdinalIgnoreCase)
                                                  || roadHint.Contains("TwoLane", StringComparison.OrdinalIgnoreCase)
                                                  || roadHint.Contains("Asphalt", StringComparison.OrdinalIgnoreCase)
                                                  || roadHint.Contains("Highway", StringComparison.OrdinalIgnoreCase)
                                                  || roadHint.Contains("Road", StringComparison.OrdinalIgnoreCase));
                // Lift spline roads snugly above terrain (dirt +0.07m, asphalt +0.14m) so convex snow/gravel never pokes through
                // without creating visibly floating rims beside the ground.
                if (isPavedRoad)
                    localTransform.Position.Y += 0.14f;
                else if (isDirtPath)
                    localTransform.Position.Y += 0.07f;

                var actor = new MeshActor(exportMesh.Name, splineGeom, localTransform, overridePaths, deferredTextureDataPaths ?? BuildTextureDataPaths(exportMesh));
                AttachCustomColorToActor(actor);
                actor.MeshComponent.NeverDistanceCull = exportMesh.NeverDistanceCull;
                var size = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                maxExtentX = MathF.Max(maxExtentX, size.X * 0.01f);
                meshCount++;
                triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                nodeActor = actor;
            }
            else
            {
                nodeActor = new Actor(exportMesh.Name);
                nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
            }
        }
        else if (!exportMesh.IsEmpty && exportMesh.SourceMesh is null && skipMaterials && !string.IsNullOrEmpty(exportMesh.Path)
                 && StaticMeshGeometryCache.TryGet(exportMesh.Path, (exportMesh.HlodLevel > 0 && !exportMesh.IsImpostorOnlyProxy) ? 0 : (isWorldScene && lodLevel >= 2 && (exportMesh.IsImpostorOnlyProxy || IsTreeMesh(exportMesh.Name, meshAssetName)) ? 1 : lodLevel), out var cachedGeom)
                 && cachedGeom is not null)
        {
            if (exportMesh.IsImpostorOnlyProxy && cachedGeom.ImpostorLodGeometry is null)
            {
                exportMesh.SourceMesh = null;
                exportMesh.Materials.Clear();
                exportMesh.OverrideMaterials.Clear();
                exportMesh.TextureData.Clear();
                exportMesh.Instances.Clear();
                return;
            }
            var isGroundFoliage = isWorldScene && IsGroundFoliageMesh(exportMesh.Name, meshAssetName);
            var isShadowProxy = IsShadowProxyMeshName(exportMesh.Name, meshAssetName);

            if (exportMesh.Instances.Count > 0)
            {
                nodeActor = new Actor(exportMesh.Name);
                nodeActor.Components.Add(new SpatialComponent("InstancedRoot", localTransform));
                foreach (var inst in exportMesh.Instances)
                {
                    try
                    {
                        var instTransform = new Transform(new FTransform(inst.Rotation, inst.Location, inst.Scale));
                        var instActor = new MeshActor(exportMesh.Name, cachedGeom, instTransform, overrideMaterialPaths, deferredTextureDataPaths);
                        AttachCustomColorToActor(instActor);
                        instActor.MeshComponent.Renderer.IsGroundFoliage = isGroundFoliage;
                        instActor.MeshComponent.Renderer.IsShadowProxyMesh = isShadowProxy;
                        AttachWorldHlodMeta(instActor.MeshComponent, localTransform.Position + instTransform.Position);
                        nodeActor.Children.Add(instActor);
                        meshCount++;
                        triangleCount += instActor.MeshComponent.Renderer.IndexCount / 3;
                    }
                    catch { }
                }
            }
            else
            {
                var actor = new MeshActor(exportMesh.Name, cachedGeom, localTransform, overrideMaterialPaths, deferredTextureDataPaths);
                AttachCustomColorToActor(actor);
                actor.MeshComponent.Renderer.IsGroundFoliage = isGroundFoliage;
                actor.MeshComponent.Renderer.IsShadowProxyMesh = isShadowProxy;
                AttachWorldHlodMeta(actor.MeshComponent, localTransform.Position);
                var size = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                maxExtentX = MathF.Max(maxExtentX, size.X * 0.01f);
                meshCount++;
                triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                nodeActor = actor;
            }
        }
        else if (!exportMesh.IsEmpty && exportMesh.SourceMesh is UStaticMesh staticMesh)
        {
            firstPreviewObject ??= staticMesh;
            // Use LOD 0 for HLOD proxies (already simplified!) and LOD 1 for trees / ImpostorOnly proxies
            var effectiveLod = (exportMesh.HlodLevel > 0 && !exportMesh.IsImpostorOnlyProxy)
                ? 0
                : (isWorldScene && lodLevel >= 2 && (exportMesh.IsImpostorOnlyProxy || IsTreeMesh(exportMesh.Name, staticMesh.Name)) ? 1 : lodLevel);
            if (exportMesh.IsImpostorOnlyProxy)
            {
                var impCheck = StaticMeshGeometryCache.GetOrCreate(staticMesh, effectiveLod);
                if (impCheck.ImpostorLodGeometry is null)
                {
                    exportMesh.SourceMesh = null;
                    exportMesh.Materials.Clear();
                    exportMesh.OverrideMaterials.Clear();
                    exportMesh.TextureData.Clear();
                    exportMesh.Instances.Clear();
                    return;
                }
            }
            var isGroundFoliage = isWorldScene && IsGroundFoliageMesh(exportMesh.Name, staticMesh.Name);
            var isShadowProxy = IsShadowProxyMeshName(exportMesh.Name, staticMesh.Name);

            if (exportMesh.Instances.Count > 0)
            {
                nodeActor = new Actor(exportMesh.Name);
                nodeActor.Components.Add(new SpatialComponent("InstancedRoot", localTransform));
                foreach (var inst in exportMesh.Instances)
                {
                    try
                    {
                        var instTransform = new Transform(new FTransform(inst.Rotation, inst.Location, inst.Scale));
                        var instActor = new MeshActor(staticMesh, instTransform, textureData, overrideMaterials, swapMaterials, effectiveLod, skipMaterials, overrideMaterialPaths, deferredTextureDataPaths)
                        {
                            Name = exportMesh.Name
                        };
                        AttachCustomColorToActor(instActor);
                        instActor.MeshComponent.Renderer.IsGroundFoliage = isGroundFoliage;
                        instActor.MeshComponent.Renderer.IsShadowProxyMesh = isShadowProxy;
                        AttachWorldHlodMeta(instActor.MeshComponent, localTransform.Position + instTransform.Position);
                        nodeActor.Children.Add(instActor);
                        meshCount++;
                        triangleCount += instActor.MeshComponent.Renderer.IndexCount / 3;
                    }
                    catch (Exception ex)
                    {
                        Log.Warning("3D Viewer skipped static mesh instance {Name}: {Message}", staticMesh.Name, ex.Message);
                    }
                }
            }
            else
            {
                try
                {
                    var actor = new MeshActor(staticMesh, localTransform, textureData, overrideMaterials, swapMaterials, effectiveLod, skipMaterials, overrideMaterialPaths, deferredTextureDataPaths)
                    {
                        Name = exportMesh.Name
                    };
                    AttachCustomColorToActor(actor);
                    actor.MeshComponent.Renderer.IsGroundFoliage = isGroundFoliage;
                    actor.MeshComponent.Renderer.IsShadowProxyMesh = isShadowProxy;
                    AttachWorldHlodMeta(actor.MeshComponent, localTransform.Position);
                    var size = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                    maxExtentX = MathF.Max(maxExtentX, size.X * 0.01f);
                    meshCount++;
                    triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                    nodeActor = actor;
                }
                catch (Exception ex)
                {
                    Log.Warning("3D Viewer skipped static mesh {Name}: {Message}", staticMesh.Name, ex.Message);
                    nodeActor = new Actor(exportMesh.Name);
                    nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
                }
            }
        }
        else if (!exportMesh.IsEmpty && exportMesh.SourceMesh is USkeletalMesh skeletalMesh)
        {
            firstPreviewObject ??= skeletalMesh;
            primarySkeletalObject ??= skeletalMesh;
            try
            {
                Dictionary<string, float>? partMorphs = null;
                if (outfitCtx is not null)
                {
                    if (outfitCtx.OverrideMorphs.Count > 0)
                        partMorphs = new Dictionary<string, float>(outfitCtx.OverrideMorphs, StringComparer.OrdinalIgnoreCase);
                    if (exportMesh is ExportPart { Meta: ExportHeadMeta headMeta }
                        && outfitCtx.ActiveHatType is { } hatType
                        && headMeta.MorphNames.TryGetValue(hatType, out var hatMorphName)
                        && !string.IsNullOrWhiteSpace(hatMorphName))
                    {
                        partMorphs ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                        partMorphs[hatMorphName] = 1.0f;
                    }
                }

                var actor = new MeshActor(skeletalMesh, localTransform, null, overrideMaterials, swapMaterials, partMorphs)
                {
                    Name = exportMesh.Name
                };
                if (actor.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent initSkComp)
                {
                    // Wire UPoseAsset facial evaluator for heads/faces (using in-memory UPoseAsset from ExportPoseAssetMeta or 3L fallback)
                    UPoseAsset? headPoseAsset = (exportMesh is ExportPart { Meta: ExportPoseAssetMeta poseMeta })
                        ? poseMeta.SourcePoseAsset
                        : null;
                    if (headPoseAsset is null
                        && initSkComp.Renderer.Pose.HasBone("FACIAL_C_FacialRoot")
                        && UEParse.Provider is { } prov
                        && prov.TryLoadPackageObject(
                            "/BRCosmetics/Characters/Player/Male/Medium/Heads/M_MED_Jonesy3L_Head/Meshes/3L/3L_lod2_Facial_Poses_PoseAsset",
                            out UPoseAsset loaded3LPose))
                    {
                        headPoseAsset = loaded3LPose;
                    }
                    if (headPoseAsset is null && UEParse.Provider is { } siblingProv)
                    {
                        // Universal sibling *_PoseAsset lookup across GameFeature plugins (CosmeticCompanions, BRCosmetics, etc.):
                        // exportMesh.Path may be a UE mount path (/CosmeticCompanions/...) while Files.Keys use full VFS paths
                        // (FortniteGame/Plugins/GameFeatures/CosmeticCompanions/Content/...), so match on normalized folder suffix!
                        var meshPath = exportMesh.Path.Replace('\\', '/');
                        var slashIdx = meshPath.LastIndexOf('/');
                        if (slashIdx > 0)
                        {
                            var headDir = meshPath[..(slashIdx + 1)];
                            var relSegs = headDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
                            var tailMatch = relSegs.Length >= 2
                                ? $"/{relSegs[^2]}/{relSegs[^1]}/"
                                : $"/{relSegs[^1]}/";
                            var siblingKey = siblingProv.Files.Keys.FirstOrDefault(k =>
                                (k.StartsWith(headDir, StringComparison.OrdinalIgnoreCase)
                                 || k.Contains(tailMatch, StringComparison.OrdinalIgnoreCase))
                                && k.EndsWith("_PoseAsset.uasset", StringComparison.OrdinalIgnoreCase));
                            if (siblingKey is not null)
                                siblingProv.TryLoadPackageObject(siblingKey[..^7], out headPoseAsset);
                        }
                        if (headPoseAsset is null && initSkComp.Renderer.Pose.HasBone("faceAttach"))
                        {
                            siblingProv.TryLoadPackageObject(
                                "FortniteGame/Content/Characters/Player/Common/Fortnite_Base_Head/Fortnite_Base_Head_FacialPose_Export_PoseAsset",
                                out headPoseAsset);
                        }
                    }
                    if (headPoseAsset is not null)
                    {
                        var (l23, t2l) = GetFacialCurveMappings();
                        initSkComp.Renderer.Pose.FacialEvaluator = FacialPoseEvaluator.TryCreate(
                            headPoseAsset,
                            initSkComp.Renderer.Pose.BoneNameToIndex,
                            l23,
                            t2l);
                        if (initSkComp.Renderer.Pose.FacialEvaluator is { } createdFe)
                        {
                            var isCompHead = exportMesh.Path.Contains("CosmeticCompanions", StringComparison.OrdinalIgnoreCase)
                                             || headPoseAsset.Name.Contains("Quadruped", StringComparison.OrdinalIgnoreCase);
                            createdFe.EnableDefaultIdleSmile = !isCompHead;
                        }
                    }
                }
                if (outfitCtx is not null && actor.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent skComp)
                {
                    var smr = skComp.Renderer;
                    outfitCtx.MorphsApplied += smr.MorphTargetsApplied;
                    if (outfitCtx.ParamOverrides.Count > 0 || outfitCtx.HeadSkinColor.HasValue)
                    {
                        for (var mi = 0; mi < smr.Materials.Length; mi++)
                        {
                            smr.Materials[mi] = MaterialCache.GetOrCreateWithParameterOverrides(
                                smr.Materials[mi],
                                outfitCtx.ParamOverrides,
                                outfitCtx.HeadSkinColor);
                        }
                    }

                    if (exportMesh is ExportPart { Type: EFortCustomPartType.Head } && outfitCtx.PrimaryHeadActor is null)
                        outfitCtx.PrimaryHeadActor = actor;
                    if (smr.HasCoreBodySkeleton && (outfitCtx.PrimaryBodyActor is null || exportMesh is ExportPart { Type: EFortCustomPartType.Body }))
                    {
                        outfitCtx.PrimaryBodyActor = actor;
                        if (skeletalMesh.Sockets is { Length: > 0 } sockets)
                        {
                            foreach (var sockIdx in sockets)
                            {
                                if (sockIdx?.TryLoad<USkeletalMeshSocket>(out var sock) == true && sock is not null)
                                {
                                    var sName = sock.SocketName.Text;
                                    var bName = sock.BoneName.Text;
                                    if (!string.IsNullOrWhiteSpace(sName) && !string.IsNullOrWhiteSpace(bName))
                                    {
                                        var relTf = new FTransform(
                                            sock.RelativeRotation.Quaternion(),
                                            sock.RelativeLocation,
                                            sock.RelativeScale);
                                        outfitCtx.BodySockets[sName] = (bName, relTf);
                                    }
                                }
                            }
                        }
                    }
                    else if (!smr.HasCoreBodySkeleton
                             && exportMesh is ExportPart { Meta: ExportAttachMeta { AttachToSocket: true, Socket: { Length: > 0 } attachSock } attachMeta })
                    {
                        outfitCtx.PendingAttachments.Add((actor, attachSock, attachMeta));
                    }
                }

                var size = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                maxExtentX = MathF.Max(maxExtentX, size.X * 0.01f);
                meshCount++;
                triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                _skeletalActors.Add(actor);
                var isExplicitBody = exportMesh is ExportPart { Type: EFortCustomPartType.Body };
                if (isExplicitBody)
                {
                    // Always prefer the real Body mesh (which owns attach_backpack/attach_cape/Backpack_BR/cape/foot_l/foot_r)
                    // over Head/Hair/FaceAcc parts that appear earlier in BaseCharacterParts!
                    _primarySkeletalActor = actor;
                    primarySkeletalObject = skeletalMesh;
                }
                else
                {
                    _primarySkeletalActor ??= actor;
                }
                nodeActor = actor;

                if (animation is not null)
                {
                    try
                    {
                        actor.Play(animation);
                    }
                    catch (Exception animEx)
                    {
                        FortnitePorting.Rendering.Renderers.SkeletalMeshRenderer.LastAnimPlayError = $"{skeletalMesh.Name}: {animEx.GetType().Name}: {animEx.Message}";
                        Log.Warning("3D Viewer could not apply animation to {Name}: {Message}", skeletalMesh.Name, animEx.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("3D Viewer skipped skeletal mesh {Name}: {Message}", skeletalMesh.Name, ex.Message);
                nodeActor = new Actor(exportMesh.Name);
                nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
            }
        }
        else if (!exportMesh.IsEmpty && exportMesh.SourceMesh is UObject waterBodyObj
                 && (waterBodyObj.ExportType.Contains("WaterBody", StringComparison.OrdinalIgnoreCase)
                     || waterBodyObj.ExportType.Contains("Waterbody", StringComparison.OrdinalIgnoreCase)
                     || waterBodyObj.ExportType.Contains("SwimmingPool", StringComparison.OrdinalIgnoreCase)))
        {
            nodeActor = new Actor(exportMesh.Name);
            if (!waterBodyObj.ExportType.Contains("Ocean", StringComparison.OrdinalIgnoreCase)
                && _streamedWaterBodyNames.Add(waterBodyObj.Name)
                && FortnitePorting.Rendering.Renderers.WaterRenderer.TryCreateFromWaterBodyActor(waterBodyObj) is { } wbComp)
            {
                wbComp.Transform = localTransform;
                nodeActor.Components.Add(wbComp);
            }
            else
            {
                nodeActor.Components.Add(new SpatialComponent(exportMesh.Name, localTransform));
            }
        }
        else
        {
            nodeActor = new Actor(exportMesh.Name);
            nodeActor.Components.Add(new SpatialComponent("Empty", localTransform));
        }

        parent.Children.Add(nodeActor);

        exportMesh.SourceMesh = null;
        exportMesh.Materials.Clear();
        exportMesh.OverrideMaterials.Clear();
        exportMesh.TextureData.Clear();
        exportMesh.Instances.Clear();

        foreach (var child in exportMesh.Children)
        {
            SpawnExportMesh(
                child,
                nodeActor,
                swapMaterials,
                animation,
                lodLevel,
                skipMaterials,
                isWorldScene,
                ref firstPreviewObject,
                ref primarySkeletalObject,
                ref meshCount,
                ref triangleCount,
                ref maxExtentX,
                outfitCtx);
        }
        exportMesh.Children.Clear();
    }

    private static Dictionary<int, string>? BuildSlotOverridePaths(ExportMesh exportMesh)
    {
        if (exportMesh.OverrideMaterials.Count == 0 && exportMesh.Materials.Count == 0)
            return null;

        Dictionary<int, string>? dict = null;
        foreach (var mat in exportMesh.Materials)
        {
            if (string.IsNullOrWhiteSpace(mat.Path)) continue;
            dict ??= new Dictionary<int, string>();
            dict[mat.Slot] = mat.Path;
        }
        foreach (var mat in exportMesh.OverrideMaterials)
        {
            if (string.IsNullOrWhiteSpace(mat.Path)) continue;
            dict ??= new Dictionary<int, string>();
            dict[mat.Slot] = mat.Path;
        }
        return dict;
    }

    private static Dictionary<int, UMaterialInterface>? BuildSlotOverrides(ExportMesh exportMesh)
    {
        if (exportMesh.OverrideMaterials.Count == 0 && exportMesh.Materials.Count == 0)
            return null;

        Dictionary<int, UMaterialInterface>? dict = null;

        foreach (var mat in exportMesh.Materials)
        {
            if (mat.SourceMaterial is null) continue;
            dict ??= new Dictionary<int, UMaterialInterface>();
            dict[mat.Slot] = mat.SourceMaterial;
        }

        foreach (var mat in exportMesh.OverrideMaterials)
        {
            if (mat.SourceMaterial is null) continue;
            dict ??= new Dictionary<int, UMaterialInterface>();
            dict[mat.Slot] = mat.SourceMaterial;
        }

        return dict;
    }

    private static List<(string Path, int Index)>? BuildTextureDataPaths(ExportMesh exportMesh)
    {
        if (exportMesh.TextureData.Count == 0)
            return null;

        List<(string Path, int Index)>? list = null;
        foreach (var td in exportMesh.TextureData)
        {
            if (string.IsNullOrWhiteSpace(td.Path)) continue;
            list ??= new List<(string Path, int Index)>(exportMesh.TextureData.Count);
            list.Add((td.Path, td.Index));
        }

        return list;
    }

    private static List<KeyValuePair<UBuildingTextureData, int>>? BuildTextureData(ExportMesh exportMesh)
    {
        if (exportMesh.TextureData.Count == 0)
            return null;

        var list = new List<KeyValuePair<UBuildingTextureData, int>>();
        foreach (var td in exportMesh.TextureData)
        {
            if (td.SourceTextureData is not null)
                list.Add(new KeyValuePair<UBuildingTextureData, int>(td.SourceTextureData, td.Index));
        }

        return list.Count > 0 ? list : null;
    }

    private static void DestroyActorTree(Actor actor)
    {
        foreach (var child in actor.Children)
            DestroyActorTree(child);

        foreach (var component in actor.Components)
        {
            if (component is MeshComponent meshComponent)
                meshComponent.Renderer.Destroy();
        }
    }

    private static string FormatStats(int meshes, long triangles)
    {
        var triStr = triangles switch
        {
            >= 1_000_000 => $"{triangles / 1_000_000.0:0.0}M tris",
            >= 1_000 => $"{triangles / 1_000.0:0.0}K tris",
            _ => $"{triangles} tris"
        };
        return $"{meshes} {(meshes == 1 ? "mesh" : "meshes")} • {triStr}";
    }

}
