using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.MapSnapshot;
using FortnitePorting.Windows;
using Serilog;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private static async Task RunGameRoundtripAsync(string outDir)
    {
        var scopeDir = Path.Combine(outDir, "game_roundtrip");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void GLog(string msg) { sb.AppendLine(msg); Log.Information("[GAME_TEST] {Msg}", msg); }

        try
        {
            var flobbyOut = Environment.GetCommandLineArgs()
                .FirstOrDefault(a => a.StartsWith("--flobby-out=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--flobby-out=".Length).Trim();
            var fpmapIn = Environment.GetCommandLineArgs()
                .FirstOrDefault(a => a.StartsWith("--fpmap-in=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--fpmap-in=".Length).Trim();

            if (string.IsNullOrWhiteSpace(flobbyOut))
                flobbyOut = Path.Combine(scopeDir, "Winterfest4410_test.flobby");

            await EnsureLatestInstalledProfileAsync(GLog);
            await LobbiesVM.Initialize();
            for (var i = 0; i < 80 && LobbiesVM.IsLoading; i++) await Task.Delay(250);

            var lobbyItem = LobbiesVM.Lobbies.FirstOrDefault(l => l.Name.Contains("Season4410", StringComparison.OrdinalIgnoreCase))
                            ?? LobbiesVM.Lobbies.FirstOrDefault(l => l.IsBlueprint && !l.IsSnapshot)
                            ?? throw new InvalidOperationException("No 3D lobby Blueprint found.");

            var pkgPath = lobbyItem.VfsPath[..^Path.GetExtension(lobbyItem.VfsPath).Length];
            var pkg = await UEParse.Provider!.LoadPackageAsync(pkgPath);
            var exports = pkg.GetExports().ToList();
            var target = exports.FirstOrDefault(e => e.ExportType.Contains("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase))
                         ?? exports.FirstOrDefault(e => e.ExportType.Equals("SimpleConstructionScript", StringComparison.OrdinalIgnoreCase))
                         ?? exports.FirstOrDefault()
                         ?? throw new InvalidOperationException($"No export found inside {lobbyItem.Name}");

            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            await TaskService.RunDispatcherAsync(() =>
            {
                viewer.WindowState = Avalonia.Controls.WindowState.Maximized;
                viewer.Activate();
                viewer.WindowModel.LoadScene([target]);
                viewer.WindowModel.SetLobbyUiContext(lobbyItem.Name, "CID_527_Athena_Commando_F_StreetFashionRed", "", "Default");
            });

            var vm = viewer.WindowModel;
            for (var i = 0; i < 120 && (vm.IsLoading || !vm.IsLobbySceneActive); i++) await Task.Delay(200);
            await Task.Delay(800);
            GLog($"LIVE_LOBBY_READY: Name={lobbyItem.Name} Meshes={vm.MeshCount} Tris={vm.TriangleCount} Lights={Scene.ActiveLobbyLights.Count}");

            // Save clean .flobby (without character)
            var saveStats = await vm.SaveLobbySnapshotToPathAsync(flobbyOut);
            GLog($"FLOBBY_SAVE: {saveStats.OutputPath} | {saveStats.FormatSummary()}");

            // Strict offline verification (UEParse.Provider = null!)
            var savedProvider = UEParse.Provider;
            try
            {
                UEParse.Provider = null;
                var peekSw = Stopwatch.StartNew();
                var m = FpmapReader.PeekManifest(flobbyOut, out _);
                peekSw.Stop();
                GLog($"FLOBBY_PEEK: {peekSw.ElapsedMilliseconds}ms | IsLobby={m.IsLobby} | Name={m.Name} | Meshes={m.TotalMeshes} | Mats={m.TotalUniqueMaterials} | Tex={m.TotalUniqueTextures}");

                var hasMap = !string.IsNullOrWhiteSpace(fpmapIn) && File.Exists(fpmapIn);
                var loadRes = await vm.LoadFlobbySnapshotAsync(flobbyOut, enterGameMode: hasMap, gameMapPath: hasMap ? fpmapIn : null);
                GLog($"FLOBBY_LOAD_OFFLINE: {loadRes.ElapsedMs}ms | Meshes={loadRes.LoadedMeshes} | Tex={loadRes.LoadedTextures} | Lights={Scene.ActiveLobbyLights.Count} | IsGame={vm.IsGameSessionActive} | ShowLobbyUi={vm.ShowLobbyUi} | RAM={GetRamMb()}MB");

                await TaskService.RunDispatcherAsync(() =>
                {
                    vm.ShowLobbyUi = false;
                });
                await Task.Delay(600);
                var ctx = vm.Context ?? throw new InvalidOperationException("Context missing.");
                var (lpx, lw, lh) = await ctx.CaptureFramebufferAsync();
                SaveRgbaJpg(lpx, lw, lh, Path.Combine(scopeDir, "lobby_offline.jpg"), 88);
                GLog($"LOBBY_SHOT: {lw}x{lh}");

                if (hasMap)
                {
                    await TaskService.RunDispatcherAsync(() =>
                    {
                        vm.ShowLobbyUi = true;
                        vm.SelectedGameMode = "Zero Build, Solo";
                    });
                    await Task.Delay(300);

                    var matchSw = Stopwatch.StartNew();
                    await vm.LaunchMatchFromLobbyAsync();
                    matchSw.Stop();
                    GLog($"MATCH_LAUNCH: {matchSw.ElapsedMilliseconds}ms | IsGame={vm.IsGameSessionActive} | InMatch={vm.IsGameInMatch} | ShowLobbyUi={vm.ShowLobbyUi} | IsLobbyScene={vm.IsLobbySceneActive} | Meshes={vm.MeshCount:N0} | RAM={GetRamMb()}MB");

                    ctx.EnqueueCommand(() =>
                    {
                        if (vm.Scene?.ActiveCamera is { } cam)
                            ApplyCameraPose(cam, -332.0, 20.0, 175.0, 130.0, -14.0);
                    });
                    await Task.Delay(600);
                    var (mpx, mw, mh) = await ctx.CaptureFramebufferAsync();
                    SaveRgbaJpg(mpx, mw, mh, Path.Combine(scopeDir, "match_from_lobby.jpg"), 88);
                    GLog($"MATCH_SHOT: {mw}x{mh}");

                    await vm.ReturnToGameLobbyAsync();
                    GLog($"RETURN_TO_LOBBY: IsGame={vm.IsGameSessionActive} | InMatch={vm.IsGameInMatch} | IsLobbyScene={vm.IsLobbySceneActive} | ShowLobbyUi={vm.ShowLobbyUi}");
                }
            }
            finally
            {
                UEParse.Provider = savedProvider;
            }

            File.WriteAllText(Path.Combine(scopeDir, "game_report.txt"), sb.ToString());
        }
        catch (Exception ex)
        {
            GLog($"ERROR: {ex}");
            File.WriteAllText(Path.Combine(scopeDir, "game_report.txt"), sb.ToString());
            Environment.Exit(1);
        }
    }
}
