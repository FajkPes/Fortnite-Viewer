using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FortnitePorting.Rendering;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Data.Textures;
using FortnitePorting.Rendering.Materials;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;
using FortnitePorting.Rendering.Systems;
using OpenTK.Mathematics;
using SkiaSharp;

namespace FortnitePorting.Exporting;

public sealed class UsdExportOptions
{
    public bool IncludeModels { get; set; } = true;
    public bool ExportModelTextures { get; set; } = true;
    public int ModelTextureResolution { get; set; } = 1024; // 512, 1024, 2048, 4096
    public bool FullPbrChannels { get; set; } = true;       // false = BaseColor Only, true = BaseColor + Roughness + Metallic + Normal + Alpha
    public bool IncludeTerrain { get; set; } = true;
    public int TerrainTextureMode { get; set; } = 0;        // 0 = Baked (Viewport + Slope + Weights), 1 = Raw Weightlayers (Unbaked), 2 = None
    public int TerrainBakedResolution { get; set; } = 2048; // 1024, 2048, 4096
    public bool IncludeHlods { get; set; } = false;
}

public static class UsdSceneExporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed class CapturedGeometry
    {
        public int Id;
        public string SafeName = string.Empty;
        public float[] Vertices = [];
        public uint[] Indices = [];
        public List<Section> Sections = [];
    }

    private sealed class CapturedTexture
    {
        public int Width;
        public int Height;
        public byte[] Rgba = [];
    }

    private sealed class CapturedMaterial
    {
        public int Id;
        public string SafeName = string.Empty;
        public Vector3 BaseColorTint = Vector3.One;
        public bool IsMasked;
        public bool IsTranslucent;
        public float AlphaCutoff = 0.33f;
        public int SpecularMaskLayout;
        public int OpacityMaskChannel;
        public CapturedTexture? Diffuse;
        public CapturedTexture? Normal;
        public CapturedTexture? Specular;
        public CapturedTexture? Opacity;
        public string? DiffuseRelPath;
        public string? RoughnessRelPath;
        public string? MetallicRelPath;
        public string? NormalRelPath;
        public string? OpacityRelPath;
    }

    private sealed class CapturedInstance
    {
        public string SafeName = string.Empty;
        public int GeomId;
        public int[] MaterialIds = [];
        public Matrix4 WorldMatrix;
        public bool IsLandscape;
    }

    private static string SanitizeUsdIdent(string raw, string prefix = "N_")
    {
        if (string.IsNullOrWhiteSpace(raw)) return prefix + "Item";
        var sb = new StringBuilder(raw.Length + prefix.Length);
        if (!char.IsLetter(raw[0]) && raw[0] != '_')
            sb.Append(prefix);
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }
        return sb.ToString();
    }

    private static void SaveResizedPng(byte[] rgba, int srcW, int srcH, int maxRes, string outPath, bool flipY = false)
    {
        var dstW = srcW;
        var dstH = srcH;
        if (maxRes > 0 && (dstW > maxRes || dstH > maxRes))
        {
            var scale = Math.Min(maxRes / (double)dstW, maxRes / (double)dstH);
            dstW = Math.Max(1, (int)Math.Round(dstW * scale));
            dstH = Math.Max(1, (int)Math.Round(dstH * scale));
        }

        byte[] work = rgba;
        if (flipY)
        {
            work = new byte[rgba.Length];
            var stride = srcW * 4;
            for (var y = 0; y < srcH; y++)
                Buffer.BlockCopy(rgba, (srcH - 1 - y) * stride, work, y * stride, stride);
        }

        using var srcBmp = new SKBitmap(srcW, srcH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        System.Runtime.InteropServices.Marshal.Copy(work, 0, srcBmp.GetPixels(), work.Length);

        SKBitmap? resized = null;
        var finalBmp = srcBmp;
        if (dstW != srcW || dstH != srcH)
        {
            resized = srcBmp.Resize(new SKImageInfo(dstW, dstH, SKColorType.Rgba8888, SKAlphaType.Unpremul), SKFilterQuality.High);
            if (resized is not null) finalBmp = resized;
        }

        using (resized)
        using (var img = SKImage.FromBitmap(finalBmp))
        using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
        using (var fs = File.Create(outPath))
        {
            data.SaveTo(fs);
        }
    }

    private static byte[] ApplyTintToRgba(byte[] src, Vector3 tint)
    {
        if (MathF.Abs(tint.X - 1f) < 0.01f && MathF.Abs(tint.Y - 1f) < 0.01f && MathF.Abs(tint.Z - 1f) < 0.01f)
            return src;
        var dst = new byte[src.Length];
        for (var i = 0; i < src.Length; i += 4)
        {
            dst[i + 0] = (byte)Math.Clamp((int)(src[i + 0] * tint.X), 0, 255);
            dst[i + 1] = (byte)Math.Clamp((int)(src[i + 1] * tint.Y), 0, 255);
            dst[i + 2] = (byte)Math.Clamp((int)(src[i + 2] * tint.Z), 0, 255);
            dst[i + 3] = src[i + 3];
        }
        return dst;
    }

    private static byte[] ExtractChannelGrayscaleRgba(byte[] src, int channelIdx)
    {
        var dst = new byte[src.Length];
        var ch = Math.Clamp(channelIdx, 0, 3);
        for (var i = 0; i < src.Length; i += 4)
        {
            var v = src[i + ch];
            dst[i + 0] = v;
            dst[i + 1] = v;
            dst[i + 2] = v;
            dst[i + 3] = 255;
        }
        return dst;
    }

    public static async Task<(string UsdFilePath, int MeshCount, int TextureCount)> ExportAsync(
        RenderingXContext context,
        Scene scene,
        string outputUsdPath,
        UsdExportOptions options,
        Action<double, string>? onProgress = null)
    {
        var outDir = Path.GetDirectoryName(outputUsdPath)!;
        var texDir = Path.Combine(outDir, "textures");
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(texDir);

        onProgress?.Invoke(5, "Capturing scene geometry & materials from GPU...");

        var capturedGeoms = new List<CapturedGeometry>();
        var capturedMats = new List<CapturedMaterial>();
        var capturedInstances = new List<CapturedInstance>();
        var rawTerrainLayerTextures = new List<(string Name, CapturedTexture Tex)>();
        var terrainMin = new Vector3(float.MaxValue);
        var terrainMax = new Vector3(float.MinValue);
        var hasTerrainBounds = false;

        // 1. Read back unique GPU geometries & unique textures on the GL thread
        var glTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.EnqueueCommand(() =>
        {
            try
            {
                var ms = scene.ActorManager.GetSystem<MeshRenderSystem>();
                if (ms is null) return;
                var snapshot = ms.GetSceneExportSnapshot();

                var geomMap = new Dictionary<SharedStaticMeshGeometry, int>();
                var matMap = new Dictionary<RenderMaterial, int>();
                var texReadCache = new Dictionary<Texture2D, CapturedTexture?>();

                CapturedTexture? ReadTexCached(Texture2D? t)
                {
                    if (t is null || t.TextureHandle == 0 || t.Width <= 1 || t.Height <= 1) return null;
                    if (texReadCache.TryGetValue(t, out var cached)) return cached;
                    var px = t.ReadRgba8Pixels();
                    var cap = px is not null ? new CapturedTexture { Width = t.Width, Height = t.Height, Rgba = px } : null;
                    texReadCache[t] = cap;
                    return cap;
                }

                for (var i = 0; i < snapshot.Count; i++)
                {
                    var item = snapshot[i];
                    if (item.IsLandscape && !options.IncludeTerrain) continue;
                    if (!item.IsLandscape && !options.IncludeModels) continue;
                    if (!item.IsLandscape && !options.IncludeHlods && item.HlodLevel > 0) continue;

                    var geom = item.Renderer.SharedGeometry;
                    if (geom is null) continue;

                    if (item.IsLandscape)
                    {
                        var bMin = geom.BoundingBox.Min;
                        var bMax = geom.BoundingBox.Max;
                        var wMin = Vector3.TransformPosition(new Vector3(bMin.X * 0.01f, bMin.Z * 0.01f, bMin.Y * 0.01f), item.WorldMatrix);
                        var wMax = Vector3.TransformPosition(new Vector3(bMax.X * 0.01f, bMax.Z * 0.01f, bMax.Y * 0.01f), item.WorldMatrix);
                        terrainMin = Vector3.ComponentMin(terrainMin, Vector3.ComponentMin(wMin, wMax));
                        terrainMax = Vector3.ComponentMax(terrainMax, Vector3.ComponentMax(wMin, wMax));
                        hasTerrainBounds = true;
                    }

                    if (!geomMap.TryGetValue(geom, out var geomId))
                    {
                        if (!geom.TryReadBackGeometry(out var verts, out var inds))
                            continue;
                        geomId = capturedGeoms.Count;
                        geomMap[geom] = geomId;
                        capturedGeoms.Add(new CapturedGeometry
                        {
                            Id = geomId,
                            SafeName = SanitizeUsdIdent($"{item.Name}_G{geomId}", "G_"),
                            Vertices = verts,
                            Indices = inds,
                            Sections = [.. geom.Sections]
                        });
                    }

                    var mats = item.Renderer.Materials;
                    var matIds = new int[mats.Length];
                    for (var mi = 0; mi < mats.Length; mi++)
                    {
                        var mat = mats[mi];
                        if (mat is null) { matIds[mi] = -1; continue; }

                        if (item.IsLandscape && options.TerrainTextureMode == 1)
                        {
                            // Raw Unbaked Weightlayers: capture terrain layer diffuse & mask textures
                            for (var li = 0; li < mat.Diffuse.Length; li++)
                            {
                                var lt = ReadTexCached(mat.Diffuse[li]);
                                if (lt is not null && !rawTerrainLayerTextures.Any(x => ReferenceEquals(x.Tex, lt)))
                                    rawTerrainLayerTextures.Add(($"Terrain_Layer{li}_{rawTerrainLayerTextures.Count}", lt));
                            }
                            if (mat.OpacityMask is not null)
                            {
                                var wt = ReadTexCached(mat.OpacityMask);
                                if (wt is not null && !rawTerrainLayerTextures.Any(x => ReferenceEquals(x.Tex, wt)))
                                    rawTerrainLayerTextures.Add(($"Terrain_WeightMask_{rawTerrainLayerTextures.Count}", wt));
                            }
                        }

                        if (!matMap.TryGetValue(mat, out var matId))
                        {
                            matId = capturedMats.Count;
                            matMap[mat] = matId;
                            var cm = new CapturedMaterial
                            {
                                Id = matId,
                                SafeName = SanitizeUsdIdent($"{mat.SourceName}_M{matId}", "M_"),
                                BaseColorTint = mat.BaseColorTint,
                                IsMasked = mat.IsMasked,
                                IsTranslucent = mat.IsTranslucent,
                                AlphaCutoff = mat.AlphaCutoff,
                                SpecularMaskLayout = mat.SpecularMaskLayout,
                                OpacityMaskChannel = mat.OpacityMaskChannel
                            };
                            if (!item.IsLandscape && options.ExportModelTextures)
                            {
                                cm.Diffuse = ReadTexCached(mat.Diffuse[0]);
                                if (options.FullPbrChannels)
                                {
                                    cm.Normal = ReadTexCached(mat.Normals[0]);
                                    cm.Specular = ReadTexCached(mat.SpecularMasks[0]);
                                    if (mat.IsMasked || mat.IsTranslucent)
                                        cm.Opacity = ReadTexCached(mat.OpacityMask);
                                }
                            }
                            capturedMats.Add(cm);
                        }
                        matIds[mi] = matId;
                    }

                    capturedInstances.Add(new CapturedInstance
                    {
                        SafeName = SanitizeUsdIdent($"{item.Name}_{capturedInstances.Count}", "I_"),
                        GeomId = geomId,
                        MaterialIds = matIds,
                        WorldMatrix = item.WorldMatrix,
                        IsLandscape = item.IsLandscape
                    });
                }

                // Also capture ActiveRvtTexture if raw terrain layers are requested
                if (options.IncludeTerrain && options.TerrainTextureMode == 1 && Scene.ActiveRvtTexture is not null)
                {
                    var rvtCap = ReadTexCached(Scene.ActiveRvtTexture);
                    if (rvtCap is not null)
                        rawTerrainLayerTextures.Add(("Terrain_RVT_BiomeMap", rvtCap));
                }
            }
            finally { glTcs.TrySetResult(); }
        });
        await glTcs.Task;

        // 2. If Terrain Baked Texture is requested (default), capture exact viewport-shaded orthographic terrain texture!
        string? bakedTerrainRelPath = null;
        var savedTextures = 0;
        if (options.IncludeTerrain && options.TerrainTextureMode == 0 && hasTerrainBounds && scene.ActiveCamera is { } cam)
        {
            onProgress?.Invoke(28, $"Baking {options.TerrainBakedResolution}x{options.TerrainBakedResolution} terrain texture (slope + weights + viewport settings)...");
            var rs = scene.RenderSettings;
            var oldViewMode = rs.ViewMode;
            var oldWater = rs.ShowWater;
            var oldFog = rs.EnableFog;
            var oldAo = rs.EnableAmbientOcclusion;
            var oldShadows = rs.EnableShadows;
            var oldFoliage = rs.ShowGeneratedTerrainFoliage;
            var oldSky = rs.EnableSkyClouds;
            var oldOrtho = cam.UseOrthographic;
            var oldOrthoHalf = cam.OrthoHalfHeight;
            var oldOrthoUp = cam.OrthoUpOverride;
            var oldPos = cam.Transform.Position;
            var oldFwd = cam.Forward;

            var tCenter = (terrainMin + terrainMax) * 0.5f;
            var tSpan = MathF.Max(terrainMax.X - terrainMin.X, terrainMax.Z - terrainMin.Z);
            var tHalf = MathF.Max(tSpan * 0.5f, 50f);

            var prepTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            context.EnqueueCommand(() =>
            {
                try
                {
                    rs.ViewMode = ERenderViewMode.Unlit;
                    rs.ShowWater = false;
                    rs.EnableFog = false;
                    rs.EnableAmbientOcclusion = false;
                    rs.EnableShadows = false;
                    rs.ShowGeneratedTerrainFoliage = false;
                    rs.EnableSkyClouds = false;

                    cam.UseOrthographic = true;
                    cam.OrthoHalfHeight = tHalf;
                    cam.OrthoUpOverride = new Vector3(0f, 0f, -1f);
                    cam.Transform.Position = new Vector3(tCenter.X, terrainMax.Y + 400f, tCenter.Z);
                    cam.Forward = new Vector3(0f, -1f, 0f);
                }
                finally { prepTcs.TrySetResult(); }
            });
            await prepTcs.Task;

            var bakeRes = Math.Clamp(options.TerrainBakedResolution, 512, 4096);
            var (rgba, w, h) = await context.CaptureOffscreenAsync(bakeRes, bakeRes);

            var restoreTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            context.EnqueueCommand(() =>
            {
                try
                {
                    rs.ViewMode = oldViewMode;
                    rs.ShowWater = oldWater;
                    rs.EnableFog = oldFog;
                    rs.EnableAmbientOcclusion = oldAo;
                    rs.EnableShadows = oldShadows;
                    rs.ShowGeneratedTerrainFoliage = oldFoliage;
                    rs.EnableSkyClouds = oldSky;

                    cam.UseOrthographic = oldOrtho;
                    cam.OrthoHalfHeight = oldOrthoHalf;
                    cam.OrthoUpOverride = oldOrthoUp;
                    cam.Transform.Position = oldPos;
                    cam.Forward = oldFwd;
                }
                finally { restoreTcs.TrySetResult(); }
            });
            await restoreTcs.Task;

            var bakedPath = Path.Combine(texDir, "Terrain_Baked_BaseColor.png");
            await Task.Run(() => SaveResizedPng(rgba, w, h, bakeRes, bakedPath, flipY: true));
            bakedTerrainRelPath = "textures/Terrain_Baked_BaseColor.png";
            savedTextures++;
        }

        // 3. Encode & save model textures + raw terrain weightlayers in parallel on CPU threads
        onProgress?.Invoke(45, $"Encoding textures ({options.ModelTextureResolution}px)...");
        await Task.Run(() =>
        {
            if (options.ExportModelTextures)
            {
                var texRes = Math.Clamp(options.ModelTextureResolution, 256, 4096);
                Parallel.ForEach(capturedMats, cm =>
                {
                    if (cm.Diffuse is { } diff)
                    {
                        var tinted = ApplyTintToRgba(diff.Rgba, cm.BaseColorTint);
                        var fileName = $"{cm.SafeName}_BaseColor.png";
                        SaveResizedPng(tinted, diff.Width, diff.Height, texRes, Path.Combine(texDir, fileName));
                        cm.DiffuseRelPath = $"textures/{fileName}";
                        System.Threading.Interlocked.Increment(ref savedTextures);
                    }
                    if (options.FullPbrChannels)
                    {
                        if (cm.Specular is { } spec)
                        {
                            // SpecularMaskLayout: 0=FN SMR (R=Spec, G=Metal, B=Rough), 1=ORM (R=AO, G=Rough, B=Metal), 2=MRA (R=Metal, G=Rough, B=AO)
                            var roughCh = cm.SpecularMaskLayout == 0 ? 2 : 1;
                            var metalCh = cm.SpecularMaskLayout == 0 ? 1 : (cm.SpecularMaskLayout == 1 ? 2 : 0);
                            var roughFile = $"{cm.SafeName}_Roughness.png";
                            var metalFile = $"{cm.SafeName}_Metallic.png";
                            SaveResizedPng(ExtractChannelGrayscaleRgba(spec.Rgba, roughCh), spec.Width, spec.Height, texRes, Path.Combine(texDir, roughFile));
                            SaveResizedPng(ExtractChannelGrayscaleRgba(spec.Rgba, metalCh), spec.Width, spec.Height, texRes, Path.Combine(texDir, metalFile));
                            cm.RoughnessRelPath = $"textures/{roughFile}";
                            cm.MetallicRelPath = $"textures/{metalFile}";
                            System.Threading.Interlocked.Add(ref savedTextures, 2);
                        }
                        if (cm.Normal is { } norm)
                        {
                            var normFile = $"{cm.SafeName}_Normal.png";
                            SaveResizedPng(norm.Rgba, norm.Width, norm.Height, texRes, Path.Combine(texDir, normFile));
                            cm.NormalRelPath = $"textures/{normFile}";
                            System.Threading.Interlocked.Increment(ref savedTextures);
                        }
                        if (cm.Opacity is { } op)
                        {
                            var opFile = $"{cm.SafeName}_Opacity.png";
                            SaveResizedPng(ExtractChannelGrayscaleRgba(op.Rgba, cm.OpacityMaskChannel), op.Width, op.Height, texRes, Path.Combine(texDir, opFile));
                            cm.OpacityRelPath = $"textures/{opFile}";
                            System.Threading.Interlocked.Increment(ref savedTextures);
                        }
                    }
                });
            }

            if (rawTerrainLayerTextures.Count > 0)
            {
                var rawDir = Path.Combine(texDir, "terrain_layers");
                Directory.CreateDirectory(rawDir);
                foreach (var (name, tex) in rawTerrainLayerTextures)
                {
                    SaveResizedPng(tex.Rgba, tex.Width, tex.Height, 2048, Path.Combine(rawDir, $"{SanitizeUsdIdent(name, "TL_")}.png"));
                    System.Threading.Interlocked.Increment(ref savedTextures);
                }
            }
        });

        // 4. Write clean, standards-compliant OpenUSD 1.0 (.usda)
        onProgress?.Invoke(75, "Writing OpenUSD (.usda) scene hierarchy...");
        await Task.Run(() =>
        {
            using var sw = new StreamWriter(outputUsdPath, false, new UTF8Encoding(false), 1 << 20);
            sw.WriteLine("#usda 1.0");
            sw.WriteLine("(");
            sw.WriteLine("    defaultPrim = \"World\"");
            sw.WriteLine("    metersPerUnit = 1");
            sw.WriteLine("    upAxis = \"Y\"");
            sw.WriteLine("    doc = \"Exported by Fajkpes 3D Viewer (OpenUSD 1.0)\"");
            sw.WriteLine(")");
            sw.WriteLine();
            sw.WriteLine("def Xform \"World\"");
            sw.WriteLine("{");

            // Materials scope
            sw.WriteLine("    def Scope \"Materials\"");
            sw.WriteLine("    {");

            if (bakedTerrainRelPath is not null)
            {
                WriteUsdPreviewMaterial(sw, "Mat_Terrain_Baked", Vector3.One, bakedTerrainRelPath, null, null, null, null, false, 0.33f);
            }
            foreach (var cm in capturedMats)
            {
                WriteUsdPreviewMaterial(sw, cm.SafeName, cm.BaseColorTint, cm.DiffuseRelPath, cm.RoughnessRelPath, cm.MetallicRelPath, cm.NormalRelPath, cm.OpacityRelPath, cm.IsMasked, cm.AlphaCutoff);
            }
            sw.WriteLine("    }");
            sw.WriteLine();

            // Prototypes (deduplicated unique meshes)
            sw.WriteLine("    class \"_Prototypes\"");
            sw.WriteLine("    {");
            for (var gi = 0; gi < capturedGeoms.Count; gi++)
            {
                var g = capturedGeoms[gi];
                WriteUsdMeshPrototype(sw, g);
            }
            sw.WriteLine("    }");
            sw.WriteLine();

            // Terrain instances
            var terrainInsts = capturedInstances.Where(x => x.IsLandscape).ToList();
            if (terrainInsts.Count > 0)
            {
                sw.WriteLine("    def Xform \"Terrain\"");
                sw.WriteLine("    {");
                var tCenter = (terrainMin + terrainMax) * 0.5f;
                var tSpan = MathF.Max(terrainMax.X - terrainMin.X, terrainMax.Z - terrainMin.Z);
                var tHalf = MathF.Max(tSpan * 0.5f, 50f);
                foreach (var ti in terrainInsts)
                {
                    var g = capturedGeoms[ti.GeomId];
                    WriteTerrainMeshWithBakedUv(sw, ti.SafeName, g, ti.WorldMatrix, tCenter, tHalf, bakedTerrainRelPath is not null ? "/World/Materials/Mat_Terrain_Baked" : null);
                }
                sw.WriteLine("    }");
                sw.WriteLine();
            }

            // Prop / Model instances referencing _Prototypes
            var modelInsts = capturedInstances.Where(x => !x.IsLandscape).ToList();
            if (modelInsts.Count > 0)
            {
                sw.WriteLine("    def Xform \"Models\"");
                sw.WriteLine("    {");
                foreach (var inst in modelInsts)
                {
                    var g = capturedGeoms[inst.GeomId];
                    var primaryMatPath = (inst.MaterialIds.Length > 0 && inst.MaterialIds[0] >= 0)
                        ? $"/World/Materials/{capturedMats[inst.MaterialIds[0]].SafeName}"
                        : null;
                    sw.WriteLine($"        def Mesh \"{inst.SafeName}\" (");
                    sw.WriteLine($"            prepend references = </World/_Prototypes/{g.SafeName}>");
                    sw.WriteLine("        )");
                    sw.WriteLine("        {");
                    var m = inst.WorldMatrix;
                    sw.WriteLine(string.Format(Inv,
                        "            matrix4d xformOp:transform = ( ({0:G6}, {1:G6}, {2:G6}, {3:G6}), ({4:G6}, {5:G6}, {6:G6}, {7:G6}), ({8:G6}, {9:G6}, {10:G6}, {11:G6}), ({12:G6}, {13:G6}, {14:G6}, {15:G6}) )",
                        m.M11, m.M12, m.M13, m.M14,
                        m.M21, m.M22, m.M23, m.M24,
                        m.M31, m.M32, m.M33, m.M34,
                        m.M41, m.M42, m.M43, m.M44));
                    sw.WriteLine("            uniform token[] xformOpOrder = [\"xformOp:transform\"]");
                    if (primaryMatPath is not null)
                        sw.WriteLine($"            rel material:binding = <{primaryMatPath}>");
                    sw.WriteLine("        }");
                }
                sw.WriteLine("    }");
            }

            sw.WriteLine("}");
        });

        onProgress?.Invoke(100, $"USD exported: {capturedInstances.Count} meshes, {savedTextures} textures");
        return (outputUsdPath, capturedInstances.Count, savedTextures);
    }

    private static void WriteUsdPreviewMaterial(
        StreamWriter sw,
        string matName,
        Vector3 tint,
        string? diffuseRel,
        string? roughRel,
        string? metalRel,
        string? normalRel,
        string? opacityRel,
        bool isMasked,
        float alphaCutoff)
    {
        sw.WriteLine($"        def Material \"{matName}\"");
        sw.WriteLine("        {");
        sw.WriteLine($"            token outputs:surface.connect = </World/Materials/{matName}/PreviewSurface.outputs:surface>");
        sw.WriteLine("            def Shader \"PreviewSurface\"");
        sw.WriteLine("            {");
        sw.WriteLine("                uniform token info:id = \"UsdPreviewSurface\"");
        if (diffuseRel is not null)
            sw.WriteLine($"                color3f inputs:diffuseColor.connect = </World/Materials/{matName}/TexDiffuse.outputs:rgb>");
        else
            sw.WriteLine(string.Format(Inv, "                color3f inputs:diffuseColor = ({0:F4}, {1:F4}, {2:F4})", tint.X, tint.Y, tint.Z));

        if (roughRel is not null)
            sw.WriteLine($"                float inputs:roughness.connect = </World/Materials/{matName}/TexRoughness.outputs:r>");
        else
            sw.WriteLine("                float inputs:roughness = 0.65");

        if (metalRel is not null)
            sw.WriteLine($"                float inputs:metallic.connect = </World/Materials/{matName}/TexMetallic.outputs:r>");
        else
            sw.WriteLine("                float inputs:metallic = 0.0");

        if (normalRel is not null)
            sw.WriteLine($"                normal3f inputs:normal.connect = </World/Materials/{matName}/TexNormal.outputs:rgb>");

        if (opacityRel is not null)
            sw.WriteLine($"                float inputs:opacity.connect = </World/Materials/{matName}/TexOpacity.outputs:r>");
        else if (isMasked && diffuseRel is not null)
            sw.WriteLine($"                float inputs:opacity.connect = </World/Materials/{matName}/TexDiffuse.outputs:a>");

        if (isMasked)
            sw.WriteLine(string.Format(Inv, "                float inputs:opacityThreshold = {0:F3}", alphaCutoff));

        sw.WriteLine("                token outputs:surface");
        sw.WriteLine("            }");

        if (diffuseRel is not null || roughRel is not null || metalRel is not null || normalRel is not null || opacityRel is not null)
        {
            sw.WriteLine("            def Shader \"UVReader\"");
            sw.WriteLine("            {");
            sw.WriteLine("                uniform token info:id = \"UsdPrimvarReader_float2\"");
            sw.WriteLine("                string inputs:varname = \"st\"");
            sw.WriteLine("                float2 outputs:result");
            sw.WriteLine("            }");
        }

        void WriteTexNode(string nodeName, string relPath, string colorSpace, bool hasAlpha = false)
        {
            sw.WriteLine($"            def Shader \"{nodeName}\"");
            sw.WriteLine("            {");
            sw.WriteLine("                uniform token info:id = \"UsdUVTexture\"");
            sw.WriteLine($"                asset inputs:file = @./{relPath}@");
            sw.WriteLine($"                token inputs:sourceColorSpace = \"{colorSpace}\"");
            sw.WriteLine($"                float2 inputs:st.connect = </World/Materials/{matName}/UVReader.outputs:result>");
            sw.WriteLine("                float3 outputs:rgb");
            if (hasAlpha) sw.WriteLine("                float outputs:a");
            else sw.WriteLine("                float outputs:r");
            sw.WriteLine("            }");
        }

        if (diffuseRel is not null) WriteTexNode("TexDiffuse", diffuseRel, "sRGB", hasAlpha: true);
        if (roughRel is not null) WriteTexNode("TexRoughness", roughRel, "raw");
        if (metalRel is not null) WriteTexNode("TexMetallic", metalRel, "raw");
        if (normalRel is not null) WriteTexNode("TexNormal", normalRel, "raw");
        if (opacityRel is not null) WriteTexNode("TexOpacity", opacityRel, "raw");

        sw.WriteLine("        }");
    }

    private static void WriteUsdMeshPrototype(StreamWriter sw, CapturedGeometry g)
    {
        var stride = StaticMeshMegaBuffer.FloatsPerVertex;
        var vertCount = g.Vertices.Length / stride;
        var triCount = g.Indices.Length / 3;
        sw.WriteLine($"        def Mesh \"{g.SafeName}\"");
        sw.WriteLine("        {");
        sw.Write("            int[] faceVertexCounts = [");
        for (var t = 0; t < triCount; t++)
        {
            if (t > 0) sw.Write(',');
            sw.Write('3');
        }
        sw.WriteLine("]");

        sw.Write("            int[] faceVertexIndices = [");
        for (var i = 0; i < triCount * 3; i++)
        {
            if (i > 0) sw.Write(',');
            sw.Write(g.Indices[i]);
        }
        sw.WriteLine("]");

        sw.Write("            point3f[] points = [");
        for (var v = 0; v < vertCount; v++)
        {
            if (v > 0) sw.Write(',');
            var b = v * stride;
            sw.Write(string.Format(Inv, "({0:G6},{1:G6},{2:G6})", g.Vertices[b], g.Vertices[b + 1], g.Vertices[b + 2]));
        }
        sw.WriteLine("]");

        sw.Write("            normal3f[] normals = [");
        for (var v = 0; v < vertCount; v++)
        {
            if (v > 0) sw.Write(',');
            var b = v * stride;
            var n = StaticMeshMegaBuffer.UnpackInt2101010RevFromFloat(g.Vertices[b + 3]);
            sw.Write(string.Format(Inv, "({0:G5},{1:G5},{2:G5})", n.X, n.Y, n.Z));
        }
        sw.WriteLine("] (interpolation = \"vertex\")");

        sw.Write("            texCoord2f[] primvars:st = [");
        for (var v = 0; v < vertCount; v++)
        {
            if (v > 0) sw.Write(',');
            var b = v * stride;
            sw.Write(string.Format(Inv, "({0:G5},{1:G5})", g.Vertices[b + 5], 1.0f - g.Vertices[b + 6]));
        }
        sw.WriteLine("] (interpolation = \"vertex\")");
        sw.WriteLine("        }");
    }

    private static void WriteTerrainMeshWithBakedUv(
        StreamWriter sw,
        string name,
        CapturedGeometry g,
        Matrix4 worldMat,
        Vector3 tCenter,
        float tHalf,
        string? bakedMatPath)
    {
        var stride = StaticMeshMegaBuffer.FloatsPerVertex;
        var vertCount = g.Vertices.Length / stride;
        var triCount = g.Indices.Length / 3;
        var invSpan = 1.0f / MathF.Max(tHalf * 2.0f, 1.0f);

        sw.WriteLine($"        def Mesh \"{name}\"");
        sw.WriteLine("        {");
        if (bakedMatPath is not null)
            sw.WriteLine($"            rel material:binding = <{bakedMatPath}>");

        sw.Write("            int[] faceVertexCounts = [");
        for (var t = 0; t < triCount; t++) { if (t > 0) sw.Write(','); sw.Write('3'); }
        sw.WriteLine("]");

        sw.Write("            int[] faceVertexIndices = [");
        for (var i = 0; i < triCount * 3; i++) { if (i > 0) sw.Write(','); sw.Write(g.Indices[i]); }
        sw.WriteLine("]");

        sw.Write("            point3f[] points = [");
        for (var v = 0; v < vertCount; v++)
        {
            if (v > 0) sw.Write(',');
            var b = v * stride;
            var wp = Vector3.TransformPosition(new Vector3(g.Vertices[b], g.Vertices[b + 1], g.Vertices[b + 2]), worldMat);
            sw.Write(string.Format(Inv, "({0:G6},{1:G6},{2:G6})", wp.X, wp.Y, wp.Z));
        }
        sw.WriteLine("]");

        sw.Write("            normal3f[] normals = [");
        for (var v = 0; v < vertCount; v++)
        {
            if (v > 0) sw.Write(',');
            var b = v * stride;
            var n = StaticMeshMegaBuffer.UnpackInt2101010RevFromFloat(g.Vertices[b + 3]);
            sw.Write(string.Format(Inv, "({0:G5},{1:G5},{2:G5})", n.X, n.Y, n.Z));
        }
        sw.WriteLine("] (interpolation = \"vertex\")");

        sw.Write("            texCoord2f[] primvars:st = [");
        for (var v = 0; v < vertCount; v++)
        {
            if (v > 0) sw.Write(',');
            var b = v * stride;
            var wp = Vector3.TransformPosition(new Vector3(g.Vertices[b], g.Vertices[b + 1], g.Vertices[b + 2]), worldMat);
            var u = Math.Clamp((wp.X - (tCenter.X - tHalf)) * invSpan, 0f, 1f);
            var vv = Math.Clamp(1.0f - (wp.Z - (tCenter.Z - tHalf)) * invSpan, 0f, 1f);
            sw.Write(string.Format(Inv, "({0:G5},{1:G5})", u, vv));
        }
        sw.WriteLine("] (interpolation = \"vertex\")");
        sw.WriteLine("        }");
    }
}
