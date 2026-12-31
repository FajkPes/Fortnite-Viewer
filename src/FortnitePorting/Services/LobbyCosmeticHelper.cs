using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.i18N;
using FortnitePorting.Exporting;
using FortnitePorting.Exporting.Models;
using FortnitePorting.Exporting.Styles;
using FortnitePorting.Exporting.Types;

namespace FortnitePorting.Services;

public sealed partial class LobbyCatalogOption(
    string id,
    string name,
    string category,
    string? iconPath = null,
    string? vfsPath = null,
    string? rarity = null) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Category { get; } = category;
    public string? IconPath { get; } = iconPath;
    public string? VfsPath { get; } = vfsPath;
    public string? Rarity { get; } = rarity;
    public bool IsNoneOption => Id.Equals("NONE", StringComparison.OrdinalIgnoreCase);
    public bool ShowPlaceholderIcon => Icon is null && !IsNoneOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlaceholderIcon))]
    private Bitmap? _icon;

    public string Display => string.IsNullOrWhiteSpace(Name) || Name.Equals(Id, StringComparison.OrdinalIgnoreCase)
        ? Id
        : $"{Name}  ({Id})";
    public override string ToString() => Display;
}

public sealed partial class LobbyStyleOption(
    string name,
    string channel,
    FStructFallback structData,
    UTexture2D? previewTexture = null,
    string? previewPath = null,
    bool isSelected = false,
    string? swatchHex = null) : ObservableObject
{
    public string Name { get; } = name;
    public string Channel { get; } = channel;
    public FStructFallback StructData { get; } = structData;
    public UTexture2D? PreviewTexture { get; } = previewTexture;
    public string? PreviewPath { get; } = previewPath;
    public string? SwatchHex { get; } = swatchHex;
    public bool HasSwatch => !string.IsNullOrEmpty(SwatchHex);
    public global::Avalonia.Media.IBrush? SwatchBrush =>
        HasSwatch ? new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse(SwatchHex!)) : null;
    public bool ShowFallbackIcon => Icon is null && !HasSwatch;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFallbackIcon))]
    private Bitmap? _icon;
    [ObservableProperty] private bool _isSelected = isSelected;
    public string Display => string.IsNullOrWhiteSpace(Channel) ? Name : $"{Channel}: {Name}";
    public override string ToString() => Display;
}

/// <summary>
/// Single Source of Truth for discovering, caching icons, styling, animating, and exporting Outfits &amp; Sidekicks
/// for any 3D Lobby scene (shared by Lobbies tab, interactive Lobby UI Overlay, and SelfTestRunner).
/// </summary>
public static class LobbyCosmeticHelper
{
    private static Dictionary<string, List<LobbyCatalogOption>>? _catalogCache;
    private static readonly Dictionary<string, string> _idToVfsPath = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Bitmap> _iconMemoryCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim _iconDecodeGate = new(4, 4);
    private static readonly object _catalogLock = new();

    public static void ClearCaches()
    {
        lock (_catalogLock)
        {
            _catalogCache = null;
            _idToVfsPath.Clear();
        }
        foreach (var kv in _iconMemoryCache)
        {
            try { kv.Value.Dispose(); } catch { }
        }
        _iconMemoryCache.Clear();
    }

