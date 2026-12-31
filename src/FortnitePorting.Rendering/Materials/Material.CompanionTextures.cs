using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Textures;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Shared.Options;
using Serilog;

namespace FortnitePorting.Rendering.Materials;

/// <summary>
/// Universal Sidekick / Cosmetic Companion material baker (applies to ALL Fortnite Companions sharing
/// M_Companion_Eyes_Parent, M_FurParent_2025 / MI_Companion_Fur_Parent_*, or M_Companion_Parent_2025).
/// Reads exact cooked UE5 parameters and mask textures from the MIC chain (zero hardcoded companion IDs).
/// </summary>
public partial class Material
{
    /// <summary>Root MIC saved on companion materials so cosmetic style overrides (Base/Accent/Eyes) re-bake from the neutral greyscale base instead of multiplying over default orange.</summary>
    internal UMaterialInstanceConstant? CompanionRootMic;

    internal bool TryRebakeCompanionWithOverrides(IReadOnlyList<MaterialOverrideParamSet> overrides)
    {
        if (CompanionRootMic is null || overrides.Count == 0) return false;
        var hasCompanionColor = false;
        for (var i = 0; i < overrides.Count && !hasCompanionColor; i++)
        {
            foreach (var (vn, _) in overrides[i].Vectors)
            {
                if (vn.Equals("PrimaryColor", StringComparison.OrdinalIgnoreCase)
                    || vn.Equals("Primary Color", StringComparison.OrdinalIgnoreCase)
                    || vn.Equals("AccentColor_01", StringComparison.OrdinalIgnoreCase)
                    || vn.Equals("Base Color", StringComparison.OrdinalIgnoreCase)
                    || vn.Equals("Secondary Color", StringComparison.OrdinalIgnoreCase)
                    || vn.Equals("Tertiary Color", StringComparison.OrdinalIgnoreCase)
                    || vn.Equals("EyeTintColor", StringComparison.OrdinalIgnoreCase)
                    || vn.Equals("ScleraTintColor", StringComparison.OrdinalIgnoreCase)
                    || vn.Equals("Color", StringComparison.OrdinalIgnoreCase))
                {
                    hasCompanionColor = true;
                    break;
                }
            }
        }
        if (!hasCompanionColor) return false;
        TryApplyCompanionMaterialBaking(CompanionRootMic, overrides);
        return true;
    }

