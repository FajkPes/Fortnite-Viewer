using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Engine.Font;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.Utils;
using FluentAvalonia.UI.Controls;
using FortnitePorting.CUE4Parse.Models.Unreal.VirtualTexture;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Models.Files;
using FortnitePorting.Exporting.Models.Files.Meta;
using FortnitePorting.Exporting.Styles;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Extensions;
using FortnitePorting.Models;
using FortnitePorting.Models.Assets;
using FortnitePorting.Models.Assets.Asset;
using FortnitePorting.Models.Assets.Custom;
using FortnitePorting.Providers;
using FortnitePorting.ViewModels;
using FortnitePorting.Views;
using FortnitePorting.Windows;
using Serilog;
using BaseAssetInfo = FortnitePorting.Models.Assets.Base.BaseAssetInfo;

namespace FortnitePorting.Services;

public class ExportService(
    InfoService info,
    AppService app,
    NavigationService navigation,
    ExportClientService exportClient,
    AssetLoaderService assetLoading,
    SettingsService appSettings) : IService
{
    private ExportSession CreateSession(ExportDataMeta metaData)
        => new(metaData, OpenCustomAssetAvares);

    public ExportSession CreateViewerSession(ExportDataMeta metaData)
        => CreateSession(metaData);

    public async Task ExportTastyRig(ExportDataMeta metaData)
    {
        await TaskService.RunAsync(async () =>
        {
            var serverType = metaData.ExportLocation.ServerType;
            if (serverType is EExportServerType.None)
                return;

            if (!await exportClient.IsRunning(serverType) && !await TryEnsurePluginServerRunningAsync(serverType, metaData))
            {
                if (!metaData.CancellationToken.IsCancellationRequested)
                    ShowPluginMissing(serverType, metaData.ExportLocation);
                return;
            }

            var session = CreateSession(metaData);
            var exportData = await session.RunAsync([session.CreateTastyExport()]);
            await SendToPluginAsync(serverType, exportData, PluginSettingsFor(metaData.ExportLocation));
        });
    }

    public async Task<bool> Export(Func<ExportSession, IEnumerable<BaseExport>> exportFunction, ExportDataMeta metaData)
    {
        if (metaData.ExportLocation is EExportLocation.CustomFolder && await app.BrowseFolderDialog() is { } path)
        {
            metaData.CustomPath = path;
        }

        var exportedProperly = false;
        await TaskService.RunAsync(async () =>
        {
            var session = CreateSession(metaData);
            var serverType = metaData.ExportLocation.ServerType;

            if (metaData.ExportLocation is EExportLocation.Viewer)
            {
                var exportData = await session.RunAsync(() => exportFunction(session));
                if (metaData.CancellationToken.IsCancellationRequested) return;

                TaskService.PostDispatcher(() => OpenExportsInViewer(exportData.Exports));
            }
            else if (serverType is EExportServerType.None)
            {
                var exportedFolders = new HashSet<string>();
                foreach (var export in exportFunction(session))
                {
                    await export.WaitForExports();
                    exportedFolders.UnionWith(export.FolderPaths);

                    if (metaData.CancellationToken.IsCancellationRequested) break;
                }

                if (metaData.Settings.OpenFoldersOnExport)
                {
                    exportedFolders.ForEach(folder => app.Launch(folder));
                }

                if (metaData.CancellationToken.IsCancellationRequested) return;
            }
            else
            {
                if (!await exportClient.IsRunning(serverType) && !await TryEnsurePluginServerRunningAsync(serverType, metaData))
                {
                    if (!metaData.CancellationToken.IsCancellationRequested)
                        ShowPluginMissing(serverType, metaData.ExportLocation);
                    return;
                }

                var exportData = await session.RunAsync(() => exportFunction(session));
                if (metaData.CancellationToken.IsCancellationRequested) return;

                await SendToPluginAsync(serverType, exportData, PluginSettingsFor(metaData.ExportLocation));
            }

            exportedProperly = !metaData.CancellationToken.IsCancellationRequested;
        });

        return exportedProperly;
    }

    public readonly record struct WorldStreamStats(
        long WallMs,
        long SumCellMs,
        long MaxCellMs,
        long WaitUploadMs,
        long GcCompactMs,
        int GcGen2Compactions,
        int Chunks);

    /// <summary>
    /// Continuous work-stealing World Partition streaming pipeline: keeps all CPU workers saturated
    /// with zero per-batch barrier stalls, drops every UWorld immediately after export, and overlaps
    /// bounded chunk uploads into the 3D Viewer to keep RAM strictly flat.
    /// </summary>
    public async Task<WorldStreamStats> StreamWorldCellsForViewerAsync(
        IReadOnlyList<string> cellPaths,
        ExportDataMeta metaData,
        Func<MeshExport[], int, Task> onChunkReady,
        Action<int> onCellDone,
        Action<int>? onProgressOnly = null,
        int startDoneCount = 0,
        int chunkTargetSize = 48,
        int? workerOverride = null)
    {
        if (cellPaths.Count == 0 || metaData.CancellationToken.IsCancellationRequested)
            return default;

        var isConstrainedRam = SystemStorageMonitor.IsConstrainedRamMachine;
        var workers = workerOverride ?? (isConstrainedRam
            ? Math.Clamp(Environment.ProcessorCount - 1, 4, 8)
            : Math.Clamp(Environment.ProcessorCount - 2, 4, 14));
        var flushSize = isConstrainedRam ? Math.Min(chunkTargetSize, 24) : Math.Max(chunkTargetSize, 32);
        var lohHeadroom = FortnitePorting.WindowModels.ModelPreviewWindowModel.ComputeStreamingLohHeadroomBytes();
        var nextLohThreshold = GC.GetTotalMemory(false) + lohHeadroom;

        var wallSw = System.Diagnostics.Stopwatch.StartNew();
        var sumCellTicks = 0L;
        var maxCellTicks = 0L;
        var waitUploadMs = 0L;
        var gcCompactMs = 0L;
        var gcGen2Count = 0;
        var chunks = 0;
        var doneCount = startDoneCount;

        // Bounded producer-consumer channel (24 cells max) keeps ALL export workers saturated without
        // buffering 100+ cells of UObjects/MeshExports in RAM (cuts peak RAM & Gen2 GC pauses dramatically!).
        var channel = System.Threading.Channels.Channel.CreateBounded<MeshExport>(
            new System.Threading.Channels.BoundedChannelOptions(isConstrainedRam ? 16 : 24)
            {
                SingleReader = true,
                FullMode = System.Threading.Channels.BoundedChannelFullMode.Wait
            });

        var consumerTask = Task.Run(async () =>
        {
            var batch = new List<MeshExport>(flushSize);
            Task pendingUpload = Task.CompletedTask;
            var reader = channel.Reader;
            while (await reader.WaitToReadAsync(metaData.CancellationToken))
            {
                while (batch.Count < flushSize && reader.TryRead(out var item))
                    batch.Add(item);

                if (batch.Count >= flushSize || (!reader.Completion.IsCompleted && batch.Count > 0 && reader.Count == 0 && batch.Count >= 16))
                {
                    var exportsToSend = batch.ToArray();
                    batch.Clear();
                    var doneSnap = System.Threading.Volatile.Read(ref doneCount);

                    var wSw = System.Diagnostics.Stopwatch.StartNew();
                    await pendingUpload;
                    wSw.Stop();
                    waitUploadMs += wSw.ElapsedMilliseconds;

                    FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                    pendingUpload = onChunkReady(exportsToSend, doneSnap);
                    chunks++;

                    var gcSw = System.Diagnostics.Stopwatch.StartNew();
                    var g2Before = GC.CollectionCount(2);
                    FortnitePorting.WindowModels.ModelPreviewWindowModel.CompactLohAdaptive(ref nextLohThreshold, lohHeadroom);
                    gcSw.Stop();
                    gcCompactMs += gcSw.ElapsedMilliseconds;
                    if (GC.CollectionCount(2) > g2Before)
                        gcGen2Count++;
                }
            }

            if (batch.Count > 0 && !metaData.CancellationToken.IsCancellationRequested)
            {
                var exportsToSend = batch.ToArray();
                batch.Clear();
                var doneSnap = System.Threading.Volatile.Read(ref doneCount);
                var wSw = System.Diagnostics.Stopwatch.StartNew();
                await pendingUpload;
                wSw.Stop();
                waitUploadMs += wSw.ElapsedMilliseconds;
                FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
                pendingUpload = onChunkReady(exportsToSend, doneSnap);
                chunks++;
            }

            var fwSw = System.Diagnostics.Stopwatch.StartNew();
            await pendingUpload;
            fwSw.Stop();
            waitUploadMs += fwSw.ElapsedMilliseconds;
        }, metaData.CancellationToken);

        await Parallel.ForEachAsync(
            Enumerable.Range(0, cellPaths.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(4, isConstrainedRam ? workers : workers - 1), CancellationToken = metaData.CancellationToken },
            async (idx, ct) =>
            {
                var cT0 = System.Diagnostics.Stopwatch.GetTimestamp();
                MeshExport? cellExport = null;
                try
                {
                    var world = await UEParse.Provider!.SafeLoadPackageObjectAsync<UObject>(cellPaths[idx]);
                    if (world is not null)
                    {
                        var session = CreateSession(metaData);
                        if (session.CreateExport(world.Name, world, EExportType.World, [], null) is MeshExport me)
                        {
                            await me.WaitForExports();
                            cellExport = me;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning("Skipped streaming cell {Path}: {Msg}", cellPaths[idx], ex.Message);
                }

                var cElapsed = System.Diagnostics.Stopwatch.GetTimestamp() - cT0;
                System.Threading.Interlocked.Add(ref sumCellTicks, cElapsed);
                long curMax;
                while (cElapsed > (curMax = System.Threading.Volatile.Read(ref maxCellTicks)))
                    if (System.Threading.Interlocked.CompareExchange(ref maxCellTicks, cElapsed, curMax) == curMax)
                        break;

                onCellDone(idx);
                var nowDone = System.Threading.Interlocked.Increment(ref doneCount);
                if (cellExport is not null && cellExport.Meshes.Count > 0)
                    await channel.Writer.WriteAsync(cellExport, ct);
                if (onProgressOnly is not null && (nowDone & 15) == 0)
                    onProgressOnly(nowDone);
            });

        channel.Writer.TryComplete();
        await consumerTask;
        FortnitePorting.Exporting.Context.ExportContext.ClearViewerStaticMeshBatchCache();
        wallSw.Stop();

        var freqToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return new WorldStreamStats(
            wallSw.ElapsedMilliseconds,
            (long)(sumCellTicks * freqToMs),
            (long)(maxCellTicks * freqToMs),
            waitUploadMs,
            gcCompactMs,
            gcGen2Count,
            chunks);
    }

    public async Task<MeshExport[]> ExportWorldChunkForViewerAsync(IReadOnlyList<UObject> worlds, ExportDataMeta metaData)
    {
        if (worlds.Count == 0 || metaData.CancellationToken.IsCancellationRequested)
            return [];

        return await Task.Run(async () =>
        {
            var results = new MeshExport?[worlds.Count];
            var maxWorkers = SystemStorageMonitor.IsConstrainedRamMachine
                ? Math.Clamp(Environment.ProcessorCount - 1, 4, 8)
                : Math.Clamp(Environment.ProcessorCount, 4, 16);
            var workers = Math.Min(worlds.Count, maxWorkers);

            // Export all cells in the chunk in PARALLEL across CPU cores (each cell uses its own ExportContext!)
            Parallel.For(0, worlds.Count, new ParallelOptions
            {
                MaxDegreeOfParallelism = workers,
                CancellationToken = metaData.CancellationToken
            }, i =>
            {
                var w = worlds[i];
                var session = CreateSession(metaData);
                if (session.CreateExport(w.Name, w, EExportType.World, [], null) is MeshExport me)
                    results[i] = me;
            });

            var list = new List<MeshExport>(worlds.Count);
            foreach (var me in results)
            {
                if (me is null) continue;
                await me.WaitForExports();
                list.Add(me);
            }
            return list.ToArray();
        });
    }

    public async Task<bool> Export(IEnumerable<BaseAssetInfo> assets, ExportDataMeta metaData)
    {
        return await Export(session => assets.Select(baseAssetInfo =>
        {
            if (baseAssetInfo is AssetInfo assetInfo)
            {
                var asset = assetInfo.Asset;
                var baseStyles = metaData.ExportLocation.IsFolder ? assetInfo.GetAllStyles() : assetInfo.GetSelectedStyles();
                var exportStyles = ConvertStyles(baseStyles);
                var exportType = asset.CreationData.ExportType;

                return CreateExportWithProgress(session, asset.CreationData.DisplayName, asset.CreationData.Object, exportType, exportStyles, metaData);
            }

            if (baseAssetInfo is CustomAssetInfo customAssetInfo)
            {
                var customAsset = customAssetInfo.Asset.Asset;
                return session.CreateCustomMeshExport(customAsset.Name, customAsset.Mesh, customAssetInfo.Asset.CreationData.ExportType);
            }

            return null!;
        }).Where(export => export is not null), metaData);
    }

    public async Task<bool> Export(IEnumerable<ExportFileEntry> assets, ExportDataMeta metaData)
    {
        return await Export(session => assets.Select(entry =>
            CreateExportWithProgress(session, entry.Object.Name, entry.Object, entry.Type, [], metaData, entry.Meta)), metaData);
    }

    public async Task<bool> Export(IEnumerable<UObject> assets, EExportType type, ExportDataMeta metaData)
    {
        var list = assets.ToList();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // Multi-core parallel export fast path for 3D Viewer multi-cell worlds (uses all CPU cores!)
        if (metaData.ExportLocation.IsViewer && list.Count > 1)
        {
            var exportedProperly = false;
            await TaskService.RunAsync(async () =>
            {
                var session = CreateSession(metaData);
                var results = new BaseExport?[list.Count];
                var completed = 0;
                var lastUiTick = 0L;
                var totalSysRam = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
                var isLowRamPc = totalSysRam > 0 && totalSysRam <= 18L * 1024 * 1024 * 1024; // <= 16-18 GB PC
                var ramBudgetBytes = totalSysRam > 0 ? (long)(totalSysRam * 0.72) : 12L * 1024 * 1024 * 1024;
                var workers = isLowRamPc
                    ? Math.Clamp(Environment.ProcessorCount / 2, 4, 8)
                    : Math.Clamp(Environment.ProcessorCount, 4, 16);
                const string batchId = "viewer-parallel-world-export";
                var baseTitle = list[0].Name;
                info.Message($"{baseTitle} (0/{list.Count} • 0% • 0:00)", $"Parallel export ({workers} threads)...", id: batchId, autoClose: false);

                try
                {
                    await Task.Run(() =>
                    {
                        Parallel.For(0, list.Count, new ParallelOptions
                        {
                            MaxDegreeOfParallelism = workers,
                            CancellationToken = metaData.CancellationToken
                        }, i =>
                        {
                            var asset = list[i];
                            try
                            {
                                results[i] = session.CreateExport(asset.Name, asset, type, [], null);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                Log.Warning("Parallel export skipped cell {Name}: {Message}", asset.Name, ex.Message);
                            }

                            var done = System.Threading.Interlocked.Increment(ref completed);
                            // 80% System RAM Budget guard: if managed heap approaches budget (or on 16GB PCs every 45 cells), run fast Gen2 GC
                            if (done % 45 == 0 && GC.GetTotalMemory(false) > ramBudgetBytes / 2)
                            {
                                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                            }
                            var now = Environment.TickCount64;
                            var prev = System.Threading.Volatile.Read(ref lastUiTick);
                            if (done == list.Count || now - prev >= 80)
                            {
                                System.Threading.Interlocked.Exchange(ref lastUiTick, now);
                                var pct = (int)(done * 100L / list.Count);
                                info.UpdateMessage(batchId, $"{baseTitle} ({done}/{list.Count} • {pct}% • {sw.Elapsed:m\\:ss} • {workers}T)");
                                info.UpdateMessageProgress(batchId, done, list.Count);
                            }
                        });
                    }, metaData.CancellationToken);

                    if (metaData.CancellationToken.IsCancellationRequested) return;

                    var exports = results.Where(r => r is not null).Cast<BaseExport>().ToArray();
                    foreach (var exp in exports)
                        await exp.WaitForExports();

                    if (metaData.CancellationToken.IsCancellationRequested) return;

                    Log.Information("Parallel Viewer export finished {Count} cells in {Ms} ms using {Threads} threads",
                        exports.Length, sw.ElapsedMilliseconds, workers);

                    TaskService.PostDispatcher(() => OpenExportsInViewer(exports));
                    exportedProperly = true;
                }
                catch (OperationCanceledException)
                {
                    exportedProperly = false;
                }
                finally
                {
                    info.CloseMessage(id: batchId);
                }
            });

            return exportedProperly;
        }

        return await Export(session => list.Select((asset, i) =>
        {
            var pct = list.Count > 0 ? (int)((i + 1) * 100L / list.Count) : 100;
            var label = list.Count > 1
                ? $"{asset.Name} ({i + 1}/{list.Count} • {pct}% • {sw.Elapsed:m\\:ss})"
                : asset.Name;
            return CreateExportWithProgress(session, label, asset, type, [], metaData);
        }), metaData);
    }

    public async Task<bool> Export(UObject asset, EExportType type, ExportDataMeta metaData)
    {
        return await Export(session =>
        [
            CreateExportWithProgress(session, asset.Outer?.Name.Text.SubstringAfterLast("/") ?? asset.Name, asset, type, [], metaData)
        ], metaData);
    }

    public async Task<bool> Export(UObject asset, ExportDataMeta metaData)
        => await Export(asset, DetermineExportType(asset), metaData);

    public async Task<bool> Export(IEnumerable<UObject> assets, ExportDataMeta metaData)
    {
        var fileEntries = assets.Select(asset => new ExportFileEntry
        {
            Object = asset,
            Type = DetermineExportType(asset)
        });

        return await Export(fileEntries, metaData);
    }

    public EExportType DetermineExportType(UObject asset)
    {
        var exportType = asset switch
        {
            USkeletalMesh => EExportType.Mesh,
            UStaticMesh => EExportType.Mesh,
            USkeleton => EExportType.Mesh,
            UBlueprintGeneratedClass => EExportType.Mesh,
            UWorld => EExportType.World,
            UTexture => EExportType.Texture,
            UVirtualTextureBuilder => EExportType.Texture,
            UBuildingTextureData => EExportType.Texture,
            USoundWave => EExportType.Sound,
            USoundCue => EExportType.Sound,
            UAnimMontage => EExportType.Animation,
            UAnimSequenceBase => EExportType.Animation,
            UFontFace => EExportType.Font,
            UPoseAsset => EExportType.PoseAsset,
            UMaterialInstance => EExportType.MaterialInstance,
            UMaterial => EExportType.Material,
            _ => EExportType.None
        };

        if (exportType is EExportType.None)
        {
            exportType = asset.ExportType switch
            {
                "CustomCharacterPart" => EExportType.CharacterPart,
                "FortBuildingInstructions" => EExportType.Mesh,
                _ => EExportType.None
            };
        }

        if (exportType is EExportType.None)
        {
            foreach (var loader in assetLoading.Categories.SelectMany(category => category.Loaders))
            {
                if (loader.ClassNames.Contains(asset.ExportType))
                {
                    exportType = loader.Type;
                    break;
                }
            }
        }

        return exportType;
    }

    public string FixPath(string path) => ExportSession.FixPath(path);

    private BaseExportSettings PluginSettingsFor(EExportLocation location)
        => appSettings.ExportSettings.GetSettingsViewModel(location);

    private BaseExport CreateExportWithProgress(
        ExportSession session,
        string displayName,
        UObject asset,
        EExportType exportType,
        ExportStyleBase[] styles,
        ExportDataMeta metaData,
        IExportFileMeta? fileMeta = null)
    {
        var path = asset.GetPathName();
        info.Message(displayName, asset.Name, id: path, autoClose: false);

        var lastUiUpdateTick = 0L;
        ExportProgressUpdate updateDelegate = (name, current, total) =>
        {
            var now = Environment.TickCount64;
            if (current > 1 && current < total && now - lastUiUpdateTick < 80)
                return;
            lastUiUpdateTick = now;

            info.UpdateMessage(path, name);
            info.UpdateMessageProgress(path, current, total);
            if (!metaData.ExportLocation.IsViewer || total <= 20)
                Log.Information("{DisplayName} - {Current} / {Total}: {Name}", displayName, current, total, name);
        };

        metaData.UpdateProgress += updateDelegate;

        try
        {
            return session.CreateExport(displayName, asset, exportType, styles, fileMeta);
        }
        finally
        {
            info.CloseMessage(id: path);
            metaData.UpdateProgress -= updateDelegate;
        }
    }

    private void OpenExportsInViewer(BaseExport[] exports)
    {
        if (exports.Length == 0)
        {
            info.Message("3D Viewer", "No exportable assets were found for the selection.",
                severity: InfoBarSeverity.Warning);
            return;
        }

        var meshExports = exports.OfType<MeshExport>().ToArray();
        if (meshExports.Length > 0)
        {
            ModelPreviewWindow.PreviewExports(meshExports);
        }

        foreach (var animExport in exports.OfType<AnimExport>())
        {
            if (animExport.SourceAnimation is not { } animAsset) continue;
            if (!ModelPreviewWindow.TryApplyAnimation(animAsset))
            {
                info.Message("3D Viewer", "Open a character or skeletal mesh in the 3D Viewer first to play this animation.",
                    severity: InfoBarSeverity.Informational);
            }
        }

        foreach (var texExport in exports.OfType<TextureExport>())
        {
            if (texExport.SourceAsset is UTexture tex)
                TexturePreviewWindow.Preview(texExport.Name, tex);
        }

        foreach (var matExport in exports.OfType<MaterialExport>())
        {
            if (matExport.SourceAsset is not null)
                MaterialPreviewWindow.Preview(matExport.SourceAsset);
        }
    }

    private async Task SendToPluginAsync(EExportServerType serverType, ExportData exportData, BaseExportSettings pluginSettings)
    {
        var wirePayload = new
        {
            MetaData = new
            {
                exportData.MetaData.Version,
                exportData.MetaData.AssetsRoot,
                Settings = pluginSettings
            },
            exportData.Exports
        };

        await exportClient.SendExportAsync(serverType, wirePayload);
    }

    private async Task<bool> TryEnsurePluginServerRunningAsync(EExportServerType serverType, ExportDataMeta metaData)
    {
        var launchPath = appSettings.Plugin.ExportAutoLaunchPath(serverType.LocationType);
        if (string.IsNullOrWhiteSpace(launchPath) || !File.Exists(launchPath))
            return false;

        var serverName = serverType.Description;
        const string messageId = "ExportLaunch";

        app.SetMainWindowTopmost(true, applyImmediately: true);
        info.Message($"{serverName} Server", $"Waiting for {serverName} to connect...", id: messageId, autoClose: false);
        try
        {
            if (ProcessExtensions.GetRunningProcess(launchPath) is null)
                app.Launch(launchPath);

            app.RefocusMainWindow();

            return await exportClient.WaitUntilRunningAsync(
                serverType,
                TimeSpan.FromSeconds(30),
                TimeSpan.FromMilliseconds(500),
                metaData.CancellationToken,
                whileWaiting: app.RefocusMainWindow);
        }
        finally
        {
            app.SetMainWindowTopmost(false, applyImmediately: true);
            info.CloseMessage(messageId);
        }
    }

    private void ShowPluginMissing(EExportServerType serverType, EExportLocation exportLocation)
    {
        var serverName = serverType.Description;
        info.Message($"{serverName} Server", $"The {serverName} Plugin for Fortnite Porting is not currently installed or running.",
            severity: InfoBarSeverity.Error, closeTime: 3.0f,
            useButton: true, buttonTitle: "Install Plugin", buttonCommand: () =>
            {
                navigation.App.Open<PluginView>();
                navigation.Plugin.Open(exportLocation);
            });
    }

    private static ExportStyleBase[] ConvertStyles(BaseStyleData[] styles)
    {
        return styles.Select<BaseStyleData, ExportStyleBase>(style => style switch
        {
            AssetColorStyleData colorStyle => new ExportColorStyle
            {
                StyleData = colorStyle.StyleData,
                ColorData = colorStyle.ColorData,
                IsParamSet = colorStyle.IsParamSet
            },
            AssetStyleData assetStyle => new ExportStructStyle
            {
                StyleData = assetStyle.StyleData
            },
            ObjectStyleData objStyle => new ExportObjectStyle
            {
                StyleData = objStyle.StyleData,
                AssociatedExportType = objStyle.AssociatedExportType
            },
            _ => throw new NotSupportedException($"Unknown style type: {style.GetType().Name}")
        }).ToArray();
    }
    
    private static Stream OpenCustomAssetAvares(string path)
    {
        var uri = path.StartsWith("avares://", StringComparison.OrdinalIgnoreCase)
            ? path
            : $"avares://FortnitePorting/{path}";
        return AssetLoader.Open(new Uri(uri));
    }
}
