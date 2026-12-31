using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Textures;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Rendering.Extensions;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using Serilog;

namespace FortnitePorting.Rendering.Systems;

/// <summary>
/// Universal data-driven extractor for UE5 .umap and Blueprint environment actors:
/// PostProcessVolume (exposure, bloom, vignette, color grading, filmic curve, LUT path),
/// ExponentialHeightFog, Directional/Sky/Point/Spot/Rect lights, and Camera/CineCamera actors.
/// </summary>
public static class SceneEnvironmentLoader
{
    public sealed record ExtractedLight(
        string Name,
        string Kind,
        Vector3 PositionGl,
        Vector3 ForwardGl,
        Vector3 LinearColor,
        float Intensity,
        float RangeMeters,
        float OuterConeDeg);

    public sealed record ExtractedCamera(
        string Name,
        Vector3 PositionGl,
        Vector3 ForwardGl,
        float VerticalFovDeg);

    public sealed class ExtractedSceneEnvironment
    {
        public string SourceName { get; init; } = string.Empty;

        // PostProcessVolume
        public bool HasPostProcess { get; set; }
        public float AutoExposureBias { get; set; }
        public float BloomIntensity { get; set; } = 0.28f;
        public float BloomThreshold { get; set; } = 0.90f;
        public float VignetteIntensity { get; set; } = 0.22f;
        public float WhiteTempK { get; set; } = 6500f;
        public float FilmSlope { get; set; } = 0.88f;
        public float FilmToe { get; set; } = 0.55f;
        public float FilmShoulder { get; set; } = 0.26f;
        public float FilmWhiteClip { get; set; } = 0.04f;
        public Vector3 ColorSaturation { get; set; } = Vector3.One;
        public Vector3 ColorContrast { get; set; } = Vector3.One;
        public Vector3 ColorGamma { get; set; } = Vector3.One;
        public Vector3 ColorGain { get; set; } = Vector3.One;
        public Vector3 ColorOffset { get; set; } = Vector3.Zero;
        public string? ColorGradingLutPath { get; set; }
        public float ColorGradingIntensity { get; set; } = 1.0f;
        public string? AmbientCubemapPath { get; set; }
        public float AmbientCubemapIntensity { get; set; } = 1.0f;
        public string? SkyLightCubemapPath { get; set; }

        // ExponentialHeightFog
        public bool HasHeightFog { get; set; }
        public float FogDensity { get; set; } = 0.02f;
        public float FogHeightFalloff { get; set; } = 0.2f;
        public Vector3 FogInscatteringLinear { get; set; } = new(0.45f, 0.58f, 0.78f);

        public List<ExtractedLight> Lights { get; } = [];
        public List<ExtractedCamera> Cameras { get; } = [];
    }

