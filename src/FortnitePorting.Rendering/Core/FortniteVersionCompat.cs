using System.Text.RegularExpressions;
using CUE4Parse.UE4.Versions;
using Serilog;

namespace FortnitePorting.Rendering.Core;

/// <summary>
/// Single source of truth for the active Fortnite version and isolated pre-v44.00 compatibility flags.
/// Primary rendering target is v44.10+ (UE 6.0.0). Version-specific legacy workarounds MUST be gated by
/// <see cref="IsPre44"/> so fixing older builds (e.g. v43.12) never regresses current Fortnite.
/// </summary>
public static partial class FortniteVersionCompat
{
    public static string ActiveBranch { get; private set; } = "unknown";
    public static int Major { get; private set; }
    public static int Minor { get; private set; }
    public static EGame ActiveUnrealVersion { get; private set; } = EGame.GAME_UE6_0;
    public static string ActiveUsmapPath { get; private set; } = string.Empty;
    public static string ActiveArchiveDirectory { get; private set; } = string.Empty;
    public static string MismatchWarning { get; private set; } = string.Empty;

    /// <summary>True when active build is known to be older than Fortnite v44.00 (e.g. v43.12 Delilah).</summary>
    public static bool IsPre44 => Major > 0 && Major < 44;

    /// <summary>True when active build is Fortnite v44.00 or newer (primary target: v44.10).</summary>
    public static bool IsV44OrNewer => Major >= 44 || Major == 0;

    [GeneratedRegex(@"Release-(\d+)\.(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex BranchVersionRegex();

    [GeneratedRegex(@"(?:^|[\\/_-])(\d{2})\.(\d{1,2})(?:$|[\\/_.-])")]
    private static partial Regex LooseVersionRegex();

    public static void Configure(
        string archiveDirectory,
        EGame unrealVersion,
        string? branchHint = null,
        string? usmapPath = null)
    {
        ActiveArchiveDirectory = archiveDirectory ?? string.Empty;
        ActiveUnrealVersion = unrealVersion;
        ActiveUsmapPath = usmapPath ?? string.Empty;
        ActiveBranch = branchHint ?? string.Empty;
        Major = 0;
        Minor = 0;
        MismatchWarning = string.Empty;

        // 1. Prefer authoritative Engine/Build/Build.version when present beside Content/Paks.
        if (!string.IsNullOrWhiteSpace(archiveDirectory))
        {
            var buildVersionPath = TryFindBuildVersionJson(archiveDirectory);
            if (buildVersionPath is not null)
            {
                try
                {
                    var text = File.ReadAllText(buildVersionPath);
                    var mBranch = BranchVersionRegex().Match(text);
                    if (mBranch.Success)
                    {
                        Major = int.Parse(mBranch.Groups[1].Value);
                        Minor = int.Parse(mBranch.Groups[2].Value);
                        ActiveBranch = $"Release-{Major}.{Minor}";
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning("VERSION_COMPAT: Failed to parse {Path}: {Message}", buildVersionPath, ex.Message);
                }
            }
        }

        // 2. Fallback to explicit branch hint (API version) or archive folder name.
        if (Major == 0 && !string.IsNullOrWhiteSpace(branchHint))
        {
            var m = BranchVersionRegex().Match(branchHint);
            if (!m.Success) m = LooseVersionRegex().Match(branchHint);
            if (m.Success)
            {
                Major = int.Parse(m.Groups[1].Value);
                Minor = int.Parse(m.Groups[2].Value);
                ActiveBranch = $"Release-{Major}.{Minor}";
            }
        }
        if (Major == 0 && !string.IsNullOrWhiteSpace(archiveDirectory))
        {
            var m = LooseVersionRegex().Match(archiveDirectory);
            if (m.Success)
            {
                Major = int.Parse(m.Groups[1].Value);
                Minor = int.Parse(m.Groups[2].Value);
                ActiveBranch = $"Release-{Major}.{Minor} (path)";
            }
        }

        // 3. Detect common profile mismatches early (.usmap version or EGame mismatch).
        var warnings = new List<string>();
        if (Major >= 44 && unrealVersion < EGame.GAME_UE6_0)
            warnings.Add($"Fortnite v{Major}.{Minor} expects GAME_UE6_0, active={unrealVersion}");
        if (Major > 0 && Major < 44 && unrealVersion >= EGame.GAME_UE6_0)
            warnings.Add($"Fortnite v{Major}.{Minor} is pre-v44, active EGame={unrealVersion} may break package reads");

        if (!string.IsNullOrWhiteSpace(usmapPath))
        {
            var usmapName = Path.GetFileName(usmapPath);
            var um = LooseVersionRegex().Match(usmapName);
            if (um.Success && Major > 0)
            {
                var uMaj = int.Parse(um.Groups[1].Value);
                var uMin = int.Parse(um.Groups[2].Value);
                if (uMaj != Major || uMin != Minor)
                    warnings.Add($"USMAP '{usmapName}' ({uMaj}.{uMin}) differs from game v{Major}.{Minor}");
            }
        }
        else if (Major > 0)
        {
            warnings.Add($"No .usmap path configured for v{Major}.{Minor}");
        }

        MismatchWarning = string.Join(" | ", warnings);
        if (warnings.Count > 0)
            Log.Warning("VERSION_COMPAT: {Summary} | WARN: {Warn}", GetShortSummary(), MismatchWarning);
        else
            Log.Information("VERSION_COMPAT: {Summary}", GetShortSummary());
    }

    public static string GetShortSummary()
    {
        var ver = Major > 0 ? $"v{Major}.{Minor}" : "unknown";
        var mode = IsPre44 ? "Pre44-Compat" : "v44+-Primary";
        var usmap = string.IsNullOrWhiteSpace(ActiveUsmapPath) ? "none" : Path.GetFileName(ActiveUsmapPath);
        return $"{ver} [{mode}] EGame={ActiveUnrealVersion} Usmap={usmap}";
    }

    private static string? TryFindBuildVersionJson(string archiveDirectory)
    {
        var cur = new DirectoryInfo(archiveDirectory);
        for (var i = 0; i < 4 && cur is not null; i++)
        {
            var candidate = Path.Combine(cur.FullName, "Engine", "Build", "Build.version");
            if (File.Exists(candidate)) return candidate;
            cur = cur.Parent;
        }
        return null;
    }
}
