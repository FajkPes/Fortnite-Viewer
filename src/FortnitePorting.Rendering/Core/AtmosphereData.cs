namespace FortnitePorting.Rendering.Core;

public enum ETimeOfDayPreset
{
    MapDefault = 0,
    Dawn = 1,
    Day = 2,
    LateAfternoon = 3,
    Sunset = 4,
    Dusk = 5,
    Night = 6,
    Custom = 7
}

public enum EWeatherPreset
{
    Clear = 0,
    PartlyCloudy = 1,
    Overcast = 2,
    Foggy = 3,
    RainStorm = 4
}

public enum EAtmosphereQuality
{
    Performance = 0,
    Volumetric = 1
}

public readonly record struct LocalFogVolumeData(
    Vector3 PositionMeters,
    float RadiusMeters,
    Vector3 ColorLinear,
    float RadialExtinction,
    float HeightExtinction,
    float HeightFalloff,
    float HeightOffset,
    float StartDistance);

public sealed class MapAtmosphereProfile
{
    public const int MaxLocalFogVolumes = 16;

    // Default tuned to Chapter 8 (DSA_BR_Ch8S1) crisp midday reference
    public Vector3 SunDirection { get; set; } = Vector3.Normalize(new Vector3(0.45f, 0.78f, -0.43f));
    public Vector3 MoonDirection { get; set; } = Vector3.Normalize(new Vector3(-0.45f, 0.58f, 0.68f));
    public Vector3 SunColor { get; set; } = new(1.00f, 0.96f, 0.89f);
    public float SunIntensity { get; set; } = 1.0f;

    public Vector3 SkyZenithColor { get; set; } = new(0.11f, 0.42f, 0.92f);
    public Vector3 SkyHorizonColor { get; set; } = new(0.56f, 0.80f, 0.99f);
    public float SkyAmbientIntensity { get; set; } = 1.0f;
    public Vector3 GroundAmbientColor { get; set; } = new(0.14f, 0.13f, 0.11f);

    public float FogDensity { get; set; } = 0.00024f;
    public float FogHeightFalloff { get; set; } = 0.018f;
    public float FogHeightMeters { get; set; } = 18.0f;
    public float FogStartDistanceMeters { get; set; } = 95.0f;
    public float FogCutoffDistanceMeters { get; set; } = 0.0f;
    public float FogMaxOpacity { get; set; } = 0.56f;

    public float SecondFogDensity { get; set; } = 0.00018f;
    public float SecondFogHeightFalloff { get; set; } = 0.042f;
    public float SecondFogHeightMeters { get; set; } = 12.0f;

    public Vector3 FogInscatteringColor { get; set; } = new(0.52f, 0.74f, 0.97f);
    public Vector3 DirectionalInscatteringColor { get; set; } = new(1.00f, 0.90f, 0.72f);
    public float DirectionalInscatteringExponent { get; set; } = 12.0f;
    public float DirectionalInscatteringStartDistance { get; set; } = 130.0f;

    public float CloudCoverage { get; set; } = 1.0f;
    public float FogHeightMistStrength { get; set; } = 0.42f;
    public float NightFactor { get; set; }
    public float Wetness { get; set; }
    public float RainStrength { get; set; }
    public float SunBloomBoost { get; set; }
    public float TimeOfDayHours { get; set; } = 12.5f;
    public float InitialMapTimeOfDayHours { get; set; } = 12.5f;
    public bool HasVolumetricCloudsAsset { get; set; }
    public bool IsToonMap { get; set; }
    public bool HasExtractedData { get; set; }
    public string SourceSummary { get; set; } = "Default";

    public List<LocalFogVolumeData> LocalFogVolumes { get; } = [];

    public void CopyFrom(MapAtmosphereProfile src)
    {
        SunDirection = src.SunDirection;
        MoonDirection = src.MoonDirection;
        SunColor = src.SunColor;
        SunIntensity = src.SunIntensity;
        SkyZenithColor = src.SkyZenithColor;
        SkyHorizonColor = src.SkyHorizonColor;
        SkyAmbientIntensity = src.SkyAmbientIntensity;
        GroundAmbientColor = src.GroundAmbientColor;
        FogDensity = src.FogDensity;
        FogHeightFalloff = src.FogHeightFalloff;
        FogHeightMeters = src.FogHeightMeters;
        FogStartDistanceMeters = src.FogStartDistanceMeters;
        FogCutoffDistanceMeters = src.FogCutoffDistanceMeters;
        FogMaxOpacity = src.FogMaxOpacity;
        SecondFogDensity = src.SecondFogDensity;
        SecondFogHeightFalloff = src.SecondFogHeightFalloff;
        SecondFogHeightMeters = src.SecondFogHeightMeters;
        FogInscatteringColor = src.FogInscatteringColor;
        DirectionalInscatteringColor = src.DirectionalInscatteringColor;
        DirectionalInscatteringExponent = src.DirectionalInscatteringExponent;
        DirectionalInscatteringStartDistance = src.DirectionalInscatteringStartDistance;
        CloudCoverage = src.CloudCoverage;
        FogHeightMistStrength = src.FogHeightMistStrength;
        NightFactor = src.NightFactor;
        Wetness = src.Wetness;
        RainStrength = src.RainStrength;
        SunBloomBoost = src.SunBloomBoost;
        TimeOfDayHours = src.TimeOfDayHours;
        InitialMapTimeOfDayHours = src.InitialMapTimeOfDayHours;
        HasVolumetricCloudsAsset = src.HasVolumetricCloudsAsset;
        IsToonMap = src.IsToonMap;
        HasExtractedData = src.HasExtractedData;
        SourceSummary = src.SourceSummary;

        LocalFogVolumes.Clear();
        LocalFogVolumes.AddRange(src.LocalFogVolumes);
    }

    public static MapAtmosphereProfile CreateDefault() => new();
}
