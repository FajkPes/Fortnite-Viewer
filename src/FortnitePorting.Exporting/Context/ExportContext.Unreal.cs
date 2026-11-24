using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Component.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using FortnitePorting.CUE4Parse.Extensions;
using FortnitePorting.CUE4Parse.Models.Unreal.Lights;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Shared.Extensions;
using Serilog;

namespace FortnitePorting.Exporting.Context;

public partial class ExportContext
{
    // Thread-safe caches for 3D Viewer world streaming: avoids deserializing the same BlueprintGeneratedClass
    // and UStaticMesh from .utoc 5x-25x times across repeated walls/trees/props (massive speedup + far less LOH garbage!).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, UObject?> ViewerBlueprintCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> ViewerEmptyBlueprintCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh?> ViewerStaticMeshCache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearViewerBlueprintCaches()
    {
        ViewerBlueprintCache.Clear();
        ViewerEmptyBlueprintCache.Clear();
        ViewerStaticMeshCache.Clear();
    }

    internal global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh? LoadStaticMeshFast(FPackageIndex? meshIdx)
    {
        if (meshIdx is null || meshIdx.IsNull) return null;
        if (!Meta.ExportLocation.IsViewer)
            return meshIdx.LoadOrDefault<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();

        var path = meshIdx.ResolvedObject?.GetPathName();
        if (string.IsNullOrEmpty(path))
            return meshIdx.LoadOrDefault<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();

        if (ViewerStaticMeshCache.TryGetValue(path, out var cached))
            return cached;

        var loaded = meshIdx.LoadOrDefault<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>();
        if (ViewerStaticMeshCache.Count < 4500)
            ViewerStaticMeshCache.TryAdd(path, loaded);
        return loaded;
    }

    private void AppendCachedBlueprintChildren(ExportMesh exportMesh, UObject actor)
    {
        if (actor.Template?.Load() is not { } template) return;
        var basePath = template.GetPathName().SubstringBeforeLast(".");
        var blueprintPath = $"{basePath}.{basePath.SubstringAfterLast("/")}_C";

        if (Meta.ExportLocation.IsViewer)
        {
            if (ViewerEmptyBlueprintCache.ContainsKey(blueprintPath))
                return;

            var bpClass = ViewerBlueprintCache.GetOrAdd(blueprintPath, path =>
                FileProvider.TryLoadPackageObject(path, out var loaded) ? loaded : null);
            if (bpClass is null)
            {
                ViewerEmptyBlueprintCache.TryAdd(blueprintPath, true);
                return;
            }

            List<ExportObject> cs;
            List<ExportObject> ich;
            // Serialize access to the shared BlueprintGeneratedClass's underlying IoPackage FArchive
            lock (bpClass)
            {
                cs = ConstructionScript(bpClass);
                ich = InheritableComponentHandler(bpClass);
            }
            if (cs.Count == 0 && ich.Count == 0)
            {
                ViewerEmptyBlueprintCache.TryAdd(blueprintPath, true);
                ViewerBlueprintCache.TryRemove(blueprintPath, out _);
                return;
            }

            exportMesh.AddChildren(cs);
            exportMesh.AddChildren(ich);
            return;
        }

        if (FileProvider.TryLoadPackageObject(blueprintPath, out var templateBlueprintGeneratedClass))
        {
            exportMesh.AddChildren(ConstructionScript(templateBlueprintGeneratedClass));
            exportMesh.AddChildren(InheritableComponentHandler(templateBlueprintGeneratedClass));
        }
    }