    private void TryApplyCompanionMaterialBaking(UMaterialInstanceConstant rootMic, IReadOnlyList<MaterialOverrideParamSet>? overrides = null)
    {
        var chainName = $"{SourceName} {BaseMaterialName}";
        var isCompanionEyes = chainName.Contains("M_Companion_Eyes", StringComparison.OrdinalIgnoreCase);
        var isCompanionFur = chainName.Contains("M_FurParent", StringComparison.OrdinalIgnoreCase)
                             || chainName.Contains("M_Companion_Fur", StringComparison.OrdinalIgnoreCase)
                             || chainName.Contains("MI_Companion_Fur", StringComparison.OrdinalIgnoreCase);
        var isCompanionBody = chainName.Contains("M_Companion_Parent", StringComparison.OrdinalIgnoreCase);
        if (!isCompanionEyes && !isCompanionFur && !isCompanionBody) return;
        CompanionRootMic = rootMic;

        // Collect parameters across the full MIC inheritance chain (child overrides parent)
        UTexture2D? diffTexObj = null;
        UTexture2D? customColorMaskObj = null;
        UTexture2D? techArtMaskObj = null;
        UTexture2D? furShellMapObj = null;
        UTexture2D? furPatternObj = null;
        bool useFurShells = false;
        float furLengthMax = 0.85f;
        float furPatternTile = 28f;
        FLinearColor? baseColor = null;
        FLinearColor? primaryColor = null;
        FLinearColor? secondaryColor = null;
        FLinearColor? tertiaryColor = null;
        FLinearColor? accentColor01 = null;
        FLinearColor? accentChannelVec = null;
        FLinearColor? techArtMaskChVec = null;
        FLinearColor? primaryMaskChVec = null;
        FLinearColor? secondaryMaskChVec = null;
        FLinearColor? tertiaryMaskChVec = null;
        FLinearColor? eyeTintColor = null;
        FLinearColor? scleraTintColor = null;
        FLinearColor? eyeRightUv = null;
        FLinearColor? eyeLeftUv = null;
        FLinearColor? eyeHlPos = null;
        float eyeCorneaRadius = 0.085f;
        float eyeAspect = 1.0f;
        float eyeHlSize = 0.008f;
        float eyeHlStrength = 1.0f;
        bool useCustomColors = false;
        bool useColorCustomization = false;
        bool useEyeTinting = false;
        bool useEyeHighlight = true;

        // Apply cosmetic style variant overrides FIRST so they win over default MIC colors (e.g. Base: Fawn, Accent: Fawn, Eyes: Brown!)
        if (overrides is not null)
        {
            foreach (var ov in overrides)
            {
                foreach (var (n, v) in ov.Vectors)
                {
                    if (n.Equals("Base Color", StringComparison.OrdinalIgnoreCase)) baseColor = v;
                    else if (n.Equals("PrimaryColor", StringComparison.OrdinalIgnoreCase) || n.Equals("Primary Color", StringComparison.OrdinalIgnoreCase)) primaryColor = v;
                    else if (n.Equals("Secondary Color", StringComparison.OrdinalIgnoreCase)) secondaryColor = v;
                    else if (n.Equals("Tertiary Color", StringComparison.OrdinalIgnoreCase)) tertiaryColor = v;
                    else if (n.Equals("AccentColor_01", StringComparison.OrdinalIgnoreCase)) accentColor01 = v;
                    else if (n.Equals("EyeTintColor", StringComparison.OrdinalIgnoreCase)) eyeTintColor = v;
                    else if (n.Equals("ScleraTintColor", StringComparison.OrdinalIgnoreCase)) scleraTintColor = v;
                    else if (n.Equals("Color", StringComparison.OrdinalIgnoreCase))
                    {
                        if (isCompanionEyes) eyeTintColor ??= v;
                        else { primaryColor ??= v; baseColor ??= v; }
                    }
                }
            }
        }

        UMaterialInterface? cur = rootMic;
        var depth = 0;
        while (cur is UMaterialInstanceConstant mic && depth++ < 12)
        {
            if (mic.StaticParameters?.StaticSwitchParameters is { Length: > 0 } switches)
            {
                foreach (var sw in switches)
                {
                    var n = sw.Name ?? string.Empty;
                    if (n.Equals("UseCustomColors", StringComparison.OrdinalIgnoreCase))
                        useCustomColors |= sw.Value;
                    else if (n.Equals("Use Color Customization", StringComparison.OrdinalIgnoreCase))
                        useColorCustomization |= sw.Value;
                    else if (n.Equals("UseEyeColorTinting", StringComparison.OrdinalIgnoreCase))
                        useEyeTinting |= sw.Value;
                    else if (n.Equals("UseFurShells", StringComparison.OrdinalIgnoreCase))
                        useFurShells |= sw.Value;
                    else if (n.Equals("Eye Use UV Highlight", StringComparison.OrdinalIgnoreCase))
                        useEyeHighlight = sw.Value;
                }
            }

            foreach (var tp in mic.TextureParameterValues)
            {
                var n = tp.Name ?? string.Empty;
                if (diffTexObj is null && (n.Equals("Diffuse", StringComparison.OrdinalIgnoreCase) || n.Equals("Base Color", StringComparison.OrdinalIgnoreCase)))
                    diffTexObj = tp.ParameterValue?.Load<UTexture2D>();
                else if (customColorMaskObj is null && n.Equals("Custom Color Mask", StringComparison.OrdinalIgnoreCase))
                    customColorMaskObj = tp.ParameterValue?.Load<UTexture2D>();
                else if (techArtMaskObj is null && n.Equals("TechArtMask", StringComparison.OrdinalIgnoreCase))
                    techArtMaskObj = tp.ParameterValue?.Load<UTexture2D>();
                else if (furShellMapObj is null && n.Equals("FurShellMap", StringComparison.OrdinalIgnoreCase))
                    furShellMapObj = tp.ParameterValue?.Load<UTexture2D>();
                else if (furPatternObj is null && n.Equals("FurPattern", StringComparison.OrdinalIgnoreCase))
                    furPatternObj = tp.ParameterValue?.Load<UTexture2D>();
            }

            foreach (var vp in mic.VectorParameterValues)
            {
                if (vp.ParameterValue is not { } v) continue;
                var n = vp.Name ?? string.Empty;
                if (baseColor is null && n.Equals("Base Color", StringComparison.OrdinalIgnoreCase))
                    baseColor = v;
                else if (primaryColor is null && (n.Equals("PrimaryColor", StringComparison.OrdinalIgnoreCase) || n.Equals("Primary Color", StringComparison.OrdinalIgnoreCase)))
                    primaryColor = v;
                else if (secondaryColor is null && n.Equals("Secondary Color", StringComparison.OrdinalIgnoreCase))
                    secondaryColor = v;
                else if (tertiaryColor is null && n.Equals("Tertiary Color", StringComparison.OrdinalIgnoreCase))
                    tertiaryColor = v;
                else if (accentColor01 is null && n.Equals("AccentColor_01", StringComparison.OrdinalIgnoreCase))
                    accentColor01 = v;
                else if (accentChannelVec is null && n.Equals("AccentColor_01_Channel", StringComparison.OrdinalIgnoreCase))
                    accentChannelVec = v;
                else if (techArtMaskChVec is null && n.Equals("Tech Art Mask Channel", StringComparison.OrdinalIgnoreCase))
                    techArtMaskChVec = v;
                else if (primaryMaskChVec is null && n.Equals("PrimaryMaskChannel", StringComparison.OrdinalIgnoreCase))
                    primaryMaskChVec = v;
                else if (secondaryMaskChVec is null && n.Equals("SecondaryMaskChannel", StringComparison.OrdinalIgnoreCase))
                    secondaryMaskChVec = v;
                else if (tertiaryMaskChVec is null && n.Equals("TertiaryMaskChannel", StringComparison.OrdinalIgnoreCase))
                    tertiaryMaskChVec = v;
                else if (eyeTintColor is null && n.Equals("EyeTintColor", StringComparison.OrdinalIgnoreCase))
                    eyeTintColor = v;
                else if (scleraTintColor is null && n.Equals("ScleraTintColor", StringComparison.OrdinalIgnoreCase))
                    scleraTintColor = v;
                else if (eyeRightUv is null && n.StartsWith("Eye Right UV Position", StringComparison.OrdinalIgnoreCase))
                    eyeRightUv = v;
                else if (eyeLeftUv is null && n.StartsWith("Eye Left UV Position", StringComparison.OrdinalIgnoreCase))
                    eyeLeftUv = v;
                else if (eyeHlPos is null && n.Equals("Eye UV Highlight Pos", StringComparison.OrdinalIgnoreCase))
                    eyeHlPos = v;
            }

            foreach (var sp in mic.ScalarParameterValues)
            {
                var n = sp.Name ?? string.Empty;
                if (n.Equals("Eye Cornea Radius (UV)", StringComparison.OrdinalIgnoreCase))
                    eyeCorneaRadius = sp.ParameterValue;
                else if (n.Equals("Eye Texture AspectRatio", StringComparison.OrdinalIgnoreCase))
                    eyeAspect = Math.Max(sp.ParameterValue, 0.25f);
                else if (n.Equals("Eye UV Highlight Size", StringComparison.OrdinalIgnoreCase))
                    eyeHlSize = sp.ParameterValue;
                else if (n.Equals("Eye UV Highlight Strength", StringComparison.OrdinalIgnoreCase))
                    eyeHlStrength = sp.ParameterValue;
                else if (n.Equals("FurLengthMax", StringComparison.OrdinalIgnoreCase))
                    furLengthMax = sp.ParameterValue;
                else if (n.Equals("FurPatternUVTile", StringComparison.OrdinalIgnoreCase))
                    furPatternTile = Math.Clamp(sp.ParameterValue, 4f, 64f);
            }

            if (mic.Parent?.ResolvedObject is not null && MaterialCache.TryLoadParentCached(mic.Parent.ResolvedObject, out var nextParent) && nextParent is UMaterialInterface nextMi)
                cur = nextMi;
            else
                break;
        }

        if (diffTexObj is null) return;

        if (isCompanionEyes && (useEyeTinting || eyeTintColor.HasValue || eyeRightUv.HasValue || eyeLeftUv.HasValue))
        {
            // Glossy wet cornea + procedural UV iris/pupil/sclera/catchlight matching M_Companion_Eyes_Parent
            var iris = eyeTintColor ?? new FLinearColor(0.14f, 0.045f, 0.015f, 1f);
            var sclera = scleraTintColor ?? new FLinearColor(0.95f, 0.90f, 0.85f, 1f);
            var rPos = eyeRightUv ?? new FLinearColor(0.915f, 0.083f, 0f, 0f);
            var lPos = eyeLeftUv ?? new FLinearColor(0.915f, 0.247f, 0f, 0f);
            var hl = eyeHlPos ?? new FLinearColor(rPos.R - 0.018f, rPos.G - 0.014f, 0f, 0f);
            var key = $"comp_eye|{diffTexObj.GetPathName()}|{iris.R:F3},{iris.G:F3},{iris.B:F3}|{sclera.R:F3},{sclera.G:F3},{sclera.B:F3}|{rPos.R:F3},{rPos.G:F3}|{lPos.R:F3},{lPos.G:F3}|{eyeCorneaRadius:F3}";
            var baked = TextureCache.GetOrCreateSynthetic(key, () =>
                BakeCompanionEyesTexture(diffTexObj, iris, sclera, rPos, lPos, eyeCorneaRadius, eyeAspect, useEyeHighlight, hl, eyeHlSize, eyeHlStrength));
            if (baked is not null)
            {
                Diffuse[0] = baked;
                DiffuseTexName = $"{diffTexObj.Name}_EyesBaked";
                BaseColorTint = Vector3.One;
                ScalarMetallic = 0.0f;
                ScalarRoughness = 0.34f;
                ClearCoatWeight = 0.15f;
                ClearCoatRoughness = 0.28f;
                IsTwoSided = false;
            }
            return;
        }

        if (isCompanionBody && (useColorCustomization || (baseColor.HasValue && (customColorMaskObj is not null || techArtMaskObj is not null))))
        {
            // Universal M_Companion_Parent_2025 4-channel customization (Base + Primary[R] + Secondary[G] + Tertiary[B] gated by TechArtMask)
            var bCol = baseColor ?? new FLinearColor(1f, 1f, 1f, 1f);
            var pCol = primaryColor ?? bCol;
            var sCol = secondaryColor ?? bCol;
            var tCol = tertiaryColor ?? bCol;
            var tCh = techArtMaskChVec ?? new FLinearColor(0f, 1f, 0f, 0f);
            var pCh = primaryMaskChVec ?? new FLinearColor(1f, 0f, 0f, 0f);
            var sCh = secondaryMaskChVec ?? new FLinearColor(0f, 1f, 0f, 0f);
            var terCh = tertiaryMaskChVec ?? new FLinearColor(0f, 0f, 1f, 0f);
            var key = $"comp_body|{diffTexObj.GetPathName()}|{bCol.R:F3},{bCol.G:F3},{bCol.B:F3}|{pCol.R:F3},{pCol.G:F3},{pCol.B:F3}|{sCol.R:F3},{sCol.G:F3},{sCol.B:F3}|{tCol.R:F3},{tCol.G:F3},{tCol.B:F3}";
            var baked = TextureCache.GetOrCreateSynthetic(key, () =>
                BakeCompanionParentBodyTexture(diffTexObj, customColorMaskObj, techArtMaskObj, bCol, pCol, sCol, tCol, tCh, pCh, sCh, terCh));
            if (baked is not null)
            {
                Diffuse[0] = baked;
                DiffuseTexName = $"{diffTexObj.Name}_BodyBaked";
                BaseColorTint = Vector3.One;
                if (SourceName.Contains("Eye", StringComparison.OrdinalIgnoreCase))
                {
                    ScalarMetallic = 0.0f;
                    ScalarRoughness = 0.36f;
                    ClearCoatWeight = 0.13f;
                    ClearCoatRoughness = 0.26f;
                }
            }
            return;
        }

        if (isCompanionFur && (useCustomColors || (primaryColor.HasValue && (customColorMaskObj is not null || techArtMaskObj is not null))))
        {
            var pCol = primaryColor ?? new FLinearColor(0.85f, 0.85f, 0.85f, 1f);
            var aCol = accentColor01 ?? pCol;
            var aCh = accentChannelVec ?? new FLinearColor(0f, 1f, 0f, 0f);
            var key = $"comp_fur|{diffTexObj.GetPathName()}|{pCol.R:F3},{pCol.G:F3},{pCol.B:F3}|{aCol.R:F3},{aCol.G:F3},{aCol.B:F3}|{customColorMaskObj?.Name}|{techArtMaskObj?.Name}";
            var baked = TextureCache.GetOrCreateSynthetic(key, () =>
                BakeCompanionFurTexture(diffTexObj, customColorMaskObj, techArtMaskObj, pCol, aCol, aCh));
            if (baked is not null)
            {
                Diffuse[0] = baked;
                DiffuseTexName = $"{diffTexObj.Name}_FurBaked";
                BaseColorTint = Vector3.One;
                IsMatteNaturalSurface = true;
                ScalarMetallic = 0.0f;
                ScalarRoughness = Math.Max(ScalarRoughness, 0.78f);
            }

            // Real cooked Fortnite 3D shell fur mask (MI_*_FurShells -> FurShellMap * tiled FurPattern)!
            if (useFurShells && furShellMapObj is not null)
            {
                var shellKey = $"comp_furshell|{furShellMapObj.GetPathName()}|{furPatternObj?.Name}|{furPatternTile:F1}";
                var shellTex = TextureCache.GetOrCreateSynthetic(shellKey, () =>
                    BakeCompanionFurShellMask(furShellMapObj, furPatternObj, furPatternTile));
                if (shellTex is not null)
                {
                    IsCompanionFurShell = true;
                    FurShellMap = shellTex;
                    FurShellMaxLength = Math.Clamp(furLengthMax * 0.022f, 0.010f, 0.026f);
                }
            }
        }
    }

