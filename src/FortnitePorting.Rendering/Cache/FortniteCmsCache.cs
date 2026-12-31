using System.Text.Json;
using System.Text.RegularExpressions;
using FortnitePorting.Rendering.Data.Textures;
using Serilog;

namespace FortnitePorting.Rendering.Cache;

/// <summary>
/// Read-only resolver for Fortnite's locally downloaded CMS lobby backgrounds
/// (%LOCALAPPDATA%\FortniteGame\Saved\PersistentDownloadDir\CMS\DownloadCache.json).
/// Never hardcodes machine-specific paths and never writes to disk.
/// </summary>
public static class FortniteCmsCache
{
    public sealed record CmsLobbyBackground(string Url, string FilePath, string FileName);

    /// <summary>
    /// Host-provided decoder (e.g. SkiaSharp SKBitmap -> RGBA Texture2D) so Rendering keeps zero extra NuGet deps.
    /// Parameters: (filePath, maxDimensionPx) -> Texture2D?
    /// </summary>
    public static Func<string, int, Texture2D?>? ExternalImageDecoder { get; set; }

    private static IReadOnlyList<CmsLobbyBackground>? _cached;
    private static readonly object _lock = new();

    public static IReadOnlyList<CmsLobbyBackground> GetLobbyBackgrounds(bool forceRefresh = false)
    {
        lock (_lock)
        {
            if (_cached is not null && !forceRefresh)
                return _cached;

            var results = new List<CmsLobbyBackground>();
            try
            {
                var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(localApp))
                    return _cached = results;

                var cacheJsonPath = Path.Combine(
                    localApp,
                    "FortniteGame",
                    "Saved",
                    "PersistentDownloadDir",
                    "CMS",
                    "DownloadCache.json");

                if (!File.Exists(cacheJsonPath))
                    return _cached = results;

                using var fs = File.OpenRead(cacheJsonPath);
                using var doc = JsonDocument.Parse(fs);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return _cached = results;

                // DownloadCache.json wraps entries inside { "cache": { "<url>": { "filePath": "...", "sourceUrl": "..." } } } or top-level dict
                var entries = doc.RootElement.TryGetProperty("cache", out var cacheObj) && cacheObj.ValueKind == JsonValueKind.Object
                    ? cacheObj
                    : doc.RootElement;

                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in entries.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    var url = prop.Value.TryGetProperty("sourceUrl", out var uEl) ? uEl.GetString() ?? prop.Name : prop.Name;
                    if (!url.Contains("lobby", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!url.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                        && !url.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                        && !url.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                        && !url.Contains(".jpg?", StringComparison.OrdinalIgnoreCase)
                        && !url.Contains(".png?", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Skip tiny UI filter icons (64x64 etc.)
                    if (url.Contains("icon", StringComparison.OrdinalIgnoreCase)
                        || url.Contains("64x64", StringComparison.OrdinalIgnoreCase)
                        || url.Contains("128x128", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!prop.Value.TryGetProperty("filePath", out var fpEl)) continue;
                    var filePath = fpEl.GetString();
                    if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) continue;
                    if (!seenPaths.Add(filePath)) continue;

                    var fileName = Path.GetFileName(url.Split('?')[0]);
                    results.Add(new CmsLobbyBackground(url, filePath, fileName));
                }

                // Prefer final 4K lobbybg images first
                results.Sort((a, b) => ScoreEntry(b.FileName).CompareTo(ScoreEntry(a.FileName)));

                // Persistent repo archive fallback (docs/references/cms_lobby_backgrounds/) so lobbies keep working after future Fortnite updates rotate CDN files!
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
                {
                    var archiveDir = Path.Combine(dir.FullName, "docs", "references", "cms_lobby_backgrounds");
                    if (!Directory.Exists(archiveDir)) continue;
                    foreach (var file in Directory.EnumerateFiles(archiveDir))
                    {
                        var ext = Path.GetExtension(file);
                        if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                            && !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                            && !ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var fn = Path.GetFileName(file);
                        if (results.Any(r => r.FileName.Equals(fn, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        results.Add(new CmsLobbyBackground($"archive://{fn}", file, fn));
                    }
                    break;
                }

                results.Sort((a, b) => ScoreEntry(b.FileName).CompareTo(ScoreEntry(a.FileName)));
                Log.Information("[FortniteCmsCache] Found {Count} cached/archived lobby background image(s)", results.Count);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[FortniteCmsCache] Failed reading CMS DownloadCache.json");
            }

            return _cached = results;
        }
    }

    private static int ScoreEntry(string fileName)
    {
        var score = 0;
        if (fileName.Contains("lobbybg", StringComparison.OrdinalIgnoreCase)) score += 100;
        if (fileName.Contains("final", StringComparison.OrdinalIgnoreCase)) score += 50;
        if (fileName.Contains("4k", StringComparison.OrdinalIgnoreCase) || fileName.Contains("3840", StringComparison.OrdinalIgnoreCase)) score += 30;
        if (fileName.Contains("wip", StringComparison.OrdinalIgnoreCase)) score -= 40;
        return score;
    }

    /// <summary>
    /// Matches a real 3D Lobby Blueprint name (e.g. 'BP_Season4410Lobby') against Fortnite's cached CMS lobbybg images.
    /// Returns null for lobbies that do not have a matching cached image (e.g. Infinity backplate BP_Season4400Lobby).
    /// </summary>
    public static CmsLobbyBackground? FindBestForScene(string sceneName)
    {
        if (string.IsNullOrWhiteSpace(sceneName)) return null;
        var all = GetLobbyBackgrounds();
        if (all.Count == 0) return null;

        // Extract 4-digit season/build token like 4410 -> match "44-10" or "4410" or "44.10"
        var m = Regex.Match(sceneName, @"Season(\d{2})(\d{2})", RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        var major = m.Groups[1].Value;
        var minor = m.Groups[2].Value;
        // Skip base .00 cosmic/infinity lobbies (they use 3D nebula shader, not a 2D CMS lobbybg photo)
        if (minor == "00") return null;

        var dashToken = $"{major}-{minor}";
        var compactToken = $"{major}{minor}";
        var dotToken = $"{major}.{minor}";

        CmsLobbyBackground? best = null;
        var bestScore = int.MinValue;
        foreach (var bg in all)
        {
            var fn = bg.FileName;
            if (!fn.Contains(dashToken, StringComparison.OrdinalIgnoreCase)
                && !fn.Contains(compactToken, StringComparison.OrdinalIgnoreCase)
                && !fn.Contains(dotToken, StringComparison.OrdinalIgnoreCase))
                continue;

            var s = ScoreEntry(fn);
            if (sceneName.Contains("Winterfest", StringComparison.OrdinalIgnoreCase) && fn.Contains("winterfest", StringComparison.OrdinalIgnoreCase))
                s += 40;
            if (s > bestScore)
            {
                bestScore = s;
                best = bg;
            }
        }
        return best;
    }

    public static Texture2D? LoadTexture2D(string filePath, int maxDim = 2048)
    {
        if (string.IsNullOrWhiteSpace(filePath) || ExternalImageDecoder is null || !File.Exists(filePath))
            return null;
        try
        {
            return ExternalImageDecoder(filePath, maxDim);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[FortniteCmsCache] Failed decoding CMS lobby image '{Path}'", filePath);
            return null;
        }
    }
}
