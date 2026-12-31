using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Renderers;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.Components.Mesh;

public class StaticMeshComponent : MeshComponent
{
    public StaticMeshComponent(
        FortnitePorting.Rendering.Cache.SharedStaticMeshGeometry sharedGeometry,
        Dictionary<int, string>? overrideMaterialPaths = null,
        List<(string Path, int Index)>? deferredTextureDataPaths = null)
        : base(new StaticMeshRenderer(sharedGeometry, overrideMaterialPaths, deferredTextureDataPaths))
    {
    }

    public StaticMeshComponent(
        UStaticMesh mesh,
        List<KeyValuePair<UBuildingTextureData, int>>? textureData = null,
        Dictionary<int, UMaterialInterface>? overrideMaterials = null,
        Dictionary<string, UMaterialInterface>? swapMaterials = null,
        int lodLevel = 0,
        bool skipMaterials = false,
        Dictionary<int, string>? overrideMaterialPaths = null,
        List<(string Path, int Index)>? deferredTextureDataPaths = null)
        : base(new StaticMeshRenderer(mesh, textureData, lodLevel, overrideMaterials, swapMaterials, skipMaterials, overrideMaterialPaths, deferredTextureDataPaths))
    {
    }

    public StaticMeshComponent(
        ALandscapeProxy landscapeProxy,
        int mipLevel = 3,
        RenderMaterial? terrainMaterial = null,
        Func<FVector, (float U, float V)>? terrainUvMapper = null)
        : base(new StaticMeshRenderer(landscapeProxy, mipLevel, terrainMaterial, terrainUvMapper))
    {
    }

    public StaticMeshComponent(
        StaticMeshRenderer.PreparedLandscapeData preparedLandscape,
        RenderMaterial? terrainMaterial = null)
        : base(new StaticMeshRenderer(preparedLandscape, terrainMaterial))
    {
    }
}