   public List<ExportMesh> World(UWorld world)
    {
        if (world.PersistentLevel.Load() is not ULevel level) return [];

        var actors = new List<ExportMesh>();
        
        actors.AddRangeIfNotNull(Level(level));

        foreach (var streamingLevelLazy in world.StreamingLevels)
        {
            if (streamingLevelLazy.Load() is not ULevelStreaming levelStreaming) continue;
            if (levelStreaming.WorldAsset?.Load() is not UWorld worldAsset) continue;
            if (worldAsset.PersistentLevel.Load() is not ULevel streamingLevel) continue;
            
            actors.AddRangeIfNotNull(Level(streamingLevel));
        }

        var exportWorldPartition = Meta.WorldFlags.HasFlag(EWorldFlags.WorldPartitionGrids);
        var exportHLODs = Meta.WorldFlags.HasFlag(EWorldFlags.HLODs);
        if ((exportWorldPartition || exportHLODs) && level.GetOrDefault<UObject>("WorldSettings") is { } worldSettings
                                   && worldSettings.GetOrDefault<UObject>("WorldPartition") is { } worldPartition
                                   && worldPartition.GetOrDefault<UObject>("RuntimeHash") is { } runtimeHash)
        {
            if (exportWorldPartition)
                Meta.WorldFlags |= EWorldFlags.Actors;
            
            foreach (var streamingData in runtimeHash.GetOrDefault("RuntimeStreamingData", Array.Empty<FStructFallback>()))
            {
                var cells = new List<FPackageIndex>();
                cells.AddRange(streamingData.GetOrDefault("SpatiallyLoadedCells", Array.Empty<FPackageIndex>()));
                cells.AddRange(streamingData.GetOrDefault("NonSpatiallyLoadedCells", Array.Empty<FPackageIndex>()));

                foreach (var cell in cells)
                {
                    var gridCell = cell.Load();
                    var levelStreaming = gridCell?.GetOrDefault<UObject?>("LevelStreaming");
                    if (levelStreaming is null) continue;

                    var worldAsset = levelStreaming.Get<FSoftObjectPath>("WorldAsset");
                    var subWorld = worldAsset.Load<UWorld>();
                    var subLevel = subWorld.PersistentLevel.Load<ULevel>();
                    if (subLevel is null) continue;
                    
                    actors.AddRangeIfNotNull(Level(subLevel));
                }
            }
            
            foreach (var streamingGrid in runtimeHash.GetOrDefault("StreamingGrids", Array.Empty<FStructFallback>()))
            {
                foreach (var gridLevel in streamingGrid.GetOrDefault("GridLevels", Array.Empty<FStructFallback>()))
                foreach (var layerCell in gridLevel.GetOrDefault("LayerCells", Array.Empty<FStructFallback>()))
                foreach (var gridCell in layerCell.GetOrDefault("GridCells", Array.Empty<UObject>()))
                {
                    var levelStreaming = gridCell.GetOrDefault<UObject?>("LevelStreaming");
                    if (levelStreaming is null) continue;

                    var worldAsset = levelStreaming.Get<FSoftObjectPath>("WorldAsset");
                    var subWorld = worldAsset.Load<UWorld>();
                    var subLevel = subWorld.PersistentLevel.Load<ULevel>();
                    if (subLevel is null) continue;
                    
                    actors.AddRangeIfNotNull(Level(subLevel));
                }

                break;
            }
        }

        return actors;
    }

    private static readonly string[] ViewerSkippedActorKeywords =
    [
        "BlockingVolume", "TriggerVolume", "KillZVolume", "PainCausingVolume",
        "NavMeshBoundsVolume", "PostProcessVolume", "RVTVolume", "WaterBodyExclusionVolume",
        "WaterDisplacementMask", "AnalyticNoiseFog", "ExponentialHeightFog", "FogSheet",
        "SkyAtmosphere", "SkySphere", "LevelBounds", "CullDistanceVolume",
        "LightmassImportanceVolume", "S_Chest_FX", "SmokeSheet", "SimpleCollision",
        "JumpCollision", "Ambient_Cone", "Lightshaft", "LightShaft", "Geyser_FX",
        "WaterSpout", "Whirlpool", "Vortex_Mesh", "Updraft_Mesh", "WaterMonster",
        "S_FX_GeyserCone", "SM_GeyserSpout"
    ];

