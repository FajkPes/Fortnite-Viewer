using System.Collections.Generic;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine.Animation;
using FortnitePorting.CUE4Parse.Models.Fortnite;
using FortnitePorting.CUE4Parse.Models.Fortnite.Enums;
using Newtonsoft.Json;

namespace FortnitePorting.Exporting.Models;

public class BaseMeta
{
    
}

public class ExportMasterSkeletonMeta : BaseMeta
{
    public ExportMesh MasterSkeletalMesh;
}

public class ExportPoseAssetMeta : BaseMeta
{
    public string PoseAsset;
    [JsonIgnore] public UPoseAsset? SourcePoseAsset;
}

public class ExportAttachMeta : BaseMeta
{
    public bool AttachToSocket;
    public string? Socket;
    public FVector? FemaleRelativeScale;
    public FVector? SmallMaleRelativeScale;
    public FVector? SmallFemaleRelativeScale;
    public FVector? LargeMaleRelativeScale;
    public FVector? LargeFemaleRelativeScale;

    public FVector ResolveRelativeScale(EFortCustomGender gender, EFortCustomBodyType bodyType = EFortCustomBodyType.Medium)
    {
        FVector? pick = (bodyType, gender) switch
        {
            (EFortCustomBodyType.Small, EFortCustomGender.Female) => SmallFemaleRelativeScale ?? FemaleRelativeScale,
            (EFortCustomBodyType.Small, _) => SmallMaleRelativeScale,
            (EFortCustomBodyType.Large, EFortCustomGender.Female) => LargeFemaleRelativeScale ?? FemaleRelativeScale,
            (EFortCustomBodyType.Large, _) => LargeMaleRelativeScale,
            (_, EFortCustomGender.Female) => FemaleRelativeScale,
            _ => null
        };
        if (pick is { } v && (Math.Abs(v.X) > 1e-4f || Math.Abs(v.Y) > 1e-4f || Math.Abs(v.Z) > 1e-4f))
            return v;
        return FVector.OneVector;
    }
}

public class ExportHatMeta : ExportAttachMeta
{
    public string HatType;
}

public class ExportHeadMeta : ExportPoseAssetMeta
{
    public readonly Dictionary<ECustomHatType, string> MorphNames = new();
    public FLinearColor SkinColor;
}