    private static Texture2D? BakeCompanionFurShellMask(UTexture2D shellMapObj, UTexture2D? furPatternObj, float tile)
    {
        try
        {
            const int dim = 512;
            var sDec = shellMapObj.Decode(dim, SharedExportOptions.Default);
            if (sDec is null || sDec.Width <= 0 || sDec.Height <= 0 || sDec.Data.Length < sDec.Width * sDec.Height * 4)
                return null;
            var pDec = furPatternObj?.Decode(256, SharedExportOptions.Default);
            var w = sDec.Width;
            var h = sDec.Height;
            var src = sDec.Data;
            var rgba = new byte[w * h * 4];
            var invW = 1f / w;
            var invH = 1f / h;
            for (var y = 0; y < h; y++)
            {
                var v = y * invH;
                for (var x = 0; x < w; x++)
                {
                    var u = x * invW;
                    var i = (y * w + x) * 4;
                    var lengthMask = src[i + 2] / 255f; // R channel = cooked fur length map
                    var strand = 1f;
                    if (pDec is not null && pDec.Width > 0 && pDec.Height > 0)
                    {
                        var px = ((int)(u * tile * pDec.Width)) % pDec.Width;
                        var py = ((int)(v * tile * pDec.Height)) % pDec.Height;
                        if (px < 0) px += pDec.Width;
                        if (py < 0) py += pDec.Height;
                        var pi = (py * pDec.Width + px) * 4;
                        strand = (pDec.Data[pi + 2] * 0.5f + pDec.Data[pi + 1] * 0.35f + pDec.Data[pi] * 0.15f) / 255f;
                    }
                    var vOut = (byte)Math.Clamp(lengthMask * (0.28f + strand * 0.92f) * 255f, 0f, 255f);
                    rgba[i] = vOut;
                    rgba[i + 1] = vOut;
                    rgba[i + 2] = vOut;
                    rgba[i + 3] = 255;
                }
            }
            var tex = new Texture2D(w, h, rgba,
                OpenTK.Graphics.OpenGL.InternalFormat.Rgba8,
                OpenTK.Graphics.OpenGL.PixelFormat.Rgba,
                OpenTK.Graphics.OpenGL.PixelType.UnsignedByte)
            {
                IsSrgb = false,
                AssetPath = shellMapObj.GetPathName(),
                DebugName = $"{shellMapObj.Name}_FurShellMask"
            };
            tex.Generate();
            Log.Information("[COMPANION_FUR_SHELL] Baked '{Name}' ({W}x{H}) tile={Tile:F1}", shellMapObj.Name, w, h, tile);
            return tex;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[COMPANION_FUR_SHELL] Failed baking '{Name}'", shellMapObj.Name);
            return null;
        }
    }

