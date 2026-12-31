using System;
using System.Linq;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Component.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using FortnitePorting.CUE4Parse.Extensions;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Shared.Extensions;
using Serilog;

namespace FortnitePorting.Exporting.Context;

public partial class ExportContext
{
     public ExportMesh? Mesh(UObject obj)
    {
        return obj switch
        {
            USkeletalMesh skeletalMesh => Mesh(skeletalMesh),
            UStaticMesh staticMesh => Mesh(staticMesh),
            USkeleton skeleton => Skeleton(skeleton),
            _ => null
        };
    }
    
    public ExportMesh? Mesh(USkeletalMesh? mesh)
    {
        return Mesh<ExportMesh>(mesh);
    }

    public ExportMesh? Mesh(USkeletalMesh? mesh, bool includeDisabledMeshSections)
    {
        return Mesh<ExportMesh>(mesh, includeDisabledMeshSections);
    }
    
    public T? Mesh<T>(USkeletalMesh? mesh, bool includeDisabledMeshSections = false) where T : ExportMesh, new()
    {
        if (mesh is null) return null;

        if (Meta.ExportLocation.IsViewer)
        {
            // 3D Viewer resolves base staticMesh.Materials directly in StaticMeshRenderer via MaterialCache
            return new T
            {
                Name = mesh.Name,
                Path = mesh.GetPathName(),
                NumLods = 1,
                SourceMesh = mesh
            };
        }

        var cacheKey = includeDisabledMeshSections ? $"{mesh.GetPathName()}|all" : mesh.GetPathName();
        if (_exportedMeshCache.TryGetValue(cacheKey, out var cachedSkel))
        {
            var cachedPart = new T
            {
                Name = mesh.Name,
                Path = cachedSkel.Path,
                NumLods = cachedSkel.NumLods,
                SourceMesh = mesh
            };
            cachedPart.Materials.AddRange(cachedSkel.Materials);
            return cachedPart;
        }

        var exportOptions = includeDisabledMeshSections
            ? Meta.Settings.CreateExportOptions(includeDisabledMeshSections: true)
            : FileExportOptions;

        try
        {
            if (exportOptions.ExportMorphTargets)
                mesh.PopulateMorphTargetVerticesData();

            using var convertedMesh = new SkeletalMeshDto(mesh, exportOptions);
            if (convertedMesh.LODs.Count <= 0) return null;

            string pluginPath;
            if (NeedsMeshFileExport(mesh, embeddedAsset: false, out _, out var hasNanite))
            {
                var files = CreateMeshFormat().BuildSkeletalMesh(mesh.Name, mesh.GetPathName(), exportOptions, convertedMesh);
                pluginPath = ExportMeshFiles(mesh, files);
            }
            else
            {
                pluginPath = PluginObjectPath(mesh, embeddedAsset: false, hasNanite);
            }

            var exportPart = new T
            {
                Name = mesh.Name,
                Path = pluginPath,
                NumLods = LodCount(convertedMesh),
                SourceMesh = mesh
            };

            AddMeshMaterials(exportPart, convertedMesh);
            _exportedMeshCache.TryAdd(cacheKey, (exportPart.Path, exportPart.NumLods, [..exportPart.Materials]));
            return exportPart;
        }
        catch (Exception e)
        {
            Log.Error(e, "Failed to convert skeletal mesh {Path}", mesh.GetPathName());
            return null;
        }
    }

    public ExportMesh? Mesh(UStaticMesh? mesh)
    {
        return Mesh<ExportMesh>(mesh);
    }
    
