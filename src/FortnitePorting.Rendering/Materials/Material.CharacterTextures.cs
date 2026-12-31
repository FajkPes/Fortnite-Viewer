using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Rendering.Extensions;
using FortnitePorting.Shared.Options;
using OpenTK.Mathematics;
using Serilog;

namespace FortnitePorting.Rendering.Materials;

public partial class Material
{
    /// <summary>
    /// Universal decoder/compositor for modern UE5.8 / UE6.0 character shader families:
    /// - M_Char2026_EyesTeeth_Parent (MI_*_EyesTeeth): composites Sclera_D_Baked + Iris_D_Baked with cooked Hue/Sat/Val/Pupil params
    /// - M_Char2026_Eyeshell_Parent (MI_*_Eyeshell): hides empty 1x1 translucent cornea shell that creates milky film
    /// - M_Char2026_Eyelashes_Parent (MI_*_EyeLashes): binds "Eyelashes - Mask" cutout mask with dark lash color
    /// - M_Anime_* heads with DFL_Map (e.g. Beavis / cartoon SDF heads): overlays dark pupil/line-art SDF onto Color_Lit_Map
    /// </summary>
    private void ApplyCharacterSpecialMaterials(UMaterialInstanceConstant leafMic)
    {
        var isChar2026EyesTeeth = BaseMaterialName.Contains("EyesTeeth", StringComparison.OrdinalIgnoreCase)
                                  || SourceName.Contains("EyesTeeth", StringComparison.OrdinalIgnoreCase);
        var isChar2026Eyeshell = BaseMaterialName.Contains("Eyeshell", StringComparison.OrdinalIgnoreCase)
                                 || SourceName.Contains("Eyeshell", StringComparison.OrdinalIgnoreCase);
        var isChar2026Eyelashes = BaseMaterialName.Contains("Eyelashes", StringComparison.OrdinalIgnoreCase)
                                  || SourceName.Contains("EyeLashes", StringComparison.OrdinalIgnoreCase);
        var isEyesParent2023 = BaseMaterialName.Contains("M_Eyes_Parent_2023", StringComparison.OrdinalIgnoreCase)
                               || (SourceName.Contains("Eyes", StringComparison.OrdinalIgnoreCase)
                                   && !isChar2026EyesTeeth && !isChar2026Eyeshell && !isChar2026Eyelashes
                                   && !SourceName.Contains("Companion", StringComparison.OrdinalIgnoreCase));
        var isAnimeChain = BaseMaterialName.Contains("Anime", StringComparison.OrdinalIgnoreCase)
                           || BaseMaterialName.Contains("Halftone", StringComparison.OrdinalIgnoreCase)
                           || BaseMaterialName.Contains("Toon", StringComparison.OrdinalIgnoreCase)
                           || BaseMaterialName.Contains("CelShade", StringComparison.OrdinalIgnoreCase)
                           || SourceName.Contains("Anime", StringComparison.OrdinalIgnoreCase)
                           || SourceName.Contains("Halftone", StringComparison.OrdinalIgnoreCase)
                           || SourceName.Contains("Toon", StringComparison.OrdinalIgnoreCase);

        // Always inspect MF_CharacterParent_2023 Thin Film / Silk / ReactiveColor lace parameters on non-special Body/Outfit MICs
        if (!isChar2026EyesTeeth && !isChar2026Eyeshell && !isChar2026Eyelashes && !isEyesParent2023 && !isAnimeChain)
        {
            // Still detect data-driven cel/anime shaders whose master name doesn't match the keywords above
            var hasToonTexParam = false;
            UMaterialInterface? probe = leafMic;
            for (var d = 0; d < 5 && probe is UMaterialInstanceConstant pm && !hasToonTexParam; d++)
            {
                foreach (var tp in pm.TextureParameterValues)
                {
                    var n = tp.Name ?? string.Empty;
                    if (n.Equals("Color_Lit_Map", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("LitDiffuse", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("Color_Shaded_Map", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("ShadedDiffuse", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("DFL_Map", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("DistanceField_InkLines", StringComparison.OrdinalIgnoreCase))
                    {
                        hasToonTexParam = true;
                        break;
                    }
                }
                if (pm.Parent?.ResolvedObject is not null && MaterialCache.TryLoadParentCached(pm.Parent.ResolvedObject, out var np) && np is UMaterialInterface nmi)
                {
                    if (nmi.Name.Contains("Anime", StringComparison.OrdinalIgnoreCase)
                        || nmi.Name.Contains("Halftone", StringComparison.OrdinalIgnoreCase)
                        || nmi.Name.Contains("Toon", StringComparison.OrdinalIgnoreCase))
                    {
                        hasToonTexParam = true;
                        break;
                    }
                    probe = nmi;
                }
                else break;
            }
            if (!hasToonTexParam)
            {
                TryApplyCharacterThinFilmAndSilk(leafMic);
                return;
            }
            isAnimeChain = true;
        }

        if (isChar2026Eyeshell && (Diffuse[0] is null || Diffuse[0]!.Width <= 2))
        {
            IsShadowProxy = true;
            IsTranslucent = false;
            return;
        }

        UTexture2D? scleraTex = null;
        UTexture2D? irisTex = null;
        UTexture2D? eyelashMaskTex = null;
        UTexture2D? colorLitTex = null;
        UTexture2D? colorShadedTex = null;
        UTexture2D? dflTex = null;
        UTexture2D? dflColorTex = null;
        FLinearColor? eyelashColor = null;
        FLinearColor? dfLineColor = null;
        float? irisHue = null;
        float? irisVal = null;
        float? irisSat = null;
        float? pupilDilate = null;
        float? shadedDarkening = null;
        float? rimHighlightStrength = null;
        float? dfLineHardness = null;
        float? globalBrightness = null;
        bool? useSpecularHighlight = null;
        bool? useShadingTexture = null;

        UMaterialInterface? cur = leafMic;
        for (var d = 0; d < 6 && cur is UMaterialInstanceConstant mic; d++)
        {
            if (mic.StaticParameters?.StaticSwitchParameters is { Length: > 0 } switches)
            {
                foreach (var sw in switches)
                {
                    var sn = sw.Name ?? string.Empty;
                    if (useSpecularHighlight is null && sn.Equals("UseSpecularHighlight", StringComparison.OrdinalIgnoreCase))
                        useSpecularHighlight = sw.Value;
                    else if (useShadingTexture is null && (sn.Equals("UseShadingTexture", StringComparison.OrdinalIgnoreCase)
                                                           || sn.Equals("UseColorShadedMap", StringComparison.OrdinalIgnoreCase)))
                        useShadingTexture = sw.Value;
                }
            }
            foreach (var tp in mic.TextureParameterValues)
            {
                var n = tp.Name ?? string.Empty;
                var loaded = tp.ParameterValue?.Load<UTexture2D>();
                if (loaded is null) continue;
                if (scleraTex is null && n.Equals("Sclera Basecolor Baked", StringComparison.OrdinalIgnoreCase))
                    scleraTex = loaded;
                else if (irisTex is null && n.Equals("Iris Basecolor Baked", StringComparison.OrdinalIgnoreCase))
                    irisTex = loaded;
                else if (eyelashMaskTex is null && (n.Equals("Eyelashes - Mask", StringComparison.OrdinalIgnoreCase)
                                                    || n.Equals("EyelashMask", StringComparison.OrdinalIgnoreCase)))
                    eyelashMaskTex = loaded;
                else if (colorLitTex is null && (n.Equals("Color_Lit_Map", StringComparison.OrdinalIgnoreCase)
                                                 || n.Equals("LitDiffuse", StringComparison.OrdinalIgnoreCase)))
                    colorLitTex = loaded;
                else if (colorShadedTex is null && (n.Equals("Color_Shaded_Map", StringComparison.OrdinalIgnoreCase)
                                                    || n.Equals("ShadedDiffuse", StringComparison.OrdinalIgnoreCase)))
                    colorShadedTex = loaded;
                else if (dflTex is null && (n.Equals("DFL_Map", StringComparison.OrdinalIgnoreCase)
                                            || n.Equals("DistanceField_InkLines", StringComparison.OrdinalIgnoreCase)))
                    dflTex = loaded;
                else if (dflColorTex is null && n.Equals("DFL_Color_Map", StringComparison.OrdinalIgnoreCase))
                    dflColorTex = loaded;
            }
            foreach (var sp in mic.ScalarParameterValues)
            {
                var n = sp.Name ?? string.Empty;
                // Child overrides parent (first-wins walking leaf -> root)!
                if (irisHue is null && n.Equals("Iris Primary Color Hue", StringComparison.OrdinalIgnoreCase))
                    irisHue = sp.ParameterValue;
                else if (irisVal is null && n.Equals("Iris Primary Color Value", StringComparison.OrdinalIgnoreCase))
                    irisVal = Math.Clamp(sp.ParameterValue, 0.15f, 1.5f);
                else if (irisSat is null && n.Equals("Iris Global Saturation", StringComparison.OrdinalIgnoreCase))
                    irisSat = Math.Clamp(sp.ParameterValue, 0.0f, 2.0f);
                else if (pupilDilate is null && n.Equals("Pupil Dilation", StringComparison.OrdinalIgnoreCase))
                    pupilDilate = Math.Clamp(sp.ParameterValue, 0.4f, 1.8f);
                else if (shadedDarkening is null && (n.Equals("ShadedColorDarkening", StringComparison.OrdinalIgnoreCase)
                                                     || n.Equals("Dynamic_ColorShaded_Darkening", StringComparison.OrdinalIgnoreCase)))
                    shadedDarkening = Math.Clamp(sp.ParameterValue, 0.10f, 1.0f);
                else if (rimHighlightStrength is null && n.Equals("RimHighlight_Strength", StringComparison.OrdinalIgnoreCase))
                    rimHighlightStrength = Math.Clamp(sp.ParameterValue, 0f, 4f);
                else if (dfLineHardness is null && n.Equals("DF_LineHardness", StringComparison.OrdinalIgnoreCase))
                    dfLineHardness = Math.Clamp(sp.ParameterValue, 0.1f, 1.0f);
                else if (globalBrightness is null && n.Equals("GlobalBrightness", StringComparison.OrdinalIgnoreCase))
                    globalBrightness = Math.Clamp(sp.ParameterValue, 0.4f, 1.3f);
            }
            foreach (var vp in mic.VectorParameterValues)
            {
                if (vp.ParameterValue is not { } vc) continue;
                var vn = vp.Name ?? string.Empty;
                if (eyelashColor is null && (vn.Equals("EyelashColor", StringComparison.OrdinalIgnoreCase)
                                             || vn.Contains("Eyelashes - Color", StringComparison.OrdinalIgnoreCase)))
                    eyelashColor = vc;
                else if (dfLineColor is null && vn.Equals("DFLine_Color", StringComparison.OrdinalIgnoreCase))
                    dfLineColor = vc;
            }

            if (mic.Parent?.ResolvedObject is not null && MaterialCache.TryLoadParentCached(mic.Parent.ResolvedObject, out var nextParent) && nextParent is UMaterialInterface nextMi)
                cur = nextMi;
            else
                break;
        }

        if (isChar2026Eyelashes && eyelashMaskTex is not null)
        {
            var maskGl = TextureCache.GetOrCreate(eyelashMaskTex, 512);
            if (maskGl is not null)
            {
                OpacityMask = maskGl;
                OpacityMaskChannel = 0;
                IsMasked = true;
                IsTwoSided = true;
                AlphaCutoff = Math.Max(AlphaCutoff, 0.35f);
                var lc = eyelashColor ?? new FLinearColor(0.02f, 0.015f, 0.012f, 1f);
                BaseColorTint = new Vector3(
                    MathF.Pow(Math.Clamp(lc.R, 0.005f, 1f), 1f / 2.2f),
                    MathF.Pow(Math.Clamp(lc.G, 0.005f, 1f), 1f / 2.2f),
                    MathF.Pow(Math.Clamp(lc.B, 0.005f, 1f), 1f / 2.2f));
                Diffuse[0] = DefaultDiffuse.Value;
                ScalarRoughness = 0.55f;
                ScalarMetallic = 0.0f;
            }
            return;
        }

        if (isEyesParent2023 && eyelashMaskTex is not null)
        {
            // UE5 M_Eyes_Parent_2023 packs BOTH eyeballs (vertexColor.g=0) and eyelash cards (vertexColor.g=1) in one slot.
            // Pass EyelashMask via OpacityMask + EyelashColor via BaseColorTint so shader.frag masks/tints ONLY lash cards!
            var maskGl = TextureCache.GetOrCreate(eyelashMaskTex, 512);
            if (maskGl is not null)
            {
                OpacityMask = maskGl;
                OpacityMaskChannel = 0;
                IsMasked = true;
                IsTwoSided = true;
                ShadingModelId = 4; // shader.frag treats SM=4 && uHasOpacityMask!=0 as M_Eyes_Parent_2023 dual eyeball/lash slot
                AlphaCutoff = 0.25f;
                var lc = eyelashColor ?? new FLinearColor(0.017f, 0.007f, 0.006f, 1f);
                BaseColorTint = new Vector3(
                    MathF.Pow(Math.Clamp(lc.R, 0.004f, 1f), 1f / 2.2f),
                    MathF.Pow(Math.Clamp(lc.G, 0.004f, 1f), 1f / 2.2f),
                    MathF.Pow(Math.Clamp(lc.B, 0.004f, 1f), 1f / 2.2f));
                ScalarMetallic = 0.0f;
                ScalarRoughness = 0.16f;
                ClearCoatWeight = 0.55f;
                ClearCoatRoughness = 0.08f;
            }
            return;
        }

        if (isChar2026EyesTeeth && scleraTex is not null && irisTex is not null)
        {
            var hue = irisHue ?? 0.08f;
            var val = irisVal ?? 0.75f;
            var sat = irisSat ?? 1.0f;
            var dil = pupilDilate ?? 1.0f;
            var key = $"char26_eye_v2|{scleraTex.GetPathName()}|{irisTex.GetPathName()}|{hue:F3}|{val:F3}|{sat:F3}|{dil:F2}";
            var baked = TextureCache.GetOrCreateSynthetic(key, () =>
                BakeChar2026EyeTexture(scleraTex, irisTex, hue, val, sat, dil));
            if (baked is not null)
            {
                Diffuse[0] = baked;
                DiffuseTexName = $"{irisTex.Name}_EyeComposited";
                BaseColorTint = Vector3.One;
                ShadingModelId = 4; // MSM_Eye
                ScalarMetallic = 0.0f;
                ScalarRoughness = 0.14f;
                ClearCoatWeight = 0.45f;
                ClearCoatRoughness = 0.08f;
                IsMasked = false;
                IsTranslucent = false;
            }
            return;
        }

        if (isAnimeChain)
        {
            var isValidDfl = dflTex is not null
                             && !dflTex.Name.Equals("T_BlackAlpha", StringComparison.OrdinalIgnoreCase)
                             && !dflTex.Name.Equals("T_BlackMask", StringComparison.OrdinalIgnoreCase);
            var inkColor = dfLineColor is { } dlc
                ? new Vector3(
                    MathF.Pow(Math.Clamp(dlc.R, 0.0f, 1f), 1f / 2.2f),
                    MathF.Pow(Math.Clamp(dlc.G, 0.0f, 1f), 1f / 2.2f),
                    MathF.Pow(Math.Clamp(dlc.B, 0.0f, 1f), 1f / 2.2f))
                : new Vector3(0.08f, 0.06f, 0.09f);
            var inkHard = dfLineHardness ?? 0.80f;

            if (colorLitTex is not null && isValidDfl)
            {
                var maxDim = TextureCache.MaxTextureSize >= 1024 ? 1024 : 512;
                var key = $"anime_dfl_v4|{colorLitTex.GetPathName()}|{dflTex!.GetPathName()}|{dflColorTex?.GetPathName() ?? "none"}|{maxDim}|{inkHard:F2}|{inkColor.X:F2},{inkColor.Y:F2},{inkColor.Z:F2}";
                var baked = TextureCache.GetOrCreateSynthetic(key, () =>
                    BakeAnimeHeadWithDflLines(colorLitTex, dflTex, dflColorTex, maxDim, inkColor, inkHard));
                if (baked is not null)
                {
                    Diffuse[0] = baked;
                    DiffuseTexName = $"{colorLitTex.Name}_DflComposited";
                    BaseColorTint = globalBrightness is { } gb ? new Vector3(Math.Clamp(gb, 0.65f, 1.10f)) : Vector3.One;
                }
            }
            else if (colorLitTex is not null && (Diffuse[0] is null || ReferenceEquals(Diffuse[0], DefaultDiffuse.Value)))
            {
                var litGl = TextureCache.GetOrCreate(colorLitTex);
                if (litGl is not null)
                {
                    Diffuse[0] = litGl;
                    DiffuseTexName = colorLitTex.Name;
                    BaseColorTint = globalBrightness is { } gb ? new Vector3(Math.Clamp(gb, 0.65f, 1.10f)) : Vector3.One;
                }
            }

            // Bind distinct cooked Color_Shaded_Map / ShadedDiffuse for authentic 2-tone cel shadow colors!
            var hasDistinctShaded = colorShadedTex is not null
                                    && (useShadingTexture != false)
                                    && !colorShadedTex.Name.Equals("T_MidgreysRGB", StringComparison.OrdinalIgnoreCase)
                                    && (colorLitTex is null || !colorShadedTex.GetPathName().Equals(colorLitTex.GetPathName(), StringComparison.OrdinalIgnoreCase));
            if (hasDistinctShaded)
            {
                var maxDimSh = TextureCache.MaxTextureSize >= 1024 ? 1024 : 512;
                var shadedGl = isValidDfl
                    ? TextureCache.GetOrCreateSynthetic(
                        $"anime_sh_v4|{colorShadedTex!.GetPathName()}|{dflTex!.GetPathName()}|{dflColorTex?.GetPathName() ?? "none"}|{maxDimSh}|{inkHard:F2}|{inkColor.X:F2},{inkColor.Y:F2},{inkColor.Z:F2}",
                        () => BakeAnimeHeadWithDflLines(colorShadedTex, dflTex, dflColorTex, maxDimSh, inkColor, inkHard))
                    : TextureCache.GetOrCreate(colorShadedTex!);
                if (shadedGl is not null)
                    ShadedDiffuse = shadedGl;
            }

            // Switch UE5 anime/cel materials (which hijack MSM_Cloth custom-data slots!) to dedicated crisp Toon shading.
            if (!IsUnlit && !IsTranslucent && !IsShadowProxy
                && (colorLitTex is not null || colorShadedTex is not null || isValidDfl))
            {
                ShadingModelId = ShadingModelToon;
                // NOTE: some cooked M_MASTER_AnimeShading materials store ShadedColorDarkening=1.0 when UseShadingTexture=False
                // (meaning dynamic shader uses an internal darkening factor ~0.58-0.68); keep a clean anime shadow contrast step!
                var rawDark = shadedDarkening ?? 0.62f;
                ToonShadedDarkening = (ShadedDiffuse is null && rawDark > 0.90f) ? 0.62f : Math.Clamp(rawDark, 0.35f, 0.88f);
                ToonRimStrength = Math.Clamp((rimHighlightStrength ?? 1.5f) / 2.0f, 0.25f, 1.5f);
                ToonUseSpec = useSpecularHighlight ?? true;
                ScalarMetallic = 0f;
                ScalarRoughness = 0.85f;
                ClearCoatWeight = 0f;
            }
        }
    }

    private static Texture2D? BakeChar2026EyeTexture(
        UTexture2D scleraTex,
        UTexture2D irisTex,
        float irisHue,
        float irisVal,
        float irisSat,
        float pupilDilate)
    {
        try
        {
            const int dim = 256;
            var sDec = scleraTex.Decode(dim, SharedExportOptions.Default);
            var iDec = irisTex.Decode(dim, SharedExportOptions.Default);
            if (sDec is null || iDec is null || sDec.Width <= 0 || iDec.Width <= 0)
                return null;

            var sw = sDec.Width;
            var sh = sDec.Height;
            var iw = iDec.Width;
            var ih = iDec.Height;
            var outBytes = new byte[sw * sh * 4];
            var isSrgb = true;

            // Convert cooked UE5 HSV primary tint into RGB multiplier for iris fibers
            var tint = HsvToRgb(irisHue, Math.Clamp(irisSat * 0.55f, 0f, 0.85f), Math.Clamp(irisVal * 1.1f, 0.25f, 1.0f));

            for (var y = 0; y < sh; y++)
            {
                var v = (y + 0.5f) / sh;
                for (var x = 0; x < sw; x++)
                {
                    var u = (x + 0.5f) / sw;
                    var dx = u - 0.5f;
                    var dy = v - 0.5f;
                    var r = MathF.Sqrt(dx * dx + dy * dy);
                    var oIdx = (y * sw + x) * 4;

                    var sr = sDec.Data[oIdx] / 255f;
                    var sg = sDec.Data[oIdx + 1] / 255f;
                    var sb = sDec.Data[oIdx + 2] / 255f;
                    // Lift dark neutral sclera center slightly & blend subtle warm sclera outside iris
                    var irisOuter = 0.22f;
                    var limbalBlend = SmoothStep(irisOuter, irisOuter - 0.025f, r);
                    if (limbalBlend > 0.001f)
                    {
                        var iu = Math.Clamp(0.5f + dx * (0.5f / irisOuter), 0f, 0.999f);
                        var iv = Math.Clamp(0.5f + dy * (0.5f / irisOuter), 0f, 0.999f);
                        var ix = (int)(iu * iw);
                        var iy = (int)(iv * ih);
                        var iIdx = (iy * iw + ix) * 4;
                        var ir = iDec.Data[iIdx] / 255f;
                        var ig = iDec.Data[iIdx + 1] / 255f;
                        var ib = iDec.Data[iIdx + 2] / 255f;

                        // Pupil center darken based on cooked Pupil Dilation
                        var pupilR = Math.Clamp(0.068f * pupilDilate, 0.036f, 0.115f);
                        var pupilMask = SmoothStep(pupilR, pupilR * 0.72f, r);
                        var limbalRing = SmoothStep(irisOuter - 0.035f, irisOuter - 0.004f, r) * 0.65f;

                        var cr = ir * (0.55f + 0.95f * tint.X) * (1f - limbalRing);
                        var cg = ig * (0.55f + 0.95f * tint.Y) * (1f - limbalRing);
                        var cb = ib * (0.55f + 0.95f * tint.Z) * (1f - limbalRing);
                        cr = cr * (1f - pupilMask) + 0.02f * pupilMask;
                        cg = cg * (1f - pupilMask) + 0.02f * pupilMask;
                        cb = cb * (1f - pupilMask) + 0.02f * pupilMask;

                        sr = sr * (1f - limbalBlend) + cr * limbalBlend;
                        sg = sg * (1f - limbalBlend) + cg * limbalBlend;
                        sb = sb * (1f - limbalBlend) + cb * limbalBlend;
                    }
                    else
                    {
                        // Soft natural white sclera with outer pink corner preserved
                        var scleraMix = SmoothStep(0.46f, 0.21f, r);
                        sr = sr * (1f - scleraMix * 0.40f) + 0.84f * (scleraMix * 0.40f);
                        sg = sg * (1f - scleraMix * 0.40f) + 0.81f * (scleraMix * 0.40f);
                        sb = sb * (1f - scleraMix * 0.40f) + 0.79f * (scleraMix * 0.40f);
                    }

                    outBytes[oIdx] = (byte)Math.Clamp(sr * 255f, 0f, 255f);
                    outBytes[oIdx + 1] = (byte)Math.Clamp(sg * 255f, 0f, 255f);
                    outBytes[oIdx + 2] = (byte)Math.Clamp(sb * 255f, 0f, 255f);
                    outBytes[oIdx + 3] = 255;
                }
            }

            _ = isSrgb;
            var tex = new Texture2D(sw, sh, outBytes);
            tex.Generate();
            Log.Information("[CHAR2026_EYE] Composited '{S}' + '{I}' ({W}x{H}) hue={H:F2} val={V:F2} sat={Sat:F2}",
                scleraTex.Name, irisTex.Name, sw, sh, irisHue, irisVal, irisSat);
            return tex;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[CHAR2026_EYE] Failed compositing {S} / {I}", scleraTex.Name, irisTex.Name);
            return null;
        }
    }

    private static Texture2D? BakeAnimeHeadWithDflLines(
        UTexture2D colorLitTex,
        UTexture2D dflTex,
        UTexture2D? dflColorTex = null,
        int maxDim = 1024,
        Vector3? defaultInkColor = null,
        float dfLineHardness = 0.80f)
    {
        try
        {
            var dim = Math.Clamp(maxDim, 512, 2048);
            var cDec = colorLitTex.Decode(dim, SharedExportOptions.Default);
            var dDec = dflTex.Decode(dim, SharedExportOptions.Default);
            var dcDec = dflColorTex?.Decode(dim, SharedExportOptions.Default);
            if (cDec is null || dDec is null || cDec.Width <= 0 || dDec.Width <= 0)
                return null;

            var cw = cDec.Width;
            var ch = cDec.Height;
            var dw = dDec.Width;
            var dh = dDec.Height;
            var dcw = dcDec?.Width ?? 0;
            var dch = dcDec?.Height ?? 0;
            var fallbackInk = defaultInkColor ?? new Vector3(0.08f, 0.06f, 0.09f);
            var outBytes = new byte[cw * ch * 4];
            var softHalf = Math.Clamp((1.0f - dfLineHardness) * 0.28f + 0.10f, 0.08f, 0.34f);
            var edgeLo = Math.Clamp(0.50f - softHalf, 0.12f, 0.45f);
            var edgeHi = Math.Clamp(0.50f + softHalf, 0.55f, 0.90f);

            for (var y = 0; y < ch; y++)
            {
                var dy = (y * dh) / ch;
                var dcy = dch > 0 ? (y * dch) / ch : 0;
                for (var x = 0; x < cw; x++)
                {
                    var dx = (x * dw) / cw;
                    var ci = (y * cw + x) * 4;
                    var di = (dy * dw + dx) * 4;
                    var lineMask = dDec.Data[di] / 255f;
                    var inkAlpha = SmoothStep(edgeLo, edgeHi, lineMask) * 0.88f;

                    var sr = cDec.Data[ci] / 255f;
                    var sg = cDec.Data[ci + 1] / 255f;
                    var sb = cDec.Data[ci + 2] / 255f;
                    float ir, ig, ib;
                    if (dcDec is not null && dcw > 0 && dch > 0)
                    {
                        var dcx = (x * dcw) / cw;
                        var dci = (dcy * dcw + dcx) * 4;
                        ir = dcDec.Data[dci] / 255f;
                        ig = dcDec.Data[dci + 1] / 255f;
                        ib = dcDec.Data[dci + 2] / 255f;
                    }
                    else
                    {
                        ir = sr * 0.18f + fallbackInk.X * 0.35f;
                        ig = sg * 0.16f + fallbackInk.Y * 0.35f;
                        ib = sb * 0.20f + fallbackInk.Z * 0.35f;
                    }

                    outBytes[ci] = (byte)Math.Clamp((sr * (1f - inkAlpha) + ir * inkAlpha) * 255f, 0f, 255f);
                    outBytes[ci + 1] = (byte)Math.Clamp((sg * (1f - inkAlpha) + ig * inkAlpha) * 255f, 0f, 255f);
                    outBytes[ci + 2] = (byte)Math.Clamp((sb * (1f - inkAlpha) + ib * inkAlpha) * 255f, 0f, 255f);
                    outBytes[ci + 3] = 255;
                }
            }
            // Only stamp procedural black SDF pupils when the white eye ovals are genuinely blank (e.g. Beavis/SulfurDean)
            // — never stamp dots over real drawn irises/pupils (e.g. Goku Black, HeaterVilla, Homer, Avatar)!
            StampAnimeEyePupils(cDec.Data, cw, ch, outBytes);
            var tex = new Texture2D(cw, ch, outBytes);
            tex.Generate();
            Log.Information("[ANIME_DFL] Composited '{C}' + '{D}' ({W}x{H}, hard={Hard:F2}, dflCol={HasCol})",
                colorLitTex.Name, dflTex.Name, cw, ch, dfLineHardness, dcDec is not null);
            return tex;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[ANIME_DFL] Failed compositing {C} / {D}", colorLitTex.Name, dflTex.Name);
            return null;
        }
    }

    private static void StampAnimeEyePupils(byte[] srcRgba, int w, int h, byte[] dstRgba)
    {
        var x0 = (int)(w * 0.22f);
        var x1 = (int)(w * 0.78f);
        var y0 = (int)(h * 0.28f);
        var y1 = (int)(h * 0.60f);
        var visited = new bool[w * h];
        var comps = new List<(float Cx, float Cy, int MinX, int MaxX, int MinY, int MaxY, int Area)>();
        var queue = new Queue<int>(256);
        var minArea = Math.Max(8, (int)(w * h * 0.00025f));
        var maxArea = (int)(w * h * 0.03f);

        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var idx = y * w + x;
                if (visited[idx]) continue;
                var p = idx * 4;
                if (srcRgba[p] < 240 || srcRgba[p + 1] < 240 || srcRgba[p + 2] < 240) continue;
                visited[idx] = true;
                queue.Enqueue(idx);
                long sx = 0, sy = 0;
                int area = 0, mnX = x, mxX = x, mnY = y, mxY = y;
                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    var cx = cur % w;
                    var cy = cur / w;
                    sx += cx; sy += cy; area++;
                    if (cx < mnX) mnX = cx; if (cx > mxX) mxX = cx;
                    if (cy < mnY) mnY = cy; if (cy > mxY) mxY = cy;
                    if (cx > x0) { var ni = cur - 1; if (!visited[ni] && IsPureWhite(srcRgba, ni)) { visited[ni] = true; queue.Enqueue(ni); } }
                    if (cx < x1 - 1) { var ni = cur + 1; if (!visited[ni] && IsPureWhite(srcRgba, ni)) { visited[ni] = true; queue.Enqueue(ni); } }
                    if (cy > y0) { var ni = cur - w; if (!visited[ni] && IsPureWhite(srcRgba, ni)) { visited[ni] = true; queue.Enqueue(ni); } }
                    if (cy < y1 - 1) { var ni = cur + w; if (!visited[ni] && IsPureWhite(srcRgba, ni)) { visited[ni] = true; queue.Enqueue(ni); } }
                }
                var bw = mxX - mnX + 1;
                var bh = mxY - mnY + 1;
                var aspect = bw / (float)Math.Max(1, bh);
                if (area >= minArea && area <= maxArea && aspect is >= 0.45f and <= 2.8f)
                    comps.Add((sx / (float)area, sy / (float)area, mnX, mxX, mnY, mxY, area));
            }
        }

        if (comps.Count < 2) return;
        comps.Sort((a, b) => b.Area.CompareTo(a.Area));
        var picked = comps.Take(2).ToList();
        // Verify pair looks like symmetric left/right eyes (similar Y & area)
        if (MathF.Abs(picked[0].Cy - picked[1].Cy) > h * 0.08f) return;
        if (MathF.Abs(picked[0].Cx - picked[1].Cx) < w * 0.04f) return;

        foreach (var c in picked)
        {
            // Skip stamping if the eye region already contains dark iris/pupil/line pixels inside its inner box!
            var innerX0 = c.MinX + (int)((c.MaxX - c.MinX) * 0.25f);
            var innerX1 = c.MaxX - (int)((c.MaxX - c.MinX) * 0.25f);
            var innerY0 = c.MinY + (int)((c.MaxY - c.MinY) * 0.25f);
            var innerY1 = c.MaxY - (int)((c.MaxY - c.MinY) * 0.25f);
            var darkInnerCount = 0;
            var totalInnerCount = 0;
            for (var py = Math.Max(0, innerY0); py <= Math.Min(h - 1, innerY1); py++)
            {
                for (var px = Math.Max(0, innerX0); px <= Math.Min(w - 1, innerX1); px++)
                {
                    var o = (py * w + px) * 4;
                    totalInnerCount++;
                    if (dstRgba[o] < 130 && dstRgba[o + 1] < 130 && dstRgba[o + 2] < 130)
                        darkInnerCount++;
                }
            }
            if (totalInnerCount > 0 && darkInnerCount * 100 >= totalInnerCount * 6)
                continue;

            var eyeH = Math.Max(4f, c.MaxY - c.MinY + 1);
            var eyeW = Math.Max(4f, c.MaxX - c.MinX + 1);
            var pupilR = Math.Clamp(MathF.Min(eyeW, eyeH) * 0.21f, 2f, w * 0.015f);
            var rMin = Math.Max(0, (int)MathF.Floor(c.Cy - pupilR - 2));
            var rMax = Math.Min(h - 1, (int)MathF.Ceiling(c.Cy + pupilR + 2));
            var cMin = Math.Max(0, (int)MathF.Floor(c.Cx - pupilR - 2));
            var cMax = Math.Min(w - 1, (int)MathF.Ceiling(c.Cx + pupilR + 2));
            for (var py = rMin; py <= rMax; py++)
            {
                for (var px = cMin; px <= cMax; px++)
                {
                    var d = MathF.Sqrt((px - c.Cx) * (px - c.Cx) + (py - c.Cy) * (py - c.Cy));
                    if (d > pupilR + 1.2f) continue;
                    var alpha = 1f - SmoothStep(pupilR - 0.6f, pupilR + 0.8f, d);
                    var o = (py * w + px) * 4;
                    var keep = 1f - alpha * 0.94f;
                    dstRgba[o] = (byte)(dstRgba[o] * keep);
                    dstRgba[o + 1] = (byte)(dstRgba[o + 1] * keep);
                    dstRgba[o + 2] = (byte)(dstRgba[o + 2] * keep);
                }
            }
        }
        Log.Information("[ANIME_DFL] Stamped {Count} procedural eye pupils ({C0x:F0},{C0y:F0}) & ({C1x:F0},{C1y:F0})",
            picked.Count, picked[0].Cx, picked[0].Cy, picked[1].Cx, picked[1].Cy);
    }

    private static bool IsPureWhite(byte[] rgba, int pixelIdx)
    {
        var p = pixelIdx * 4;
        return rgba[p] >= 240 && rgba[p + 1] >= 240 && rgba[p + 2] >= 240;
    }

    private static Vector3 HsvToRgb(float h, float s, float v)
    {
        h = (h % 1f + 1f) % 1f;
        var i = (int)MathF.Floor(h * 6f);
        var f = h * 6f - i;
        var p = v * (1f - s);
        var q = v * (1f - f * s);
        var t = v * (1f - (1f - f) * s);
        return (i % 6) switch
        {
            0 => new Vector3(v, t, p),
            1 => new Vector3(q, v, p),
            2 => new Vector3(p, v, t),
            3 => new Vector3(p, q, v),
            4 => new Vector3(t, p, v),
            _ => new Vector3(v, p, q)
        };
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        var t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// Universal MF_CharacterParent_2023 / PostFX satin Thin-Film + SilkEdgeTint + AdvancedEmissive (ReactiveColor)
    /// compositor driven directly by cooked TechArtMask channels (zero per-character hardcoding!).
    /// Fixes desaturated dark satin corsets/bodysuits &amp; glowing embroidery (e.g. Satin Angel Madison &amp; similar skins).
    /// </summary>
    private void TryApplyCharacterThinFilmAndSilk(UMaterialInstanceConstant leafMic)
    {
        if (ShadingModelId == ShadingModelHair
            || SourceName.Contains("Companion", StringComparison.OrdinalIgnoreCase)
            || BaseMaterialName.Contains("FurParent", StringComparison.OrdinalIgnoreCase)
            || BaseMaterialName.Contains("HairParent", StringComparison.OrdinalIgnoreCase))
            return;

        UTexture2D? diffTex = null;
        UTexture2D? fxTex = null;
        UTexture2D? thinFilmTex = null;
        FLinearColor? thinMaskCh = null;
        FLinearColor? silkMaskCh = null;
        FLinearColor? silkEdgeTint = null;
        FLinearColor? advEmMaskCh = null;
        FLinearColor? reactiveColor = null;
        float? thinIntensity = null;
        float? silkBrightness = null;
        float? clothIntensity = null;
        float? clothRoughness = null;

        UMaterialInterface? cur = leafMic;
        for (var d = 0; d < 6 && cur is UMaterialInstanceConstant mic; d++)
        {
            foreach (var tp in mic.TextureParameterValues)
            {
                var n = tp.Name ?? string.Empty;
                if (diffTex is null && (n.Equals("Diffuse", StringComparison.OrdinalIgnoreCase)
                                        || n.Equals("BaseColor", StringComparison.OrdinalIgnoreCase)))
                    diffTex = tp.ParameterValue?.Load<UTexture2D>();
                else if (fxTex is null && n.Equals("TechArtMask", StringComparison.OrdinalIgnoreCase))
                    fxTex = tp.ParameterValue?.Load<UTexture2D>();
                else if (thinFilmTex is null && n.Equals("Thin Film Texture", StringComparison.OrdinalIgnoreCase))
                    thinFilmTex = tp.ParameterValue?.Load<UTexture2D>();
            }
            foreach (var vp in mic.VectorParameterValues)
            {
                if (vp.ParameterValue is not { } vc) continue;
                var n = vp.Name ?? string.Empty;
                if (thinMaskCh is null && n.Equals("ThinFilmMaskChannel", StringComparison.OrdinalIgnoreCase))
                    thinMaskCh = vc;
                else if (silkMaskCh is null && n.Equals("SilkMaskChannel", StringComparison.OrdinalIgnoreCase))
                    silkMaskCh = vc;
                else if (silkEdgeTint is null && n.Equals("SilkEdgeTint", StringComparison.OrdinalIgnoreCase))
                    silkEdgeTint = vc;
                else if (advEmMaskCh is null && n.Equals("AdvancedEmissiveMaskChannel", StringComparison.OrdinalIgnoreCase))
                    advEmMaskCh = vc;
                else if (reactiveColor is null && n.Equals("ReactiveColor", StringComparison.OrdinalIgnoreCase))
                    reactiveColor = vc;
            }
            foreach (var sp in mic.ScalarParameterValues)
            {
                var n = sp.Name ?? string.Empty;
                if (thinIntensity is null && n.Equals("ThinFilmIntensity", StringComparison.OrdinalIgnoreCase))
                    thinIntensity = sp.ParameterValue;
                else if (silkBrightness is null && n.Equals("SilkBaseColorBrightness", StringComparison.OrdinalIgnoreCase))
                    silkBrightness = sp.ParameterValue;
                else if (clothIntensity is null && n.Equals("ClothShaderIntensity", StringComparison.OrdinalIgnoreCase))
                    clothIntensity = sp.ParameterValue;
                else if (clothRoughness is null && n.Equals("ClothRoughness", StringComparison.OrdinalIgnoreCase))
                    clothRoughness = sp.ParameterValue;
            }

            if (mic.Parent?.ResolvedObject is not null && MaterialCache.TryLoadParentCached(mic.Parent.ResolvedObject, out var nextParent) && nextParent is UMaterialInterface nextMi)
                cur = nextMi;
            else
                break;
        }

        if (diffTex is null || fxTex is null) return;
        var hasThinFilm = thinFilmTex is not null && thinMaskCh.HasValue && (thinIntensity ?? 0f) > 0.05f;
        var hasSilk = silkMaskCh.HasValue && silkEdgeTint.HasValue;
        var hasReactiveEmissive = advEmMaskCh.HasValue && reactiveColor.HasValue
                                  && (reactiveColor.Value.R > 0.2f || reactiveColor.Value.G > 0.2f || reactiveColor.Value.B > 0.2f);
        if (!hasThinFilm && !hasSilk)
            return;

        var tfCh = thinMaskCh ?? new FLinearColor(0f, 0f, 0f, 0f);
        var skCh = silkMaskCh ?? new FLinearColor(0f, 0f, 0f, 0f);
        var emCh = advEmMaskCh ?? new FLinearColor(0f, 0f, 0f, 0f);
        var skTint = silkEdgeTint ?? new FLinearColor(1f, 1f, 1f, 1f);
        var tfInt = Math.Clamp(thinIntensity ?? 0f, 0f, 2.5f);
        var skBright = Math.Clamp(silkBrightness ?? 1f, 0.25f, 2.0f);

        var key = $"char_tf|{diffTex.GetPathName()}|{fxTex.GetPathName()}|{thinFilmTex?.Name}|{tfInt:F2}|{skTint.R:F2},{skTint.G:F2},{skTint.B:F2}";
        var bakedDiff = TextureCache.GetOrCreateSynthetic(key, () =>
            BakeCharacterThinFilmDiffuse(diffTex, fxTex, thinFilmTex, tfCh, tfInt, skCh, skTint, skBright));
        if (bakedDiff is not null)
        {
            Diffuse[0] = bakedDiff;
            DiffuseTexName = $"{diffTex.Name}_SilkThinFilm";
            BaseColorTint = Vector3.One;
            // Avoid stamping default 0.08 car-paint ClearCoat lacquer across entire matte cloth/legging bodies (e.g. Redway Ruby):
            // Math.Min(0.08, 0.34) kept 0.08! Only keep subtle satin sheen when ThinFilm is present on non-matte cloth.
            var isMatteCloth = (clothIntensity ?? 0f) >= 0.85f && (clothRoughness ?? 0.8f) >= 0.65f;
            if (hasThinFilm && !isMatteCloth)
            {
                ClearCoatWeight = Math.Clamp(Math.Max(ClearCoatWeight, tfInt * 0.09f), 0f, 0.14f);
                ClearCoatRoughness = Math.Max(ClearCoatRoughness, 0.44f);
            }
            else if (isMatteCloth)
            {
                ClearCoatWeight = 0f;
                ClearCoatRoughness = Math.Max(ClearCoatRoughness, 0.52f);
            }
            else if (ClearCoatWeight > 0f && ClearCoatRoughness < 0.38f)
            {
                ClearCoatWeight = Math.Min(ClearCoatWeight, 0.08f);
                ClearCoatRoughness = Math.Max(ClearCoatRoughness, 0.52f);
            }
        }

        // NOTE: Do NOT unconditionally bind MF_CharacterParent_2023 AdvancedEmissiveMaskChannel + ReactiveColor as Emissive:
        // FX channels also mask skin/reactive tights (e.g. T_MistTycoonLife_Body_FX.G covers 15% of the UV including bare thighs,
        // lighting them neon pink in the default non-reactive lobby state). Keep Emissive strictly from real material Emissive textures!
        _ = hasReactiveEmissive;
        _ = emCh;
        _ = reactiveColor;
    }

    private static Texture2D? BakeCharacterThinFilmDiffuse(
        UTexture2D diffTex,
        UTexture2D fxTex,
        UTexture2D? thinFilmTex,
        FLinearColor tfCh,
        float tfInt,
        FLinearColor skCh,
        FLinearColor skTint,
        float skBright)
    {
        try
        {
            const int dim = 1024;
            var dDec = diffTex.Decode(dim, SharedExportOptions.Default);
            var fDec = fxTex.Decode(dim, SharedExportOptions.Default);
            var gDec = thinFilmTex?.Decode(256, SharedExportOptions.Default);
            if (dDec is null || fDec is null || dDec.Width <= 0 || fDec.Width <= 0)
                return null;

            var dw = dDec.Width;
            var dh = dDec.Height;
            var fw = fDec.Width;
            var fh = fDec.Height;
            var gw = gDec?.Width ?? 0;
            var gh = gDec?.Height ?? 0;
            var outBytes = new byte[dw * dh * 4];
            var tfStrength = Math.Clamp(tfInt * 0.62f, 0f, 0.90f);
            var edgeR = MathF.Pow(Math.Clamp(skTint.R, 0.01f, 1f), 1f / 2.2f);
            var edgeG = MathF.Pow(Math.Clamp(skTint.G, 0.01f, 1f), 1f / 2.2f);
            var edgeB = MathF.Pow(Math.Clamp(skTint.B, 0.01f, 1f), 1f / 2.2f);

            for (var y = 0; y < dh; y++)
            {
                var fy = (y * fh) / dh;
                for (var x = 0; x < dw; x++)
                {
                    var fxX = (x * fw) / dw;
                    var di = (y * dw + x) * 4;
                    var fi = (fy * fw + fxX) * 4;

                    var r = dDec.Data[di] / 255f;
                    var g = dDec.Data[di + 1] / 255f;
                    var b = dDec.Data[di + 2] / 255f;

                    var fxR = fDec.Data[fi] / 255f;
                    var fxG = fDec.Data[fi + 1] / 255f;
                    var fxB = fDec.Data[fi + 2] / 255f;

                    var tfMask = Math.Clamp(fxR * tfCh.R + fxG * tfCh.G + fxB * tfCh.B, 0f, 1f);
                    var skMask = Math.Clamp(fxR * skCh.R + fxG * skCh.G + fxB * skCh.B, 0f, 1f);

                    if (tfMask > 0.02f && gDec is not null && gw > 0 && gh > 0)
                    {
                        var luma = Math.Clamp(r * 0.2126f + g * 0.7152f + b * 0.0722f, 0f, 1f);
                        // Sample iridescent gradient texture preserving fabric shading folds (luma modulates brightness!)
                        var gu = Math.Clamp(0.22f + luma * 0.72f, 0f, 0.99f);
                        var gx = (int)(gu * gw);
                        var gi = ((gh / 2) * gw + gx) * 4;
                        var tr = gDec.Data[gi] / 255f;
                        var tg = gDec.Data[gi + 1] / 255f;
                        var tb = gDec.Data[gi + 2] / 255f;

                        // Fold detail factor derived from local luminance relative to mid grey satin (clean pearl-pink highlights)
                        var fold = Math.Clamp(0.86f + luma * 0.92f, 0.62f, 1.24f);
                        var mixW = tfMask * tfStrength;
                        r = Math.Clamp(r * (1f - mixW) + tr * fold * mixW, 0f, 1f);
                        g = Math.Clamp(g * (1f - mixW) + tg * fold * mixW, 0f, 1f);
                        b = Math.Clamp(b * (1f - mixW) + tb * fold * mixW, 0f, 1f);
                    }
                    if (skMask > 0.02f)
                    {
                        var sm = skMask * 0.22f;
                        r = Math.Clamp((r * (1f - sm) + edgeR * sm) * (0.94f + 0.06f * skBright), 0f, 1f);
                        g = Math.Clamp((g * (1f - sm) + edgeG * sm) * (0.94f + 0.06f * skBright), 0f, 1f);
                        b = Math.Clamp((b * (1f - sm) + edgeB * sm) * (0.94f + 0.06f * skBright), 0f, 1f);
                    }

                    outBytes[di] = (byte)Math.Clamp(r * 255f, 0f, 255f);
                    outBytes[di + 1] = (byte)Math.Clamp(g * 255f, 0f, 255f);
                    outBytes[di + 2] = (byte)Math.Clamp(b * 255f, 0f, 255f);
                    outBytes[di + 3] = dDec.Data[di + 3];
                }
            }
            var tex = new Texture2D(dw, dh, outBytes);
            tex.Generate();
            Log.Information("[CHAR_THINFILM] Baked '{D}' + '{G}' ({W}x{H}) tfInt={I:F2}", diffTex.Name, thinFilmTex?.Name ?? "none", dw, dh, tfInt);
            return tex;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[CHAR_THINFILM] Failed baking {D}", diffTex.Name);
            return null;
        }
    }

    private static Texture2D? BakeChannelMaskGrayscale(UTexture2D fxTex, FLinearColor ch)
    {
        try
        {
            const int dim = 1024;
            var fDec = fxTex.Decode(dim, SharedExportOptions.Default);
            if (fDec is null || fDec.Width <= 0) return null;
            var w = fDec.Width;
            var h = fDec.Height;
            var outBytes = new byte[w * h * 4];
            var nz = 0;
            var maxRaw = 0f;
            for (var i = 0; i < w * h; i++)
            {
                var p = i * 4;
                var m = Math.Clamp((fDec.Data[p] * ch.R + fDec.Data[p + 1] * ch.G + fDec.Data[p + 2] * ch.B) / 255f, 0f, 1f);
                if (m > maxRaw) maxRaw = m;
                if (m > 0.08f) nz++;
                // Encode as sRGB because shader.frag applies pow(emTex, 2.2) when sampling emissive0!
                var srgb = MathF.Pow(m, 1f / 2.2f);
                var b = (byte)Math.Clamp(srgb * 255f, 0f, 255f);
                outBytes[p] = b;
                outBytes[p + 1] = b;
                outBytes[p + 2] = b;
                outBytes[p + 3] = 255;
            }
            Log.Information("[CHAR_THINFILM_MASK] '{T}' ({W}x{H}) max={Max:F2} nzPct={Nz:F2}%",
                fxTex.Name, w, h, maxRaw, nz * 100f / Math.Max(1, w * h));
            var tex = new Texture2D(w, h, outBytes);
            tex.Generate();
            return tex;
        }
        catch { return null; }
    }
}