    private static bool IsViewerSkippedComponentName(string name) =>
        name.Contains("Collider", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Collision", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Interact", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Trigger", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Volume", StringComparison.OrdinalIgnoreCase)
        || name.Contains("ShadowProxy", StringComparison.OrdinalIgnoreCase)
        || name.Contains("SM_FX_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("FX_", StringComparison.OrdinalIgnoreCase)
        || name.Contains("LightPillar", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GlyphBeam", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GamerGlow", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Placeholder", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GeyserCone", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldSkipViewerActorEarly(string actorName, string exportType)
    {
        if (exportType.Contains("Volume", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Audio", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("AmbientSound", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Niagara", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Particle", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("Decal", StringComparison.OrdinalIgnoreCase)
            || exportType.Contains("ReflectionCapture", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("PointLight", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("SpotLight", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("RectLight", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("DirectionalLight", StringComparison.OrdinalIgnoreCase)
            || exportType.Equals("SkyLight", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var kw in ViewerSkippedActorKeywords)
        {
            if (actorName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public List<ExportMesh> Level(ULevel level)
    {
        var actors = new List<ExportMesh>();
        var totalActors = level.Actors.Length;
        var currentActor = 0;
        var isViewer = Meta.ExportLocation.IsViewer;
        
        foreach (var actorLazy in level.Actors)
        {
            if (CancellationToken.IsCancellationRequested) break;
            
            currentActor++;
            if (actorLazy is null || actorLazy.IsNull) continue;

            var actor = actorLazy.Load();
            if (actor is null) continue;
            if (actor.ExportType == "LODActor") continue;
            if (actor.Name.StartsWith("Device_") 
                || actor.Name.StartsWith("VerseDevice_")
                || actor.Name.StartsWith("BP_Device_")) continue;

            if (isViewer)
            {
                if (Meta.WorldFlags == EWorldFlags.Landscape && actor is not ALandscapeProxy)
                    continue;
                if (actor is not ALandscapeProxy && ShouldSkipViewerActorEarly(actor.Name, actor.ExportType))
                    continue;
            }

            // Only log per-actor progress when not in parallel 3D Viewer world export (avoids 137,000+ disk log locks across threads!)
            if (!isViewer)
            {
                Log.Information("Processing {ActorName}: {CurrentActor}/{TotalActors}", actor.Name, currentActor, totalActors);
                Meta.OnUpdateProgress(actor.Name, currentActor, totalActors);
            }
            else if (currentActor == 1 || (currentActor & 63) == 0 || currentActor == totalActors)
            {
                Meta.OnUpdateProgress(actor.Name, currentActor, totalActors);
            }
            actors.AddRangeIfNotNull(Actor(actor));
        }

        return actors;
    } 

    public List<ExportMesh> Actor(UObject actor, bool loadTemplate = true)
    {
        var meshes = new List<ExportMesh>();

        if (Meta.WorldFlags.HasFlag(EWorldFlags.Actors))
        {
            if (Meta.WorldFlags.HasFlag(EWorldFlags.InstancedFoliage) && actor.TryGetValue(out FPackageIndex[] instanceComponents, "InstanceComponents"))
            {
                foreach (var instanceComponentLazy in instanceComponents)
                {
                    if (!instanceComponentLazy.TryLoad<UInstancedStaticMeshComponent>(out var instanceComponent))
                        continue;
                        
                    if (instanceComponent.ExportType == "HLODInstancedStaticMeshComponent") continue;
                    
                    var exportMesh = MeshComponent(instanceComponent);
                    if (exportMesh is null) continue;
                    
                    var instanceTransform = instanceComponent.GetAbsoluteTransform();
                    
                    exportMesh.Location = instanceTransform.Translation;
                    exportMesh.Rotation = instanceTransform.Rotator();
                    exportMesh.Scale = instanceTransform.Scale3D;

                    meshes.Add(exportMesh);
                }
            }
            
            var addedExtraMeshes = false;
            if (actor.TryGetValue(out UStaticMeshComponent staticMeshComponent, "StaticMeshComponent", "StaticMesh", "Mesh", "LightMesh"))
            {
                var exportMesh = MeshComponent(staticMeshComponent) ?? new ExportMesh { IsEmpty = true };
                exportMesh.Name = actor.Name;
                
                exportMesh.Location = staticMeshComponent.GetOrDefault("RelativeLocation", FVector.ZeroVector);
                exportMesh.Rotation = staticMeshComponent.GetOrDefault("RelativeRotation", FRotator.ZeroRotator);
                exportMesh.Scale = staticMeshComponent.GetOrDefault("RelativeScale3D", FVector.OneVector);

                foreach (var extraMesh in ExtraActorMeshes(actor))
                {
                    exportMesh.Children.AddIfNotNull(extraMesh);
                }
                addedExtraMeshes = true;

                actor.GatherTemplateProperties();
                if (Meta.ExportLocation.IsViewer)
                {
                    for (var pIdx = 0; pIdx < actor.Properties.Count; pIdx++)
                    {
                        var prop = actor.Properties[pIdx];
                        if (!prop.Name.Text.Equals("TextureData", StringComparison.Ordinal)) continue;
                        if (prop.Tag?.GenericValue is FPackageIndex { IsNull: false } pkgIdx)
                        {
                            var tdPath = pkgIdx.ResolvedObject?.GetPathName();
                            if (!string.IsNullOrWhiteSpace(tdPath))
                            {
                                exportMesh.TextureData.Add(new ExportTextureData
                                {
                                    Index = prop.ArrayIndex,
                                    Path = tdPath,
                                    Hash = tdPath.GetHashCode()
                                });
                            }
                        }
                    }
                }
                else
                {
                    var textureDatas = actor.GetAllProperties<UBuildingTextureData>("TextureData");

                    foreach (var (textureData, index) in textureDatas)
                    {
                        exportMesh.TextureData.AddIfNotNull(TextureData(textureData, index));
                    }
                }

                if (actor.TryGetValue(out FSoftObjectPath[] additionalWorlds, "AdditionalWorlds"))
                {
                    foreach (var additionalWorldPath in additionalWorlds)
                    {
                        if (additionalWorldPath.TryLoad<UWorld>(out var world))
                        {
                            exportMesh.Children.AddRange(World(world));
                        }
                    }
                }

                if (loadTemplate)
                {
                    AppendCachedBlueprintChildren(exportMesh, actor);
                }

                if (exportMesh.TextureData.Count > 0 && exportMesh.Children.Count > 0)
                {
                    void PropagateTextureData(ExportMesh node, List<ExportTextureData> tdList)
                    {
                        foreach (var child in node.Children)
                        {
                            if (child.TextureData.Count == 0)
                                child.TextureData.AddRange(tdList);
                            if (child.Children.Count > 0)
                                PropagateTextureData(child, child.TextureData.Count > 0 ? child.TextureData : tdList);
                        }
                    }
                    PropagateTextureData(exportMesh, exportMesh.TextureData);
                }

                meshes.Add(exportMesh);
            }
            
            if (actor.TryGetValue(out USkeletalMeshComponent skeletalMeshComponent, "SkeletalMeshComponent", "SkeletalMesh"))
            {
                var exportMesh = MeshComponent(skeletalMeshComponent) ?? new ExportMesh { IsEmpty = true };
                exportMesh.Name = actor.Name;
                
                exportMesh.Location = skeletalMeshComponent.GetOrDefault("RelativeLocation", FVector.ZeroVector);
                exportMesh.Rotation = skeletalMeshComponent.GetOrDefault("RelativeRotation", FRotator.ZeroRotator);
                exportMesh.Scale = skeletalMeshComponent.GetOrDefault("RelativeScale3D", FVector.OneVector);

                if (!addedExtraMeshes)
                {
                    foreach (var extraMesh in ExtraActorMeshes(actor))
                    {
                        exportMesh.Children.AddIfNotNull(extraMesh);
                    }
                    addedExtraMeshes = true;
                }
                
                if (loadTemplate)
                {
                    AppendCachedBlueprintChildren(exportMesh, actor);
                }

                meshes.Add(exportMesh);
            }
            
            // extra meshes i.e. doors and such (only if not already added above!)
            if (!addedExtraMeshes)
            {
                var targetMesh = meshes.FirstOrDefault();
                if (targetMesh is not null)
                {
                    foreach (var extraMesh in ExtraActorMeshes(actor))
                    {
                        targetMesh.Children.AddIfNotNull(extraMesh);
                    }
                }
            }

            // Composite Gameplay Blueprint actors (e.g. Sprite Extraction Shrines, Extraction Pillars, Sprite Posters)
            // whose RootComponent is DefaultSceneRoot instead of StaticMeshComponent: extract their visual mesh components!
            if (Meta.ExportLocation.IsViewer
                && meshes.Count == 0
                && !actor.ExportType.Contains("Waterbody", StringComparison.OrdinalIgnoreCase)
                && !actor.ExportType.Contains("WaterBody", StringComparison.OrdinalIgnoreCase)
                && !actor.ExportType.Contains("WaterZone", StringComparison.OrdinalIgnoreCase)
                && actor is not ALandscapeProxy)
            {
                if (actor.TryGetValue(out FPackageIndex[] bpCreatedComps, "BlueprintCreatedComponents"))
                {
                    var addedCompMeshes = 0;
                    foreach (var compRef in bpCreatedComps)
                    {
                        if (compRef is null || compRef.IsNull) continue;
                        var compName = compRef.ResolvedObject?.Name.Text ?? string.Empty;
                        if (IsViewerSkippedComponentName(compName)) continue;
                        var loadedComp = compRef.Load();
                        if (loadedComp is UStaticMeshComponent subSmc && !IsViewerSkippedComponentName(subSmc.Name))
                        {
                            var subExport = MeshComponent(subSmc);
                            if (subExport is not null)
                            {
                                subExport.Name = $"{actor.Name}_{subSmc.Name}";
                                meshes.Add(subExport);
                                addedCompMeshes++;
                            }
                        }
                        else if (loadedComp is USkeletalMeshComponent subSkel && !IsViewerSkippedComponentName(subSkel.Name))
                        {
                            var subExport = MeshComponent(subSkel);
                            if (subExport is not null)
                            {
                                subExport.Name = $"{actor.Name}_{subSkel.Name}";
                                meshes.Add(subExport);
                                addedCompMeshes++;
                            }
                        }
                    }

                    // If BlueprintCreatedComponents had no inline meshes, check Blueprint template (SCS) at actor's RootComponent transform
                    if (addedCompMeshes == 0 && loadTemplate)
                    {
                        var rootXf = actor.GetAbsoluteTransformFromRootComponent();
                        if (!rootXf.Translation.IsNearlyZero())
                        {
                            var proxyRoot = new ExportMesh
                            {
                                Name = actor.Name,
                                IsEmpty = true,
                                Location = rootXf.Translation,
                                Rotation = rootXf.Rotator(),
                                Scale = rootXf.Scale3D
                            };
                            AppendCachedBlueprintChildren(proxyRoot, actor);
                            if (proxyRoot.Children.Count > 0)
                                meshes.Add(proxyRoot);
                        }
                    }
                }
            }
        }

        if (Meta.ExportLocation.IsViewer
            && (actor.ExportType.Contains("Waterbody_SwimmingPool", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("Waterbody_Lake", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("Waterbody_River", StringComparison.OrdinalIgnoreCase)
                || actor.ExportType.Contains("WaterBodyCustom", StringComparison.OrdinalIgnoreCase))
            && !actor.ExportType.Contains("LakeOceanEdge", StringComparison.OrdinalIgnoreCase))
        {
            // Prefer WaterBodyComponent (e.g. WaterBodyCustomComponent on Pirate Cove's pool) which carries exact Location + Scale3D!
            FTransform wt = default;
            if (actor.GetOrDefault<FPackageIndex?>("WaterBodyComponent")?.Load() is USceneComponent wbSceneComp)
            {
                wt = wbSceneComp.GetAbsoluteTransform();
            }
            if (wt.Translation.IsNearlyZero())
            {
                wt = actor.GetAbsoluteTransformFromRootComponent();
            }
            if (wt.Translation.IsNearlyZero())
            {
                foreach (var prop in actor.Properties)
                {
                    if (prop.Name.Text.Contains("Spline", StringComparison.OrdinalIgnoreCase)) continue;
                    if (prop.Tag?.GenericValue is FPackageIndex { IsNull: false } pkgRef
                        && pkgRef.Load() is USceneComponent sceneComp)
                    {
                        var candidate = sceneComp.GetAbsoluteTransform();
                        if (!candidate.Translation.IsNearlyZero())
                        {
                            wt = candidate;
                            break;
                        }
                    }
                }
            }
            if (wt.Translation.IsNearlyZero() && actor.Owner is not null)
            {
                foreach (var exp in actor.Owner.GetExports())
                {
                    if (exp.ExportType.Contains("Spline", StringComparison.OrdinalIgnoreCase)) continue;
                    if (exp is USceneComponent sc && ReferenceEquals(sc.Outer, actor))
                    {
                        var candidate = sc.GetAbsoluteTransform();
                        if (!candidate.Translation.IsNearlyZero())
                        {
                            wt = candidate;
                            break;
                        }
                    }
                }
            }
            meshes.Add(new ExportMesh
            {
                Name = actor.Name,
                Path = actor.GetPathName(),
                Location = wt.Translation,
                Rotation = wt.Rotator(),
                Scale = wt.Scale3D,
                NumLods = 1,
                SourceMesh = actor
            });
        }

        if (Meta.WorldFlags.HasFlag(EWorldFlags.Landscape)
            && actor is ALandscapeProxy landscapeProxy
            && landscapeProxy.LandscapeComponents is { Length: > 0 })
        {
            var transform = landscapeProxy.GetAbsoluteTransformFromRootComponent();
            if (Meta.ExportLocation.IsViewer)
            {
                meshes.Add(new ExportMesh
                {
                    Name = landscapeProxy.Name,
                    Path = landscapeProxy.GetPathName(),
                    Location = transform.Translation,
                    Scale = transform.Scale3D,
                    NumLods = 1,
                    SourceMesh = landscapeProxy
                });
            }
            else
            {
                using var landscapeMesh = new LandscapeMeshDto(landscapeProxy, FileExportOptions, ELandscapeFlags.Mesh);
                var exportMesh = new ExportMesh
                {
                    Name = landscapeProxy.Name,
                    Path = Export(landscapeProxy, embeddedAsset: true, synchronousExport: true),
                    Location = transform.Translation,
                    Scale = transform.Scale3D,
                    NumLods = LodCount(landscapeMesh),
                    SourceMesh = landscapeProxy
                };

                AddMeshMaterials(exportMesh, landscapeMesh);
                meshes.Add(exportMesh);
            }
        }

        if (Meta.WorldFlags.HasFlag(EWorldFlags.HLODs))
        {
            if (actor.ExportType == "FortMainHLOD")
            {
                var instanceComponents = actor.GetOrDefault<FPackageIndex[]>("InstanceComponents", []);
                foreach (var instanceComponentLazy in instanceComponents)
                {
                    var instanceComponent = instanceComponentLazy.Load<USceneComponent>();
                    if (instanceComponent is null) continue;
                    
                    var component = MeshComponent(instanceComponent);
                    if (component is null) continue;

                    var transform = instanceComponent.GetAbsoluteTransform();
                    component.Location = transform.Translation;
                    component.Rotation = transform.Rotation.Rotator();
                    component.Scale = transform.Scale3D;
                    meshes.AddIfNotNull(component);
                }
            }
        }

        return meshes;
    }

    public List<ExportObject> Blueprint(UBlueprintGeneratedClass blueprintGeneratedClass)
    {
        var objects = new List<ExportObject>();
        
        objects.AddRangeIfNotNull(ConstructionScript(blueprintGeneratedClass));
        objects.AddRangeIfNotNull(InheritableComponentHandler(blueprintGeneratedClass));

        if (blueprintGeneratedClass.ClassDefaultObject != null && blueprintGeneratedClass.ClassDefaultObject.TryLoad(out var classDefaultObject))
        {
            objects.AddRangeIfNotNull(Actor(classDefaultObject!, loadTemplate: false));
        }
        
        return objects;
    }

    public List<ExportObject> ConstructionScript(UObject blueprint)
    {
        if (!blueprint.TryGetValue(out UObject constructionScript, "SimpleConstructionScript")) return [];
        
        var objects = new List<ExportObject>();
        
        var allNodes = constructionScript.GetOrDefault("AllNodes", Array.Empty<UObject>());
        foreach (var node in allNodes)
        {
            var componentTemplate = node.GetOrDefault<UObject>("ComponentTemplate");
            if (componentTemplate is UInstancedStaticMeshComponent instancedStaticMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(instancedStaticMeshComponent));
            }
            else if (componentTemplate is UStaticMeshComponent subStaticMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(subStaticMeshComponent));
            }
            else if (componentTemplate is ULightComponentBase pointLightComponent)
            {
                objects.AddIfNotNull(LightComponent(pointLightComponent));
            }
        }

        return objects;
    }
    
    public List<ExportObject> InheritableComponentHandler(UObject blueprint)
    {
        if (!blueprint.TryGetValue(out UObject inheritableComponentHandler, "InheritableComponentHandler")) return [];
        
        var objects = new List<ExportObject>();
        
        var records = inheritableComponentHandler.GetOrDefault("Records", Array.Empty<FStructFallback>());
        foreach (var record in records)
        {
            var componentTemplate = record.GetOrDefault<UObject>("ComponentTemplate");
            if (componentTemplate is UInstancedStaticMeshComponent instancedStaticMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(instancedStaticMeshComponent));
            }
            else if (componentTemplate is UStaticMeshComponent subStaticMeshComponent)
            {
                objects.AddIfNotNull(MeshComponent(subStaticMeshComponent));
            }
            else if (componentTemplate is ULightComponentBase pointLightComponent)
            {
                objects.AddIfNotNull(LightComponent(pointLightComponent));
            }
        }

        return objects;
    }

    public ExportLight? LightComponent(ULightComponentBase lightComponent)
    {
        lightComponent.GatherTemplateProperties();
        return lightComponent switch
        {
            UPointLightComponent pointLightComponent => LightComponent(pointLightComponent),
            _ => null
        };
    }

    public ExportLight LightComponent(UPointLightComponent pointLightComponent)
    {
        return new ExportPointLight
        {
            Name = pointLightComponent.Name,
            Location = pointLightComponent.RelativeLocation,
            Rotation = pointLightComponent.RelativeRotation,
            Scale = pointLightComponent.RelativeScale3D,
            Intensity = pointLightComponent.Intensity,
            Color = pointLightComponent.LightColor.ToLinearColor(),
            CastShadows = pointLightComponent.CastShadows,
            AttenuationRadius = pointLightComponent.AttenuationRadius,
            Radius = pointLightComponent.SourceRadius
        };
    }
}