    public static IReadOnlyList<LobbyCatalogOption> GetCatalogOptions(string category, AbstractVfsFileProvider? provider = null)
    {
        lock (_catalogLock)
        {
            if (_catalogCache is null)
            {
                _catalogCache = new Dictionary<string, List<LobbyCatalogOption>>(StringComparer.OrdinalIgnoreCase);
                TryLoadCatalogFromDisk(_catalogCache);
            }

            if (!_catalogCache.TryGetValue(category, out var list))
            {
                list = [];
                _catalogCache[category] = list;
            }

            // Live VFS discovery for categories absent from prebuilt item_catalog.json.gz (cached once per session!)
            if (provider is not null && list.Count == 0)
            {
                if (category.Equals("sidekick", StringComparison.OrdinalIgnoreCase))
                {
                    PopulateFromVfs(list, provider, "sidekick", k =>
                    {
                        var nm = Path.GetFileNameWithoutExtension(k);
                        if (!nm.StartsWith("Companion_", StringComparison.OrdinalIgnoreCase)) return null;
                        if (nm.Contains("ReactFX", StringComparison.OrdinalIgnoreCase) || nm.Contains("Default", StringComparison.OrdinalIgnoreCase)) return null;
                        return CleanAssetLabel(nm, "Companion_");
                    });
                }
                else if (category.Equals("wrap", StringComparison.OrdinalIgnoreCase))
                {
                    PopulateFromVfs(list, provider, "wrap", k =>
                    {
                        if (!k.Contains("/Items/Cosmetics/ItemWraps/", StringComparison.OrdinalIgnoreCase)) return null;
                        var nm = Path.GetFileNameWithoutExtension(k);
                        if (IsExcludedCatalogStem(nm)) return null;
                        return CleanAssetLabel(nm, "Wrap_");
                    });
                }
                else if (category.Equals("aura", StringComparison.OrdinalIgnoreCase))
                {
                    PopulateFromVfs(list, provider, "aura", k =>
                    {
                        if (!k.Contains("/Items/Auras/ItemDefs/", StringComparison.OrdinalIgnoreCase)) return null;
                        var nm = Path.GetFileNameWithoutExtension(k);
                        if (IsExcludedCatalogStem(nm)) return null;
                        return CleanAssetLabel(nm, "SparksAura_", "Aura_");
                    });
                }
                else if (category.Equals("instrument", StringComparison.OrdinalIgnoreCase))
                {
                    PopulateFromVfs(list, provider, "instrument", k =>
                    {
                        if (!k.Contains("/SparksCosmetics/Content/Items/Cosmetics/", StringComparison.OrdinalIgnoreCase)) return null;
                        var nm = Path.GetFileNameWithoutExtension(k);
                        if (IsExcludedCatalogStem(nm)) return null;
                        return CleanAssetLabel(nm, "Sparks_", "BID_", "Pickaxe_");
                    });
                }
                else if (category.Equals("jamtrack", StringComparison.OrdinalIgnoreCase))
                {
                    PopulateFromVfs(list, provider, "jamtrack", k =>
                    {
                        if (!k.Contains("/SparksSongTemplates/Content/Items/", StringComparison.OrdinalIgnoreCase)) return null;
                        var nm = Path.GetFileNameWithoutExtension(k);
                        if (IsExcludedCatalogStem(nm)) return null;
                        return CleanAssetLabel(nm, "SparksSongPart_", "SparksSong_", "SID_");
                    });
                }
            }
            else if (category.Equals("sidekick", StringComparison.OrdinalIgnoreCase) && provider is not null)
            {
                // Ensure newly mounted Sidekicks still show alongside catalog entries
                PopulateFromVfs(list, provider, "sidekick", k =>
                {
                    var nm = Path.GetFileNameWithoutExtension(k);
                    if (!nm.StartsWith("Companion_", StringComparison.OrdinalIgnoreCase)) return null;
                    if (nm.Contains("ReactFX", StringComparison.OrdinalIgnoreCase) || nm.Contains("Default", StringComparison.OrdinalIgnoreCase)) return null;
                    return CleanAssetLabel(nm, "Companion_");
                });
            }

            if (category.Equals("outfit", StringComparison.OrdinalIgnoreCase)
                && list.All(x => !x.Id.Equals("CID_527_Athena_Commando_F_StreetFashionRed", StringComparison.OrdinalIgnoreCase)))
            {
                list.Insert(0, new LobbyCatalogOption("CID_527_Athena_Commando_F_StreetFashionRed", "Ruby", "outfit"));
            }

            if (category.Equals("sidekick", StringComparison.OrdinalIgnoreCase)
                && list.All(x => !x.Id.Equals("Companion_SitPlant", StringComparison.OrdinalIgnoreCase)))
            {
                list.Insert(0, new LobbyCatalogOption("Companion_SitPlant", "Bonesy", "sidekick"));
            }

            return list
                .OrderBy(x =>
                    x.Id.Equals("CID_527_Athena_Commando_F_StreetFashionRed", StringComparison.OrdinalIgnoreCase) ? 0
                    : x.Id.Equals("Companion_SitPlant", StringComparison.OrdinalIgnoreCase) ? 0
                    : 1)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    private static bool IsExcludedCatalogStem(string nm) =>
        nm.Contains("Random", StringComparison.OrdinalIgnoreCase)
        || nm.Contains("Placeholder", StringComparison.OrdinalIgnoreCase)
        || nm.Contains("Default", StringComparison.OrdinalIgnoreCase)
        || nm.Contains("None", StringComparison.OrdinalIgnoreCase);

    private static string CleanAssetLabel(string stem, params string[] prefixes)
    {
        var s = stem;
        foreach (var p in prefixes)
        {
            if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                s = s[p.Length..];
                break;
            }
        }
        // Strip leading numeric catalog IDs such as "191_" or "001_"
        var u = s.IndexOf('_');
        if (u > 0 && u <= 4 && s[..u].All(char.IsDigit))
            s = s[(u + 1)..];
        return s.Replace('_', ' ').Trim();
    }

    private static void PopulateFromVfs(List<LobbyCatalogOption> list, AbstractVfsFileProvider provider, string category, Func<string, string?> labelSelector)
    {
        var seen = new HashSet<string>(list.Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var k in provider.Files.Keys)
        {
            if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
            var label = labelSelector(k);
            if (string.IsNullOrWhiteSpace(label)) continue;
            var nm = Path.GetFileNameWithoutExtension(k);
            if (!seen.Add(nm)) continue;
            _idToVfsPath.TryAdd(nm, k);
            list.Add(new LobbyCatalogOption(nm, label, category, vfsPath: k));
        }
    }

    public static async Task<UTexture2D?> LoadLoadingScreenTextureAsync(AbstractVfsFileProvider provider, string itemId)
    {
        var key = FindAssetKey(provider, itemId);
        if (key is null) return null;
        var pkg = await provider.LoadPackageAsync(key[..^7]).ConfigureAwait(false);
        var def = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("LoadingScreen", StringComparison.OrdinalIgnoreCase))
                  ?? pkg.GetExports().FirstOrDefault();
        if (def is null) return null;
        foreach (var propName in new[] { "BackgroundImage", "LargePreviewImage", "PreviewImage" })
        {
            if (def.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath soft, propName)
                && !string.IsNullOrWhiteSpace(soft.AssetPathName.Text))
            {
                var p = soft.AssetPathName.Text;
                var dot = p.IndexOf('.');
                if (dot > 0) p = p[..dot];
                var tex = await provider.SafeLoadPackageObjectAsync<UTexture2D>(p).ConfigureAwait(false);
                if (tex is not null) return tex;
            }
            if (def.TryGetValue(out UTexture2D direct, propName))
                return direct;
        }
        return null;
    }

    private static string? GetPropCI(JsonElement el, string a, string b)
    {
        if (el.TryGetProperty(a, out var p) && p.ValueKind == JsonValueKind.String) return p.GetString();
        if (el.TryGetProperty(b, out var q) && q.ValueKind == JsonValueKind.String) return q.GetString();
        return null;
    }

    private static void TryLoadCatalogFromDisk(Dictionary<string, List<LobbyCatalogOption>> target)
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            {
                var cat = Path.Combine(dir.FullName, "TestOutput", "pak_catalog", "item_catalog.json.gz");
                if (!File.Exists(cat)) continue;
                using var fs = File.OpenRead(cat);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                using var doc = JsonDocument.Parse(gz);
                var itemsProp = doc.RootElement.TryGetProperty("items", out var itLower) ? itLower
                    : doc.RootElement.TryGetProperty("Items", out var itUpper) ? itUpper
                    : default;
                if (itemsProp.ValueKind != JsonValueKind.Array) break;

                foreach (var el in itemsProp.EnumerateArray())
                {
                    // Support PascalCase (item_catalog.json.gz v2: Category/Id/DisplayName/IconPath/VfsPath/Rarity) & lowercase!
                    var catName = GetPropCI(el, "Category", "category");
                    var id = GetPropCI(el, "Id", "id");
                    var nm = GetPropCI(el, "DisplayName", "name");
                    var iconPath = GetPropCI(el, "IconPath", "iconPath") ?? GetPropCI(el, "LargeIconPath", "largeIconPath");
                    var vfsPath = GetPropCI(el, "VfsPath", "vfsPath");
                    var rarity = GetPropCI(el, "Rarity", "rarity");
                    if (string.IsNullOrWhiteSpace(catName) || string.IsNullOrWhiteSpace(id)) continue;
                    if (!string.IsNullOrWhiteSpace(vfsPath)) _idToVfsPath[id] = vfsPath;
                    if (!target.TryGetValue(catName, out var bucket))
                    {
                        bucket = [];
                        target[catName] = bucket;
                    }
                    bucket.Add(new LobbyCatalogOption(id, string.IsNullOrWhiteSpace(nm) ? id : nm, catName, iconPath, vfsPath, rarity));
                }
                break;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[LobbyCosmeticHelper] Failed loading item_catalog.json.gz");
        }
    }

    public static string? FindAssetKey(AbstractVfsFileProvider provider, string needle)
    {
        if (string.IsNullOrWhiteSpace(needle)) return null;
        var q = needle.Trim();
        lock (_catalogLock)
        {
            if (_idToVfsPath.TryGetValue(q, out var cachedVfs) && provider.Files.ContainsKey(cachedVfs))
                return cachedVfs;
        }
        return provider.Files.Keys.FirstOrDefault(k =>
                   k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                   && Path.GetFileNameWithoutExtension(k).Equals(q, StringComparison.OrdinalIgnoreCase))
               ?? provider.Files.Keys.FirstOrDefault(k =>
                   k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                   && Path.GetFileNameWithoutExtension(k).Contains(q, StringComparison.OrdinalIgnoreCase)
                   && !Path.GetFileNameWithoutExtension(k).StartsWith("JIDO_", StringComparison.OrdinalIgnoreCase));
    }

    public static List<LobbyStyleOption> GetStyleOptions(UObject itemDef)
    {
        var list = new List<LobbyStyleOption>();
        var variants = itemDef.GetOrDefault<UObject[]>("ItemVariants", []);
        foreach (var variant in variants)
        {
            var channel = variant.GetOrDefault<FText?>("VariantChannelName")?.Text ?? "Style";
            var arrayProp = variant.ExportType switch
            {
                "FortCosmeticMaterialVariant" => "MaterialOptions",
                "FortCosmeticCharacterPartVariant" => "PartOptions",
                "FortCosmeticParticleVariant" => "ParticleOptions",
                "FortCosmeticMeshVariant" => "MeshOptions",
                "FortCosmeticMorphTargetVariant" => "MorphTargetOptions",
                "FortCosmeticLoadoutTagDrivenVariant" => "Variants",
                "FortCosmeticRichColorVariant" => "RichColorOptions",
                _ => null
            };
            if (arrayProp is null) continue;
            var opts = variant.GetOrDefault<FStructFallback[]>(arrayProp, []);
            if (opts.Length == 0 && variant.ExportType == "FortCosmeticRichColorVariant")
            {
                if (variant.TryGetValue(out FStructFallback inlineVar, "InlineVariant"))
                    opts = inlineVar.GetOrDefault<FStructFallback[]>("RichColorOptions", []);
                if (opts.Length == 0)
                    opts = variant.GetOrDefault<FStructFallback[]>("ColorOptions", []);
            }
            foreach (var opt in opts)
            {
                var vName = opt.GetOrDefault<FText?>("VariantName")?.Text ?? string.Empty;
                if (string.IsNullOrWhiteSpace(vName) || vName.Equals("Empty", StringComparison.OrdinalIgnoreCase)) continue;
                UTexture2D? prevTex = null;
                string? prevPath = null;
                if (opt.TryGetValue(out UTexture2D directTex, "PreviewImage"))
                    prevTex = directTex;
                else if (opt.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath softImg, "PreviewImage")
                         && !string.IsNullOrWhiteSpace(softImg.AssetPathName.Text))
                    prevPath = softImg.AssetPathName.Text;
                string? swatchHex = null;
                if (opt.TryGetValue(out global::CUE4Parse.UE4.Objects.Core.Math.FLinearColor swCol, "CustomColor")
                    || opt.TryGetValue(out swCol, "Color")
                    || opt.TryGetValue(out swCol, "SwatchColor")
                    || opt.TryGetValue(out swCol, "PreviewColor"))
                {
                    var r = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(swCol.R, 0f, 1f), 1f / 2.2f) * 255f), 0, 255);
                    var g = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(swCol.G, 0f, 1f), 1f / 2.2f) * 255f), 0, 255);
                    var b = (byte)Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(swCol.B, 0f, 1f), 1f / 2.2f) * 255f), 0, 255);
                    swatchHex = $"#{r:X2}{g:X2}{b:X2}";
                }
                list.Add(new LobbyStyleOption(vName, channel, opt, prevTex, prevPath, isSelected: false, swatchHex: swatchHex));
            }
        }
        return list;
    }

    public static Bitmap? DecodeStylePreviewBitmap(UTexture2D? tex, int maxDim = 128) =>
        tex is null ? null : DecodeTextureToAvaloniaBitmap(tex, maxDim);

    public static async Task<(UObject? ItemDef, MeshExport[]? Exports)> ExportForLobbyAsync(
        ExportService exporter,
        SettingsService settings,
        AbstractVfsFileProvider provider,
        string assetNeedle,
        EExportType fallbackType,
        string? preferredStyleName = null,
        IReadOnlyCollection<LobbyStyleOption>? selectedStyles = null)
    {
        var key = FindAssetKey(provider, assetNeedle);
        if (key is null) return (null, null);

        var pkg = await provider.LoadPackageAsync(key[..^7]);
        var obj = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase))
                  ?? pkg.GetExports().FirstOrDefault();
        if (obj is null) return (null, null);

        var exportStyles = Array.Empty<ExportStyleBase>();
        if (selectedStyles is { Count: > 0 })
        {
            exportStyles = selectedStyles
                .Select(s => (ExportStyleBase)new ExportStructStyle { StyleData = s.StructData })
                .ToArray();
        }
        else if (!string.IsNullOrWhiteSpace(preferredStyleName))
        {
            var allStyles = GetStyleOptions(obj);
            var matched = allStyles.FirstOrDefault(s => s.Name.Equals(preferredStyleName, StringComparison.OrdinalIgnoreCase))
                          ?? allStyles.FirstOrDefault(s => s.Name.Contains(preferredStyleName, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
                exportStyles = [new ExportStructStyle { StyleData = matched.StructData }];
        }

        var meta = settings.ExportSettings.CreateExportMeta(EExportLocation.Viewer);
        var session = exporter.CreateViewerSession(meta);
        var expType = Exporter.DetermineExportType(obj);
        if (expType == EExportType.None) expType = fallbackType;
        var data = await session.RunAsync(() => [session.CreateExport(obj.Name, obj, expType, exportStyles, null)]);
        return (obj, data.Exports.OfType<MeshExport>().ToArray());
    }

    /// <summary>
    /// Universal looping animation resolver for ALL CosmeticCompanions Sidekicks:
    /// checks the companion's own Animation/ directory first, then safely shares Quadruped
    /// core looping idles (SitPlant_RCT_NonDance_Lp / COR_Stand_Pose) only for Quadruped rigs.
    /// </summary>
    public static async Task<UAnimationAsset?> LoadCompanionPoseAsync(AbstractVfsFileProvider provider, string sidekickId)
    {
        if (string.IsNullOrWhiteSpace(sidekickId)) return null;
        var animNeedle = sidekickId.Replace("Companion_", "", StringComparison.OrdinalIgnoreCase);

        bool IsGoodAnim(string k) =>
            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
            && k.Contains("/Animation/", StringComparison.OrdinalIgnoreCase)
            && k.Contains(animNeedle, StringComparison.OrdinalIgnoreCase)
            && !k.Contains("_ADD", StringComparison.OrdinalIgnoreCase)
            && !k.Contains("Angry", StringComparison.OrdinalIgnoreCase)
            && !k.Contains("Worried", StringComparison.OrdinalIgnoreCase)
            && !k.Contains("HitReact", StringComparison.OrdinalIgnoreCase)
            && !k.Contains("Attack", StringComparison.OrdinalIgnoreCase)
            && !k.Contains("Sleep", StringComparison.OrdinalIgnoreCase)
            && !k.Contains("Audio/", StringComparison.OrdinalIgnoreCase)
            && !k.Contains("Choosers/", StringComparison.OrdinalIgnoreCase);

        var animKey = provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_Idle_Lp", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_COR_Idle", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_Antic_Lookaround", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_Antic_", StringComparison.OrdinalIgnoreCase) && !k.Contains("Spawn", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_RCT_NonDance_Lp", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_RCT_Happy_01_M", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_RCT_Happy_02_M", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_ACT_1", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_COR_Stand_Pose", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_COR_Sit_Pose", StringComparison.OrdinalIgnoreCase))
                      ?? provider.Files.Keys.FirstOrDefault(k => IsGoodAnim(k) && k.Contains("_COR_Base_Pose", StringComparison.OrdinalIgnoreCase));

        // Many Quadruped Sidekicks (e.g. TreeMutt/Woodsy, ViperBucket/Direwolf Pup, AutoMeow) share the core Quadruped rig
        // and only ship Emote montages in their own folder -> reuse SitPlant's looping core animation!
        if (animKey is null)
        {
            var isQuadruped = provider.Files.Keys.Any(k =>
                k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                && k.Contains("/Quadruped/", StringComparison.OrdinalIgnoreCase)
                && k.Contains(animNeedle, StringComparison.OrdinalIgnoreCase));
            if (isQuadruped)
            {
                animKey = provider.Files.Keys.FirstOrDefault(k => k.EndsWith("SitPlant_RCT_NonDance_Lp.uasset", StringComparison.OrdinalIgnoreCase))
                          ?? provider.Files.Keys.FirstOrDefault(k => k.EndsWith("SitPlant_COR_Stand_Pose.uasset", StringComparison.OrdinalIgnoreCase));
            }
        }
        if (animKey is null) return null;
        var aPkg = await provider.LoadPackageAsync(animKey[..^7]);
        return aPkg.GetExports().OfType<UAnimationAsset>().FirstOrDefault();
    }

    /// <summary>
    /// Resolves the playable UAnimMontage/UAnimSequence for any mounted Emote (EID_* / AthenaDanceItemDefinition).
    /// </summary>
    public static async Task<UAnimMontage?> LoadEmoteMontageAsync(AbstractVfsFileProvider provider, string emoteId, bool preferFemale = true)
    {
        if (string.IsNullOrWhiteSpace(emoteId)) return null;
        try
        {
            var key = FindAssetKey(provider, emoteId);
            if (key is null) return null;
            var pkg = await provider.LoadPackageAsync(key[..^7]);
            var def = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase))
                      ?? pkg.GetExports().FirstOrDefault();
            if (def is null) return null;

            string[] props = preferFemale
                ? ["AnimationFemaleOverride", "Animation", "AnimationMaleOverride"]
                : ["AnimationMaleOverride", "Animation", "AnimationFemaleOverride"];
            foreach (var pName in props)
            {
                if (def.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath sp, pName)
                    && !string.IsNullOrWhiteSpace(sp.AssetPathName.Text))
                {
                    var loaded = await provider.SafeLoadPackageObjectAsync<UAnimMontage>(sp.AssetPathName.Text);
                    if (loaded is not null) return loaded;
                }
            }
            foreach (var pName in props)
            {
                if (def.TryGetValue(out UAnimMontage direct, pName))
                    return direct;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[LobbyCosmeticHelper] Failed loading emote montage '{Id}'", emoteId);
        }
        return null;
    }

    public static async Task<Bitmap?> LoadUiTextureBitmapAsync(AbstractVfsFileProvider provider, string[] nameNeedles, int maxDim = 128)
    {
        try
        {
            foreach (var needle in nameNeedles)
            {
                if (_iconMemoryCache.TryGetValue(needle, out var hit)) return hit;
                var key = provider.Files.Keys.FirstOrDefault(k =>
                              k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                              && Path.GetFileNameWithoutExtension(k).Equals(needle, StringComparison.OrdinalIgnoreCase))
                          ?? provider.Files.Keys.FirstOrDefault(k =>
                              k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                              && Path.GetFileNameWithoutExtension(k).Contains(needle, StringComparison.OrdinalIgnoreCase)
                              && !Path.GetFileNameWithoutExtension(k).Contains("Normal", StringComparison.OrdinalIgnoreCase));
                if (key is null) continue;
                var pkg = await provider.LoadPackageAsync(key[..^7]);
                var tex = pkg.GetExports().OfType<UTexture2D>().FirstOrDefault();
                if (tex is null) continue;
                var bmp = DecodeTextureToAvaloniaBitmap(tex, maxDim);
                if (bmp is not null) _iconMemoryCache[needle] = bmp;
                return bmp;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[LobbyCosmeticHelper] Failed loading UI texture icon");
        }
        return null;
    }

    /// <summary>
    /// Fast in-memory cached icon loader directly from item_catalog IconPath (zero VFS scan!).
    /// </summary>
    public static async Task<Bitmap?> LoadIconByPathAsync(AbstractVfsFileProvider provider, string? iconPath, string? fallbackId = null, int maxDim = 96)
    {
        var cacheKey = !string.IsNullOrWhiteSpace(iconPath) ? iconPath! : (fallbackId ?? string.Empty);
        if (string.IsNullOrEmpty(cacheKey)) return null;
        if (_iconMemoryCache.TryGetValue(cacheKey, out var cached)) return cached;

        await _iconDecodeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_iconMemoryCache.TryGetValue(cacheKey, out cached)) return cached;
            Bitmap? bmp = null;
            if (!string.IsNullOrWhiteSpace(iconPath))
            {
                var tex = await provider.SafeLoadPackageObjectAsync<UTexture2D>(iconPath).ConfigureAwait(false);
                if (tex is not null)
                    bmp = DecodeTextureToAvaloniaBitmap(tex, maxDim);
            }
            if (bmp is null && !string.IsNullOrWhiteSpace(fallbackId))
                bmp = await LoadItemIconBitmapAsync(provider, fallbackId, maxDim).ConfigureAwait(false);

            if (bmp is not null)
                _iconMemoryCache[cacheKey] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            _iconDecodeGate.Release();
        }
    }

    public static async Task<Bitmap?> LoadItemIconBitmapAsync(AbstractVfsFileProvider provider, string assetNeedle, int maxDim = 192)
    {
        if (string.IsNullOrWhiteSpace(assetNeedle)) return null;
        if (_iconMemoryCache.TryGetValue($"id:{assetNeedle}:{maxDim}", out var cached)) return cached;
        try
        {
            var key = FindAssetKey(provider, assetNeedle);
            if (key is null) return null;
            var pkg = await provider.LoadPackageAsync(key[..^7]);
            var obj = pkg.GetExports().FirstOrDefault(e => e.ExportType.Contains("ItemDefinition", StringComparison.OrdinalIgnoreCase))
                      ?? pkg.GetExports().FirstOrDefault();
            if (obj is null) return null;

            UTexture2D? foundTex = null;
            if (obj.TryGetValue(out FInstancedStruct[] dataList, "DataList"))
            {
                foreach (var st in dataList)
                {
                    if (st.NonConstStruct is null) continue;
                    foreach (var propName in new[] { "LargeIcon", "Icon", "PreviewImage" })
                    {
                        if (st.NonConstStruct.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath softPath, propName)
                            && !string.IsNullOrWhiteSpace(softPath.AssetPathName.Text))
                        {
                            foundTex = await provider.SafeLoadPackageObjectAsync<UTexture2D>(softPath.AssetPathName.Text);
                            if (foundTex is not null) break;
                        }
                    }
                    if (foundTex is not null) break;
                }
            }
            if (foundTex is null)
            {
                foreach (var propName in new[] { "LargePreviewImage", "SmallPreviewImage" })
                {
                    if (obj.TryGetValue(out global::CUE4Parse.UE4.Objects.UObject.FSoftObjectPath sp, propName)
                        && !string.IsNullOrWhiteSpace(sp.AssetPathName.Text))
                    {
                        foundTex = await provider.SafeLoadPackageObjectAsync<UTexture2D>(sp.AssetPathName.Text);
                        if (foundTex is not null) break;
                    }
                }
            }
            if (foundTex is null)
            {
                var shortTok = assetNeedle.Split('_').LastOrDefault(t => t.Length >= 5);
                if (!string.IsNullOrWhiteSpace(shortTok))
                {
                    var iconKey = provider.Files.Keys.FirstOrDefault(k =>
                        k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("UI/Icons", StringComparison.OrdinalIgnoreCase) || k.Contains("Textures/Icons", StringComparison.OrdinalIgnoreCase))
                        && Path.GetFileNameWithoutExtension(k).Contains(shortTok, StringComparison.OrdinalIgnoreCase)
                        && Path.GetFileNameWithoutExtension(k).Contains("Icon", StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileNameWithoutExtension(k).Contains("Style", StringComparison.OrdinalIgnoreCase));
                    if (iconKey is not null)
                    {
                        var iPkg = await provider.LoadPackageAsync(iconKey[..^7]);
                        foundTex = iPkg.GetExports().OfType<UTexture2D>().FirstOrDefault();
                    }
                }
            }

            if (foundTex is null) return null;
            var bmp = DecodeTextureToAvaloniaBitmap(foundTex, maxDim);
            if (bmp is not null)
                _iconMemoryCache[$"id:{assetNeedle}:{maxDim}"] = bmp;
            return bmp;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[LobbyCosmeticHelper] Failed loading icon for '{Id}'", assetNeedle);
            return null;
        }
    }

    private static Bitmap? DecodeTextureToAvaloniaBitmap(UTexture2D tex, int maxDim)
    {
        var dec = CUE4Parse_Conversion.Textures.TextureDecoder.Decode(tex, maxDim, Shared.Options.SharedExportOptions.Default);
        if (dec is null || dec.Width <= 0 || dec.Height <= 0 || dec.Data.Length < dec.Width * dec.Height * 4)
            return null;
        using var skBmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(dec.Width, dec.Height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(dec.Data, 0, skBmp.GetPixels(), Math.Min(dec.Data.Length, dec.Width * dec.Height * 4));
        using var img = SkiaSharp.SKImage.FromBitmap(skBmp);
        using var enc = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        if (enc is null) return null;
        using var ms = new MemoryStream(enc.ToArray());
        return new Bitmap(ms);
    }
}
