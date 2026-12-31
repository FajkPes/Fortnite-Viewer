using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Textures;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Types;
using FortnitePorting.Models.Map;
using FortnitePorting.Rendering.Actors;
using FortnitePorting.Rendering.Cache;
using FortnitePorting.Rendering.Components.Mesh;
using FortnitePorting.Rendering.Components.Rendering;
using FortnitePorting.Rendering.Renderers;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.WindowModels;
using FortnitePorting.Windows;
using Newtonsoft.Json;
using OpenTK.Mathematics;
using Serilog;
using SkiaSharp;

namespace FortnitePorting.Services;

public static partial class SelfTestRunner
{
    private static async Task EnsureLatestInstalledProfileAsync(Action<string>? log = null)
    {
        var curProf = AppSettings.Installation.CurrentProfile;
        var wantedProfile = ProfileFilter;
        var targetProf = !string.IsNullOrWhiteSpace(wantedProfile)
            ? AppSettings.Installation.Profiles.FirstOrDefault(p =>
                  p.ProfileName.Equals(wantedProfile, StringComparison.OrdinalIgnoreCase)
                  || p.ProfileName.Contains(wantedProfile, StringComparison.OrdinalIgnoreCase))
            : AppSettings.Installation.Profiles.FirstOrDefault(p =>
                  p.FortniteVersion == EFortniteVersion.LatestInstalled
                  || (p.ArchiveDirectory?.Contains(@"\Fortnite\FortniteGame\Content\Paks", StringComparison.OrdinalIgnoreCase) == true
                      && !(p.ArchiveDirectory?.Contains("43.20", StringComparison.OrdinalIgnoreCase) == true)));
        if (targetProf is not null && !ReferenceEquals(curProf, targetProf))
        {
            log?.Invoke($"SWITCHING_IN_MEMORY_TO_PROFILE: '{targetProf.ProfileName}' ver={targetProf.FortniteVersion} dir='{targetProf.ArchiveDirectory}'");
            foreach (var p in AppSettings.Installation.Profiles) p.IsSelected = ReferenceEquals(p, targetProf);
            await UEParse.Initialize();
        }
        else if (!string.IsNullOrWhiteSpace(wantedProfile) && targetProf is null)
        {
            log?.Invoke($"PROFILE_NOT_FOUND: '{wantedProfile}' (available: {string.Join(", ", AppSettings.Installation.Profiles.Select(p => p.ProfileName))})");
        }
    }

    private static async Task RunAssetInspectAsync(string? mapFilter, string? assetFilter, string? posFilter, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "asset_inspect");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void ALog(string msg) { sb.AppendLine(msg); Log.Information("[ASSET_INSPECT] {Msg}", msg); }