    public static ExtractedSceneEnvironment Extract(IEnumerable<UObject> exports, string sourceName = "")
    {
        var env = new ExtractedSceneEnvironment { SourceName = sourceName };
        var bestPpvPriority = float.MinValue;
        var foundUnbound = false;

        foreach (var exp in exports)
        {
            var type = exp.ExportType ?? string.Empty;

            if (type.Contains("PostProcessVolume", StringComparison.OrdinalIgnoreCase)
                || type.Contains("PostProcessComponent", StringComparison.OrdinalIgnoreCase))
            {
                var isUnbound = exp.GetOrDefault("bUnbound", false);
                var priority = exp.GetOrDefault("Priority", 0f);
                if (foundUnbound && !isUnbound) continue;
                if (env.HasPostProcess && isUnbound == foundUnbound && priority < bestPpvPriority) continue;

                if (exp.TryGetValue(out FStructFallback settings, "Settings"))
                {
                    env.HasPostProcess = true;
                    foundUnbound |= isUnbound;
                    bestPpvPriority = priority;
                    ApplyPostProcessStruct(env, settings);
                }
                continue;
            }

            if (type.Contains("ExponentialHeightFogComponent", StringComparison.OrdinalIgnoreCase))
            {
                env.HasHeightFog = true;
                env.FogDensity = Math.Clamp(exp.GetOrDefault("FogDensity", env.FogDensity), 0f, 1.0f);
                env.FogHeightFalloff = Math.Clamp(exp.GetOrDefault("FogHeightFalloff", env.FogHeightFalloff), 0.001f, 2.0f);
                if (exp.TryGetValue(out FLinearColor fogCol, "FogInscatteringLuminance")
                    || exp.TryGetValue(out fogCol, "FogInscatteringColor"))
                {
                    env.FogInscatteringLinear = new Vector3(
                        Math.Clamp(fogCol.R, 0f, 4f),
                        Math.Clamp(fogCol.G, 0f, 4f),
                        Math.Clamp(fogCol.B, 0f, 4f));
                }
                continue;
            }

            if (type.Contains("LightComponent", StringComparison.OrdinalIgnoreCase))
            {
                var kind = type.Contains("Directional", StringComparison.OrdinalIgnoreCase) ? "Directional"
                    : type.Contains("SkyLight", StringComparison.OrdinalIgnoreCase) ? "Sky"
                    : type.Contains("Spot", StringComparison.OrdinalIgnoreCase) ? "Spot"
                    : type.Contains("Rect", StringComparison.OrdinalIgnoreCase) ? "Rect"
                    : "Point";
                var relLoc = exp.GetOrDefault("RelativeLocation", FVector.ZeroVector).ToVector3() * 0.01f;
                var relRot = exp.GetOrDefault("RelativeRotation", FRotator.ZeroRotator);
                var fwd = RotatorToForwardGl(relRot);
                var intensity = exp.GetOrDefault("Intensity", 1f);
                var rangeMeters = Math.Clamp(exp.GetOrDefault("AttenuationRadius", 1000f) * 0.01f, 0.5f, 500f);
                var outerCone = exp.GetOrDefault("OuterConeAngle", 44f);
                var linCol = Vector3.One;
                if (exp.TryGetValue(out FColor c, "LightColor"))
                {
                    linCol = new Vector3(
                        MathF.Pow(c.R / 255f, 2.2f),
                        MathF.Pow(c.G / 255f, 2.2f),
                        MathF.Pow(c.B / 255f, 2.2f));
                }
                else if (exp.TryGetValue(out FLinearColor lc, "LightColor"))
                {
                    linCol = new Vector3(Math.Clamp(lc.R, 0f, 4f), Math.Clamp(lc.G, 0f, 4f), Math.Clamp(lc.B, 0f, 4f));
                }
                if (kind == "Sky" && env.SkyLightCubemapPath is null
                    && exp.TryGetValue(out FPackageIndex skyCubeRef, "Cubemap")
                    && skyCubeRef is { IsNull: false })
                {
                    env.SkyLightCubemapPath = skyCubeRef.ResolvedObject?.GetPathName();
                }
                env.Lights.Add(new ExtractedLight(exp.Name, kind, relLoc, fwd, linCol, intensity, rangeMeters, outerCone));
                continue;
            }

            if (type.Contains("CameraComponent", StringComparison.OrdinalIgnoreCase))
            {
                var relLoc = exp.GetOrDefault("RelativeLocation", FVector.ZeroVector).ToVector3() * 0.01f;
                var relRot = exp.GetOrDefault("RelativeRotation", FRotator.ZeroRotator);
                var fwd = RotatorToForwardGl(relRot);
                var fov = exp.GetOrDefault("FieldOfView", 0f);
                if (fov <= 1f && exp.TryGetValue(out float focal, "CurrentFocalLength") && focal > 1f)
                {
                    var sensorH = 13.365f;
                    if (exp.TryGetValue(out FStructFallback filmback, "Filmback"))
                        sensorH = Math.Max(filmback.GetOrDefault("SensorHeight", sensorH), 1f);
                    fov = MathHelper.RadiansToDegrees(2f * MathF.Atan(sensorH / (2f * focal)));
                }
                if (fov <= 1f) fov = 45f;
                env.Cameras.Add(new ExtractedCamera(exp.Name, relLoc, fwd, Math.Clamp(fov, 10f, 110f)));
            }
        }

        if (env.HasPostProcess || env.HasHeightFog || env.Lights.Count > 0 || env.Cameras.Count > 0)
        {
            Log.Information("[SCENE_ENV] '{Src}' PPV={HasPpv}(exp={Exp:0.00} bloom={Bloom:0.00} vig={Vig:0.00} lut={HasLut}) Fog={HasFog} Lights={Lights} Cams={Cams}",
                sourceName, env.HasPostProcess, env.AutoExposureBias, env.BloomIntensity, env.VignetteIntensity,
                !string.IsNullOrEmpty(env.ColorGradingLutPath), env.HasHeightFog, env.Lights.Count, env.Cameras.Count);
        }

        return env;
    }

