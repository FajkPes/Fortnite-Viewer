using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.UE4.Assets.Exports.Animation;
using FortnitePorting.CUE4Parse.Models.Fortnite.Enums;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Animation.Pose;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.MapSnapshot;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Services;
using FortnitePorting.Windows;
using OpenTK.Mathematics;
using Serilog;

namespace FortnitePorting.WindowModels;

public partial class ModelPreviewWindowModel
{
    private FdatReader? _activeFdatReader;
    private readonly FdatLoadedSession _fdatSession = new();
    private readonly object _fdatLock = new();
    private BakedAnimClip? _activeFdatOutfitIdleClip;
    private BakedAnimClip? _activeFdatSidekickIdleClip;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFdat))]
    private string? _activeFdatPath;

    [ObservableProperty] private string? _gameSessionFdatPath;

    public bool HasActiveFdat => !string.IsNullOrWhiteSpace(ActiveFdatPath) && File.Exists(ActiveFdatPath);
    public bool CanSaveFdatSnapshot => (IsLobbySceneActive || _primarySkeletalActor is not null || _companionSkeletalActors.Count > 0) && !_isWorldSceneActive;

    private FdatManifest? ActiveFdatManifest
    {
        get
        {
            lock (_fdatLock)
                return _activeFdatReader?.Manifest;
        }
    }

    public void SetActiveFdat(string? fdatPath)
    {
        lock (_fdatLock)
        {
            _activeFdatReader?.Dispose();
            _activeFdatReader = null;
            _fdatSession.Clear();

            if (!string.IsNullOrWhiteSpace(fdatPath) && File.Exists(fdatPath))
            {
                try
                {
                    _activeFdatReader = new FdatReader(fdatPath);
                    ActiveFdatPath = Path.GetFullPath(fdatPath);
                    Log.Information("[FDAT] Active locker pack: {Path} (O={O}, BB={BB}, P={P}, K={K}, S={S}, E={E})",
                        ActiveFdatPath,
                        _activeFdatReader.Manifest.CountByCategory("outfit"),
                        _activeFdatReader.Manifest.CountByCategory("backbling"),
                        _activeFdatReader.Manifest.CountByCategory("pickaxe"),
                        _activeFdatReader.Manifest.CountByCategory("kicks"),
                        _activeFdatReader.Manifest.CountByCategory("sidekick"),
                        _activeFdatReader.Manifest.CountByCategory("emote"));
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[FDAT] Failed opening locker pack '{Path}'", fdatPath);
                    ActiveFdatPath = null;
                }
            }
            else
            {
                ActiveFdatPath = null;
            }
        }
        TaskService.PostDispatcher(() =>
        {
            OnPropertyChanged(nameof(HasActiveFdat));
            if (IsLobbySceneActive)
                RefreshEmoteWheel();
        });
    }

    private void ClearActiveFdatSessionCaches()
    {
        lock (_fdatLock)
            _fdatSession.Clear();
        _activeFdatOutfitIdleClip = null;
        _activeFdatSidekickIdleClip = null;
        _activeLobbyIdleMontage = null;
        _characterSignatureMontage = null;
    }

    [RelayCommand]
    public async Task ChooseFdatFolderAsync()
    {
        try
        {
            var current = !string.IsNullOrWhiteSpace(AppSettings.Application.FdatDefaultFolder)
                ? AppSettings.Application.FdatDefaultFolder
                : AppSettings.Application.MapSnapshotDefaultFolder;
            var picked = await App.BrowseFolderDialog(Directory.Exists(current) ? current : string.Empty);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                AppSettings.Application.FdatDefaultFolder = picked;
                AppSettings.Save();
                Info.Message("Locker Snapshot Folder", $"Default .fdat folder set to:\n{picked}");
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FDAT] Failed to choose default .fdat folder");
            Info.Message("Locker Snapshot Folder", $"Could not select folder: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task UpdateCurrentFdatAsync()
    {
        if (!HasActiveFdat || string.IsNullOrWhiteSpace(ActiveFdatPath))
        {
            await SaveOrUpdateFdatDialogAsync();
            return;
        }
        try
        {
            var stats = await SaveOrUpdateFdatToPathAsync(ActiveFdatPath, ActiveFdatPath);
            ShowToast($"Updated .fdat ({stats.FinalFileBytes / (1024.0 * 1024.0):0.0} MB • {stats.OutfitCount}O/{stats.EmoteCount}E)");
            Info.Message("Locker Snapshot Updated", stats.FormatSummary());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FDAT] Failed updating active .fdat");
            Info.Message("Update .fdat Failed", $"Failed to update .fdat:\n{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveOrUpdateFdatDialogAsync()
    {
        if (!CanSaveFdatSnapshot || PreviewRoot is null || Context is null)
        {
            Info.Message("Save Locker Snapshot", "Open a 3D Lobby or Character first before saving a .fdat locker pack.");
            return;
        }
        try
        {
            var win = WindowManager.FindOpen<ModelPreviewWindow>();
            if (win?.StorageProvider is null) return;

            var startFolder = !string.IsNullOrWhiteSpace(AppSettings.Application.FdatDefaultFolder)
                ? AppSettings.Application.FdatDefaultFolder
                : (!string.IsNullOrWhiteSpace(AppSettings.Application.LobbySnapshotDefaultFolder)
                    ? AppSettings.Application.LobbySnapshotDefaultFolder
                    : AppSettings.Application.MapSnapshotDefaultFolder);
            IStorageFolder? suggestedFolder = null;
            if (!string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder))
                suggestedFolder = await win.StorageProvider.TryGetFolderFromPathAsync(startFolder);

            var suggestedName = HasActiveFdat ? Path.GetFileName(ActiveFdatPath!) : "MyLocker.fdat";
            var file = await win.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save or Update Locker Snapshot (.fdat)",
                SuggestedFileName = suggestedName,
                SuggestedStartLocation = suggestedFolder,
                DefaultExtension = "fdat",
                FileTypeChoices =
                [
                    new FilePickerFileType("FortnitePorting Locker Snapshot") { Patterns = ["*.fdat"] }
                ]
            });

            var targetPath = file?.TryGetLocalPath() ?? file?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(targetPath)) return;

            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                AppSettings.Application.FdatDefaultFolder = dir;
                AppSettings.Save();
            }

            var existingMerge = File.Exists(targetPath) ? targetPath : null;
            var stats = await SaveOrUpdateFdatToPathAsync(targetPath, existingMerge);
            if (!AppSettings.Application.ImportedFdatSnapshots.Contains(stats.OutputPath, StringComparer.OrdinalIgnoreCase))
                AppSettings.Application.ImportedFdatSnapshots.Add(stats.OutputPath);
            if (AppSettings.Application.AutoLoadSnapshots)
                AppSettings.Application.GameSelectedFdatPath = stats.OutputPath;
            AppSettings.Save();

            ShowToast($"Saved {Path.GetFileName(stats.OutputPath)} ({stats.FinalFileBytes / (1024.0 * 1024.0):0.0} MB)");
            Info.Message(existingMerge is not null ? "Locker Snapshot Updated" : "Locker Snapshot Saved", stats.FormatSummary());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FDAT] Failed saving .fdat");
            Info.Message("Save .fdat Error", $"Failed to save .fdat:\n{ex.Message}");
        }
    }

    private static byte[]? EncodeBitmapToPngBytes(Bitmap? bmp)
    {
        if (bmp is null) return null;
        try
        {
            using var ms = new MemoryStream();
            bmp.Save(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private string GetStyleKeyForItem(string itemId, string fallback = "Default")
    {
        if (string.IsNullOrWhiteSpace(itemId)) return fallback;
        if (_selectedStylesByItem.TryGetValue(itemId, out var map) && map.Count > 0)
        {
            var joined = string.Join("+", map.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).Select(k => $"{k.Key}:{k.Value.Name}"));
            return string.IsNullOrWhiteSpace(joined) ? fallback : joined;
        }
        return fallback;
    }

    public async Task<FdatWriteStats> SaveOrUpdateFdatToPathAsync(
        string outputPath,
        string? existingPathToMerge = null,
        CancellationToken ct = default)
    {
        if (Context is null || PreviewRoot is null)
            throw new InvalidOperationException("No active 3D Viewer scene to capture.");

        var fullOut = Path.GetFullPath(outputPath);

        // Snapshot current UI state safely on dispatcher before entering GL thread
        var snapOutfitId = ActiveOutfitId;
        var snapOutfitName = ActiveOutfitName;
        var snapOutfitStyle = GetStyleKeyForItem(ActiveOutfitId, "Default");
        var snapOutfitIcon = EncodeBitmapToPngBytes(OutfitIconBitmap);

        var snapBackId = ActiveBackBlingId;
        var snapBackName = ActiveBackBlingLabel;
        var snapBackStyle = GetStyleKeyForItem(ActiveBackBlingId, "Default");
        var snapBackIcon = EncodeBitmapToPngBytes(BackBlingIconBitmap);

        var snapPickId = ActivePickaxeId;
        var snapPickName = ActivePickaxeLabel;
        var snapPickStyle = GetStyleKeyForItem(ActivePickaxeId, "Default");
        var snapPickIcon = EncodeBitmapToPngBytes(PickaxeIconBitmap);

        var snapKicksId = ActiveKicksId;
        var snapKicksName = ActiveKicksLabel;
        var snapKicksIcon = EncodeBitmapToPngBytes(KicksIconBitmap);

        var snapSideId = ActiveSidekickId;
        var snapSideName = ActiveSidekickName;
        var snapSideStyle = string.IsNullOrWhiteSpace(ActiveSidekickStyle) ? "Default" : ActiveSidekickStyle;
        var snapSideIcon = EncodeBitmapToPngBytes(SidekickIconBitmap);

        var snapGender = (int)_activeOutfitGender;
        var snapBodyType = (int)_activeOutfitBodyType;
        var gameVer = _ueParse.Provider?.Versions.Game.ToString() ?? "Unknown";

        var wheelCopy = new List<(int Index, string? EmoteId, string? Label, string? IconPath, byte[]? IconBytes)>();
        for (var i = 0; i < 8; i++)
        {
            var s = _persistedWheelSlots[i];
            if (s is null) continue;
            var slotBmp = LobbyEmoteSlots.FirstOrDefault(x => x.Index == i)?.Icon;
            wheelCopy.Add((i, s.EmoteId, s.Label, s.IconPath, EncodeBitmapToPngBytes(slotBmp)));
        }

        await TaskService.RunDispatcherAsync(() =>
        {
            IsLoading = true;
            IsLoadingWorld = true;
            LoadCount = 0;
            TotalCount = 100;
            LoadName = existingPathToMerge is not null ? "Updating Locker Pack (.fdat)..." : "Saving Locker Pack (.fdat)...";
            LoadProgressDetail = "Preparing character, sidekick & emotes...";
        });

        // Pre-bake emote wheel montages + TRUE default Lobby idles for outfit & sidekick on scratch CPU SkeletonSnapshots!
        // Never touches the visible pose and never accidentally saves an active emote as the outfit's default idle clip.
        var prebakedWheelClips = new Dictionary<int, BakedAnimClip>();
        BakedAnimClip? prebakedOutfitIdle = null;
        BakedAnimClip? prebakedSidekickIdle = null;
        var isFemaleOutfit = !snapOutfitId.Contains("_M_", StringComparison.OrdinalIgnoreCase);

        if (_ueParse.Provider is not null && _primarySkeletalActor?.MeshComponent is SkeletalMeshComponent primarySkForBake)
        {
            var bodySkelSnapForBake = primarySkForBake.Renderer.Pose.ExportSkeletonSnapshot();
            var trueIdleAnim = _activeLobbyIdleMontage
                               ?? _characterSignatureMontage
                               ?? (isFemaleOutfit
                                   ? _ueParse.FemaleLobbyMontages.FirstOrDefault()
                                   : _ueParse.MaleLobbyMontages.FirstOrDefault())
                               ?? _ueParse.FemaleLobbyMontages.FirstOrDefault()
                               ?? _ueParse.MaleLobbyMontages.FirstOrDefault();
            if (trueIdleAnim is not null)
            {
                try
                {
                    var idleSkel = trueIdleAnim.Skeleton?.Load<USkeleton>();
                    if (idleSkel is not null)
                    {
                        var scratchIdle = new SkeletalPoseEvaluator(bodySkelSnapForBake);
                        scratchIdle.Play(trueIdleAnim, idleSkel, loop: true);
                        prebakedOutfitIdle = scratchIdle.BakeCurrentAnimation($"{snapOutfitName}_Idle", fps: 24f, maxFrames: 300, forceLoop: true);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[FDAT] Could not bake default outfit idle '{Anim}'", trueIdleAnim.Name);
                }
            }

            foreach (var ws in wheelCopy)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(ws.EmoteId)) continue;
                try
                {
                    var montage = await LobbyCosmeticHelper.LoadEmoteMontageAsync(_ueParse.Provider, ws.EmoteId, isFemaleOutfit);
                    var skel = montage?.Skeleton?.Load<USkeleton>();
                    if (montage is not null && skel is not null)
                    {
                        var scratchPose = new SkeletalPoseEvaluator(bodySkelSnapForBake);
                        scratchPose.Play(montage, skel, loop: true);
                        var baked = scratchPose.BakeCurrentAnimation(ws.Label ?? ws.EmoteId, fps: 30f, maxFrames: 450, forceLoop: true);
                        if (baked is not null)
                            prebakedWheelClips[ws.Index] = baked;
                    }
                    if (ws.IconBytes is null && !string.IsNullOrWhiteSpace(ws.IconPath))
                    {
                        var bmp = await LobbyCosmeticHelper.LoadIconByPathAsync(_ueParse.Provider, ws.IconPath, ws.EmoteId, 96);
                        if (bmp is not null)
                        {
                            var idx = wheelCopy.FindIndex(x => x.Index == ws.Index);
                            if (idx >= 0)
                                wheelCopy[idx] = (ws.Index, ws.EmoteId, ws.Label, ws.IconPath, EncodeBitmapToPngBytes(bmp));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[FDAT] Skipped emote bake for wheel slot {Idx} ({Id})", ws.Index, ws.EmoteId);
                }
            }
        }

        if (_ueParse.Provider is not null && !string.IsNullOrWhiteSpace(snapSideId))
        {
            var compActorForBake = _companionSkeletalActors.FirstOrDefault(a => a.MeshComponent is SkeletalMeshComponent);
            if (compActorForBake?.MeshComponent is SkeletalMeshComponent compSkForBake)
            {
                try
                {
                    var compIdleAnim = await LobbyCosmeticHelper.LoadCompanionPoseAsync(_ueParse.Provider, snapSideId);
                    var compSkel = compIdleAnim?.Skeleton?.Load<USkeleton>();
                    if (compIdleAnim is not null && compSkel is not null)
                    {
                        var compSnap = compSkForBake.Renderer.Pose.ExportSkeletonSnapshot();
                        var scratchComp = new SkeletalPoseEvaluator(compSnap);
                        scratchComp.Play(compIdleAnim, compSkel, loop: true);
                        prebakedSidekickIdle = scratchComp.BakeCurrentAnimation($"{snapSideName}_Idle", fps: 24f, maxFrames: 300, forceLoop: true);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[FDAT] Could not bake default sidekick idle for '{Id}'", snapSideId);
                }
            }
        }

        // Release active reader handle if updating the same file we currently hold open!
        var reopenAfter = false;
        lock (_fdatLock)
        {
            if (_activeFdatReader is not null && string.Equals(_activeFdatReader.FilePath, fullOut, StringComparison.OrdinalIgnoreCase))
            {
                _activeFdatReader.Dispose();
                _activeFdatReader = null;
                reopenAfter = true;
            }
        }

        Context.Pause();
        var tcs = new TaskCompletionSource<FdatWriteStats>(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                var items = new List<FdatCaptureItem>();

                void CollectPartsFromActor(Actor root, HashSet<string> skipChildNames, List<FdatCapturePart> outParts, bool forceKicks = false, bool forceAttachTag = false, string defaultTag = "")
                {
                    void Walk(Actor node, bool insideExportRoot)
                    {
                        if (skipChildNames.Contains(node.Name ?? string.Empty)) return;
                        if (node is MeshActor ma && (ma.MeshComponent is SkeletalMeshComponent || ma.MeshComponent is StaticMeshComponent))
                        {
                            var tf = ma.MeshComponent.Transform;
                            SocketAttachInfo? sockInfo = ma.SnapshotAttachInfo;
                            if (sockInfo is null && forceAttachTag)
                            {
                                var isBp = defaultTag.Contains("Backpack", StringComparison.OrdinalIgnoreCase);
                                sockInfo = new SocketAttachInfo(isBp ? "Backpack_BR" : "weapon_r", isBp ? "backpack" : "weapon_r", true, isBp, false);
                            }
                            outParts.Add(new FdatCapturePart
                            {
                                Name = ma.Name,
                                Actor = ma,
                                LocalPosition = tf.Position,
                                LocalRotation = tf.Rotation,
                                LocalScale = tf.Scale,
                                IsPrimaryBody = ma.IsSnapshotPrimaryBody || ReferenceEquals(ma, _primarySkeletalActor),
                                IsPrimaryHead = ma.IsSnapshotPrimaryHead,
                                IsKicks = forceKicks || ma.IsSnapshotKicks,
                                SocketAttach = sockInfo
                            });
                        }
                        foreach (var ch in node.Children)
                            Walk(ch, true);
                    }
                    Walk(root, false);
                }

                // 1. Outfit (exclude attached BackBling/Pickaxe/Kicks sub-trees — saved separately!)
                var outfitRoot = PreviewRoot.Children.FirstOrDefault(c => c.Components.Any(x => x.Name == "LobbyCharacterRoot"));
                if (outfitRoot is null && _primarySkeletalActor is not null)
                    outfitRoot = _primarySkeletalActor;
                BakedAnimClip? outfitIdleClip = prebakedOutfitIdle;
                BakedAnimClip? liveEmoteClip = null;
                if (outfitRoot is not null && !string.IsNullOrWhiteSpace(snapOutfitId))
                {
                    var oParts = new List<FdatCapturePart>();
                    CollectPartsFromActor(outfitRoot, ["LobbyBackpackAttach", "LobbyPickaxeAttach", "LobbyKicksAttach"], oParts);
                    if (_primarySkeletalActor?.MeshComponent is SkeletalMeshComponent bodySk)
                    {
                        if (IsEmotePlaying)
                            liveEmoteClip = bodySk.Renderer.Pose.BakeCurrentAnimation($"{snapOutfitName}_Emote", fps: 24f, maxFrames: 300, forceLoop: true);
                        outfitIdleClip ??= !IsEmotePlaying
                            ? bodySk.Renderer.Pose.BakeCurrentAnimation($"{snapOutfitName}_Idle", fps: 24f, maxFrames: 300, forceLoop: true)
                            : _activeFdatOutfitIdleClip;
                    }
                    if (oParts.Count > 0)
                    {
                        items.Add(new FdatCaptureItem
                        {
                            Category = "outfit",
                            Id = snapOutfitId,
                            Name = snapOutfitName,
                            StyleKey = snapOutfitStyle,
                            IconBytes = snapOutfitIcon,
                            Clip = outfitIdleClip,
                            IdleClip = outfitIdleClip,
                            Gender = snapGender,
                            BodyType = snapBodyType,
                            Parts = oParts
                        });
                    }
                }

                // 2. Back Bling
                Actor? FindTaggedActor(string tag)
                {
                    var a = PreviewRoot.Children.FirstOrDefault(c => c.Name == tag);
                    if (a is not null) return a;
                    return _primarySkeletalActor?.Children.FirstOrDefault(c => c.Name == tag);
                }
                if (!string.IsNullOrWhiteSpace(snapBackId) && FindTaggedActor("LobbyBackpackAttach") is { } bbRoot)
                {
                    var bbParts = new List<FdatCapturePart>();
                    CollectPartsFromActor(bbRoot, [], bbParts, forceAttachTag: true, defaultTag: "LobbyBackpackAttach");
                    if (bbParts.Count > 0)
                        items.Add(new FdatCaptureItem { Category = "backbling", Id = snapBackId, Name = snapBackName, StyleKey = snapBackStyle, IconBytes = snapBackIcon, Parts = bbParts });
                }

                // 3. Pickaxe
                if (!string.IsNullOrWhiteSpace(snapPickId) && FindTaggedActor("LobbyPickaxeAttach") is { } pkRoot)
                {
                    var pkParts = new List<FdatCapturePart>();
                    CollectPartsFromActor(pkRoot, [], pkParts, forceAttachTag: true, defaultTag: "LobbyPickaxeAttach");
                    if (pkParts.Count > 0)
                        items.Add(new FdatCaptureItem { Category = "pickaxe", Id = snapPickId, Name = snapPickName, StyleKey = snapPickStyle, IconBytes = snapPickIcon, Parts = pkParts });
                }

                // 4. Kicks
                if (!string.IsNullOrWhiteSpace(snapKicksId) && FindTaggedActor("LobbyKicksAttach") is { } kkRoot)
                {
                    var kkParts = new List<FdatCapturePart>();
                    CollectPartsFromActor(kkRoot, [], kkParts, forceKicks: true);
                    if (kkParts.Count > 0)
                        items.Add(new FdatCaptureItem { Category = "kicks", Id = snapKicksId, Name = snapKicksName, StyleKey = "Default", IconBytes = snapKicksIcon, Parts = kkParts });
                }

                // 5. Sidekick
                var sideRoot = PreviewRoot.Children.FirstOrDefault(c => c.Components.Any(x => x.Name == "LobbyCompanionRoot"));
                if (sideRoot is not null && !string.IsNullOrWhiteSpace(snapSideId))
                {
                    var sParts = new List<FdatCapturePart>();
                    CollectPartsFromActor(sideRoot, [], sParts);
                    BakedAnimClip? sClip = prebakedSidekickIdle;
                    var compSk = sParts.Select(p => p.Actor.MeshComponent as SkeletalMeshComponent).FirstOrDefault(c => c is not null);
                    if (sClip is null && compSk is not null)
                        sClip = compSk.Renderer.Pose.BakeCurrentAnimation($"{snapSideName}_Idle", fps: 24f, maxFrames: 300, forceLoop: true)
                                ?? _activeFdatSidekickIdleClip;
                    if (sParts.Count > 0)
                        items.Add(new FdatCaptureItem { Category = "sidekick", Id = snapSideId, Name = snapSideName, StyleKey = snapSideStyle, IconBytes = snapSideIcon, Clip = sClip, IdleClip = sClip, Parts = sParts });
                }

                // 6. Emote wheel slots
                var wheelDtos = new List<FdatCaptureWheelSlot>();
                foreach (var ws in wheelCopy)
                {
                    prebakedWheelClips.TryGetValue(ws.Index, out var clip);
                    if (clip is null && !string.IsNullOrWhiteSpace(ws.EmoteId) && IsEmotePlaying && liveEmoteClip is not null)
                    {
                        var activeWheelSlot = LobbyEmoteSlots.FirstOrDefault(x => x.Index == ws.Index);
                        if (activeWheelSlot is not null && string.Equals(activeWheelSlot.EmoteId, ws.EmoteId, StringComparison.OrdinalIgnoreCase))
                            clip = liveEmoteClip;
                    }
                    wheelDtos.Add(new FdatCaptureWheelSlot
                    {
                        Index = ws.Index,
                        EmoteId = ws.EmoteId,
                        Label = ws.Label,
                        IconBytes = ws.IconBytes,
                        Clip = clip
                    });
                }

                var req = new FdatCaptureRequest
                {
                    GameVersion = gameVer,
                    Items = items,
                    EmoteWheelSlots = wheelDtos.Count > 0 ? wheelDtos : null,
                    LastLoadout = new FdatLoadoutDto
                    {
                        OutfitId = snapOutfitId,
                        OutfitName = snapOutfitName,
                        OutfitStyle = snapOutfitStyle,
                        BackBlingId = snapBackId,
                        BackBlingName = snapBackName,
                        BackBlingStyle = snapBackStyle,
                        PickaxeId = snapPickId,
                        PickaxeName = snapPickName,
                        PickaxeStyle = snapPickStyle,
                        KicksId = snapKicksId,
                        KicksName = snapKicksName,
                        SidekickId = snapSideId,
                        SidekickName = snapSideName,
                        SidekickStyle = snapSideStyle
                    }
                };

                var stats = FdatSerializer.SaveOrUpdate(
                    fullOut,
                    existingPathToMerge,
                    req,
                    (msg, cur, tot) => TaskService.PostDispatcher(() =>
                    {
                        LoadName = msg;
                        LoadCount = cur;
                        TotalCount = tot;
                        LoadProgressDetail = $"{cur}%";
                    }),
                    ct);
                tcs.TrySetResult(stats);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        try
        {
            var stats = await tcs.Task;
            // Only reopen if this .fdat was ALREADY active before updating — never hijack live Fortnite Locker into .fdat mode!
            if (reopenAfter)
                SetActiveFdat(stats.OutputPath);
            return stats;
        }
        finally
        {
            Context.Resume();
            await TaskService.RunDispatcherAsync(() =>
            {
                IsLoadingWorld = false;
                IsLoading = false;
            });
        }
    }

    private Bitmap? TryLoadFdatIconBitmap(int iconId)
    {
        if (iconId < 0) return null;
        byte[]? bytes;
        lock (_fdatLock)
        {
            bytes = _activeFdatReader is not null ? FdatSerializer.LoadIconBytes(_activeFdatReader, iconId) : null;
        }
        if (bytes is not { Length: > 0 }) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }

    private FdatCosmeticItem? FindFdatItem(string category, string? id, string? styleKey = null)
    {
        var manifest = ActiveFdatManifest;
        if (manifest is null) return null;
        var matches = manifest.Items.Where(i => i.Category.Equals(category, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(id))
            matches = matches.Where(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(styleKey))
        {
            var exact = matches.FirstOrDefault(i => i.StyleKey.Equals(styleKey, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }
        return matches[^1];
    }

    public async Task<bool> TrySpawnCosmeticFromFdatAsync(string category, string? id, string? styleKey = null)
    {
        var item = FindFdatItem(category, id, styleKey);
        if (item is null || Context is null || PreviewRoot is null) return false;

        var cat = category.ToLowerInvariant();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Context.EnqueueCommand(() =>
        {
            try
            {
                FdatLoadedCosmetic? loaded;
                lock (_fdatLock)
                {
                    if (_activeFdatReader is null)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }
                    loaded = FdatSerializer.LoadCosmeticItem(_activeFdatReader, item, _fdatSession);
                }
                if (loaded is null || loaded.Actors.Count == 0)
                {
                    tcs.TrySetResult(false);
                    return;
                }

                if (cat == "outfit")
                {
                    if (_attachedSocketHandlers.Count > 0)
                    {
                        foreach (var entry in _attachedSocketHandlers.Values)
                            entry.Renderer.AfterAnimationUpdate -= entry.Handler;
                        _attachedSocketHandlers.Clear();
                    }
                    foreach (var old in PreviewRoot.Children.Where(c => c.Components.Any(x => x.Name == "LobbyCharacterRoot")).ToArray())
                    {
                        RemoveDescendantSkeletalRefs(old);
                        PreviewRoot.Children.Remove(old);
                        DestroyActorTree(old);
                    }

                    var stagePos = BlueprintActor.GetLobbyCharacterStageOffset(_activeLobbySceneName);
                    var exportRoot = new Actor(item.Name);
                    exportRoot.Components.Add(new SpatialComponent("LobbyCharacterRoot", new Transform { Position = stagePos }));

                    MeshActor? bodyActor = null;
                    MeshActor? headActor = null;
                    var startIdx = _skeletalActors.Count;
                    foreach (var a in loaded.Actors)
                    {
                        exportRoot.Children.Add(a);
                        if (a.MeshComponent is SkeletalMeshComponent)
                        {
                            _skeletalActors.Add(a);
                            if (a.IsSnapshotPrimaryBody) bodyActor = a;
                            if (a.IsSnapshotPrimaryHead) headActor = a;
                        }
                    }
                    bodyActor ??= loaded.Actors.FirstOrDefault(a => a.MeshComponent is SkeletalMeshComponent sc && sc.Renderer.HasCoreBodySkeleton)
                                  ?? loaded.Actors.FirstOrDefault(a => a.MeshComponent is SkeletalMeshComponent);
                    _primarySkeletalActor = bodyActor;
                    _activeOutfitGender = (EFortCustomGender)item.Gender;
                    _activeOutfitBodyType = (EFortCustomBodyType)item.BodyType;

                    if (bodyActor?.MeshComponent is SkeletalMeshComponent bodyComp)
                    {
                        Func<IReadOnlyList<(Vector3 Center, float Radius)>> colliderProvider = () =>
                        {
                            _sharedBodyColliders.Clear();
                            bodyComp.Renderer.Pose.AppendBodyColliders(bodyComp.WorldMatrix, _sharedBodyColliders);
                            return _sharedBodyColliders;
                        };
                        var headPose = (headActor?.MeshComponent as SkeletalMeshComponent)?.Renderer.Pose;
                        for (var si = startIdx; si < _skeletalActors.Count; si++)
                        {
                            var sk = _skeletalActors[si];
                            if (!ReferenceEquals(sk, bodyActor) && sk.MeshComponent is SkeletalMeshComponent partComp)
                            {
                                partComp.Renderer.ExternalColliderProvider = colliderProvider;
                                if (!sk.SnapshotAttachInfo.HasValue)
                                {
                                    partComp.Renderer.Pose.GroundOffsetSource = bodyComp.Renderer.Pose;
                                    bodyComp.Renderer.AfterAnimationUpdate += _ => partComp.Renderer.RefreshGroundOffsetFromSource();
                                }
                                else
                                {
                                    var info = sk.SnapshotAttachInfo.Value;
                                    void SyncAcc()
                                    {
                                        if (TryResolveAttachmentTransform(
                                                bodyComp.Renderer.Pose,
                                                null,
                                                info.Socket ?? info.FallbackSocket,
                                                info.IsBackpack,
                                                info.IsHatOrHead,
                                                _activeOutfitGender,
                                                _activeOutfitBodyType,
                                                out _,
                                                out var tf,
                                                headPose))
                                        {
                                            sk.MeshComponent.Transform = new Transform(tf);
                                        }
                                    }
                                    SyncAcc();
                                    bodyComp.Renderer.AfterAnimationUpdate += _ => SyncAcc();
                                }
                            }
                            if (loaded.Clip is not null)
                            {
                                _activeLobbyIdleMontage = null;
                                _activeFdatOutfitIdleClip = loaded.Clip;
                                sk.PlayBaked(loaded.Clip, loop: true);
                            }
                        }
                    }

                    PreviewRoot.Children.Add(exportRoot);
                    var iconBmp = TryLoadFdatIconBitmap(item.IconId);
                    var reattachBb = ActiveBackBlingId;
                    var reattachPk = ActivePickaxeId;
                    var reattachKk = ActiveKicksId;
                    TaskService.PostDispatcher(() =>
                    {
                        ActiveOutfitId = item.Id;
                        ActiveOutfitName = item.Name.ToUpperInvariant();
                        if (iconBmp is not null) OutfitIconBitmap = iconBmp;
                        IsEmotePlaying = false;
                        SyncFromPose(forceSectionRefresh: true);
                        if (!string.IsNullOrWhiteSpace(reattachBb))
                            _ = ReattachSlotAfterOutfitSwapAsync("backbling", reattachBb);
                        if (!string.IsNullOrWhiteSpace(reattachPk))
                            _ = ReattachSlotAfterOutfitSwapAsync("pickaxe", reattachPk);
                        if (!string.IsNullOrWhiteSpace(reattachKk))
                            _ = ReattachSlotAfterOutfitSwapAsync("kicks", reattachKk);
                    });
                }
                else if (cat == "sidekick")
                {
                    foreach (var old in PreviewRoot.Children.Where(c => c.Components.Any(x => x.Name == "LobbyCompanionRoot")).ToArray())
                    {
                        RemoveDescendantSkeletalRefs(old);
                        PreviewRoot.Children.Remove(old);
                        DestroyActorTree(old);
                    }
                    var stagePos = BlueprintActor.GetLobbyCompanionStageOffset(_activeLobbySceneName);
                    var yawRot = Quaternion.FromAxisAngle(Vector3.UnitY, BlueprintActor.Winterfest4410Stage.CompanionYawDeg * (MathF.PI / 180f));
                    var sRoot = new Actor(item.Name);
                    sRoot.Components.Add(new SpatialComponent("LobbyCompanionRoot", new Transform { Position = stagePos, Rotation = yawRot }));
                    foreach (var a in loaded.Actors)
                    {
                        sRoot.Children.Add(a);
                        if (a.MeshComponent is SkeletalMeshComponent)
                        {
                            _skeletalActors.Add(a);
                            _companionSkeletalActors.Add(a);
                            if (loaded.Clip is not null)
                            {
                                _activeFdatSidekickIdleClip = loaded.Clip;
                                a.PlayBaked(loaded.Clip, loop: true);
                            }
                        }
                    }
                    PreviewRoot.Children.Add(sRoot);
                    var iconBmp = TryLoadFdatIconBitmap(item.IconId);
                    TaskService.PostDispatcher(() =>
                    {
                        ActiveSidekickId = item.Id;
                        ActiveSidekickName = item.Name;
                        ActiveSidekickStyle = item.StyleKey;
                        if (iconBmp is not null) SidekickIconBitmap = iconBmp;
                    });
                }
                else if (cat is "backbling" or "pickaxe")
                {
                    if (_primarySkeletalActor?.MeshComponent is not SkeletalMeshComponent bodyComp)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }
                    var tag = cat == "backbling" ? "LobbyBackpackAttach" : "LobbyPickaxeAttach";
                    RemoveNamedActor(tag);
                    var holder = new Actor(tag);
                    holder.Components.Add(new SpatialComponent(tag + "_Root"));
                    foreach (var a in loaded.Actors)
                    {
                        holder.Children.Add(a);
                        if (a.MeshComponent is SkeletalMeshComponent)
                            _skeletalActors.Add(a);
                    }
                    var isBp = cat == "backbling";
                    var fallbackSock = isBp ? "backpack" : "weapon_r";
                    var metaSock = loaded.Actors.Select(a => a.SnapshotAttachInfo?.Socket).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                    void SyncSocket()
                    {
                        if (TryResolveAttachmentTransform(
                                bodyComp.Renderer.Pose,
                                null,
                                metaSock ?? fallbackSock,
                                isBp,
                                false,
                                _activeOutfitGender,
                                _activeOutfitBodyType,
                                out _,
                                out var tf))
                        {
                            if (holder.RootComponent is { } rc)
                                rc.Transform = new Transform(tf);
                        }
                    }
                    SyncSocket();
                    Action<float> handler = _ => SyncSocket();
                    _attachedSocketHandlers[tag] = (bodyComp.Renderer, handler);
                    bodyComp.Renderer.AfterAnimationUpdate += handler;
                    _primarySkeletalActor.Children.Add(holder);

                    var iconBmp = TryLoadFdatIconBitmap(item.IconId);
                    TaskService.PostDispatcher(() =>
                    {
                        if (isBp)
                        {
                            ActiveBackBlingId = item.Id;
                            ActiveBackBlingLabel = item.Name;
                            if (iconBmp is not null) BackBlingIconBitmap = iconBmp;
                        }
                        else
                        {
                            ActivePickaxeId = item.Id;
                            ActivePickaxeLabel = item.Name;
                            if (iconBmp is not null) PickaxeIconBitmap = iconBmp;
                        }
                    });
                }
                else if (cat == "kicks")
                {
                    if (_primarySkeletalActor?.MeshComponent is not SkeletalMeshComponent bodyComp)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }
                    RemoveNamedActor("LobbyKicksAttach");
                    var holder = new Actor("LobbyKicksAttach");
                    holder.Components.Add(new SpatialComponent("LobbyKicksAttach_Root"));
                    var shoeRenderers = new List<SkeletalMeshRenderer>();
                    foreach (var a in loaded.Actors)
                    {
                        holder.Children.Add(a);
                        if (a.MeshComponent is SkeletalMeshComponent sc)
                        {
                            _skeletalActors.Add(a);
                            sc.Renderer.Pose.GroundOffsetSource = bodyComp.Renderer.Pose;
                            sc.Renderer.Pose.LockHorizontalRootMotion = bodyComp.Renderer.Pose.LockHorizontalRootMotion;
                            if (bodyComp.Renderer.Pose.ActiveBakedClip is { } bc)
                                sc.Renderer.PlayBaked(bc, loop: true);
                            shoeRenderers.Add(sc.Renderer);
                        }
                    }
                    if (shoeRenderers.Count > 0)
                    {
                        Action<float> handler = _ =>
                        {
                            var bTime = bodyComp.Renderer.Pose.Time;
                            var bClip = bodyComp.Renderer.Pose.ActiveBakedClip;
                            foreach (var sr in shoeRenderers)
                            {
                                if (bClip is not null && !ReferenceEquals(sr.Pose.ActiveBakedClip, bClip))
                                    sr.PlayBaked(bClip, loop: true);
                                if (MathF.Abs(sr.Pose.Time - bTime) > 0.004f)
                                    sr.Pose.Seek(bTime);
                                sr.Pose.IsPlaying = bodyComp.Renderer.Pose.IsPlaying;
                                sr.RefreshGroundOffsetFromSource();
                            }
                        };
                        handler(0f);
                        _attachedSocketHandlers["LobbyKicksAttach"] = (bodyComp.Renderer, handler);
                        bodyComp.Renderer.AfterAnimationUpdate += handler;
                    }
                    _primarySkeletalActor.Children.Add(holder);
                    var iconBmp = TryLoadFdatIconBitmap(item.IconId);
                    TaskService.PostDispatcher(() =>
                    {
                        ActiveKicksId = item.Id;
                        ActiveKicksLabel = item.Name;
                        if (iconBmp is not null) KicksIconBitmap = iconBmp;
                    });
                }

                tcs.TrySetResult(true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[FDAT] Failed restoring {Cat}/{Id}", category, id);
                tcs.TrySetResult(false);
            }
        });

        return await tcs.Task;
    }

    public bool TryPlayEmoteFromFdat(string emoteIdOrLabel, int clipIdOverride = -1)
    {
        BakedAnimClip? clip = null;
        lock (_fdatLock)
        {
            if (_activeFdatReader is null) return false;
            var clipId = clipIdOverride;
            if (clipId < 0)
            {
                var found = _activeFdatReader.Manifest.Items.FirstOrDefault(i =>
                    i.Category.Equals("emote", StringComparison.OrdinalIgnoreCase)
                    && (i.Id.Equals(emoteIdOrLabel, StringComparison.OrdinalIgnoreCase)
                        || i.Name.Equals(emoteIdOrLabel, StringComparison.OrdinalIgnoreCase)));
                clipId = found?.ClipId ?? -1;
            }
            if (clipId >= 0)
                clip = FdatSerializer.LoadAnimClip(_activeFdatReader, clipId, _fdatSession);
        }
        if (clip is null || _skeletalActors.Count == 0) return false;

        Context?.EnqueueCommand(() =>
        {
            var isEmote = !IsLobbyIdleMontageName(clip.Name);
            foreach (var sk in _skeletalActors)
            {
                if (_companionSkeletalActors.Contains(sk)) continue;
                sk.PlayBaked(clip, loop: clip.Loop);
                if (ReferenceEquals(sk, _primarySkeletalActor) && sk.MeshComponent is SkeletalMeshComponent pSk)
                {
                    pSk.Renderer.Pose.OnPlaybackFinished = (!clip.Loop && isEmote)
                        ? () => TaskService.PostDispatcher(() =>
                        {
                            if (IsEmotePlaying) StopEmote();
                        })
                        : null;
                }
            }
            TaskService.PostDispatcher(() =>
            {
                CurrentAnimation = null;
                IsEmotePlaying = isEmote;
                SyncFromPose(forceSectionRefresh: true);
            });
        });
        return true;
    }

    public async Task ApplyFdatLoadoutOnLobbyAsync()
    {
        var manifest = ActiveFdatManifest;
        if (manifest is null) return;
        var l = manifest.LastLoadout;
        if (!string.IsNullOrWhiteSpace(l?.OutfitId))
            await TrySpawnCosmeticFromFdatAsync("outfit", l.OutfitId, l.OutfitStyle);
        else
            await TrySpawnCosmeticFromFdatAsync("outfit", manifest.Items.FirstOrDefault(i => i.Category == "outfit")?.Id);

        if (!string.IsNullOrWhiteSpace(l?.BackBlingId))
            await TrySpawnCosmeticFromFdatAsync("backbling", l.BackBlingId, l.BackBlingStyle);
        if (!string.IsNullOrWhiteSpace(l?.PickaxeId))
            await TrySpawnCosmeticFromFdatAsync("pickaxe", l.PickaxeId, l.PickaxeStyle);
        if (!string.IsNullOrWhiteSpace(l?.KicksId))
            await TrySpawnCosmeticFromFdatAsync("kicks", l.KicksId);
        if (!string.IsNullOrWhiteSpace(l?.SidekickId))
            await TrySpawnCosmeticFromFdatAsync("sidekick", l.SidekickId, l.SidekickStyle);

        TaskService.PostDispatcher(() => RefreshEmoteWheel());
    }

    private async Task ReattachSlotAfterOutfitSwapAsync(string category, string itemId)
    {
        if (await TrySpawnCosmeticFromFdatAsync(category, itemId)) return;
        if (_ueParse.Provider is null) return;
        if (category == "backbling")
            await AttachCosmeticToLobbyCharacterAsync("LobbyBackpackAttach", itemId, EExportType.Backpack, "backpack", GetActiveStyleSelection(itemId));
        else if (category == "pickaxe")
            await AttachCosmeticToLobbyCharacterAsync("LobbyPickaxeAttach", itemId, EExportType.Pickaxe, "weapon_r", GetActiveStyleSelection(itemId));
        else if (category == "kicks")
            await AttachKicksToLobbyCharacterAsync(itemId);
    }

    private List<LobbyCatalogOption> GetFdatCatalogOptions(string category)
    {
        var manifest = ActiveFdatManifest;
        if (manifest is null) return [];
        var cat = category.ToLowerInvariant() switch
        {
            "backpack" => "backbling",
            _ => category.ToLowerInvariant()
        };
        return manifest.Items
            .Where(i => i.Category.Equals(cat, StringComparison.OrdinalIgnoreCase))
            .Select(i => new LobbyCatalogOption(i.Id, $"{i.Name} [Offline]", cat, rarity: i.StyleKey))
            .ToList();
    }
}