        try
        {
            await EnsureLatestInstalledProfileAsync(ALog);
            var provider = UEParse.Provider!;
            var needles = (assetFilter ?? string.Empty)
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            ALog($"=== ASSET INSPECT | Map='{mapFilter ?? "none"}' | Pos='{posFilter ?? "none"}' | Tokens({needles.Length})=[{string.Join(", ", needles)}] ===");

            static bool TryParsePos(string? s, out Vector3 p)
            {
                p = Vector3.Zero;
                if (string.IsNullOrWhiteSpace(s)) return false;
                var parts = s.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) return false;
                if (!float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)) return false;
                if (!float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)) return false;
                if (!float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z)) return false;
                p = new Vector3(x, y, z);
                return true;
            }

            void DumpMaterialObject(UObject exp, string pkgPath, string indent)
            {
                if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                {
                    ALog($"{indent}[MIC] {mic.Name} | Parent={mic.Parent?.Name} | Path={pkgPath}");
                    if (mic.BasePropertyOverrides is { } bpo)
                        ALog($"{indent}  BPO: Blend={bpo.BlendMode} Shade={bpo.ShadingModel} TwoSided={bpo.TwoSided} Clip={bpo.OpacityMaskClipValue}");
                    foreach (var tp in mic.TextureParameterValues)
                    {
                        var tx = tp.ParameterValue?.ResolvedObject;
                        var extra = "";
                        if (tp.ParameterValue?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D>(out var t2d) == true && t2d is not null)
                            extra = $" ({t2d.PlatformData?.SizeX}x{t2d.PlatformData?.SizeY} {t2d.Format} SRGB={t2d.SRGB} mips={t2d.PlatformData?.Mips?.Length})";
                        ALog($"{indent}  Tex[{tp.Name}] = {tx?.Name.Text}{extra} | {tx?.GetPathName()}");
                    }
                    foreach (var vp in mic.VectorParameterValues)
                        ALog($"{indent}  Vec[{vp.Name}] = ({vp.ParameterValue?.R:0.000}, {vp.ParameterValue?.G:0.000}, {vp.ParameterValue?.B:0.000}, {vp.ParameterValue?.A:0.000})");
                    foreach (var sp in mic.ScalarParameterValues)
                        ALog($"{indent}  Scl[{sp.Name}] = {sp.ParameterValue:0.000}");
                    if (mic.StaticParameters?.StaticSwitchParameters is { Length: > 0 } sws)
                    {
                        var on = sws.Where(s => s.Value).Select(s => s.Name).ToArray();
                        var off = sws.Where(s => !s.Value).Select(s => s.Name).ToArray();
                        if (on.Length > 0) ALog($"{indent}  SwitchesON: {string.Join(", ", on)}");
                        if (off.Length > 0 && off.Length <= 24) ALog($"{indent}  SwitchesOFF: {string.Join(", ", off)}");
                    }
                    var pCur = mic.Parent?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>(out var pMic) == true ? pMic : null;
                    for (var depth = 1; pCur is not null && depth <= 4; depth++)
                    {
                        ALog($"{indent}  [PARENT L{depth}] {pCur.Name} | Parent={pCur.Parent?.Name}");
                        foreach (var tp in pCur.TextureParameterValues)
                        {
                            var tx = tp.ParameterValue?.ResolvedObject;
                            ALog($"{indent}    PTex[{tp.Name}] = {tx?.Name.Text} | {tx?.GetPathName()}");
                        }
                        foreach (var vp in pCur.VectorParameterValues)
                            ALog($"{indent}    PVec[{vp.Name}] = ({vp.ParameterValue?.R:0.000}, {vp.ParameterValue?.G:0.000}, {vp.ParameterValue?.B:0.000}, {vp.ParameterValue?.A:0.000})");
                        foreach (var sp in pCur.ScalarParameterValues)
                            ALog($"{indent}    PScl[{sp.Name}] = {sp.ParameterValue:0.000}");
                        if (pCur.StaticParameters?.StaticSwitchParameters is { Length: > 0 } pSws)
                        {
                            var on = pSws.Where(s => s.Value).Select(s => s.Name).ToArray();
                            if (on.Length > 0) ALog($"{indent}    PSwitchesON: {string.Join(", ", on)}");
                        }
                        if (pCur.Parent?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial>(out var rootM) == true && rootM is not null)
                        {
                            DumpMaterialObject(rootM, rootM.Owner?.Name ?? string.Empty, indent + "    ");
                            break;
                        }
                        pCur = pCur.Parent?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant>(out var ppMic) == true ? ppMic : null;
                    }
                    if (mic.Parent?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial>(out var directRoot) == true && directRoot is not null)
                        DumpMaterialObject(directRoot, directRoot.Owner?.Name ?? string.Empty, indent + "  ");
                }
                else if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial mat)
                {
                    var prof = FortnitePorting.Rendering.Materials.Ue5MaterialAnalyzer.GetProfile(mat);
                    ALog($"{indent}[MAT] {mat.Name} | Blend={prof.BlendMode} Shade={prof.ShadingModel} TwoSided={prof.TwoSided} Unlit={prof.IsUnlit} TwoSidedFol={prof.IsTwoSidedFoliage} Clip={prof.OpacityMaskClipValue}");
                    try
                    {
                        var bi = FortnitePorting.Rendering.Materials.Material.ExtractBaseMaterialInfo(mat, predecodeTextures: false);
                        ALog($"{indent}  BaseInfo: Diff={bi.BestDiffusePath} | FbDiff={bi.FallbackDiffusePath} | Norm={bi.BestNormalPath} | Spec={bi.BestSpecPath} | Color={bi.FallbackColor}");
                    }
                    catch (Exception exM) { ALog($"{indent}  BaseInfoErr: {exM.Message}"); }

                    if (mat.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback ced, "CachedExpressionData"))
                    {
                        if (ced.TryGetValue(out global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture[] refTex, "ReferencedTextures") && refTex.Length > 0)
                            ALog($"{indent}  CachedRefTex({refTex.Length}): {string.Join(", ", refTex.Take(20).Select(t => t?.Name))}");
                    }
                    try
                    {
                        var mParams = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                        mat.GetParams(mParams, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayersNoRef);
                        if (mParams.Textures.Count > 0)
                            ALog($"{indent}  GetParams.Textures: {string.Join(", ", mParams.Textures.Take(20).Select(kv => $"{kv.Key}={kv.Value}"))}");
                        if (mParams.Colors.Count > 0)
                            ALog($"{indent}  GetParams.Colors: {string.Join(", ", mParams.Colors.Take(20).Select(kv => $"{kv.Key}=({kv.Value.R:0.00},{kv.Value.G:0.00},{kv.Value.B:0.00},{kv.Value.A:0.00})"))}");
                        if (mParams.Scalars.Count > 0)
                            ALog($"{indent}  GetParams.Scalars: {string.Join(", ", mParams.Scalars.Take(20).Select(kv => $"{kv.Key}={kv.Value:0.00}"))}");
                    }
                    catch { }
                    if (mat.Owner is { } owner)
                    {
                        var sampleTex = new List<string>();
                        foreach (var exL in owner.ExportsLazy)
                        {
                            if (exL.Value is global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D tx)
                                sampleTex.Add(tx.Name);
                        }
                        if (mat.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex[] refIdx, "ReferencedTextures"))
                            sampleTex.AddRange(refIdx.Select(r => r?.Name).Where(n => !string.IsNullOrEmpty(n))!);
                        if (sampleTex.Count > 0)
                            ALog($"{indent}  OwnerTexRefs: {string.Join(", ", sampleTex.Distinct().Take(20))}");
                    }
                }
            }

            // 1. Fast Pak-Only Asset Search across all tokens
            var uaidTokens = needles.Where(n => n.Length >= 8 && n.All(char.IsDigit)).ToArray();
            var pakNeedles = needles.Except(uaidTokens, StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var needle in pakNeedles)
            {
                var isLgt = needle.Equals("LGT_", StringComparison.OrdinalIgnoreCase);
                var limit = isLgt ? 40 : 12;
                var matches = provider.Files.Keys
                    .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                                && (Path.GetFileNameWithoutExtension(k).Contains(needle, StringComparison.OrdinalIgnoreCase)
                                    || (needle.Contains("Vega", StringComparison.OrdinalIgnoreCase) && k.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                                && (!isLgt
                                    || k.Contains("Vega", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Hermes", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Farm", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Crop", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Pepper", StringComparison.OrdinalIgnoreCase)
                                    || k.Contains("Wheat", StringComparison.OrdinalIgnoreCase)))
                    .Take(limit)
                    .ToList();
                ALog($"\n=== PAK NEEDLE '{needle}' ({matches.Count} shown, limit={limit}) ===");
                foreach (var key in matches)
                {
                    var pkgPath = key[..^7];
                    try
                    {
                        var pkg = await provider.LoadPackageAsync(pkgPath);
                        if (pkg is null) continue;
                        var anyDump = false;
                        foreach (var exL in pkg.ExportsLazy)
                        {
                            var ex = exL.Value;
                            if (ex is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface)
                            {
                                DumpMaterialObject(ex, pkgPath, "  ");
                                anyDump = true;
                            }
                            else if (ex is global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh smObj)
                            {
                                var lods = smObj.RenderData?.LODs;
                                var lodInfo = new List<string>();
                                if (lods is { Length: > 0 })
                                {
                                    for (var li = 0; li < lods.Length; li++)
                                    {
                                        var ld = lods[li];
                                        var vc = ld?.PositionVertexBuffer?.Verts?.Length ?? 0;
                                        var tc = (ld?.IndexBuffer?.Buffer?.Length ?? 0) / 3;
                                        float minU = 999f, maxU = -999f, minV = 999f, maxV = -999f;
                                        if (ld?.VertexBuffer?.UV is { Length: > 0 } uvs)
                                        {
                                            for (var ui = 0; ui < uvs.Length; ui++)
                                            {
                                                if (uvs[ui].UV is { Length: > 0 })
                                                {
                                                    var u = uvs[ui].UV[0].U; var v = uvs[ui].UV[0].V;
                                                    if (u < minU) minU = u; if (u > maxU) maxU = u;
                                                    if (v < minV) minV = v; if (v > maxV) maxV = v;
                                                }
                                            }
                                        }
                                        lodInfo.Add($"L{li}(v={vc},t={tc},uv=[{minU:0.00}..{maxU:0.00},{minV:0.00}..{maxV:0.00}])");
                                    }
                                }
                                var matNames = smObj.StaticMaterials?.Select(m => m.MaterialInterface?.Name ?? "null") ?? [];
                                ALog($"  [SM] {smObj.Name} | Path={pkgPath} | LODs=[{string.Join(", ", lodInfo)}] | Mats=[{string.Join(", ", matNames)}]");
                                anyDump = true;
                            }
                            else if (ex is global::CUE4Parse.UE4.Assets.Exports.SkeletalMesh.USkeletalMesh skObj)
                            {
                                var boneCount = skObj.ReferenceSkeleton?.FinalRefBoneInfo?.Length ?? 0;
                                var lodCount = skObj.LODModels?.Length ?? 0;
                                var morphCount = skObj.MorphTargets?.Length ?? 0;
                                var matNames = skObj.Materials?.Select(m => m?.Name ?? "null") ?? [];
                                ALog($"  [SK] {skObj.Name} | Path={pkgPath} | Bones={boneCount} LODs={lodCount} Morphs={morphCount} | Mats=[{string.Join(", ", matNames)}]");
                                anyDump = true;
                            }
                            else if (ex is global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D txObj)
                            {
                                var cs = txObj.GetOrDefault<string>("CompressionSettings", "default");
                                ALog($"  [TEX] {txObj.Name} | Path={pkgPath} | {txObj.PlatformData?.SizeX}x{txObj.PlatformData?.SizeY} {txObj.Format} SRGB={txObj.SRGB} Mips={txObj.PlatformData?.Mips?.Length} Comp={cs}");
                                anyDump = true;
                            }
                            else if (ex is global::CUE4Parse.UE4.Assets.Exports.Engine.UDataTable dtObj)
                            {
                                ALog($"  [DT] {dtObj.Name} | Path={pkgPath} | Rows={dtObj.RowMap.Count}");
                                foreach (var (rk, rv) in dtObj.RowMap.Take(15))
                                {
                                    var propSum = string.Join(", ", rv.Properties.Take(6).Select(p => $"{p.Name.Text}={DumpAuditValue(p.Tag?.GenericValue, 1)}"));
                                    ALog($"    Row[{rk.Text}]: {propSum}");
                                }
                                anyDump = true;
                            }
                            else if (ex.ExportType.Contains("NiagaraSystem", StringComparison.OrdinalIgnoreCase)
                                     || ex.ExportType.Contains("NiagaraEmitter", StringComparison.OrdinalIgnoreCase))
                            {
                                ALog($"  [NIAGARA] {ex.ExportType} '{ex.Name}' | Path={pkgPath}");
                                foreach (var prop in ex.Properties)
                                {
                                    if (prop.Name.Text is "EmitterHandles" or "Renderers" or "RendererProperties" or "Material" or "Mesh" or "UniqueEmitterName")
                                        ALog($"    {prop.Name.Text} = {DumpAuditValue(prop.Tag?.GenericValue, 1)}");
                                }
                                anyDump = true;
                            }
                            else if (ex.ExportType.Contains("Niagara", StringComparison.OrdinalIgnoreCase)
                                     && ex.ExportType.Contains("RendererProperties", StringComparison.OrdinalIgnoreCase))
                            {
                                var matRef = ex.Properties.FirstOrDefault(p => p.Name.Text is "Material" or "OverrideMaterials" or "Meshes");
                                ALog($"    [VFX_RENDERER] {ex.ExportType} '{ex.Name}'{(matRef is not null ? $" | {matRef.Name.Text}={DumpAuditValue(matRef.Tag?.GenericValue, 1)}" : "")}");
                                anyDump = true;
                            }
                            else if (ex.Name.StartsWith("Default__", StringComparison.OrdinalIgnoreCase)
                                     || ex is global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent)
                            {
                                var interesting = new List<string>();
                                foreach (var prop in ex.Properties)
                                {
                                    if (prop.Name.Text is "StaticMesh" or "OverrideMaterials" or "TextureData" or "AdditionalTextureData" or "BaseMaterial" or "Diffuse" or "Normal" or "Specular" or "TintColor" or "TintColorA" or "TintColorB" or "TintMaskContrast")
                                        interesting.Add($"{prop.Name.Text}={prop.Tag}");
                                }
                                if (interesting.Count > 0)
                                {
                                    ALog($"  [BP/CDO] {ex.ExportType} '{ex.Name}' | Path={pkgPath}");
                                    foreach (var line in interesting) ALog($"    {line}");
                                    if (ex.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex[] tds, "TextureData"))
                                    {
                                        for (var ti = 0; ti < tds.Length; ti++)
                                        {
                                            if (tds[ti]?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.UObject>(out var tdObj) == true && tdObj is not null)
                                            {
                                                ALog($"    [TD {ti}] {tdObj.Name} ({tdObj.GetPathName()})");
                                                foreach (var tp in tdObj.Properties) ALog($"      {tp.Name.Text} = {tp.Tag}");
                                                if (tdObj.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex ovMatIdx, "OverrideMaterial")
                                                    && ovMatIdx?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>(out var ovMi) == true && ovMi is not null)
                                                    DumpMaterialObject(ovMi, ovMi.GetPathName(), "      ");
                                            }
                                        }
                                    }
                                    if (ex is global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent bSmc)
                                    {
                                        if (bSmc.GetStaticMesh().TryLoad<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>(out var bSm) && bSm is not null)
                                        {
                                            ALog($"    [BP_SM] {bSm.Name} ({bSm.GetPathName()}) Mats=[{string.Join(", ", bSm.StaticMaterials?.Select(m => m.MaterialInterface?.Name ?? "null") ?? [])}]");
                                            if (bSm.StaticMaterials is { Length: > 0 })
                                                foreach (var smMat in bSm.StaticMaterials.Take(4))
                                                    if (smMat.MaterialInterface?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>(out var loadedMi) == true && loadedMi is not null)
                                                        DumpMaterialObject(loadedMi, loadedMi.GetPathName(), "      ");
                                        }
                                    }
                                    anyDump = true;
                                }
                            }
                            else if (ex.ExportType.Contains("LandscapeGrassType", StringComparison.OrdinalIgnoreCase))
                            {
                                ALog($"  [LGT] {ex.Name} | Path={pkgPath}");
                                if (ex.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] gvs, "GrassVarieties"))
                                {
                                    for (var gi = 0; gi < gvs.Length; gi++)
                                    {
                                        var gv = gvs[gi];
                                        var gm = gv.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FPackageIndex gmRef, "GrassMesh") ? gmRef?.Name : "null";
                                        var dens = gv.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback dStruct, "GrassDensity") && dStruct.TryGetValue(out float dVal, "Default") ? dVal : -1f;
                                        var endCull = gv.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback ecStruct, "EndCullDistance") && ecStruct.TryGetValue(out int ecVal, "Default") ? ecVal : -1;
                                        ALog($"    Variety[{gi}]: Mesh={gm} Density={dens:0.00} EndCull={endCull}");
                                    }
                                }
                                anyDump = true;
                            }
                        }
                        if (!anyDump)
                        {
                            var first = pkg.ExportsLazy.FirstOrDefault()?.Value;
                            ALog($"  [OBJ] {first?.ExportType} '{first?.Name}' | Path={pkgPath}");
                            if (first is not null && first.ExportType.Contains("TextureData", StringComparison.OrdinalIgnoreCase))
                            {
                                foreach (var prop in first.Properties)
                                    ALog($"    TD.{prop.Name.Text} = {prop.Tag}");
                            }
                        }
                    }
                    catch (Exception exP) { ALog($"  [ERR] {pkgPath}: {exP.Message}"); }
                }
            }

            // 2. Targeted World Partition Cell Scan for --pos and/or numeric _UAID_ actor tokens
            var hasPos = TryParsePos(posFilter, out var targetPosGl);
            if (!string.IsNullOrWhiteSpace(mapFilter) && (hasPos || uaidTokens.Length > 0))
            {
                await MapVM.Initialize();
                await Task.Delay(300);
                for (var i = 0; i < 60 && (MapVM.IsLoading || MapVM.Maps.Count == 0); i++)
                    await Task.Delay(200);
                var targetMap = MapVM.Maps.FirstOrDefault(m => m.MapInfo.Name.Contains(mapFilter, StringComparison.OrdinalIgnoreCase));
                if (targetMap is null)
                {
                    ALog($"MAP_NOT_FOUND '{mapFilter}'");
                }
                else
                {
                    var cells = new List<WorldPartitionGridMap>();
                    var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (hasPos)
                    {
                        var ueX = targetPosGl.X * 100f;
                        var ueY = targetPosGl.Z * 100f;
                        const float radCm = 8000f;
                        var ranked = new List<(float DistSq, WorldPartitionGridMap Map)>();
                        foreach (var g in targetMap.Grids)
                        {
                            foreach (var m in g.Maps.Concat(g.HlodMaps))
                            {
                                var cb = m.CellBounds;
                                if (ueX >= cb.Min.X - radCm && ueX <= cb.Max.X + radCm && ueY >= cb.Min.Y - radCm && ueY <= cb.Max.Y + radCm)
                                {
                                    if (seenPaths.Add(m.Path))
                                    {
                                        var cx = 0.5f * (cb.Min.X + cb.Max.X);
                                        var cy = 0.5f * (cb.Min.Y + cb.Max.Y);
                                        ranked.Add(((cx - ueX) * (cx - ueX) + (cy - ueY) * (cy - ueY), m));
                                    }
                                }
                            }
                        }
                        cells.AddRange(ranked.OrderBy(r => r.DistSq).Select(r => r.Map));
                        ALog($"\n=== TARGETED POS ({targetPosGl.X:0.0},{targetPosGl.Y:0.0},{targetPosGl.Z:0.0}) -> {cells.Count} intersecting cells ===");
                        foreach (var c in cells.Take(16))
                            ALog($"  CELL grid='{c.GridName}' hlod={c.HlodLevel} bounds=({c.CellBounds.Min.X * 0.01f:0}..{c.CellBounds.Max.X * 0.01f:0}, {c.CellBounds.Min.Y * 0.01f:0}..{c.CellBounds.Max.Y * 0.01f:0}) path='{Path.GetFileNameWithoutExtension(c.Path)}'");
                    }
                    // Also include farm/pepper cells when searching UAID tokens without --pos
                    var scanCells = cells.Take(24).ToList();
                    if (uaidTokens.Length > 0)
                    {
                        ALog($"\n=== SCANNING CELLS FOR UAID TOKENS [{string.Join(", ", uaidTokens)}] ===");
                        var extraPool = targetMap.Grids
                            .SelectMany(g => g.Maps)
                            .Where(m => !seenPaths.Contains(m.Path) && (m.GridName.Contains("Grid", StringComparison.OrdinalIgnoreCase) || m.Path.Contains("Vega_Map", StringComparison.OrdinalIgnoreCase)))
                            .ToList();
                        var foundUaids = new System.Collections.Concurrent.ConcurrentBag<string>();
                        await Parallel.ForEachAsync(extraPool, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 4, 12) }, async (cell, _) =>
                        {
                            if (foundUaids.Count >= uaidTokens.Length * 2) return;
                            try
                            {
                                var pkg = await provider.LoadPackageAsync(cell.Path);
                                if (pkg is null) return;
                                foreach (var exL in pkg.ExportsLazy)
                                {
                                    var exp = exL.Value;
                                    var nm = exp.Name;
                                    if (!uaidTokens.Any(t => nm.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
                                    var skip = FortnitePorting.Exporting.Context.ExportContext.DebugCheckViewerSkipReason(exp.Name, exp.ExportType);
                                    var sbLoc = new StringBuilder();
                                    sbLoc.Append($"FOUND_UAID '{exp.Name}' ({exp.ExportType}) cell='{cell.Path}' skip='{skip}'");
                                    foreach (var prop in exp.Properties)
                                    {
                                        if (prop.Name.Text is "StaticMesh" or "OverrideMaterials" or "TextureData" or "AdditionalTextureData" or "OverrideTextureDataSlot" or "RootComponent" or "StaticMeshComponent" or "RelativeLocation" or "RelativeRotation" or "CustomPrimitiveData")
                                            sbLoc.Append($" | {prop.Name.Text}={prop.Tag}");
                                    }
                                    foundUaids.Add(sbLoc.ToString());
                                    if (exp is global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent smc)
                                    {
                                        if (smc.OverrideMaterials is { Length: > 0 } oms)
                                            foreach (var om in oms)
                                                if (om?.TryLoad<global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>(out var omi) == true && omi is not null)
                                                    foundUaids.Add($"  OVMAT: {omi.Name} ({omi.GetPathName()})");
                                        if (smc.GetStaticMesh().TryLoad<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>(out var sm) && sm is not null)
                                            foundUaids.Add($"  SM: {sm.Name} ({sm.GetPathName()})");
                                    }
                                }
                            }
                            catch { }
                        });
                        foreach (var line in foundUaids.OrderBy(x => x))
                            ALog("  " + line);
                    }

                    // Dump nearby actors around --pos sorted by distance (specifically cave/tunnel/water/wall/shadowproxy actors)
                    if (hasPos)
                    {
                        var posHits = new List<(float Dist, string Line)>();
                        foreach (var cell in scanCells)
                        {
                            try
                            {
                                var pkg = await provider.LoadPackageAsync(cell.Path);
                                if (pkg is null) continue;
                                foreach (var exL in pkg.ExportsLazy)
                                {
                                    var exp = exL.Value;
                                    if (exp is not global::CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UStaticMeshComponent smc)
                                    {
                                        if (exp.ExportType.Contains("Landscape", StringComparison.OrdinalIgnoreCase) || exp.Name.Contains("Tunnel", StringComparison.OrdinalIgnoreCase) || exp.Name.Contains("Waterfall", StringComparison.OrdinalIgnoreCase) || exp.Name.Contains("Slurp", StringComparison.OrdinalIgnoreCase) || exp.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase) || exp.Name.Contains("Cave", StringComparison.OrdinalIgnoreCase) || exp.ExportType.Contains("Water", StringComparison.OrdinalIgnoreCase))
                                        {
                                            var skip = FortnitePorting.Exporting.Context.ExportContext.DebugCheckViewerSkipReason(exp.Name, exp.ExportType);
                                            if (skip != "OK" && !string.IsNullOrEmpty(skip) || exp.Name.Contains("Tunnel", StringComparison.OrdinalIgnoreCase) || exp.Name.Contains("Cave", StringComparison.OrdinalIgnoreCase) || exp.Name.Contains("SlurpFalls", StringComparison.OrdinalIgnoreCase) || exp.ExportType.Contains("WaterBody", StringComparison.OrdinalIgnoreCase))
                                                posHits.Add((999f, $"  ACTOR '{exp.Name}' ({exp.ExportType}) skip='{skip}' cell='{Path.GetFileNameWithoutExtension(cell.Path)}'"));
                                        }
                                        continue;
                                    }
                                    var loc = smc.GetRelativeLocation();
                                    var gx = loc.X * 0.01f; var gy = loc.Z * 0.01f; var gz = loc.Y * 0.01f;
                                    var d = MathF.Sqrt((gx - targetPosGl.X) * (gx - targetPosGl.X) + (gy - targetPosGl.Y) * (gy - targetPosGl.Y) + (gz - targetPosGl.Z) * (gz - targetPosGl.Z));
                                    string outerNm = smc.Outer?.Name.Text ?? string.Empty;
                                    if (d > 60f && !outerNm.Contains("Tunnel", StringComparison.OrdinalIgnoreCase) && !outerNm.Contains("Waterfall", StringComparison.OrdinalIgnoreCase) && !outerNm.Contains("MegaWall", StringComparison.OrdinalIgnoreCase) && !outerNm.Contains("Cave", StringComparison.OrdinalIgnoreCase))
                                        continue;
                                    var smIdx = smc.GetStaticMesh();
                                    var smName = smIdx.Name ?? "null";
                                    global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh? sm = null;
                                    if (smIdx.TryLoad<global::CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>(out var loadedSm) && loadedSm is not null)
                                    {
                                        sm = loadedSm;
                                        smName = sm.Name;
                                    }
                                    var mats = new List<string>();
                                    if (smc.OverrideMaterials is { Length: > 0 } ovs)
                                        mats.AddRange(ovs.Select(o => o?.Name ?? "null"));
                                    else if (sm?.StaticMaterials is { Length: > 0 } sms)
                                        mats.AddRange(sms.Select(s => s.MaterialInterface?.Name ?? "null"));
                                    posHits.Add((d, $"  SMC d={d:0.0}m pos=({gx:0.0},{gy:0.0},{gz:0.0}) outer='{outerNm}' sm='{smName}' mats=[{string.Join(", ", mats.Take(5))}] vis={smc.GetOrDefault("bVisible", true)} cell='{Path.GetFileNameWithoutExtension(cell.Path)}'"));
                                }
                            }
                            catch { }
                        }
                        foreach (var (_, l) in posHits.OrderBy(h => h.Dist).Take(120))
                            ALog(l);
                    }
                }
            }

            var outFileName = string.IsNullOrWhiteSpace(OutNameFilter) ? "asset_inspect.txt" : OutNameFilter!;
            if (!Path.HasExtension(outFileName)) outFileName += ".txt";
            AtomicWriteText(Path.Combine(scopeDir, outFileName), sb.ToString());
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[ASSET_INSPECT] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "asset_inspect_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private sealed class PakCatalogSummary
    {
        public string Timestamp { get; set; } = string.Empty;
        public string ProfileName { get; set; } = string.Empty;
        public string GameBranch { get; set; } = "unknown";
        public string EngineVersion { get; set; } = "unknown";
        public string GameChangelist { get; set; } = "unknown";
        public int MountedVfs { get; set; }
        public int UnloadedVfs { get; set; }
        public int TotalFiles { get; set; }
        public int UAssetCount { get; set; }
        public int UMapCount { get; set; }
        public int UBulkCount { get; set; }
        public int LocresCount { get; set; }
        public int WwiseBnkCount { get; set; }
        public Dictionary<string, int> MountRoots { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> PrefixCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<object> TopPlugins { get; set; } = [];
    }

    private static string CategorizeGameFeaturePlugin(string pluginName)
    {
        var n = pluginName.ToLowerInvariant();
        if (n.Contains("juno") || n.Contains("lego") || n.Contains("pilgrim")) return "LEGO / Juno";
        if (n.Contains("delmar") || n.Contains("racing") || n.Contains("car") || n.Contains("wheel")) return "Rocket Racing / DelMar";
        if (n.Contains("sparks") || n.Contains("festival") || n.Contains("jam") || n.Contains("instrument")) return "Festival / Sparks";
        if (n.Contains("feral") || n.Contains("ballistic") || n.Contains("tactical")) return "Ballistic / Feral";
        if (n.Contains("figment") || n.Contains("reload")) return "Reload / Figment";
        if (n.Contains("sunburst") || n.Contains("blastberry") || n.Contains("ch1") || n.Contains("apollo") || n.Contains("athena_og")) return "OG / Legacy BR";
        if (n.Contains("brcore") || n.Contains("brenv") || n.Contains("brshared")) return "BR Core & Shared Env";
        if (n.Contains("vega") || n.Contains("delilah") || n.Contains("hera") || n.Contains("hermes") || n.Contains("helios") || n.Contains("asteria") || n.Contains("artemis") || n.Contains("map") || n.Contains("terrain")) return "BR Maps / Terrain / Biomes";
        if (n.Contains("cosmetic") || n.Contains("outfit") || n.Contains("skin") || n.Contains("kick") || n.Contains("shoe") || n.Contains("wrap") || n.Contains("companion") || n.Contains("sidekick") || n.Contains("bean")) return "Cosmetics & Characters";
        if (n.Contains("weapon") || n.Contains("loot") || n.Contains("item") || n.Contains("gadget") || n.Contains("vehicle")) return "Gameplay / Weapons / Vehicles";
        if (n.Contains("ui") || n.Contains("hud") || n.Contains("frontend") || n.Contains("lobby") || n.Contains("store") || n.Contains("quest")) return "Lobby / UI / Quests";
        if (n.Contains("creative") || n.Contains("vk") || n.Contains("uefn") || n.Contains("verse") || n.Contains("device")) return "Creative / UEFN";
        if (n.Contains("event") || n.Contains("live") || n.Contains("concert") || n.Contains("movie")) return "Events / Cinematics";
        return "Other / Gameplay Features";
    }

    private static (string Branch, string EngineVer, string Changelist) TryReadBuildVersion(string? archiveDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(archiveDir)) return ("unknown", "unknown", "unknown");
            var dir = new DirectoryInfo(archiveDir);
            for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            {
                var cand = Path.Combine(dir.FullName, "Engine", "Build", "Build.version");
                if (!File.Exists(cand)) continue;
                var jo = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(cand));
                var branch = jo["BranchName"]?.ToString() ?? "unknown";
                var maj = jo["MajorVersion"]?.ToString() ?? "0";
                var min = jo["MinorVersion"]?.ToString() ?? "0";
                var pat = jo["PatchVersion"]?.ToString() ?? "0";
                var cl = jo["Changelist"]?.ToString() ?? "unknown";
                return (branch, $"{maj}.{min}.{pat}", cl);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[PAK_CATALOG] Could not read Engine/Build/Build.version");
        }
        return ("unknown", "unknown", "unknown");
    }

    private static async Task RunPakCatalogAsync(string outDir)
    {
        var scopeDir = Path.Combine(outDir, "pak_catalog");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void CLog(string msg) => sb.AppendLine(msg);

        try
        {
            var sw = Stopwatch.StartNew();
            await EnsureLatestInstalledProfileAsync(m => CLog(m));
            var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized.");

            var files = provider.Files.Keys;
            int total = 0, uasset = 0, umap = 0, ubulk = 0, locres = 0, bnk = 0;
            var mountRoots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var contentD2 = new Dictionary<string, (int Count, List<string> Samples)>(StringComparer.OrdinalIgnoreCase);
            var contentD3 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var plugins = new Dictionary<string, (int Total, int UAsset, int UMap, Dictionary<string, int> SubDirs)>(StringComparer.OrdinalIgnoreCase);

            string[] trackedPrefixes =
            [
                "SM_", "SK_", "SKEL_", "PA_", "AM_", "AS_", "M_", "MI_", "MF_", "MPC_",
                "T_", "TD_", "LGT_", "BP_", "BSG_", "BGA_", "CID_", "Character_", "WID_", "BID_",
                "EID_", "LSID_", "Pickaxe_", "Glider_", "Contrail_", "Wrap_", "NS_", "NE_",
                "DT_", "CT_", "SC_", "SW_", "DA_", "WBP_", "UI_", "IC_"
            ];
            var prefixCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var prefixSamples = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in trackedPrefixes) { prefixCounts[p] = 0; prefixSamples[p] = new List<string>(2); }

            foreach (var rawKey in files)
            {
                total++;
                var key = rawKey.Replace('\\', '/');
                var ext = Path.GetExtension(key);
                var isAsset = ext.Equals(".uasset", StringComparison.OrdinalIgnoreCase);
                var isMap = ext.Equals(".umap", StringComparison.OrdinalIgnoreCase);
                if (isAsset) uasset++;
                else if (isMap) umap++;
                else if (ext.Equals(".ubulk", StringComparison.OrdinalIgnoreCase)) ubulk++;
                else if (ext.Equals(".locres", StringComparison.OrdinalIgnoreCase)) locres++;
                else if (ext.Equals(".bnk", StringComparison.OrdinalIgnoreCase)) bnk++;

                var segs = key.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length >= 2)
                {
                    var rootKey = segs.Length >= 3 && segs[1].Equals("Plugins", StringComparison.OrdinalIgnoreCase)
                        ? $"{segs[0]}/{segs[1]}/{segs[2]}"
                        : $"{segs[0]}/{segs[1]}";
                    mountRoots[rootKey] = mountRoots.TryGetValue(rootKey, out var rv) ? rv + 1 : 1;
                }

                if (segs.Length >= 4 && segs[0].Equals("FortniteGame", StringComparison.OrdinalIgnoreCase) && segs[1].Equals("Content", StringComparison.OrdinalIgnoreCase))
                {
                    var d2 = $"{segs[2]}/{segs[3]}";
                    if (!contentD2.TryGetValue(d2, out var entry))
                        entry = (0, new List<string>(4));
                    entry.Count++;
                    if (entry.Samples.Count < 4 && (isAsset || isMap))
                        entry.Samples.Add(Path.GetFileNameWithoutExtension(segs[^1]));
                    contentD2[d2] = entry;

                    if (segs.Length >= 5 && (isAsset || isMap))
                    {
                        var d3 = $"{segs[2]}/{segs[3]}/{segs[4]}";
                        contentD3[d3] = contentD3.TryGetValue(d3, out var c3) ? c3 + 1 : 1;
                    }
                }
                else if (segs.Length >= 4 && segs[0].Equals("FortniteGame", StringComparison.OrdinalIgnoreCase)
                         && segs[1].Equals("Plugins", StringComparison.OrdinalIgnoreCase)
                         && segs[2].Equals("GameFeatures", StringComparison.OrdinalIgnoreCase))
                {
                    var pName = segs[3];
                    if (!plugins.TryGetValue(pName, out var pe))
                        pe = (0, 0, 0, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
                    pe.Total++;
                    if (isAsset) pe.UAsset++;
                    if (isMap) pe.UMap++;
                    if (segs.Length >= 6 && segs[4].Equals("Content", StringComparison.OrdinalIgnoreCase))
                    {
                        var sub = segs[5];
                        pe.SubDirs[sub] = pe.SubDirs.TryGetValue(sub, out var sv) ? sv + 1 : 1;
                    }
                    plugins[pName] = pe;
                }

                if (isAsset || isMap)
                {
                    var fn = Path.GetFileNameWithoutExtension(key);
                    for (var pi = 0; pi < trackedPrefixes.Length; pi++)
                    {
                        var pref = trackedPrefixes[pi];
                        if (fn.StartsWith(pref, StringComparison.OrdinalIgnoreCase))
                        {
                            prefixCounts[pref]++;
                            var smp = prefixSamples[pref];
                            if (smp.Count < 2) smp.Add(key);
                            break;
                        }
                    }
                }
            }

            sw.Stop();
            var profName = AppSettings.Installation.CurrentProfile?.ProfileName ?? "unknown";
            var archiveDir = AppSettings.Installation.CurrentProfile?.ArchiveDirectory;
            var (gameBranch, engineVer, gameCl) = TryReadBuildVersion(archiveDir);
            var generatedStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            CLog($"=== FORTNITE PAK CATALOG | Generated={generatedStr} | ScanMs={sw.ElapsedMilliseconds}ms ===");
            CLog($"GameVersion: {gameBranch} (UE {engineVer}, CL {gameCl})");
            CLog($"Profile='{profName}' | MountedVfs={provider.MountedVfs.Count} UnloadedVfs={provider.UnloadedVfs.Count}");
            CLog($"TOTALS: Files={total:N0} | .uasset={uasset:N0} | .umap={umap:N0} | .ubulk={ubulk:N0} | .locres={locres:N0} | .bnk={bnk:N0}");
            CLog($"GameFeaturePlugins={plugins.Count:N0}");

            CLog("\n=== TOP MOUNT ROOTS ===");
            foreach (var kv in mountRoots.OrderByDescending(k => k.Value).Take(30))
                CLog($"  {kv.Key,-55} {kv.Value,9:N0}");

            CLog("\n=== CONTENT DEPTH-2 DIRECTORIES (TOP 120 BY FILE COUNT) ===");
            foreach (var kv in contentD2.OrderByDescending(k => k.Value.Count).Take(120))
                CLog($"  {kv.Key,-50} {kv.Value.Count,8:N0} | e.g. {string.Join(", ", kv.Value.Samples)}");

            // Domain summaries under FortniteGame/Content/
            (string Title, string[] Tokens)[] domains =
            [
                ("MAPS & WORLD", ["Athena/Maps", "Maps/", "Environments/", "Landscape/", "Building/", "Water/", "TimeOfDay"]),
                ("COSMETICS & CHARACTERS", ["Athena/Items/Cosmetics", "Characters/", "Animation/", "Cosmetics/"]),
                ("LOBBY & UI", ["UI/", "Athena/UI", "Athena/HUD", "Frontend/", "2dAssets/", "Icons/", "LoadingScreens", "Fonts/", "Localization/"]),
                ("GAMEPLAY, ITEMS, WEAPONS & VEHICLES", ["Athena/Items/Weapons", "Items/", "Athena/DataTables", "Balance/", "Vehicles/", "Abilities/", "AI/", "Creative/"]),
                ("VFX, MATERIALS & AUDIO", ["Effects/", "Materials/", "Sounds/", "Athena/Sounds", "Audio/", "Textures/"])
            ];
            CLog("\n=== DOMAIN DEPTH-3 BREAKDOWN (FortniteGame/Content/) ===");
            foreach (var (title, toks) in domains)
            {
                CLog($"\n-- {title} --");
                var hits = contentD3
                    .Where(kv => toks.Any(t => kv.Key.StartsWith(t, StringComparison.OrdinalIgnoreCase) || kv.Key.Contains("/" + t, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(kv => kv.Value)
                    .Take(35);
                foreach (var kv in hits)
                    CLog($"  {kv.Key,-58} {kv.Value,7:N0}");
            }

            CLog("\n=== ASSET PREFIX CENSUS ===");
            foreach (var kv in prefixCounts.OrderByDescending(k => k.Value))
            {
                var smp = prefixSamples[kv.Key];
                CLog($"  {kv.Key,-12} {kv.Value,9:N0} | {(smp.Count > 0 ? string.Join(" ; ", smp) : "-")}");
            }

            var catGroups = plugins
                .GroupBy(kv => CategorizeGameFeaturePlugin(kv.Key))
                .OrderByDescending(g => g.Sum(x => x.Value.Total));
            CLog("\n=== GAMEFEATURE PLUGIN CATEGORIES ===");
            foreach (var g in catGroups)
                CLog($"  {g.Key,-32} Plugins={g.Count(),4} Files={g.Sum(x => x.Value.Total),9:N0} UAssets={g.Sum(x => x.Value.UAsset),8:N0} UMaps={g.Sum(x => x.Value.UMap),5:N0}");

            CLog("\n=== TOP 100 GAMEFEATURE PLUGINS BY FILE COUNT ===");
            var topPlugJson = new List<object>();
            foreach (var kv in plugins.OrderByDescending(k => k.Value.Total).Take(100))
            {
                var topSubs = kv.Value.SubDirs.OrderByDescending(s => s.Value).Take(5).Select(s => $"{s.Key}({s.Value})").ToArray();
                var cat = CategorizeGameFeaturePlugin(kv.Key);
                CLog($"  {kv.Key,-40} [{cat,-28}] Files={kv.Value.Total,7:N0} UAsset={kv.Value.UAsset,6:N0} UMap={kv.Value.UMap,4:N0} | {string.Join(", ", topSubs)}");
                topPlugJson.Add(new { name = kv.Key, category = cat, files = kv.Value.Total, uasset = kv.Value.UAsset, umap = kv.Value.UMap, subDirs = topSubs });
            }

            var summary = new PakCatalogSummary
            {
                Timestamp = generatedStr,
                ProfileName = profName,
                GameBranch = gameBranch,
                EngineVersion = engineVer,
                GameChangelist = gameCl,
                MountedVfs = provider.MountedVfs.Count,
                UnloadedVfs = provider.UnloadedVfs.Count,
                TotalFiles = total,
                UAssetCount = uasset,
                UMapCount = umap,
                UBulkCount = ubulk,
                LocresCount = locres,
                WwiseBnkCount = bnk,
                MountRoots = mountRoots.OrderByDescending(k => k.Value).Take(40).ToDictionary(k => k.Key, k => k.Value),
                PrefixCounts = prefixCounts,
                TopPlugins = topPlugJson
            };

            AtomicWriteText(Path.Combine(scopeDir, "pak_catalog.txt"), sb.ToString());
            AtomicWriteText(Path.Combine(scopeDir, "pak_catalog.json"), JsonConvert.SerializeObject(summary, Formatting.Indented));

            // Write zero-asset-data compressed VFS path index for VfsExplorer & scripts/vfs-query.ps1 (atomic replace)
            var indexPath = Path.Combine(scopeDir, "vfs_index.txt.gz");
            var tmpIndexPath = indexPath + ".tmp";
            var sortedPaths = provider.Files.Keys.Select(k => k.Replace('\\', '/')).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            using (var fs = new FileStream(tmpIndexPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
            using (var writer = new StreamWriter(gz, new UTF8Encoding(false), 1 << 16))
            {
                writer.WriteLine("#VFS_INDEX v1");
                writer.WriteLine($"#GAME_BRANCH={gameBranch}");
                writer.WriteLine($"#ENGINE_VERSION={engineVer}");
                writer.WriteLine($"#CHANGELIST={gameCl}");
                writer.WriteLine($"#PROFILE={profName}");
                writer.WriteLine($"#GENERATED={generatedStr}");
                writer.WriteLine($"#TOTAL_FILES={sortedPaths.Count}");
                for (var i = 0; i < sortedPaths.Count; i++)
                    writer.WriteLine(sortedPaths[i]);
            }
            if (File.Exists(indexPath)) File.Delete(indexPath);
            File.Move(tmpIndexPath, indexPath);
            var gzMb = new FileInfo(indexPath).Length / (1024.0 * 1024.0);
            Log.Information("[PAK_CATALOG] Done in {Ms}ms: Files={Total:N0} Plugins={Plugins:N0} Ver={Branch} UE={UE} CL={CL} Index={Mb:0.0}MB",
                sw.ElapsedMilliseconds, total, plugins.Count, gameBranch, engineVer, gameCl, gzMb);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[PAK_CATALOG] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "pak_catalog_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private static bool MatchesAssetClassHint(string key, string classHint)
    {
        var fn = Path.GetFileNameWithoutExtension(key);
        var ext = Path.GetExtension(key);
        return classHint.ToLowerInvariant() switch
        {
            "map" or "umap" => ext.Equals(".umap", StringComparison.OrdinalIgnoreCase),
            "mesh" or "staticmesh" or "sm" => fn.StartsWith("SM_", StringComparison.OrdinalIgnoreCase),
            "skeletal" or "skeletalmesh" or "sk" => fn.StartsWith("SK_", StringComparison.OrdinalIgnoreCase),
            "material" or "mat" => fn.StartsWith("M_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("MI_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("MF_", StringComparison.OrdinalIgnoreCase),
            "texture" or "tex" => fn.StartsWith("T_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("TD_", StringComparison.OrdinalIgnoreCase),
            "blueprint" or "bp" => fn.StartsWith("BP_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("BSG_", StringComparison.OrdinalIgnoreCase),
            "vfx" or "niagara" => fn.StartsWith("NS_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("NE_", StringComparison.OrdinalIgnoreCase) || key.Contains("/Effects/", StringComparison.OrdinalIgnoreCase),
            "audio" or "sound" => fn.StartsWith("SC_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("SW_", StringComparison.OrdinalIgnoreCase) || key.Contains("/Sounds/", StringComparison.OrdinalIgnoreCase) || ext.Equals(".bnk", StringComparison.OrdinalIgnoreCase),
            "ui" or "hud" => key.Contains("/UI/", StringComparison.OrdinalIgnoreCase) || key.Contains("/HUD/", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("WBP_", StringComparison.OrdinalIgnoreCase),
            "datatable" or "dt" => fn.StartsWith("DT_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("CT_", StringComparison.OrdinalIgnoreCase),
            "cosmetic" => fn.StartsWith("CID_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("BID_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("EID_", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("Character_", StringComparison.OrdinalIgnoreCase) || key.Contains("/Cosmetics/", StringComparison.OrdinalIgnoreCase),
            "weapon" => fn.StartsWith("WID_", StringComparison.OrdinalIgnoreCase) || key.Contains("/Weapons/", StringComparison.OrdinalIgnoreCase),
            "vehicle" => key.Contains("/Vehicles/", StringComparison.OrdinalIgnoreCase) || key.Contains("/Valet/", StringComparison.OrdinalIgnoreCase) || key.Contains("/DelMar/", StringComparison.OrdinalIgnoreCase),
            _ => true
        };
    }

    private static async Task RunPakSearchAsync(string? query, string? pathPrefix, int depth, string? classHint, string? plugin, int limit, string? outName, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "pak_search");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void SLog(string msg) => sb.AppendLine(msg);

        try
        {
            var sw = Stopwatch.StartNew();
            await EnsureLatestInstalledProfileAsync();
            var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized.");

            var normPrefix = (pathPrefix ?? string.Empty).Replace('\\', '/').Trim('/');
            var pluginNormGf = string.IsNullOrWhiteSpace(plugin) ? string.Empty : $"FortniteGame/Plugins/GameFeatures/{plugin.Trim('/')}/";
            var pluginNormDirect = string.IsNullOrWhiteSpace(plugin) ? string.Empty : $"FortniteGame/Plugins/{plugin.Trim('/')}/";

            Regex? regex = null;
            string[] tokens = [];
            if (!string.IsNullOrWhiteSpace(query))
            {
                if (query.StartsWith('/') && query.EndsWith('/') && query.Length >= 3)
                    regex = new Regex(query[1..^1], RegexOptions.IgnoreCase | RegexOptions.Compiled);
                else
                    tokens = query.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }

            var subDirs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var matches = new List<string>(Math.Min(limit, 256));
            var totalMatches = 0;

            foreach (var rawKey in provider.Files.Keys)
            {
                var key = rawKey.Replace('\\', '/');
                if (pluginNormGf.Length > 0 && !key.StartsWith(pluginNormGf, StringComparison.OrdinalIgnoreCase) && !key.StartsWith(pluginNormDirect, StringComparison.OrdinalIgnoreCase)) continue;
                if (normPrefix.Length > 0 && !key.StartsWith(normPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(classHint) && !MatchesAssetClassHint(key, classHint!)) continue;

                if (regex is not null)
                {
                    if (!regex.IsMatch(key)) continue;
                }
                else if (tokens.Length > 0)
                {
                    var ok = true;
                    for (var ti = 0; ti < tokens.Length; ti++)
                    {
                        if (!key.Contains(tokens[ti], StringComparison.OrdinalIgnoreCase)) { ok = false; break; }
                    }
                    if (!ok) continue;
                }

                totalMatches++;
                if (matches.Count < limit)
                    matches.Add(key);

                if (normPrefix.Length > 0)
                {
                    var rel = key.Length > normPrefix.Length + 1 ? key[(normPrefix.Length + 1)..] : string.Empty;
                    var segs = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (segs.Length >= 2)
                    {
                        var take = Math.Min(depth, segs.Length - 1);
                        var dKey = string.Join('/', segs.Take(take));
                        subDirs[dKey] = subDirs.TryGetValue(dKey, out var cv) ? cv + 1 : 1;
                    }
                }
            }

            sw.Stop();
            SLog($"=== PAK SEARCH | Elapsed={sw.ElapsedMilliseconds}ms | TotalMatches={totalMatches:N0} | Shown={matches.Count} ===");
            SLog($"Filters: Query='{query}' Path='{normPrefix}' Depth={depth} Class='{classHint}' Plugin='{plugin}' Limit={limit}");

            if (subDirs.Count > 0)
            {
                SLog($"\n=== SUBDIRECTORIES ({subDirs.Count} total, top 60) ===");
                foreach (var kv in subDirs.OrderByDescending(k => k.Value).Take(60))
                    SLog($"  {kv.Key,-55} {kv.Value,8:N0}");
            }

            SLog("\n=== MATCHES ===");
            foreach (var m in matches)
                SLog("  " + m);

            var fileName = string.IsNullOrWhiteSpace(outName) ? "pak_search.txt" : outName!;
            if (!Path.HasExtension(fileName)) fileName += ".txt";
            AtomicWriteText(Path.Combine(scopeDir, fileName), sb.ToString());
            Log.Information("[PAK_SEARCH] Matches={Total:N0} Shown={Shown} Time={Ms}ms", totalMatches, matches.Count, sw.ElapsedMilliseconds);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[PAK_SEARCH] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "pak_search_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }

    private sealed class CompactCue4ParseResolver : Newtonsoft.Json.Serialization.DefaultContractResolver
    {
        private static readonly HashSet<string> SkipProps = new(StringComparer.OrdinalIgnoreCase)
        {
            "RenderData", "LODModels", "LODResources", "PositionVertexBuffer", "VertexBuffer", "IndexBuffer",
            "BulkData", "PlatformData", "Mips", "Bytecode", "ScriptBytecode", "CachedExpressionData",
            "SerializedSparseClassData", "ImportedPackages", "Outer", "Owner", "Template", "Super",
            "GeneratedClass", "UberGraphFrame", "BodySetup", "NavCollision", "StaticMaterials"
        };

        protected override Newtonsoft.Json.Serialization.JsonProperty CreateProperty(
            System.Reflection.MemberInfo member, MemberSerialization memberSerialization)
        {
            var prop = base.CreateProperty(member, memberSerialization);
            if (SkipProps.Contains(prop.PropertyName ?? member.Name))
                prop.ShouldSerialize = _ => false;
            return prop;
        }
    }

    private static string FormatCompactPropVal(object? val, int depth = 0)
    {
        if (val is null) return "null";
        if (depth > 5) return val.GetType().Name;
        if (val is global::CUE4Parse.UE4.Assets.Objects.FScriptStruct ss)
            return FormatCompactPropVal(ss.StructType, depth + 1);
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FVector fv)
            return $"({fv.X:0.###}, {fv.Y:0.###}, {fv.Z:0.###})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FVector4 f4)
            return $"({f4.X:0.###}, {f4.Y:0.###}, {f4.Z:0.###}, {f4.W:0.###})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FRotator fr)
            return $"Rot(P={fr.Pitch:0.###}, Y={fr.Yaw:0.###}, R={fr.Roll:0.###})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FQuat fq)
            return $"Quat({fq.X:0.###}, {fq.Y:0.###}, {fq.Z:0.###}, {fq.W:0.###})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FLinearColor lc)
            return $"Lin({lc.R:0.####}, {lc.G:0.####}, {lc.B:0.####}, {lc.A:0.####})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FColor fc)
            return $"Col({fc.R}, {fc.G}, {fc.B}, {fc.A})";
        if (val is global::CUE4Parse.UE4.Objects.Core.Math.FTransform ft)
            return $"Tf(T=({ft.Translation.X:0.##},{ft.Translation.Y:0.##},{ft.Translation.Z:0.##}), R=({ft.Rotation.Rotator().Pitch:0.##},{ft.Rotation.Rotator().Yaw:0.##},{ft.Rotation.Rotator().Roll:0.##}), S=({ft.Scale3D.X:0.##},{ft.Scale3D.Y:0.##},{ft.Scale3D.Z:0.##}))";
        if (val is global::CUE4Parse.UE4.Objects.UObject.FPackageIndex pi)
            return pi.IsNull ? "null" : (pi.ResolvedObject?.GetPathName() ?? pi.Name);
        if (val is global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath sop)
            return sop.AssetPathName.Text;
        if (val is global::CUE4Parse.UE4.Assets.Objects.FStructFallback fb)
        {
            var items = fb.Properties.Select(p => $"{p.Name.Text}={FormatCompactPropVal(p.Tag?.GenericValue, depth + 1)}");
            return "{" + string.Join(", ", items.Take(16)) + (fb.Properties.Count > 16 ? $", ...+{fb.Properties.Count - 16}" : "") + "}";
        }
        if (val is global::CUE4Parse.UE4.Assets.Objects.UScriptArray arr)
        {
            if (arr.Properties.Count == 0) return "[]";
            var take = Math.Min(arr.Properties.Count, 12);
            var items = arr.Properties.Take(take).Select(p => FormatCompactPropVal(p.GenericValue, depth + 1));
            return $"[{arr.Properties.Count}: " + string.Join("; ", items) + (arr.Properties.Count > take ? "; ..." : "") + "]";
        }
        if (val is global::CUE4Parse.UE4.Assets.Objects.UScriptMap map)
        {
            if (map.Properties.Count == 0) return "{}";
            var take = Math.Min(map.Properties.Count, 12);
            var items = map.Properties.Take(take).Select(kv => $"{FormatCompactPropVal(kv.Key.GenericValue, depth + 1)}:{FormatCompactPropVal(kv.Value?.GenericValue, depth + 1)}");
            return $"Map[{map.Properties.Count}: " + string.Join("; ", items) + (map.Properties.Count > take ? "; ..." : "") + "]";
        }
        if (val is System.Collections.IList list)
        {
            if (list.Count == 0) return "[]";
            var take = Math.Min(list.Count, 8);
            var sbL = new StringBuilder($"[{list.Count}: ");
            for (var i = 0; i < take; i++)
            {
                if (i > 0) sbL.Append("; ");
                sbL.Append(FormatCompactPropVal(list[i], depth + 1));
            }
            if (list.Count > take) sbL.Append("; ...");
            return sbL.Append(']').ToString();
        }
        return val.ToString() ?? "null";
    }

    private static async Task RunDumpPropsAsync(string? assetFilter, string? outName, string outDir)
    {
        var scopeDir = Path.Combine(outDir, "asset_inspect");
        Directory.CreateDirectory(scopeDir);
        var sb = new StringBuilder();
        void DLog(string msg) { sb.AppendLine(msg); }

        try
        {
            await EnsureLatestInstalledProfileAsync(DLog);
            var provider = UEParse.Provider ?? throw new InvalidOperationException("UEParse provider not initialized.");
            var needles = (assetFilter ?? string.Empty)
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var jsonSettings = new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                NullValueHandling = NullValueHandling.Ignore,
                MaxDepth = 10,
                ContractResolver = new CompactCue4ParseResolver(),
                Error = (_, e) => { e.ErrorContext.Handled = true; }
            };

            var jsonDir = Path.Combine(scopeDir, "raw_json");
            Directory.CreateDirectory(jsonDir);

            foreach (var needle in needles)
            {
                var matches = new List<string>();
                if (needle.Contains('/') || needle.Contains('\\'))
                {
                    var norm = needle.Replace('\\', '/').TrimStart('/');
                    if (norm.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || norm.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                        norm = norm[..norm.LastIndexOf('.')];
                    matches.Add(norm);
                }
                else
                {
                    foreach (var k in provider.Files.Keys)
                    {
                        if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && !k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var stem = Path.GetFileNameWithoutExtension(k);
                        if (stem.Equals(needle, StringComparison.OrdinalIgnoreCase))
                            matches.Add(k[..k.LastIndexOf('.')]);
                    }
                    if (matches.Count == 0)
                    {
                        foreach (var k in provider.Files.Keys)
                        {
                            if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && !k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                                continue;
                            var stem = Path.GetFileNameWithoutExtension(k);
                            if (stem.Contains(needle, StringComparison.OrdinalIgnoreCase))
                            {
                                matches.Add(k[..k.LastIndexOf('.')]);
                                if (matches.Count >= 4) break;
                            }
                        }
                    }
                }

                DLog($"\n==================== NEEDLE: '{needle}' ({matches.Count} match(es)) ====================");
                foreach (var pkgPath in matches.Distinct(StringComparer.OrdinalIgnoreCase).Take(4))
                {
                    try
                    {
                        var pkg = await provider.LoadPackageAsync(pkgPath);
                        if (pkg is null) { DLog($"  [NULL_PKG] {pkgPath}"); continue; }
                        var exports = pkg.GetExports().ToList();
                        DLog($"\n--- PACKAGE: {pkgPath} (exports={exports.Count}) ---");

                        foreach (var exp in exports)
                        {
                            DLog($"  [{exp.ExportType}] {exp.Name} (outer={exp.Outer?.Name})");
                            foreach (var p in exp.Properties)
                            {
                                var pn = p.Name.Text;
                                if (pn is "UberGraphFrame" or "BodyInstance" or "LightmassSettings" or "AssetImportData"
                                    or "UCSModifiedProperties" or "CachedExpressionData" or "ReferencedTextureGuids"
                                    or "ExpressionGuids" or "StateId" or "bHiddenEd" or "bHasCachedProperties")
                                    continue;
                                DLog($"    {pn} = {FormatCompactPropVal(p.Tag?.GenericValue)}");
                            }
                            if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant mic)
                            {
                                if (mic.Parent is not null && !mic.Parent.IsNull)
                                    DLog($"    [MIC.Parent] = {mic.Parent.ResolvedObject?.GetPathName() ?? mic.Parent.Name}");
                                foreach (var sp in mic.ScalarParameterValues)
                                    DLog($"    [MIC.Scalar] {sp.Name} = {sp.ParameterValue:0.####}");
                                foreach (var vp in mic.VectorParameterValues)
                                    DLog($"    [MIC.Vector] {vp.Name} = ({vp.ParameterValue?.R:0.####}, {vp.ParameterValue?.G:0.####}, {vp.ParameterValue?.B:0.####}, {vp.ParameterValue?.A:0.####})");
                                foreach (var tp in mic.TextureParameterValues)
                                    DLog($"    [MIC.Tex] {tp.Name} = {tp.ParameterValue?.ResolvedObject?.GetPathName() ?? tp.ParameterValue?.Name}");
                                if (mic.StaticParameters?.StaticSwitchParameters is { Length: > 0 } sws)
                                    foreach (var sw in sws)
                                        DLog($"    [MIC.Switch] {sw.Name} = {sw.Value}");
                            }
                            else if (exp is global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D tx2d)
                            {
                                var pd = tx2d.PlatformData;
                                DLog($"    [TEX2D] Size={pd?.SizeX}x{pd?.SizeY} Format={tx2d.Format} SRGB={tx2d.SRGB} FirstMipToSer={pd?.FirstMipToSerialize} MipDataProv={tx2d.MipDataProvider?.GetType().Name ?? "none"} Mips={pd?.Mips?.Length ?? 0}");
                                if (pd?.Mips is { Length: > 0 } mips)
                                {
                                    for (var mi = 0; mi < mips.Length; mi++)
                                    {
                                        var m = mips[mi];
                                        var bLen = m?.BulkData?.Data?.Length ?? 0;
                                        var ensured = m is not null && bLen == 0 && m.EnsureValidBulkData(tx2d.MipDataProvider, mi);
                                        var afterLen = m?.BulkData?.Data?.Length ?? 0;
                                        DLog($"      Mip[{mi}] {m?.SizeX}x{m?.SizeY} bulkLen={bLen} afterEnsure={afterLen} ensured={ensured} flags={m?.BulkData?.Header.BulkDataFlags}");
                                    }
                                }
                                if (provider is global::CUE4Parse.FileProvider.Vfs.AbstractVfsFileProvider vfsProv)
                                {
                                    var odMounted = vfsProv.MountedVfs.Count(v => v.Name.Contains("ondemand", StringComparison.OrdinalIgnoreCase) || v.Name.Contains(".o.", StringComparison.OrdinalIgnoreCase));
                                    var pc40M = vfsProv.MountedVfs.Where(v => v.Name.Contains("pakchunk40", StringComparison.OrdinalIgnoreCase)).Select(v => v.Name).ToList();
                                    var pc40U = vfsProv.UnloadedVfs.Where(v => v.Name.Contains("pakchunk40", StringComparison.OrdinalIgnoreCase)).Select(v => v.Name).ToList();
                                    DLog($"    [VFS] Mounted={vfsProv.MountedVfs.Count} (od/opt={odMounted}) Unloaded={vfsProv.UnloadedVfs.Count} pc40M=[{string.Join(", ", pc40M)}] pc40U=[{string.Join(", ", pc40U)}]");
                                }
                            }
                            else if (exp is global::CUE4Parse.UE4.Assets.Exports.Material.UMaterial mat)
                            {
                                DLog($"    [MAT] BlendMode={mat.BlendMode} TwoSided={mat.TwoSided} ShadingModel={mat.ShadingModel}");
                                var mp = new global::CUE4Parse.UE4.Assets.Exports.Material.CMaterialParams2();
                                mat.GetParams(mp, global::CUE4Parse.UE4.Assets.Exports.Material.EMaterialDepth.AllLayersNoRef);
                                foreach (var kv in mp.Textures) DLog($"    [MAT.Tex] {kv.Key} = {kv.Value}");
                                foreach (var kv in mp.Colors) DLog($"    [MAT.Col] {kv.Key} = ({kv.Value.R:0.####},{kv.Value.G:0.####},{kv.Value.B:0.####},{kv.Value.A:0.####})");
                                foreach (var kv in mp.Scalars) DLog($"    [MAT.Scl] {kv.Key} = {kv.Value:0.####}");
                                if (mat.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback ced, "CachedExpressionData"))
                                {
                                    if (ced.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback rParams, "RuntimeEntries")
                                        || ced.TryGetValue(out global::CUE4Parse.UE4.Assets.Objects.FStructFallback[] _, "QualityLevelsUsed"))
                                    { }
                                    if (ced.TryGetValue(out global::CUE4Parse.UE4.Assets.Exports.Texture.UTexture[] refTex, "ReferencedTextures"))
                                        DLog($"    [MAT.CachedRefTex({refTex.Length})] = {string.Join(", ", refTex.Select(t => t?.Name))}");
                                }
                            }
                        }

                        // Save compact raw JSON for deep inspection (MovieScene curves, custom structs, etc.)
                        var safeStem = Path.GetFileName(pkgPath).Replace(' ', '_');
                        var jsonPath = Path.Combine(jsonDir, $"{safeStem}.json");
                        try
                        {
                            var jsonText = JsonConvert.SerializeObject(exports, jsonSettings);
                            if (jsonText.Length <= 2_500_000)
                                AtomicWriteText(jsonPath, jsonText);
                            else
                                DLog($"  [JSON_SKIP] {safeStem}.json too large ({jsonText.Length / 1024} KB)");
                        }
                        catch (Exception exJ)
                        {
                            DLog($"  [JSON_ERR] {safeStem}: {exJ.Message}");
                        }
                    }
                    catch (Exception exP)
                    {
                        DLog($"  [ERR] {pkgPath}: {exP.Message}");
                    }
                }
            }

            var outFileName = string.IsNullOrWhiteSpace(outName) ? "props_dump.txt" : outName!;
            if (!Path.HasExtension(outFileName)) outFileName += ".txt";
            AtomicWriteText(Path.Combine(scopeDir, outFileName), sb.ToString());
            Log.Information("[DUMP_PROPS] Wrote {Bytes:N0} chars to {File}", sb.Length, outFileName);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[DUMP_PROPS] Failed");
            AtomicWriteText(Path.Combine(scopeDir, "props_dump_error.txt"), ex + Environment.NewLine + sb);
            Environment.Exit(1);
        }
    }
}
