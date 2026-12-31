using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Animation.CurveExpression;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse_Conversion.Textures;
using FluentAvalonia.UI.Controls;
using FortnitePorting.Application;
using FortnitePorting.CUE4Parse.Models.Fortnite.Enums;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Extensions;
using FortnitePorting.Framework;
using FortnitePorting.Models.Map;
using FortnitePorting.Models.Rendering;
using FortnitePorting.Models.Viewers;
using FortnitePorting.Rendering;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Animation.Montage;
using FortnitePorting.Rendering.Animation.Pose;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Core;
using FortnitePorting.Rendering.Systems;
using FortnitePorting.Services;
using FortnitePorting.Windows;
using Material.Icons;
using OpenTK.Mathematics;
using Serilog;
using RenderMaterial = FortnitePorting.Rendering.Materials.Material;

namespace FortnitePorting.WindowModels;

public partial class ModelPreviewWindowModel
{
    private static unsafe FortnitePorting.Rendering.Data.Textures.Texture2D? CreateCleanedFieldGuideTexture(UTexture2D fgTex)
    {
        try
        {
            var decoded = fgTex.Decode(512);
            if (decoded is null) return null;
            using var sk = decoded.ToSkBitmap();
            var w = sk.Width;
            var h = sk.Height;
            if (w < 4 || h < 4 || w > 1024 || h > 1024) return null;

            var src = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var px = sk.GetPixel(x, y);
                    var o = (y * w + x) * 4;
                    src[o + 0] = px.Red;
                    src[o + 1] = px.Green;
                    src[o + 2] = px.Blue;
                    src[o + 3] = px.Alpha;
                }
            }

            static int CircDiff(int g1, int g2)
            {
                var d = Math.Abs(g1 - g2);
                return Math.Min(d, 256 - d);
            }