    private static float SampleChannel(byte[] data, int w, int h, int x, int y, int dstW, int dstH, FLinearColor chWeights)
    {
        var sx = Math.Min(w - 1, x * w / dstW);
        var sy = Math.Min(h - 1, y * h / dstH);
        var i = (sy * w + sx) * 4;
        var b = data[i] / 255f;
        var g = data[i + 1] / 255f;
        var r = data[i + 2] / 255f;
        var wR = MathF.Max(chWeights.R, 0f);
        var wG = MathF.Max(chWeights.G, 0f);
        var wB = MathF.Max(chWeights.B, 0f);
        var sum = wR + wG + wB;
        if (sum < 0.01f) return g;
        return Math.Clamp((r * wR + g * wG + b * wB) / sum, 0f, 1f);
    }

    private static Texture2D? BakeCompanionParentBodyTexture(
        UTexture2D diffTexObj,
        UTexture2D? customColorMaskObj,
        UTexture2D? techArtMaskObj,
        FLinearColor baseLin,
        FLinearColor primaryLin,
        FLinearColor secondaryLin,
        FLinearColor tertiaryLin,
        FLinearColor techMaskCh,
        FLinearColor primaryCh,
        FLinearColor secondaryCh,
        FLinearColor tertiaryCh)
    {
        try
        {
            const int maxDim = 1024;
            var dDec = diffTexObj.Decode(maxDim, SharedExportOptions.Default);
            if (dDec is null || dDec.Width <= 0 || dDec.Height <= 0 || dDec.Data.Length < dDec.Width * dDec.Height * 4)
                return null;
            var w = dDec.Width;
            var h = dDec.Height;
            var ccDec = customColorMaskObj?.Decode(maxDim, SharedExportOptions.Default);
            var fxDec = techArtMaskObj?.Decode(maxDim, SharedExportOptions.Default);
            var src = dDec.Data;
            var rgba = new byte[w * h * 4];

            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var idx = (y * w + x) * 4;
                    var sb = src[idx] / 255f;
                    var sg = src[idx + 1] / 255f;
                    var sr = src[idx + 2] / 255f;
                    var sa = src[idx + 3];

                    var mask = fxDec is not null && fxDec.Width > 0 && fxDec.Height > 0
                        ? SampleChannel(fxDec.Data, fxDec.Width, fxDec.Height, x, y, w, h, techMaskCh)
                        : 1f;

                    if (mask <= 0.005f)
                    {
                        rgba[idx] = src[idx + 2];
                        rgba[idx + 1] = src[idx + 1];
                        rgba[idx + 2] = src[idx];
                        rgba[idx + 3] = sa;
                        continue;
                    }

                    var tR = baseLin.R;
                    var tG = baseLin.G;
                    var tB = baseLin.B;
                    if (ccDec is not null && ccDec.Width > 0 && ccDec.Height > 0)
                    {
                        var mP = SampleChannel(ccDec.Data, ccDec.Width, ccDec.Height, x, y, w, h, primaryCh);
                        var mS = SampleChannel(ccDec.Data, ccDec.Width, ccDec.Height, x, y, w, h, secondaryCh);
                        var mT = SampleChannel(ccDec.Data, ccDec.Width, ccDec.Height, x, y, w, h, tertiaryCh);
                        tR += (primaryLin.R - tR) * mP;
                        tG += (primaryLin.G - tG) * mP;
                        tB += (primaryLin.B - tB) * mP;
                        tR += (secondaryLin.R - tR) * mS;
                        tG += (secondaryLin.G - tG) * mS;
                        tB += (secondaryLin.B - tB) * mS;
                        tR += (tertiaryLin.R - tR) * mT;
                        tG += (tertiaryLin.G - tG) * mT;
                        tB += (tertiaryLin.B - tB) * mT;
                    }

                    var lr = MathF.Pow(sr, 2.2f);
                    var lg = MathF.Pow(sg, 2.2f);
                    var lb = MathF.Pow(sb, 2.2f);
                    var outLr = lr + (lr * tR * 1.25f - lr) * mask;
                    var outLg = lg + (lg * tG * 1.25f - lg) * mask;
                    var outLb = lb + (lb * tB * 1.25f - lb) * mask;

                    rgba[idx] = (byte)Math.Clamp(MathF.Pow(MathF.Max(outLr, 0f), 1f / 2.2f) * 255f, 0f, 255f);
                    rgba[idx + 1] = (byte)Math.Clamp(MathF.Pow(MathF.Max(outLg, 0f), 1f / 2.2f) * 255f, 0f, 255f);
                    rgba[idx + 2] = (byte)Math.Clamp(MathF.Pow(MathF.Max(outLb, 0f), 1f / 2.2f) * 255f, 0f, 255f);
                    rgba[idx + 3] = sa;
                }
            }

