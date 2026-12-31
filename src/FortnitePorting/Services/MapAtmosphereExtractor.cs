using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using FortnitePorting.Models.Map;
using FortnitePorting.Rendering.Core;
using OpenTK.Mathematics;
using Serilog;

namespace FortnitePorting.Services;

/// <summary>
/// Data-driven extractor of UE5 atmosphere actors (TODM, DirectionalLight, SkyLight, SkyAtmosphere,
/// ExponentialHeightFog, LocalFogVolume, VolumetricCloud, PostProcessVolume) directly from game .uasset packages.
/// </summary>
public static class MapAtmosphereExtractor
{
    private readonly record struct CandidateVolume(LocalFogVolumeData Data, float ExtinctionScore);

    public static async Task<MapAtmosphereProfile> ExtractAsync(MapInfo? mapInfo)
    {
        var profile = MapAtmosphereProfile.CreateDefault();
        var provider = UEParse.Provider;
        if (mapInfo is null || string.IsNullOrWhiteSpace(mapInfo.MapPath) || provider is null)
            return profile;

        var sw = Stopwatch.StartNew();
        var sources = new List<string>(8);
        var volumes = new List<CandidateVolume>();
        var visitedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool foundDirLight = false;
        bool foundExpFog = false;
        bool foundSkyAtm = false;
        bool foundSkyLight = false;
        bool foundCloud = false;
        bool foundPostProcess = false;

        void InspectExport(UObject obj)
        {
            var et = obj.ExportType;
            var name = obj.Name;
            if (string.IsNullOrEmpty(et)) return;

            if (et.Contains("LocalFogVolume", StringComparison.OrdinalIgnoreCase))
            {
                if (TryExtractLocalFogVolume(obj, out var data, out var score))
                {
                    volumes.Add(new CandidateVolume(data, score));
                    if (!sources.Contains("LocalFogVolume")) sources.Add("LocalFogVolume");
                }
            }
            else if (et.Contains("ExponentialHeightFogComponent", StringComparison.OrdinalIgnoreCase)
                     || (et.Contains("ExponentialHeightFog", StringComparison.OrdinalIgnoreCase) && obj.Properties.Any(p => p.Name.Text.Contains("FogDensity", StringComparison.OrdinalIgnoreCase))))
            {
                if (TryApplyExponentialHeightFog(obj, profile))
                {
                    foundExpFog = true;
                    if (!sources.Contains("ExponentialHeightFog")) sources.Add("ExponentialHeightFog");
                }
            }
            else if (et.Contains("DirectionalLightComponent", StringComparison.OrdinalIgnoreCase)
                     || (et.Contains("DirectionalLight", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Default__", StringComparison.OrdinalIgnoreCase)))
            {
                if (TryApplyDirectionalLight(obj, profile))
                {
                    foundDirLight = true;
                    if (!sources.Contains("DirectionalLight")) sources.Add("DirectionalLight");
                }
            }
            else if (et.Contains("SkyAtmosphereComponent", StringComparison.OrdinalIgnoreCase))
            {
                if (TryApplySkyAtmosphere(obj, profile))
                {
                    foundSkyAtm = true;
                    if (!sources.Contains("SkyAtmosphere")) sources.Add("SkyAtmosphere");
                }
            }
            else if (et.Contains("SkyLightComponent", StringComparison.OrdinalIgnoreCase))
            {
                if (TryApplySkyLight(obj, profile))
                {
                    foundSkyLight = true;
                    if (!sources.Contains("SkyLight")) sources.Add("SkyLight");
                }
            }
            else if (et.Contains("VolumetricCloudComponent", StringComparison.OrdinalIgnoreCase))
            {
                foundCloud = true;
                profile.HasVolumetricCloudsAsset = true;
                profile.CloudCoverage = 1.15f;
                if (!sources.Contains("VolumetricCloud")) sources.Add("VolumetricCloud");
            }
            else if (et.Contains("DaySequenceActor", StringComparison.OrdinalIgnoreCase)
                     || name.StartsWith("Default__DSA_", StringComparison.OrdinalIgnoreCase))
            {
                if (TryApplyDaySequenceActor(obj, profile))
                {
                    if (!sources.Contains("DaySequence")) sources.Add("DaySequence");
                }
            }
            else if (et.Contains("PostProcess", StringComparison.OrdinalIgnoreCase))
            {
                if (TryCheckPostProcessToon(obj, profile))
                {
                    foundPostProcess = true;
                    if (!sources.Contains("PostProcess(Toon)")) sources.Add("PostProcess(Toon)");
                }
            }
        }

        async Task ScanPackageAsync(string? pkgPath)
        {
            if (string.IsNullOrWhiteSpace(pkgPath)) return;
            var clean = pkgPath.Split('.')[0];
            if (!visitedPackages.Add(clean)) return;

            try
            {
                var pkg = await provider.LoadPackageAsync(clean);
                foreach (var exp in pkg.GetExports())
                {
                    try { InspectExport(exp); }
                    catch (Exception ex) { Log.Debug("[ATMOSPHERE] Skipped export '{Export}' in '{Pkg}': {Msg}", exp.Name, clean, ex.Message); }
                }
            }
            catch (Exception ex)
            {
                Log.Debug("[ATMOSPHERE] Package scan skipped for '{Pkg}': {Msg}", clean, ex.Message);
            }
        }

        try
        {
            var worldObj = await provider.SafeLoadPackageObjectAsync<UWorld>(mapInfo.MapPath.Split('.')[0]);
            if (worldObj is null)
                return profile;

            visitedPackages.Add(mapInfo.MapPath.Split('.')[0]);

            // 1. Scan PersistentLevel exports directly
            var pLevel = worldObj.PersistentLevel.Load<ULevel>();
            if (pLevel is not null)
            {
                foreach (var exp in pLevel.Owner?.GetExports() ?? [])
                {
                    try { InspectExport(exp); } catch { }
                }
            }

            // 2. Scan StreamingLevels matching lighting/TODM/sky/fog/vista (limit 6)
            var subLevelPaths = new List<string>();
            if (worldObj.StreamingLevels is { Length: > 0 } streamingLevels)
            {
                foreach (var slIdx in streamingLevels)
                {
                    var sl = slIdx?.Load();
                    var wa = sl?.GetOrDefault<FSoftObjectPath>("WorldAsset").AssetPathName.Text;
                    if (string.IsNullOrEmpty(wa)) continue;
                    if (wa.Contains("TODM", StringComparison.OrdinalIgnoreCase)
                        || wa.Contains("TimeOfDay", StringComparison.OrdinalIgnoreCase)
                        || wa.Contains("Lighting", StringComparison.OrdinalIgnoreCase)
                        || wa.Contains("Atmosphere", StringComparison.OrdinalIgnoreCase)
                        || wa.Contains("Fog", StringComparison.OrdinalIgnoreCase)
                        || wa.Contains("Sky", StringComparison.OrdinalIgnoreCase)
                        || wa.Contains("Vista", StringComparison.OrdinalIgnoreCase))
                    {
                        subLevelPaths.Add(wa);
                        if (subLevelPaths.Count >= 6) break;
                    }
                }
            }

            // 3. Scan NonSpatiallyLoaded (AlwaysLoaded) cells from RuntimeHash (limit 8)
            var alwaysLoadedPaths = new List<string>();
            if (pLevel?.GetOrDefault<UObject>("WorldSettings")?.GetOrDefault<UObject>("WorldPartition")?.GetOrDefault<UObject>("RuntimeHash") is { } rh)
            {
                foreach (var sd in rh.GetOrDefault("RuntimeStreamingData", Array.Empty<FStructFallback>()))
                {
                    foreach (var cellIdx in sd.GetOrDefault("NonSpatiallyLoadedCells", Array.Empty<FPackageIndex>()))
                    {
                        var gridCell = cellIdx?.Load();
                        var wa = gridCell?.GetOrDefault<UObject?>("LevelStreaming")?.GetOrDefault<FSoftObjectPath>("WorldAsset").AssetPathName.Text;
                        if (!string.IsNullOrEmpty(wa))
                        {
                            alwaysLoadedPaths.Add(wa);
                            if (alwaysLoadedPaths.Count >= 8) break;
                        }
                    }
                    if (alwaysLoadedPaths.Count >= 8) break;
                }
            }

            foreach (var p in subLevelPaths.Concat(alwaysLoadedPaths))
                await ScanPackageAsync(p);

            // 4. Inspect DaySequence / TODM references from WorldSettings (UE5 Ch5–Ch8 uses WorldTimeOfDayManager = DSA_*)
            if (pLevel?.GetOrDefault<UObject>("WorldSettings") is { } ws)
            {
                foreach (var todmProp in new[] { "WorldTimeOfDayManager", "TimeOfDayManager", "BaseTimeOfDayManager", "DefaultTimeOfDayManager", "CurrentTimeOfDayManager" })
                {
                    var soft = ws.GetOrDefault<FSoftObjectPath>(todmProp).AssetPathName.Text;
                    if (!string.IsNullOrEmpty(soft))
                    {
                        await ScanPackageAsync(soft);
                        if (!sources.Contains("TODM")) sources.Add("TODM");
                    }
                    else if (ws.GetOrDefault<FPackageIndex?>(todmProp)?.ResolvedObject?.GetPathName() is { Length: > 0 } idxPath)
                    {
                        await ScanPackageAsync(idxPath);
                        if (!sources.Contains("TODM")) sources.Add("TODM");
                    }
                }
            }

            if (!foundExpFog || !foundSkyAtm)
            {
                var mapPrefix = mapInfo.Name.Split('_', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? mapInfo.Name;
                var mapWorldName = Path.GetFileNameWithoutExtension(mapInfo.MapPath);
                var todmCandidates = provider.Files.Keys
                    .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                && (k.Contains(mapPrefix, StringComparison.OrdinalIgnoreCase) || k.Contains(mapWorldName, StringComparison.OrdinalIgnoreCase))
                                && (k.Contains("TODM", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("TimeOfDay", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("MapLighting", StringComparison.OrdinalIgnoreCase)))
                    .Take(3)
                    .ToList();

                foreach (var tf in todmCandidates)
                {
                    await ScanPackageAsync(tf[..^7]);
                    if (!sources.Contains("TODM_BP")) sources.Add("TODM_BP");
                }
            }

            if (volumes.Count > 0)
            {
                var skySunLight = Vector3.Clamp(profile.SkyHorizonColor * 1.15f + profile.SunColor * 0.25f, new Vector3(0.55f), new Vector3(1.15f));
                var selected = volumes
                    .Where(v => v.ExtinctionScore > 0.0001f)
                    .OrderByDescending(v => v.Data.RadiusMeters)
                    .Take(MapAtmosphereProfile.MaxLocalFogVolumes)
                    .Select(v =>
                    {
                        var lit = Vector3.Lerp(v.Data.ColorLinear * skySunLight, profile.FogInscatteringColor, 0.48f);
                        var safeColor = SanitizeSrgbTint(lit, minLum: 0.56f, maxComp: 0.98f);
                        return v.Data with { ColorLinear = safeColor };
                    })
                    .ToList();
                profile.LocalFogVolumes.AddRange(selected);
            }

            profile.HasExtractedData = foundDirLight || foundExpFog || foundSkyAtm || foundSkyLight || foundCloud || foundPostProcess || profile.LocalFogVolumes.Count > 0;
            profile.SourceSummary = sources.Count > 0
                ? $"{string.Join(", ", sources)} ({sw.ElapsedMilliseconds}ms)"
                : $"Default ({sw.ElapsedMilliseconds}ms)";

            Log.Information("[ATMOSPHERE] {Map}: Extracted={Has} Sun=({SX:0.00},{SY:0.00},{SZ:0.00}) FogDens={FD:0.00000} Falloff={FF:0.000} Start={FS:0.0}m LFV={LfvCount} Sources=[{Src}]",
                mapInfo.Name,
                profile.HasExtractedData,
                profile.SunDirection.X, profile.SunDirection.Y, profile.SunDirection.Z,
                profile.FogDensity,
                profile.FogHeightFalloff,
                profile.FogStartDistanceMeters,
                profile.LocalFogVolumes.Count,
                profile.SourceSummary);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[ATMOSPHERE] Extraction failed for '{Map}', using defaults", mapInfo.Name);
        }

        return profile;
    }

    private static bool TryExtractLocalFogVolume(UObject obj, out LocalFogVolumeData data, out float score)
    {
        data = default;
        score = 0f;

        var loc = ReadWorldLocationCm(obj);
        if (loc is null) return false;

        var scale = ReadWorldScale(obj) ?? new Vector3(1f);
        var maxScale = MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
        var explicitRadius = obj.GetOrDefault("FogRadius", 0f) * 0.01f;
        var radiusMeters = explicitRadius > 1f
            ? Math.Clamp(explicitRadius, 8f, 900f)
            : Math.Clamp(maxScale * 2.5f, 12f, 800f);

        // UE5 default ALocalFogVolume scale of 500 (=5m radius*scale?) -> wait: UE unit sphere radius is 500cm (=5m) in UE5.4+!
        // Let's check: ALFv TransformScale * 5m = radius in meters when RelativeScale3D is authored cleanly around 1..100
        if (explicitRadius <= 1f && maxScale > 10f && maxScale < 500f)
            radiusMeters = Math.Clamp(maxScale * 1.5f, 12f, 800f);

        var radialExt = Math.Clamp(obj.GetOrDefault("RadialFogExtinction", 0.02f), 0f, 0.35f);
        var heightExt = Math.Clamp(obj.GetOrDefault("HeightFogExtinction", 0f), 0f, 0.35f);
        var heightFalloff = Math.Clamp(obj.GetOrDefault("HeightFogFalloff", 0.25f), 0.01f, 8f);
        var heightOffset = Math.Clamp(obj.GetOrDefault("HeightFogOffset", 0f), -2f, 2f);
        var startDist = Math.Clamp(obj.GetOrDefault("FogStartDistance", 0f) * 0.01f, 0f, 500f);

        var col = ReadColorProperty(obj, "FogAlbedo")
                  ?? ReadColorProperty(obj, "FogEmissive")
                  ?? new Vector3(0.76f, 0.85f, 0.94f);
        col = new Vector3(Math.Clamp(col.X, 0.08f, 1.15f), Math.Clamp(col.Y, 0.08f, 1.15f), Math.Clamp(col.Z, 0.08f, 1.15f));

        // UE cm (X, Y, Z) -> Viewer meters (X, Z, Y)
        var posMeters = new Vector3(loc.Value.X * 0.01f, loc.Value.Z * 0.01f, loc.Value.Y * 0.01f);
        score = radialExt + heightExt;
        data = new LocalFogVolumeData(posMeters, radiusMeters, col, radialExt, heightExt, heightFalloff, heightOffset, startDist);
        return true;
    }

    private static bool TryApplyExponentialHeightFog(UObject obj, MapAtmosphereProfile profile)
    {
        var any = false;
        if (obj.TryGetValue(out float rawDens, "FogDensity"))
        {
            profile.FogDensity = Math.Clamp(rawDens * 0.020f, 0.00008f, 0.0018f);
            any = true;
        }
        if (obj.TryGetValue(out float rawFalloff, "FogHeightFalloff"))
        {
            profile.FogHeightFalloff = Math.Clamp(rawFalloff * 0.10f, 0.008f, 0.065f);
            any = true;
        }
        if (obj.TryGetValue(out float startCm, "StartDistance"))
        {
            profile.FogStartDistanceMeters = Math.Clamp(startCm * 0.01f, 15f, 450f);
            any = true;
        }
        if (obj.TryGetValue(out float cutoffCm, "FogCutoffDistance") && cutoffCm > 100f)
        {
            profile.FogCutoffDistanceMeters = Math.Clamp(cutoffCm * 0.01f, 300f, 12000f);
            any = true;
        }
        if (obj.TryGetValue(out float maxOp, "FogMaxOpacity"))
        {
            profile.FogMaxOpacity = Math.Clamp(maxOp, 0.12f, 0.75f);
            any = true;
        }

        if (ReadWorldLocationCm(obj) is { } fogLoc)
            profile.FogHeightMeters = Math.Clamp(fogLoc.Z * 0.01f, -200f, 500f);

        var inscatterCol = ReadColorProperty(obj, "FogInscatteringLuminance")
                           ?? ReadColorProperty(obj, "FogInscatteringColor");
        if (inscatterCol is { } ic)
        {
            profile.FogInscatteringColor = SanitizeSrgbTint(ic, minLum: 0.35f, maxComp: 0.96f);
            any = true;
        }

        var dirCol = ReadColorProperty(obj, "DirectionalInscatteringColor");
        if (dirCol is { } dc)
        {
            profile.DirectionalInscatteringColor = SanitizeSrgbTint(dc, minLum: 0.35f, maxComp: 1.05f);
            any = true;
        }
        if (obj.TryGetValue(out float dirExp, "DirectionalInscatteringExponent"))
            profile.DirectionalInscatteringExponent = Math.Clamp(dirExp, 2f, 32f);
        if (obj.TryGetValue(out float dirStartCm, "DirectionalInscatteringStartDistance"))
            profile.DirectionalInscatteringStartDistance = Math.Clamp(dirStartCm * 0.01f, 30f, 800f);

        if (obj.TryGetValue(out FStructFallback secondFog, "SecondFogData"))
        {
            var sdDens = secondFog.GetOrDefault("FogDensity", 0f);
            if (sdDens > 0.00001f)
            {
                profile.SecondFogDensity = Math.Clamp(sdDens * 0.015f, 0f, 0.0010f);
                profile.SecondFogHeightFalloff = Math.Clamp(secondFog.GetOrDefault("FogHeightFalloff", 0.2f) * 0.10f, 0.008f, 0.065f);
                profile.SecondFogHeightMeters = profile.FogHeightMeters + secondFog.GetOrDefault("FogHeightOffset", 0f) * 0.01f;
                any = true;
            }
        }

        return any;
    }

    private static bool TryApplyDirectionalLight(UObject obj, MapAtmosphereProfile profile)
    {
        var any = false;
        if (obj.TryGetValue(out FVector dirVec, "LightDirection"))
        {
            // DaySequenceActor stores LightDirection in UE Z-up space
            var sunFromDir = new Vector3(-dirVec.X, -dirVec.Z, -dirVec.Y);
            if (sunFromDir.LengthSquared > 0.001f)
            {
                profile.SunDirection = Vector3.Normalize(sunFromDir);
                any = true;
            }
        }
        if (!any)
        {
            var rot = ReadWorldRotation(obj);
            if (rot is { } r)
            {
                var pitchRad = r.Pitch * (MathF.PI / 180f);
                var yawRad = r.Yaw * (MathF.PI / 180f);
                var cp = MathF.Cos(pitchRad);
                var fwdUe = new Vector3(cp * MathF.Cos(yawRad), cp * MathF.Sin(yawRad), MathF.Sin(pitchRad));
                // Light shines along fwdUe, so vector TO the sun is -fwdUe -> convert UE (X,Y,Z) to Viewer (X,Z,Y)
                var sun = new Vector3(-fwdUe.X, -fwdUe.Z, -fwdUe.Y);
                if (sun.LengthSquared > 0.001f)
                {
                    profile.SunDirection = Vector3.Normalize(sun);
                    any = true;
                }
            }
        }

        if (ReadColorProperty(obj, "LightColor") is { } lc)
        {
            profile.SunColor = SanitizeSrgbTint(lc, minLum: 0.70f, maxComp: 1.05f);
            any = true;
        }
        return any;
    }

    private static bool TryApplyDaySequenceActor(UObject obj, MapAtmosphereProfile profile)
    {
        var any = false;
        if (obj.TryGetValue(out FVector lightDir, "LightDirection"))
        {
            var sun = new Vector3(-lightDir.X, MathF.Abs(lightDir.Z) > 0.05f ? MathF.Abs(lightDir.Z) : 0.72f, -lightDir.Y);
            if (sun.LengthSquared > 0.001f)
            {
                profile.SunDirection = Vector3.Normalize(sun);
                any = true;
            }
        }
        if (obj.TryGetValue(out FStructFallback initTod, "InitialTimeOfDay"))
        {
            var hh = initTod.GetOrDefault("Hours", 12);
            var mm = initTod.GetOrDefault("Minutes", 30);
            var hrs = hh + mm / 60f;
            if (hrs is >= 0f and <= 24f)
            {
                profile.InitialMapTimeOfDayHours = hrs;
                profile.TimeOfDayHours = hrs;
                any = true;
            }
        }
        if (obj.TryGetValue(out bool hasVolClouds, "HasVolumetricClouds"))
            profile.HasVolumetricCloudsAsset = hasVolClouds;
        return any;
    }

    private static bool TryApplySkyAtmosphere(UObject obj, MapAtmosphereProfile profile)
    {
        var any = false;
        if (ReadColorProperty(obj, "RayleighScattering") is { } rayleigh)
        {
            var maxC = MathF.Max(rayleigh.X, MathF.Max(rayleigh.Y, rayleigh.Z));
            if (maxC > 1e-5f)
            {
                var norm = rayleigh / maxC;
                // Blend default vivid zenith sky with extracted Rayleigh scatter ratio so blue/pink/alien skies retain realism
                profile.SkyZenithColor = Vector3.Clamp(
                    Vector3.Lerp(new Vector3(0.15f, 0.45f, 0.90f), norm * 0.88f, 0.38f),
                    new Vector3(0.08f), new Vector3(0.95f));
                profile.SkyHorizonColor = Vector3.Clamp(
                    Vector3.Lerp(new Vector3(0.68f, 0.85f, 0.99f), (norm * 0.55f + new Vector3(0.45f)), 0.30f),
                    new Vector3(0.30f), new Vector3(1.0f));
                any = true;
            }
        }
        return any;
    }

    private static bool TryApplySkyLight(UObject obj, MapAtmosphereProfile profile)
    {
        var any = false;
        if (ReadColorProperty(obj, "LightColor") is { } sc)
        {
            profile.SkyZenithColor = Vector3.Clamp(Vector3.Lerp(profile.SkyZenithColor, SanitizeSrgbTint(sc, 0.40f, 0.98f), 0.35f), new Vector3(0.08f), new Vector3(0.98f));
            any = true;
        }
        if (ReadColorProperty(obj, "LowerHemisphereColor") is { } gc)
        {
            profile.GroundAmbientColor = Vector3.Clamp(SanitizeSrgbTint(gc, 0.08f, 0.35f), new Vector3(0.06f), new Vector3(0.35f));
            any = true;
        }
        return any;
    }

    private static bool TryCheckPostProcessToon(UObject obj, MapAtmosphereProfile profile)
    {
        if (!obj.TryGetValue(out FStructFallback settings, "Settings"))
            return false;
        if (settings.TryGetValue(out FStructFallback weighted, "WeightedBlendables")
            && weighted.TryGetValue(out FStructFallback[] array, "Array"))
        {
            foreach (var item in array)
            {
                var objRef = item.GetOrDefault<FPackageIndex?>("Object")?.ResolvedObject?.Name.Text ?? string.Empty;
                if (objRef.Contains("Toon", StringComparison.OrdinalIgnoreCase)
                    || objRef.Contains("Cel", StringComparison.OrdinalIgnoreCase)
                    || objRef.Contains("Outline", StringComparison.OrdinalIgnoreCase))
                {
                    profile.IsToonMap = true;
                    return true;
                }
            }
        }
        return false;
    }

    private static Vector3 SanitizeSrgbTint(Vector3 linearOrSrgb, float minLum, float maxComp)
    {
        var maxV = MathF.Max(linearOrSrgb.X, MathF.Max(linearOrSrgb.Y, linearOrSrgb.Z));
        var c = maxV > 1.35f ? linearOrSrgb / maxV : linearOrSrgb;
        c = Vector3.Clamp(c, Vector3.Zero, new Vector3(maxComp));
        var lum = 0.299f * c.X + 0.587f * c.Y + 0.114f * c.Z;
        if (lum < minLum && lum > 1e-4f)
            c = Vector3.Clamp(c * (minLum / lum), Vector3.Zero, new Vector3(maxComp));
        else if (lum <= 1e-4f)
            c = new Vector3(minLum);
        return c;
    }

    private static FVector? ReadWorldLocationCm(UObject obj)
    {
        if (obj.TryGetValue(out FVector loc, "RelativeLocation"))
            return loc;
        if (obj.TryGetValue(out FPackageIndex? root, "RootComponent") && root?.Load() is { } rootComp)
        {
            if (rootComp.TryGetValue(out FVector rLoc, "RelativeLocation"))
                return rLoc;
        }
        if (obj.Outer?.Load() is { } outer && !ReferenceEquals(outer, obj))
        {
            if (outer.TryGetValue(out FVector oLoc, "RelativeLocation"))
                return oLoc;
            if (outer.TryGetValue(out FPackageIndex? oRoot, "RootComponent") && oRoot?.Load() is { } oRootComp && oRootComp.TryGetValue(out FVector orLoc, "RelativeLocation"))
                return orLoc;
        }
        return null;
    }

    private static Vector3? ReadWorldScale(UObject obj)
    {
        if (obj.TryGetValue(out FVector s, "RelativeScale3D"))
            return new Vector3(s.X, s.Y, s.Z);
        if (obj.Outer?.Load() is { } outer && outer.TryGetValue(out FPackageIndex? oRoot, "RootComponent") && oRoot?.Load() is { } rc && rc.TryGetValue(out FVector rs, "RelativeScale3D"))
            return new Vector3(rs.X, rs.Y, rs.Z);
        return null;
    }

    private static FRotator? ReadWorldRotation(UObject obj)
    {
        if (obj.TryGetValue(out FRotator rot, "RelativeRotation"))
            return rot;
        if (obj.TryGetValue(out FPackageIndex? root, "RootComponent") && root?.Load() is { } rc && rc.TryGetValue(out FRotator rRot, "RelativeRotation"))
            return rRot;
        return null;
    }

    private static Vector3? ReadColorProperty(UObject obj, string propName)
    {
        if (obj.TryGetValue(out FLinearColor lc, propName))
            return new Vector3(
                MathF.Pow(Math.Clamp(lc.R, 0f, 4f), 1f / 2.2f),
                MathF.Pow(Math.Clamp(lc.G, 0f, 4f), 1f / 2.2f),
                MathF.Pow(Math.Clamp(lc.B, 0f, 4f), 1f / 2.2f));
        if (obj.TryGetValue(out FColor col, propName))
            return new Vector3(col.R / 255f, col.G / 255f, col.B / 255f);
        return null;
    }
}
