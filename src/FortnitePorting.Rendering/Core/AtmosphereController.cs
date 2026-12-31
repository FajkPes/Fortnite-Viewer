namespace FortnitePorting.Rendering.Core;

/// <summary>
/// Single-source-of-truth Time-of-Day, Sun Azimuth, Weather, and Fog evaluator.
/// Zero heap allocations per frame: fills a reusable target MapAtmosphereProfile in place.
/// Keyframes are anchored to Chapter 8 DSA_BR_Ch8S1 values and verified in-game references.
/// </summary>
public static class AtmosphereController
{
    private readonly record struct TodKeyframe(
        float Hour,
        Vector3 SunColor,
        float SunIntensity,
        Vector3 SkyZenith,
        Vector3 SkyHorizon,
        float SkyAmbient,
        Vector3 GroundAmbient,
        Vector3 FogInscatter,
        Vector3 DirInscatter,
        float FogDensity,
        float FogMaxOpacity,
        float CloudCoverage,
        float MistStrength,
        float NightFactor,
        float SunBloomBoost);

    // Anchored to DSA_BR_Ch8S1 DayPhaseInfo (2.8, 7.0, 18.5, 21.8), RayleighScattering Lin(0.075, 0.315, 1.0),
    // FogInscatteringLuminance Lin(0.146, 0.263, 0.490), and DirectionalInscatteringLuminance Lin(0.451, 0.344, 0.182).
    private static readonly TodKeyframe[] Keyframes =
    [
        // 00:00 — Deep royal-blue night (Battle Bus night ref)
        new(0.00f,  new(0.50f, 0.66f, 0.98f), 0.44f, new(0.03f,  0.075f, 0.28f), new(0.10f, 0.22f, 0.54f), 0.52f, new(0.045f, 0.065f, 0.14f), new(0.08f, 0.19f, 0.48f), new(0.30f, 0.46f, 0.84f), 0.00034f, 0.68f, 0.95f, 0.62f, 1.00f, 0.12f),
        // 02:48 — Pre-dawn deep blue
        new(2.80f,  new(0.52f, 0.68f, 0.98f), 0.46f, new(0.035f, 0.09f,  0.32f), new(0.12f, 0.25f, 0.58f), 0.54f, new(0.05f,  0.07f,  0.15f), new(0.10f, 0.22f, 0.52f), new(0.34f, 0.48f, 0.86f), 0.00036f, 0.70f, 1.00f, 0.68f, 0.96f, 0.14f),
        // 05:15 — Blue dusk / early dawn glow
        new(5.25f,  new(0.78f, 0.66f, 0.94f), 0.58f, new(0.10f,  0.19f,  0.54f), new(0.50f, 0.44f, 0.74f), 0.68f, new(0.09f,  0.09f,  0.16f), new(0.46f, 0.44f, 0.70f), new(0.95f, 0.64f, 0.56f), 0.00036f, 0.66f, 1.05f, 0.72f, 0.62f, 0.28f),
        // 06:45 — Pink-lavender sunrise morning over cloud sea
        new(6.75f,  new(1.00f, 0.82f, 0.76f), 0.92f, new(0.24f,  0.34f,  0.70f), new(0.94f, 0.68f, 0.78f), 0.94f, new(0.15f,  0.12f,  0.15f), new(0.86f, 0.68f, 0.80f), new(1.00f, 0.78f, 0.60f), 0.00030f, 0.60f, 1.05f, 0.68f, 0.18f, 0.45f),
        // 09:30 — Fresh bright morning (meadow/beach refs)
        new(9.50f,  new(1.00f, 0.96f, 0.90f), 1.04f, new(0.10f,  0.42f,  0.94f), new(0.56f, 0.80f, 0.99f), 1.04f, new(0.15f,  0.14f,  0.11f), new(0.54f, 0.76f, 0.97f), new(1.00f, 0.92f, 0.76f), 0.00024f, 0.54f, 1.00f, 0.40f, 0.00f, 0.10f),
        // 12:30 — Crisp vivid Fortnite midday (default reference)
        new(12.50f, new(1.00f, 0.97f, 0.91f), 1.08f, new(0.08f,  0.39f,  0.93f), new(0.52f, 0.78f, 0.99f), 1.06f, new(0.16f,  0.15f,  0.11f), new(0.50f, 0.74f, 0.96f), new(1.00f, 0.93f, 0.78f), 0.00022f, 0.50f, 0.95f, 0.36f, 0.00f, 0.06f),
        // 16:00 — Warm afternoon
        new(16.00f, new(1.00f, 0.92f, 0.80f), 1.04f, new(0.12f,  0.38f,  0.88f), new(0.62f, 0.76f, 0.95f), 1.00f, new(0.16f,  0.13f,  0.10f), new(0.62f, 0.74f, 0.90f), new(1.00f, 0.84f, 0.62f), 0.00025f, 0.54f, 1.00f, 0.42f, 0.00f, 0.16f),
        // 17:30 — Late afternoon purple-gold clouds & road
        new(17.50f, new(1.00f, 0.82f, 0.68f), 0.96f, new(0.24f,  0.30f,  0.68f), new(0.86f, 0.64f, 0.74f), 0.96f, new(0.16f,  0.12f,  0.14f), new(0.76f, 0.60f, 0.74f), new(1.00f, 0.72f, 0.46f), 0.00029f, 0.58f, 1.08f, 0.58f, 0.10f, 0.38f),
        // 19:00 — Golden Hour / pink-orange Sunset behind Mega Wall
        new(19.00f, new(1.00f, 0.68f, 0.48f), 0.92f, new(0.28f,  0.24f,  0.58f), new(0.98f, 0.60f, 0.50f), 0.92f, new(0.16f,  0.11f,  0.13f), new(0.88f, 0.58f, 0.60f), new(1.00f, 0.64f, 0.36f), 0.00033f, 0.64f, 1.10f, 0.70f, 0.30f, 0.65f),
        // 20:30 — Dusk / twilight lavender-blue transition
        new(20.50f, new(0.76f, 0.58f, 0.88f), 0.58f, new(0.09f,  0.16f,  0.46f), new(0.44f, 0.34f, 0.66f), 0.66f, new(0.08f,  0.08f,  0.16f), new(0.36f, 0.34f, 0.60f), new(0.86f, 0.52f, 0.58f), 0.00036f, 0.68f, 1.02f, 0.66f, 0.70f, 0.25f),
        // 22:00 — Night onset
        new(22.00f, new(0.50f, 0.66f, 0.98f), 0.46f, new(0.035f, 0.085f, 0.30f), new(0.11f, 0.23f, 0.56f), 0.52f, new(0.045f, 0.065f, 0.14f), new(0.09f, 0.20f, 0.49f), new(0.32f, 0.46f, 0.84f), 0.00035f, 0.68f, 0.96f, 0.62f, 0.96f, 0.14f),
        // 24:00 — Wrap to 00:00
        new(24.00f, new(0.50f, 0.66f, 0.98f), 0.44f, new(0.03f,  0.075f, 0.28f), new(0.10f, 0.22f, 0.54f), 0.52f, new(0.045f, 0.065f, 0.14f), new(0.08f, 0.19f, 0.48f), new(0.30f, 0.46f, 0.84f), 0.00034f, 0.68f, 0.95f, 0.62f, 1.00f, 0.12f),
    ];

