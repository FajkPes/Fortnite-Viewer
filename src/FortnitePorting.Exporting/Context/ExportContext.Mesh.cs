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

        var exportOptions = includeDisabledMeshSections
            ? Meta.Settings.CreateExportOptions(includeDisabledMeshSections: true)
            : FileExportOptions;

        try
        {
            if (exportOptions.ExportMorphTargets)
                mesh.PopulateMorphTargetVerticesData();

            using var convertedMesh = new SkeletalMeshDto(mesh, exportOptions);
            if (convertedMesh.LODs.Count <= 0) return null;

            var files = CreateMeshFormat().BuildSkeletalMesh(mesh.Name, mesh.GetPathName(), exportOptions, convertedMesh);
            var exportPart = new T
            {
                Name = mesh.Name,
                Path = ExportMeshFiles(mesh, files),
                NumLods = LodCount(convertedMesh),
                SourceMesh = mesh
            };

            AddMeshMaterials(exportPart, convertedMesh);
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

        try
        {
            using var convertedMesh = new StaticMeshDto(mesh, FileExportOptions);
            if (convertedMesh.LODs.Count <= 0) return null;

            var files = CreateMeshFormat().BuildStaticMesh(mesh.Name, mesh.GetPathName(), FileExportOptions, convertedMesh);
            var exportPart = new T
            {
                Name = mesh.Name,
                Path = ExportMeshFiles(mesh, files, embeddedAsset: mesh.Owner?.Name.SubstringAfterLast("/") != mesh.Name),
                NumLods = LodCount(convertedMesh),
                SourceMesh = mesh
            };

            AddMeshMaterials(exportPart, convertedMesh);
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
    
    private static void AddOverrideMaterialPaths(UObject meshComponent, ExportMesh exportMesh)
    {
        // Walk component + template chain so sparse instance OverrideMaterials (e.g. [null, MatB]) inherit missing slots from template!
        var slotMap = new Dictionary<int, string>();
        UObject? current = meshComponent;
        var depth = 0;
        while (current is not null && depth++ < 8)
        {
            var prop = current.Properties.FirstOrDefault(p =>
                p.Name.Text.Equals("OverrideMaterials", StringComparison.OrdinalIgnoreCase));
            if (prop?.Tag?.GenericValue is global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr)
            {
                for (var idx = 0; idx < arr.Properties.Count; idx++)
                {
                    if (slotMap.ContainsKey(idx)) continue;
                    if (arr.Properties[idx]?.GenericValue is FPackageIndex { IsNull: false } pkgIdx)
                    {
                        var matPath = pkgIdx.ResolvedObject?.GetPathName();
                        // Level-embedded UMaterialInstanceDynamic (e.g. ...PersistentLevel.Actor.StaticMeshComponent0.MID_MI_Street_Lamps_B_A_0)
                        // cannot be loaded as a standalone package later; unwrap its Parent (already in memory!) to get the real MI_ asset path!
                        if (!string.IsNullOrWhiteSpace(matPath) && matPath.Contains(":PersistentLevel.", StringComparison.OrdinalIgnoreCase))
                        {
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
                        }

                        if (!string.IsNullOrWhiteSpace(matPath))
                            slotMap[idx] = matPath;
                    }
                }
            }
            current = current.Template?.Load();
        }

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

    public ExportMesh? MeshComponent(UStaticMeshComponent meshComponent)
    {
        meshComponent.GatherTemplateProperties();
        if (LoadStaticMeshFast(meshComponent.GetStaticMesh()) is not { } mesh) return null;

        var exportMesh = meshComponent is USplineMeshComponent splineComp ? MeshComponent(splineComp) : Mesh(mesh);
        if (exportMesh is null) return null;
        
        SetMeshComponentTransforms(exportMesh, meshComponent);

        if (Meta.ExportLocation.IsViewer)
        {
            // Fast path: record all override material path strings (incl. sparse/nullable arrays & template overrides) WITHOUT loading packages!
            AddOverrideMaterialPaths(meshComponent, exportMesh);
            return exportMesh;
        }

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
        instanceComponent.GatherTemplateProperties();
        var mesh = LoadStaticMeshFast(instanceComponent.GetStaticMesh())
                   ?? instanceComponent.GetOrDefault<UStaticMesh?>("StaticMesh");
        var exportMesh = Mesh(mesh);
        if (exportMesh is null) return null;
                
        SetMeshComponentTransforms(exportMesh, instanceComponent);

        if (Meta.ExportLocation.IsViewer)
        {
            AddOverrideMaterialPaths(instanceComponent, exportMesh);
        }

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
            var staticMesh = LoadStaticMeshFast(mesh.GetStaticMesh());
            return staticMesh is not null ? Mesh<T>(staticMesh) : null;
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
