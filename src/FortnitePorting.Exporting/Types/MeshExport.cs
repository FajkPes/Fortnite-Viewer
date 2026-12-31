using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.GameTypes.FN.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Component.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.UE4.Objects.GameplayTags;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using FortnitePorting.CUE4Parse.Extensions;
using FortnitePorting.CUE4Parse.Models.Fortnite;
using FortnitePorting.CUE4Parse.Models.Fortnite.Enums;
using FortnitePorting.CUE4Parse.Models.Fortnite.Instructions;
using FortnitePorting.Exporting.Custom;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Models.Files.Meta;
using FortnitePorting.Exporting.Styles;
using FortnitePorting.Shared.Extensions;
using Path = System.IO.Path;

namespace FortnitePorting.Exporting.Types;

public class MeshExport : BaseExport
{
    public readonly List<ExportMesh> Meshes = [];
    public readonly List<ExportMesh> OverrideMeshes = [];
    public readonly List<ExportOverrideMaterial> OverrideMaterials = [];
    public readonly List<ExportOverrideParameters> OverrideParameters = [];
    public readonly List<ExportOverrideMorphTargets> OverrideMorphTargets = [];
    public ExportLightCollection Lights = new();
    public AnimExport? Animation;
    
    public MeshExport(string name, UObject asset, ExportStyleBase[] styles, EExportType exportType, ExportDataMeta metaData, IExportFileMeta? fileMeta) : base(name, exportType, metaData)
    {
        var objectStyles = styles.OfType<ExportObjectStyle>().ToArray();
        if (objectStyles.Length > 0)
        {
            foreach (var objectStyle in objectStyles)
            {
                Export(objectStyle.StyleData, objectStyle.AssociatedExportType is not EExportType.None ? objectStyle.AssociatedExportType : exportType);
            }

            return;
        }

        Export(asset, exportType);

        var assetStyles = styles.OfType<ExportStructStyle>();
        ExportStyles(asset, assetStyles);
    }

    public MeshExport(string name, MeshDefinition mesh, Func<string, Stream> openCustomAssetResource, EExportType exportType, ExportDataMeta metaData) : base(name, exportType, metaData)
    {
        string ExportCustom(string path)
        {
            using var stream = openCustomAssetResource(path);

            var outPathPortion = path.SubstringAfter("Assets/");
            var outPath = Path.Combine(metaData.AssetsRoot, outPathPortion);
            Directory.CreateDirectory(outPath.SubstringBeforeLast("/"));
            File.WriteAllBytes(outPath, stream.ReadToEnd());

            return outPathPortion;
        }
        
        var exportMesh = new ExportMesh();
        exportMesh.Name = name;
        exportMesh.Path = ExportCustom(mesh.Path);

        for (var matIndex = 0; matIndex < mesh.Materials.Length; matIndex++)
        {
            var material = mesh.Materials[matIndex];
            
            var exportMaterial = new ExportMaterial();
            exportMaterial.Name = material.Name;
            exportMaterial.Slot = matIndex;
            exportMaterial.Hash = material.Name.GetHashCode();

            foreach (var texture in material.Textures)
            {
                exportMaterial.Textures.Add(new TextureParameter(texture.Slot, new ExportTexture(ExportCustom(texture.Path), true,
                    TextureCompressionSettings.TC_Default)));
            }
            
            exportMesh.Materials.Add(exportMaterial);
        }
        
        Meshes.Add(exportMesh);
        
    }