    private static void ApplyPostProcessStruct(ExtractedSceneEnvironment env, FStructFallback s)
    {
        if (s.GetOrDefault("bOverride_AutoExposureBias", false))
            env.AutoExposureBias = Math.Clamp(s.GetOrDefault("AutoExposureBias", 0f), -4f, 4f);
        if (s.GetOrDefault("bOverride_BloomIntensity", false))
            env.BloomIntensity = Math.Clamp(s.GetOrDefault("BloomIntensity", env.BloomIntensity), 0f, 2.5f);
        if (s.GetOrDefault("bOverride_BloomThreshold", false))
            env.BloomThreshold = Math.Clamp(s.GetOrDefault("BloomThreshold", env.BloomThreshold), 0.1f, 4.0f);
        if (s.GetOrDefault("bOverride_VignetteIntensity", false))
            env.VignetteIntensity = Math.Clamp(s.GetOrDefault("VignetteIntensity", env.VignetteIntensity), 0f, 1.0f);
        if (s.GetOrDefault("bOverride_WhiteTemp", false))
            env.WhiteTempK = Math.Clamp(s.GetOrDefault("WhiteTemp", env.WhiteTempK), 2000f, 14000f);
        if (s.GetOrDefault("bOverride_FilmSlope", false))
            env.FilmSlope = Math.Clamp(s.GetOrDefault("FilmSlope", env.FilmSlope), 0.2f, 2.0f);
        if (s.GetOrDefault("bOverride_FilmToe", false))
            env.FilmToe = Math.Clamp(s.GetOrDefault("FilmToe", env.FilmToe), 0.0f, 1.5f);
        if (s.GetOrDefault("bOverride_FilmShoulder", false))
            env.FilmShoulder = Math.Clamp(s.GetOrDefault("FilmShoulder", env.FilmShoulder), 0.0f, 1.5f);
        if (s.GetOrDefault("bOverride_FilmWhiteClip", false))
            env.FilmWhiteClip = Math.Clamp(s.GetOrDefault("FilmWhiteClip", env.FilmWhiteClip), 0.0f, 0.5f);

        if (s.GetOrDefault("bOverride_ColorSaturation", false) && s.TryGetValue(out FVector4 sat, "ColorSaturation"))
            env.ColorSaturation = ClampVec3(sat, 0f, 2.5f);
        if (s.GetOrDefault("bOverride_ColorContrast", false) && s.TryGetValue(out FVector4 con, "ColorContrast"))
            env.ColorContrast = ClampVec3(con, 0.2f, 2.5f);
        if (s.GetOrDefault("bOverride_ColorGamma", false) && s.TryGetValue(out FVector4 gam, "ColorGamma"))
            env.ColorGamma = ClampVec3(gam, 0.25f, 2.5f);
        if (s.GetOrDefault("bOverride_ColorGain", false) && s.TryGetValue(out FVector4 gain, "ColorGain"))
            env.ColorGain = ClampVec3(gain, 0.2f, 2.5f);
        if (s.GetOrDefault("bOverride_ColorOffset", false) && s.TryGetValue(out FVector4 off, "ColorOffset"))
            env.ColorOffset = ClampVec3(off, -0.5f, 0.5f);

        if (s.GetOrDefault("bOverride_ColorGradingLUT", false) && s.TryGetValue(out FPackageIndex lutRef, "ColorGradingLUT"))
            env.ColorGradingLutPath = lutRef.ResolvedObject?.GetPathName();
        if (s.GetOrDefault("bOverride_ColorGradingIntensity", false))
            env.ColorGradingIntensity = Math.Clamp(s.GetOrDefault("ColorGradingIntensity", 1.0f), 0f, 1.0f);
        if (s.GetOrDefault("bOverride_AmbientCubemapTint", false) || s.GetOrDefault("bOverride_AmbientCubemapIntensity", false))
            env.AmbientCubemapIntensity = Math.Clamp(s.GetOrDefault("AmbientCubemapIntensity", 1.0f), 0.1f, 3.0f);
        if (s.TryGetValue(out FPackageIndex cubeRef, "AmbientCubemap") && cubeRef is { IsNull: false })
            env.AmbientCubemapPath = cubeRef.ResolvedObject?.GetPathName();
    }