    public static float PresetToHours(ETimeOfDayPreset preset, float mapInitialHours = 12.5f) => preset switch
    {
        ETimeOfDayPreset.MapDefault => Math.Clamp(mapInitialHours, 0f, 24f),
        ETimeOfDayPreset.Dawn => 6.75f,
        ETimeOfDayPreset.Day => 12.50f,
        ETimeOfDayPreset.LateAfternoon => 17.50f,
        ETimeOfDayPreset.Sunset => 19.00f,
        ETimeOfDayPreset.Dusk => 20.50f,
        ETimeOfDayPreset.Night => 0.00f,
        _ => 12.50f
    };

    public static string FormatHours(float hours)
    {
        var hWrap = WrapHours(hours);
        var hh = (int)MathF.Floor(hWrap);
        var mm = (int)MathF.Round((hWrap - hh) * 60f);
        if (mm >= 60) { mm = 0; hh = (hh + 1) % 24; }
        return $"{hh:00}:{mm:00}";
    }

    public static float WrapHours(float hours)
    {
        var h = hours % 24f;
        return h < 0f ? h + 24f : h;
    }

    public static Vector3 GetFogColorPreset(int presetIndex) => presetIndex switch
    {
        1 => new(0.50f, 0.74f, 0.96f), // Cool Blue
        2 => new(0.96f, 0.66f, 0.52f), // Golden Peach
        3 => new(0.76f, 0.60f, 0.80f), // Lavender Dusk
        4 => new(0.09f, 0.20f, 0.46f), // Midnight Blue
        5 => new(0.84f, 0.88f, 0.94f), // Dense White Mist
        _ => new(0.52f, 0.74f, 0.97f)
    };