    public void Export(UObject asset, EExportType exportType)
    {
        switch (exportType)
        {
            case EExportType.Outfit:
            {
                UAnimMontage? montage = asset.GetOrDefault<UAnimMontage?>("FrontendAnimMontageIdleOverride");
                var parts = asset.GetOrDefault("BaseCharacterParts", Array.Empty<UObject>());
                if (asset.TryGetValue(out UObject heroDefinition, "HeroDefinition"))
                {
                    if (parts.Length == 0 && heroDefinition.TryGetValue(out UObject[] specializations, "Specializations"))
                    {
                        parts = specializations.First().GetOrDefault("CharacterParts", Array.Empty<UObject>());
                    }

                    montage ??= heroDefinition.GetOrDefault<UAnimMontage?>("FrontendAnimMontageIdleOverride");
                }
                
                foreach (var part in parts)
                {
                    Meshes.AddIfNotNull(Context.CharacterPart(part));
                    
                    montage ??= part.GetOrDefault<UAnimMontage?>("FrontendAnimMontageIdleOverride");
                }

                if (Meshes.FirstOrDefault(mesh => mesh is ExportPart { Type: EFortCustomPartType.Body }) is ExportPart bodyPart)
                {
                    montage ??= bodyPart.GenderPermitted switch
                    {
                        EFortCustomGender.Female => Context.Meta.Provider.FemaleLobbyMontages
                            .FirstOrDefault(m => m.Name.Contains("02_Rebirth", StringComparison.OrdinalIgnoreCase))
                            ?? Context.Meta.Provider.FemaleLobbyMontages.Random()!,
                        _ => Context.Meta.Provider.MaleLobbyMontages.Random()!
                    };
                }
                
                if ((Context.Meta.Settings.ImportLobbyPoses || Context.Meta.ExportLocation.IsViewer) && montage is not null)
                {
                    Animation = new AnimExport(montage.Name, montage, [], EExportType.Animation, Context.Meta, null);
                }
                
                break;
            }
            case EExportType.CharacterPart:
            {
                Meshes.AddIfNotNull(Context.CharacterPart(asset));
                
                break;
            }
            case EExportType.Backpack:
            {
                var parts = asset.GetOrDefault("CharacterParts", Array.Empty<UObject>());
                foreach (var part in parts)
                {
                    Meshes.AddIfNotNull(Context.CharacterPart(part));
                }
                
                break;
            }
            case EExportType.Pickaxe:
            {
                var weapon = asset.GetOrDefault<UObject?>("WeaponDefinition");
                if (weapon is null) break;

                Meshes.AddRange(Context.WeaponDefinition(weapon));
                break;
            }
            case EExportType.Glider:
            {
                var mesh = asset.GetOrDefault<USkeletalMesh?>("SkeletalMesh");
                if (mesh is null) break;

                var part = Context.Mesh(mesh);
                if (part is null) break;

                var overrideMaterials = asset.GetOrDefault("MaterialOverrides", Array.Empty<FStructFallback>());
                foreach (var overrideMaterial in overrideMaterials)
                {
                    part.OverrideMaterials.AddIfNotNull(Context.OverrideMaterial(overrideMaterial));
                }

                Meshes.Add(part);
                break;
            }
            case EExportType.Pet:
            {
                // backpack meshes
                var parts = asset.GetOrDefault("CharacterParts", Array.Empty<UObject>());
                foreach (var part in parts) Meshes.AddIfNotNull(Context.CharacterPart(part));

                // pet mesh
                var petAsset = asset.Get<UObject>("DefaultPet");
                var prefabClassPath = petAsset.Get<FSoftObjectPath>("PetPrefabClass");
                var prefabExports = Context.Meta.Provider.Provider.LoadAllObjects(prefabClassPath.AssetPathName.Text.SubstringBeforeLast("."));
                if (prefabExports.FirstOrDefault(export => export.Name.Equals("PetMesh0")) is not USkeletalMeshComponentBudgeted meshComponent) break;
                
                var mesh = meshComponent.GetSkeletalMesh().Load<USkeletalMesh>();
                if (mesh is null) break;

                var exportMesh = Context.Mesh<ExportPart>(mesh);
                if (exportMesh is null) break;
                
                var meta = new ExportPoseAssetMeta();
                if (meshComponent.TryGetValue(out UAnimBlueprintGeneratedClass animBlueprint, "AnimClass"))
                {
                    var animBlueprintData = animBlueprint.ClassDefaultObject.Load()!;
                    if (animBlueprintData.TryGetValue(out UPoseAsset poseAsset, "FacePoseAsset"))
                    {
                        meta.PoseAsset = Context.Export(poseAsset); // most pets have empty pose assets now but whatever
                    }
                }

                exportMesh.Meta = meta;
                
                Meshes.AddIfNotNull(exportMesh);

                break;
            }
            case EExportType.Toy:
            {
                var actor = asset.Get<UBlueprintGeneratedClass>("ToyActorClass");

                var exportComponent = GetComponent(actor);
                exportComponent ??= GetComponent(actor.SuperStruct.Load<UBlueprintGeneratedClass>());
                if (exportComponent is null) break;

                Meshes.AddIfNotNull(Context.MeshComponent(exportComponent));
                break;

                UStaticMeshComponent? GetComponent(UBlueprintGeneratedClass? blueprint)
                {
                    if (blueprint is null) return null;
                    if (!blueprint.TryGetValue(out UObject internalComponentHandler, "InheritableComponentHandler")) return null;

                    var records = internalComponentHandler.GetOrDefault("Records", Array.Empty<FStructFallback>());
                    foreach (var record in records)
                    {
                        var component = record.Get<UObject>("ComponentTemplate");
                        if (component is not UStaticMeshComponent staticMeshComponent) continue;

                        return staticMeshComponent;
                    }

                    return null;
                }
            }
            case EExportType.Prop:
            {
                var levelSaveRecord = asset.Get<ULevelSaveRecord>("ActorSaveRecord");
                AddObjects(Context.LevelSaveRecord(levelSaveRecord));
                break;
            }
            case EExportType.Prefab:
            {
                if (asset.TryGetValue(out ULevelSaveRecord baseSaveRecord, "LevelSaveRecord"))
                {
                    throw new NotSupportedException("Legacy level save record prefabs are not supported.");
                }
                
                var recordCollectionLazy = asset.GetOrDefault<FPackageIndex?>("PlaysetPropLevelSaveRecordCollection");
                if (recordCollectionLazy is null || recordCollectionLazy.IsNull || !recordCollectionLazy.TryLoad(out var recordCollection) || recordCollection is null) break;

                var props = recordCollection.GetOrDefault<FStructFallback[]>("Items");
                var totalProps = props.Length;
                var currentProp = 0;
                foreach (var prop in props)
                {
                    if (Context.CancellationToken.IsCancellationRequested) break;
                    
                    currentProp++;
                    
                    var levelSaveRecord = prop.GetOrDefault<UObject?>("LevelSaveRecord");
                    if (levelSaveRecord is null) continue;

                    var targetSaveRecord = levelSaveRecord.GetOrDefault<ULevelSaveRecord?>("ActorSaveRecord") ?? prop.GetOrDefault<ULevelSaveRecord?>("LevelSaveRecord");
                    if (targetSaveRecord is null) continue;
                    
                    var transform = prop.GetOrDefault<FTransform>("Transform");
                    var objects = Context.LevelSaveRecord(targetSaveRecord);
                    foreach (var mesh in objects)
                    {
                        mesh.Location += transform.Translation;
                        mesh.Rotation += transform.Rotator();
                        mesh.Scale *= transform.Scale3D;
                    }
                    
                    Context.Meta.OnUpdateProgress(objects.FirstOrDefault()?.Name ?? "Prop", currentProp, totalProps);

                    AddObjects(objects);
                }

                break;
            }
            case EExportType.Mesh:
            case EExportType.WeaponMod:
            case EExportType.Build:
            {
                if (asset is UBlueprintGeneratedClass blueprintGeneratedClass)
                {
                    AddObjects(Context.Blueprint(blueprintGeneratedClass));
                }
                else if (asset is UFortBuildingInstructions buildingInstructions)
                {
                    Meshes.AddIfNotNull(Context.FortBuildingInstructions(buildingInstructions));
                }
                else
                {
                    Meshes.AddIfNotNull(Context.Mesh(asset));
                }
                break;
            }
            case EExportType.World:
            {
                if (asset is not UWorld world) break;

                Name = world.Owner?.Name.SubstringAfterLast("/") ?? world.Name;
                Meshes.AddRange(Context.World(world));
                break;
            }
            case EExportType.Item:
            {
                Meshes.AddRange(Context.WeaponDefinition(asset));
                break;
            }
            case EExportType.Resource:
            {
                Meshes.AddRange(Context.WeaponDefinition(asset));
                break;
            }
            case EExportType.Trap:
            {
                var actor = asset.Get<UBlueprintGeneratedClass>("BlueprintClass").ClassDefaultObject.Load();
                if (actor is null) break;

                var staticMesh = actor.GetOrDefault<UBaseBuildingStaticMeshComponent?>("StaticMeshComponent");
                if (staticMesh is not null)
                {
                    Meshes.AddIfNotNull(Context.MeshComponent(staticMesh));
                }

                var components = Context.Meta.Provider.Provider.LoadAllObjects(actor.GetPathName().SubstringBeforeLast("."));
                foreach (var component in components)
                {
                    if (component.Name.Equals(staticMesh?.Name)) continue;
                    Meshes.AddIfNotNull(Context.MeshComponent(component));
                }

                break;
            }
            case EExportType.Sprite:
            {
                var mesh = asset.GetDataListItem<USkeletalMesh>("SkeletalMesh");
                var exportMesh = Context.Mesh(mesh);

                var material = asset.GetDataListItem<UMaterialInterface>("Material");
                var exportMaterial = Context.Material(material, 0);
                exportMesh?.OverrideMaterials.AddIfNotNull(exportMaterial);

                Meshes.AddIfNotNull(exportMesh);

                break;
            }
            case EExportType.FallGuysOutfit:
            {
                var parts = asset.GetOrDefault("BaseCharacterParts", Array.Empty<UObject>());
                foreach (var part in parts)
                {
                    Meshes.AddIfNotNull(Context.CharacterPart(part));
                }

                var bodyParams = new ExportOverrideParameters {MaterialNameToAlter = "MI_BeanChar_Body_Base"};
                ExportOverrideParameters costumeParams = null;
                ExportOverrideParameters headCostumeParams = null;
                
                // Costume material is always in slot 1 of the last mesh
                if (Meshes.Last().Materials.Count > 1)
                    costumeParams = new ExportOverrideParameters {MaterialNameToAlter = Meshes.Last().Materials[1].Name};
                
                // Head costume is a separate mesh, so we know one is used when there are 2+ meshes
                if (Meshes.Count > 1)
                    headCostumeParams = new ExportOverrideParameters {MaterialNameToAlter = Meshes[0].Materials[0].Name};
                

                var additionalFields = asset.GetOrDefault("AdditionalDataFields", Array.Empty<FPackageIndex>());
                foreach (var additionalField in additionalFields)
                {
                    var field = additionalField.Load();
                    if (field is null) continue;
                    if (!field.ExportType.Equals("BeanCosmeticItemDefinitionBase")) continue;

                    // Eye
                    ColorIndex("BodyEyesColorIndex", "Body_EyesColor", bodyParams);
                    MaterialTypeIndex("BodyEyesMaterialTypeIndex", "Body_Eyes_MaterialProps", bodyParams);
                        
                    // Main
                    ColorIndex("BodyMainColorIndex", "Body_MainColor", bodyParams);
                    MaterialTypeIndex("BodyMainMaterialTypeIndex", "Body_MaterialProps", bodyParams);
                    
                    // Pattern
                    Texture("Body_Pattern", "Body_Pattern", bodyParams);
                    ColorIndex("BodySecondaryColorIndex", "Body_SecondaryColor", bodyParams);
                    MaterialTypeIndex("BodySecondaryMaterialTypeIndex", "Body_Secondary_MaterialProps", bodyParams);
                    
                    // Face Plate
                    ColorIndex("BodyFaceplateColorIndex", "Body_FacePlateColor", bodyParams);
                    MaterialTypeIndex("BodyFaceplateMaterialTypeIndex", "Body_Faceplate_MaterialProps", bodyParams);
                    
                    // Face Items
                    ColorIndex("EyelashesColorIndex", "Eyelashes_Color", bodyParams);
                    MaterialTypeIndex("EyelashesMaterialTypeIndex", "Eyelashes_MaterialProps", bodyParams);
                    ColorIndex("GlassesFrameColorIndex", "Glasses_Frame_Color", bodyParams);
                    MaterialTypeIndex("GlassesFrameMaterialTypeIndex", "Glasses_Frame_MaterialProps", bodyParams);
                    ColorIndex("GlassesLensesColorIndex", "Glasses_Lense_Color", bodyParams);
                    MaterialTypeIndex("GlassesLensesMaterialTypeIndex", "Glasses_Lense_MaterialProps", bodyParams);

                    bodyParams.Vectors.Add(new VectorParameter("Body_GlassesEyeLashes", new FLinearColor
                    {
                        R = field.GetOrDefault<bool>("bGlasses") ? 1 : 0,
                        G = field.GetOrDefault<bool>("bGlassesLenses") ? 1 : 0,
                        B = field.GetOrDefault<bool>("bEyelashes") ? 1 : 0
                    }));

                    if (costumeParams != null)
                    {
                        // Costume
                        ColorIndex("CostumeMainColorIndex", "Costume_MainColor", costumeParams);
                        MaterialTypeIndex("CostumeMainMaterialTypeIndex", "Costume_MainMaterialProps", costumeParams);
                        ColorIndex("CostumeSecondaryColorIndex", "Costume_Secondary_Color", costumeParams);
                        MaterialTypeIndex("CostumeSecondaryMaterialTypeIndex", "Costume_SecondaryMaterialProps", costumeParams);
                        ColorIndex("CostumeAccentColorIndex", "Costume_AccentColor", costumeParams);
                        MaterialTypeIndex("CostumeAccentMaterialTypeIndex", "Costume_AccentMaterialProps", costumeParams);
                        AtlasTextureSlotIndex("CostumePatternAtlasTextureSlot", "Costume_UVPatternPosition", costumeParams);
                    }
                    
                    if (headCostumeParams != null)
                    {
                        // Head Costume
                        ColorIndex("HeadCostumeMainColorIndex", "Head_Costume_MainColor", headCostumeParams);
                        MaterialTypeIndex("HeadCostumeMainMaterialTypeIndex", "Head_Costume_MainMaterialProps", headCostumeParams);
                        ColorIndex("HeadCostumeSecondaryColorIndex", "Head_Costume_Secondary_Color", headCostumeParams);
                        MaterialTypeIndex("HeadCostumeSecondaryMaterialTypeIndex", "Head_Costume_SecondaryMaterialProps", headCostumeParams);
                        ColorIndex("HeadCostumeAccentColorIndex", "Head_Costume_AccentColor", headCostumeParams);
                        MaterialTypeIndex("HeadCostumeAccentMaterialTypeIndex", "Head_Costume_AccentMaterialProps", headCostumeParams);
                        AtlasTextureSlotIndex("HeadCostumePatternAtlasTextureSlot", "Head_Costume_UVPatternPosition", headCostumeParams);
                    }
                    
                    continue;
                    
                    void AtlasTextureSlotIndex(string propertyName, string shaderName, ExportOverrideParameters parameterSet)
                    {
                        if (!field.TryGetValue(out int index, propertyName))
                        {
                            parameterSet.Vectors.Add(new VectorParameter(shaderName, new FLinearColor(0, 0.5f, 0, 0)));
                            return;
                        }

                        // do we know why this is inverted? no
                        // do we care? probably not
                        index = index switch
                        {
                            1 => 4,
                            2 => 3,
                            3 => 2,
                            4 => 1
                        };

                        var offset = Context.Meta.Provider.BeanstalkAtlasTextureUVs[index];
                        parameterSet.Vectors.Add(new VectorParameter(shaderName, new FLinearColor(offset.X, offset.Y, offset.Z, 0)));
                    }

                    void ColorIndex(string propertyName, string shaderName, ExportOverrideParameters parameterSet)
                    {
                        if (!field.TryGetValue(out int index, propertyName)) return;
                    
                        var color = Context.Meta.Provider.BeanstalkColors[index];
                        parameterSet.Vectors.Add(new VectorParameter(shaderName, color.ToLinearColor()));
                    }
                    
                    void MaterialTypeIndex(string propertyName, string shaderName, ExportOverrideParameters parameterSet)
                    {
                        if (!field.TryGetValue(out int index, propertyName)) return;
                    
                        var color = Context.Meta.Provider.BeanstalkMaterialProps[index];
                        parameterSet.Vectors.Add(new VectorParameter(shaderName, color));
                    }
                    
                    void Texture(string propertyName, string shaderName, ExportOverrideParameters parameterSet)
                    {
                        if (!field.TryGetValue(out UTexture2D texture, propertyName)) return;
                    
                        parameterSet.Textures.AddUnique(new TextureParameter(shaderName, 
                            new ExportTexture(Context.Export(texture), texture.SRGB, texture.CompressionSettings)));
                    }
                }
                    
                bodyParams.Hash = bodyParams.GetHashCode();
                OverrideParameters.Add(bodyParams);

                if (costumeParams != null)
                {
                    costumeParams.Hash = costumeParams.GetHashCode();
                    OverrideParameters.Add(costumeParams);
                }

                if (headCostumeParams != null)
                {
                    headCostumeParams.Hash = headCostumeParams.GetHashCode();
                    OverrideParameters.Add(headCostumeParams);
                }
                
                break;
            }
            case EExportType.FestivalBass:
            case EExportType.FestivalDrum:
            case EExportType.FestivalGuitar:
            case EExportType.FestivalKeytar:
            case EExportType.FestivalMic:
            {
                if (asset.TryGetValue(out USkeletalMesh mesh, "Mesh"))
                {
                    var exportMesh = Context.Mesh(mesh);

                    var material = asset.GetOrDefault<UMaterialInterface>("Material");
                    exportMesh?.Materials.AddIfNotNull(Context.Material(material, 0));

                    Meshes.AddIfNotNull(exportMesh);
                }

                if (asset.TryGetValue(out USkeletalMesh leftHandMesh, "LeftHandMesh"))
                {
                    var exportMesh = Context.Mesh(leftHandMesh);

                    var material = asset.GetOrDefault<UMaterialInterface>("LeftHandMaterial");
                    exportMesh?.Materials.AddIfNotNull(Context.Material(material, 0));

                    Meshes.AddIfNotNull(exportMesh);
                }

                if (asset.TryGetValue(out USkeletalMesh auxiliaryMesh, "AuxiliaryMesh"))
                {
                    var exportMesh = Context.Mesh(auxiliaryMesh);
                    if (exportMesh is null) break;

                    if (asset.TryGetValue(out UMaterialInterface auxMaterial, "AuxiliaryMaterial"))
                        exportMesh?.Materials.AddIfNotNull(Context.Material(auxMaterial, 0));

                    if (asset.TryGetValue(out UMaterialInterface auxMaterial2, "AuxiliaryMaterial2"))
                        exportMesh?.Materials.AddIfNotNull(Context.Material(auxMaterial2, 1));

                    Meshes.AddIfNotNull(exportMesh);
                }


                break;
            }
            case EExportType.Wildlife:
            {
                Meshes.AddIfNotNull(Context.Mesh(asset));
                break;
            }
            case EExportType.Vehicle:
            case EExportType.RocketRacingVehicles:
            {
                ExportVehicleOrCar(asset);
                break;
            }
            case EExportType.SideKick:
            {
                var parts = asset.GetOrDefault<UObject[]>("CharacterParts", []);
                foreach (var part in parts)
                {
                    Meshes.AddIfNotNull(Context.CharacterPart(part));
                }
                
                break;
            }
            case EExportType.Kicks:
            {
                var parts = asset.GetOrDefault("CharacterParts", Array.Empty<UObject>());
                foreach (var part in parts)
                {
                    if (!part.TryGetValue(out FInstancedStruct[] dataList, "CosmeticPartDataList"))
                        continue;
                    
                    var skeletalMesh = dataList
                        .GetItemOrDefault<FStructFallback[]>("SkeletalMeshParameters")?
                        .FirstOrDefault(p => p.Get<string>("ParameterName").Equals("ShoeMesh"))?
                        .Get<FSoftObjectPath>("ParameterValue")
                        .LoadOrDefault<USkeletalMesh>();
                    
                    var material = dataList
                        .GetItemOrDefault<FStructFallback[]>("MaterialParameters")?
                        .FirstOrDefault(p => p.Get<string>("ParameterName").Equals("ShoeMaterial"))?
                        .Get<FSoftObjectPath>("ParameterValue")
                        .LoadOrDefault<UMaterialInterface>();

                    var exportMesh = Context.Mesh(skeletalMesh);
                    exportMesh?.Materials.AddIfNotNull(Context.Material(material, 0));
                    Meshes.AddIfNotNull(exportMesh);
                }
                
                break;
            }
        }
    }

