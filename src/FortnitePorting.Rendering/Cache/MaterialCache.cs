using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using FortnitePorting.Rendering.Cache;
using System.Collections.Concurrent;
using FortnitePorting.Rendering.Materials;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.Rendering.Cache;

public static class MaterialCache
{
    private static readonly ConcurrentDictionary<string, RenderMaterial> Cache = new();

    public static int Count => Cache.Count;

    public static void Clear()
    {
        Cache.Clear();
        BindlessTextureManager.ResetMaterials();
    }

    public static RenderMaterial GetOrCreate(UMaterialInterface? materialInterface)
    {
        if (materialInterface is null)
            return new RenderMaterial();

        var key = materialInterface.GetPathName();
        
        if (Cache.TryGetValue(key, out var cachedMaterial))
            return cachedMaterial;

        var material = materialInterface switch
        {
            UMaterialInstanceConstant materialInstance => new RenderMaterial(materialInstance),
            UMaterial baseMaterial => new RenderMaterial(baseMaterial),
            _ => new RenderMaterial()
        };

        Cache.TryAdd(key, material);
        return material;
    }
    
    public static RenderMaterial GetOrCreateWithTextureData(
        UMaterialInterface? materialInterface,
        List<KeyValuePair<UBuildingTextureData, int>> textureData,
        bool allowOverrideMaterial = true)
    {
        if (materialInterface is null)
            return new RenderMaterial();
        
        if (textureData.Count == 0)
            return GetOrCreate(materialInterface);

        var key = GenerateTextureDataKey(materialInterface, textureData, allowOverrideMaterial);
        
        if (Cache.TryGetValue(key, out var cachedMaterial))
            return cachedMaterial;

        var baseMaterial = materialInterface;
        if (allowOverrideMaterial)
        {
            var overrideData = textureData.FirstOrDefault(td => td.Value == 0 && !td.Key.OverrideMaterial.IsNull);
            if (overrideData.Key?.OverrideMaterial.TryLoad(out UMaterialInterface overrideMaterial) ?? false)
            {
                baseMaterial = overrideMaterial;
            }
        }

        var material = baseMaterial switch
        {
            UMaterialInstanceConstant materialInstance => new RenderMaterial(materialInstance),
            UMaterial mat => new RenderMaterial(mat),
            _ => new RenderMaterial()
        };

        ApplyTextureDataToMaterial(ref material, textureData);

        Cache.TryAdd(key, material);
        return material;
    }

