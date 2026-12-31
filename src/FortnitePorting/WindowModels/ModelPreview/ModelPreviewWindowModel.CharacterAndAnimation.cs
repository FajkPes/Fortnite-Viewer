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
    private void RebuildLobbyPoses(UAnimationAsset? activeAnimation)
    {
        _syncingPosePicker = true;
        try
        {
            var list = new List<LobbyPoseOption>
            {
                new("T-Pose (Bind Pose)", null)
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_characterSignatureMontage is not null && seen.Add(_characterSignatureMontage.Name))
            {
                list.Add(new LobbyPoseOption($"Character Lobby — {_characterSignatureMontage.Name}", _characterSignatureMontage));
            }

            foreach (var montage in _ueParse.MaleLobbyMontages)
            {
                if (seen.Add(montage.Name))
                    list.Add(new LobbyPoseOption($"Male Lobby — {montage.Name}", montage));
            }

            foreach (var montage in _ueParse.FemaleLobbyMontages)
            {
                if (seen.Add(montage.Name))
                    list.Add(new LobbyPoseOption($"Female Lobby — {montage.Name}", montage));
            }

            LobbyPoses = new ObservableCollection<LobbyPoseOption>(list);

            if (activeAnimation is UAnimMontage activeMontage)
            {
                SelectedLobbyPose = LobbyPoses.FirstOrDefault(p =>
                    p.Montage is not null && string.Equals(p.Montage.Name, activeMontage.Name, StringComparison.OrdinalIgnoreCase));
            }
            else if (activeAnimation is null)
            {
                SelectedLobbyPose = LobbyPoses.FirstOrDefault();
            }
            else
            {
                SelectedLobbyPose = null;
            }
        }
        finally
        {
            _syncingPosePicker = false;
        }
    }

    partial void OnSelectedBackgroundChanged(BackgroundPresetOption value) => SyncRenderSettingsToScene();
    partial void OnUseTexturesChanged(bool value)
    {
        SyncRenderSettingsToScene();
        if (value && _hasDeferredMaterials && !_suppressUseTexturesHandler && !IsLoading)
        {
            LoadDeferredWorldMaterialsAsync();
        }
    }


    private void ApplyCharacterDragTransform(Vector3? extraOffset = null)
    {
        var totalOffset = _characterDragOffset + (extraOffset ?? Vector3.Zero);
        var rotQuat = Quaternion.FromAxisAngle(Vector3.UnitY, MathHelper.DegreesToRadians(_characterDragYaw));
        if (PreviewRoot is not null && !HasMapTerrainSource
            && PreviewRoot.Components.OfType<SpatialComponent>().FirstOrDefault() is { } rootSpatial)
        {
            rootSpatial.Transform = new Transform { Position = totalOffset, Rotation = rotQuat, Scale = Vector3.One };
            return;
        }
        for (var i = 0; i < _skeletalActors.Count; i++)
        {
            var actor = _skeletalActors[i];
            if (actor.MeshComponent is { } mc)
            {
                mc.Transform = new Transform { Position = totalOffset, Rotation = rotQuat, Scale = mc.Transform.Scale };
            }
        }
    }

    [RelayCommand]
    public void ToggleCharacterDrag()
    {
        var meshSys = Scene?.ActorManager.GetSystem<FortnitePorting.Rendering.Systems.MeshRenderSystem>();
        var hasSelectedObj = meshSys is { SelectedInspectEntryIndex: >= 0 };
        if (!hasSelectedObj && (!HasSkeletalMesh || HasMapTerrainSource)) return;
        EnableCharacterDrag = !EnableCharacterDrag;
    }

    [RelayCommand]
    public void ResetCharacterPosition()
    {
        _shakeRemaining = 0f;
        _characterDragOffset = Vector3.Zero;
        _characterDragYaw = 0f;
        Context?.EnqueueCommand(() =>
        {
            ApplyCharacterDragTransform();
            foreach (var skel in _skeletalActors)
            {
                if (skel.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent skComp)
                    skComp.Renderer.Pose.DynamicBones.Reset();
            }
        });
    }

    [RelayCommand]
    public void ShakeCharacter()
    {
        if (!HasSkeletalMesh) return;
        if (!EnableDynamicBones) EnableDynamicBones = true;
        Context?.EnqueueCommand(() =>
        {
            if (_shakeRemaining > 0f) return;
            _shakeRemaining = 0.72f;
            var primary = _skeletalActors.FirstOrDefault();
            if (primary?.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent skComp)
            {
                void ShakeTick(float dt)
                {
                    _shakeRemaining -= dt;
                    if (_shakeRemaining <= 0f)
                    {
                        _shakeRemaining = 0f;
                        ApplyCharacterDragTransform();
                        skComp.Renderer.AfterAnimationUpdate -= ShakeTick;
                        return;
                    }
                    var t = 0.72f - _shakeRemaining;
                    var env = MathF.Sin(MathF.PI * Math.Clamp(_shakeRemaining / 0.72f, 0f, 1f));
                    var impulse = new Vector3(MathF.Sin(t * 24f) * 0.28f * env, MathF.Abs(MathF.Sin(t * 16f)) * 0.06f * env, MathF.Cos(t * 18f) * 0.14f * env);
                    ApplyCharacterDragTransform(impulse);
                }
                skComp.Renderer.AfterAnimationUpdate += ShakeTick;
            }
        });
    }

    partial void OnCameraSpeedChanged(float value)
    {
        if (Scene?.ActiveCamera is not null)
            Scene.ActiveCamera.Speed = Math.Clamp(value, 1f, 2000f);
    }


    public void LoadScene(IEnumerable<UObject> objects, UAnimationAsset? animation = null,
        IEnumerable<MeshExport>? extraExports = null, Vector3? extraExportsOffset = null,
        IEnumerable<MeshExport>? companionExports = null, Vector3? companionOffset = null,
        float companionYawDeg = BlueprintActor.Winterfest4410Stage.CompanionYawDeg,
        UAnimationAsset? companionAnimation = null)
    {
        var objectList = objects as IReadOnlyList<UObject> ?? objects.ToList();
        var extraExportList = extraExports as MeshExport[] ?? extraExports?.ToArray();
        var companionExportList = companionExports as MeshExport[] ?? companionExports?.ToArray();
        // Synchronously reset offline .fdat / Game session state before queueing GL work
        // so callers like GameViewModel can explicitly attach a .fdat right after OpenIn3DViewer() without racing!
        SetActiveFdat(null);
        TaskService.PostDispatcher(() =>
        {
            IsGameSessionActive = false;
            IsGameInMatch = false;
            GameSessionLobbyPath = null;
            GameSessionMapPath = null;
            GameSessionFdatPath = null;
            IsEmotePlaying = false;
            IsLoading = true;
        });
        Context?.EnqueueCommand(() =>
        {
            UObject? primarySkeletalObject = null;
            UObject? firstPreviewObject = null;
            UAnimationAsset? resolvedAnimation = animation;
            var meshCount = 0;
            long triangleCount = 0;
            var isLobbyScene = objectList.Any(o =>
                o.Name.Contains("Lobby", StringComparison.OrdinalIgnoreCase)
                || o.Name.Contains("Frontend", StringComparison.OrdinalIgnoreCase)
                || o.Name.Contains("CozyLodge", StringComparison.OrdinalIgnoreCase)
                || (o.Owner?.Name.Contains("BRLobby", StringComparison.OrdinalIgnoreCase) ?? false)
                || (o.Owner?.Name.Contains("FrontEnd", StringComparison.OrdinalIgnoreCase) ?? false));
            try
            {
                TextureCache.PackageTextureLoader ??= path => _ueParse.Provider?.SafeLoadPackageObject<UTexture2D>(path);
                TextureCache.PackageCubeTextureLoader ??= path => _ueParse.Provider?.SafeLoadPackageObject<UTextureCube>(path);
                FortnitePorting.Rendering.Animation.Pose.SkeletalPoseEvaluator.PackageAnimSequenceLoader ??= path => _ueParse.Provider?.SafeLoadPackageObject<UAnimSequence>(path);
                FortniteCmsCache.ExternalImageDecoder ??= DecodeExternalImageToTexture2D;
                BlueprintActor.StaticMeshLoader ??= path => _ueParse.Provider?.SafeLoadPackageObject<UStaticMesh>(path);
                Scene.DebugLights.Clear();
                Scene.DebugCameras.Clear();
                Scene.ActiveGrassOcclusionGrid = null;
                Scene.ActiveDebugBodyColliders.Clear();
                Scene.GrassInteractionStats = default;
                ClearSceneAndReleaseMemory(clearCaches: true);

                var placementOffset = Vector3.Zero;

                foreach (var obj in objectList)
                {
                    switch (obj)
                    {
                        case UStaticMesh staticMesh:
                        {
                            firstPreviewObject ??= staticMesh;
                            var actor = new MeshActor(staticMesh, new Transform { Position = placementOffset });
                            var boundingBoxSize = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                            placementOffset.X += boundingBoxSize.X * 0.01f + 1;
                            PreviewRoot.Children.Add(actor);
                            meshCount++;
                            triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                            break;
                        }
                        case USkeletalMesh skeletalMesh:
                        {
                            firstPreviewObject ??= skeletalMesh;
                            primarySkeletalObject ??= skeletalMesh;
                            var actor = new MeshActor(skeletalMesh, new Transform { Position = placementOffset },
                                animation);
                            var boundingBoxSize = actor.MeshComponent.Renderer.BoundingBox.GetSize();
                            placementOffset.X += boundingBoxSize.X * 0.01f + 1;
                            PreviewRoot.Children.Add(actor);
                            _skeletalActors.Add(actor);
                            _primarySkeletalActor ??= actor;
                            meshCount++;
                            triangleCount += actor.MeshComponent.Renderer.IndexCount / 3;
                            break;
                        }
                        case ULevel level:
                        {
                            firstPreviewObject ??= level;
                            TaskService.PostDispatcher(() => IsLoadingWorld = true);
                            var worldActor = new WorldActor(level, progressHandler: progress =>
                            {
                                var cur = progress.Current;
                                var tot = progress.Total;
                                var nm = progress.Name;
                                TaskService.PostDispatcher(() =>
                                {
                                    LoadCount = cur;
                                    TotalCount = tot;
                                    LoadName = nm;
                                });
                            });
                            PreviewRoot.Children.Add(worldActor);
                            TaskService.PostDispatcher(() => IsLoadingWorld = false);
                            break;
                        }
                        default:
                        {
                            if (obj.ExportType.Contains("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase)
                                || obj.ExportType.Equals("SimpleConstructionScript", StringComparison.OrdinalIgnoreCase))
                            {
                                firstPreviewObject ??= obj;
                                var bpActor = new BlueprintActor(obj);
                                PreviewRoot.Children.Add(bpActor);
                                meshCount += bpActor.LoadedMeshCount;
                            }
                            else if (obj.ExportType.Contains("NiagaraSystem", StringComparison.OrdinalIgnoreCase)
                                     || obj.ExportType.Contains("NiagaraEmitter", StringComparison.OrdinalIgnoreCase))
                            {
                                firstPreviewObject ??= obj;
                                var vfxCount = FortnitePorting.Exporting.Context.ExportContext.TryExtractStandaloneNiagaraSystem(obj);
                                if (vfxCount > 0)
                                    TaskService.PostDispatcher(() => ShowVfxParticles = true);
                            }
                            break;
                        }
                    }
                }

                // Optional extra MeshExports (e.g. Ruby standing on the 3D Lobby stage in her real idle pose!)
                if (extraExportList is { Length: > 0 })
                {
                    SpawnStagedExports(
                        extraExportList,
                        "LobbyCharacterRoot",
                        extraExportsOffset ?? Vector3.Zero,
                        yawDeg: 0f,
                        overrideAnim: null,
                        isPrimaryCharacter: true,
                        ref firstPreviewObject,
                        ref primarySkeletalObject,
                        ref resolvedAnimation,
                        ref meshCount,
                        ref triangleCount);
                }

                // Optional Sidekick companion (e.g. Bonesy resting beside Leader on the snow stage!)
                if (companionExportList is { Length: > 0 })
                {
                    SpawnStagedExports(
                        companionExportList,
                        "LobbyCompanionRoot",
                        companionOffset ?? BlueprintActor.GetLobbyCompanionStageOffset(objectList.FirstOrDefault()?.Name ?? string.Empty),
                        yawDeg: companionYawDeg,
                        overrideAnim: companionAnimation,
                        isPrimaryCharacter: false,
                        ref firstPreviewObject,
                        ref primarySkeletalObject,
                        ref resolvedAnimation,
                        ref meshCount,
                        ref triangleCount);
                }

                var meshSystem = Scene.ActorManager.GetSystem<MeshRenderSystem>();
                DrainPendingViewerVfxEmitters(meshSystem);
                var (worldCenter, worldRadius) = meshSystem?.GetWorldBounds() ?? (Vector3.Zero, 1f);
                var primaryLobbyName = objectList.FirstOrDefault()?.Name ?? string.Empty;
                var isWinterfest4410 = isLobbyScene && (primaryLobbyName.Contains("4410", StringComparison.OrdinalIgnoreCase)
                                                        || primaryLobbyName.Contains("Winterfest", StringComparison.OrdinalIgnoreCase));
                var isInfinity4400 = isLobbyScene && primaryLobbyName.Contains("4400", StringComparison.OrdinalIgnoreCase);
                var isDesert4300 = isLobbyScene && primaryLobbyName.Contains("4300", StringComparison.OrdinalIgnoreCase);
                if (isWinterfest4410 && Scene.ActiveCamera is { } wfCam)
                {
                    // Exact cooked UE5 camera from LS_Camera_Lobby_NewBR_Creative_Activation_44 (t=204000)
                    // relative to Frontend_Lobby_Background.BP_Season4410Lobby_C_0.DefaultSceneRoot!
                    wfCam.Transform.Position = BlueprintActor.Winterfest4410Stage.CameraPosGl;
                    wfCam.Forward = BlueprintActor.Winterfest4410Stage.CameraForwardGl;
                    wfCam.NearPlane = 0.08f;
                    wfCam.FarPlane = 5000f;
                    _initialCamPos = wfCam.Transform.Position;
                    _initialCamFwd = wfCam.Forward;
                    _initialCamFov = BlueprintActor.Winterfest4410Stage.VerticalFovDeg;
                    _initialCamNear = 0.08f;
                    _initialCamFar = 5000f;
                    Scene.DebugCameras.Add(new DebugCameraGizmo("LS_Camera_Lobby_44", wfCam.Transform.Position, wfCam.Forward, BlueprintActor.Winterfest4410Stage.VerticalFovDeg));
                }
                else if (isDesert4300 && Scene.ActiveCamera is { } d43Cam)
                {
                    d43Cam.Transform.Position = BlueprintActor.Season4300Stage.CameraPosGl;
                    d43Cam.Forward = BlueprintActor.Season4300Stage.CameraForwardGl;
                    d43Cam.NearPlane = 0.08f;
                    d43Cam.FarPlane = 5000f;
                    _initialCamPos = d43Cam.Transform.Position;
                    _initialCamFwd = d43Cam.Forward;
                    _initialCamFov = BlueprintActor.Season4300Stage.VerticalFovDeg;
                    _initialCamNear = 0.08f;
                    _initialCamFar = 5000f;
                    Scene.DebugCameras.Add(new DebugCameraGizmo("Season4300LobbyCam", d43Cam.Transform.Position, d43Cam.Forward, BlueprintActor.Season4300Stage.VerticalFovDeg));
                }
                else if (isLobbyScene && Scene.ActiveCamera is { } genLobbyCam)
                {
                    var stageOff = BlueprintActor.GetLobbyCharacterStageOffset(primaryLobbyName);
                    genLobbyCam.Transform.Position = new Vector3(stageOff.X - 0.22f, stageOff.Y + 1.12f, stageOff.Z + 3.85f);
                    genLobbyCam.LookAt(new Vector3(stageOff.X - 0.18f, stageOff.Y + 0.96f, stageOff.Z - 1.6f));
                    genLobbyCam.NearPlane = 0.08f;
                    genLobbyCam.FarPlane = 5000f;
                    _initialCamPos = genLobbyCam.Transform.Position;
                    _initialCamFwd = genLobbyCam.Forward;
                    _initialCamFov = 34f;
                    _initialCamNear = 0.08f;
                    _initialCamFar = 5000f;
                    Scene.DebugCameras.Add(new DebugCameraGizmo(isInfinity4400 ? "InfinityLobbyCam" : $"{primaryLobbyName}_Cam", genLobbyCam.Transform.Position, genLobbyCam.Forward, 34f));
                }
                else if (meshCount == 0 && firstPreviewObject is not null
                         && (firstPreviewObject.ExportType.Contains("NiagaraSystem", StringComparison.OrdinalIgnoreCase)
                             || firstPreviewObject.ExportType.Contains("NiagaraEmitter", StringComparison.OrdinalIgnoreCase))
                         && Scene.ActiveCamera is { } vfxCam)
                {
                    vfxCam.Transform.Position = new Vector3(0f, 2.2f, 11.5f);
                    vfxCam.LookAt(new Vector3(0f, 1.2f, 0f));
                    _initialCamPos = vfxCam.Transform.Position;
                    _initialCamFwd = vfxCam.Forward;
                    _initialCamFov = CameraFov;
                    _initialCamNear = vfxCam.NearPlane;
                    _initialCamFar = vfxCam.FarPlane;
                }
                else if (Scene.ActiveCamera is { } frCam)
                {
                    frCam.FrameBounds(worldCenter, worldRadius);
                    _initialCamPos = frCam.Transform.Position;
                    _initialCamFwd = frCam.Forward;
                    _initialCamFov = CameraFov;
                    _initialCamNear = frCam.NearPlane;
                    _initialCamFar = frCam.FarPlane;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "3D Viewer LoadScene failed");
            }
            finally
            {
                var primaryObject = primarySkeletalObject ?? firstPreviewObject;
                var hasPreviewContent = firstPreviewObject is not null;
                var capturedMeshCount = meshCount;
                var capturedTriCount = triangleCount;
                var primaryLobbyName = objectList.FirstOrDefault()?.Name ?? string.Empty;
                var isWinterfest4410 = isLobbyScene && (primaryLobbyName.Contains("4410", StringComparison.OrdinalIgnoreCase)
                                                        || primaryLobbyName.Contains("Winterfest", StringComparison.OrdinalIgnoreCase));
                var isInfinity4400 = isLobbyScene && primaryLobbyName.Contains("4400", StringComparison.OrdinalIgnoreCase);
                var isDesert4300 = isLobbyScene && primaryLobbyName.Contains("4300", StringComparison.OrdinalIgnoreCase);

                TaskService.PostDispatcher(() =>
                {
                    IsLoading = false;
                    IsLoadingWorld = false;
                    _isWorldSceneActive = false;
                    _isCustomLobbyEnvActive = isWinterfest4410 || isInfinity4400 || isDesert4300;
                    _isInfinityLobbyEnvActive = isInfinity4400;
                    _isDesert4300LobbyEnvActive = isDesert4300;
                    IsLobbySceneActive = isLobbyScene;
                    ShowLobbyUi = isLobbyScene;
                    NotifySnapshotButtonsChanged();
                    Scene.ActiveLutStrength = isLobbyScene ? 0.55f : 0f;
                    _currentMapInfo = null;
                    HasMapTerrainSource = false;
                    if (isLobbyScene)
                    {
                        ShowGrid = false;
                        LightIntensity = 1.2f;
                        if (isWinterfest4410)
                        {
                            CameraFov = BlueprintActor.Winterfest4410Stage.VerticalFovDeg;
                            // Default Winterfest lobby to Night (matches real cooked Winterfest night mood + enables live TOD switching!)
                            _suppressTimePresetSync = true;
                            TimeOfDayPresetIndex = (int)ETimeOfDayPreset.Night;
                            TimeOfDayHours = 1.50f;
                            TimeOfDayLabel = "01:30";
                            _suppressTimePresetSync = false;
                        }
                        else if (isDesert4300)
                        {
                            CameraFov = BlueprintActor.Season4300Stage.VerticalFovDeg;
                            _suppressTimePresetSync = true;
                            TimeOfDayPresetIndex = (int)ETimeOfDayPreset.Day;
                            TimeOfDayHours = 12.50f;
                            TimeOfDayLabel = "12:30";
                            _suppressTimePresetSync = false;
                        }
                        else CameraFov = 34f;
                        if (SelectedBackground.Label == "Studio Dark" && BackgroundPresets.Length > 5)
                            SelectedBackground = BackgroundPresets[5]; // Midnight Blue backdrop for 3D lobbies!
                    }
                    SyncRenderSettingsToScene();
                    _characterSignatureMontage = resolvedAnimation as UAnimMontage;
                    CustomDisplayName = null;
                    CustomTypeName = null;
                    PrimaryObject = primaryObject;
                    HasPreviewContent = hasPreviewContent;
                    CurrentAnimation = resolvedAnimation;
                    MeshCount = capturedMeshCount;
                    TriangleCount = capturedTriCount;
                    SceneStatsText = capturedMeshCount > 0 ? FormatStats(capturedMeshCount, capturedTriCount) : string.Empty;
                    RebuildLobbyPoses(resolvedAnimation);
                    SyncFromPose(forceSectionRefresh: true);
                });
            }
        });
    }

    private void SpawnStagedExports(
        MeshExport[] exportList,
        string rootLabel,
        Vector3 stagePos,
        float yawDeg,
        UAnimationAsset? overrideAnim,
        bool isPrimaryCharacter,
        ref UObject? firstPreviewObject,
        ref UObject? primarySkeletalObject,
        ref UAnimationAsset? resolvedAnimation,
        ref int meshCount,
        ref long triangleCount,
        bool isAttachment = false)
    {
        var savedPrimaryActor = _primarySkeletalActor;
        var savedPrimaryObj = primarySkeletalObject;
        var savedResolvedAnim = resolvedAnimation;
        var startSkelIdx = _skeletalActors.Count;
        var rot = MathF.Abs(yawDeg) > 0.001f
            ? Quaternion.FromAxisAngle(Vector3.UnitY, yawDeg * (MathF.PI / 180f))
            : Quaternion.Identity;

        foreach (var me in exportList)
        {
            var exportAnim = overrideAnim ?? me.Animation?.SourceAnimation;
            if (isPrimaryCharacter)
            {
                resolvedAnimation ??= exportAnim;
                Log.Information("[LOBBY_IDLE_PICK] '{Name}' -> anim='{Anim}'", me.Name, exportAnim?.Name ?? "null");
            }
            var swapMats = new Dictionary<string, UMaterialInterface>(StringComparer.OrdinalIgnoreCase);
            foreach (var ov in me.OverrideMaterials)
            {
                if (ov.Material?.SourceMaterial is not null && !string.IsNullOrWhiteSpace(ov.MaterialNameToSwap))
                    swapMats[ov.MaterialNameToSwap] = ov.Material.SourceMaterial;
            }
            var effectiveMeshes = ResolveEffectiveMeshes(me);
            var outfitCtx = new OutfitSpawnContext();
            PopulateOutfitContext(outfitCtx, me, effectiveMeshes);
            if (isPrimaryCharacter)
            {
                _activeOutfitGender = outfitCtx.BodyGender;
                _activeOutfitBodyType = outfitCtx.BodyType;
            }

            var exportRoot = new Actor(me.Name);
            exportRoot.Components.Add(new SpatialComponent(rootLabel, new Transform { Position = stagePos, Rotation = rot }));
            var maxExtentX = 0f;
            foreach (var em in effectiveMeshes)
            {
                SpawnExportMesh(
                    em,
                    exportRoot,
                    swapMats,
                    exportAnim,
                    lodLevel: 0,
                    skipMaterials: false,
                    isWorldScene: false,
                    ref firstPreviewObject,
                    ref primarySkeletalObject,
                    ref meshCount,
                    ref triangleCount,
                    ref maxExtentX,
                    outfitCtx);
            }
            if (outfitCtx.PrimaryBodyActor?.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent bodyComp)
            {
                outfitCtx.PrimaryBodyActor.IsSnapshotPrimaryBody = true;
                if (outfitCtx.PrimaryHeadActor is not null)
                    outfitCtx.PrimaryHeadActor.IsSnapshotPrimaryHead = true;
                if (isPrimaryCharacter)
                    _primarySkeletalActor = outfitCtx.PrimaryBodyActor;
                Func<IReadOnlyList<(Vector3 Center, float Radius)>> colliderProvider = () =>
                {
                    _sharedBodyColliders.Clear();
                    bodyComp.Renderer.Pose.AppendBodyColliders(bodyComp.WorldMatrix, _sharedBodyColliders);
                    return _sharedBodyColliders;
                };
                var headPoseCa = (outfitCtx.PrimaryHeadActor?.MeshComponent as FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent)?.Renderer.Pose;
                var pendingActorsCa = new HashSet<MeshActor>(outfitCtx.PendingAttachments.Select(p => p.Actor));
                for (var si = startSkelIdx; si < _skeletalActors.Count; si++)
                {
                    var skActor = _skeletalActors[si];
                    if (!ReferenceEquals(skActor, outfitCtx.PrimaryBodyActor)
                        && skActor.MeshComponent is FortnitePorting.Rendering.Components.Mesh.SkeletalMeshComponent partComp)
                    {
                        partComp.Renderer.ExternalColliderProvider = colliderProvider;
                        if (!pendingActorsCa.Contains(skActor))
                        {
                            partComp.Renderer.Pose.GroundOffsetSource = bodyComp.Renderer.Pose;
                            bodyComp.Renderer.AfterAnimationUpdate += _ => partComp.Renderer.RefreshGroundOffsetFromSource();
                        }
                    }
                }
                foreach (var (attachActor, sockName, attachMeta) in outfitCtx.PendingAttachments)
                {
                    var isBpAttach = attachActor.Name.Contains("Backpack", StringComparison.OrdinalIgnoreCase)
                                     || sockName.Contains("backpack", StringComparison.OrdinalIgnoreCase)
                                     || sockName.Contains("cape", StringComparison.OrdinalIgnoreCase);
                    attachActor.SnapshotAttachInfo = new SocketAttachInfo(
                        attachMeta?.Socket,
                        sockName,
                        attachMeta?.AttachToSocket ?? true,
                        isBpAttach,
                        attachMeta is ExportHatMeta || !isBpAttach);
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
                                headPoseCa))
                        {
                            attachActor.MeshComponent.Transform = new Transform(tf);
                        }
                    }
                    UpdateAttach();
                    bodyComp.Renderer.AfterAnimationUpdate += _ => UpdateAttach();
                }
            }
            PreviewRoot.Children.Add(exportRoot);
            me.Meshes.Clear();
            me.OverrideMaterials.Clear();
            me.OverrideParameters.Clear();
            me.OverrideMorphTargets.Clear();
            me.SourceAsset = null;
        }

        if (!isPrimaryCharacter)
        {
            if (!isAttachment)
            {
                for (var si = startSkelIdx; si < _skeletalActors.Count; si++)
                    _companionSkeletalActors.Add(_skeletalActors[si]);
            }
            _primarySkeletalActor = savedPrimaryActor;
            primarySkeletalObject = savedPrimaryObj;
            resolvedAnimation = savedResolvedAnim;
            if (overrideAnim is not null)
            {
                for (var si = startSkelIdx; si < _skeletalActors.Count; si++)
                {
                    try
                    {
                        _skeletalActors[si].Play(overrideAnim);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning("Could not play companion animation '{Anim}' on '{Actor}': {Message}", overrideAnim.Name, _skeletalActors[si].Name, ex.Message);
                    }
                }
            }
        }
    }

    private static FortnitePorting.Rendering.Data.Textures.Texture2D? DecodeExternalImageToTexture2D(string filePath, int maxDim)
    {
        using var src = SkiaSharp.SKBitmap.Decode(filePath);
        if (src is null) return null;
        var w = src.Width;
        var h = src.Height;
        SkiaSharp.SKBitmap? resized = null;
        if (Math.Max(w, h) > maxDim && maxDim > 0)
        {
            var scale = maxDim / (float)Math.Max(w, h);
            w = Math.Max(1, (int)Math.Round(w * scale));
            h = Math.Max(1, (int)Math.Round(h * scale));
            resized = src.Resize(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul), SkiaSharp.SKFilterQuality.High);
        }
        var target = resized ?? src;
        SkiaSharp.SKBitmap? rgbaBmp = null;
        if (target.ColorType != SkiaSharp.SKColorType.Rgba8888)
        {
            rgbaBmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul));
            target.CopyTo(rgbaBmp, SkiaSharp.SKColorType.Rgba8888);
            target = rgbaBmp;
        }
        var pixels = target.Bytes;
        resized?.Dispose();
        rgbaBmp?.Dispose();
        var tex = new FortnitePorting.Rendering.Data.Textures.Texture2D(
            w, h, pixels,
            OpenTK.Graphics.OpenGL.InternalFormat.Rgba8,
            OpenTK.Graphics.OpenGL.PixelFormat.Rgba,
            OpenTK.Graphics.OpenGL.PixelType.UnsignedByte)
        {
            IsSrgb = true,
            AssetPath = filePath,
            DebugName = Path.GetFileNameWithoutExtension(filePath)
        };
        tex.Generate();
        OpenTK.Graphics.OpenGL.GL.BindTexture(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, tex.TextureHandle);
        OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureWrapS, (int)OpenTK.Graphics.OpenGL.TextureWrapMode.ClampToEdge);
        OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureWrapT, (int)OpenTK.Graphics.OpenGL.TextureWrapMode.ClampToEdge);
        OpenTK.Graphics.OpenGL.GL.BindTexture(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, 0);
        FortnitePorting.Rendering.Data.Textures.Texture.ResetUnitBindCache();
        return tex;
    }

    private void OnAnimationUiTick(object? sender, EventArgs e)
    {
        if (_isScrubbing) return;
        SyncFromPose();
    }

    private void SyncFromPose(bool forceSectionRefresh = false)
    {
        _syncingUi = true;
        try
        {
            var actor = _primarySkeletalActor;
            if (actor is null)
            {
                if (_animationUiTimer.IsEnabled)
                    _animationUiTimer.Stop();
                HasSkeletalMesh = false;
                HasAnimation = false;
                IsPlaying = false;
                Time = 0f;
                Duration = 1f;
                SelectedSection = null;
                if (Sections.Count > 0)
                    Sections = [];
                return;
            }

            HasSkeletalMesh = true;
            HasAnimation = actor.HasAnimation;
            IsPlaying = actor.IsPlaying;
            Time = actor.Time;
            Duration = Math.Max(actor.Duration, 0.001f);

            var shouldTick = actor.HasAnimation && actor.IsPlaying;
            if (shouldTick && !_animationUiTimer.IsEnabled)
                _animationUiTimer.Start();
            else if (!shouldTick && _animationUiTimer.IsEnabled)
                _animationUiTimer.Stop();

            RefreshSections(actor, forceSectionRefresh);
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void RefreshSections(MeshActor actor, bool force)
    {
        var actorSections = actor.Sections;
        var namesChanged = force || Sections.Count != actorSections.Count;
        if (!namesChanged)
        {
            for (var i = 0; i < actorSections.Count; i++)
            {
                if (!string.Equals(Sections[i].Name, actorSections[i].Name, StringComparison.Ordinal))
                {
                    namesChanged = true;
                    break;
                }
            }
        }

        if (namesChanged)
        {
            SelectedSection = null;
            var rebuilt = new ObservableCollection<AnimSectionItem>();
            for (var i = 0; i < actorSections.Count; i++)
                rebuilt.Add(CreateSectionItem(actorSections[i]));
            Sections = rebuilt;
        }

        var sectionName = actor.CurrentSectionName;
        if (SelectedSection is null || !string.Equals(SelectedSection.Name, sectionName, StringComparison.OrdinalIgnoreCase))
        {
            AnimSectionItem? match = null;
            for (var i = 0; i < Sections.Count; i++)
            {
                if (string.Equals(Sections[i].Name, sectionName, StringComparison.OrdinalIgnoreCase))
                {
                    match = Sections[i];
                    break;
                }
            }
            SelectedSection = match;
        }
    }

    private static AnimSectionItem CreateSectionItem(AnimMontageSection section)
    {
        var span = Math.Max(section.AnimEndTime - section.AnimStartTime, 0f);
        var rate = Math.Abs(section.PlayRate) < 1e-6f ? 1f : Math.Abs(section.PlayRate);
        var duration = span / rate;

        return new AnimSectionItem(section.Name, $"{duration:0.00}s");
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        var actor = _primarySkeletalActor;
        if (actor is null || !actor.HasAnimation) return;

        var shouldPause = actor.IsPlaying;
        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
            {
                if (!skel.HasAnimation) continue;
                if (shouldPause) skel.Pause();
                else skel.Resume();
            }

            TaskService.PostDispatcher(() => SyncFromPose());
        });
    }

    [RelayCommand]
    public void ClearAnimation()
    {
        if (_skeletalActors.Count == 0) return;

        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
                skel.Stop();

            TaskService.PostDispatcher(() =>
            {
                CurrentAnimation = null;
                SelectedSection = null;
                Sections = [];
                _syncingPosePicker = true;
                SelectedLobbyPose = LobbyPoses.FirstOrDefault();
                _syncingPosePicker = false;
                SyncFromPose(forceSectionRefresh: true);
            });
        });
    }

    private string? GetDefaultAnimationStartPath()
    {
        var path = CurrentAnimation?.Owner?.Name
                   ?? _characterSignatureMontage?.Owner?.Name
                   ?? _ueParse.MaleLobbyMontages.FirstOrDefault()?.Owner?.Name
                   ?? _ueParse.FemaleLobbyMontages.FirstOrDefault()?.Owner?.Name;

        if (!string.IsNullOrWhiteSpace(path))
            return path.TrimStart('/');

        return "FortniteGame/Plugins/GameFeatures/BRCosmetics/Content/Animation/Game/MainPlayer/Menu/BR/Male_commando_Idle_01_M";
    }

    [RelayCommand]
    public async Task SelectAnimationAsync()
    {
        if (_primarySkeletalActor is null) return;

        var startPath = GetDefaultAnimationStartPath();
        if (await FilePickerWindow.OpenBrowserAsync("Select Animation", startPath) is not { Length: > 0 } paths)
            return;

        var animPath = Exporter.FixPath(paths[0]);
        var animation = await _ueParse.Provider.SafeLoadPackageObjectAsync<UAnimationAsset>(animPath);
        animation ??= await _ueParse.Provider.SafeLoadPackageObjectAsync(animPath) as UAnimationAsset;
        if (animation is null)
        {
            Info.Message("3D Viewer", "Selected file is not a valid animation asset.",
                severity: InfoBarSeverity.Warning);
            return;
        }

        ApplyAnimation(animation);
    }

    public void ApplyAnimation(UAnimationAsset animation)
    {
        if (_skeletalActors.Count == 0) return;

        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
            {
                if (_companionSkeletalActors.Contains(skel)) continue;
                try
                {
                    skel.Play(animation);
                }
                catch (Exception ex)
                {
                    Log.Warning("Could not apply animation to {Name}: {Message}", skel.Name, ex.Message);
                }
            }

            TaskService.PostDispatcher(() =>
            {
                CurrentAnimation = animation;
                OnAnimationStateChangedForLobby(animation);
                SyncFromPose(forceSectionRefresh: true);
            });
        });
    }

    public void JumpToSection(string? sectionName)
    {
        if (_syncingUi) return;

        if (_skeletalActors.Count == 0 || string.IsNullOrWhiteSpace(sectionName)) return;

        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
            {
                if (skel.HasAnimation)
                    skel.JumpToSection(sectionName);
            }
            TaskService.PostDispatcher(() => SyncFromPose());
        });
    }

    public void BeginScrub()
    {
        if (_isScrubbing) return;
        _isScrubbing = true;

        var actor = _primarySkeletalActor;
        if (actor is null || !actor.HasAnimation) return;

        _wasPlayingBeforeScrub = actor.IsPlaying;
        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
                if (skel.HasAnimation) skel.Pause();
            TaskService.PostDispatcher(() => SyncFromPose());
        });
    }

    public void EndScrub()
    {
        if (!_isScrubbing) return;
        _isScrubbing = false;

        var shouldResume = _wasPlayingBeforeScrub;
        _wasPlayingBeforeScrub = false;

        if (_skeletalActors.Count == 0 || !shouldResume)
        {
            SyncFromPose();
            return;
        }

        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
                if (skel.HasAnimation) skel.Resume();
            TaskService.PostDispatcher(() => SyncFromPose());
        });
    }

    public void ScrubTo(float time)
    {
        if (_syncingUi || !_isScrubbing) return;

        if (_skeletalActors.Count == 0) return;

        Time = time;
        Context?.EnqueueCommand(() =>
        {
            foreach (var skel in _skeletalActors)
                if (skel.HasAnimation) skel.Seek(time);
        });
    }

    // ==================== USD SCENE EXPORTER (.usda) ====================
    [ObservableProperty] private bool _usdIncludeModels = true;
    [ObservableProperty] private bool _usdExportModelTextures = true;
    [ObservableProperty] private int _usdModelTexResIndex = 1; // 0=512, 1=1024, 2=2048, 3=4096
    [ObservableProperty] private int _usdModelTexChannelsIndex = 1; // 0=BaseColor Only, 1=Full PBR
    [ObservableProperty] private bool _usdIncludeTerrain = true;
    [ObservableProperty] private int _usdTerrainMipIndex = 2; // 0=Mip0, 1=Mip1, 2=Mip2, 3=Mip3
    [ObservableProperty] private int _usdTerrainTexModeIndex = 0; // 0=Baked (Viewport), 1=Raw Weightlayers, 2=None
    [ObservableProperty] private int _usdTerrainBakedResIndex = 1; // 0=1024, 1=2048, 2=4096
    [ObservableProperty] private bool _usdIncludeHlods = false;
    [ObservableProperty] private bool _isExportingUsd;
    [ObservableProperty] private double _usdExportProgress;
    [ObservableProperty] private string _usdExportStatusText = string.Empty;

    public static string[] UsdModelTexResOptions { get; } = ["512 px", "1024 px (1K)", "2048 px (2K)", "4096 px (4K)"];
    public static string[] UsdModelTexChannelOptions { get; } = ["BaseColor Only", "Full PBR (BaseColor + Rough + Metal + Normal + Alpha)"];
    public static string[] UsdTerrainMipOptions { get; } = ["Mip 0 (Ultra)", "Mip 1 (High)", "Mip 2 (Medium)", "Mip 3 (Low)"];
    public static string[] UsdTerrainTexModeOptions { get; } = ["Baked (Viewport Slope + Weights)", "Raw Weightlayers (Unbaked)", "None (Mesh Only)"];
    public static string[] UsdTerrainBakedResOptions { get; } = ["1024 px (1K)", "2048 px (2K)", "4096 px (4K)"];

    [RelayCommand]
    private async Task ExportSceneToUsd()
    {
        if (IsExportingUsd || Context is null || Scene is null) return;
        IsExportingUsd = true;
        UsdExportProgress = 2;
        UsdExportStatusText = "Preparing USD export...";

        try
        {
            // Ensure terrain is loaded at requested Mip level when IncludeTerrain is checked
            if (UsdIncludeTerrain && HasMapTerrainSource)
            {
                var targetMip = Math.Clamp(UsdTerrainMipIndex, 0, 3);
                var matchingOpt = TerrainQualityOptions.FirstOrDefault(o => o.MipLevel == targetMip);
                if (!ShowTerrain || (matchingOpt is not null && SelectedTerrainQuality?.MipLevel != targetMip))
                {
                    UsdExportStatusText = $"Loading terrain mesh (Mip {targetMip})...";
                    if (matchingOpt is not null) SelectedTerrainQuality = matchingOpt;
                    if (!ShowTerrain) ShowTerrain = true;
                    await Task.Delay(150);
                    for (var i = 0; i < 160 && IsLoadingTerrain; i++)
                        await Task.Delay(150);
                }
            }

            var modelRes = UsdModelTexResIndex switch { 0 => 512, 2 => 2048, 3 => 4096, _ => 1024 };
            var terrainRes = UsdTerrainBakedResIndex switch { 0 => 1024, 2 => 4096, _ => 2048 };
            var opts = new FortnitePorting.Exporting.UsdExportOptions
            {
                IncludeModels = UsdIncludeModels,
                ExportModelTextures = UsdExportModelTextures,
                ModelTextureResolution = modelRes,
                FullPbrChannels = UsdModelTexChannelsIndex == 1,
                IncludeTerrain = UsdIncludeTerrain,
                TerrainTextureMode = UsdTerrainTexModeIndex,
                TerrainBakedResolution = terrainRes,
                IncludeHlods = UsdIncludeHlods
            };

            var safeTitle = string.Concat((ObjectDisplayName ?? "FortniteScene").Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            if (string.IsNullOrWhiteSpace(safeTitle)) safeTitle = "FortniteScene";
            var ts = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var exportFolder = Path.Combine(App.ApplicationDataFolder.FullName, "Exports", "USD", $"{safeTitle}_{ts}");
            var outUsdPath = Path.Combine(exportFolder, $"{safeTitle}.usda");

            var (usdPath, meshCount, texCount) = await FortnitePorting.Exporting.UsdSceneExporter.ExportAsync(
                Context,
                Scene,
                outUsdPath,
                opts,
                (pct, msg) => TaskService.PostDispatcher(() =>
                {
                    UsdExportProgress = pct;
                    UsdExportStatusText = msg;
                }));

            UsdExportProgress = 100;
            UsdExportStatusText = $"Exported {meshCount} meshes & {texCount} textures -> {Path.GetFileName(usdPath)}";
            OpenSpecificFolder(exportFolder);
        }
        catch (Exception ex)
        {
            UsdExportStatusText = $"USD export error: {ex.Message}";
        }
        finally
        {
            IsExportingUsd = false;
        }
    }
}
