using System.Collections.Generic;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.CUE4Parse.Models.Fortnite;
using FortnitePorting.CUE4Parse.Models.Fortnite.Enums;
using Newtonsoft.Json;

namespace FortnitePorting.Exporting.Models;

public record ExportObject
{
    public string Name = string.Empty;
    public FVector Location = FVector.ZeroVector;
    public FRotator Rotation = FRotator.ZeroRotator;
    public FVector Scale = FVector.OneVector;
}

public record ExportMesh : ExportObject
{
    public string Path = string.Empty;
    public int NumLods;
    public bool IsEmpty;

    [JsonIgnore] public UObject? SourceMesh;
    [JsonIgnore] public int HlodLevel;
    [JsonIgnore] public global::CUE4Parse.UE4.Objects.Core.Misc.FGuid SourceCellGuid;
    [JsonIgnore] public FBox HlodBounds;
    [JsonIgnore] public float MinVisibleDistance;
    [JsonIgnore] public int HlodGridX;
    [JsonIgnore] public int HlodGridZ;
    [JsonIgnore] public float HlodGridSizeMeters;
    [JsonIgnore] public byte HlodGridLayer;
    [JsonIgnore] public bool HasExplicitHlodGrid;
    [JsonIgnore] public bool IsImpostorOnlyProxy;
    [JsonIgnore] public bool NeverDistanceCull;
    [JsonIgnore] public bool SkipParentTextureData;
    [JsonIgnore] public bool CustomPrimitiveColorIsInstance;
    [JsonIgnore] public bool HasInstanceMeshOrMaterialOverride;
    [JsonIgnore] public FLinearColor? CustomPrimitiveColor;
    [JsonIgnore] public FLinearColor? CustomPrimitiveColor2;

    public readonly List<ExportMaterial> Materials = [];
    public readonly List<ExportMaterial> OverrideMaterials = [];
    public readonly List<ExportTextureData> TextureData = [];
    public readonly List<ExportMesh> Children = [];
    public List<ExportTransform> Instances = [];
    public FColor[] OverrideVertexColors = [];
    public ExportLightCollection Lights = new();

    public void AddChildren(IEnumerable<ExportObject> objects)
    {
        foreach (var obj in objects)
        {
            if (obj is ExportMesh exportMesh)
            {
                Children.Add(exportMesh);
            }
            else if (obj is ExportLight exportLight)
            {
                Lights.Add(exportLight);
            }
        }
    }
}

public record ExportPart : ExportMesh
{
    [JsonIgnore] public EFortCustomGender GenderPermitted;
    [JsonIgnore] public EFortCustomBodyType BodyTypesPermitted = EFortCustomBodyType.Medium;
    
    public EFortCustomPartType Type;
    public BaseMeta Meta = new();
}


public record ExportTransform(FTransform transform)
{
    public FVector Location = transform.Translation;
    public FRotator Rotation = transform.Rotation.Rotator();
    public FVector Scale = transform.Scale3D;
}

