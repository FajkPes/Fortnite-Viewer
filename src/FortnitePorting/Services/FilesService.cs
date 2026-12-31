using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DynamicData;
using FortnitePorting.Framework;
using FortnitePorting.Models.Files;
using CUE4Parse.UE4.VirtualFileSystem;

namespace FortnitePorting.Services;

public partial class FilesService : ObservableObject, IService, IResettable
{
    private const int ProgressBatchSize = 2048;

    public FileNode RootFileNode { get; } = new("Files", string.Empty, ENodeType.Folder);

    public SourceCache<FlatItem, string> FlatViewAssetCache = new(item => item.Path);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoadingPercentageText))] private int _loadedFiles;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoadingPercentageText))] private int _totalFiles = int.MaxValue;
    [ObservableProperty] private bool _isLoading = true;

    public string LoadingPercentageText => $"{(LoadedFiles == 0 && TotalFiles == 0 ? 0 : LoadedFiles * 100f / TotalFiles):N0}%";

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private CancellationTokenSource? _loadCts;
    private bool _isInitialized;

    public void CancelLoading()
    {
        if (!_isInitialized)
            _loadCts?.Cancel();
    }

    public void Reset()
    {
        _loadCts?.Cancel();
        _initLock.Wait();
        try
        {
            _isInitialized = false;
            RootFileNode.Clear();
            FlatViewAssetCache.Dispose();
            FlatViewAssetCache = new SourceCache<FlatItem, string>(item => item.Path);
            Dispatcher.UIThread.Post(() =>
            {
                LoadedFiles = 0;
                TotalFiles = int.MaxValue;
                IsLoading = true;
            });
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task Initialize()
    {
        if (_isInitialized || UEParse.Provider is null) return;

        await _initLock.WaitAsync();
        try
        {
            if (_isInitialized || UEParse.Provider is null) return;

            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            await TaskService.RunDispatcherAsync(() =>
            {
                IsLoading = true;
                LoadedFiles = 0;
            });

            var completed = false;
            await TaskService.RunAsync(() => { completed = BuildFileList(ct); });

            if (completed && !ct.IsCancellationRequested)
            {
                _isInitialized = true;
                await TaskService.RunDispatcherAsync(() => IsLoading = false);
            }
            else
            {
                RootFileNode.Clear();
                await TaskService.RunDispatcherAsync(() =>
                {
                    LoadedFiles = 0;
                    IsLoading = false;
                });
            }
        }
        finally
        {
            _initLock.Release();
        }
    }

    private bool BuildFileList(CancellationToken ct)
    {
        var totalFiles = UEParse.Provider.Files.Count;
        Dispatcher.UIThread.Post(() => TotalFiles = totalFiles);

        var flatItems = new List<FlatItem>(totalFiles);
        var processed = 0;
        var lastReported = 0;

        foreach (var (_, file) in UEParse.Provider.Files)
        {
            if (ct.IsCancellationRequested)
                return false;

            processed++;

            var path = file.Path;
            if (IsValidFilePath(path))
            {
                var sourceVfsName = string.Empty;
                if (file is VfsEntry vfsEntry)
                    sourceVfsName = vfsEntry.Vfs.Name;

                flatItems.Add(new FlatItem(path, sourceVfsName));

                var parentNode = RootFileNode;
                RootFileNode.AddVfsName(sourceVfsName);

                var span = path.AsSpan();
                var pos = 0;
                var len = span.Length;
                while (pos < len)
                {
                    while (pos < len && span[pos] == '/') pos++;
                    if (pos >= len) break;

                    var nextSlash = span.Slice(pos).IndexOf('/');
                    var segEnd = nextSlash < 0 ? len : pos + nextSlash;
                    var isFile = segEnd >= len;
                    var part = path.Substring(pos, segEnd - pos);

                    if (!parentNode.TryGetChild(part, out var childNode))
                    {
                        var nodePath = isFile ? path : path.Substring(0, segEnd);
                        childNode = new FileNode(part, nodePath, isFile ? ENodeType.File : ENodeType.Folder, sourceVfsName);
                        parentNode.AddChild(part, childNode);
                    }
                    else
                    {
                        childNode.AddVfsName(sourceVfsName);
                    }

                    parentNode = childNode;
                    pos = segEnd + 1;
                }
            }

            if (processed - lastReported >= ProgressBatchSize || processed == totalFiles)
            {
                lastReported = processed;
                var report = processed;
                Dispatcher.UIThread.Post(() => LoadedFiles = report);
            }
        }

        if (ct.IsCancellationRequested)
            return false;

        FlatViewAssetCache.Edit(updater => updater.AddOrUpdate(flatItems));
        return true;
    }

    private bool IsValidFilePath(string path)
    {
        var isValidExtension = path.EndsWith(".uasset") || path.EndsWith(".umap") || path.EndsWith(".ufont");
        var isVerse = path.Contains("/_Verse/");
        return isValidExtension && !isVerse;
    }
}
