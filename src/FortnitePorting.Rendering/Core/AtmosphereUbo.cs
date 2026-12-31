namespace FortnitePorting.Rendering.Core;

/// <summary>
/// Single shared std140 UBO (binding = 4) pushing data-driven UE5 sun, sky, ExponentialHeightFog,
/// and up to 16 LocalFogVolume instances to all sky, world mesh, landscape, foliage, and water shaders.
/// Zero per-frame heap allocations.
/// </summary>
public static unsafe class AtmosphereUbo
{
    public const int BindingPoint = 4;
    private const int Vec4Slots = 63;
    private const int FloatCount = Vec4Slots * 4;
    private const int ByteSize = FloatCount * sizeof(float);

    private static readonly float[] _cpuBuffer = new float[FloatCount];
    private static readonly float[] _prevBuffer = new float[FloatCount];
    private static bool _hasUploaded;
    private static int _ubo;
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        if (_initialized) return;

        _ubo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.UniformBuffer, _ubo);
        GL.BufferData(BufferTarget.UniformBuffer, ByteSize, IntPtr.Zero, BufferUsage.DynamicDraw);
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
        GL.BindBufferBase(BufferTarget.UniformBuffer, BindingPoint, _ubo);
        _initialized = true;
    }

    private static void WriteVec4(int slot, float x, float y, float z, float w)
    {
        var idx = slot * 4;
        _cpuBuffer[idx] = x;
        _cpuBuffer[idx + 1] = y;
        _cpuBuffer[idx + 2] = z;
        _cpuBuffer[idx + 3] = w;
    }

    private static void WriteIVec4(int slot, int x, int y, int z, int w)
    {
        var idx = slot * 4;
        _cpuBuffer[idx] = BitConverter.Int32BitsToSingle(x);
        _cpuBuffer[idx + 1] = BitConverter.Int32BitsToSingle(y);
        _cpuBuffer[idx + 2] = BitConverter.Int32BitsToSingle(z);
        _cpuBuffer[idx + 3] = BitConverter.Int32BitsToSingle(w);
    }

    public static void Update(MapAtmosphereProfile? profile, RenderSettings settings)
    {
        EnsureInitialized();

        var p = profile ?? MapAtmosphereProfile.CreateDefault();
        var sunDir = !settings.IsWorldScene && ShadowMap.SunDirection.LengthSquared > 0.001f
            ? Vector3.Normalize(ShadowMap.SunDirection)
            : settings.IsWorldScene && p.SunDirection.LengthSquared > 0.001f
                ? Vector3.Normalize(p.SunDirection)
                : Vector3.Normalize(new Vector3(0.44f, 0.62f, 0.65f));
        var moonDir = p.MoonDirection.LengthSquared > 0.001f
            ? Vector3.Normalize(p.MoonDirection)
            : Vector3.Normalize(new Vector3(-sunDir.X, MathF.Max(-sunDir.Y, 0.35f), -sunDir.Z));

        var userFogScale = Math.Clamp(settings.FogStrength * 0.5f, 0f, 2.5f);
        var enableFog = (settings.IsWorldScene || (settings.IsLobbyScene && Scene.ActiveSceneEnvironment?.HasHeightFog == true))
                        && settings.EnableFog && settings.FogStrength > 0.001f ? 1 : 0;
        var localFogCount = Math.Min(p.LocalFogVolumes.Count, MapAtmosphereProfile.MaxLocalFogVolumes);

        // [0]..[8] global atmosphere & ExponentialHeightFog scalars
        WriteVec4(0, sunDir.X, sunDir.Y, sunDir.Z, p.SunIntensity);
        WriteVec4(1, p.SunColor.X, p.SunColor.Y, p.SunColor.Z, Math.Clamp(p.DirectionalInscatteringExponent, 1f, 64f));
        WriteVec4(2, p.SkyZenithColor.X, p.SkyZenithColor.Y, p.SkyZenithColor.Z, p.SkyAmbientIntensity);
        WriteVec4(3, p.SkyHorizonColor.X, p.SkyHorizonColor.Y, p.SkyHorizonColor.Z, p.CloudCoverage);
        WriteVec4(4, p.GroundAmbientColor.X, p.GroundAmbientColor.Y, p.GroundAmbientColor.Z, Math.Clamp(p.FogMaxOpacity, 0f, 0.95f));
        WriteVec4(5, p.FogDensity, p.FogHeightFalloff, p.FogHeightMeters, p.FogStartDistanceMeters);
        WriteVec4(6, p.SecondFogDensity, p.SecondFogHeightFalloff, p.SecondFogHeightMeters, p.FogCutoffDistanceMeters);
        WriteVec4(7, p.FogInscatteringColor.X, p.FogInscatteringColor.Y, p.FogInscatteringColor.Z, userFogScale);
        WriteVec4(8, p.DirectionalInscatteringColor.X, p.DirectionalInscatteringColor.Y, p.DirectionalInscatteringColor.Z, p.DirectionalInscatteringStartDistance);

        // [9] ivec4 meta
        WriteIVec4(9, localFogCount, p.HasExtractedData ? 1 : 0, enableFog, p.IsToonMap ? 1 : 0);

        // [10..25] uLocalFogPosRadius[16]
        // [26..41] uLocalFogColorExt[16]
        // [42..57] uLocalFogHeightParams[16]
        for (var i = 0; i < MapAtmosphereProfile.MaxLocalFogVolumes; i++)
        {
            if (i < localFogCount)
            {
                var lfv = p.LocalFogVolumes[i];
                WriteVec4(10 + i, lfv.PositionMeters.X, lfv.PositionMeters.Y, lfv.PositionMeters.Z, lfv.RadiusMeters);
                WriteVec4(26 + i, lfv.ColorLinear.X, lfv.ColorLinear.Y, lfv.ColorLinear.Z, lfv.RadialExtinction);
                WriteVec4(42 + i, lfv.HeightExtinction, lfv.HeightFalloff, lfv.HeightOffset, lfv.StartDistance);
            }
            else
            {
                WriteVec4(10 + i, 0f, 0f, 0f, 0f);
                WriteVec4(26 + i, 0f, 0f, 0f, 0f);
                WriteVec4(42 + i, 0f, 0f, 0f, 0f);
            }
        }

        // [58..62] Time-of-Day, night/wetness/volumetric controls, animation clock, mist, HDR, shadow & toon knobs
        WriteVec4(58, p.TimeOfDayHours, p.NightFactor, p.Wetness, settings.AtmosphereQuality == EAtmosphereQuality.Volumetric ? 1f : 0f);
        WriteVec4(59, moonDir.X, moonDir.Y, moonDir.Z, p.RainStrength);
        WriteVec4(60, Math.Clamp(settings.CloudDensity, 0f, 3.5f), p.FogHeightMistStrength, p.SunBloomBoost, settings.AtmosphereClockSec);
        var hdrFlag = Scene.IsHdrActive ? 1f : 0f;
        WriteVec4(61, Math.Clamp(settings.GroundMistStrength, 0f, 2.0f), hdrFlag,
            Math.Clamp(settings.FarHorizonHazeStrength, 0f, 2.5f), Math.Clamp(settings.WallCloudMistStrength, 0f, 2.5f));
        WriteVec4(62, Math.Clamp(settings.ShadowPcfScale, 0.25f, 2.5f), Math.Clamp(settings.ShadowBiasScale, 0.25f, 3.0f),
            Math.Clamp(settings.ShadowLiftScale, 0.0f, 2.0f), Math.Clamp(settings.ToonShadowContrast, 0.2f, 1.8f));

        GL.BindBufferBase(BufferTarget.UniformBuffer, BindingPoint, _ubo);
        if (_hasUploaded && _cpuBuffer.AsSpan().SequenceEqual(_prevBuffer))
            return;

        _cpuBuffer.AsSpan().CopyTo(_prevBuffer);
        _hasUploaded = true;
        GL.BindBuffer(BufferTarget.UniformBuffer, _ubo);
        fixed (float* ptr = _cpuBuffer)
        {
            GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, ByteSize, (IntPtr)ptr);
        }
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
    }

    public static void Destroy()
    {
        if (!_initialized) return;
        if (_ubo != 0) GL.DeleteBuffer(_ubo);
        _ubo = 0;
        _initialized = false;
        _hasUploaded = false;
    }
}
