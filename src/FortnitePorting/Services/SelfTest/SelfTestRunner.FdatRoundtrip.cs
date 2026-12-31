using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FortnitePorting.Application;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Rendering.MapSnapshot;
using FortnitePorting.Windows;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private static async Task RunFdatRoundtripAsync(string outDir)
    {
        var scopeDir = Path.Combine(outDir, "fdat_roundtrip");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void FLog(string msg) { sb.AppendLine(msg); Log.Information("[FDAT_TEST] {Msg}", msg); }

        try
        {
            var args = Environment.GetCommandLineArgs();
            string? ArgVal(string prefix) => args
                .FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                ?.Substring(prefix.Length).Trim();

            var fdatOut = ArgVal("--fdat-out=") ?? Path.Combine(scopeDir, "Locker_test.fdat");
            var flobbyIn = ArgVal("--flobby-in=");
            var fpmapIn = ArgVal("--fpmap-in=");

            await EnsureLatestInstalledProfileAsync(FLog);
            await LobbiesVM.Initialize();
            for (var i = 0; i < 80 && LobbiesVM.IsLoading; i++) await Task.Delay(250);

            var lobbyItem = LobbiesVM.Lobbies.FirstOrDefault(l => !l.IsSnapshot && l.Name.Contains("Season4410", StringComparison.OrdinalIgnoreCase))
                            ?? LobbiesVM.Lobbies.FirstOrDefault(l => l.IsBlueprint && !l.IsSnapshot)
                            ?? throw new InvalidOperationException("No 3D lobby Blueprint found.");

            var pkgPath = lobbyItem.VfsPath[..^Path.GetExtension(lobbyItem.VfsPath).Length];
            var pkg = await UEParse.Provider!.LoadPackageAsync(pkgPath);
            var exports = pkg.GetExports().ToList();
            var target = exports.FirstOrDefault(e => e.ExportType.Contains("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase))
                         ?? exports.FirstOrDefault(e => e.ExportType.Equals("SimpleConstructionScript", StringComparison.OrdinalIgnoreCase))
                         ?? exports.FirstOrDefault()
                         ?? throw new InvalidOperationException($"No export found inside {lobbyItem.Name}");

            var exportSvc = AppServices.Services.GetRequiredService<ExportService>();
            var outfit1Id = "CID_527_Athena_Commando_F_StreetFashionRed";
            var sidekickId = "Companion_SitPlant";

            var (_, rubyEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(exportSvc, AppSettings, UEParse.Provider, outfit1Id, EExportType.Outfit);
            var (_, bonesyEx) = await LobbyCosmeticHelper.ExportForLobbyAsync(exportSvc, AppSettings, UEParse.Provider, sidekickId, EExportType.SideKick, "Athletic Ace");
            var bonesyAnim = await LobbyCosmeticHelper.LoadCompanionPoseAsync(UEParse.Provider, sidekickId);

            var viewer = await ModelPreviewWindow.GetOrOpenForStreamingAsync();
            var vm = viewer.WindowModel;
            await TaskService.RunDispatcherAsync(() =>
            {
                viewer.WindowState = Avalonia.Controls.WindowState.Maximized;
                viewer.Activate();
                vm.LoadScene([target], extraExports: rubyEx, extraExportsOffset: FortnitePorting.Rendering.Actors.BlueprintActor.GetLobbyCharacterStageOffset(lobbyItem.Name), companionExports: bonesyEx, companionAnimation: bonesyAnim);
                vm.SetLobbyUiContext(lobbyItem.Name, outfit1Id, sidekickId, "Athletic Ace");
            });

            for (var i = 0; i < 120 && (vm.IsLoading || !vm.IsLobbySceneActive); i++) await Task.Delay(200);
            await Task.Delay(900);
            var lobbyBtnVisible = false;
            var fdatBtnVisible = false;
            var wasdLockedWithUi = false;
            await TaskService.RunDispatcherAsync(() =>
            {
                lobbyBtnVisible = vm.CanSaveLobbySnapshot && vm.CanSaveAnySnapshot;
                fdatBtnVisible = vm.CanSaveFdatSnapshot && vm.CanSaveAnySnapshot;
                wasdLockedWithUi = vm.ShowLobbyUi && vm.Scene.RenderSettings.IsLobbyUiVisible;
            });
            FLog($"LIVE_LOBBY_SAVE_BUTTONS: SaveFlobby={lobbyBtnVisible} SaveFdat={fdatBtnVisible} CanSaveMap={vm.CanSaveMapSnapshot} WasdLockedWithUi={wasdLockedWithUi}");
            if (!lobbyBtnVisible || !fdatBtnVisible)
                throw new InvalidOperationException($"Save .flobby / Save .fdat buttons not visible on live Lobby! lobby={lobbyBtnVisible} fdat={fdatBtnVisible}");
            if (!wasdLockedWithUi)
                throw new InvalidOperationException("RenderSettings.IsLobbyUiVisible was not true while ShowLobbyUi=true!");

            // Equip a real backbling & kicks + assign a real emote to wheel slot 0
            var bbOpt = LobbyCosmeticHelper.GetCatalogOptions("backpack", UEParse.Provider).FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.Id));
            var kicksOpt = LobbyCosmeticHelper.GetCatalogOptions("kicks", UEParse.Provider).FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.Id));
            var emoteOpt = LobbyCosmeticHelper.GetCatalogOptions("emote", UEParse.Provider)
                .FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.Id) && !string.IsNullOrWhiteSpace(o.IconPath) && o.Name.Contains("Dance", StringComparison.OrdinalIgnoreCase))
                ?? LobbyCosmeticHelper.GetCatalogOptions("emote", UEParse.Provider).FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.Id) && !string.IsNullOrWhiteSpace(o.IconPath));

            if (bbOpt is not null)
            {
                vm.LockerPickerMode = "Backpack";
                await vm.ApplyLockerSelectionAsync(bbOpt);
                await Task.Delay(500);
                FLog($"EQUIP_BB: {bbOpt.Id} ({bbOpt.Name})");
            }
            if (kicksOpt is not null)
            {
                vm.LockerPickerMode = "Kicks";
                await vm.ApplyLockerSelectionAsync(kicksOpt);
                await Task.Delay(500);
                FLog($"EQUIP_KICKS: {kicksOpt.Id} ({kicksOpt.Name})");
            }
            if (emoteOpt is not null)
            {
                vm.SelectedEmoteSlotIndex = 0;
                vm.LockerPickerMode = "Emote";
                await vm.ApplyLockerSelectionAsync(emoteOpt);
                await Task.Delay(400);
                FLog($"EQUIP_EMOTE_SLOT0: {emoteOpt.Id} ({emoteOpt.Name})");
            }

            await TaskService.RunDispatcherAsync(() => vm.ShowLobbyUi = false);
            await Task.Delay(500);
            var ctx = vm.Context ?? throw new InvalidOperationException("Context missing.");
            var (livePx, liveW, liveH) = await ctx.CaptureFramebufferAsync();
            SaveRgbaJpg(livePx, liveW, liveH, Path.Combine(scopeDir, "lobby_live_ruby.jpg"), 88);
            FLog($"LIVE_RUBY_SHOT: {liveW}x{liveH} | Outfit={vm.ActiveOutfitId} BB={vm.ActiveBackBlingId} Kicks={vm.ActiveKicksId} Sidekick={vm.ActiveSidekickId}");

            // Save #1 WHILE Emote Slot 0 is actively playing (verifies idle clip is baked independently of live emote!)
            await vm.TriggerEmoteSlotByIndexAsync(0);
            await Task.Delay(350);
            FLog($"PRE_SAVE1_EMOTE_ACTIVE: IsEmotePlaying={vm.IsEmotePlaying} HasAnim={vm.HasAnimation}");
            if (File.Exists(fdatOut)) File.Delete(fdatOut);
            var stats1 = await vm.SaveOrUpdateFdatToPathAsync(fdatOut, existingPathToMerge: null);
            FLog($"FDAT_SAVE1: {stats1.FormatSummary()}");

            // Swap to a 2nd outfit & UPDATE the SAME .fdat in-place (test raw copy-through + dedup!)
            var outfit2Opt = LobbyCosmeticHelper.GetCatalogOptions("outfit", UEParse.Provider)
                .FirstOrDefault(o => !o.Id.Equals(outfit1Id, StringComparison.OrdinalIgnoreCase) && o.Id.Contains("_F_", StringComparison.OrdinalIgnoreCase))
                ?? LobbyCosmeticHelper.GetCatalogOptions("outfit", UEParse.Provider)
                    .FirstOrDefault(o => !o.Id.Equals(outfit1Id, StringComparison.OrdinalIgnoreCase));
            var outfit2Id = outfit2Opt?.Id ?? string.Empty;
            if (outfit2Opt is not null)
            {
                vm.LockerPickerMode = "Outfit";
                await vm.ApplyLockerSelectionAsync(outfit2Opt);
                await Task.Delay(900);
                var stats2 = await vm.SaveOrUpdateFdatToPathAsync(fdatOut, existingPathToMerge: fdatOut);
                FLog($"FDAT_UPDATE2: {stats2.FormatSummary()}");
            }

            // Verify manifest on disk
            var peekSw = Stopwatch.StartNew();
            var m = FdatReader.PeekManifest(fdatOut);
            peekSw.Stop();
            FLog($"FDAT_PEEK: {peekSw.ElapsedMilliseconds}ms | Outfits={m.CountByCategory("outfit")} BB={m.CountByCategory("backbling")} Kicks={m.CountByCategory("kicks")} Sidekicks={m.CountByCategory("sidekick")} Emotes={m.CountByCategory("emote")} Wheel={m.EmoteWheelSlots.Count} LastOutfit={m.LastLoadout.OutfitId}");

            // Strict offline verification (UEParse.Provider = null!)
            var savedProvider = UEParse.Provider;
            try
            {
                UEParse.Provider = null;
                var hasFlobby = !string.IsNullOrWhiteSpace(flobbyIn) && File.Exists(flobbyIn);
                var hasFpmap = !string.IsNullOrWhiteSpace(fpmapIn) && File.Exists(fpmapIn);

                if (hasFlobby)
                {
                    var loadSw = Stopwatch.StartNew();
                    await vm.LoadFlobbySnapshotAsync(flobbyIn!, enterGameMode: hasFpmap, gameMapPath: hasFpmap ? fpmapIn : null, fdatPath: fdatOut);
                    loadSw.Stop();
                    await Task.Delay(350);
                    var ovAutoShown = false;
                    await TaskService.RunDispatcherAsync(() => ovAutoShown = viewer.LobbyOverlayWindow?.IsVisible == true);
                    FLog($"FLOBBY_UI_AUTO_SHOW: ShowLobbyUi={vm.ShowLobbyUi} OverlayVisible={ovAutoShown}");
                    if (!vm.ShowLobbyUi || !ovAutoShown)
                        throw new InvalidOperationException($"Bug A regression: Lobby UI overlay did not auto-show after .flobby load! ShowLobbyUi={vm.ShowLobbyUi} OverlayVisible={ovAutoShown}");
                    await TaskService.RunDispatcherAsync(() => vm.ShowLobbyUi = false);
                    await Task.Delay(800);
                    var (o2Px, o2W, o2H) = await ctx.CaptureFramebufferAsync();
                    SaveRgbaJpg(o2Px, o2W, o2H, Path.Combine(scopeDir, "lobby_offline_fdat_outfit2.jpg"), 88);
                    FLog($"OFFLINE_LOAD_OUTFIT2: {loadSw.ElapsedMilliseconds}ms | Outfit={vm.ActiveOutfitId} BB={vm.ActiveBackBlingId} Kicks={vm.ActiveKicksId} Sidekick={vm.ActiveSidekickId} RAM={GetRamMb()}MB");

                    // Switch back to Ruby from .fdat strictly offline!
                    var switched = await vm.TrySpawnCosmeticFromFdatAsync("outfit", outfit1Id);
                    if (!string.IsNullOrWhiteSpace(bbOpt?.Id)) await vm.TrySpawnCosmeticFromFdatAsync("backbling", bbOpt.Id);
                    if (!string.IsNullOrWhiteSpace(kicksOpt?.Id)) await vm.TrySpawnCosmeticFromFdatAsync("kicks", kicksOpt.Id);
                    await Task.Delay(700);
                    var (rPx, rW, rH) = await ctx.CaptureFramebufferAsync();
                    SaveRgbaJpg(rPx, rW, rH, Path.Combine(scopeDir, "lobby_offline_fdat_ruby.jpg"), 88);
                    FLog($"OFFLINE_SWITCH_RUBY: ok={switched} ActiveOutfit={vm.ActiveOutfitId} BB={vm.ActiveBackBlingId} Kicks={vm.ActiveKicksId}");

                    // Inspect initial offline idle animations for BOTH outfit and sidekick!
                    string InspectBaked(string label)
                    {
                        string oClip = "none", sClip = "none";
                        float oT = -1f, sT = -1f;
                        void Walk(FortnitePorting.Rendering.Actors.Actor a, bool inComp)
                        {
                            var isComp = inComp || a.Components.Any(c => c.Name == "LobbyCompanionRoot");
                            if (a is FortnitePorting.Rendering.Actors.MeshActor ma && ma.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent sk)
                            {
                                var nm = sk.Renderer.Pose.ActiveBakedClip?.Name ?? "NULL";
                                if (isComp)
                                {
                                    if (sClip == "none") { sClip = nm; sT = sk.Renderer.Pose.Time; }
                                }
                                else if (oClip == "none")
                                {
                                    oClip = nm;
                                    oT = sk.Renderer.Pose.Time;
                                }
                            }
                            foreach (var ch in a.Children) Walk(ch, isComp);
                        }
                        Walk(vm.PreviewRoot, false);
                        return $"{label}: outfit={oClip}@{oT:0.00}s sidekick={sClip}@{sT:0.00}s";
                    }
                    FLog(InspectBaked("OFFLINE_IDLE_T0"));
                    await Task.Delay(450);
                    FLog(InspectBaked("OFFLINE_IDLE_T1"));
                    if (vm.IsEmotePlaying)
                        throw new InvalidOperationException("Offline .fdat outfit unexpectedly started playing an emote instead of Lobby idle!");

                    // Play Emote Slot 0 offline, then StopEmote -> MUST return to idle (NOT T-pose / NULL!)
                    await vm.TriggerEmoteSlotByIndexAsync(0);
                    await Task.Delay(500);
                    FLog($"OFFLINE_EMOTE_SLOT0: IsEmotePlaying={vm.IsEmotePlaying} HasAnim={vm.HasAnimation} | {InspectBaked("DURING_EMOTE")}");
                    await TaskService.RunDispatcherAsync(() => vm.StopEmote());
                    await Task.Delay(450);
                    var afterStopStr = InspectBaked("AFTER_STOP");
                    FLog($"OFFLINE_AFTER_STOP_EMOTE: IsEmotePlaying={vm.IsEmotePlaying} | {afterStopStr}");
                    if (!afterStopStr.Contains("_Idle", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"StopEmote did not return offline outfit to its baked Lobby idle clip! Got: {afterStopStr}");

                    // Verify standalone Game Lobby UI shell (Bug #1: zero snapshots + offline!)
                    await vm.EnterStandaloneGameLobbyShellAsync(fdatPath: null);
                    await Task.Delay(300);
                    FLog($"OFFLINE_GAME_SHELL: IsGameSessionActive={vm.IsGameSessionActive} IsLobbySceneActive={vm.IsLobbySceneActive} ShowLobbyUi={vm.ShowLobbyUi}");
                    if (!vm.IsGameSessionActive || !vm.IsLobbySceneActive || !vm.ShowLobbyUi)
                        throw new InvalidOperationException("EnterStandaloneGameLobbyShellAsync did not activate lobby UI shell!");

                    // Reload .flobby + .fdat so transition test runs cleanly
                    await vm.LoadFlobbySnapshotAsync(flobbyIn!, enterGameMode: hasFpmap, gameMapPath: hasFpmap ? fpmapIn : null, fdatPath: fdatOut);
                    await TaskService.RunDispatcherAsync(() => vm.ShowLobbyUi = false);
                    await Task.Delay(500);

                    // Transition to .fpmap & verify daytime sky reset!
                    if (hasFpmap)
                    {
                        var mSw = Stopwatch.StartNew();
                        await vm.LaunchMatchFromLobbyAsync();
                        mSw.Stop();
                        ctx.EnqueueCommand(() =>
                        {
                            if (vm.Scene?.ActiveCamera is { } cam)
                                ApplyCameraPose(cam, -332.0, 20.0, 175.0, 130.0, -14.0);
                        });
                        await Task.Delay(700);
                        var (mPx, mW, mH) = await ctx.CaptureFramebufferAsync();
                        SaveRgbaJpg(mPx, mW, mH, Path.Combine(scopeDir, "match_from_lobby_v4276.jpg"), 88);
                        FLog($"OFFLINE_MATCH_LAUNCH: {mSw.ElapsedMilliseconds}ms | InMatch={vm.IsGameInMatch} TodH={vm.TimeOfDayHours:0.00} Preset={vm.TimeOfDayPresetIndex} RAM={GetRamMb()}MB");
                    }
                }
            }
            finally
            {
                UEParse.Provider = savedProvider;
            }

            // Hybrid check: .fdat item loads from .fdat even while live provider is mounted!
            if (!string.IsNullOrWhiteSpace(flobbyIn) && File.Exists(flobbyIn))
            {
                await vm.LoadFlobbySnapshotAsync(flobbyIn, enterGameMode: false, fdatPath: fdatOut);
                vm.LockerPickerMode = "Outfit";
                await vm.ApplyLockerSelectionAsync(new LobbyCatalogOption(outfit1Id, "Ruby", "outfit"));
                await Task.Delay(400);
                FLog($"HYBRID_CHECK_FDAT_HIT: ActiveOutfit={vm.ActiveOutfitId} HasActiveFdat={vm.HasActiveFdat}");

                var nonFdat = LobbyCosmeticHelper.GetCatalogOptions("outfit", UEParse.Provider!)
                    .FirstOrDefault(o => !o.Id.Equals(outfit1Id, StringComparison.OrdinalIgnoreCase) && !o.Id.Equals(outfit2Id, StringComparison.OrdinalIgnoreCase));
                if (nonFdat is not null)
                {
                    await vm.ApplyLockerSelectionAsync(nonFdat);
                    await Task.Delay(500);
                    FLog($"HYBRID_CHECK_LIVE_FALLBACK: Requested={nonFdat.Id} ActiveOutfit={vm.ActiveOutfitId}");
                }
            }

            File.WriteAllText(Path.Combine(scopeDir, "fdat_report.txt"), sb.ToString());
        }
        catch (Exception ex)
        {
            FLog($"ERROR: {ex}");
            File.WriteAllText(Path.Combine(scopeDir, "fdat_report.txt"), sb.ToString());
            Environment.Exit(1);
        }
    }
}