    public T? Mesh<T>(UStaticMesh? mesh) where T : ExportMesh, new()
    {
        if (mesh is null) return null;

        if (Meta.ExportLocation.IsViewer)
        {
            // 3D Viewer resolves base staticMesh.Materials directly in StaticMeshRenderer via MaterialCache
            return new T
            {
                Name = mesh.Name,
                Path = mesh.GetPathName(),
                NumLods = 1,
                SourceMesh = mesh
            };
        }

        var meshKey = mesh.GetPathName();
        if (_exportedMeshCache.TryGetValue(meshKey, out var cachedStatic))
        {
            var cachedPart = new T
            {
                Name = mesh.Name,
                Path = cachedStatic.Path,
                NumLods = cachedStatic.NumLods,
                SourceMesh = mesh
            };
            cachedPart.Materials.AddRange(cachedStatic.Materials);
            return cachedPart;
        }

        try
        {
            using var convertedMesh = new StaticMeshDto(mesh, FileExportOptions);
            if (convertedMesh.LODs.Count <= 0) return null;

            var isEmbedded = mesh.Owner?.Name.SubstringAfterLast("/") != mesh.Name;
            string pluginPath;
            if (NeedsMeshFileExport(mesh, embeddedAsset: isEmbedded, out _, out var hasNanite))
            {
                var files = CreateMeshFormat().BuildStaticMesh(mesh.Name, mesh.GetPathName(), FileExportOptions, convertedMesh);
                pluginPath = ExportMeshFiles(mesh, files, embeddedAsset: isEmbedded);
            }
            else
            {
                pluginPath = PluginObjectPath(mesh, embeddedAsset: isEmbedded, hasNanite);
            }

            var exportPart = new T
            {
                Name = mesh.Name,
                Path = pluginPath,
                NumLods = LodCount(convertedMesh),
                SourceMesh = mesh
            };

            AddMeshMaterials(exportPart, convertedMesh);
            _exportedMeshCache.TryAdd(meshKey, (exportPart.Path, exportPart.NumLods, [..exportPart.Materials]));
            return exportPart;
        }
        catch (Exception e)
        {
            Log.Error(e, "Failed to convert static mesh {Path}", mesh.GetPathName());
            return null;
        }
    }
    
    public ExportMesh? Skeleton(USkeleton? skeleton)
    {
        if (skeleton is null) return null;

        var exportMesh = new ExportMesh
        {
            Name = skeleton.Name,
            Path = Export(skeleton)
        };

        return exportMesh;
    }
    
    
    public ExportMesh? MeshComponent(UObject genericComponent)
    {
        return genericComponent switch
        {
            UInstancedStaticMeshComponent instancedStaticMeshComponent => MeshComponent(instancedStaticMeshComponent),
            USplineMeshComponent splineMeshComponent => MeshComponent(splineMeshComponent),
            UStaticMeshComponent staticMeshComponent => MeshComponent(staticMeshComponent),
            USkeletalMeshComponent skeletalMeshComponent => MeshComponent(skeletalMeshComponent),
            _ => null
        };
    }
    
    public ExportMesh? MeshComponent(USkeletalMeshComponent meshComponent)
    {
        meshComponent.GatherTemplateProperties();
        
        if (meshComponent.GetSkeletalMesh().LoadOrDefault<USkeletalMesh>() is not { } mesh) return null;

        var exportMesh = Mesh(mesh);
        if (exportMesh is null) return null;
        
        SetMeshComponentTransforms(exportMesh, meshComponent);

        var overrideMaterials = meshComponent.GetOrDefault("OverrideMaterials", Array.Empty<UMaterialInterface?>());
        for (var idx = 0; idx < overrideMaterials.Length; idx++)
        {
            var material = overrideMaterials[idx];
            if (material is null) continue;

            exportMesh.OverrideMaterials.AddIfNotNull(Material(material, idx));
        }

        return exportMesh;
    }
    