    public static void Evaluate(
        MapAtmosphereProfile mapBase,
        RenderSettings settings,
        MapAtmosphereProfile target)
    {
        target.CopyFrom(mapBase);

        var useMapExact = settings.TimeOfDayPreset == ETimeOfDayPreset.MapDefault;
        var hours = useMapExact
            ? WrapHours(mapBase.InitialMapTimeOfDayHours)
            : WrapHours(settings.TimeOfDayHours);
        target.TimeOfDayHours = hours;

        // Compute orbital sun & moon directions from time-of-day + user azimuth offset
        var azRad = (settings.SunAzimuthDeg + 35f) * (MathF.PI / 180f);
        var dayPhase = (hours - 6.0f) / 12.0f; // 0 = sunrise (6:00), 0.5 = solar noon (12:00), 1 = sunset (18:00)
        var elevAngle = MathF.Sin(dayPhase * MathF.PI); // +1 noon, 0 horizon, -1 midnight
        var sunY = elevAngle * 0.86f;
        var horizArc = MathF.Sqrt(MathF.Max(1f - sunY * sunY, 0.0001f));
        var arcSide = MathF.Cos(dayPhase * MathF.PI);
        var east = new Vector3(MathF.Cos(azRad), 0f, MathF.Sin(azRad));
        var north = new Vector3(-MathF.Sin(azRad), 0f, MathF.Cos(azRad));
        var sunDir = Vector3.Normalize(east * (arcSide * horizArc * 0.92f) + north * (horizArc * 0.39f) + new Vector3(0f, sunY, 0f));
        var moonDir = Vector3.Normalize(new Vector3(-sunDir.X, MathF.Max(-sunDir.Y, 0.25f), -sunDir.Z));

        // Sample continuous keyframe curve
        var kf = SampleKeyframes(hours);

        if (useMapExact && mapBase.HasExtractedData)
        {
            // Keep extracted map sun direction rotated only by user azimuth delta (if adjusted)
            var baseSun = mapBase.SunDirection.LengthSquared > 0.001f
                ? Vector3.Normalize(mapBase.SunDirection)
                : sunDir;
            if (MathF.Abs(settings.SunAzimuthDeg) > 0.5f)
            {
                var dAz = settings.SunAzimuthDeg * (MathF.PI / 180f);
                var c = MathF.Cos(dAz);
                var s = MathF.Sin(dAz);
                baseSun = Vector3.Normalize(new Vector3(baseSun.X * c - baseSun.Z * s, baseSun.Y, baseSun.X * s + baseSun.Z * c));
            }
            target.SunDirection = baseSun;
            target.MoonDirection = Vector3.Normalize(new Vector3(-baseSun.X, MathF.Max(-baseSun.Y, 0.35f), -baseSun.Z));
            target.NightFactor = Math.Clamp((0.12f - baseSun.Y) / 0.28f, 0f, 1f);
            // Blend extracted map tint with curve brightness so MapDefault remains faithful and vibrant
            target.SunColor = Vector3.Lerp(kf.SunColor, mapBase.SunColor, 0.55f);
            target.SunIntensity = kf.SunIntensity;
            target.SkyZenithColor = Vector3.Lerp(kf.SkyZenith, mapBase.SkyZenithColor, 0.65f);
            target.SkyHorizonColor = Vector3.Lerp(kf.SkyHorizon, mapBase.SkyHorizonColor, 0.65f);
            target.SkyAmbientIntensity = kf.SkyAmbient;
            target.GroundAmbientColor = Vector3.Lerp(kf.GroundAmbient, mapBase.GroundAmbientColor, 0.45f);
            target.FogInscatteringColor = Vector3.Lerp(kf.FogInscatter, mapBase.FogInscatteringColor, 0.65f);
            target.DirectionalInscatteringColor = Vector3.Lerp(kf.DirInscatter, mapBase.DirectionalInscatteringColor, 0.55f);
            target.FogDensity = mapBase.FogDensity > 0.00001f ? mapBase.FogDensity : kf.FogDensity;
            target.FogMaxOpacity = Math.Clamp(mapBase.FogMaxOpacity, 0.25f, 0.85f);
            target.CloudCoverage = kf.CloudCoverage;
            target.FogHeightMistStrength = kf.MistStrength;
            target.SunBloomBoost = kf.SunBloomBoost;
        }
        else
        {
            // Keep lighting direction above horizon slightly for clean twilight/night moon shadows
            var activeLightDir = sunDir.Y >= -0.06f ? Vector3.Normalize(new Vector3(sunDir.X, MathF.Max(sunDir.Y, 0.14f), sunDir.Z)) : moonDir;
            target.SunDirection = kf.NightFactor > 0.72f ? moonDir : (sunDir.Y < 0.14f ? activeLightDir : sunDir);
            target.MoonDirection = moonDir;
            // Store true geometric sun elevation in sunDir? Keep active shadow direction above horizon while NightFactor drives sky/disk.
            target.SunColor = kf.SunColor;
            target.SunIntensity = kf.SunIntensity;
            target.SkyZenithColor = kf.SkyZenith;
            target.SkyHorizonColor = kf.SkyHorizon;
            target.SkyAmbientIntensity = kf.SkyAmbient;
            target.GroundAmbientColor = kf.GroundAmbient;
            target.FogInscatteringColor = kf.FogInscatter;
            target.DirectionalInscatteringColor = kf.DirInscatter;
            target.FogDensity = kf.FogDensity;
            target.FogMaxOpacity = kf.FogMaxOpacity;
            target.CloudCoverage = kf.CloudCoverage;
            target.FogHeightMistStrength = kf.MistStrength;
            target.NightFactor = kf.NightFactor;
            target.SunBloomBoost = kf.SunBloomBoost;
        }

        // Apply Weather Preset multipliers (zero allocations, purely data-driven)
        var cloudMult = 1.0f;
        var fogMult = 1.0f;
        var mistAdd = 0.0f;
        var sunMult = 1.0f;
        var desatSky = 0.0f;
        var wetness = 0.0f;
        var rainStrength = 0.0f;
        switch (settings.WeatherPreset)
        {
            case EWeatherPreset.Clear:
                cloudMult = 0.35f;
                fogMult = 0.65f;
                mistAdd = -0.10f;
                sunMult = 1.06f;
                break;
            case EWeatherPreset.PartlyCloudy:
                cloudMult = 1.00f;
                fogMult = 1.00f;
                break;
            case EWeatherPreset.Overcast:
                cloudMult = 1.85f;
                fogMult = 1.45f;
                mistAdd = 0.18f;
                sunMult = 0.62f;
                desatSky = 0.48f;
                target.FogMaxOpacity = MathF.Min(0.84f, target.FogMaxOpacity + 0.14f);
                break;
            case EWeatherPreset.Foggy:
                cloudMult = 1.55f;
                fogMult = 3.10f;
                mistAdd = 0.42f;
                sunMult = 0.72f;
                desatSky = 0.38f;
                target.FogStartDistanceMeters = MathF.Min(target.FogStartDistanceMeters, 28f);
                target.FogMaxOpacity = 0.88f;
                break;
            case EWeatherPreset.RainStorm:
                cloudMult = 2.15f;
                fogMult = 2.25f;
                mistAdd = 0.30f;
                sunMult = 0.44f;
                desatSky = 0.62f;
                wetness = 0.88f;
                rainStrength = 1.0f;
                target.FogStartDistanceMeters = MathF.Min(target.FogStartDistanceMeters, 42f);
                target.FogMaxOpacity = 0.84f;
                break;
        }

        if (desatSky > 0.001f)
        {
            var coolSlate = new Vector3(0.42f, 0.48f, 0.56f) * Math.Clamp(1.0f - target.NightFactor * 0.72f, 0.22f, 1.0f);
            target.SkyZenithColor = Vector3.Lerp(target.SkyZenithColor, coolSlate * 0.80f, desatSky);
            target.SkyHorizonColor = Vector3.Lerp(target.SkyHorizonColor, coolSlate * 1.18f, desatSky);
            target.FogInscatteringColor = Vector3.Lerp(target.FogInscatteringColor, coolSlate * 1.12f, desatSky * 0.85f);
            target.DirectionalInscatteringColor = Vector3.Lerp(target.DirectionalInscatteringColor, coolSlate * 1.08f, desatSky * 0.75f);
        }

        if (settings.FogColorPreset > 0)
        {
            var overrideCol = GetFogColorPreset(settings.FogColorPreset);
            target.FogInscatteringColor = overrideCol;
            target.SkyHorizonColor = Vector3.Lerp(target.SkyHorizonColor, overrideCol, 0.35f);
        }

        target.SunIntensity *= sunMult;
        target.CloudCoverage = Math.Clamp(target.CloudCoverage * cloudMult, 0.05f, 3.0f);
        target.FogDensity *= fogMult;
        target.FogHeightMistStrength = Math.Clamp((target.FogHeightMistStrength + mistAdd) * settings.FogHeightMistScale, 0f, 2.6f);
        target.FogStartDistanceMeters = Math.Max(0f, target.FogStartDistanceMeters + Math.Clamp(settings.FogStartDistOffset, 0f, 600f));
        target.FogMaxOpacity = Math.Clamp(settings.FogMaxOpacity, 0.05f, 0.95f);
        target.Wetness = wetness;
        target.RainStrength = rainStrength;
    }

