using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Texture;
using FortnitePorting.Application;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Programs;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.WindowModels;
using FortnitePorting.Windows;
using Microsoft.Extensions.DependencyInjection;
using OpenTK.Mathematics;
using Serilog;
using SkiaSharp;

namespace FortnitePorting.Services;

/// <summary>
/// Loopback-only HTTP live debug &amp; hot-reload server (127.0.0.1:47890).
/// Enabled strictly by passing --live-debug (optional --debug-port=N).
/// Cleanly stopped on application exit so no sockets or threads remain alive.
/// </summary>
public static class LocalDebugServer
{
    public const int DefaultPort = 47890;

    private static readonly object _sync = new();
    private static readonly JsonSerializerOptions _jsonOpts = new() { WriteIndented = true };
    private static HttpListener? _listener;
    private static CancellationTokenSource? _cts;
    private static Task? _loopTask;
    private static ModelPreviewWindow? _window;
    private static int _port = DefaultPort;

    public static bool IsRequested =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("--live-debug", StringComparison.OrdinalIgnoreCase));

    public static int ConfiguredPort
    {
        get
        {
            var raw = Environment.GetCommandLineArgs()
                .FirstOrDefault(a => a.StartsWith("--debug-port=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--debug-port=".Length);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p is >= 1024 and <= 65535
                ? p
                : DefaultPort;
        }
    }

    public static void StartIfRequested()
    {
        if (!IsRequested) return;
        lock (_sync)
        {
            if (_listener is not null) return;
            _port = ConfiguredPort;
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[LiveDebug] Failed binding http://127.0.0.1:{Port}/", _port);
                return;
            }
            _listener = listener;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loopTask = Task.Run(() => ListenLoopAsync(listener, token), token);
            Log.Information("[LiveDebug] Listening on http://127.0.0.1:{Port}/ (loopback only)", _port);
        }
    }

    public static void Stop()
    {
        HttpListener? listener;
        CancellationTokenSource? cts;
        lock (_sync)
        {
            listener = _listener;
            cts = _cts;
            _listener = null;
            _cts = null;
            _loopTask = null;
            _window = null;
        }
        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); listener?.Close(); } catch { }
        try { cts?.Dispose(); } catch { }
        if (listener is not null)
            Log.Information("[LiveDebug] Stopped cleanly.");
    }

    private static async Task ListenLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch when (ct.IsCancellationRequested || !listener.IsListening)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[LiveDebug] Accept error");
                break;
            }
            _ = Task.Run(() => HandleRequestAsync(ctx), ct);
        }
    }

    private static async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.Headers["Cache-Control"] = "no-store";
        try
        {
            var path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
            if (path.Length == 0) path = "/";

            if (req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                switch (path)
                {
                    case "/":
                    case "/status":
                        await WriteJsonAsync(res, 200, await BuildStatusAsync());
                        return;
                    case "/logs":
                        var tail = ParseInt(req.QueryString["tail"], 120);
                        var filter = req.QueryString["filter"];
                        await WriteJsonAsync(res, 200, new { lines = AppServices.Info.SnapshotRecentLogs(tail, filter) });
                        return;
                    case "/capture":
                        await HandleCaptureAsync(req, res);
                        return;
                    case "/inspect/character":
                        await WriteJsonAsync(res, 200, await BuildCharacterInspectAsync());
                        return;
                    case "/inspect/mounts":
                        await WriteJsonAsync(res, 200, BuildMountsInspect());
                        return;
                    case "/inspect/vfs":
                        await WriteJsonAsync(res, 200, BuildVfsInspect(req.QueryString["needle"], ParseInt(req.QueryString["limit"], 80)));
                        return;
                    case "/inspect/texture":
                        await WriteJsonAsync(res, 200, await BuildTextureInspectAsync(req.QueryString["name"]));
                        return;
                    case "/inspect/catalog":
                        await WriteJsonAsync(res, 200, BuildCatalogInspect(
                            req.QueryString["cat"] ?? "outfit",
                            req.QueryString["search"],
                            ParseInt(req.QueryString["random"], 0),
                            ParseInt(req.QueryString["seed"], 42)));
                        return;
                    case "/inspect/props":
                        await WriteJsonAsync(res, 200, await BuildPropsInspectAsync(req.QueryString["asset"]));
                        return;
                    default:
                        await WriteJsonAsync(res, 404, new { error = $"Unknown endpoint: {path}" });
                        return;
                }
            }
            if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) && path == "/action")
            {
                using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
                var rawBody = await reader.ReadToEndAsync();
                var body = string.IsNullOrWhiteSpace(rawBody) ? new JsonObject() : JsonNode.Parse(rawBody)?.AsObject() ?? new JsonObject();
                var result = await HandleActionAsync(body);
                await WriteJsonAsync(res, 200, result);
                return;
            }
            await WriteJsonAsync(res, 405, new { error = $"Unsupported method/path: {req.HttpMethod} {path}" });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[LiveDebug] Request failed: {Url}", req.RawUrl);
            try { await WriteJsonAsync(res, 500, new { error = ex.Message, type = ex.GetType().Name }); } catch { }
        }
        finally
        {
            try { res.OutputStream.Close(); } catch { }
        }
    }

    private static async Task<ModelPreviewWindow> EnsureWindowAsync()
    {
        ModelPreviewWindow? result = null;
        await TaskService.RunDispatcherAsync(() =>
        {
            if (_window is not null)
            {
                try { if (_window.IsVisible) { result = _window; return; } } catch { }
            }
            var win = new ModelPreviewWindow
            {
                Width = 1440,
                Height = 860
            };
            win.Show();
            _window = win;
            result = win;
        });
        await Task.Delay(150);
        return result!;
    }

    private static async Task WaitIdleAsync(ModelPreviewWindowModel vm, int timeoutMs = 45000)
    {
        var start = Environment.TickCount64;
        while (vm.IsLoading && Environment.TickCount64 - start < timeoutMs)
            await Task.Delay(80);
    }

    private static async Task<object> BuildStatusAsync()
    {
        var ue = AppServices.UEParse;
        var profile = AppSettingsProfile();
        var win = _window;
        object? winInfo = null;
        if (win is { WindowModel: { } vm })
        {
            await TaskService.RunDispatcherAsync(() =>
            {
                var cam = vm.Scene?.ActiveCamera;
                var pos = cam?.Transform.Position ?? Vector3.Zero;
                var fwd = cam?.Forward ?? Vector3.UnitZ;
                winInfo = new
                {
                    windowOpen = true,
                    isLoading = vm.IsLoading,
                    activeTab = vm.ActiveLobbyTab,
                    activeLockerCategory = vm.ActiveLockerCategory,
                    showLobbyUi = vm.ShowLobbyUi,
                    lobbyOverlayVisible = win.LobbyOverlayWindow?.IsVisible ?? false,
                    showGpuStats = vm.ShowGpuStats,
                    statGpuOverlayVisible = win.StatGpuOverlayWindow?.IsVisible ?? false,
                    statGpuClickThrough = win.StatGpuOverlayWindow?.HasWin32TransparentExStyle ?? false,
                    gpuStatsLevel = vm.GpuStatsLevel,
                    isEmotePlaying = vm.IsEmotePlaying,
                    showStartEmoteButton = vm.ShowStartEmoteButton,
                    showStopEmoteButton = vm.ShowStopEmoteButton,
                    lightIntensity = vm.LightIntensity,
                    skinSoftness = vm.SkinSoftness,
                    dynamicBonesStrength = vm.DynamicBonesStrength,
                    enableDynamicBones = vm.EnableDynamicBones,
                    viewMode = vm.SelectedViewMode?.Mode.ToString(),
                    sceneName = vm.ActiveSceneLabel,
                    outfitId = vm.ActiveOutfitId,
                    outfitName = vm.ActiveOutfitName,
                    sidekickId = vm.ActiveSidekickId,
                    sidekickName = vm.ActiveSidekickName,
                    sidekickStyle = vm.ActiveSidekickStyle,
                    backblingId = vm.ActiveBackBlingId,
                    pickaxeId = vm.ActivePickaxeId,
                    kicksId = vm.ActiveKicksId,
                    camPos = new[] { Math.Round(pos.X, 3), Math.Round(pos.Y, 3), Math.Round(pos.Z, 3) },
                    camFwd = new[] { Math.Round(fwd.X, 3), Math.Round(fwd.Y, 3), Math.Round(fwd.Z, 3) },
                    camFov = Math.Round(vm.CameraFov, 2),
                    gpuOverlayFirstLine = (vm.GpuStatsOverlayText ?? string.Empty).Split('\n').FirstOrDefault(),
                    toast = vm.LobbyStatusToast
                };
            });
        }
        return new
        {
            ready = ue.FinishedLoading,
            version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(),
            profile,
            providerFiles = ue.Provider?.Files.Count ?? 0,
            mountedVfs = ue.Provider?.MountedVfs.Count ?? 0,
            preview = winInfo ?? new { windowOpen = false }
        };
    }

    private static string AppSettingsProfile() =>
        AppServices.AppSettings.Installation.CurrentProfile?.ProfileName ?? "none";

    private static async Task<object> BuildCharacterInspectAsync()
    {
        var win = _window;
        if (win?.WindowModel is not { PreviewRoot: not null } vm)
            return new { error = "No active preview window" };

        var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Context?.EnqueueCommand(() =>
        {
            var actors = new List<object>();
            void Walk(Actor a)
            {
                foreach (var c in a.Components)
                {
                    if (c is not MeshComponent mc || mc.Renderer is not SkeletalMeshRenderer skr) continue;
                    var pose = skr.Pose;
                    var keyBones = new Dictionary<string, object>();
                    foreach (var b in new[] { "root", "pelvis", "spine_03", "spine_05", "head", "eye_l", "eye_r", "l_eye", "r_eye", "FACIAL_L_Eye", "FACIAL_R_Eye", "foot_l", "foot_r", "ball_l", "ball_r", "Backpack_BR", "backpack", "cape", "weapon_r" })
                    {
                        if (pose.TryGetBoneTransform(b, out var tf))
                        {
                            keyBones[b] = new
                            {
                                posCm = new[] { Math.Round(tf.Translation.X, 2), Math.Round(tf.Translation.Y, 2), Math.Round(tf.Translation.Z, 2) },
                                rotQ = new[] { Math.Round(tf.Rotation.X, 4), Math.Round(tf.Rotation.Y, 4), Math.Round(tf.Rotation.Z, 4), Math.Round(tf.Rotation.W, 4) },
                                scale = new[] { Math.Round(tf.Scale3D.X, 3), Math.Round(tf.Scale3D.Y, 3), Math.Round(tf.Scale3D.Z, 3) }
                            };
                        }
                    }
                    var mats = skr.Materials.Where(m => m is not null).Select(m => new
                    {
                        name = m!.SourceName,
                        baseMat = m.BaseMaterialName,
                        diff = m.DiffuseTexName,
                        diffW = m.Diffuse[0]?.Width ?? 0,
                        diffH = m.Diffuse[0]?.Height ?? 0,
                        sm = m.ShadingModelId,
                        cc = Math.Round(m.ClearCoatWeight, 3),
                        rough = Math.Round(m.ScalarRoughness, 3),
                        skin = new[] { Math.Round(m.SkinColor.X, 3), Math.Round(m.SkinColor.Y, 3), Math.Round(m.SkinColor.Z, 3), Math.Round(m.SkinColor.W, 3) },
                        tint = new[] { Math.Round(m.BaseColorTint.X, 3), Math.Round(m.BaseColorTint.Y, 3), Math.Round(m.BaseColorTint.Z, 3) },
                        masked = m.IsMasked,
                        twoSided = m.IsTwoSided,
                        translucent = m.IsTranslucent
                    }).ToArray();
                    var mcTf = mc.Transform;
                    var hatSockFound = pose.TryGetSocketTransform("Hat", out var hatSockTf);
                    actors.Add(new
                    {
                        actor = a.Name,
                        hasCoreSkel = skr.HasCoreBodySkeleton,
                        localPos = new[] { Math.Round(mcTf.Position.X, 3), Math.Round(mcTf.Position.Y, 3), Math.Round(mcTf.Position.Z, 3) },
                        localRotQ = new[] { Math.Round(mcTf.Rotation.X, 4), Math.Round(mcTf.Rotation.Y, 4), Math.Round(mcTf.Rotation.Z, 4), Math.Round(mcTf.Rotation.W, 4) },
                        hatSocketFound = hatSockFound,
                        hatSocketRotQ = hatSockFound ? new[] { Math.Round(hatSockTf.Rotation.X, 4), Math.Round(hatSockTf.Rotation.Y, 4), Math.Round(hatSockTf.Rotation.Z, 4), Math.Round(hatSockTf.Rotation.W, 4) } : null,
                        worldPos = a.RootComponent is { } rc
                            ? new[] { Math.Round(rc.WorldPosition.X, 3), Math.Round(rc.WorldPosition.Y, 3), Math.Round(rc.WorldPosition.Z, 3) }
                            : null,
                        bones = pose.BoneCount,
                        dynBones = pose.DynamicBones.DynamicBoneCount,
                        bodyColliders = pose.DynamicBones.BodyColliderCount,
                        facialPoses = pose.FacialEvaluator?.PoseCount ?? 0,
                        hasBlinks = pose.FacialEvaluator?.HasBlinkPoses ?? false,
                        groundOffsetM = Math.Round(pose.LastGroundOffsetMeters, 4),
                        animSection = pose.CurrentSectionName,
                        isPlaying = pose.IsPlaying,
                        keyBones,
                        materials = mats
                    });
                }
                foreach (var ch in a.Children) Walk(ch);
            }
            Walk(vm.PreviewRoot);
            tcs.TrySetResult(new { actorCount = actors.Count, actors });
        });
        return await tcs.Task;
    }

    private static object BuildMountsInspect()
    {
        if (AppServices.UEParse.Provider is not { } prov)
            return new { error = "Provider not initialized" };
        var mounted = prov.MountedVfs.Select(v => new
        {
            name = v.Name,
            path = v.Path,
            files = v.FileCount,
            encrypted = v.IsEncrypted,
            guid = v.EncryptionKeyGuid.ToString(),
            type = v.GetType().Name,
            hasOpt = v.GetType().GetProperty("HasOptionalSegment")?.GetValue(v)?.ToString()
        }).OrderBy(v => v.name, StringComparer.OrdinalIgnoreCase).ToList();
        var unloaded = prov.UnloadedVfs.Select(v => new
        {
            name = v.Name,
            path = v.Path,
            encrypted = v.IsEncrypted,
            guid = v.EncryptionKeyGuid.ToString(),
            type = v.GetType().Name
        }).OrderBy(v => v.name, StringComparer.OrdinalIgnoreCase).ToList();
        return new
        {
            profile = AppSettingsProfile(),
            totalFiles = prov.Files.Count,
            keysCount = prov.Keys.Count,
            mountedCount = mounted.Count,
            unloadedCount = unloaded.Count,
            pakchunk40Mounted = mounted.Where(m => m.name.Contains("pakchunk40", StringComparison.OrdinalIgnoreCase) || m.name.Contains("ondemand", StringComparison.OrdinalIgnoreCase) || m.name.Contains(".o.", StringComparison.OrdinalIgnoreCase)).ToList(),
            pakchunk40Unloaded = unloaded.Where(m => m.name.Contains("pakchunk40", StringComparison.OrdinalIgnoreCase) || m.name.Contains("ondemand", StringComparison.OrdinalIgnoreCase) || m.name.Contains(".o.", StringComparison.OrdinalIgnoreCase)).ToList(),
            allMountedSample = mounted.Take(60).ToList(),
            allUnloadedSample = unloaded.Take(60).ToList()
        };
    }

    private static object BuildVfsInspect(string? needle, int limit)
    {
        if (AppServices.UEParse.Provider is not { } prov)
            return new { error = "Provider not initialized" };
        if (string.IsNullOrWhiteSpace(needle))
            return new { error = "Provide ?needle=..." };
        var lim = Math.Clamp(limit, 1, 500);
        var hits = new List<object>(lim);
        var total = 0;
        foreach (var kv in prov.Files)
        {
            if (!kv.Key.Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            if (hits.Count < lim)
                hits.Add(new { key = kv.Key, size = kv.Value.Size, vfs = kv.Value.GetType().Name });
        }
        return new { needle, total, shown = hits.Count, hits };
    }

    private static async Task<object> BuildTextureInspectAsync(string? name)
    {
        if (AppServices.UEParse.Provider is not { } prov)
            return new { error = "Provider not initialized" };
        if (string.IsNullOrWhiteSpace(name))
            return new { error = "Provide ?name=..." };
        var key = prov.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                                      && (k.Equals(name, StringComparison.OrdinalIgnoreCase)
                                                          || Path.GetFileNameWithoutExtension(k).Equals(name, StringComparison.OrdinalIgnoreCase)
                                                          || k.Contains(name, StringComparison.OrdinalIgnoreCase)));
        if (key is null)
            return new { error = $"Texture not found: {name}" };
        var pkg = await prov.LoadPackageAsync(key[..^7]);
        var tex = pkg.GetExports().OfType<UTexture2D>().FirstOrDefault();
        if (tex is null)
            return new { error = $"No UTexture2D export in {key}" };
        var pd = tex.PlatformData;
        var mips = new List<object>();
        if (pd?.Mips is not null)
        {
            for (var i = 0; i < pd.Mips.Length; i++)
            {
                var m = pd.Mips[i];
                var lenBefore = m.BulkData?.Data?.Length ?? 0;
                int lenAfter = -1;
                string? loadErr = null;
                try
                {
                    if (m.BulkData is not null && lenBefore == 0)
                    {
                        var ensure = m.BulkData.GetType().GetMethod("EnsureData", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (ensure is not null) ensure.Invoke(m.BulkData, null);
                        lenAfter = m.BulkData.Data?.Length ?? 0;
                    }
                    else lenAfter = lenBefore;
                }
                catch (Exception ex) { loadErr = ex.Message; }
                mips.Add(new
                {
                    i,
                    sizeX = m.SizeX,
                    sizeY = m.SizeY,
                    bulkFlags = m.BulkData?.Header.BulkDataFlags.ToString(),
                    elementCount = m.BulkData?.Header.ElementCount ?? 0,
                    sizeOnDisk = m.BulkData?.Header.SizeOnDisk ?? 0,
                    offsetInFile = m.BulkData?.Header.OffsetInFile ?? 0,
                    lenBefore,
                    lenAfter,
                    loadErr
                });
            }
        }
        var gameFile = prov.Files.TryGetValue(key, out var gf) ? gf : null;
        var vfsProp = gameFile?.GetType().GetProperty("Vfs")?.GetValue(gameFile);
        var vfsPath = vfsProp?.GetType().GetProperty("Path")?.GetValue(vfsProp)?.ToString();
        var vfsName = vfsProp?.GetType().GetProperty("Name")?.GetValue(vfsProp)?.ToString();
        var ubulkKey = key[..^7] + ".ubulk";
        var uptnlKey = key[..^7] + ".uptnl";
        var hasUbulk = prov.Files.TryGetValue(ubulkKey, out var ubulkFile);
        var hasUptnl = prov.Files.TryGetValue(uptnlKey, out var uptnlFile);
        var ubulkVfs = ubulkFile?.GetType().GetProperty("Vfs")?.GetValue(ubulkFile);
        var uptnlVfs = uptnlFile?.GetType().GetProperty("Vfs")?.GetValue(uptnlFile);
        return new
        {
            key,
            texName = tex.Name,
            format = pd?.PixelFormat.ToString(),
            sizeX = pd?.SizeX ?? 0,
            sizeY = pd?.SizeY ?? 0,
            srgb = tex.SRGB,
            lodGroup = tex.LODGroup.ToString(),
            neverStream = tex.GetOrDefault<bool>("NeverStream"),
            vt = tex.GetOrDefault<bool>("VirtualTextureStreaming"),
            uassetVfs = vfsName,
            uassetVfsPath = vfsPath,
            hasUbulk,
            ubulkSize = ubulkFile?.Size ?? 0,
            ubulkVfs = ubulkVfs?.GetType().GetProperty("Path")?.GetValue(ubulkVfs)?.ToString(),
            hasUptnl,
            uptnlSize = uptnlFile?.Size ?? 0,
            uptnlVfs = uptnlVfs?.GetType().GetProperty("Path")?.GetValue(uptnlVfs)?.ToString(),
            mips
        };
    }

    private static object BuildCatalogInspect(string cat, string? search, int random, int seed)
    {
        var items = LobbyCosmeticHelper.GetCatalogOptions(cat, AppServices.UEParse.Provider).ToList();
        if (!string.IsNullOrWhiteSpace(search))
            items = items.Where(x => x.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || x.Id.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        if (random > 0 && items.Count > 0)
        {
            var rng = new Random(seed);
            items = items.OrderBy(_ => rng.Next()).Take(Math.Clamp(random, 1, 200)).ToList();
        }
        else
        {
            items = items.Take(100).ToList();
        }
        return new
        {
            category = cat,
            count = items.Count,
            items = items.Select(x => new { id = x.Id, name = x.Name, rarity = x.Rarity, vfsPath = x.VfsPath, iconPath = x.IconPath }).ToList()
        };
    }

    private static async Task<object> BuildPropsInspectAsync(string? asset)
    {
        if (AppServices.UEParse.Provider is not { } prov)
            return new { error = "Provider not initialized" };
        if (string.IsNullOrWhiteSpace(asset))
            return new { error = "Provide ?asset=..." };
        var key = LobbyCosmeticHelper.FindAssetKey(prov, asset)
                  ?? prov.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                                         && (Path.GetFileNameWithoutExtension(k).Equals(asset, StringComparison.OrdinalIgnoreCase)
                                                             || k.Contains(asset, StringComparison.OrdinalIgnoreCase)));
        if (key is null) return new { error = $"Asset not found: {asset}" };
        var pkg = await prov.LoadPackageAsync(key[..^7]);
        var exports = pkg.GetExports().Select(e =>
        {
            var dict = new Dictionary<string, object?>
            {
                ["name"] = e.Name,
                ["type"] = e.ExportType,
                ["props"] = e.Properties.Select(p => $"{p.Name.Text} = {p.Tag}").Take(60).ToArray()
            };
            if (e is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
            {
                dict["parent"] = mic.Parent?.ResolvedObject?.GetPathName() ?? mic.Parent?.ToString();
                dict["blendOverride"] = mic.BasePropertyOverrides is { } bo
                    ? new { bo.bOverride_BlendMode, blend = bo.BlendMode.ToString(), bo.bOverride_OpacityMaskClipValue, clip = bo.OpacityMaskClipValue, bo.bOverride_TwoSided, bo.TwoSided }
                    : null;
                dict["textures"] = mic.TextureParameterValues.Select(t => new { name = t.Name, value = t.ParameterValue?.ResolvedObject?.GetPathName() }).ToArray();
                dict["scalars"] = mic.ScalarParameterValues.Select(s => new { name = s.Name, value = s.ParameterValue }).ToArray();
                dict["vectors"] = mic.VectorParameterValues.Select(v => new { name = v.Name, value = v.ParameterValue is { } c ? $"({c.R:F3},{c.G:F3},{c.B:F3},{c.A:F3})" : null }).ToArray();
            }
            if (e.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath[] charParts, "CharacterParts"))
            {
                dict["characterParts"] = charParts.Select(cp => cp.AssetPathName.Text).ToArray();
            }
            if (e is global::CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh skm
                && global::CUE4Parse_Conversion.Meshes.MeshConverter.TryConvert(skm, out var convSk)
                && convSk.LODs.Count > 0)
            {
                var lod0 = convSk.LODs[0];
                var secSummary = new List<object>();
                foreach (var sec in lod0.Sections)
                {
                    var minU = float.MaxValue; var maxU = float.MinValue;
                    var minV = float.MaxValue; var maxV = float.MinValue;
                    var minU2 = float.MaxValue; var maxU2 = float.MinValue;
                    var minV2 = float.MaxValue; var maxV2 = float.MinValue;
                    var vcSample = new HashSet<string>();
                    var tris = Math.Min(sec.NumFaces, 2000);
                    var inds = lod0.Indices;
                    var verts = lod0.Vertices;
                    for (var fi = 0; fi < tris; fi++)
                    {
                        for (var k = 0; k < 3; k++)
                        {
                            var vi = inds[sec.FirstIndex + fi * 3 + k];
                            if ((uint)vi >= (uint)verts.Length) continue;
                            var uv = verts[vi].Uv;
                            if (uv.U < minU) minU = uv.U; if (uv.U > maxU) maxU = uv.U;
                            if (uv.V < minV) minV = uv.V; if (uv.V > maxV) maxV = uv.V;
                            if (lod0.VertexColors is { Length: > 0 } vCols && (uint)vi < (uint)vCols[0].Colors.Length)
                            {
                                var c = vCols[0].Colors[vi];
                                vcSample.Add($"({c.R},{c.G},{c.B},{c.A})");
                            }
                            if (lod0.ExtraUvs.Length > 0 && (uint)vi < (uint)lod0.ExtraUvs[0].Length)
                            {
                                var uv2 = lod0.ExtraUvs[0][vi];
                                if (uv2.U < minU2) minU2 = uv2.U; if (uv2.U > maxU2) maxU2 = uv2.U;
                                if (uv2.V < minV2) minV2 = uv2.V; if (uv2.V > maxV2) maxV2 = uv2.V;
                            }
                        }
                    }
                    var matName = skm.Materials.ElementAtOrDefault(sec.MaterialIndex)?.ResolvedObject?.Name.Text;
                    string? eyeFrontUv = null;
                    if (matName is not null && matName.Contains("EyesTeeth", StringComparison.OrdinalIgnoreCase))
                    {
                        var bestLY = float.MinValue; var bestLU = 0f; var bestLV = 0f;
                        var bestRY = float.MinValue; var bestRU = 0f; var bestRV = 0f;
                        for (var fi = 0; fi < sec.NumFaces; fi++)
                        {
                            for (var k = 0; k < 3; k++)
                            {
                                var vi = inds[sec.FirstIndex + fi * 3 + k];
                                if ((uint)vi >= (uint)verts.Length) continue;
                                var uv = verts[vi].Uv;
                                if (uv.U > 1.0f) continue; // skip teeth U=[1..2]
                                var pos = verts[vi].Position;
                                if (pos.X >= 0f && pos.Y > bestLY) { bestLY = pos.Y; bestLU = uv.U; bestLV = uv.V; }
                                if (pos.X < 0f && pos.Y > bestRY) { bestRY = pos.Y; bestRU = uv.U; bestRV = uv.V; }
                            }
                        }
                        eyeFrontUv = $"L(uv={bestLU:F3},{bestLV:F3},y={bestLY:F1}) R(uv={bestRU:F3},{bestRV:F3},y={bestRY:F1})";
                    }
                    secSummary.Add(new
                    {
                        matIdx = sec.MaterialIndex,
                        mat = matName,
                        faces = sec.NumFaces,
                        uv0 = $"{minU:F3}..{maxU:F3}, {minV:F3}..{maxV:F3}",
                        uv1 = minU2 <= maxU2 ? $"{minU2:F3}..{maxU2:F3}, {minV2:F3}..{maxV2:F3}" : "none",
                        vcColors = vcSample.Take(6).ToArray(),
                        eyeFrontUv
                    });
                }
                dict["lod0Sections"] = secSummary;
            }
            return dict;
        }).ToArray();
        return new { key, exports };
    }

    private static async Task HandleCaptureAsync(HttpListenerRequest req, HttpListenerResponse res)
    {
        var win = await EnsureWindowAsync();
        var vm = win.WindowModel;
        if (vm.Context is null)
        {
            await WriteJsonAsync(res, 503, new { error = "GL context not ready" });
            return;
        }
        var mode = (req.QueryString["mode"] ?? "gl").ToLowerInvariant();
        var fmt = (req.QueryString["fmt"] ?? "jpg").ToLowerInvariant();
        var q = Math.Clamp(ParseInt(req.QueryString["q"], 92), 40, 100);
        var cx = ParseInt(req.QueryString["x"], 0);
        var cy = ParseInt(req.QueryString["y"], 0);
        var cw = ParseInt(req.QueryString["w"], 0);
        var ch = ParseInt(req.QueryString["h"], 0);
        var outPath = req.QueryString["out"];

        var (glRgba, w, h) = await vm.Context.CaptureFramebufferAsync();
        using var baseBmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(glRgba, 0, baseBmp.GetPixels(), Math.Min(glRgba.Length, w * h * 4));
        using var flipped = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using (var fc = new SKCanvas(flipped))
        {
            fc.Scale(1, -1, 0, h * 0.5f);
            fc.DrawBitmap(baseBmp, 0, 0);
        }

        if (mode == "composite")
        {
            var uiPng = await win.RenderOverlayPngBytesAsync(w, h);
            if (uiPng is not null)
            {
                using var uiBmp = SKBitmap.Decode(uiPng);
                if (uiBmp is not null)
                {
                    using var oc = new SKCanvas(flipped);
                    oc.DrawBitmap(uiBmp, 0, 0);
                }
            }
        }

        SKBitmap target = flipped;
        SKBitmap? cropped = null;
        if (cw > 4 && ch > 4)
        {
            var rx = Math.Clamp(cx, 0, w - 1);
            var ry = Math.Clamp(cy, 0, h - 1);
            var rw = Math.Clamp(cw, 1, w - rx);
            var rh = Math.Clamp(ch, 1, h - ry);
            cropped = new SKBitmap(rw, rh);
            flipped.ExtractSubset(cropped, new SKRectI(rx, ry, rx + rw, ry + rh));
            target = cropped;
        }

        try
        {
            using var img = SKImage.FromBitmap(target);
            var encFmt = fmt == "png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg;
            using var data = img.Encode(encFmt, encFmt == SKEncodedImageFormat.Png ? 100 : q);
            var bytes = data.ToArray();

            if (!string.IsNullOrWhiteSpace(outPath))
            {
                var dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(outPath, bytes);
                await WriteJsonAsync(res, 200, new { path = outPath, width = target.Width, height = target.Height, bytes = bytes.Length });
                return;
            }
            res.StatusCode = 200;
            res.ContentType = encFmt == SKEncodedImageFormat.Png ? "image/png" : "image/jpeg";
            res.ContentLength64 = bytes.Length;
            await res.OutputStream.WriteAsync(bytes);
        }
        finally
        {
            cropped?.Dispose();
        }
    }

    private static async Task<object> HandleActionAsync(JsonObject body)
    {
        var action = body["action"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? string.Empty;
        if (action == "quit")
        {
            TaskService.PostDispatcher(() =>
            {
                Stop();
                if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
                    d.Shutdown(0);
            });
            return new { ok = true, action = "quit" };
        }

        var win = await EnsureWindowAsync();
        var vm = win.WindowModel;
        var prov = AppServices.UEParse.Provider;

        switch (action)
        {
            case "open-window":
                return new { ok = true };
            case "load-lobby":
            {
                if (prov is null) return new { ok = false, error = "No provider" };
                var sceneName = body["scene"]?.GetValue<string>() ?? "BP_Season4410Lobby";
                var charId = body["char"]?.GetValue<string>();
                var skId = body["sidekick"]?.GetValue<string>();
                var skStyle = body["sidekickStyle"]?.GetValue<string>();
                var showUi = body["showUi"]?.GetValue<bool>() ?? false;

                var bpKey = prov.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                                                && Path.GetFileNameWithoutExtension(k).Equals(sceneName, StringComparison.OrdinalIgnoreCase));
                if (bpKey is null) return new { ok = false, error = $"Lobby scene not found: {sceneName}" };
                var bpPkg = await prov.LoadPackageAsync(bpKey[..^7]);
                var bpObj = bpPkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase))
                            ?? bpPkg.GetExports().FirstOrDefault();
                if (bpObj is null) return new { ok = false, error = $"No export in {bpKey}" };

                MeshExport[]? cEx = null;
                MeshExport[]? sEx = null;
                UAnimationAsset? sAnim = null;
                var exporter = AppServices.Exporter;
                var settings = AppServices.AppSettings;
                if (!string.IsNullOrWhiteSpace(charId))
                    (_, cEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(exporter, settings, prov, charId, EExportType.Outfit);
                if (!string.IsNullOrWhiteSpace(skId))
                {
                    (_, sEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(exporter, settings, prov, skId, EExportType.SideKick, skStyle);
                    sAnim = await LobbyCosmeticHelper.LoadCompanionPoseAsync(prov, skId);
                }
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.LoadScene(
                        [bpObj],
                        extraExports: cEx,
                        extraExportsOffset: BlueprintActor.GetLobbyCharacterStageOffset(sceneName),
                        companionExports: sEx,
                        companionOffset: BlueprintActor.GetLobbyCompanionStageOffset(sceneName),
                        companionYawDeg: BlueprintActor.Winterfest4410Stage.CompanionYawDeg,
                        companionAnimation: sAnim);
                    vm.SetLobbyUiContext(sceneName, charId, skId, skStyle);
                    vm.ShowLobbyUi = showUi;
                    vm.LimitBackgroundFps = false;
                });
                await WaitIdleAsync(vm);
                await Task.Delay(500);
                return new { ok = true, sceneName, charMeshes = cEx?.Length ?? 0, sidekickMeshes = sEx?.Length ?? 0 };
            }
            case "load-asset":
            {
                if (prov is null) return new { ok = false, error = "No provider" };
                var id = body["id"]?.GetValue<string>() ?? string.Empty;
                var key = LobbyCosmeticHelper.FindAssetKey(prov, id)
                          ?? prov.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                                                 && Path.GetFileNameWithoutExtension(k).Equals(id, StringComparison.OrdinalIgnoreCase));
                if (key is null) return new { ok = false, error = $"Asset not found: {id}" };
                var pkg = await prov.LoadPackageAsync(key[..^7]);
                var obj = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase))
                          ?? pkg.GetExports().FirstOrDefault();
                if (obj is null) return new { ok = false, error = $"No export in {key}" };
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.LoadScene([obj]);
                    vm.LimitBackgroundFps = false;
                });
                await WaitIdleAsync(vm);
                await Task.Delay(400);
                return new { ok = true, key, exportType = obj.ExportType };
            }
            case "equip-outfit":
            {
                var id = body["id"]?.GetValue<string>() ?? string.Empty;
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    vm.LockerPickerMode = "Outfit";
                    await vm.ApplyLockerSelectionAsync(new LobbyCatalogOption(id, id, "outfit"));
                });
                await Task.Delay(450);
                return new { ok = true, outfit = vm.ActiveOutfitId, name = vm.ActiveOutfitName };
            }
            case "list-styles":
            {
                if (prov is null) return new { ok = false, error = "No provider" };
                var id = body["id"]?.GetValue<string>() ?? body["target"]?.GetValue<string>() switch
                {
                    "sidekick" => vm.ActiveSidekickId,
                    "backbling" => vm.ActiveBackBlingId,
                    "pickaxe" => vm.ActivePickaxeId,
                    _ => vm.ActiveOutfitId
                };
                var key = LobbyCosmeticHelper.FindAssetKey(prov, id);
                if (key is null) return new { ok = false, error = $"Not found: {id}" };
                var pkg = await prov.LoadPackageAsync(key[..^7]);
                var obj = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase));
                if (obj is null) return new { ok = false, error = $"No ItemDefinition in {key}" };
                var opts = LobbyCosmeticHelper.GetStyleOptions(obj);
                return new { ok = true, id, count = opts.Count, styles = opts.Select((o, i) => new { i, o.Channel, o.Name, o.SwatchHex, o.PreviewPath }).ToArray() };
            }
            case "equip-style":
            {
                var target = body["target"]?.GetValue<string>() ?? "outfit";
                var reqChannel = body["channel"]?.GetValue<string>();
                var reqName = body["name"]?.GetValue<string>();
                var reqIdx = body["index"]?.GetValue<int?>();
                object resp = new { ok = false, error = "Style not applied" };
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await vm.OpenStylePickerAsync(target);
                    var flat = vm.StylePickerChannels.SelectMany(g => g.Options).ToList();
                    LobbyStyleOption? pick = null;
                    if (reqIdx is { } idx && idx >= 0 && idx < flat.Count)
                        pick = flat[idx];
                    else if (!string.IsNullOrWhiteSpace(reqName))
                        pick = flat.FirstOrDefault(o => (string.IsNullOrWhiteSpace(reqChannel) || o.Channel.Equals(reqChannel, StringComparison.OrdinalIgnoreCase))
                                                        && o.Name.Equals(reqName, StringComparison.OrdinalIgnoreCase));
                    if (pick is null)
                    {
                        resp = new { ok = false, error = "Style not found", available = flat.Select(o => $"{o.Channel}:{o.Name}").ToArray() };
                        return;
                    }
                    await vm.SelectLobbyStyleOptionAsync(pick);
                    vm.IsStylePickerOpen = false;
                    resp = new { ok = true, target, channel = pick.Channel, name = pick.Name };
                });
                await Task.Delay(450);
                return resp;
            }
            case "equip-sidekick":
            {
                var id = body["id"]?.GetValue<string>() ?? "NONE";
                var st = body["style"]?.GetValue<string>();
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (st is not null) vm.ActiveSidekickStyle = st;
                    vm.LockerPickerMode = "Sidekick";
                    await vm.ApplyLockerSelectionAsync(new LobbyCatalogOption(id, id, "sidekick"));
                });
                await Task.Delay(450);
                return new { ok = true, sidekick = vm.ActiveSidekickId };
            }
            case "equip-backpack":
            {
                var id = body["id"]?.GetValue<string>() ?? "NONE";
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    vm.LockerPickerMode = "Backpack";
                    await vm.ApplyLockerSelectionAsync(new LobbyCatalogOption(id, id, "backpack"));
                });
                await Task.Delay(450);
                return new { ok = true, backbling = vm.ActiveBackBlingId };
            }
            case "equip-pickaxe":
            {
                var id = body["id"]?.GetValue<string>() ?? "NONE";
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    vm.LockerPickerMode = "Pickaxe";
                    await vm.ApplyLockerSelectionAsync(new LobbyCatalogOption(id, id, "pickaxe"));
                });
                await Task.Delay(450);
                return new { ok = true, pickaxe = vm.ActivePickaxeId };
            }
            case "equip-kicks":
            {
                var id = body["id"]?.GetValue<string>() ?? "NONE";
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    vm.LockerPickerMode = "Kicks";
                    await vm.ApplyLockerSelectionAsync(new LobbyCatalogOption(id, id, "kicks"));
                });
                await Task.Delay(450);
                return new { ok = true, kicks = vm.ActiveKicksId };
            }
            case "play-emote":
            {
                if (prov is null) return new { ok = false, error = "No provider" };
                var id = body["id"]?.GetValue<string>() ?? "EID_DanceMoves";
                var isFemale = !vm.ActiveOutfitId.Contains("_M_", StringComparison.OrdinalIgnoreCase);
                var montage = await LobbyCosmeticHelper.LoadEmoteMontageAsync(prov, id, isFemale);
                if (montage is null) return new { ok = false, error = $"Emote montage not found: {id}" };
                await TaskService.RunDispatcherAsync(() => vm.ApplyAnimation(montage));
                await Task.Delay(350);
                return new { ok = true, emote = montage.Name, isEmotePlaying = vm.IsEmotePlaying, showStop = vm.ShowStopEmoteButton };
            }
            case "stop-emote":
                await TaskService.RunDispatcherAsync(vm.StopEmote);
                await Task.Delay(250);
                return new { ok = true, isEmotePlaying = vm.IsEmotePlaying, showStart = vm.ShowStartEmoteButton };
            case "set-camera":
            {
                var fov = body["fov"]?.GetValue<float?>();
                var focus = body["focus"]?.GetValue<string>()?.ToLowerInvariant();
                if (!string.IsNullOrEmpty(focus))
                {
                    var stage = BlueprintActor.GetLobbyCharacterStageOffset(vm.ActiveSceneLabel);
                    var dist = body["dist"]?.GetValue<float?>();
                    Vector3 target, pos;
                    float f;
                    switch (focus)
                    {
                        case "head":
                        case "eyes":
                            target = stage + new Vector3(0f, 1.56f, 0f);
                            pos = stage + new Vector3(0.05f, 1.58f, dist ?? 0.72f);
                            f = fov ?? 28f;
                            break;
                        case "back":
                            target = stage + new Vector3(0f, 1.05f, 0f);
                            pos = stage + new Vector3(0.18f, 1.22f, -(dist ?? 2.35f));
                            f = fov ?? 30f;
                            break;
                        case "feet":
                        case "kicks":
                            target = stage + new Vector3(0f, 0.14f, 0f);
                            pos = stage + new Vector3(0.32f, 0.30f, dist ?? 1.05f);
                            f = fov ?? 28f;
                            break;
                        case "sidekick":
                            var comp = BlueprintActor.GetLobbyCompanionStageOffset(vm.ActiveSceneLabel);
                            target = comp + new Vector3(0f, 0.49f, 0f);
                            pos = comp + new Vector3(0.14f, 0.54f, dist ?? 0.98f);
                            f = fov ?? 28f;
                            break;
                        default: // full
                            target = stage + new Vector3(0f, 0.95f, 0f);
                            pos = stage + new Vector3(0.28f, 1.15f, dist ?? 3.15f);
                            f = fov ?? 28f;
                            break;
                    }
                    await TaskService.RunDispatcherAsync(() => vm.CameraFov = f);
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } c)
                        {
                            c.Transform.Position = pos;
                            c.LookAt(target);
                        }
                    });
                }
                else
                {
                    var x = body["x"]?.GetValue<float>() ?? 0f;
                    var y = body["y"]?.GetValue<float>() ?? 1.2f;
                    var z = body["z"]?.GetValue<float>() ?? 3.0f;
                    var hasLook = body["lookAtX"] is not null || body["lookAtY"] is not null || body["lookAtZ"] is not null;
                    if (fov is { } fv)
                        await TaskService.RunDispatcherAsync(() => vm.CameraFov = fv);
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is not { } c) return;
                        c.Transform.Position = new Vector3(x, y, z);
                        if (hasLook)
                        {
                            c.LookAt(new Vector3(
                                body["lookAtX"]?.GetValue<float>() ?? 0f,
                                body["lookAtY"]?.GetValue<float>() ?? 1f,
                                body["lookAtZ"]?.GetValue<float>() ?? 0f));
                        }
                        else
                        {
                            var yaw = (body["yaw"]?.GetValue<float>() ?? -90f) * MathF.PI / 180f;
                            var pitch = (body["pitch"]?.GetValue<float>() ?? 0f) * MathF.PI / 180f;
                            c.Forward = Vector3.Normalize(new Vector3(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Sin(yaw) * MathF.Cos(pitch)));
                        }
                    });
                }
                await Task.Delay(250);
                return new { ok = true };
            }
            case "reset-cam":
                await TaskService.RunDispatcherAsync(vm.ResetInitialCamera);
                await Task.Delay(200);
                return new { ok = true };
            case "set-setting":
            {
                var key = body["key"]?.GetValue<string>() ?? string.Empty;
                var val = body["value"];
                await TaskService.RunDispatcherAsync(() => ApplySetting(vm, key, val));
                await Task.Delay(250);
                return new { ok = true, key };
            }
            case "set-tab":
            {
                var tab = body["tab"]?.GetValue<string>() ?? "PLAY";
                var cat = body["category"]?.GetValue<string>();
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.SetLobbyTab(tab);
                    if (!string.IsNullOrWhiteSpace(cat)) vm.SetLockerCategory(cat);
                });
                await Task.Delay(250);
                return new { ok = true, tab = vm.ActiveLobbyTab, category = vm.ActiveLockerCategory };
            }
            case "open-picker":
            {
                var mode = body["mode"]?.GetValue<string>() ?? "Outfit";
                await TaskService.RunDispatcherAsync(() => vm.OpenLockerPicker(mode));
                await Task.Delay(250);
                return new { ok = true, mode, count = vm.LockerPickerResults.Count, first = vm.LockerPickerResults.FirstOrDefault()?.Id };
            }
            case "close-picker":
                await TaskService.RunDispatcherAsync(vm.CloseLockerPicker);
                return new { ok = true };
            case "reload-shaders":
            {
                var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.Context?.EnqueueCommand(() =>
                {
                    var msg = ShaderProgram.ReloadAllProgramsFromDisk(out var okCount, out var failCount);
                    tcs.TrySetResult(new { ok = failCount == 0, okCount, failCount, summary = msg });
                });
                return await tcs.Task;
            }
            case "clear-ram":
                await TaskService.RunDispatcherAsync(vm.UnloadSceneAndFreeRam);
                return new { ok = true };
            case "inspect-select":
            {
                var px = body["x"]?.GetValue<float?>();
                var py = body["y"]?.GetValue<float?>();
                var nameMatch = body["name"]?.GetValue<string>();
                var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableObjectInspect = true;
                    Scene.CurrentRenderSettings.ObjectInspectMode = true;
                });
                vm.Context?.EnqueueCommand(() =>
                {
                    var ms = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                    var cam = vm.Scene?.ActiveCamera;
                    if (ms is null || cam is null) { tcs.TrySetResult(new { ok = false, error = "No MeshRenderSystem/Camera" }); return; }
                    string? info = null;
                    if (!string.IsNullOrWhiteSpace(nameMatch))
                        info = ms.SelectByNameContains(nameMatch);
                    else if (px is { } x && py is { } y)
                        info = ms.SelectAtPixel(cam, x, y, Math.Max(vm.Context.ClientSize.X, 1), Math.Max(vm.Context.ClientSize.Y, 1));
                    tcs.TrySetResult(new { ok = info is not null, index = ms.SelectedInspectEntryIndex, info });
                });
                await Task.Delay(150);
                return await tcs.Task;
            }
            case "drag-selected":
            {
                var dx = body["dx"]?.GetValue<float>() ?? 0f;
                var dy = body["dy"]?.GetValue<float>() ?? 0f;
                var dz = body["dz"]?.GetValue<float>() ?? 0f;
                var dyaw = body["dyaw"]?.GetValue<float>() ?? 0f;
                var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.Context?.EnqueueCommand(() =>
                {
                    var ms = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                    if (ms is null) { tcs.TrySetResult(new { ok = false }); return; }
                    var moved = ms.TryDragSelectedObject(new OpenTK.Mathematics.Vector3(dx, dy, dz), dyaw);
                    var info = ms.SelectedInspectEntryIndex >= 0 ? ms.FormatInspectInfo(ms.SelectedInspectEntryIndex) : null;
                    tcs.TrySetResult(new { ok = moved, index = ms.SelectedInspectEntryIndex, info });
                });
                await Task.Delay(150);
                return await tcs.Task;
            }
            case "hide-selected":
            {
                var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.Context?.EnqueueCommand(() =>
                {
                    var ms = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                    if (ms is null) { tcs.TrySetResult(new { ok = false }); return; }
                    var msg = ms.HideEntryObject(ms.SelectedInspectEntryIndex);
                    tcs.TrySetResult(new { ok = true, msg, hiddenCount = ms.HiddenComponentCount });
                });
                await Task.Delay(150);
                return await tcs.Task;
            }
            case "restore-hidden":
            {
                var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.Context?.EnqueueCommand(() =>
                {
                    var ms = vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
                    if (ms is null) { tcs.TrySetResult(new { ok = false }); return; }
                    var msg = ms.RestoreAllHiddenObjects();
                    tcs.TrySetResult(new { ok = true, msg, hiddenCount = ms.HiddenComponentCount });
                });
                await Task.Delay(150);
                return await tcs.Task;
            }
            case "clear-inspect":
            {
                vm.Context?.EnqueueCommand(() =>
                {
                    vm.Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>()?.ClearInspectSelection();
                });
                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.EnableObjectInspect = false;
                    Scene.CurrentRenderSettings.ObjectInspectMode = false;
                });
                return new { ok = true };
            }
            default:
                return new { ok = false, error = $"Unknown action: {action}" };
        }
    }

    private static void ApplySetting(ModelPreviewWindowModel vm, string key, JsonNode? val)
    {
        if (val is null) return;
        switch (key.ToLowerInvariant())
        {
            case "showlobbyui": vm.ShowLobbyUi = val.GetValue<bool>(); break;
            case "showgpustats": vm.ShowGpuStats = val.GetValue<bool>(); break;
            case "gpustatslevel":
                vm.GpuStatsLevel = val.GetValue<int>();
                vm.ShowGpuStats = vm.GpuStatsLevel > 0;
                break;
            case "lightintensity": vm.LightIntensity = val.GetValue<float>(); break;
            case "skinsoftness": vm.SkinSoftness = val.GetValue<float>(); break;
            case "dynamicbonesstrength": vm.DynamicBonesStrength = val.GetValue<float>(); break;
            case "enabledynamicbones": vm.EnableDynamicBones = val.GetValue<bool>(); break;
            case "enablecharactergloss": vm.EnableCharacterGloss = val.GetValue<bool>(); break;
            case "enableshadows": vm.EnableShadows = val.GetValue<bool>(); break;
            case "enableambientocclusion": vm.EnableAmbientOcclusion = val.GetValue<bool>(); break;
            case "legacylightingandpostprocess": vm.LegacyLightingAndPostProcess = val.GetValue<bool>(); break;
            case "limitbackgroundfps": vm.LimitBackgroundFps = val.GetValue<bool>(); break;
            case "usetextures": vm.UseTextures = val.GetValue<bool>(); break;
            case "viewmode":
            {
                var vmName = val.GetValue<string>();
                if (Enum.TryParse<ERenderViewMode>(vmName, ignoreCase: true, out var parsed))
                {
                    vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == parsed) ?? vm.ViewModes[0];
                    Scene.CurrentRenderSettings.ViewMode = parsed;
                }
                break;
            }
            default:
                throw new ArgumentException($"Unsupported setting key: {key}");
        }
    }

    private static int ParseInt(string? raw, int fallback) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static async Task WriteJsonAsync(HttpListenerResponse res, int code, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, _jsonOpts));
        res.StatusCode = code;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
    }
}
