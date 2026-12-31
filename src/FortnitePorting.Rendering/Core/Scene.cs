using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Rendering.Exceptions;
using FortnitePorting.Rendering.Managers;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Systems;

namespace FortnitePorting.Rendering.Core;

public sealed record DebugLightGizmo(string Name, string Kind, Vector3 Position, Vector3 Forward, Vector3 Color, float RangeMeters, float OuterConeDeg = 45f, float WidthMeters = 1f, float HeightMeters = 1f);
public sealed record DebugCameraGizmo(string Name, Vector3 Position, Vector3 Forward, float FovDeg);
public sealed record ActiveLobbyLight(Vector3 Position, Vector3 Forward, Vector3 ColorLinear, float Intensity, float RangeMeters, float CosOuterCone, float CosInnerCone, float FalloffExp, int IsSpot);

public struct TerrainInteractionStats
{
    public bool StructureExclusionEnabled;
    public double OccBuildMs;
    public int OccMeshesScanned;
    public int OccMeshesAdded;
    public int OccMeshesSkipped;
    public int OccCells;
    public double GrassGenMs;
    public long GrassTuftsKept;
    public long GrassBlockedByObj;
    public long GrassBlockedByWater;
    public long GrassBlockedByMask;
    public double ScatterGenMs;
    public long ScatterKept;
    public long ScatterBlockedByObj;
    public long ScatterBlockedByWater;
    public double WaterBuildMs;
    public int WaterOceanMeshes;
    public int WaterBodiesCount;
    public int BodyCollidersActive;
}

public class Scene
{
    public static List<DebugLightGizmo> DebugLights { get; } = [];
    public static List<DebugCameraGizmo> DebugCameras { get; } = [];
    public static FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.FoliageOcclusionGrid? ActiveGrassOcclusionGrid { get; set; }
    public static List<(Vector3 Center, float Radius)> ActiveDebugBodyColliders { get; } = [];
    public static TerrainInteractionStats GrassInteractionStats;
    public static List<ActiveLobbyLight> ActiveLobbyLights { get; } = [];
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveColorGradingLut { get; set; }
    public const int ColorGradingLutUnitIndex = 5;
    public static float ActiveLutStrength { get; set; } = 0f;
    public static int ActiveEnvPanoramaHandle { get; set; }
    public static float ActiveEnvPanoramaIntensity { get; set; } = 1.0f;
    public const int EnvPanoramaUnitIndex = 27;
    public static FortnitePorting.Rendering.Systems.SceneEnvironmentLoader.ExtractedSceneEnvironment? ActiveSceneEnvironment { get; set; }