            var tex = new Texture2D(w, h, rgba,
                OpenTK.Graphics.OpenGL.InternalFormat.Rgba8,
                OpenTK.Graphics.OpenGL.PixelFormat.Rgba,
                OpenTK.Graphics.OpenGL.PixelType.UnsignedByte)
            {
                IsSrgb = true,
                AssetPath = diffTexObj.GetPathName(),
                DebugName = $"{diffTexObj.Name}_BodyBaked"
            };
            tex.Generate();
            Log.Information("[COMPANION_BODY] Baked '{Name}' ({W}x{H}) Base=({BR:F2},{BG:F2},{BB:F2}) Pri=({PR:F2},{PG:F2},{PB:F2})",
                diffTexObj.Name, w, h, baseLin.R, baseLin.G, baseLin.B, primaryLin.R, primaryLin.G, primaryLin.B);
            return tex;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[COMPANION_BODY] Failed baking '{Name}'", diffTexObj.Name);
            return null;
        }
    }

    private static Texture2D? BakeCompanionFurTexture(
        UTexture2D diffTexObj,
        UTexture2D? customColorMaskObj,
        UTexture2D? techArtMaskObj,
        FLinearColor primaryLin,
        FLinearColor accentLin,
        FLinearColor accentChannel)
    {
        try
        {
            var maxDim = 1024;
            var dDec = diffTexObj.Decode(maxDim, SharedExportOptions.Default);
            if (dDec is null || dDec.Width <= 0 || dDec.Height <= 0 || dDec.Data.Length < dDec.Width * dDec.Height * 4)
                return null;
            var w = dDec.Width;
            var h = dDec.Height;
            var ccDec = customColorMaskObj?.Decode(maxDim, SharedExportOptions.Default);
            var fxDec = techArtMaskObj?.Decode(maxDim, SharedExportOptions.Default);

            // Normalize channel dot weights
            var wR = MathF.Max(accentChannel.R, 0f);
            var wG = MathF.Max(accentChannel.G, 0f);
            var wB = MathF.Max(accentChannel.B, 0f);
            var wSum = wR + wG + wB;
            if (wSum < 0.01f) { wG = 1f; wSum = 1f; }
            wR /= wSum; wG /= wSum; wB /= wSum;

            var pR = Math.Clamp(primaryLin.R, 0f, 1.5f);
            var pG = Math.Clamp(primaryLin.G, 0f, 1.5f);
            var pB = Math.Clamp(primaryLin.B, 0f, 1.5f);
            var aR = Math.Clamp(accentLin.R, 0f, 1.5f);
            var aG = Math.Clamp(accentLin.G, 0f, 1.5f);
            var aB = Math.Clamp(accentLin.B, 0f, 1.5f);

            var rgba = new byte[w * h * 4];
            var src = dDec.Data;
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var idx = (y * w + x) * 4;
                    var sb = src[idx] / 255f;
                    var sg = src[idx + 1] / 255f;
                    var sr = src[idx + 2] / 255f;
                    var sa = src[idx + 3];

                    float furMask;
                    if (fxDec is not null && fxDec.Width > 0 && fxDec.Height > 0 && fxDec.Data.Length >= fxDec.Width * fxDec.Height * 4)
                    {
                        var fxx = Math.Min(fxDec.Width - 1, x * fxDec.Width / w);
                        var fxy = Math.Min(fxDec.Height - 1, y * fxDec.Height / h);
                        var fi = (fxy * fxDec.Width + fxx) * 4;
                        // TechArtMask: R+G=1 on fur/body, 0 on eyes, nose, mouth, teeth, tongue, claws, paw pads
                        furMask = MathF.Max(fxDec.Data[fi + 2], fxDec.Data[fi + 1]) / 255f;
                    }
                    else
                    {
                        // Fallback for companions without TechArtMask: tint neutral pixels only (protect red mouth/pink pads/dark nose)
                        var maxC = MathF.Max(sr, MathF.Max(sg, sb));
                        var minC = MathF.Min(sr, MathF.Min(sg, sb));
                        var sat = maxC > 0.01f ? (maxC - minC) / maxC : 0f;
                        furMask = (sat < 0.16f && maxC > 0.28f) ? 1f : 0f;
                    }

                    if (furMask <= 0.005f)
                    {
                        rgba[idx] = src[idx + 2];
                        rgba[idx + 1] = src[idx + 1];
                        rgba[idx + 2] = src[idx];
                        rgba[idx + 3] = sa;
                        continue;
                    }

                    var accentAmt = 0f;
                    if (ccDec is not null && ccDec.Width > 0 && ccDec.Height > 0 && ccDec.Data.Length >= ccDec.Width * ccDec.Height * 4)
                    {
                        var cx = Math.Min(ccDec.Width - 1, x * ccDec.Width / w);
                        var cy = Math.Min(ccDec.Height - 1, y * ccDec.Height / h);
                        var ci = (cy * ccDec.Width + cx) * 4;
                        var cb = ccDec.Data[ci] / 255f;
                        var cg = ccDec.Data[ci + 1] / 255f;
                        var cr = ccDec.Data[ci + 2] / 255f;
                        accentAmt = Math.Clamp(cr * wR + cg * wG + cb * wB, 0f, 1f);
                    }

                    var lr = MathF.Pow(sr, 2.2f);
                    var lg = MathF.Pow(sg, 2.2f);
                    var lb = MathF.Pow(sb, 2.2f);

                    var tR = pR + (aR - pR) * accentAmt;
                    var tG = pG + (aG - pG) * accentAmt;
                    var tB = pB + (aB - pB) * accentAmt;

                    // Lift slightly (1.22x) to compensate greyscale base diffuse (<1.0) so fur matches Fortnite brightness
                    var outLr = lr + (lr * tR * 1.22f - lr) * furMask;
                    var outLg = lg + (lg * tG * 1.22f - lg) * furMask;
                    var outLb = lb + (lb * tB * 1.22f - lb) * furMask;

                    rgba[idx] = (byte)Math.Clamp(MathF.Pow(MathF.Max(outLr, 0f), 1f / 2.2f) * 255f, 0f, 255f);
                    rgba[idx + 1] = (byte)Math.Clamp(MathF.Pow(MathF.Max(outLg, 0f), 1f / 2.2f) * 255f, 0f, 255f);
                    rgba[idx + 2] = (byte)Math.Clamp(MathF.Pow(MathF.Max(outLb, 0f), 1f / 2.2f) * 255f, 0f, 255f);
                    rgba[idx + 3] = sa;
                }
            }

            var tex = new Texture2D(w, h, rgba,
                OpenTK.Graphics.OpenGL.InternalFormat.Rgba8,
                OpenTK.Graphics.OpenGL.PixelFormat.Rgba,
                OpenTK.Graphics.OpenGL.PixelType.UnsignedByte)
            {
                IsSrgb = true,
                AssetPath = diffTexObj.GetPathName(),
                DebugName = $"{diffTexObj.Name}_FurBaked"
            };
            tex.Generate();
            Log.Information("[COMPANION_FUR] Baked '{Name}' ({W}x{H}) Primary=({PR:F2},{PG:F2},{PB:F2}) Accent=({AR:F2},{AG:F2},{AB:F2})",
                diffTexObj.Name, w, h, pR, pG, pB, aR, aG, aB);
            return tex;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[COMPANION_FUR] Failed baking '{Name}'", diffTexObj.Name);
            return null;
        }
    }

    private static Texture2D? BakeCompanionEyesTexture(
        UTexture2D diffTexObj,
        FLinearColor irisLin,
        FLinearColor scleraLin,
        FLinearColor rightUv,
        FLinearColor leftUv,
        float corneaRadiusUv,
        float aspect,
        bool useHl,
        FLinearColor hlPos,
        float hlSize,
        float hlStrength)
    {
        try
        {
            var maxDim = 1024;
            var dDec = diffTexObj.Decode(maxDim, SharedExportOptions.Default);
            if (dDec is null || dDec.Width <= 0 || dDec.Height <= 0 || dDec.Data.Length < dDec.Width * dDec.Height * 4)
                return null;
            var w = dDec.Width;
            var h = dDec.Height;
            var src = dDec.Data;
            var rgba = new byte[w * h * 4];
            for (var i = 0; i < w * h * 4; i += 4)
            {
                rgba[i] = src[i + 2];
                rgba[i + 1] = src[i + 1];
                rgba[i + 2] = src[i];
                rgba[i + 3] = src[i + 3];
            }

            var rad = Math.Clamp(corneaRadiusUv, 0.03f, 0.22f);
            var hlDx = hlPos.R - rightUv.R;
            var hlDy = hlPos.G - rightUv.G;
            var hlRad = Math.Clamp(MathF.Max(hlSize * 1.55f, rad * 0.12f), 0.006f, 0.025f);
            var hlStr = Math.Clamp(hlStrength * 0.70f, 0f, 0.85f);
            var invWm1 = 1f / Math.Max(1, w - 1);
            var invHm1 = 1f / Math.Max(1, h - 1);

            void PaintEye(float cx, float cy)
            {
                var x0 = Math.Max(0, (int)((cx - rad * 1.1f) * w));
                var x1 = Math.Min(w - 1, (int)((cx + rad * 1.1f) * w));
                var y0 = Math.Max(0, (int)((cy - rad * 1.1f) * h));
                var y1 = Math.Min(h - 1, (int)((cy + rad * 1.1f) * h));
                for (var y = y0; y <= y1; y++)
                {
                    var v = y * invHm1;
                    var dy = v - cy;
                    for (var x = x0; x <= x1; x++)
                    {
                        var u = x * invWm1;
                        var dx = (u - cx) * aspect;
                        var t = MathF.Sqrt(dx * dx + dy * dy) / rad;
                        if (t > 1.0f) continue;

                        var idx = (y * w + x) * 4;
                        var baseR = MathF.Pow(src[idx + 2] / 255f, 2.2f);
                        var baseG = MathF.Pow(src[idx + 1] / 255f, 2.2f);
                        var baseB = MathF.Pow(src[idx] / 255f, 2.2f);
                        var luma = 0.2126f * baseR + 0.7152f * baseG + 0.0722f * baseB;

                        // Smooth anatomical zones matching M_Companion_Eyes_Parent (pupil -> rich iris -> limbal ring -> sclera)
                        var irisEdge = 0.45f;
                        var pupilEdge = 0.21f;
                        float outR, outG, outB;
                        if (t < pupilEdge)
                        {
                            var pSoft = Math.Clamp((t - (pupilEdge - 0.03f)) / 0.03f, 0f, 1f);
                            var iFiber = 0.65f + luma * 0.85f;
                            var irR = Math.Clamp(irisLin.R * 2.15f * iFiber, 0f, 1f);
                            var irG = Math.Clamp(irisLin.G * 2.15f * iFiber, 0f, 1f);
                            var irB = Math.Clamp(irisLin.B * 2.15f * iFiber, 0f, 1f);
                            outR = 0.012f + (irR - 0.012f) * pSoft;
                            outG = 0.010f + (irG - 0.010f) * pSoft;
                            outB = 0.014f + (irB - 0.014f) * pSoft;
                        }
                        else if (t < irisEdge)
                        {
                            var normIris = (t - pupilEdge) / Math.Max(0.01f, irisEdge - pupilEdge);
                            var limbal = 1f - Math.Clamp((normIris - 0.72f) / 0.28f, 0f, 1f) * 0.68f;
                            var lowerGlow = 0.78f + Math.Clamp(dy / (rad * irisEdge), 0f, 1f) * 0.45f;
                            var iFiber = (0.58f + luma * 0.72f) * limbal * lowerGlow;
                            var irR = Math.Clamp(irisLin.R * 2.35f * iFiber, 0.01f, 1f);
                            var irG = Math.Clamp(irisLin.G * 2.35f * iFiber, 0.008f, 1f);
                            var irB = Math.Clamp(irisLin.B * 2.35f * iFiber, 0.006f, 1f);
                            // Soft anti-aliased transition into sclera
                            var scBlend = Math.Clamp((t - (irisEdge - 0.035f)) / 0.035f, 0f, 1f);
                            var scR = scleraLin.R * 0.88f;
                            var scG = scleraLin.G * 0.88f;
                            var scB = scleraLin.B * 0.88f;
                            outR = irR + (scR - irR) * scBlend;
                            outG = irG + (scG - irG) * scBlend;
                            outB = irB + (scB - irB) * scBlend;
                        }
                        else
                        {
                            // Clean warm sclera tinted gently toward socket shadow near eyelids
                            var lidOcc = 1f - Math.Clamp((t - 0.56f) / 0.44f, 0f, 1f) * 0.28f;
                            var eyeMask = Math.Clamp((1f - t) / 0.14f, 0f, 1f);
                            var scR = scleraLin.R * lidOcc;
                            var scG = scleraLin.G * lidOcc;
                            var scB = scleraLin.B * lidOcc;
                            outR = baseR + (scR - baseR) * eyeMask;
                            outG = baseG + (scG - baseG) * eyeMask;
                            outB = baseB + (scB - baseB) * eyeMask;
                        }

                        if (useHl && hlStr > 0.01f)
                        {
                            var hdx = (u - (cx + hlDx)) * aspect;
                            var hdy = v - (cy + hlDy);
                            var hd1 = MathF.Sqrt(hdx * hdx + hdy * hdy);
                            var glow1 = Math.Clamp(1f - (hd1 - hlRad * 0.55f) / Math.Max(0.002f, hlRad * 0.45f), 0f, 1f) * hlStr;
                            var hdx2 = (u - (cx - hlDx * 0.55f)) * aspect;
                            var hdy2 = v - (cy - hlDy * 0.55f);
                            var hd2 = MathF.Sqrt(hdx2 * hdx2 + hdy2 * hdy2);
                            var glow2 = Math.Clamp(1f - (hd2 - hlRad * 0.28f) / Math.Max(0.002f, hlRad * 0.28f), 0f, 1f) * hlStr * 0.65f;
                            var hlAdd = Math.Clamp(MathF.Max(glow1, glow2), 0f, 1f);
                            outR = outR + (1.0f - outR) * hlAdd;
                            outG = outG + (1.0f - outG) * hlAdd;
                            outB = outB + (1.0f - outB) * hlAdd;
                        }

                        // Restored C5.1 companion eye brightness (0.64x sRGB paired with SM=0 env reflection for warm bright orange iris)
                        var eyeSrgbR = MathF.Pow(MathF.Max(outR, 0f), 1f / 2.2f) * 0.64f;
                        var eyeSrgbG = MathF.Pow(MathF.Max(outG, 0f), 1f / 2.2f) * 0.64f;
                        var eyeSrgbB = MathF.Pow(MathF.Max(outB, 0f), 1f / 2.2f) * 0.64f;
                        rgba[idx] = (byte)Math.Clamp(eyeSrgbR * 255f, 0f, 255f);
                        rgba[idx + 1] = (byte)Math.Clamp(eyeSrgbG * 255f, 0f, 255f);
                        rgba[idx + 2] = (byte)Math.Clamp(eyeSrgbB * 255f, 0f, 255f);
                    }
                }
            }

            PaintEye(rightUv.R, rightUv.G);
            PaintEye(leftUv.R, leftUv.G);

            var tex = new Texture2D(w, h, rgba,
                OpenTK.Graphics.OpenGL.InternalFormat.Rgba8,
                OpenTK.Graphics.OpenGL.PixelFormat.Rgba,
                OpenTK.Graphics.OpenGL.PixelType.UnsignedByte)
            {
                IsSrgb = true,
                AssetPath = diffTexObj.GetPathName(),
                DebugName = $"{diffTexObj.Name}_EyesBaked"
            };
            tex.Generate();
            Log.Information("[COMPANION_EYES] Baked '{Name}' ({W}x{H}) Iris=({IR:F2},{IG:F2},{IB:F2}) R=({RX:F3},{RY:F3}) L=({LX:F3},{LY:F3})",
                diffTexObj.Name, w, h, irisLin.R, irisLin.G, irisLin.B, rightUv.R, rightUv.G, leftUv.R, leftUv.G);
            return tex;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[COMPANION_EYES] Failed baking '{Name}'", diffTexObj.Name);
            return null;
        }
    }
}