    public const string DefaultEngineCubemapPath = "Engine/Content/MapTemplates/Sky/DaylightAmbientCubemap";
    private static string? _loadedCubePath;
    private static string? _failedCubePath;

    public static void ResetEnvCubeCache(bool disposeTexture = false)
    {
        if (disposeTexture && Scene.ActiveEnvPanoramaHandle > 0)
        {
            var h = Scene.ActiveEnvPanoramaHandle;
            Scene.ActiveEnvPanoramaHandle = 0;
            try { GL.DeleteTexture(h); }
            catch (Exception ex) { Log.Debug(ex, "[SCENE_ENV] EnvCube DeleteTexture skipped"); }
        }
        Scene.ActiveEnvPanoramaIntensity = 1.0f;
        _loadedCubePath = null;
        _failedCubePath = null;
    }

    /// <summary>
    /// Decodes a real UE5 UTextureCube into a mipmapped RGBA16F equirectangular panorama
    /// reusing CUE4Parse's CubemapConverter.ToPanorama (zero procedural guesswork).
    /// </summary>
    public static bool LoadEnvironmentCubemap(string? preferredCubePath = null, float intensity = 1.0f, bool fallbackToEngineDefault = false)
    {
        var candidate = !string.IsNullOrWhiteSpace(preferredCubePath)
            ? NormalizeLutAssetPath(preferredCubePath)
            : (fallbackToEngineDefault ? DefaultEngineCubemapPath : null);
        if (string.IsNullOrEmpty(candidate)) return false;
        if (Scene.ActiveEnvPanoramaHandle > 0 && string.Equals(_loadedCubePath, candidate, StringComparison.OrdinalIgnoreCase))
        {
            Scene.ActiveEnvPanoramaIntensity = Math.Clamp(intensity, 0.1f, 3.0f);
            return true;
        }
        if (string.Equals(_failedCubePath, candidate, StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var cubeObj = TextureCache.PackageCubeTextureLoader?.Invoke(candidate);
            if (cubeObj is null)
            {
                _failedCubePath = candidate;
                return false;
            }
            var rawCube = cubeObj.Decode(256, Shared.Options.SharedExportOptions.Default);
            if (rawCube is null || rawCube.Width <= 0 || rawCube.Height <= 0)
            {
                _failedCubePath = candidate;
                return false;
            }
            var pano = rawCube.ToPanorama();
            if (pano is null || pano.Width <= 0 || pano.Height <= 0 || pano.Data.Length < pano.Width * pano.Height * 16)
            {
                _failedCubePath = candidate;
                return false;
            }

            var handle = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2d, handle);
            GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba16f, pano.Width, pano.Height, 0,
                PixelFormat.Rgba, PixelType.Float, pano.Data);
            GL.GenerateMipmap(TextureTarget.Texture2d);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.BindTexture(TextureTarget.Texture2d, 0);
            Texture.ResetUnitBindCache();

            var prev = Scene.ActiveEnvPanoramaHandle;
            Scene.ActiveEnvPanoramaHandle = handle;
            Scene.ActiveEnvPanoramaIntensity = Math.Clamp(intensity, 0.1f, 3.0f);
            _loadedCubePath = candidate;
            _failedCubePath = null;
            if (prev > 0 && prev != handle)
                GL.DeleteTexture(prev);

            var shortName = candidate[(Math.Max(candidate.LastIndexOf('/'), candidate.LastIndexOf('\\')) + 1)..];
            Log.Information("[SCENE_ENV] Loaded UTextureCube HDR IBL '{Name}' ({W}x{H} Rgba16f, int={Int:0.00})",
                shortName, pano.Width, pano.Height, intensity);
            return true;
        }
        catch (Exception ex)
        {
            _failedCubePath = candidate;
            Log.Warning(ex, "[SCENE_ENV] Failed decoding UTextureCube '{Path}'", candidate);
            return false;
        }
    }

    public const string DefaultLobbyLutPath = "FortniteGame/Content/Environments/World/LUT/T_LUT_Vibrant02";
    private static string? _loadedLutPath;
    private static string? _failedLutPath;

    public static void ResetLutCache(bool disposeTexture = false)
    {
        if (disposeTexture && Scene.ActiveColorGradingLut is { } prevLut)
        {
            Scene.ActiveColorGradingLut = null;
            try { prevLut.Delete(); }
            catch (Exception ex) { Log.Debug(ex, "[SCENE_ENV] LUT Delete skipped"); }
        }
        _loadedLutPath = null;
        _failedLutPath = null;
    }

    /// <summary>
    /// Single-source-of-truth loader for any cooked UE5 256x16 horizontal strip Color Grading LUT.
    /// Avoids redundant reloads, disposes replaced GPU textures cleanly, and handles PF_B8G8R8A8 vs RGBA.
    /// </summary>
    public static bool LoadColorGradingLut(string? preferredLutPath = null, bool fallbackToDefaultLobbyLut = false)
    {
        var candidate = !string.IsNullOrWhiteSpace(preferredLutPath)
            ? NormalizeLutAssetPath(preferredLutPath)
            : (fallbackToDefaultLobbyLut ? DefaultLobbyLutPath : null);
        if (string.IsNullOrEmpty(candidate)) return false;
        if (Scene.ActiveColorGradingLut is not null && string.Equals(_loadedLutPath, candidate, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(_failedLutPath, candidate, StringComparison.OrdinalIgnoreCase))
        {
            if (fallbackToDefaultLobbyLut && !string.Equals(candidate, DefaultLobbyLutPath, StringComparison.OrdinalIgnoreCase))
                return LoadColorGradingLut(DefaultLobbyLutPath, fallbackToDefaultLobbyLut: false);
            return false;
        }

        try
        {
            var lutObj = TextureCache.PackageTextureLoader?.Invoke(candidate);
            if (lutObj is null)
            {
                _failedLutPath = candidate;
                if (fallbackToDefaultLobbyLut && !string.Equals(candidate, DefaultLobbyLutPath, StringComparison.OrdinalIgnoreCase))
                    return LoadColorGradingLut(DefaultLobbyLutPath, fallbackToDefaultLobbyLut: false);
                return false;
            }

            var dec = lutObj.Decode(256, Shared.Options.SharedExportOptions.Default);
            if (dec is null || dec.Width != 256 || dec.Height != 16 || dec.Data.Length < 256 * 16 * 4)
            {
                _failedLutPath = candidate;
                if (fallbackToDefaultLobbyLut && !string.Equals(candidate, DefaultLobbyLutPath, StringComparison.OrdinalIgnoreCase))
                    return LoadColorGradingLut(DefaultLobbyLutPath, fallbackToDefaultLobbyLut: false);
                return false;
            }

            var isBgra = dec.PixelFormat == global::CUE4Parse.UE4.Assets.Exports.Texture.EPixelFormat.PF_B8G8R8A8;
            var glPixFmt = isBgra ? PixelFormat.Bgra : PixelFormat.Rgba;
            var shortName = candidate[(Math.Max(candidate.LastIndexOf('/'), candidate.LastIndexOf('\\')) + 1)..];
            var lutTex = new Texture2D(
                256, 16, dec.Data,
                InternalFormat.Rgba8,
                glPixFmt,
                PixelType.UnsignedByte)
            {
                IsSrgb = false,
                AssetPath = candidate,
                DebugName = shortName
            };
            lutTex.Generate();
            GL.BindTexture(TextureTarget.Texture2d, lutTex.TextureHandle);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureBaseLevel, 0);
            GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMaxLevel, 0);
            GL.TexParameterf(TextureTarget.Texture2d, (TextureParameterName)0x84FE, 1.0f);
            GL.BindTexture(TextureTarget.Texture2d, 0);
            Texture.ResetUnitBindCache();

            var prev = Scene.ActiveColorGradingLut;
            Scene.ActiveColorGradingLut = lutTex;
            _loadedLutPath = candidate;
            _failedLutPath = null;
            if (prev is not null && !ReferenceEquals(prev, lutTex))
                prev.Delete();

            Log.Information("[SCENE_ENV] Loaded UE5 Color Grading LUT '{Name}' (256x16, src={SrcFmt}, dec={DecFmt}, bgra={IsBgra})",
                shortName, lutObj.Format, dec.PixelFormat, isBgra);
            return true;
        }
        catch (Exception ex)
        {
            _failedLutPath = candidate;
            Log.Warning(ex, "[SCENE_ENV] Failed loading ColorGradingLUT '{Path}'", candidate);
            if (fallbackToDefaultLobbyLut && !string.Equals(candidate, DefaultLobbyLutPath, StringComparison.OrdinalIgnoreCase))
                return LoadColorGradingLut(DefaultLobbyLutPath, fallbackToDefaultLobbyLut: false);
            return false;
        }
    }

    private static string NormalizeLutAssetPath(string rawPath)
    {
        var p = rawPath.Trim();
        var dot = p.IndexOf('.');
        if (dot > 0) p = p[..dot];
        return p;
    }

    public static void ApplyToRenderSettings(ExtractedSceneEnvironment? env, RenderSettings rs)
    {
        if (env is null) return;
        if (!rs.LegacyFog && env.HasHeightFog)
            rs.FogDensity = Math.Clamp(env.FogDensity * 0.25f, 0f, 0.05f);
    }

    private static Vector3 ClampVec3(FVector4 v, float min, float max) =>
        new(Math.Clamp(v.X, min, max), Math.Clamp(v.Y, min, max), Math.Clamp(v.Z, min, max));

    private static Vector3 RotatorToForwardGl(FRotator r)
    {
        var pitch = MathHelper.DegreesToRadians(r.Pitch);
        var yaw = MathHelper.DegreesToRadians(r.Yaw);
        var ueX = MathF.Cos(pitch) * MathF.Cos(yaw);
        var ueY = MathF.Cos(pitch) * MathF.Sin(yaw);
        var ueZ = MathF.Sin(pitch);
        var gl = new Vector3(ueX, ueZ, ueY);
        return gl.LengthSquared > 1e-6f ? Vector3.Normalize(gl) : -Vector3.UnitZ;
    }
}