    private static void ApplyTextureDataToMaterial(ref RenderMaterial material, List<KeyValuePair<UBuildingTextureData, int>> textureData)
    {
        var defaultDiff = RenderMaterial.DefaultDiffuse.Value;
        var maxAssignedLayer = 0;
        foreach (var (buildingTextureData, layerIndex) in textureData)
        {
            if (layerIndex < 0 || layerIndex >= material.Diffuse.Length)
                continue;

            var assignedAny = false;
            string? appliedDiffuseName = null;
            if (buildingTextureData.Diffuse.TryLoad(out UTexture2D diffuseTexture))
            {
                var tex = TextureCache.GetOrCreate(diffuseTexture);
                if (tex is not null)
                {
                    material.Diffuse[layerIndex] = tex;
                    appliedDiffuseName = diffuseTexture.Name;
                    // Clear any placeholder red/grey BaseColorTint once real building Diffuse is applied
                    if (layerIndex == 0)
                        material.BaseColorTint = Vector3.One;
                    assignedAny = true;
                }
            }

            // Apply UE5 UBuildingTextureData.TintColor (used by beach umbrellas, loungers, awnings, color swatches!)
            // On already-colored plaster/stone textures (non-swatch/non-grayscale), blend tint gently so walls never double-darken or turn overly pink.
            if (layerIndex == 0 && buildingTextureData.TintColor is { } tdTint
                && (tdTint.R < 252 || tdTint.G < 252 || tdTint.B < 252)
                && (tdTint.R > 4 || tdTint.G > 4 || tdTint.B > 4))
            {
                var isNeutralSwatch = string.IsNullOrEmpty(appliedDiffuseName)
                    || appliedDiffuseName.Contains("Swatch", StringComparison.OrdinalIgnoreCase)
                    || appliedDiffuseName.Contains("Midgrey", StringComparison.OrdinalIgnoreCase)
                    || appliedDiffuseName.Contains("Grayscale", StringComparison.OrdinalIgnoreCase)
                    || appliedDiffuseName.Contains("White", StringComparison.OrdinalIgnoreCase)
                    || appliedDiffuseName.Contains("Umbrella", StringComparison.OrdinalIgnoreCase)
                    || appliedDiffuseName.Contains("Awning", StringComparison.OrdinalIgnoreCase)
                    || appliedDiffuseName.Contains("Cloth", StringComparison.OrdinalIgnoreCase)
                    || appliedDiffuseName.Contains("Fabric", StringComparison.OrdinalIgnoreCase);
                var tr = Math.Clamp(tdTint.R * (1f / 255f), 0.05f, 1.25f);
                var tg = Math.Clamp(tdTint.G * (1f / 255f), 0.05f, 1.25f);
                var tb = Math.Clamp(tdTint.B * (1f / 255f), 0.05f, 1.25f);
                if (!isNeutralSwatch)
                {
                    // Soften multiplicative tint over colored architectural plaster (UE5 applies TintColor via mask/overlay, not full darken-multiply)
                    tr = 1f + (tr - 1f) * 0.40f;
                    tg = 1f + (tg - 1f) * 0.40f;
                    tb = 1f + (tb - 1f) * 0.40f;
                }
                material.BaseColorTint = new Vector3(tr, tg, tb);
                assignedAny = true;
            }
            
            if (buildingTextureData.Normal.TryLoad(out UTexture2D normalTexture))
            {
                material.Normals[layerIndex] = TextureCache.GetOrCreate(normalTexture);
                assignedAny = true;
            }
            
            if (buildingTextureData.Specular.TryLoad(out UTexture2D specularTexture))
            {
                material.SpecularMasks[layerIndex] = TextureCache.GetOrCreate(specularTexture);
                assignedAny = true;
            }

            // If this TextureData layer has an OverrideMaterial instead of direct Diffuse/Normal/Specular
            if (!assignedAny && !buildingTextureData.OverrideMaterial.IsNull
                && buildingTextureData.OverrideMaterial.TryLoad(out UMaterialInterface layerOverrideMat))
            {
                var ovMat = GetOrCreate(layerOverrideMat);
                if (ovMat.Diffuse[0] is not null)
                    material.Diffuse[layerIndex] = ovMat.Diffuse[0];
                if (ovMat.Normals[0] is not null)
                    material.Normals[layerIndex] = ovMat.Normals[0];
                if (ovMat.SpecularMasks[0] is not null)
                    material.SpecularMasks[layerIndex] = ovMat.SpecularMasks[0];
                if (layerIndex == 0)
                    material.BaseColorTint = ovMat.BaseColorTint;
                assignedAny = true;
            }

            if (assignedAny && layerIndex > maxAssignedLayer)
                maxAssignedLayer = layerIndex;
        }

        // Propagate real Diffuse[0] into any unassigned DefaultDiffuse secondary layers so UV1 never falls back to blank grey
        if (material.Diffuse[0] is not null && !ReferenceEquals(material.Diffuse[0], defaultDiff))
        {
            for (var i = 1; i < material.Diffuse.Length; i++)
            {
                if (material.Diffuse[i] is null || ReferenceEquals(material.Diffuse[i], defaultDiff))
                    material.Diffuse[i] = material.Diffuse[0];
            }
        }

        if (maxAssignedLayer > 0)
        {
            material.UseLayers = true;
            material.MaxLayer = Math.Max(material.MaxLayer, maxAssignedLayer + 1);
        }
    }

    private static string GenerateTextureDataKey(UMaterialInterface materialInterface, List<KeyValuePair<UBuildingTextureData, int>> textureData, bool allowOverrideMaterial)
    {
        var basePath = materialInterface?.GetPathName() ?? "Invalid";
        
        if (allowOverrideMaterial)
        {
            var overrideData = textureData.FirstOrDefault(td => td.Value == 0 && !td.Key.OverrideMaterial.IsNull);
            if (overrideData.Key?.OverrideMaterial.TryLoad(out var overrideMaterial) ?? false)
            {
                basePath = overrideMaterial.GetPathName();
            }
        }
        
        var textureDataKey = string.Join("|", textureData.Select(kvp => 
            $"{kvp.Key.GetPathName()}:{kvp.Value}"));
        
        return $"{basePath}_{(allowOverrideMaterial ? "S0" : "SX")}_{textureDataKey}";
    }
}