            // Repair baked bilinear ridge pixels in T_*_BiomeC_FieldGuide_* (e.g. G=156 between G=219 and G=93)
            // while keeping R (SDF) 100% untouched. Homogeneous cell interiors seed a clean nearest-center flood.
            var count = w * h;
            var seed = new bool[count];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var i = y * w + x;
                    var o = i * 4;
                    int r = src[o], g = src[o + 1], b = src[o + 2], a = src[o + 3];
                    if (r < 24) continue;
                    var ok = true;
                    ReadOnlySpan<(int dx, int dy)> dirs = [(-1, 0), (1, 0), (0, -1), (0, 1)];
                    foreach (var (dx, dy) in dirs)
                    {
                        var nx = x + dx;
                        var ny = y + dy;
                        if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                        var no = (ny * w + nx) * 4;
                        if (src[no] < 24) continue;
                        if (Math.Abs(src[no + 2] - b) > 1 || Math.Abs(src[no + 3] - a) > 1 || CircDiff(src[no + 1], g) > 5)
                        {
                            ok = false;
                            break;
                        }
                    }
                    seed[i] = ok;
                }
            }

            var dst = new byte[src.Length];
            System.Buffer.BlockCopy(src, 0, dst, 0, src.Length);
            var filled = (bool[])seed.Clone();
            var nextDst = new byte[src.Length];
            var nextFilled = new bool[count];

            for (var iter = 0; iter < 12; iter++)
            {
                System.Buffer.BlockCopy(dst, 0, nextDst, 0, dst.Length);
                Array.Copy(filled, nextFilled, count);
                var changed = false;
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var i = y * w + x;
                        var o = i * 4;
                        if (filled[i] || src[o] == 0) continue;
                        int b = src[o + 2], a = src[o + 3];
                        var bestScore = double.MaxValue;
                        int bestG = 0, bestB = 0, bestA = 0;
                        var found = false;
                        for (var dy = -1; dy <= 1; dy++)
                        {
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                if (dx == 0 && dy == 0) continue;
                                var nx = x + dx;
                                var ny = y + dy;
                                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                                var ni = ny * w + nx;
                                if (!filled[ni]) continue;
                                var no = ni * 4;
                                int nr = dst[no], ng = dst[no + 1], nb = dst[no + 2], na = dst[no + 3];
                                var baDist = (nb - b) * (nb - b) + (na - a) * (na - a);
                                var spDist = dx * dx + dy * dy;
                                var score = baDist * 4.0 + spDist * 10.0 - nr * 0.05;
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestG = ng; bestB = nb; bestA = na;
                                    found = true;
                                }
                            }
                        }
                        if (found)
                        {
                            nextDst[o + 1] = (byte)bestG;
                            nextDst[o + 2] = (byte)bestB;
                            nextDst[o + 3] = (byte)bestA;
                            nextFilled[i] = true;
                            changed = true;
                        }
                    }
                }
                (dst, nextDst) = (nextDst, dst);
                (filled, nextFilled) = (nextFilled, filled);
                if (!changed) break;
            }

            // 4-connected BFS per farm bed (R >= 24) to unify (G, B, A) across each connected plot!
            // Eliminates +/-1 byte steps in B/A that jump fieldCenterXZ by 2.685m and create wavy horizontal seams.
            var visited = new bool[count];
            var queue = new Queue<int>(256);
            var comp = new List<int>(256);
            ReadOnlySpan<(int dx, int dy)> bfsDirs = [(-1, 0), (1, 0), (0, -1), (0, 1)];
            var unifiedBeds = 0;
            for (var startY = 0; startY < h; startY++)
            {
                for (var startX = 0; startX < w; startX++)
                {
                    var si = startY * w + startX;
                    if (visited[si] || src[si * 4] < 24) continue;
                    visited[si] = true;
                    queue.Clear();
                    comp.Clear();
                    queue.Enqueue(si);
                    double sinG = 0, cosG = 0, sumB = 0, sumA = 0;
                    while (queue.Count > 0)
                    {
                        var cur = queue.Dequeue();
                        comp.Add(cur);
                        var co = cur * 4;
                        int cg = dst[co + 1], cb = dst[co + 2], ca = dst[co + 3];
                        var ang = cg * (Math.PI * 2.0 / 256.0);
                        sinG += Math.Sin(ang);
                        cosG += Math.Cos(ang);
                        sumB += cb;
                        sumA += ca;
                        var cx = cur % w;
                        var cy = cur / w;
                        foreach (var (dx, dy) in bfsDirs)
                        {
                            var nx = cx + dx;
                            var ny = cy + dy;
                            if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                            var ni = ny * w + nx;
                            if (visited[ni] || src[ni * 4] < 24) continue;
                            var no = ni * 4;
                            if (CircDiff(dst[no + 1], cg) <= 8 && Math.Abs(dst[no + 2] - cb) <= 2 && Math.Abs(dst[no + 3] - ca) <= 2)
                            {
                                visited[ni] = true;
                                queue.Enqueue(ni);
                            }
                        }
                    }
                    if (comp.Count >= 4)
                    {
                        var avgAng = Math.Atan2(sinG, cosG);
                        if (avgAng < 0) avgAng += Math.PI * 2.0;
                        var uG = (byte)(Math.Round(avgAng * (256.0 / (Math.PI * 2.0))) % 256.0);
                        var uB = (byte)Math.Clamp((int)Math.Round(sumB / comp.Count), 0, 255);
                        var uA = (byte)Math.Clamp((int)Math.Round(sumA / comp.Count), 0, 255);
                        for (var ci = 0; ci < comp.Count; ci++)
                        {
                            var co = comp[ci] * 4;
                            dst[co + 1] = uG;
                            dst[co + 2] = uB;
                            dst[co + 3] = uA;
                        }
                        unifiedBeds++;
                    }
                }
            }

            // Flood unified interior (R >= 24) outward into soft edge band (R in 1..23) for 4 iterations
            var edgeFilled = new bool[count];
            for (var i = 0; i < count; i++) edgeFilled[i] = src[i * 4] >= 24;
            for (var iter = 0; iter < 4; iter++)
            {
                System.Buffer.BlockCopy(dst, 0, nextDst, 0, dst.Length);
                Array.Copy(edgeFilled, nextFilled, count);
                var anyEdge = false;
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var i = y * w + x;
                        var o = i * 4;
                        if (edgeFilled[i] || src[o] == 0) continue;
                        var bestR = -1;
                        int bg = 0, bb = 0, ba = 0;
                        foreach (var (dx, dy) in bfsDirs)
                        {
                            var nx = x + dx;
                            var ny = y + dy;
                            if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                            var ni = ny * w + nx;
                            if (!edgeFilled[ni]) continue;
                            var no = ni * 4;
                            if (src[no] > bestR) { bestR = src[no]; bg = dst[no + 1]; bb = dst[no + 2]; ba = dst[no + 3]; }
                        }
                        if (bestR >= 0)
                        {
                            nextDst[o + 1] = (byte)bg;
                            nextDst[o + 2] = (byte)bb;
                            nextDst[o + 3] = (byte)ba;
                            nextFilled[i] = true;
                            anyEdge = true;
                        }
                    }
                }
                (dst, nextDst) = (nextDst, dst);
                (edgeFilled, nextFilled) = (nextFilled, edgeFilled);
                if (!anyEdge) break;
            }
            Log.Information("[TERRAIN] Cleaned FieldGuide '{Name}' ({W}x{H}): unifiedBeds={Beds}", fgTex.Name, w, h, unifiedBeds);

            return UploadLinearClampRgbaTexture(w, h, dst, fgTex.Name + "_Clean", OpenTK.Graphics.OpenGL.TextureUnit.Texture23);
        }
        catch (Exception ex)
        {
            Log.Warning("[TERRAIN] FieldGuide cleanup failed for '{Name}': {Msg}", fgTex.Name, ex.Message);
            return null;
        }
    }

    private static readonly float[] LinearToSrgbLut = BuildLinearToSrgbLut();
    private static float[] BuildLinearToSrgbLut()
    {
        var lut = new float[256];
        for (var i = 0; i < 256; i++)
            lut[i] = MathF.Pow(i / 255f, 1f / 2.2f);
        return lut;
    }

    private static (int W, int H, byte[] Rgba)? DecodeAndCleanFarmColorProj(UTexture2D fcTex)
    {
        try
        {
            var decoded = fcTex.Decode(512);
            if (decoded is null) return null;
            using var sk = decoded.ToSkBitmap();
            var w = sk.Width;
            var h = sk.Height;
            if (w < 4 || h < 4 || w > 1024 || h > 1024) return null;

            var src = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var px = sk.GetPixel(x, y);
                    var o = (y * w + x) * 4;
                    src[o + 0] = px.Red;
                    src[o + 1] = px.Green;
                    src[o + 2] = px.Blue;
                    src[o + 3] = px.Alpha;
                }
            }

            static int MaxRgb(byte[] buf, int o) => Math.Max(buf[o], Math.Max(buf[o + 1], buf[o + 2]));
            bool IsValid(byte[] buf, int x, int y) =>
                (uint)x < (uint)w && (uint)y < (uint)h && MaxRgb(buf, (y * w + x) * 4) >= 28;

            var dst = new byte[src.Length];
            System.Buffer.BlockCopy(src, 0, dst, 0, src.Length);
            var next = new byte[src.Length];
            var holesFilled = 0;

            // Morphologically close 1-2px interior (0,0,0) holes/cracks baked into FlowerColorProjection_Ch8
            for (var iter = 0; iter < 3; iter++)
            {
                System.Buffer.BlockCopy(dst, 0, next, 0, dst.Length);
                var iterFilled = 0;
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var o = (y * w + x) * 4;
                        if (MaxRgb(dst, o) >= 28) continue;
                        var opposite = (IsValid(dst, x - 1, y) && IsValid(dst, x + 1, y))
                                    || (IsValid(dst, x, y - 1) && IsValid(dst, x, y + 1))
                                    || (IsValid(dst, x - 1, y - 1) && IsValid(dst, x + 1, y + 1))
                                    || (IsValid(dst, x + 1, y - 1) && IsValid(dst, x - 1, y + 1));
                        int rSum = 0, gSum = 0, bSum = 0, nValid = 0;
                        for (var dy = -1; dy <= 1; dy++)
                        {
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                if ((dx | dy) == 0 || !IsValid(dst, x + dx, y + dy)) continue;
                                var no = ((y + dy) * w + (x + dx)) * 4;
                                rSum += dst[no];
                                gSum += dst[no + 1];
                                bSum += dst[no + 2];
                                nValid++;
                            }
                        }
                        if (nValid > 0 && (opposite || nValid >= 5))
                        {
                            next[o + 0] = (byte)(rSum / nValid);
                            next[o + 1] = (byte)(gSum / nValid);
                            next[o + 2] = (byte)(bSum / nValid);
                            next[o + 3] = 255;
                            iterFilled++;
                        }
                    }
                }
                (dst, next) = (next, dst);
                holesFilled += iterFilled;
                if (iterFilled == 0) break;
            }

            // Repair isolated DXT1-darkened interior pixels next to previously zeroed holes
            System.Buffer.BlockCopy(dst, 0, next, 0, dst.Length);
            var dimFixed = 0;
            for (var y = 1; y < h - 1; y++)
            {
                for (var x = 1; x < w - 1; x++)
                {
                    var o = (y * w + x) * 4;
                    var selfMax = MaxRgb(dst, o);
                    if (selfMax < 28) continue;
                    int rSum = 0, gSum = 0, bSum = 0, maxSum = 0, nValid = 0;
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if ((dx | dy) == 0 || !IsValid(dst, x + dx, y + dy)) continue;
                            var no = ((y + dy) * w + (x + dx)) * 4;
                            rSum += dst[no];
                            gSum += dst[no + 1];
                            bSum += dst[no + 2];
                            maxSum += MaxRgb(dst, no);
                            nValid++;
                        }
                    }
                    if (nValid >= 6)
                    {
                        var avgMax = maxSum / (float)nValid;
                        if (avgMax >= 80f && selfMax < avgMax * 0.45f)
                        {
                            next[o + 0] = (byte)(rSum / nValid);
                            next[o + 1] = (byte)(gSum / nValid);
                            next[o + 2] = (byte)(bSum / nValid);
                            next[o + 3] = 255;
                            dimFixed++;
                        }
                    }
                }
            }
            dst = next;

            Log.Information("[TERRAIN] Cleaned FarmColorProj '{Name}' ({W}x{H}): holesFilled={Holes}, dxtDimFixed={Dim}", fcTex.Name, w, h, holesFilled, dimFixed);
            return (w, h, dst);
        }
        catch (Exception ex)
        {
            Log.Warning("[TERRAIN] FarmColorProj cleanup failed for '{Name}': {Msg}", fcTex.Name, ex.Message);
            return null;
        }
    }

    private static FortnitePorting.Rendering.Data.Textures.Texture2D? CreateCleanedFarmColorProjTexture(UTexture2D fcTex, (int W, int H, byte[] Rgba)? precomputed = null)
    {
        var data = precomputed ?? DecodeAndCleanFarmColorProj(fcTex);
        if (data is not { } d) return null;
        return UploadLinearClampRgbaTexture(d.W, d.H, d.Rgba, fcTex.Name + "_Clean", OpenTK.Graphics.OpenGL.TextureUnit.Texture22);
    }

    private static FortnitePorting.Rendering.Data.Textures.Texture2D UploadLinearClampRgbaTexture(
        int w, int h, byte[] rgba, string debugName, OpenTK.Graphics.OpenGL.TextureUnit invalidateUnit)
    {
        var tex = new FortnitePorting.Rendering.Data.Textures.Texture2D(
            w, h, rgba,
            OpenTK.Graphics.OpenGL.InternalFormat.Rgba8,
            OpenTK.Graphics.OpenGL.PixelFormat.Rgba,
            OpenTK.Graphics.OpenGL.PixelType.UnsignedByte)
        {
            IsNonDiffuse = true,
            DebugName = debugName
        };
        tex.Generate();
        tex.Bind();
        OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureBaseLevel, 0);
        OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureMaxLevel, 0);
        OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureMinFilter, (int)OpenTK.Graphics.OpenGL.TextureMinFilter.Linear);
        OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureMagFilter, (int)OpenTK.Graphics.OpenGL.TextureMagFilter.Linear);
        OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureWrapS, (int)OpenTK.Graphics.OpenGL.TextureWrapMode.ClampToEdge);
        OpenTK.Graphics.OpenGL.GL.TexParameteri(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, OpenTK.Graphics.OpenGL.TextureParameterName.TextureWrapT, (int)OpenTK.Graphics.OpenGL.TextureWrapMode.ClampToEdge);
        OpenTK.Graphics.OpenGL.GL.BindTexture(OpenTK.Graphics.OpenGL.TextureTarget.Texture2d, 0);
        FortnitePorting.Rendering.Data.Textures.Texture.InvalidateUnit(invalidateUnit);
        return tex;
    }

}
