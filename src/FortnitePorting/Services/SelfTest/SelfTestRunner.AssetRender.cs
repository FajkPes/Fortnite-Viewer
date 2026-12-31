using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Textures;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.WindowModels;
using FortnitePorting.Windows;
using OpenTK.Mathematics;
using Serilog;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private static ERenderViewMode ParseViewModeName(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "lit" => ERenderViewMode.Lit,
        "unlit" or "albedo" => ERenderViewMode.Unlit,
        "normals" or "normal" => ERenderViewMode.Normals,
        "wireframe" or "wire" => ERenderViewMode.Wireframe,
        "overdraw" => ERenderViewMode.Overdraw,
        "lod" or "loddebug" => ERenderViewMode.LodDebug,
        "mipmap" or "mipmaps" or "mipmapdebug" => ERenderViewMode.MipmapDebug,
        "wpo" or "wpodebug" => ERenderViewMode.WpoDebug,
        "vfx" or "vfxdebug" => ERenderViewMode.VfxDebug,
        "density" or "densitydebug" => ERenderViewMode.DensityDebug,
        "lights" or "cameras" or "lightscameras" => ERenderViewMode.LightsCameras,
        "collisions" or "collision" => ERenderViewMode.Collisions,
        _ => ERenderViewMode.Lit
    };

    private static async Task RunAssetRenderAsync(string? mapFilter, string? assetFilter, string? posFilter, string? viewsFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "asset_render");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void RLog(string msg) { sb.AppendLine(msg); Log.Information("[ASSET_RENDER] {Msg}", msg); }

        try
        {
            await EnsureLatestInstalledProfileAsync(RLog);
            var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized.");
            var viewList = (string.IsNullOrWhiteSpace(viewsFilter) ? "Lit,Unlit" : viewsFilter!)
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(v => (Label: v, Mode: ParseViewModeName(v)))
                .ToList();
            if (viewList.Count == 0) viewList.Add(("Lit", ERenderViewMode.Lit));

            // Mode 2: World coordinate snapshot (fast local cell stream, maxCells=35)
            if (!string.IsNullOrWhiteSpace(posFilter))
            {
                var parts = posFilter.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3
                    || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var cx)
                    || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var cy)
                    || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var cz))
                    throw new ArgumentException($"Invalid --pos='{posFilter}'. Expected 'x,y,z[,yaw,pitch]'.");
                var yaw = parts.Length >= 4 && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var yv) ? yv : 0.0;
                var pitch = parts.Length >= 5 && double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var pv) ? pv : -15.0;

                await MapVM.Initialize();
                for (var i = 0; i < 80 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++) await Task.Delay(250);
                var wanted = string.IsNullOrWhiteSpace(mapFilter) ? "Vega_Terrain" : mapFilter!;
                var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                                                               || m.MapInfo.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                                ?? throw new InvalidOperationException($"Map '{wanted}' not found.");
                await TaskService.RunDispatcherAsync(() => MapVM.SelectedMap = targetMap);
                for (var i = 0; i < 160 && (MapVM.IsLoading || !targetMap.DataLoaded); i++) await Task.Delay(250);

                var cam = new TestCameraSpec { Id = "pos_snap", Map = targetMap.MapInfo.Name, X = cx, Y = cy, Z = cz, Yaw = yaw, Pitch = pitch, UseTextures = true, ShowWater = true };
                var (vm, _, loadMs, ramMb) = await StreamMapCellsForTestAsync(targetMap, [cam], RLog, maxCells: 35, includeHlodCompleteness: true);
                RLog($"WORLD_SNAP_LOADED: {loadMs}ms | RAM={ramMb}MB | Meshes={vm.MeshCount}");

                var fogArg = Environment.GetCommandLineArgs()
                    .FirstOrDefault(a => a.StartsWith("--fog=", StringComparison.OrdinalIgnoreCase))
                    ?.Substring("--fog=".Length).Trim();
                float? fogOverride = float.TryParse(fogArg, NumberStyles.Float, CultureInfo.InvariantCulture, out var fv) ? fv : null;
                var tagArg = Environment.GetCommandLineArgs()
                    .FirstOrDefault(a => a.StartsWith("--tag=", StringComparison.OrdinalIgnoreCase))
                    ?.Substring("--tag=".Length).Trim();
                var tagSuffix = string.IsNullOrWhiteSpace(tagArg) ? string.Empty : $"_{tagArg}";

                foreach (var (lbl, mode) in viewList)
                {
                    var forceVfx = Environment.GetCommandLineArgs().Any(a => a.Equals("--vfx", StringComparison.OrdinalIgnoreCase));
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        vm.SelectedViewMode = vm.ViewModes.FirstOrDefault(v => v.Mode == mode) ?? vm.ViewModes[0];
                        Scene.CurrentRenderSettings.ViewMode = mode;
                        vm.UseTextures = true; Scene.CurrentRenderSettings.UseTextures = true;
                        if (fogOverride.HasValue)
                        {
                            vm.FogStrength = fogOverride.Value;
                            Scene.CurrentRenderSettings.FogStrength = fogOverride.Value;
                        }
                        if (forceVfx)
                        {
                            vm.ShowVfxParticles = true;
                            Scene.CurrentRenderSettings.ShowVfxParticles = true;
                        }
                        vm.LimitBackgroundFps = false;
                    });
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } activeCam)
                            ApplyCameraPose(activeCam, cx, cy, cz, yaw, pitch);
                    });
                    await Task.Delay(700);
                    var (rgba, w, h) = await vm.Context!.CaptureFramebufferAsync();
                    var safe = $"world_{wanted}{tagSuffix}_{lbl.ToLowerInvariant()}.jpg";
                    SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, safe), 92);
                    var msDiag = vm.Scene?.ActorManager.GetSystem<MeshRenderSystem>();
                    var diagTail = msDiag is not null
                        ? $" | Fog={Scene.CurrentRenderSettings.FogStrength:0.00} | Decals={msDiag.LastDecalCount} (DC={msDiag.LastDecalDrawCalls}) | VfxEmitters={msDiag.LastVfxEmitterCount} Particles={msDiag.LastVfxParticleCount} (DC={msDiag.LastVfxDrawCalls})"
                        : string.Empty;
                    RLog($"SHOT[{safe}] {w}x{h}{diagTail}");
                    if (msDiag is not null && vm.Scene?.ActiveCamera is { } diagCam)
                        RLog($"DECAL_SUMMARY: {msDiag.Decals.BuildDiagnosticSummary(diagCam.WorldPosition)}");
                }

                // Center-pixel inspect probe
                var probeTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.Context?.EnqueueCommand(() =>
                {
                    var mrs = vm.Scene?.ActorManager.GetSystem<MeshRenderSystem>();
                    var c = vm.Scene?.ActiveCamera;
                    if (mrs is null || c is null) { probeTcs.TrySetResult("NO_MRS"); return; }
                    ApplyCameraPose(c, cx, cy, cz, yaw, pitch);
                    var vw = Math.Max(Scene.ActiveSceneFramebuffer?.Width ?? 1280, 1);
                    var vh = Math.Max(Scene.ActiveSceneFramebuffer?.Height ?? 720, 1);
                    var hit = mrs.SelectAtPixel(c, vw * 0.5f, vh * 0.5f, vw, vh);
                    var probe = mrs.SelectedInspectEntryIndex >= 0 ? mrs.FormatInspectProbe(mrs.SelectedInspectEntryIndex, true) : "NO_HIT";
                    probeTcs.TrySetResult($"CENTER_HIT: {hit ?? "null"}\n{probe}");
                });
                RLog(await probeTcs.Task);
                AtomicWriteText(Path.Combine(scopeDir, "asset_render.txt"), sb.ToString());
                Environment.Exit(0);
                return;
            }

            // Mode 1: Standalone asset render mode
            var tokens = (assetFilter ?? string.Empty)
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (tokens.Length == 0)
                throw new ArgumentException("Specify --asset=<csv> or --pos=<x,y,z[,yaw,pitch]>.");

            ModelPreviewWindow? win = null;
            await TaskService.RunDispatcherAsync(() =>
            {
                win = new ModelPreviewWindow();
                if (IsMaximizeFlag)
                {
                    win.WindowState = Avalonia.Controls.WindowState.Maximized;
                    win.WindowModel.IsInspectorOpen = false;
                }
                win.Show();
                win.WindowModel.InitializeContext();
            });
            var standVm = win!.WindowModel;
            for (var i = 0; i < 60 && standVm.Context is null; i++) await Task.Delay(100);
            await Task.Delay(IsMaximizeFlag ? 500 : 300);

            foreach (var token in tokens)
            {
                // Prefer exact .umap level match first, then exact .uasset, then non-JIDO_ contains!
                var key = provider.Files.Keys.FirstOrDefault(k =>
                              k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)
                              && Path.GetFileNameWithoutExtension(k).Equals(token, StringComparison.OrdinalIgnoreCase))
                          ?? provider.Files.Keys.FirstOrDefault(k =>
                              k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                              && Path.GetFileNameWithoutExtension(k).Equals(token, StringComparison.OrdinalIgnoreCase))
                          ?? provider.Files.Keys.FirstOrDefault(k =>
                              k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)
                              && !k.Contains("_Generated_", StringComparison.OrdinalIgnoreCase)
                              && !k.Contains("HLOD", StringComparison.OrdinalIgnoreCase)
                              && Path.GetFileNameWithoutExtension(k).Contains(token, StringComparison.OrdinalIgnoreCase))
                          ?? provider.Files.Keys.FirstOrDefault(k =>
                              k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                              && !Path.GetFileNameWithoutExtension(k).StartsWith("JIDO_", StringComparison.OrdinalIgnoreCase)
                              && Path.GetFileNameWithoutExtension(k).Contains(token, StringComparison.OrdinalIgnoreCase))
                          ?? provider.Files.Keys.FirstOrDefault(k =>
                              k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                              && Path.GetFileNameWithoutExtension(k).Contains(token, StringComparison.OrdinalIgnoreCase));
                if (key is null)
                {
                    RLog($"ASSET_NOT_FOUND: '{token}'");
                    continue;
                }

                var isMapPkg = key.EndsWith(".umap", StringComparison.OrdinalIgnoreCase);
                var pkgPath = key[..^Path.GetExtension(key).Length];
                RLog($"\n=== RENDERING '{token}' -> '{pkgPath}' ===");
                var pkg = await provider.LoadPackageAsync(pkgPath);
                var exports = pkg?.GetExports().ToList() ?? [];
                UObject? targetObj = isMapPkg
                    ? exports.FirstOrDefault(e => e.ExportType.Equals("Level", StringComparison.OrdinalIgnoreCase) || e.Name.Equals("PersistentLevel", StringComparison.OrdinalIgnoreCase))
                      ?? exports.FirstOrDefault(e => e is global::CUE4Parse.UE4.Objects.Engine.ULevel)
                    : exports.FirstOrDefault(e => e is UStaticMesh or USkeletalMesh or UTexture2D or UMaterialInterface)
                      ?? exports.FirstOrDefault(e => e.ExportType.Equals("NiagaraSystem", StringComparison.OrdinalIgnoreCase))
                      ?? exports.FirstOrDefault(e => e.ExportType.Equals("NiagaraEmitter", StringComparison.OrdinalIgnoreCase))
                      ?? exports.FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase))
                      ?? exports.FirstOrDefault(e => e.ExportType.Contains("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase))
                      ?? exports.FirstOrDefault();
                if (targetObj is null)
                {
                    RLog($"  NO_LOADABLE_EXPORT in '{pkgPath}'");
                    continue;
                }

                var safeToken = string.Concat(token.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));

                // Direct texture export preview (no empty 3D grid!)
                if (targetObj is UTexture2D texObj)
                {
                    var dec = texObj.Decode(1024, new CUE4Parse_Conversion.Options.ExportOptions());
                    if (dec is not null)
                    {
                        using var skBmp = dec.ToSkBitmap();
                        using var img = SkiaSharp.SKImage.FromBitmap(skBmp);
                        using var enc = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                        var shotName = $"{safeToken}_lit.jpg";
                        File.WriteAllBytes(Path.Combine(scopeDir, shotName), enc.ToArray());
                        RLog($"  SHOT[{shotName}] {skBmp.Width}x{skBmp.Height} (UTexture2D direct)");
                        // Also dump alpha-channel visualization & non-zero alpha bounds for cutout/flipbook atlases
                        var aw = skBmp.Width;
                        var ah = skBmp.Height;
                        var aPx = skBmp.Bytes;
                        var bpp = skBmp.BytesPerPixel;
                        if (bpp == 4)
                        {
                            var aBytes = new byte[aw * ah * 4];
                            var hasVaryingAlpha = false;
                            int minA = 255, maxA = 0, nzCount = 0;
                            for (var i = 0; i < aw * ah; i++)
                            {
                                var a = aPx[i * 4 + 3];
                                if (a < minA) minA = a;
                                if (a > maxA) maxA = a;
                                if (a > 16) nzCount++;
                                aBytes[i * 4] = a; aBytes[i * 4 + 1] = a; aBytes[i * 4 + 2] = a; aBytes[i * 4 + 3] = 255;
                            }
                            hasVaryingAlpha = maxA - minA > 10;
                            RLog($"  ALPHA[{safeToken}] min={minA} max={maxA} nzPct={nzCount * 100.0 / Math.Max(1, aw * ah):0.00}%");
                            if (hasVaryingAlpha)
                            {
                                var aInfo = new SkiaSharp.SKImageInfo(aw, ah, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
                                using var aBmp = new SkiaSharp.SKBitmap(aInfo);
                                System.Runtime.InteropServices.Marshal.Copy(aBytes, 0, aBmp.GetPixels(), aBytes.Length);
                                using var aImg = SkiaSharp.SKImage.FromBitmap(aBmp);
                                using var aEnc = aImg.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                                File.WriteAllBytes(Path.Combine(scopeDir, $"{safeToken}_alpha.jpg"), aEnc.ToArray());
                            }
                        }
                    }
                    continue;
                }

                // Route outfits, backblings, pickaxes, gliders, sidekicks, kicks, vehicles & weapons through FortnitePorting's real ExportSession!
                // BlueprintGeneratedClass & SimpleConstructionScript go through the unified BlueprintActor scene loader (preserves OverrideMaterials & SCS transforms!).
                var isBpScene = targetObj.ExportType.Contains("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase)
                                || targetObj.ExportType.Equals("SimpleConstructionScript", StringComparison.OrdinalIgnoreCase);
                var isNiagaraScene = targetObj.ExportType.Contains("NiagaraSystem", StringComparison.OrdinalIgnoreCase)
                                     || targetObj.ExportType.Contains("NiagaraEmitter", StringComparison.OrdinalIgnoreCase);
                var exportType = Exporter.DetermineExportType(targetObj);
                var useExportPipeline = !isBpScene
                    && !isNiagaraScene
                    && exportType is not (EExportType.None or EExportType.World or EExportType.Texture or EExportType.Material or EExportType.MaterialInstance or EExportType.Sound or EExportType.Animation)
                    && targetObj is not (UStaticMesh or USkeletalMesh);

                if (useExportPipeline)
                {
                    RLog($"  EXPORT_PIPELINE: ExportType={exportType} for '{targetObj.Name}' ({targetObj.ExportType})");
                    var meta = AppSettings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
                    var session = Exporter.CreateViewerSession(meta);
                    var expData = await session.RunAsync(() => [session.CreateExport(targetObj.Name, targetObj, exportType, [], null)]);
                    var meshExports = expData.Exports.OfType<MeshExport>().ToArray();
                    if (meshExports.Length > 0)
                    {
                        standVm.LoadExports(meshExports);
                    }
                    else
                    {
                        var texExp = expData.Exports.OfType<TextureExport>().FirstOrDefault();
                        if (texExp?.SourceAsset is UTexture2D expTex)
                        {
                            var dec = expTex.Decode(1024, new CUE4Parse_Conversion.Options.ExportOptions());
                            if (dec is not null)
                            {
                                using var skBmp = dec.ToSkBitmap();
                                using var img = SkiaSharp.SKImage.FromBitmap(skBmp);
                                using var enc = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                                var shotName = $"{safeToken}_lit.jpg";
                                File.WriteAllBytes(Path.Combine(scopeDir, shotName), enc.ToArray());
                                RLog($"  SHOT[{shotName}] {skBmp.Width}x{skBmp.Height} (Exported Texture2D)");
                            }
                        }
                        else
                        {
                            RLog($"  NO_MESH_EXPORT: got {string.Join(", ", expData.Exports.Select(x => x.GetType().Name))}");
                        }
                        continue;
                    }
                }
                else
                {
                    // Optional --char=<id> and --sidekick=<id> [--sidekick-style=<name>] via shared LobbyCosmeticHelper!
                    MeshExport[]? extraExports = null;
                    MeshExport[]? companionExports = null;
                    global::CUE4Parse.UE4.Assets.Exports.Animation.UAnimationAsset? companionAnim = null;
                    if (isBpScene && !string.IsNullOrWhiteSpace(CharFilter))
                    {
                        var (cObj, cEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(Exporter, AppSettings, provider, CharFilter!, EExportType.Outfit);
                        extraExports = cEx;
                        RLog($"  LOBBY_CHARACTER_READY: '{cObj?.Name ?? "none"}' -> {extraExports?.Length ?? 0} MeshExport(s) anim='{extraExports?.FirstOrDefault()?.Animation?.SourceAnimation?.Name ?? "null"}'");
                    }
                    if (isBpScene && !string.IsNullOrWhiteSpace(SidekickFilter))
                    {
                        var (sObj, sEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(
                            Exporter, AppSettings, provider, SidekickFilter!, EExportType.SideKick, SidekickStyleFilter);
                        companionExports = sEx;
                        companionAnim = await LobbyCosmeticHelper.LoadCompanionPoseAsync(provider, SidekickFilter!);
                        RLog($"  LOBBY_SIDEKICK_READY: '{sObj?.Name ?? "none"}' style='{SidekickStyleFilter ?? "default"}' -> {companionExports?.Length ?? 0} MeshExport(s), anim='{companionAnim?.Name ?? "null"}'");
                    }
                    var stageOffset = FortnitePorting.Rendering.Actors.BlueprintActor.GetLobbyCharacterStageOffset(token);
                    var compOffset = FortnitePorting.Rendering.Actors.BlueprintActor.GetLobbyCompanionStageOffset(token);
                    standVm.LoadScene(
                        [targetObj],
                        extraExports: extraExports,
                        extraExportsOffset: stageOffset,
                        companionExports: companionExports,
                        companionOffset: compOffset,
                        companionYawDeg: FortnitePorting.Rendering.Actors.BlueprintActor.Winterfest4410Stage.CompanionYawDeg,
                        companionAnimation: companionAnim);
                }

                for (var wi = 0; wi < 120 && standVm.IsLoading; wi++)
                    await Task.Delay(100);
                await Task.Delay(700);

                var boundsTcs = new TaskCompletionSource<(Vector3 Center, float Radius)>(TaskCreationOptions.RunContinuationsAsynchronously);
                standVm.Context?.EnqueueCommand(() =>
                {
                    var mrs = standVm.Scene?.ActorManager.GetSystem<MeshRenderSystem>();
                    boundsTcs.TrySetResult(mrs is not null ? mrs.GetWorldBounds() : (Vector3.Zero, 4f));
                });
                var (center, rad) = await boundsTcs.Task;
                // For .umap levels AND Blueprint lobby scenes (e.g. BP_Season4410Lobby), dump Blueprint summary & frame around median actor cluster!
                if (isBpScene && standVm.PreviewRoot is not null)
                {
                    foreach (var ch in standVm.PreviewRoot.Children.OfType<FortnitePorting.Rendering.Actors.BlueprintActor>())
                    {
                        RLog($"  BLUEPRINT_ACTOR '{ch.Name}': {ch.LoadedMeshCount} meshes ({ch.SummaryLines.Count} components)");
                        foreach (var line in ch.SummaryLines.Take(60))
                            RLog(line);
                    }
                }
                if ((isMapPkg || isBpScene) && standVm.PreviewRoot is not null)
                {
                    var pts = CollectAllSceneActors(standVm.PreviewRoot)
                        .Select(a => a.RootComponent is { } rc ? rc.WorldPosition : Vector3.Zero)
                        .Where(p => p.LengthSquared > 0.01f)
                        .ToList();
                    if (pts.Count >= 5)
                    {
                        static float Pct(List<float> v, float q)
                        {
                            v.Sort();
                            return v[Math.Clamp((int)(v.Count * q), 0, v.Count - 1)];
                        }
                        var mx = Pct(pts.Select(p => p.X).ToList(), 0.5f);
                        var my = Pct(pts.Select(p => p.Y).ToList(), 0.5f);
                        var mz = Pct(pts.Select(p => p.Z).ToList(), 0.5f);
                        var med = new Vector3(mx, my, mz);
                        var dists = pts.Select(p => (p - med).Length).ToList();
                        var p75 = Pct(dists, 0.75f);
                        center = med;
                        rad = Math.Clamp(p75 * 1.15f, 4f, 65f);
                        RLog($"  MAP_CLUSTER_FRAME: actors={pts.Count} Median=({center.X:0.0},{center.Y:0.0},{center.Z:0.0}) P75={p75:0.0}m -> FrameR={rad:0.0}m");
                    }
                }
                rad = Math.Clamp(rad, 0.7f, 350.0f);
                RLog($"  TYPE={targetObj.ExportType} NAME='{targetObj.Name}' BoundsCenter=({center.X:0.0},{center.Y:0.0},{center.Z:0.0}) R={rad:0.0}m");

                // Dump resolved material summary (static AND skeletal meshes so characters/sidekicks are inspectable!)
                if (standVm.PreviewRoot is not null)
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var a in CollectAllSceneActors(standVm.PreviewRoot))
                    {
                        foreach (var c in a.Components)
                        {
                            if (c is not MeshComponent mc) continue;
                            if (mc.Renderer is SkeletalMeshRenderer fSk)
                            {
                                if (fSk.Pose.FacialEvaluator is { } fe)
                                    RLog($"  FACIAL_EVAL: '{a.Name}' poses={fe.PoseCount} blinks={fe.HasBlinkPoses}");
                                if (fSk.Pose.DynamicBones.DynamicBoneCount > 0)
                                    RLog($"  DYN_BONES: '{a.Name}' count={fSk.Pose.DynamicBones.DynamicBoneCount} groundOff={fSk.Pose.LastGroundOffsetMeters:0.000}m seq='{fSk.Pose.Sequence?.Name ?? "null"}' play={fSk.Pose.IsPlaying} t={fSk.Pose.Time:0.00} secs={fSk.Pose.MontageSections.Count} diag='{FortnitePorting.Rendering.Animation.Pose.SkeletalPoseEvaluator.LastMontageDiag ?? "none"}' lastErr='{SkeletalMeshRenderer.LastAnimPlayError ?? "none"}'");
                            }
                            IEnumerable<FortnitePorting.Rendering.Materials.Material?>? mats = mc.Renderer switch
                            {
                                StaticMeshRenderer smr => smr.Materials,
                                SkeletalMeshRenderer skr => skr.Materials,
                                _ => null
                            };
                            if (mats is null) continue;
                            var kind = mc.Renderer is SkeletalMeshRenderer ? "SKEL" : "SM";
                            foreach (var m in mats)
                            {
                                if (m is null || !seen.Add($"{kind}|{m.SourceName}|{m.DiffuseTexName}")) continue;
                                RLog($"  MAT[{kind}]: '{m.SourceName}' (Base={m.BaseMaterialName}) Diff='{m.DiffuseTexName}'({m.Diffuse[0]?.Width}x{m.Diffuse[0]?.Height}) SM={m.ShadingModelId} CC={m.ClearCoatWeight:0.00} Tint=({m.BaseColorTint.X:0.00},{m.BaseColorTint.Y:0.00},{m.BaseColorTint.Z:0.00}) Skin=({m.SkinColor.X:0.00},{m.SkinColor.Y:0.00},{m.SkinColor.Z:0.00},{m.SkinColor.W:0.00}) MM={m.MaterialMask is not null} Masked={m.IsMasked} TwoSided={m.IsTwoSided} Trans={m.IsTranslucent} Wpo={m.CanUseTreeWpo}");
                            }
                        }
                    }
                }

                // Frame characters nicely; Blueprint lobby scenes already have exact lobby camera applied inside LoadScene!
                var hasLobbyChar = isBpScene && !string.IsNullOrWhiteSpace(CharFilter);
                var isChar = useExportPipeline && exportType is EExportType.Outfit or EExportType.CharacterPart or EExportType.SideKick;
                var skipPoseOverride = hasLobbyChar;
                var camDist = isChar ? rad * 2.05f : hasLobbyChar ? (rad < 10f ? 2.65f : Math.Clamp(rad * 1.15f, 8.5f, 16f)) : isBpScene ? rad * 1.95f : rad * 2.15f;
                var camPos = isChar
                    ? center + new Vector3(camDist * 0.28f, camDist * 0.14f, camDist * 0.96f)
                    : hasLobbyChar
                        ? (rad < 10f ? new Vector3(-0.22f, 1.24f, camDist) : new Vector3(0.18f, 1.38f, camDist))
                        : isBpScene
                            ? center + new Vector3(camDist * 0.10f, camDist * 0.22f, camDist * 0.97f)
                            : center + new Vector3(camDist * 0.72f, camDist * 0.36f, camDist * 0.72f);
                if (hasLobbyChar)
                    center = rad < 10f ? new Vector3(-0.18f, 1.08f, -1.35f) : new Vector3(0f, 1.05f, -0.4f);
                var dir = Vector3.Normalize(center - camPos);
                var yaw = MathF.Atan2(dir.Z, dir.X) * (180f / MathF.PI);
                var pitch = MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)) * (180f / MathF.PI);

                foreach (var (lbl, mode) in viewList)
                {
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        standVm.SelectedViewMode = standVm.ViewModes.FirstOrDefault(v => v.Mode == mode) ?? standVm.ViewModes[0];
                        Scene.CurrentRenderSettings.ViewMode = mode;
                        standVm.UseTextures = true; Scene.CurrentRenderSettings.UseTextures = true;
                        if (IsNoShadowsFlag) { standVm.EnableShadows = false; Scene.CurrentRenderSettings.EnableShadows = false; }
                        if (IsNoAoFlag) { standVm.EnableAmbientOcclusion = false; Scene.CurrentRenderSettings.EnableAmbientOcclusion = false; }
                        standVm.LimitBackgroundFps = false;
                    });
                    if (!skipPoseOverride)
                    {
                        standVm.Context?.EnqueueCommand(() =>
                        {
                            if (standVm.Scene?.ActiveCamera is { } c)
                                ApplyCameraPose(c, camPos.X, camPos.Y, camPos.Z, yaw, pitch);
                        });
                    }
                    if (IsShowLobbyUiFlag && isBpScene)
                    {
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            standVm.SetLobbyUiContext(token, CharFilter, SidekickFilter, SidekickStyleFilter);
                            standVm.ShowLobbyUi = true;
                        });
                    }
                    await Task.Delay(500);
                    var (rgba, w, h) = ResFilter is { } rf
                        ? await standVm.Context!.CaptureOffscreenAsync(rf.Width, rf.Height)
                        : await standVm.Context!.CaptureFramebufferAsync();
                    var shotName = $"{safeToken}_{lbl.ToLowerInvariant()}.jpg";
                    SaveRgbaJpg(rgba, w, h, Path.Combine(scopeDir, shotName), 95);
                    RLog($"  SHOT[{shotName}] {w}x{h}");

                    // Optional --extra-angles: back & low-front close-ups to verify cast/self shadow continuity
                    if (Environment.GetCommandLineArgs().Any(a => a.Equals("--extra-angles", StringComparison.OrdinalIgnoreCase))
                        && isChar && mode == ERenderViewMode.Lit)
                    {
                        var angles = new (string Suf, Vector3 Pos, Vector3 Tgt, float Fov)[]
                        {
                            ("back", center + new Vector3(-0.35f, 0.35f, -1.65f), center + new Vector3(0f, 0.05f, 0f), 46f),
                            ("lowfront", center + new Vector3(-0.30f, 0.05f, 0.92f), center + new Vector3(0f, 0.30f, 0f), 44f),
                        };
                        foreach (var (suf, ap, at, afov) in angles)
                        {
                            var ad = Vector3.Normalize(at - ap);
                            var ay = MathF.Atan2(ad.Z, ad.X) * (180f / MathF.PI);
                            var apitch = MathF.Asin(Math.Clamp(ad.Y, -0.99f, 0.99f)) * (180f / MathF.PI);
                            standVm.Context?.EnqueueCommand(() =>
                            {
                                if (standVm.Scene?.ActiveCamera is { } ac)
                                {
                                    ac.FieldOfView = afov;
                                    ApplyCameraPose(ac, ap.X, ap.Y, ap.Z, ay, apitch);
                                }
                            });
                            await Task.Delay(420);
                            var (aRgba, aw, ah) = await standVm.Context!.CaptureFramebufferAsync();
                            var aName = $"{safeToken}_{suf}.jpg";
                            SaveRgbaJpg(aRgba, aw, ah, Path.Combine(scopeDir, aName), 95);
                            RLog($"  SHOT[{aName}] {aw}x{ah}");
                        }
                    }

                    if (IsShowLobbyUiFlag && isBpScene && mode == ERenderViewMode.Lit)
                    {
                        await Task.Delay(2500);
                        await SaveLobbyUiCompositeAsync(win!, standVm, rgba, w, h, Path.Combine(scopeDir, $"{safeToken}_ui_play.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_play.jpg] {w}x{h} (GL + crisp HiDPI PLAY overlay)");

                        await TaskService.RunDispatcherAsync(() => standVm.ActiveLobbyTab = "LOCKER");
                        await Task.Delay(650);
                        var (lRgba, lw, lh) = await standVm.Context!.CaptureFramebufferAsync();
                        await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_locker.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_locker.jpg] {lw}x{lh} (GL + crisp HiDPI LOCKER overlay)");
                        await TaskService.RunDispatcherAsync(() => standVm.SetLockerCategoryCommand.Execute("EMOTES"));
                        await Task.Delay(300);
                        await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_emotes.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_emotes.jpg] {lw}x{lh} (EMOTES wheel editor)");
                        await TaskService.RunDispatcherAsync(() => standVm.SetLockerCategoryCommand.Execute("VEHICLES"));
                        await Task.Delay(220);
                        await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_cars.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_cars.jpg] {lw}x{lh} (SPORTS CAR 5-slot page)");
                        await TaskService.RunDispatcherAsync(() => standVm.SetLockerCategoryCommand.Execute("WRAPS"));
                        await Task.Delay(200);
                        await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_wraps.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_wraps.jpg] {lw}x{lh} (WRAPS page)");
                        await TaskService.RunDispatcherAsync(() => standVm.SetLockerCategoryCommand.Execute("INSTRUMENTS"));
                        await Task.Delay(200);
                        await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_instruments.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_instruments.jpg] {lw}x{lh} (INSTRUMENTS page)");
                        await TaskService.RunDispatcherAsync(() => { standVm.SetLockerCategoryCommand.Execute("CHARACTER"); standVm.OpenStylePickerCommand.Execute("outfit"); });
                        await Task.Delay(550);
                        await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_styles.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_styles.jpg] {lw}x{lh} (Visual Style Picker)");
                        var styleAutoClosed = false;
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            standVm.SetLockerCategoryCommand.Execute("EMOTES");
                            styleAutoClosed = !standVm.IsStylePickerOpen;
                            standVm.OpenLockerPickerCommand.Execute("Emote");
                        });
                        await Task.Delay(750);
                        await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_emote_picker.jpg"));
                        RLog($"  STYLE_AUTOCLOSE_OK={styleAutoClosed} | SHOT[{safeToken}_ui_emote_picker.jpg] {lw}x{lh} (clean emote picker w/ icons)");
                        await TaskService.RunDispatcherAsync(() => { standVm.CloseLockerPickerCommand.Execute(null); standVm.SetLockerCategoryCommand.Execute("CHARACTER"); standVm.OpenLockerPickerCommand.Execute("Outfit"); });
                        await Task.Delay(650);
                        await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_picker.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_picker.jpg] {lw}x{lh} (3-col icon-tile picker)");
                        await TaskService.RunDispatcherAsync(() => standVm.CloseLockerPickerCommand.Execute(null));
                        foreach (var extraTab in new[] { "SEASON", "SHOP", "PASSES", "CREW", "QUESTS" })
                        {
                            await TaskService.RunDispatcherAsync(() => standVm.ActiveLobbyTab = extraTab);
                            await Task.Delay(260);
                            await SaveLobbyUiCompositeAsync(win!, standVm, lRgba, lw, lh, Path.Combine(scopeDir, $"{safeToken}_ui_{extraTab.ToLowerInvariant()}.jpg"));
                            RLog($"  SHOT[{safeToken}_ui_{extraTab.ToLowerInvariant()}.jpg] {lw}x{lh}");
                        }
                        await TaskService.RunDispatcherAsync(() => { standVm.ActiveLobbyTab = "PLAY"; standVm.ToggleEmoteWheelCommand.Execute(null); });
                        await Task.Delay(350);
                        await SaveLobbyUiCompositeAsync(win!, standVm, rgba, w, h, Path.Combine(scopeDir, $"{safeToken}_ui_bwheel.jpg"));
                        RLog($"  SHOT[{safeToken}_ui_bwheel.jpg] {w}x{h} (unified live B emote wheel)");
                        await TaskService.RunDispatcherAsync(() => { standVm.IsEmoteWheelOpen = false; standVm.ActiveLobbyTab = "PLAY"; });

                        // Verify 15 FPS Lobby UI throttle fix numerically with overlay HWND visible!
                        await TaskService.RunDispatcherAsync(() => standVm.ShowLobbyUi = false);
                        await Task.Delay(350);
                        var fpsUiOff = standVm.Context?.CurrentFps ?? 0f;
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            standVm.ShowLobbyUi = true;
                            if (win is ModelPreviewWindow mpw && mpw.LobbyOverlayWindow is { } ov)
                            {
                                ov.SyncToViewport(mpw.ViewportHost, mpw, clickThrough: false);
                                if (standVm.Context is { } ctx) ctx.OwnedOverlayHwnd = ov.PlatformHwnd;
                            }
                        });
                        await Task.Delay(1200);
                        var fpsUiOn = standVm.Context?.CurrentFps ?? 0f;
                        var mrsLog = standVm.Scene?.ActorManager.GetSystem<MeshRenderSystem>();
                        RLog($"  LOBBY_UI_FPS_CHECK: UI_OFF={fpsUiOff:0.0} FPS | UI_ON={fpsUiOn:0.0} FPS | GpuMs={standVm.Context?.LastGpuFrameMs ?? 0:0.00} | P99Ms={standVm.Context?.LiveP99FrameMs ?? 0:0.00} | Cull={mrsLog?.LastCullMs ?? 0:0.00} | Draw={mrsLog?.LastDrawMs ?? 0:0.00} | Shd={mrsLog?.LastShadowMs ?? 0:0.00} | Tr={mrsLog?.LastTransMs ?? 0:0.00} | LimitBg={Scene.CurrentRenderSettings.LimitBackgroundFps} | FpsMode={Scene.CurrentRenderSettings.TargetFpsMode} | Focused={Scene.CurrentRenderSettings.IsWindowFocused} | LutLoaded={Scene.ActiveColorGradingLut is not null} | LutStrength={Scene.ActiveLutStrength:0.00} | CookedLights={Scene.ActiveLobbyLights.Count} | TreeWpoDefault={Scene.CurrentRenderSettings.EnableTreeWpo} | AoTree={Scene.CurrentRenderSettings.EnableFoliageAmbientOcclusion} AoGrass={Scene.CurrentRenderSettings.EnableGrassAmbientOcclusion} AoCrop={Scene.CurrentRenderSettings.EnableCropAmbientOcclusion}");

                        // Verify non-blocking UE-style "stat gpu" profiler overlay (Advanced Bottleneck Hunter mode) + click-through
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            standVm.ShowLobbyUi = false;
                            standVm.GpuStatsLevel = 2;
                        });
                        await Task.Delay(550);
                        var statText = FortnitePorting.Rendering.Core.GpuProfiler.OverlayText;
                        var clickThroughOk = false;
                        var wsExTransOk = false;
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            standVm.GpuStatsOverlayText = statText;
                            if (win is ModelPreviewWindow mpwStat && mpwStat.StatGpuOverlayWindow is { } ovStat)
                            {
                                ovStat.SyncToViewport(mpwStat.ViewportHost, mpwStat);
                                clickThroughOk = true;
                                wsExTransOk = ovStat.HasWin32TransparentExStyle;
                            }
                        });
                        RLog($"  STAT_GPU_CHECK (ClickThrough={clickThroughOk} WsExTransparent={wsExTransOk}):\n{statText}");
                        await SaveLobbyUiCompositeAsync(win!, standVm, rgba, w, h, Path.Combine(scopeDir, $"{safeToken}_stat_gpu.jpg"));
                        RLog($"  SHOT[{safeToken}_stat_gpu.jpg] {w}x{h} (GL + green STAT GPU overlay)");
                        await TaskService.RunDispatcherAsync(() => standVm.ShowGpuStats = false);

                        // Dedicated Bonesy eye/face close-up shot to verify PoseAsset blink & matte eye highlight calibration!
                        await TaskService.RunDispatcherAsync(() => standVm.ShowLobbyUi = false);
                        var compOff = FortnitePorting.Rendering.Actors.BlueprintActor.GetLobbyCompanionStageOffset(token);
                        var bTarget = compOff + new Vector3(0.02f, 0.56f, 0.08f);
                        var bCam = compOff + new Vector3(0.28f, 0.64f, 1.28f);
                        var bDir = Vector3.Normalize(bTarget - bCam);
                        var bYaw = MathF.Atan2(bDir.Z, bDir.X) * (180f / MathF.PI);
                        var bPitch = MathF.Asin(Math.Clamp(bDir.Y, -0.99f, 0.99f)) * (180f / MathF.PI);
                        standVm.Context?.EnqueueCommand(() =>
                        {
                            if (standVm.Scene?.ActiveCamera is { } bc)
                            {
                                bc.FieldOfView = 32f;
                                ApplyCameraPose(bc, bCam.X, bCam.Y, bCam.Z, bYaw, bPitch);
                            }
                        });
                        await Task.Delay(500);
                        var (bRgba, bw, bh) = await standVm.Context!.CaptureFramebufferAsync();
                        SaveRgbaJpg(bRgba, bw, bh, Path.Combine(scopeDir, $"{safeToken}_bonesy_closeup.jpg"), 95);
                        RLog($"  SHOT[{safeToken}_bonesy_closeup.jpg] {bw}x{bh}");

                        // Dedicated character head/cap/hair close-up (Lit + Unlit) and back-hair close-up
                        var charOff = FortnitePorting.Rendering.Actors.BlueprintActor.GetLobbyCharacterStageOffset(token);
                        var rawCharTail = (standVm.ActiveOutfitId ?? "char").Split('_')[^1];
                        var charTag = new string(rawCharTail.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
                        if (string.IsNullOrEmpty(charTag)) charTag = "char";
                        async Task CaptureStageShotAsync(string fileName, Vector3 camPos, Vector3 targetPos, float fov, ERenderViewMode shotMode)
                        {
                            var dir = Vector3.Normalize(targetPos - camPos);
                            var yaw = MathF.Atan2(dir.Z, dir.X) * (180f / MathF.PI);
                            var pitch = MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)) * (180f / MathF.PI);
                            await TaskService.RunDispatcherAsync(() =>
                            {
                                standVm.SelectedViewMode = standVm.ViewModes.FirstOrDefault(v => v.Mode == shotMode) ?? standVm.ViewModes[0];
                                Scene.CurrentRenderSettings.ViewMode = shotMode;
                            });
                            standVm.Context?.EnqueueCommand(() =>
                            {
                                if (standVm.Scene?.ActiveCamera is { } cc)
                                {
                                    cc.FieldOfView = fov;
                                    ApplyCameraPose(cc, camPos.X, camPos.Y, camPos.Z, yaw, pitch);
                                }
                            });
                            await Task.Delay(380);
                            var (sRgba, sw, sh) = await standVm.Context!.CaptureFramebufferAsync();
                            SaveRgbaJpg(sRgba, sw, sh, Path.Combine(scopeDir, fileName), 95);
                            RLog($"  SHOT[{fileName}] {sw}x{sh} (mode={shotMode})");
                        }

                        var hTarget = charOff + new Vector3(0.0f, 1.56f, 0.0f);
                        var hCam = charOff + new Vector3(0.10f, 1.59f, 1.05f);
                        await CaptureStageShotAsync($"{charTag}_head_closeup.jpg", hCam, hTarget, 30f, ERenderViewMode.Lit);
                        await CaptureStageShotAsync($"{charTag}_head_unlit.jpg", hCam, hTarget, 30f, ERenderViewMode.Unlit);
                        await CaptureStageShotAsync($"{charTag}_back_hair_closeup.jpg", charOff + new Vector3(-0.28f, 1.54f, -1.25f), charOff + new Vector3(0.0f, 1.48f, 0.0f), 34f, ERenderViewMode.Lit);
                        // Verify head stays locked onto neck during crouching emote (EID_PearlTaffyOpera = Maggots For Brains)!
                        var testMontage = await LobbyCosmeticHelper.LoadEmoteMontageAsync(provider, "EID_PearlTaffyOpera", preferFemale: true);
                        if (testMontage is not null)
                        {
                            await TaskService.RunDispatcherAsync(() => standVm.ApplyAnimation(testMontage));
                            await Task.Delay(1200);
                            await CaptureStageShotAsync($"{charTag}_emote_head_attached.jpg", charOff + new Vector3(0.05f, 1.15f, 2.75f), charOff + new Vector3(0.0f, 0.95f, 0.0f), 42f, ERenderViewMode.Lit);
                        }
                        await TaskService.RunDispatcherAsync(() =>
                        {
                            standVm.SelectedViewMode = standVm.ViewModes.FirstOrDefault(v => v.Mode == ERenderViewMode.Lit) ?? standVm.ViewModes[0];
                            Scene.CurrentRenderSettings.ViewMode = ERenderViewMode.Lit;
                        });

                        // Restore wide lobby framing so subsequent views (e.g. LightsCameras) show the whole stage!
                        await TaskService.RunDispatcherAsync(() => standVm.ResetInitialCamera());
                        await Task.Delay(250);
                    }
                }
            }

            AtomicWriteText(Path.Combine(scopeDir, "asset_render.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[ASSET_RENDER] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "asset_render_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static async Task SaveLobbyUiCompositeAsync(Avalonia.Controls.Window hostWin, ModelPreviewWindowModel vm, byte[] glRgba, int w, int h, string outPath)
    {
        byte[]? uiPngBytes = null;
        if (hostWin is ModelPreviewWindow mpw)
        {
            // Single source of truth: renders Lobby UI & StatGpu overlay separately and composites via SkiaSharp
            // so a second RenderTargetBitmap.Render call never clears the first overlay.
            uiPngBytes = await mpw.RenderOverlayPngBytesAsync(w, h);
        }
        else if (vm.ShowLobbyUi)
        {
            await TaskService.RunDispatcherAsync(() =>
            {
                static FortnitePorting.Controls.LobbyUiOverlay? FindOverlay(Avalonia.Visual? v)
                {
                    if (v is FortnitePorting.Controls.LobbyUiOverlay match) return match;
                    if (v is null) return null;
                    foreach (var child in Avalonia.VisualTree.VisualExtensions.GetVisualChildren(v))
                    {
                        var found = FindOverlay(child);
                        if (found is not null) return found;
                    }
                    return null;
                }

                var ui = FindOverlay(hostWin);
                if (ui is null) return;
                ui.IsVisible = true;
                ui.UpdateLayout();
                var rw = Math.Max(1, (int)Math.Round(ui.Bounds.Width > 10 ? ui.Bounds.Width : w));
                var rh = Math.Max(1, (int)Math.Round(ui.Bounds.Height > 10 ? ui.Bounds.Height : h));
                var dpiX = 96.0 * (w / (double)rw);
                var dpiY = 96.0 * (h / (double)rh);
                using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(Math.Max(1, w), Math.Max(1, h)), new Avalonia.Vector(dpiX, dpiY));
                rtb.Render(ui);
                using var ms = new MemoryStream();
                rtb.Save(ms);
                uiPngBytes = ms.ToArray();
            });
        }
        if (uiPngBytes is null) return;

        using var baseBmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(glRgba, 0, baseBmp.GetPixels(), Math.Min(glRgba.Length, w * h * 4));
        using var flipped = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul));
        using (var fc = new SkiaSharp.SKCanvas(flipped))
        {
            fc.Scale(1, -1, 0, h * 0.5f);
            fc.DrawBitmap(baseBmp, 0, 0);
        }
        using var outCanvas = new SkiaSharp.SKCanvas(flipped);
        using var uiBmp = SkiaSharp.SKBitmap.Decode(uiPngBytes);
        if (uiBmp is not null)
            outCanvas.DrawBitmap(uiBmp, 0, 0);
        using var img = SkiaSharp.SKImage.FromBitmap(flipped);
        using var enc = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 96);
        File.WriteAllBytes(outPath, enc.ToArray());
        // Save lossless PNG twin for crisp UI inspection
        var pngPath = Path.ChangeExtension(outPath, ".png");
        using var pngEnc = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(pngPath, pngEnc.ToArray());
    }

    private static async Task RunCharRigDiagAsync(string outDir)
    {
        var diagDir = Path.Combine(outDir, "char_rig_diag");
        Directory.CreateDirectory(diagDir);
        var sb = new StringBuilder();
        void DLog(string msg) { sb.AppendLine(msg); Log.Information("[CHAR_RIG_DIAG] {Msg}", msg); }

        try
        {
            await EnsureLatestInstalledProfileAsync(DLog);
            var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized.");

            ModelPreviewWindow? win = null;
            await TaskService.RunDispatcherAsync(() =>
            {
                win = new ModelPreviewWindow();
                win.Show();
                win.WindowModel.InitializeContext();
            });
            var vm = win!.WindowModel;
            for (var i = 0; i < 60 && vm.Context is null; i++) await Task.Delay(100);
            await Task.Delay(250);

            var lobbyKey = provider.Files.Keys.FirstOrDefault(k =>
                k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileNameWithoutExtension(k).Equals("BP_Season4410Lobby", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("BP_Season4410Lobby not found.");
            var lobbyPkg = await provider.LoadPackageAsync(lobbyKey[..^7]);
            var lobbyObj = lobbyPkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase))
                           ?? lobbyPkg.GetExports().First();

            var (_, rubyEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(Exporter, AppSettings, provider, "CID_527_Athena_Commando_F_StreetFashionRed", EExportType.Outfit);
            var stageOff = FortnitePorting.Rendering.Actors.BlueprintActor.GetLobbyCharacterStageOffset("BP_Season4410Lobby");
            vm.LoadScene([lobbyObj], extraExports: rubyEx, extraExportsOffset: stageOff);
            for (var wi = 0; wi < 120 && vm.IsLoading; wi++) await Task.Delay(100);
            await Task.Delay(600);
            await TaskService.RunDispatcherAsync(() =>
            {
                vm.ShowLobbyUi = false;
                vm.SetLobbyUiContext("BP_Season4410Lobby", "CID_527_Athena_Commando_F_StreetFashionRed", null, null);
            });

            // 1) Emote trajectory audit: compare legacy retarget vs CUE4Parse RetargetTracks + RootMotionLock
            string[] emotes = ["EID_PearlTaffyOpera", "EID_DanceMoves", "EID_BoogieDown"];
            foreach (var eid in emotes)
            {
                var montage = await LobbyCosmeticHelper.LoadEmoteMontageAsync(provider, eid, preferFemale: true);
                if (montage is null) { DLog($"EMOTE '{eid}': NOT FOUND"); continue; }

                foreach (var (modeLabel, useNewRetarget, lockRoot) in new[]
                         {
                             ("LEGACY_NO_LOCK", false, false),
                             ("CUE4P_RETARGET_NOLOCK", true, false),
                             ("CUE4P_RETARGET_ROOTLOCK", true, true)
                         })
                {
                    var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    vm.Context?.EnqueueCommand(() =>
                    {
                        var body = vm.PreviewRoot?.Children
                            .SelectMany(c => c.Children)
                            .OfType<FortnitePorting.Rendering.Actors.MeshActor>()
                            .FirstOrDefault(m => m.MeshComponent is SkeletalMeshComponent sk && sk.Renderer.Pose.HasBone("foot_l") && sk.Renderer.Pose.HasBone("foot_r"));
                        if (body?.MeshComponent is not SkeletalMeshComponent bodyComp)
                        {
                            tcs.TrySetResult("NO_BODY");
                            return;
                        }
                        var smr = bodyComp.Renderer;
                        var pose = smr.Pose;
                        var skel = montage.Skeleton.Load<global::CUE4Parse.UE4.Assets.Exports.Animation.USkeleton>();
                        var bodyObj = body.Name;
                        pose.UseCue4ParseRetargetTracks = useNewRetarget;
                        pose.LockHorizontalRootMotion = lockRoot;
                        if (skel is not null)
                        {
                            // Play on a fresh copy via montage
                            pose.Play(montage, skel, loop: true, speed: 1f);
                        }
                        var dur = MathF.Max(pose.Duration, 0.5f);
                        var samples = Math.Clamp((int)MathF.Ceiling(dur * 60f), 60, 480);
                        float rMinX = float.MaxValue, rMaxX = float.MinValue, rMinZ = float.MaxValue, rMaxZ = float.MinValue;
                        float pMinX = float.MaxValue, pMaxX = float.MinValue, pMinZ = float.MaxValue, pMaxZ = float.MinValue;
                        var prevFL = Vector3.Zero; var prevFR = Vector3.Zero;
                        var hasPrev = false;
                        float minFloorY = float.MaxValue;
                        var flTrack = new Vector3[samples];
                        var frTrack = new Vector3[samples];
                        for (var si = 0; si < samples; si++)
                        {
                            pose.Seek(dur * (si / (float)samples));
                            if (pose.TryGetBoneMatrix("root", out var mRoot))
                            {
                                var rx = mRoot.Row3.X * 100f; var rz = mRoot.Row3.Z * 100f;
                                rMinX = MathF.Min(rMinX, rx); rMaxX = MathF.Max(rMaxX, rx);
                                rMinZ = MathF.Min(rMinZ, rz); rMaxZ = MathF.Max(rMaxZ, rz);
                            }
                            if (pose.TryGetBoneMatrix("pelvis", out var mPel))
                            {
                                var px = mPel.Row3.X * 100f; var pz = mPel.Row3.Z * 100f;
                                pMinX = MathF.Min(pMinX, px); pMaxX = MathF.Max(pMaxX, px);
                                pMinZ = MathF.Min(pMinZ, pz); pMaxZ = MathF.Max(pMaxZ, pz);
                            }
                            flTrack[si] = pose.TryGetBoneMatrix("foot_l", out var mFL) ? mFL.Row3.Xyz : Vector3.Zero;
                            frTrack[si] = pose.TryGetBoneMatrix("foot_r", out var mFR) ? mFR.Row3.Xyz : Vector3.Zero;
                            minFloorY = MathF.Min(minFloorY, MathF.Min(flTrack[si].Y, frTrack[si].Y));
                        }
                        float maxSlideCm = 0f, sumSlideCm = 0f; int slideFrames = 0;
                        float maxPlantedCm = 0f, sumPlantedCm = 0f; int plantedFrames = 0;
                        for (var si = 0; si < samples; si++)
                        {
                            var curFL = flTrack[si];
                            var curFR = frTrack[si];
                            if (hasPrev)
                            {
                                var lNear = curFL.Y <= minFloorY + 0.045f && prevFL.Y <= minFloorY + 0.045f;
                                var rNear = curFR.Y <= minFloorY + 0.045f && prevFR.Y <= minFloorY + 0.045f;
                                if (lNear)
                                {
                                    var dCm = new Vector2(curFL.X - prevFL.X, curFL.Z - prevFL.Z).Length * 100f;
                                    sumSlideCm += dCm; slideFrames++; maxSlideCm = MathF.Max(maxSlideCm, dCm);
                                    if (MathF.Abs(curFL.Y - prevFL.Y) < 0.004f && curFL.Y <= minFloorY + 0.025f)
                                    {
                                        sumPlantedCm += dCm; plantedFrames++; maxPlantedCm = MathF.Max(maxPlantedCm, dCm);
                                    }
                                }
                                if (rNear)
                                {
                                    var dCm = new Vector2(curFR.X - prevFR.X, curFR.Z - prevFR.Z).Length * 100f;
                                    sumSlideCm += dCm; slideFrames++; maxSlideCm = MathF.Max(maxSlideCm, dCm);
                                    if (MathF.Abs(curFR.Y - prevFR.Y) < 0.004f && curFR.Y <= minFloorY + 0.025f)
                                    {
                                        sumPlantedCm += dCm; plantedFrames++; maxPlantedCm = MathF.Max(maxPlantedCm, dCm);
                                    }
                                }
                            }
                            prevFL = curFL; prevFR = curFR; hasPrev = true;
                        }
                        var retSrc = pose.Sequence?.OriginalSequence?.RetargetSource.Text ?? "none";
                        var hasBase = pose.Sequence?.RetargetBasePose is { Length: > 0 };
                        var avgSlide = slideFrames > 0 ? sumSlideCm / slideFrames : 0f;
                        var avgPlanted = plantedFrames > 0 ? sumPlantedCm / plantedFrames : 0f;
                        var bModeList = new List<string>();
                        if (skel?.BoneTree is { Length: > 0 } bt)
                        {
                            var bInfo = skel.ReferenceSkeleton.FinalRefBoneInfo;
                            foreach (var bn in new[] { "root", "pelvis", "thigh_l", "calf_l", "foot_l", "spine_05", "attach_backpack" })
                            {
                                var idx = Array.FindIndex(bInfo, bi => bi.Name.Text.Equals(bn, StringComparison.OrdinalIgnoreCase));
                                if (idx >= 0 && idx < bt.Length) bModeList.Add($"{bn}={bt[idx]}");
                            }
                        }
                        var sockDump = new List<string>();
                        foreach (var sn in new[] { "Backpack_BR", "backpack", "attach_backpack", "cape", "attach_cape", "spine_05", "weapon_r" })
                        {
                            if (pose.TryGetSocketTransform(sn, out var stf))
                                sockDump.Add($"{sn}:({stf.Translation.X:0.0},{stf.Translation.Y:0.0},{stf.Translation.Z:0.0})");
                        }
                        var primName = vm.PreviewRoot?.Children
                            .SelectMany(c => c.Children)
                            .OfType<FortnitePorting.Rendering.Actors.MeshActor>()
                            .FirstOrDefault(m => ReferenceEquals(m, body))?.Name ?? "null";
                        tcs.TrySetResult($"  [{eid}] {modeLabel} | body='{primName}' dur={dur:0.00}s({samples}f) retSrc='{retSrc}' hasRetBase={hasBase} | rootXZ=({rMaxX - rMinX:0.0},{rMaxZ - rMinZ:0.0})cm pelvisXZ=({pMaxX - pMinX:0.0},{pMaxZ - pMinZ:0.0})cm | nearSlideAvg={avgSlide:0.00} max={maxSlideCm:0.00}cm ({slideFrames}f) | PLANTED_60fps={avgPlanted:0.00}cm/f max={maxPlantedCm:0.00}cm ({plantedFrames}f)");
                    });
                    DLog(await tcs.Task);
                }
            }

            // Reset character to clean idle pose before backbling renders
            var idlePose = vm.LobbyPoses.FirstOrDefault(p => p.Label.Contains("Female", StringComparison.OrdinalIgnoreCase))?.Montage
                           ?? vm.LobbyPoses.FirstOrDefault()?.Montage;
            if (idlePose is not null)
                await TaskService.RunDispatcherAsync(() => vm.ApplyAnimation(idlePose));
            await Task.Delay(350);

            async Task CaptureBackblingAsync(string bid, string tag)
            {
                await TaskService.RunDispatcherAsync(async () =>
                {
                    vm.LockerPickerMode = "Backpack";
                    await vm.ApplyLockerSelectionAsync(new LobbyCatalogOption(bid, tag, "backpack"));
                });
                await Task.Delay(900);
                async Task Shot(string suffix, Vector3 camOff, Vector3 tgtOff, float fov)
                {
                    var cp = stageOff + camOff;
                    var tp = stageOff + tgtOff;
                    var dir = Vector3.Normalize(tp - cp);
                    var yaw = MathF.Atan2(dir.Z, dir.X) * (180f / MathF.PI);
                    var pitch = MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)) * (180f / MathF.PI);
                    vm.Context?.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } c)
                        {
                            c.FieldOfView = fov;
                            ApplyCameraPose(c, cp.X, cp.Y, cp.Z, yaw, pitch);
                        }
                    });
                    await Task.Delay(380);
                    var (rgba, w, h) = await vm.Context!.CaptureFramebufferAsync();
                    var fn = $"{tag}_{suffix}.jpg";
                    SaveRgbaJpg(rgba, w, h, Path.Combine(diagDir, fn), 93);
                    DLog($"  SHOT[{fn}] {w}x{h}");
                }
                await Shot("back", new Vector3(-0.22f, 1.32f, -2.15f), new Vector3(0f, 1.18f, 0f), 42f);
                await Shot("side", new Vector3(1.95f, 1.30f, -0.15f), new Vector3(0f, 1.18f, -0.05f), 42f);
            }

            await CaptureBackblingAsync("BID_004_BlackKnight", "black_shield");
            await CaptureBackblingAsync("Backpack_PineTrimPack", "pine_trim_200iq");
            await CaptureBackblingAsync("Backpack_SnailAisle", "cape_2099");
            await CaptureBackblingAsync("BID_451_HolidayDeck", "holiday_deck");

            // Also verify backbling follows character during emote!
            var opera = await LobbyCosmeticHelper.LoadEmoteMontageAsync(provider, "EID_PearlTaffyOpera", preferFemale: true);
            if (opera is not null)
            {
                await TaskService.RunDispatcherAsync(() => vm.ApplyAnimation(opera));
                await Task.Delay(1100);
                var cp = stageOff + new Vector3(-1.35f, 1.25f, -1.85f);
                var tp = stageOff + new Vector3(0f, 1.08f, 0f);
                var dir = Vector3.Normalize(tp - cp);
                vm.Context?.EnqueueCommand(() =>
                {
                    if (vm.Scene?.ActiveCamera is { } c)
                    {
                        c.FieldOfView = 42f;
                        ApplyCameraPose(c, cp.X, cp.Y, cp.Z, MathF.Atan2(dir.Z, dir.X) * (180f / MathF.PI), MathF.Asin(Math.Clamp(dir.Y, -0.99f, 0.99f)) * (180f / MathF.PI));
                    }
                });
                await Task.Delay(350);
                var (rgba, w, h) = await vm.Context!.CaptureFramebufferAsync();
                SaveRgbaJpg(rgba, w, h, Path.Combine(diagDir, "holiday_deck_emote_back.jpg"), 93);
                DLog($"  SHOT[holiday_deck_emote_back.jpg] {w}x{h}");
            }

            AtomicWriteText(Path.Combine(diagDir, "char_rig_diag.txt"), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[CHAR_RIG_DIAG] Failed");
            AtomicWriteText(Path.Combine(diagDir, "char_rig_diag_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }
}