    private static TodKeyframe SampleKeyframes(float hours)
    {
        var h = WrapHours(hours);
        for (var i = 0; i < Keyframes.Length - 1; i++)
        {
            var a = Keyframes[i];
            var b = Keyframes[i + 1];
            if (h >= a.Hour && h <= b.Hour)
            {
                var span = MathF.Max(b.Hour - a.Hour, 0.0001f);
                var t = (h - a.Hour) / span;
                // Smoothstep easing prevents harsh linear slope kinks at dawn/sunset transitions
                t = t * t * (3f - 2f * t);
                return new TodKeyframe(
                    h,
                    Vector3.Lerp(a.SunColor, b.SunColor, t),
                    a.SunIntensity + (b.SunIntensity - a.SunIntensity) * t,
                    Vector3.Lerp(a.SkyZenith, b.SkyZenith, t),
                    Vector3.Lerp(a.SkyHorizon, b.SkyHorizon, t),
                    a.SkyAmbient + (b.SkyAmbient - a.SkyAmbient) * t,
                    Vector3.Lerp(a.GroundAmbient, b.GroundAmbient, t),
                    Vector3.Lerp(a.FogInscatter, b.FogInscatter, t),
                    Vector3.Lerp(a.DirInscatter, b.DirInscatter, t),
                    a.FogDensity + (b.FogDensity - a.FogDensity) * t,
                    a.FogMaxOpacity + (b.FogMaxOpacity - a.FogMaxOpacity) * t,
                    a.CloudCoverage + (b.CloudCoverage - a.CloudCoverage) * t,
                    a.MistStrength + (b.MistStrength - a.MistStrength) * t,
                    a.NightFactor + (b.NightFactor - a.NightFactor) * t,
                    a.SunBloomBoost + (b.SunBloomBoost - a.SunBloomBoost) * t);
            }
        }
        return Keyframes[5];
    }
}