    public static void UploadEnvPanorama(FortnitePorting.Rendering.Data.Programs.ShaderProgram shader, RenderSettings settings)
    {
        var active = !settings.LegacyLightingAndPostProcess && ActiveEnvPanoramaHandle > 0;
        shader.SetUniform("uHasEnvCube", active ? 1 : 0);
        if (!active) return;
        var unit = TextureUnit.Texture0 + EnvPanoramaUnitIndex;
        GL.ActiveTexture(unit);
        GL.BindTexture(TextureTarget.Texture2d, ActiveEnvPanoramaHandle);
        Texture.InvalidateUnit(unit);
        shader.SetUniform("uEnvCubeTex", EnvPanoramaUnitIndex);
        shader.SetUniform("uEnvCubeIntensity", Math.Clamp(ActiveEnvPanoramaIntensity, 0.1f, 3.0f));
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    public static void UploadLobbyLights(FortnitePorting.Rendering.Data.Programs.ShaderProgram shader, RenderSettings settings)
    {
        var count = settings.IsLobbyScene ? Math.Min(ActiveLobbyLights.Count, 4) : 0;
        shader.SetUniform("uLobbyLightCount", count);
        for (var i = 0; i < count; i++)
        {
            var l = ActiveLobbyLights[i];
            shader.SetUniform4($"uLobbyLightPosRad[{i}]", new Vector4(l.Position.X, l.Position.Y, l.Position.Z, l.RangeMeters));
            shader.SetUniform4($"uLobbyLightColInt[{i}]", new Vector4(l.ColorLinear.X * l.Intensity, l.ColorLinear.Y * l.Intensity, l.ColorLinear.Z * l.Intensity, l.IsSpot != 0 ? l.CosOuterCone : -2.0f));
            shader.SetUniform4($"uLobbyLightDirCone[{i}]", new Vector4(l.Forward.X, l.Forward.Y, l.Forward.Z, l.FalloffExp));
        }
    }
    public static RenderSettings CurrentRenderSettings { get; private set; } = new();
    public static Vector2 ActiveNearFar { get; private set; } = new(0.1f, 5000f);
    public static ShadowMap? ActiveShadowMap { get; private set; }
    public static SceneFramebuffer? ActiveSceneFramebuffer { get; set; }
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveRvtTexture { get; set; }
    public static Vector4 ActiveRvtParams { get; set; } // legacy minimap fallback (mapScale, xOff, yOff, inv2W)
    public static bool ActiveRvtRotateGrid { get; set; }
    public static bool ActiveIsDelilahMap { get; set; } = false;
    public static Vector4 ActiveBiomeMaskBounds { get; set; } // Real UE5 RVTVolume / ALandscape world bounds (minX, minZ, invSizeX, invSizeZ)
    public static float ActiveBiomeMaskUvScale { get; set; } = 0.5f;
    public static int ActiveBiomeMaskMode { get; set; } = 0; // 0=none, 1=classic single-quadrant, 2=modern 2x2 Quad Atlas
    public static bool ActiveHasBiomeColorMap { get; set; } = false; // 1 when map-native T_*BiomeGrass01 is bound on specular3
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveFarmColorProjTexture { get; set; }
    public static Vector4 ActiveFarmColorProjBounds { get; set; } // (minX_m, minZ_m, invSizeX, invSizeZ)
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveFarmFieldGuideTexture { get; set; }
    public static Vector4 ActiveFarmFieldGuideBounds { get; set; } // (minX_m, minZ_m, invSizeX, invSizeZ)
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveFarmWheatTexture { get; set; }
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveFarmCropDetailTexture { get; set; }
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveFarmWheatNormalTexture { get; set; }
    public static Vector4 ActiveTerrainBiomeFlags { get; set; } = Vector4.Zero; // X=HasCherry, Y=HasVolcano, Z=HasDesert, W=HasTeal
    public static Vector3 ActiveTerrainGrassColor { get; set; } = new(0.33f, 0.56f, 0.20f);
    public static Vector3 ActiveTerrainGravelColor { get; set; } = new(0.47f, 0.43f, 0.35f);
    public static Vector3 ActiveTerrainSandColor { get; set; } = new(0.68f, 0.58f, 0.40f);
    public static Vector3 ActiveTerrainMudColor { get; set; } = new(0.38f, 0.30f, 0.22f);
    public static Vector3 ActiveTerrainAsphaltColor { get; set; } = new(0.24f, 0.24f, 0.22f);
    public static Vector3 ActiveTerrainSlurpGrassColor { get; set; } = new(0.11f, 0.38f, 0.30f);
    public static Vector3 ActiveTerrainSlurpGlowColor { get; set; } = new(0.16f, 0.72f, 0.86f);
    public static Vector3 ActiveTerrainFarmlandColor { get; set; } = new(0.68f, 0.54f, 0.22f);
    public static Vector3 ActiveTerrainBlueBellColor { get; set; } = new(0.22f, 0.52f, 0.94f);
    public static Vector3 ActiveTerrainSnowColor { get; set; } = new(0.84f, 0.89f, 0.96f);
    public static Vector3 ActiveTerrainBiomeAColor { get; set; } = new(0.46f, 0.54f, 0.18f);
    public static Vector3 ActiveTerrainBiomeBColor { get; set; } = new(0.30f, 0.44f, 0.16f);
    public static Vector3 ActiveTerrainBiomeCColor { get; set; } = new(0.29f, 0.50f, 0.34f);
    public static Vector3 ActiveTerrainAutumnColor { get; set; } = new(0.70f, 0.32f, 0.16f);
    public static Vector3 ActiveTerrainCoastalColor { get; set; } = new(0.38f, 0.60f, 0.20f);
    public static Vector3 ActiveTerrainBorealColor { get; set; } = new(0.20f, 0.35f, 0.14f);
    public static Vector3 ActiveTerrainYellowColor { get; set; } = new(0.64f, 0.44f, 0.18f);
    public static Vector3 ActiveTerrainGravelTexAvg { get; set; } = new(0.55f, 0.52f, 0.48f);
    public static Vector3 ActiveTerrainSandTexAvg { get; set; } = new(0.70f, 0.66f, 0.58f);
    public static bool ActiveHasTerrainMinimap { get; set; } = false;
    public static float ActiveWaterSurfaceY { get; set; } = -0.46f;
    public static float ActiveUnderwaterDepth { get; set; } = 0f;
    public static bool ActiveUnderwaterIsSlurp { get; set; } = false;
    public static CameraComponent? LastActiveCamera { get; private set; }
    public static int BakedRvtTextureHandle { get; private set; }
    public static Vector4 BakedRvtBounds { get; private set; } // (minX, minZ, invSizeX, invSizeZ)
    public static byte[]? BakedRvtGrassMask { get; private set; }
    public static byte[]? BakedRvtRgba { get; private set; }
    public static int BakedRvtSize { get; private set; }
    public static int BakedRvtNonZeroRgb { get; private set; }
    public static int BakedRvtNonZeroAlpha { get; private set; }
    public const int RvtTextureUnitIndex = 14;

    public static float SampleBakedRvtGrassWeight(float worldX, float worldZ)
    {
        var mask = BakedRvtGrassMask;
        var size = BakedRvtSize;
        var b = BakedRvtBounds;
        if (mask is null || size <= 1 || b.Z <= 0f || b.W <= 0f)
            return -1f; // sentinel: no baked RVT available

        var u = (worldX - b.X) * b.Z;
        var v = (worldZ - b.Y) * b.W;
        if (u < 0f || u > 1f || v < 0f || v > 1f)
            return 0f;

        var fx = Math.Clamp(u * (size - 1), 0f, size - 1.001f);
        var fy = Math.Clamp(v * (size - 1), 0f, size - 1.001f);
        var x0 = (int)fx;
        var y0 = (int)fy;
        var x1 = Math.Min(x0 + 1, size - 1);
        var y1 = Math.Min(y0 + 1, size - 1);
        var tx = fx - x0;
        var ty = fy - y0;

        var g00 = mask[y0 * size + x0];
        var g10 = mask[y0 * size + x1];
        var g01 = mask[y1 * size + x0];
        var g11 = mask[y1 * size + x1];
        var top = g00 + (g10 - g00) * tx;
        var bot = g01 + (g11 - g01) * tx;
        return (top + (bot - top) * ty) * (1f / 255f);
    }

    public static void DestroyBakedRvt()
    {
        if (BakedRvtTextureHandle != 0)
        {
            try { GL.DeleteTexture(BakedRvtTextureHandle); } catch { }
            BakedRvtTextureHandle = 0;
        }
        BakedRvtBounds = Vector4.Zero;
        BakedRvtGrassMask = null;
        BakedRvtRgba = null;
        BakedRvtSize = 0;
    }

    /// <summary>
    /// Universal UE5 Runtime Virtual Texture (RVT) bake: renders all loaded ALandscape tiles top-down
    /// once into a 1024x1024 RGBA8 world-space texture (RGB = exact terrain surface albedo, A = true grass weight)
    /// so rocks, cliffs, and 3D grass match the exact terrain directly underneath them on ANY unseen map!
    /// </summary>
    public static void BakeRvtFromTerrain(Actor terrainRoot, Vector4 rvtWorldBounds, int resolution = 1024)
    {
        if (rvtWorldBounds.Z <= 0f || rvtWorldBounds.W <= 0f || resolution < 64)
            return;

        // Collect all landscape mesh renderers under terrainRoot
        var landscapeRenderers = new List<FortnitePorting.Rendering.Renderers.StaticMeshRenderer>();
        void Collect(Actor node)
        {
            foreach (var comp in node.Components)
            {
                if (comp is MeshComponent mc && mc.Renderer is FortnitePorting.Rendering.Renderers.StaticMeshRenderer smr && smr.IsLandscape)
                    landscapeRenderers.Add(smr);
            }
            foreach (var ch in node.Children)
                Collect(ch);
        }
        Collect(terrainRoot);
        if (landscapeRenderers.Count == 0)
            return;

        DestroyBakedRvt();

        var prevFbo = ActiveSceneFramebuffer is { IsReady: true } sf ? sf.SceneFboHandle : 0;
        var prevVp = new int[4];
        GL.GetInteger(GetPName.Viewport, prevVp);
        var prevCull = GL.IsEnabled(EnableCap.CullFace);
        var prevBlend = GL.IsEnabled(EnableCap.Blend);
        var prevDepth = GL.IsEnabled(EnableCap.DepthTest);

        var tex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2d, tex);
        GL.TexImage2D(TextureTarget.Texture2d, 0, InternalFormat.Rgba8, resolution, resolution, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameteri(TextureTarget.Texture2d, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

        var fbo = GL.GenFramebuffer();
        var rbo = GL.GenRenderbuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2d, tex, 0);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, rbo);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, resolution, resolution);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, rbo);

        var status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != FramebufferStatus.FramebufferComplete)
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);
            GL.DeleteRenderbuffer(rbo);
            GL.DeleteFramebuffer(fbo);
            GL.DeleteTexture(tex);
            return;
        }

        var prevSettings = CurrentRenderSettings;
        var prevViewMode = prevSettings.ViewMode;
        var prevUseTex = prevSettings.UseTextures;
        var prevCel = prevSettings.EnableCelShading;
        try
        {
            GL.Viewport(0, 0, resolution, resolution);
            GL.Disable(EnableCap.Blend);
            GL.Disable(EnableCap.CullFace);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Less);
            GL.ClearColor(0f, 0f, 0f, 0f);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

            // Exact row-vector ortho matrix mapping world (X, Y, Z) -> NDC:
            // ndcX = (X - minX) * invSizeX * 2 - 1
            // ndcY = (Z - minZ) * invSizeZ * 2 - 1  (so GL texcoord V=0 is minZ, V=1 is maxZ -> 1:1 with (worldXZ - minXZ) * invSizeXZ!)
            // ndcZ = 1 - ((Y - (-400)) / 1600) * 2  (higher terrain Y -> smaller depth -> wins GL_LESS!)
            float minX = rvtWorldBounds.X, minZ = rvtWorldBounds.Y, invSX = rvtWorldBounds.Z, invSZ = rvtWorldBounds.W;
            const float minY = -400f, invSY = 1f / 1600f;
            var orthoProj = new Matrix4(
                2f * invSX, 0f, 0f, 0f,
                0f, 0f, -2f * invSY, 0f,
                0f, 2f * invSZ, 0f, 0f,
                -2f * minX * invSX - 1f, -2f * minZ * invSZ - 1f, 2f * minY * invSY + 1f, 1f);

            var bakeCam = LastActiveCamera;
            if (bakeCam is null)
            {
                GL.DeleteTexture(tex);
                return;
            }
            prevSettings.ViewMode = (ERenderViewMode)10;
            prevSettings.UseTextures = true;
            prevSettings.EnableCelShading = false;

            var first = landscapeRenderers[0];
            var shader = first.Shader;
            shader.Use();
            // Force fresh uniform upload for bake pass (both base and landscape uniforms!)
            FortnitePorting.Rendering.Renderers.MeshRenderer.InvalidateShaderFrameCache();
            FortnitePorting.Rendering.Renderers.StaticMeshRenderer.InvalidateLandscapeUniformCache();
            FortnitePorting.Rendering.Renderers.StaticMeshRenderer.InvalidateLandscapeUniformCache();
            first.BeginTerrainPass(bakeCam);
            GL.Disable(EnableCap.CullFace);
            GL.Disable(EnableCap.Blend);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Less);
            shader.SetMatrix4("uView", Matrix4.Identity);
            shader.SetMatrix4("uProjection", orthoProj);
            shader.SetUniform("uViewMode", 10);
            shader.SetUniform("uUseTextures", 1);
            shader.SetUniform("uTerrainLodLevel", 0);
            shader.SetUniform("uTerrainMorphFactor", 0f);
            shader.SetUniform3("fCameraPosition", new Vector3(minX + 0.5f / invSX, 60f, minZ + 0.5f / invSZ));

            foreach (var smr in landscapeRenderers)
            {
                smr.RenderTerrainBakeRaw();
            }

            // Read back RGBA so CPU foliage generator has the exact true grass weight (Alpha channel) at every meter!
            GL.Finish();
            var rgba = new byte[resolution * resolution * 4];
            GL.ReadPixels(0, 0, resolution, resolution, PixelFormat.Rgba, PixelType.UnsignedByte, rgba);
            var mask = new byte[resolution * resolution];
            var nzRgb = 0;
            var nzAlpha = 0;
            for (var i = 0; i < mask.Length; i++)
            {
                var r = rgba[i * 4];
                var g = rgba[i * 4 + 1];
                var b = rgba[i * 4 + 2];
                var a = rgba[i * 4 + 3];
                if ((r | g | b) != 0) nzRgb++;
                if (a > 10) nzAlpha++;
                mask[i] = a;
            }
            BakedRvtNonZeroRgb = nzRgb;
            BakedRvtNonZeroAlpha = nzAlpha;
            BakedRvtRgba = rgba;

            GL.BindTexture(TextureTarget.Texture2d, tex);
            GL.GenerateMipmap(TextureTarget.Texture2d);
            Texture.ResetUnitBindCache();

            BakedRvtTextureHandle = tex;
            BakedRvtBounds = rvtWorldBounds;
            BakedRvtGrassMask = mask;
            BakedRvtSize = resolution;
        }
        finally
        {
            prevSettings.ViewMode = prevViewMode;
            prevSettings.UseTextures = prevUseTex;
            prevSettings.EnableCelShading = prevCel;
            FortnitePorting.Rendering.Renderers.MeshRenderer.InvalidateShaderFrameCache();
            FortnitePorting.Rendering.Renderers.StaticMeshRenderer.InvalidateLandscapeUniformCache();

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);
            GL.Viewport(prevVp[0], prevVp[1], prevVp[2], prevVp[3]);
            if (prevCull) GL.Enable(EnableCap.CullFace); else GL.Disable(EnableCap.CullFace);
            if (prevBlend) GL.Enable(EnableCap.Blend); else GL.Disable(EnableCap.Blend);
            if (prevDepth) GL.Enable(EnableCap.DepthTest); else GL.Disable(EnableCap.DepthTest);
            GL.DeleteRenderbuffer(rbo);
            GL.DeleteFramebuffer(fbo);
        }
    }
    public static bool IsHdrActive =>
        ActiveSceneFramebuffer is { IsHdrReady: true } && CurrentRenderSettings.ViewMode == ERenderViewMode.Lit;

    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveWaterNormalTexture { get; set; }
    public const int WaterNormalTextureUnitIndex = 21;
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveWaterFoamTexture { get; set; }
    public const int WaterFoamTextureUnitIndex = 20;
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveGrassDetailTexture { get; set; }
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveMpGrassTexture { get; set; }
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveMpSandTexture { get; set; }
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveMpRockTexture { get; set; }
    public static FortnitePorting.Rendering.Data.Textures.Texture2D? ActiveMpSnowTexture { get; set; }
    public const int MpGrassTextureUnitIndex = 6;
    public const int MpSandTextureUnitIndex = 7;
    public const int MpRockTextureUnitIndex = 8;
    public const int MpSnowTextureUnitIndex = 9;
    // Units 18/19/20/21 avoid colliding with Material.Bind() slots 0..12 (diffuse/normal/specular/opacityMask) & 16..17 (emissive/matMask)!
    public const int SsrColorTextureUnitIndex = 18;
    public const int SsrDepthTextureUnitIndex = 19;
    public const int PlanarReflTextureUnitIndex = 28;
    public static int ActivePlanarReflTex { get; set; }
    public static Matrix4 ActivePlanarReflVP { get; set; } = Matrix4.Identity;

    public RenderSettings RenderSettings { get; } = new();
    public static MapAtmosphereProfile ActiveAtmosphere { get; set; } = MapAtmosphereProfile.CreateDefault();
    public static MapAtmosphereProfile EffectiveAtmosphere { get; } = MapAtmosphereProfile.CreateDefault();
    public ShadowMap ShadowMap { get; } = new();

    public CameraComponent? ActiveCamera { get; set; }

    public ActorManager ActorManager = new();

    private MeshRenderSystem? _cachedMeshSystem;
    private Vector3 _lastNearShadowCamPos = new(float.NaN);
    private Vector3 _lastNearShadowFwd = new(float.NaN);
    private Vector3 _lastFarShadowCamPos = new(float.NaN);
    private Vector3 _lastFarShadowFwd = new(float.NaN);
    private int _lastShadowSceneVersion = -1;
    private float _lastShadowFarDist = -1f;
    private bool _lastShadowWorldMode;
    private bool _lastShadowAlphaMask;
    private bool _lastShadowUseTex;
    private bool _lastShadowOnlyHlods;
    private int _nearShadowCooldownFrames;
    private int _farShadowCooldownFrames;
    
    public void Update(float deltaTime)
    {
        var dt = Math.Clamp(deltaTime, 0f, 0.25f);
        RenderSettings.AtmosphereClockSec += dt;
        if ((RenderSettings.IsWorldScene || RenderSettings.IsLobbyScene) && RenderSettings.AutoCycleTimeOfDay)
        {
            RenderSettings.TimeOfDayPreset = ETimeOfDayPreset.Custom;
            RenderSettings.TimeOfDayHours = AtmosphereController.WrapHours(
                RenderSettings.TimeOfDayHours + dt * Math.Clamp(RenderSettings.TimeOfDayCycleSpeed, 0.05f, 8f));
        }
        FortnitePorting.Rendering.Renderers.TerrainFoliageRenderer.TickTime(deltaTime);
        ActorManager.Update(deltaTime);
    }

    public void Render()
    {
        if (ActiveCamera is null)
        {
            throw new RenderingXException("There is no active camera set to render with.");
        }

        CurrentRenderSettings = RenderSettings;
        ActiveNearFar = new Vector2(ActiveCamera.EffectiveNear, ActiveCamera.EffectiveFar);

        AtmosphereController.Evaluate(ActiveAtmosphere, RenderSettings, EffectiveAtmosphere);

        // Live zero-alloc Time-of-Day modulation for 3D Lobbies (preserves Winterfest Night at 00:00-02:30!)
        if (RenderSettings.IsLobbyScene && RenderSettings.UseCustomEnvLighting && RenderSettings.AutoCycleTimeOfDay)
        {
            var todDayBlend = Math.Clamp(1.0f - EffectiveAtmosphere.NightFactor, 0f, 1f);
            var dayKey = EffectiveAtmosphere.SunColor * (1.85f * Math.Clamp(EffectiveAtmosphere.SunIntensity, 0.55f, 1.35f));
            RenderSettings.CustomEnvSkyTop = Vector3.Lerp(Actors.BlueprintActor.Winterfest4410Stage.EnvSkyTop, EffectiveAtmosphere.SkyZenithColor * 1.15f, todDayBlend * 0.85f);
            RenderSettings.CustomEnvSkyHorizon = Vector3.Lerp(Actors.BlueprintActor.Winterfest4410Stage.EnvSkyHorizon, EffectiveAtmosphere.SkyHorizonColor * 1.15f, todDayBlend * 0.85f);
            RenderSettings.CustomEnvGroundBounce = Vector3.Lerp(Actors.BlueprintActor.Winterfest4410Stage.EnvGroundBounce, EffectiveAtmosphere.GroundAmbientColor * 2.8f, todDayBlend * 0.70f);
            RenderSettings.CustomEnvKeyColor = Vector3.Lerp(Actors.BlueprintActor.Winterfest4410Stage.EnvKeyColor, dayKey, todDayBlend * 0.82f);
            RenderSettings.CustomEnvFillColor = Vector3.Lerp(Actors.BlueprintActor.Winterfest4410Stage.EnvFillColor, EffectiveAtmosphere.SkyHorizonColor * 0.70f, todDayBlend * 0.75f);
            RenderSettings.CustomEnvRimColor = Vector3.Lerp(Actors.BlueprintActor.Winterfest4410Stage.EnvRimColor, EffectiveAtmosphere.SunColor * 1.05f, todDayBlend * 0.75f);
        }

        var isWinterfestLobby = RenderSettings.IsLobbyScene
            && ActiveSceneEnvironment?.SourceName.Contains("4410", StringComparison.OrdinalIgnoreCase) == true;
        var activeSunDir = RenderSettings.IsWorldScene && EffectiveAtmosphere.SunDirection.LengthSquared > 0.001f
            ? Vector3.Normalize(EffectiveAtmosphere.SunDirection)
            : isWinterfestLobby
                ? Actors.BlueprintActor.Winterfest4410Stage.KeyLightDirGl
                : Vector3.Normalize(new Vector3(0.44f, 0.62f, 0.65f));
        // Threshold ~1.2 deg avoids rebuilding both CSM cascades every frame during smooth Day/Night auto-cycle
        var sunThresh = RenderSettings.AutoCycleTimeOfDay ? 0.9992f : 0.9996f;
        if (Vector3.Dot(ShadowMap.SunDirection, activeSunDir) < sunThresh)
        {
            ShadowMap.SunDirection = activeSunDir;
            _lastShadowSceneVersion = -1;
        }
        AtmosphereUbo.Update(EffectiveAtmosphere, RenderSettings);

        if (RenderSettings.EnableShadows && RenderSettings.ViewMode == ERenderViewMode.Lit)
        {
            var meshSystem = _cachedMeshSystem ??= ActorManager.GetSystem<MeshRenderSystem>();
            if (meshSystem is not null)
            {
                var camPos = ActiveCamera.WorldPosition;
                var camFwd = ActiveCamera.Forward;
                if (_nearShadowCooldownFrames > 0) _nearShadowCooldownFrames--;
                if (_farShadowCooldownFrames > 0) _farShadowCooldownFrames--;

                var prevFbo = ActiveSceneFramebuffer is { IsReady: true } fbo ? fbo.SceneFboHandle : 0;
                var prevW = ActiveSceneFramebuffer is { IsReady: true } fboW ? fboW.Width : 1280;
                var prevH = ActiveSceneFramebuffer is { IsReady: true } fboH ? fboH.Height : 720;

                var sceneChanged = !ShadowMap.IsReady
                    || _lastShadowSceneVersion != meshSystem.SceneVersion
                    || _lastShadowWorldMode != RenderSettings.IsWorldScene
                    || _lastShadowAlphaMask != RenderSettings.EnableAlphaMask
                    || _lastShadowUseTex != RenderSettings.UseTextures
                    || _lastShadowOnlyHlods != (RenderSettings.ObjectLodMode == 3)
                    || float.IsNaN(_lastNearShadowCamPos.X);

                var farDistChanged = RenderSettings.IsWorldScene
                    && MathF.Abs(_lastShadowFarDist - RenderSettings.FarShadowDistance) > 0.5f;

                // Near Cascade 0 (symmetric 360-deg): scale move threshold with cascade half-extent (10-15m vs old 8m)
                // so ultra-fast flight (189 m/s) keeps crisp shadows around camera while cutting rebuild storms ~50%!
                var nearMoveDist = MathF.Max(ShadowMap.GetCascadeHalfExtent(0, true) * 0.18f, 10.0f);
                var nearJumped = float.IsNaN(_lastNearShadowCamPos.X)
                    || (camPos - _lastNearShadowCamPos).LengthSquared > 64.0f * 64.0f;
                var nearMoved = RenderSettings.IsWorldScene
                    ? ((_nearShadowCooldownFrames == 0 || nearJumped)
                        && (float.IsNaN(_lastNearShadowCamPos.X)
                            || (camPos - _lastNearShadowCamPos).LengthSquared > nearMoveDist * nearMoveDist))
                    : ((camPos - _lastNearShadowCamPos).LengthSquared > 0.0004f
                        || Vector3.Dot(camFwd, _lastNearShadowFwd) < 0.9999f);

                // Far Long-Distance Cascade 1 (symmetric 360-deg): zero rebuilds on pure rotation; bypass cooldown only on teleports (>120m)!
                var farMoveDist = MathF.Max(ShadowMap.GetCascadeHalfExtent(1, true) * 0.16f, 55f);
                var farJumped = float.IsNaN(_lastFarShadowCamPos.X)
                    || (camPos - _lastFarShadowCamPos).LengthSquared > 120.0f * 120.0f;
                var farMoved = RenderSettings.IsWorldScene && RenderSettings.FarShadowDistance > 1f
                    && (_farShadowCooldownFrames == 0 || farJumped)
                    && (float.IsNaN(_lastFarShadowCamPos.X)
                        || (camPos - _lastFarShadowCamPos).LengthSquared > farMoveDist * farMoveDist);

                var shadowStartTs = System.Diagnostics.Stopwatch.GetTimestamp();
                var anyShadowPass = false;
                var cascadeMask = 0;
                var updateNearNow = sceneChanged || nearMoved || !RenderSettings.IsWorldScene;
                var updateFarNowCheck = sceneChanged
                    || (farDistChanged && _farShadowCooldownFrames == 0)
                    || (farMoved && (!updateNearNow || farJumped));
                if (updateNearNow || updateFarNowCheck)
                    GpuProfiler.MarkPassStart(EGpuPass.Shadows);
                if (updateNearNow)
                {
                    anyShadowPass = true;
                    cascadeMask |= 1;
                    if (!RenderSettings.IsWorldScene)
                    {
                        if (meshSystem.TryGetSkeletalWorldBounds(out var skCenter, out var skRad))
                        {
                            // Focus lobby/asset Cascade 0 tightly on characters/vehicles (quantized to 0.25m -> 0 breathing jitter,
                            // max clamp raised to 6.0m so cars, giant wings & wide emotes never clip off the shadow map!).
                            var qCenter = new Vector3(
                                MathF.Round(skCenter.X * 4f) * 0.25f,
                                MathF.Round(skCenter.Y * 4f) * 0.25f,
                                MathF.Round(skCenter.Z * 4f) * 0.25f);
                            if (!RenderSettings.IsLobbyScene)
                            {
                                var (scCenter, scRad) = meshSystem.GetWorldBounds();
                                if (scRad > skRad * 1.25f && scRad <= 12f)
                                    ShadowMap.UpdateNearCascade(ActiveCamera, false, scCenter, Math.Clamp(scRad * 1.35f, 2.0f, 12f));
                                else
                                    ShadowMap.UpdateNearCascade(ActiveCamera, false, qCenter, Math.Clamp(skRad * 1.35f, 2.0f, 6.0f));
                            }
                            else
                            {
                                ShadowMap.UpdateNearCascade(ActiveCamera, false, qCenter, Math.Clamp(skRad * 1.30f, 2.2f, 5.2f));
                            }
                        }
                        else
                        {
                            var (scCenter, scRad) = meshSystem.GetWorldBounds();
                            ShadowMap.UpdateNearCascade(ActiveCamera, false, scCenter, scRad);
                        }
                    }
                    else
                    {
                        ShadowMap.UpdateNearCascade(ActiveCamera, true);
                    }
                    ShadowMap.BeginPass(0, prevFbo, prevW, prevH);
                    meshSystem.RenderShadows(ActiveCamera, ShadowMap, cascadeIndex: 0);
                    ShadowMap.EndPass();
                    _lastNearShadowCamPos = camPos;
                    _lastNearShadowFwd = camFwd;
                    _nearShadowCooldownFrames = RenderSettings.IsWorldScene ? (nearJumped ? 4 : 6) : 0;
                }

                // Stagger steady flight updates, refreshing Cascade 1 immediately only on scene changes or large teleports (>120m)
                var updateFarNow = sceneChanged
                    || (farDistChanged && _farShadowCooldownFrames == 0)
                    || (farMoved && (!updateNearNow || farJumped));
                if (updateFarNow)
                {
                    anyShadowPass = true;
                    cascadeMask |= 2;
                    ShadowMap.UpdateFarCascade(ActiveCamera, RenderSettings.IsWorldScene, RenderSettings.FarShadowDistance);
                    if (RenderSettings.IsWorldScene && ShadowMap.HasFarCascade)
                    {
                        ShadowMap.BeginPass(1, prevFbo, prevW, prevH);
                        meshSystem.RenderShadows(ActiveCamera, ShadowMap, cascadeIndex: 1);
                        ShadowMap.EndPass();
                    }
                    _lastFarShadowCamPos = camPos;
                    _lastFarShadowFwd = camFwd;
                    _lastShadowFarDist = RenderSettings.FarShadowDistance;
                    _farShadowCooldownFrames = farDistChanged ? 2 : (farJumped ? 2 : 8);
                }
                if (anyShadowPass)
                {
                    GpuProfiler.MarkPassEnd(EGpuPass.Shadows);
                    var shMs = (System.Diagnostics.Stopwatch.GetTimestamp() - shadowStartTs) * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
                    meshSystem.LastShadowMs = shMs;
                    meshSystem.LastShadowCascadeMask = cascadeMask;
                    meshSystem.ShadowPassCounter++;
                    meshSystem.ShadowMsAccumulator += shMs;
                    if (shMs > 20.0)
                    {
                        Serilog.Log.Information("[SHADOW_SPIKE] mask={Mask} total={Total:0.0}ms detail={Detail}",
                            cascadeMask, shMs, meshSystem.LastShadowBreakdown);
                    }
                }
                else
                {
                    meshSystem.LastShadowMs = 0.0;
                    meshSystem.LastShadowCascadeMask = 0;
                }

                if (sceneChanged)
                {
                    _lastShadowSceneVersion = meshSystem.SceneVersion;
                    _lastShadowWorldMode = RenderSettings.IsWorldScene;
                    _lastShadowAlphaMask = RenderSettings.EnableAlphaMask;
                    _lastShadowUseTex = RenderSettings.UseTextures;
                    _lastShadowOnlyHlods = RenderSettings.ObjectLodMode == 3;
                    _lastShadowFarDist = RenderSettings.FarShadowDistance;
                }

                ActiveShadowMap = ShadowMap;
                ShadowMap.BindShadowTexture();
            }
            else
            {
                ActiveShadowMap = null;
            }
        }
        else
        {
            ActiveShadowMap = null;
        }

        LastActiveCamera = ActiveCamera;
        if (BakedRvtTextureHandle != 0)
        {
            GL.ActiveTexture(TextureUnit.Texture0 + RvtTextureUnitIndex);
            GL.BindTexture(TextureTarget.Texture2d, BakedRvtTextureHandle);
            Texture.InvalidateUnit(TextureUnit.Texture0 + RvtTextureUnitIndex);
        }
        else if (ActiveRvtTexture is not null)
        {
            ActiveRvtTexture.Bind(TextureUnit.Texture0 + RvtTextureUnitIndex);
        }
        if (ActiveWaterNormalTexture is not null)
        {
            ActiveWaterNormalTexture.Bind(TextureUnit.Texture0 + WaterNormalTextureUnitIndex);
        }

        var activeMeshSys = _cachedMeshSystem ??= ActorManager.GetSystem<MeshRenderSystem>();
        if (!RenderSettings.IsWorldScene && RenderSettings.ViewMode == ERenderViewMode.Lit && activeMeshSys is not null)
        {
            GpuProfiler.MarkPassStart(EGpuPass.PlanarReflection);
            activeMeshSys.RenderPlanarReflectionPass(ActiveCamera);
            GpuProfiler.MarkPassEnd(EGpuPass.PlanarReflection);
        }
        else
        {
            ActivePlanarReflTex = 0;
        }

        ActorManager.Render(ActiveCamera);
    }

    public void Destroy()
    {
        ShadowMap.Destroy();
        ActorManager.Destroy();
    }

    public void AddActor(Actor actor)
    {
        if (ActorManager.RootActor is null)
        {
            ActorManager.RootActor = actor;
        }
        else
        {
            ActorManager.RootActor.Children.Add(actor);
        }
    }
}