    private void ExportVehicleOrCar(UObject asset)
    {
        // 1. Gameplay BR Vehicle (FortVehicleItemDefinition -> VehicleActorClass Blueprint)
        if (asset.TryGetValue(out UBlueprintGeneratedClass vehicleBlueprint, "VehicleActorClass") && vehicleBlueprint is not null)
        {
            var objects = Context.Blueprint(vehicleBlueprint);
            objects.RemoveAll(o => o is ExportMesh em && IsVehicleHelperMesh(em.Name));

            // Fallback: inspect package exports for FortVehicleSkelMeshComponent / SkeletalMeshComponent if Blueprint CDO skipped it
            if (!objects.Any(o => o is ExportMesh { IsEmpty: false }) && vehicleBlueprint.Owner is { } pkg)
            {
                foreach (var exp in pkg.GetExports())
                {
                    if (exp is USkeletalMeshComponent skelComp)
                    {
                        var em = Context.MeshComponent(skelComp);
                        if (em is not null && !IsVehicleHelperMesh(em.Name))
                            objects.Add(em);
                    }
                    else if (exp is UStaticMeshComponent statComp && !IsVehicleHelperMesh(statComp.Name))
                    {
                        var em = Context.MeshComponent(statComp);
                        if (em is not null && !IsVehicleHelperMesh(em.Name))
                            objects.Add(em);
                    }
                }
            }

            AddObjects(objects);

            // Attach 4 wheels to BR wheeled vehicles (e.g. Valet_BasicSUV, Sedan, Pickup, Whiplash) if the Blueprint
            // only exposed the chassis skeletal mesh without wheel sub-components!
            var hasWheelChild = Meshes.Any(m =>
                m.Name.Contains("Wheel", StringComparison.OrdinalIgnoreCase)
                || m.Name.Contains("Tire", StringComparison.OrdinalIgnoreCase)
                || m.Children.Any(c => c.Name.Contains("Wheel", StringComparison.OrdinalIgnoreCase)
                                       || c.Name.Contains("Tire", StringComparison.OrdinalIgnoreCase)));
            if (!hasWheelChild)
            {
                USkeletalMesh? FindChassisSkel(IEnumerable<ExportMesh> list)
                {
                    foreach (var m in list)
                    {
                        if (m.SourceMesh is USkeletalMesh sk) return sk;
                        var ch = FindChassisSkel(m.Children);
                        if (ch is not null) return ch;
                    }
                    return null;
                }

                var brChassisSkel = FindChassisSkel(Meshes);
                if (brChassisSkel is not null)
                {
                    var brWheelBones = CollectWheelBoneTransforms(brChassisSkel, asset);
                    if (brWheelBones.Count >= 4)
                    {
                        UObject? brWheelMesh = null;
                        // Try Blueprint CDO wheel/tire mesh property first, then fall back to standard OEM tire mesh
                        var cdo = vehicleBlueprint.ClassDefaultObject?.Load();
                        if (cdo is not null)
                            brWheelMesh = FindMeshInPropertyHolder(cdo, depth: 0);
                        if (brWheelMesh is null || ReferenceEquals(brWheelMesh, brChassisSkel))
                        {
                            var prov = Context.Meta.Provider.Provider;
                            string[] fallbackWheels =
                            [
                                "FortniteGame/Plugins/GameFeatures/VehicleCosmetics/Content/Wheels/OEM/Meshes/SK_Wheel_OEM",
                                "FortniteGame/Content/Athena/DrivableVehicles/Valet/BasicCar/Meshes/Valet_BasicCar_Tire"
                            ];
                            foreach (var wp in fallbackWheels)
                            {
                                if (prov.TryLoadPackageObject(wp, out var wObj) && (wObj is USkeletalMesh || wObj is UStaticMesh))
                                {
                                    brWheelMesh = wObj;
                                    break;
                                }
                            }
                        }

                        if (brWheelMesh is not null)
                        {
                            var wRadius = EstimateWheelRadiusCm(brWheelMesh);
                            var baseWheel = Context.Mesh(brWheelMesh);
                            if (baseWheel is not null)
                            {
                                for (var i = 0; i < brWheelBones.Count; i++)
                                {
                                    var (boneName, loc, rot, boneScale) = brWheelBones[i];
                                    var wheelExport = i == 0 ? baseWheel : CloneExportMeshShallow(baseWheel);
                                    wheelExport.Name = $"{brWheelMesh.Name}_{boneName}";
                                    wheelExport.Location = loc;
                                    wheelExport.Rotation = rot;
                                    var uniformFit = 1.0f;
                                    if (wRadius > 12f && loc.Z > 15f && loc.Z < 95f && MathF.Abs(wRadius - loc.Z) > loc.Z * 0.06f)
                                        uniformFit = Math.Clamp(loc.Z / wRadius, 0.58f, 1.35f);
                                    wheelExport.Scale = new FVector(
                                        MathF.Abs(boneScale.X) * uniformFit,
                                        MathF.Abs(boneScale.Y) * uniformFit,
                                        MathF.Abs(boneScale.Z) * uniformFit);
                                    Meshes.Add(wheelExport);
                                }
                            }
                        }
                    }
                }
            }
            return;
        }

        // 2. Locker / Rocket Racing Cosmetic Car Body (FortVehicleCosmeticsItemDefinition_Body -> VehicleCosmeticsItemDefinition_Body)
        var vcid = asset;
        if (asset.TryGetValue(out FSoftObjectPath vcidSoft, "VehicleCosmeticsItemDef") && vcidSoft.TryLoad(out var loadedVcid) && loadedVcid is not null)
            vcid = loadedVcid;
        else if (asset.TryGetValue(out UObject vcidObj, "VehicleCosmeticsItemDef") && vcidObj is not null)
            vcid = vcidObj;

        var bodyMeshObj = FindVehicleMesh(vcid, isWheel: false) ?? FindVehicleMesh(asset, isWheel: false);
        if (bodyMeshObj is null)
            return;

        var bodyExport = Context.Mesh(bodyMeshObj);
        if (bodyExport is null)
            return;

        // Apply DefaultSkinMaterial only to placeholder/empty slots so headlights, glass & interior stay intact
        if (TryLoadVehicleProperty<UMaterialInterface>(vcid, "DefaultSkinMaterial", out var skinMat) && skinMat is not null
            && bodyMeshObj is USkeletalMesh bodySkelForMat)
        {
            var applied = false;
            for (var slot = 0; slot < bodySkelForMat.Materials.Length; slot++)
            {
                var matName = bodySkelForMat.Materials[slot]?.Name ?? string.Empty;
                if (string.IsNullOrEmpty(matName)
                    || matName.Contains("Default", StringComparison.OrdinalIgnoreCase)
                    || matName.Contains("WorldGrid", StringComparison.OrdinalIgnoreCase)
                    || matName.Contains("Placeholder", StringComparison.OrdinalIgnoreCase))
                {
                    bodyExport.OverrideMaterials.AddIfNotNull(Context.Material(skinMat, slot));
                    applied = true;
                }
            }
            if (!applied && bodySkelForMat.Materials.Length == 0)
                bodyExport.OverrideMaterials.AddIfNotNull(Context.Material(skinMat, 0));
        }

        Meshes.Add(bodyExport);

        // Attach 4 default wheels at the car skeleton's wheel bones so Locker Cars open complete with tires!
        if (bodyMeshObj is USkeletalMesh bodySkel)
        {
            UObject? wheelMeshObj = null;
            var provider = Context.Meta.Provider.Provider;
            var vcidPath = vcid.GetPathName().Replace('\\', '/');
            string? codename = null;
            var bodiesIdx = vcidPath.IndexOf("/Bodies/", StringComparison.OrdinalIgnoreCase);
            if (bodiesIdx >= 0)
            {
                var afterBodies = vcidPath[(bodiesIdx + "/Bodies/".Length)..];
                var slashIdx = afterBodies.IndexOf('/');
                if (slashIdx > 0)
                    codename = afterBodies[..slashIdx];
            }

            if (TryLoadVehicleProperty<UObject>(vcid, "DefaultWheelItemDef", out var wheelDef) && wheelDef is not null)
                wheelMeshObj = FindVehicleMesh(wheelDef, isWheel: true);

            if (!string.IsNullOrEmpty(codename)
                && (wheelMeshObj is null || wheelMeshObj.Name.Contains("OEM", StringComparison.OrdinalIgnoreCase)))
            {
                var wheelSegment = $"/Wheels/{codename}/";
                string? matchedWheelKey = null;
                var bestScore = int.MinValue;
                foreach (var fileKey in GetVehicleCosmeticMeshFiles(provider))
                {
                    if (!fileKey.Contains(wheelSegment, StringComparison.OrdinalIgnoreCase)) continue;
                    var fn = Path.GetFileNameWithoutExtension(fileKey);
                    if (fn.Contains("Shadow", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("LOD", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Collision", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("Proxy", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var score = fn.StartsWith("SK_", StringComparison.OrdinalIgnoreCase) ? 30
                              : fn.StartsWith("SM_", StringComparison.OrdinalIgnoreCase) ? 20 : 0;
                    if (score == 0) continue;
                    if (fn.Contains(codename, StringComparison.OrdinalIgnoreCase)) score += 20;
                    if (fn.Contains("Wheel", StringComparison.OrdinalIgnoreCase)) score += 10;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        matchedWheelKey = fileKey[..^".uasset".Length];
                    }
                }
                if (matchedWheelKey is not null
                    && provider.TryLoadPackageObject(matchedWheelKey, out var customWheelObj)
                    && (customWheelObj is USkeletalMesh || customWheelObj is UStaticMesh))
                {
                    wheelMeshObj = customWheelObj;
                }
            }

            if (wheelMeshObj is not null)
            {
                var wheelBones = CollectWheelBoneTransforms(bodySkel, vcid);
                var wheelRadiusCm = EstimateWheelRadiusCm(wheelMeshObj);
                var baseWheelExport = Context.Mesh(wheelMeshObj);
                if (baseWheelExport is not null)
                {
                    for (var i = 0; i < wheelBones.Count; i++)
                    {
                        var (boneName, loc, rot, boneScale) = wheelBones[i];
                        var wheelExport = i == 0 ? baseWheelExport : CloneExportMeshShallow(baseWheelExport);
                        wheelExport.Name = $"{wheelMeshObj.Name}_{boneName}";
                        wheelExport.Location = loc;
                        wheelExport.Rotation = rot;

                        // Fit wheel radius to the car's exact hub height (loc.Z) so tires touch the ground & match wheel-arch scale on all cars (supercars, sedans & SUVs)
                        var uniformFit = 1.0f;
                        var effectiveRadius = wheelRadiusCm * MathF.Max(MathF.Abs(boneScale.Z), 0.1f);
                        if (effectiveRadius > 10f && loc.Z > 14f && loc.Z < 85f)
                        {
                            uniformFit = Math.Clamp(loc.Z / effectiveRadius, 0.55f, 1.65f);
                        }
                        wheelExport.Scale = new FVector(
                            MathF.Abs(boneScale.X) * uniformFit,
                            MathF.Abs(boneScale.Y) * uniformFit,
                            MathF.Abs(boneScale.Z) * uniformFit);
                        Meshes.Add(wheelExport);
                    }
                }
            }
        }
    }

    private static float EstimateWheelRadiusCm(UObject wheelMeshObj)
    {
        try
        {
            FBoxSphereBounds? bounds = wheelMeshObj switch
            {
                USkeletalMesh sk => sk.ImportedBounds,
                UStaticMesh sm => sm.RenderData?.Bounds,
                _ => null
            };
            if (bounds is not null)
            {
                // Wheel radius is half its X/Z diameter (X=forward, Z=up, Y=axle width)
                var r = MathF.Max(bounds.BoxExtent.X, bounds.BoxExtent.Z);
                if (r > 10f && r < 120f)
                    return r;
            }
        }
        catch { }
        return 0f;
    }

    private static ExportMesh CloneExportMeshShallow(ExportMesh src)
    {
        var copy = new ExportMesh
        {
            Name = src.Name,
            Path = src.Path,
            NumLods = src.NumLods,
            SourceMesh = src.SourceMesh,
            Location = src.Location,
            Rotation = src.Rotation,
            Scale = src.Scale
        };
        copy.Materials.AddRange(src.Materials);
        copy.OverrideMaterials.AddRange(src.OverrideMaterials);
        copy.TextureData.AddRange(src.TextureData);
        return copy;
    }

    private static bool IsVehicleHelperMesh(string name) =>
        name.Contains("Collision", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Reticle", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Trigger", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Bounds", StringComparison.OrdinalIgnoreCase)
        || name.Contains("ShadowProxy", StringComparison.OrdinalIgnoreCase);

    private static bool TryLoadVehicleProperty<T>(IPropertyHolder holder, string propName, out T? result) where T : UObject
    {
        result = null;
        if (holder.TryGetValue(out T direct, propName) && direct is not null)
        {
            result = direct;
            return true;
        }
        if (holder.TryGetValue(out FSoftObjectPath soft, propName) && soft.TryLoad(out T loaded) && loaded is not null)
        {
            result = loaded;
            return true;
        }
        return false;
    }

    private UObject? FindVehicleMesh(UObject holder, bool isWheel)
    {
        // Step A: Direct or nested property search inside SkeletalMeshInfo / MeshInfo / DataList
        var fromProps = FindMeshInPropertyHolder(holder, depth: 0);
        if (fromProps is not null)
            return fromProps;

        // Step B: Resolve sibling /Meshes/ folder from WheelAttachSkeletonReference, DefaultSkinMaterial, or asset package path!
        var folderHints = new List<string>(4);
        if (holder.TryGetValue(out FSoftObjectPath skelRef, "WheelAttachSkeletonReference") && !string.IsNullOrEmpty(skelRef.AssetPathName.Text))
            folderHints.Add(skelRef.AssetPathName.Text);
        if (holder.TryGetValue(out FSoftObjectPath skinRef, "DefaultSkinMaterial") && !string.IsNullOrEmpty(skinRef.AssetPathName.Text))
            folderHints.Add(skinRef.AssetPathName.Text);
        if (holder.TryGetValue(out FSoftObjectPath animRef, "AnimClass") && !string.IsNullOrEmpty(animRef.AssetPathName.Text))
            folderHints.Add(animRef.AssetPathName.Text);
        folderHints.Add(holder.GetPathName());

        foreach (var hint in folderHints)
        {
            var mesh = TryFindVehicleMeshInSiblingFolder(hint, isWheel);
            if (mesh is not null)
                return mesh;
        }

        return null;
    }

    private UObject? FindMeshInPropertyHolder(IPropertyHolder holder, int depth)
    {
        if (depth > 3) return null;
        foreach (var prop in holder.Properties)
        {
            var name = prop.Name.Text;
            if (name.Contains("Skeleton", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Physics", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Collision", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Audio", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Anim", StringComparison.OrdinalIgnoreCase))
                continue;

            var val = prop.Tag?.GenericValue;
            if (val is FSoftObjectPath soft && !string.IsNullOrEmpty(soft.AssetPathName.Text))
            {
                var p = soft.AssetPathName.Text;
                if (p.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("SK_", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("SM_", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Mesh", StringComparison.OrdinalIgnoreCase))
                {
                    if (soft.TryLoad(out var loaded) && (loaded is USkeletalMesh || loaded is UStaticMesh))
                        return loaded;
                }
            }
            else if (val is FPackageIndex { IsNull: false } pkgIdx)
            {
                var p = pkgIdx.ResolvedObject?.GetPathName() ?? string.Empty;
                if (p.Contains("SK_", StringComparison.OrdinalIgnoreCase) || p.Contains("SM_", StringComparison.OrdinalIgnoreCase) || name.Contains("Mesh", StringComparison.OrdinalIgnoreCase))
                {
                    if (pkgIdx.TryLoad(out var loaded) && (loaded is USkeletalMesh || loaded is UStaticMesh))
                        return loaded;
                }
            }
            else if (val is FStructFallback subStruct)
            {
                var found = FindMeshInPropertyHolder(subStruct, depth + 1);
                if (found is not null) return found;
            }
            else if (val is UScriptArray arr)
            {
                foreach (var item in arr.Properties)
                {
                    if (item?.GenericValue is FStructFallback arrStruct)
                    {
                        var found = FindMeshInPropertyHolder(arrStruct, depth + 1);
                        if (found is not null) return found;
                    }
                    else if (item?.GenericValue is FSoftObjectPath arrSoft && !string.IsNullOrEmpty(arrSoft.AssetPathName.Text))
                    {
                        var p = arrSoft.AssetPathName.Text;
                        if ((p.Contains("SK_", StringComparison.OrdinalIgnoreCase) || p.Contains("SM_", StringComparison.OrdinalIgnoreCase))
                            && !p.Contains("Skeleton", StringComparison.OrdinalIgnoreCase)
                            && arrSoft.TryLoad(out var loaded) && (loaded is USkeletalMesh || loaded is UStaticMesh))
                            return loaded;
                    }
                }
            }
        }
        return null;
    }

    private static readonly object _vehicleMeshIndexLock = new();
    private static List<string>? _cachedVehicleCosmeticMeshFiles;

    private static List<string> GetVehicleCosmeticMeshFiles(global::CUE4Parse.FileProvider.IFileProvider provider)
    {
        if (_cachedVehicleCosmeticMeshFiles is not null)
            return _cachedVehicleCosmeticMeshFiles;

        lock (_vehicleMeshIndexLock)
        {
            if (_cachedVehicleCosmeticMeshFiles is not null)
                return _cachedVehicleCosmeticMeshFiles;

            var list = new List<string>(1024);
            foreach (var fileKey in provider.Files.Keys)
            {
                if (!fileKey.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
                if (!fileKey.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase)) continue;
                if (!fileKey.Contains("Vehicle", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(fileKey);
            }
            _cachedVehicleCosmeticMeshFiles = list;
            return list;
        }
    }

    private UObject? TryFindVehicleMeshInSiblingFolder(string assetPath, bool isWheel)
    {
        if (string.IsNullOrWhiteSpace(assetPath)) return null;
        var norm = assetPath.SubstringBeforeLast(".").Replace('\\', '/');
        if (norm.StartsWith("/VehicleCosmetics/", StringComparison.OrdinalIgnoreCase))
            norm = "FortniteGame/Plugins/GameFeatures/VehicleCosmetics/Content/" + norm["/VehicleCosmetics/".Length..];
        else if (norm.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase))
            norm = "FortniteGame/Content/" + norm["/Game/".Length..];

        // If this points directly to a _Skeleton asset, try stripping _Skeleton first (fastest exact match!)
        var provider = Context.Meta.Provider.Provider;
        if (norm.EndsWith("_Skeleton", StringComparison.OrdinalIgnoreCase))
        {
            var directMeshPath = norm[..^"_Skeleton".Length];
            if (provider.TryLoadPackageObject(directMeshPath, out var directObj)
                && (directObj is USkeletalMesh || directObj is UStaticMesh))
                return directObj;
        }

        // Derive the vehicle's root folder (e.g. .../Bodies/Maple/ or .../Wheels/OEM/)
        var dir = norm.SubstringBeforeLast("/");
        if (dir.EndsWith("/Materials", StringComparison.OrdinalIgnoreCase)
            || dir.EndsWith("/Meshes", StringComparison.OrdinalIgnoreCase)
            || dir.EndsWith("/Animation", StringComparison.OrdinalIgnoreCase))
        {
            dir = dir.SubstringBeforeLast("/");
        }
        // Handle Mutable/Bodies/<Name> -> Bodies/<Name> and Mutable/Wheels/<Name> -> Wheels/<Name>
        var searchPrefix = dir.Replace("/Mutable/Bodies/", "/Bodies/", StringComparison.OrdinalIgnoreCase)
                              .Replace("/Mutable/Wheels/", "/Wheels/", StringComparison.OrdinalIgnoreCase);
        if (!searchPrefix.EndsWith('/')) searchPrefix += "/";

        var candidates = searchPrefix.Contains("Vehicle", StringComparison.OrdinalIgnoreCase)
            ? (IEnumerable<string>)GetVehicleCosmeticMeshFiles(provider)
            : provider.Files.Keys;

        string? bestCandidate = null;
        var bestScore = int.MinValue;
        foreach (var fileKey in candidates)
        {
            if (!fileKey.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
            if (!fileKey.Contains(searchPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!fileKey.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase)) continue;

            var fn = fileKey.SubstringAfterLast("/").SubstringBeforeLast(".");
            if (fn.Contains("Skeleton", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("Physics", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("Collision", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("Glass", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("Window", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("Shadow", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("LOD", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("Proxy", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                || fn.Contains("Booster", StringComparison.OrdinalIgnoreCase))
                continue;

            var score = 0;
            if (fn.StartsWith("SK_", StringComparison.OrdinalIgnoreCase)) score += 30;
            else if (fn.StartsWith("SM_", StringComparison.OrdinalIgnoreCase)) score += 20;
            else continue;

            if (isWheel)
            {
                if (fn.Contains("Wheel", StringComparison.OrdinalIgnoreCase)) score += 25;
                if (fn.Contains("Rear", StringComparison.OrdinalIgnoreCase) || fn.Contains("Back", StringComparison.OrdinalIgnoreCase)) score -= 4;
            }
            else
            {
                if (fn.Contains("Body", StringComparison.OrdinalIgnoreCase)) score += 25;
                if (fn.Contains("Wheel", StringComparison.OrdinalIgnoreCase)) score -= 50;
            }
            score -= fn.Length / 4;

            if (score > bestScore)
            {
                bestScore = score;
                bestCandidate = fileKey[..^7];
            }
        }

        if (bestCandidate is not null
            && provider.TryLoadPackageObject(bestCandidate, out var foundObj)
            && (foundObj is USkeletalMesh || foundObj is UStaticMesh))
        {
            return foundObj;
        }

        return null;
    }

    private static List<(string BoneName, FVector Location, FRotator Rotation, FVector Scale)> CollectWheelBoneTransforms(USkeletalMesh bodySkel, UObject vcid)
    {
        var result = new List<(string, FVector, FRotator, FVector)>(4);
        var refSkel = bodySkel.ReferenceSkeleton;
        var boneInfos = refSkel.FinalRefBoneInfo;
        var bonePoses = refSkel.FinalRefBonePose;
        if (boneInfos is null || bonePoses is null || boneInfos.Length == 0)
            return result;

        // Collect explicit socket/bone names from WheelAttachInfos if present
        var requestedBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (vcid.TryGetValue(out FStructFallback[] attachInfos, "WheelAttachInfos"))
        {
            foreach (var info in attachInfos)
            {
                foreach (var p in info.Properties)
                {
                    if (p.Tag?.GenericValue is FName fn && !string.IsNullOrWhiteSpace(fn.Text) && !fn.Text.Equals("None", StringComparison.OrdinalIgnoreCase))
                        requestedBones.Add(fn.Text);
                    else if (p.Tag?.GenericValue is string s && !string.IsNullOrWhiteSpace(s) && !s.Equals("None", StringComparison.OrdinalIgnoreCase))
                        requestedBones.Add(s);
                }
            }
        }

        // Compute component-space bone transforms by walking parent indices
        var count = Math.Min(boneInfos.Length, bonePoses.Length);
        var worldPos = new FVector[count];
        var worldRot = new FQuat[count];
        var worldScale = new FVector[count];
        for (var i = 0; i < count; i++)
        {
            var localLoc = bonePoses[i].Translation;
            var localRot = bonePoses[i].Rotation;
            var localScale = bonePoses[i].Scale3D;
            if (localScale.X == 0f && localScale.Y == 0f && localScale.Z == 0f)
                localScale = FVector.OneVector;

            var parentIdx = boneInfos[i].ParentIndex;
            if (parentIdx >= 0 && parentIdx < i)
            {
                var pScale = worldScale[parentIdx];
                var scaledLocal = new FVector(localLoc.X * pScale.X, localLoc.Y * pScale.Y, localLoc.Z * pScale.Z);
                worldPos[i] = worldPos[parentIdx] + worldRot[parentIdx].RotateVector(scaledLocal);
                worldRot[i] = worldRot[parentIdx] * localRot;
                worldScale[i] = new FVector(pScale.X * localScale.X, pScale.Y * localScale.Y, pScale.Z * localScale.Z);
            }
            else
            {
                worldPos[i] = localLoc;
                worldRot[i] = localRot;
                worldScale[i] = localScale;
            }
        }

        // Pick at most 1 true wheel hub per corner (FL, FR, BL, BR), ignoring spreaders/fenders/calipers!
        static bool IsBadWheelBone(string bn) =>
            bn.Contains("Spreader", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Well", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Fender", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Arch", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Suspension", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Caliper", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Brake", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Steer", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Shock", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Arm", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Root", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Mount", StringComparison.OrdinalIgnoreCase);

        static string GetCornerKey(string bn, FVector loc)
        {
            var isFront = bn.Contains("_fl", StringComparison.OrdinalIgnoreCase)
                          || bn.Contains("_fr", StringComparison.OrdinalIgnoreCase)
                          || bn.Contains("fr_", StringComparison.OrdinalIgnoreCase)
                          || bn.Contains("front", StringComparison.OrdinalIgnoreCase)
                          || loc.X >= 0f;
            var isLeft = bn.EndsWith("_l", StringComparison.OrdinalIgnoreCase)
                         || bn.Contains("_fl", StringComparison.OrdinalIgnoreCase)
                         || bn.Contains("_bl", StringComparison.OrdinalIgnoreCase)
                         || bn.Contains("_rl", StringComparison.OrdinalIgnoreCase)
                         || bn.Contains("left", StringComparison.OrdinalIgnoreCase)
                         || loc.Y < 0f;
            return (isFront ? "F" : "B") + (isLeft ? "L" : "R");
        }

        var chosenCorners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Pass 0: explicit requested bones from WheelAttachInfos; Pass 1: wheel_disc / wheel_fl..br; Pass 2: any clean wheel bone
        for (var pass = 0; pass < 3 && result.Count < 4; pass++)
        {
            for (var i = 0; i < count; i++)
            {
                var bn = boneInfos[i].Name.Text;
                if (IsBadWheelBone(bn)) continue;

                var match = pass switch
                {
                    0 => requestedBones.Contains(bn),
                    1 => bn.Contains("wheel_disc", StringComparison.OrdinalIgnoreCase)
                         || bn.Contains("wheel_hub", StringComparison.OrdinalIgnoreCase)
                         || (bn.Contains("wheel", StringComparison.OrdinalIgnoreCase)
                             && (bn.Contains("fl", StringComparison.OrdinalIgnoreCase)
                                 || bn.Contains("fr", StringComparison.OrdinalIgnoreCase)
                                 || bn.Contains("bl", StringComparison.OrdinalIgnoreCase)
                                 || bn.Contains("br", StringComparison.OrdinalIgnoreCase)
                                 || bn.Contains("rl", StringComparison.OrdinalIgnoreCase)
                                 || bn.Contains("rr", StringComparison.OrdinalIgnoreCase)
                                 || bn.Contains("bk", StringComparison.OrdinalIgnoreCase))),
                    _ => bn.Contains("wheel", StringComparison.OrdinalIgnoreCase)
                };

                if (!match) continue;

                var loc = worldPos[i];
                var corner = GetCornerKey(bn, loc);
                if (!chosenCorners.Add(corner)) continue;

                var isLeftSide = corner.EndsWith('L');
                var rot = new FRotator(0f, isLeftSide ? 180f : 0f, 0f);
                result.Add((bn, loc, rot, worldScale[i]));
                if (result.Count >= 4) break;
            }
        }

        return result;
    }

    private void AddObjects(IEnumerable<ExportObject> objects)
    {
        foreach (var obj in objects)
        {
            if (obj is ExportMesh exportMesh)
            {
                Meshes.Add(exportMesh);
            }
            else if (obj is ExportLight exportLight)
            {
                Lights.Add(exportLight);
            }
        }
    }
    
    private void ExportStyles(UObject asset, IEnumerable<ExportStructStyle> styles)
    {
        var metaTagsToApply = new List<FGameplayTag>();
        var metaTagsToRemove = new List<FGameplayTag>();

        var styleDatas = styles.Select(data => data.StyleData).ToArray();
        foreach (var style in styleDatas)
        {
            var tags = style.GetOrDefault<FStructFallback?>("MetaTags");
            if (tags == null) continue;

            if (tags.TryGetValue<FGameplayTagContainer>(out var tagsToApply, "MetaTagsToApply"))
                metaTagsToApply.AddRange(tagsToApply.GameplayTags);

            if (tags.TryGetValue<FGameplayTagContainer>(out var tagsToRemove, "MetaTagsToRemove"))
                metaTagsToRemove.AddRange(tagsToRemove.GameplayTags);
        }

        var metaTags = new FGameplayTagContainer(metaTagsToApply.Where(tag => !metaTagsToRemove.Contains(tag)).ToArray());
        var itemStyles = asset.GetOrDefault("ItemVariants", Array.Empty<UObject>());
        var tagDrivenStyles = itemStyles.Where(style => style.ExportType.Equals("FortCosmeticLoadoutTagDrivenVariant"));
        foreach (var tagDrivenStyle in tagDrivenStyles)
        {
            var options = tagDrivenStyle.Get<FStructFallback[]>("Variants");
            foreach (var option in options)
            {
                var requiredConditions = option.Get<FStructFallback[]>("RequiredConditions");
                foreach (var condition in requiredConditions)
                {
                    var metaTagQuery = condition.Get<FGameplayTagQuery>("MetaTagQuery");
                    if (metaTags.MatchesQuery(metaTagQuery)) ExportStyleData(option);
                }
            }
        }

        foreach (var style in styleDatas) ExportStyleData(style);

        var colorStyles = styles.Where(style => style is ExportColorStyle)
                                                 .Select(style => (ExportColorStyle)style)
                                                 .ToArray();
        foreach (var colorStyle in colorStyles) OverrideParameters.AddRangeIfNotNull(Context.OverrideColors(colorStyle));
    }

    private void ExportStyleData(FStructFallback style)
    {
        var variantParts = style.GetOrDefault("VariantParts", Array.Empty<UObject>());
        foreach (var part in variantParts) OverrideMeshes.AddIfNotNull(Context.CharacterPart(part));

        var variantMaterials = style.GetOrDefault("VariantMaterials", Array.Empty<FStructFallback>());
        foreach (var material in variantMaterials) OverrideMaterials.AddIfNotNull(Context.OverrideMaterialSwap(material));

        var variantParameters = style.GetOrDefault("VariantMaterialParams", Array.Empty<FStructFallback>());
        foreach (var parameters in variantParameters) OverrideParameters.AddRangeIfNotNull(Context.OverrideParameters(parameters));
        
        var variantMeshes = style.GetOrDefault("VariantMeshes", Array.Empty<FStructFallback>());
        foreach (var mesh in variantMeshes)
        {
            var overrideMesh = mesh.GetOrDefault<USkeletalMesh>("OverrideMesh");
            OverrideMeshes.AddIfNotNull(Context.Mesh(overrideMesh));
        }

        var variantMorphTargets = style.GetOrDefault("MorphTargets", Array.Empty<FStructFallback>());
        foreach (var morphTarget in variantMorphTargets) OverrideMorphTargets.AddIfNotNull(Context.OverrideMorphTargets(morphTarget));
    }
}