    private static string? UnwrapOverrideMaterialPath(FPackageIndex pkgIdx)
    {
        var matPath = pkgIdx.ResolvedObject?.GetPathName();
        // Level-embedded UMaterialInstanceDynamic (e.g. ...PersistentLevel.Actor.StaticMeshComponent0.MID_MI_Street_Lamps_B_A_0)
        // cannot be loaded as a standalone package later; unwrap its Parent (already in memory!) to get the real MI_ asset path!
        if (!string.IsNullOrWhiteSpace(matPath) && matPath.Contains(":PersistentLevel.", StringComparison.OrdinalIgnoreCase))
        {
            var uwT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            System.Threading.Interlocked.Increment(ref StatUnwrapMatCalls);
            try
            {
                var dynObj = pkgIdx.Load();
                var unwrapDepth = 0;
                while (dynObj is not null && unwrapDepth++ < 6)
                {
                    if (dynObj is UMaterialInstance mi && mi.Parent is { IsNull: false } parentIdx)
                    {
                        var parentPath = parentIdx.ResolvedObject?.GetPathName();
                        if (!string.IsNullOrWhiteSpace(parentPath) && !parentPath.Contains(":PersistentLevel.", StringComparison.OrdinalIgnoreCase))
                        {
                            matPath = parentPath;
                            break;
                        }
                        dynObj = parentIdx.Load();
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch { }
            System.Threading.Interlocked.Add(ref StatUnwrapMatTicks, System.Diagnostics.Stopwatch.GetTimestamp() - uwT0);
        }
        return matPath;
    }

    private static void AddOverrideMaterialPaths(UObject meshComponent, ExportMesh exportMesh, (int Slot, string Path)[]? templateOverrides = null)
    {
        Dictionary<int, string>? slotMap = null;
        var prop = meshComponent.Properties.FirstOrDefault(p =>
            p.Name.Text.Equals("OverrideMaterials", StringComparison.OrdinalIgnoreCase));
        if (prop?.Tag?.GenericValue is global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr)
        {
            for (var idx = 0; idx < arr.Properties.Count; idx++)
            {
                if (arr.Properties[idx]?.GenericValue is FPackageIndex { IsNull: false } pkgIdx)
                {
                    var matPath = UnwrapOverrideMaterialPath(pkgIdx);
                    if (!string.IsNullOrWhiteSpace(matPath))
                    {
                        slotMap ??= new Dictionary<int, string>();
                        slotMap[idx] = matPath;
                    }
                }
            }
        }

        if (templateOverrides is { Length: > 0 })
        {
            for (var i = 0; i < templateOverrides.Length; i++)
            {
                var (slot, matPath) = templateOverrides[i];
                slotMap ??= new Dictionary<int, string>();
                slotMap.TryAdd(slot, matPath);
            }
        }

        if (slotMap is null) return;
        foreach (var (slot, matPath) in slotMap)
        {
            exportMesh.OverrideMaterials.Add(new ExportMaterial
            {
                Path = matPath,
                Name = matPath.SubstringAfterLast('.'),
                Slot = slot
            });
        }
    }

    private void SetViewerMeshComponentTransforms(ExportMesh exportMesh, USceneComponent meshComponent, CachedComponentTemplate cachedTpl)
    {
        if (exportMesh.IsEmpty)
        {
            exportMesh.Location = meshComponent.GetOrDefault("RelativeLocation", cachedTpl.RelativeLocation ?? FVector.ZeroVector);
            exportMesh.Rotation = meshComponent.GetOrDefault("RelativeRotation", cachedTpl.RelativeRotation ?? FRotator.ZeroRotator);
            exportMesh.Scale = meshComponent.GetOrDefault("RelativeScale3D", cachedTpl.RelativeScale3D ?? FVector.OneVector);
            return;
        }

        var hasLoc = false;
        var hasRot = false;
        var hasScale = false;
        for (var i = 0; i < meshComponent.Properties.Count; i++)
        {
            var n = meshComponent.Properties[i].Name.Text;
            if (n.Equals("RelativeLocation", StringComparison.Ordinal)) hasLoc = true;
            else if (n.Equals("RelativeRotation", StringComparison.Ordinal)) hasRot = true;
            else if (n.Equals("RelativeScale3D", StringComparison.Ordinal)) hasScale = true;
        }

        if ((hasLoc || !cachedTpl.RelativeLocation.HasValue)
            && (hasRot || !cachedTpl.RelativeRotation.HasValue)
            && (hasScale || !cachedTpl.RelativeScale3D.HasValue))
        {
            var absTransform = meshComponent.GetAbsoluteTransform();
            exportMesh.Location = absTransform.Translation;
            exportMesh.Rotation = absTransform.Rotator();
            exportMesh.Scale = absTransform.Scale3D;
            return;
        }

        var loc = hasLoc ? meshComponent.GetOrDefault("RelativeLocation", FVector.ZeroVector) : (cachedTpl.RelativeLocation ?? FVector.ZeroVector);
        var rot = hasRot ? meshComponent.GetOrDefault("RelativeRotation", FRotator.ZeroRotator) : (cachedTpl.RelativeRotation ?? FRotator.ZeroRotator);
        var scale = hasScale ? meshComponent.GetOrDefault("RelativeScale3D", FVector.OneVector) : (cachedTpl.RelativeScale3D ?? FVector.OneVector);
        var localTransform = new FTransform(rot, loc, scale);
        var parentComp = meshComponent.GetOrDefault<USceneComponent?>("AttachParent");
        var finalTransform = parentComp is not null
            ? localTransform * parentComp.GetAbsoluteTransform()
            : localTransform;
        exportMesh.Location = finalTransform.Translation;
        exportMesh.Rotation = finalTransform.Rotator();
        exportMesh.Scale = finalTransform.Scale3D;
    }

    public ExportMesh? MeshComponent(UStaticMeshComponent meshComponent)
    {
        if (Meta.ExportLocation.IsViewer)
        {
            var cachedTpl = GetOrBuildComponentTemplate(meshComponent);
            FPackageIndex? ownMeshIdx = null;
            bool? instHidden = null;
            bool? instVisible = null;
            var hasOwnMatOverride = false;
            for (var i = 0; i < meshComponent.Properties.Count; i++)
            {
                var p = meshComponent.Properties[i];
                if (p.Name.Text.Equals("bHiddenInGame", StringComparison.Ordinal) && p.Tag?.GenericValue is bool bh)
                    instHidden = bh;
                else if (p.Name.Text.Equals("bVisible", StringComparison.Ordinal) && p.Tag?.GenericValue is bool bv)
                    instVisible = bv;
                else if (p.Name.Text.Equals("StaticMesh", StringComparison.Ordinal)
                         && p.Tag?.GenericValue is FPackageIndex { IsNull: false } idx)
                {
                    ownMeshIdx = idx;
                }
                else if (p.Name.Text.Equals("OverrideMaterials", StringComparison.OrdinalIgnoreCase))
                {
                    hasOwnMatOverride = true;
                }
            }
            if (instHidden == true || instVisible == false || (instHidden is null && instVisible is null && cachedTpl.HiddenInGame))
                return null;

            var resolvedPath = ownMeshIdx?.ResolvedObject?.GetPathName() ?? cachedTpl.StaticMeshPath;
            if (IsEditorOnlyMeshPath(resolvedPath))
                return null;

            ExportMesh? viewerExport;
            if (meshComponent is USplineMeshComponent splineComp)
            {
                var smIdx = ownMeshIdx ?? splineComp.GetStaticMesh();
                var smPath = smIdx?.ResolvedObject?.GetPathName() ?? cachedTpl.StaticMeshPath;
                if (IsEditorOnlyMeshPath(smPath))
                    return null;
                viewerExport = CreateViewerStaticMeshExport(smIdx, cachedTpl.StaticMeshPath);
                if (viewerExport is not null)
                    viewerExport.SourceMesh = splineComp; // Preserve USplineMeshComponent so renderer deforms along real Hermite spline!
            }
            else if (ownMeshIdx is not null || !string.IsNullOrEmpty(cachedTpl.StaticMeshPath))
            {
                viewerExport = CreateViewerStaticMeshExport(ownMeshIdx, cachedTpl.StaticMeshPath);
            }
            else
            {
                // Fallback for exotic components whose StaticMesh lives on an inherited C++ property
                var fallbackIdx = meshComponent.GetStaticMesh();
                var fbPath = fallbackIdx?.ResolvedObject?.GetPathName();
                if (IsEditorOnlyMeshPath(fbPath))
                    return null;
                viewerExport = fallbackIdx is { IsNull: false }
                    ? CreateViewerStaticMeshExport(fallbackIdx, null)
                    : null;
            }

            if (viewerExport is null) return null;
            SetViewerMeshComponentTransforms(viewerExport, meshComponent, cachedTpl);
            AddOverrideMaterialPaths(meshComponent, viewerExport, cachedTpl.OverrideMaterials);
            var meshOverriddenFromTpl = ownMeshIdx is not null
                                        && !string.IsNullOrEmpty(cachedTpl.StaticMeshPath)
                                        && !string.Equals(ownMeshIdx.ResolvedObject?.GetPathName(), cachedTpl.StaticMeshPath, StringComparison.OrdinalIgnoreCase);
            viewerExport.HasInstanceMeshOrMaterialOverride = meshOverriddenFromTpl || hasOwnMatOverride;
            var (instC1, instC2) = ExtractCustomPrimitiveColors(meshComponent);
            if (instC1.HasValue)
            {
                viewerExport.CustomPrimitiveColor = instC1;
                viewerExport.CustomPrimitiveColor2 = instC2;
                viewerExport.CustomPrimitiveColorIsInstance = true;
            }
            else if (!viewerExport.HasInstanceMeshOrMaterialOverride && cachedTpl.CustomColor.HasValue)
            {
                viewerExport.CustomPrimitiveColor = cachedTpl.CustomColor;
                viewerExport.CustomPrimitiveColor2 = cachedTpl.CustomColor2;
                viewerExport.CustomPrimitiveColorIsInstance = false;
            }
            return viewerExport;
        }

        meshComponent.GatherTemplateProperties();
        if (LoadStaticMeshFast(meshComponent.GetStaticMesh()) is not { } mesh) return null;

        var exportMesh = meshComponent is USplineMeshComponent splineComp2 ? MeshComponent(splineComp2) : Mesh(mesh);
        if (exportMesh is null) return null;
        
        SetMeshComponentTransforms(exportMesh, meshComponent);

        var overrideMaterials = meshComponent.GetOrDefault("OverrideMaterials", Array.Empty<UMaterialInterface?>());
        for (var idx = 0; idx < overrideMaterials.Length; idx++)
        {
            var material = overrideMaterials[idx];
            if (material is null) continue;
            
            exportMesh.OverrideMaterials.AddIfNotNull(Material(material, idx));
        }

        if (meshComponent.LODData?.FirstOrDefault()?.OverrideVertexColors is { } overrideVertexColors)
        {
            exportMesh.OverrideVertexColors = overrideVertexColors.Data;
        }

        return exportMesh;
    }

    public ExportMesh? MeshComponent(UInstancedStaticMeshComponent instanceComponent)
    {
        if (Meta.ExportLocation.IsViewer)
        {
            var cachedTpl = GetOrBuildComponentTemplate(instanceComponent);
            FPackageIndex? ownMeshIdx = null;
            bool? instHidden = null;
            bool? instVisible = null;
            var hasOwnMatOverride = false;
            for (var i = 0; i < instanceComponent.Properties.Count; i++)
            {
                var p = instanceComponent.Properties[i];
                if (p.Name.Text.Equals("bHiddenInGame", StringComparison.Ordinal) && p.Tag?.GenericValue is bool bh)
                    instHidden = bh;
                else if (p.Name.Text.Equals("bVisible", StringComparison.Ordinal) && p.Tag?.GenericValue is bool bv)
                    instVisible = bv;
                else if (p.Name.Text.Equals("StaticMesh", StringComparison.Ordinal)
                         && p.Tag?.GenericValue is FPackageIndex { IsNull: false } idx)
                {
                    ownMeshIdx = idx;
                }
                else if (p.Name.Text.Equals("OverrideMaterials", StringComparison.OrdinalIgnoreCase))
                {
                    hasOwnMatOverride = true;
                }
            }
            if (instHidden == true || instVisible == false || (instHidden is null && instVisible is null && cachedTpl.HiddenInGame))
                return null;

            var smIdx = ownMeshIdx ?? instanceComponent.GetStaticMesh();
            var resolvedPath = smIdx?.ResolvedObject?.GetPathName() ?? cachedTpl.StaticMeshPath;
            if (IsEditorOnlyMeshPath(resolvedPath))
                return null;

            var viewerExport = (ownMeshIdx is not null || !string.IsNullOrEmpty(cachedTpl.StaticMeshPath))
                ? CreateViewerStaticMeshExport(ownMeshIdx, cachedTpl.StaticMeshPath)
                : CreateViewerStaticMeshExport(smIdx, null);
            if (viewerExport is null) return null;

            SetViewerMeshComponentTransforms(viewerExport, instanceComponent, cachedTpl);
            AddOverrideMaterialPaths(instanceComponent, viewerExport, cachedTpl.OverrideMaterials);
            var meshOverriddenFromTpl = ownMeshIdx is not null
                                        && !string.IsNullOrEmpty(cachedTpl.StaticMeshPath)
                                        && !string.Equals(ownMeshIdx.ResolvedObject?.GetPathName(), cachedTpl.StaticMeshPath, StringComparison.OrdinalIgnoreCase);
            viewerExport.HasInstanceMeshOrMaterialOverride = meshOverriddenFromTpl || hasOwnMatOverride;
            var (instC1, instC2) = ExtractCustomPrimitiveColors(instanceComponent);
            var cpdFromInstance = instC1.HasValue;
            if (instC1 is null
                && instanceComponent.GetOrDefault("NumCustomDataFloats", 0) >= 3
                && instanceComponent.TryGetValue(out float[] customData, "PerInstanceSMCustomData")
                && customData is { Length: >= 3 })
            {
                var stride = instanceComponent.GetOrDefault("NumCustomDataFloats", 3);
                for (var ci = 0; ci + 2 < customData.Length; ci += stride)
                {
                    var hasA = stride >= 4 && ci + 3 < customData.Length;
                    var cand = new FLinearColor(customData[ci], customData[ci + 1], customData[ci + 2], hasA ? customData[ci + 3] : 1f);
                    if (IsValidCustomColor(cand, requirePositiveAlpha: hasA))
                    {
                        instC1 = cand;
                        cpdFromInstance = true;
                        break;
                    }
                }
            }
            if (instC1.HasValue)
            {
                viewerExport.CustomPrimitiveColor = instC1;
                viewerExport.CustomPrimitiveColor2 = instC2;
                viewerExport.CustomPrimitiveColorIsInstance = cpdFromInstance;
            }
            else if (!viewerExport.HasInstanceMeshOrMaterialOverride && cachedTpl.CustomColor.HasValue)
            {
                viewerExport.CustomPrimitiveColor = cachedTpl.CustomColor;
                viewerExport.CustomPrimitiveColor2 = cachedTpl.CustomColor2;
                viewerExport.CustomPrimitiveColorIsInstance = false;
            }

            foreach (var instance in instanceComponent.GetInstances())
                viewerExport.Instances.Add(new ExportTransform(instance.TransformData));
            return viewerExport;
        }

        instanceComponent.GatherTemplateProperties();
        var mesh = LoadStaticMeshFast(instanceComponent.GetStaticMesh())
                   ?? instanceComponent.GetOrDefault<UStaticMesh?>("StaticMesh");
        var exportMesh = Mesh(mesh);
        if (exportMesh is null) return null;
                
        SetMeshComponentTransforms(exportMesh, instanceComponent);

        foreach (var instance in instanceComponent.PerInstanceSMData ?? [])
        {
            exportMesh.Instances.Add(new ExportTransform(instance.TransformData));
        }

        return exportMesh;
    }
    
    public ExportMesh? MeshComponent(USplineMeshComponent? mesh)
    {
        return MeshComponent<ExportMesh>(mesh);
    }
    
    public T? MeshComponent<T>(USplineMeshComponent? mesh) where T : ExportMesh, new()
    {
        if (mesh is null) return null;

        if (Meta.ExportLocation.IsViewer)
        {
            if (mesh.GetOrDefault("bHiddenInGame", false) || !mesh.GetOrDefault("bVisible", true))
                return null;
            var cachedTpl = GetOrBuildComponentTemplate(mesh);
            if (cachedTpl.HiddenInGame) return null;
            var smIdx = mesh.GetStaticMesh();
            var smPath = smIdx?.ResolvedObject?.GetPathName() ?? cachedTpl.StaticMeshPath;
            if (IsEditorOnlyMeshPath(smPath))
                return null;
            var staticMesh = LoadStaticMeshFast(smIdx, cachedTpl.StaticMeshPath);
            if (staticMesh is null) return null;
            var export = Mesh<T>(staticMesh);
            if (export is null) return null;
            export.SourceMesh = mesh;
            SetViewerMeshComponentTransforms(export, mesh, cachedTpl);
            AddOverrideMaterialPaths(mesh, export, cachedTpl.OverrideMaterials);
            return export;
        }

        try
        {
            using var convertedMesh = new StaticMeshDto(mesh, FileExportOptions);
            if (convertedMesh.LODs.Count <= 0) return null;

            var files = CreateMeshFormat().BuildStaticMesh(mesh.Name, mesh.GetPathName(), FileExportOptions, convertedMesh);
            var exportPart = new T
            {
                Name = mesh.Name,
                Path = ExportMeshFiles(mesh, files, embeddedAsset: true),
                NumLods = LodCount(convertedMesh)
            };

            AddMeshMaterials(exportPart, convertedMesh);
            return exportPart;
        }
        catch (Exception)
        {
            return null;
        }
    }
    
    public void SetMeshComponentTransforms(ExportMesh exportMesh, USceneComponent meshComponent)
    {
        if (!exportMesh.IsEmpty)
        {
            var meshComponentAbsTransform = meshComponent.GetAbsoluteTransform();
            exportMesh.Location = meshComponentAbsTransform.Translation;
            exportMesh.Rotation = meshComponentAbsTransform.Rotator();
            exportMesh.Scale = meshComponentAbsTransform.Scale3D;
        }
        else
        {
            exportMesh.Location = meshComponent.GetOrDefault("RelativeLocation", FVector.ZeroVector);
            exportMesh.Rotation = meshComponent.GetOrDefault("RelativeRotation", FRotator.ZeroRotator);
            exportMesh.Scale = meshComponent.GetOrDefault("RelativeScale3D", FVector.OneVector);
        }
    }
    
    public ExportOverrideMorphTargets? OverrideMorphTargets(FStructFallback overrideData)
    {
        if (overrideData.TryGetValue<FName>(out var name, "Name") &&
            overrideData.TryGetValue<float>(out var value, "Value"))
            return new ExportOverrideMorphTargets(name.PlainText, value);

        return null;
    }

    private void AddMeshMaterials<TVertex>(ExportMesh exportPart, MeshDto<TVertex> dto) where TVertex : struct, IMeshVertex
    {
        var lod = dto.LODs.FirstOrDefault(l => !l.IsNanite) ?? dto.LODs[0];
        foreach (var (index, section) in lod.Sections.Enumerate())
        {
            var slot = dto.GetMaterial(section);
            if (slot?.Material is not { } packageIndex) continue;
            if (!packageIndex.TryLoad(out var materialObject)) continue;
            if (materialObject is not UMaterialInterface material) continue;

            exportPart.Materials.AddIfNotNull(Material(material, index));
        }
    }

    private static int LodCount<TVertex>(MeshDto<TVertex> dto) where TVertex : struct, IMeshVertex
    {
        var regular = dto.LODs.Count(lod => !lod.IsNanite);
        return regular > 0 ? regular : dto.LODs.Count;
    }
}
