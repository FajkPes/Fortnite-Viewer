using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FortnitePorting.Models.Installation;

public sealed record DetectedFortniteBuild(
    string NormalizedPaksPath,
    string GameRootPath,
    bool DirectoryExists,
    bool HasArchiveFiles,
    int ArchiveFileCount,
    string? BuildVersion,
    string? CloudVersion,
    string? Changelist,
    EGame SuggestedUnrealVersion,
    string SuggestedProfileName)
{
    public string? PrimaryVersion => BuildVersion ?? CloudVersion;
    public string? PreferredApiVersion => CloudVersion ?? BuildVersion;

    public string DisplayVersionLabel => PrimaryVersion is { Length: > 0 } ver
        ? $"v{ver}"
        : "Unknown Version";

    public string DisplaySummary
    {
        get
        {
            if (!DirectoryExists)
                return "Archive directory does not exist";

            if (!HasArchiveFiles)
                return "No .pak / .utoc / .ucas archive files found";

            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(BuildVersion))
            {
                var verText = !string.IsNullOrWhiteSpace(CloudVersion)
                              && !string.Equals(CloudVersion, BuildVersion, StringComparison.OrdinalIgnoreCase)
                    ? $"v{BuildVersion} (Manifest {CloudVersion})"
                    : $"v{BuildVersion}";
                parts.Add(verText);
            }
            else if (!string.IsNullOrWhiteSpace(CloudVersion))
            {
                parts.Add($"v{CloudVersion}");
            }
            else
            {
                parts.Add("Version metadata missing");
            }

            if (!string.IsNullOrWhiteSpace(Changelist))
                parts.Add($"CL {Changelist}");

            parts.Add($"{ArchiveFileCount} archive files");
            return string.Join(" • ", parts);
        }
    }
}

public static class FortniteBuildDetector
{
    private static readonly string[] ArchiveExtensions = [".pak", ".utoc", ".ucas"];

    public static string NormalizePaksDirectory(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return string.Empty;

        var trimmed = Path.TrimEndingDirectorySeparator(rawPath.Trim());
        if (string.IsNullOrEmpty(trimmed))
            return rawPath.Trim();

        try
        {
            var candidateFull = Path.Combine(trimmed, "FortniteGame", "Content", "Paks");
            if (Directory.Exists(candidateFull))
                return candidateFull;

            var candidateContent = Path.Combine(trimmed, "Content", "Paks");
            if (Directory.Exists(candidateContent))
                return candidateContent;

            var candidatePaks = Path.Combine(trimmed, "Paks");
            if (Directory.Exists(candidatePaks))
                return candidatePaks;
        }
        catch
        {
            return trimmed;
        }

        return trimmed;
    }

    public static bool PathsEqual(string? pathA, string? pathB)
    {
        var normA = NormalizeComparablePath(NormalizePaksDirectory(pathA));
        var normB = NormalizeComparablePath(NormalizePaksDirectory(pathB));
        return !string.IsNullOrEmpty(normA)
               && string.Equals(normA, normB, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeComparablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return Path.TrimEndingDirectorySeparator(path.Trim().Replace('/', '\\'));
        }
    }

    public static string ResolveGameRoot(string? paksOrGamePath)
    {
        var normalized = NormalizePaksDirectory(paksOrGamePath);
        if (string.IsNullOrWhiteSpace(normalized))
            return string.Empty;

        try
        {
            var dir = new DirectoryInfo(normalized);
            while (dir is not null)
            {
                if (dir.Name.Equals("FortniteGame", StringComparison.OrdinalIgnoreCase) && dir.Parent is not null)
                    return dir.Parent.FullName;

                if (Directory.Exists(Path.Combine(dir.FullName, "FortniteGame"))
                    || Directory.Exists(Path.Combine(dir.FullName, "Engine")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }
        catch
        {
            // Ignore malformed paths during live typing.
        }

        return string.Empty;
    }

    public static DetectedFortniteBuild DetectBuildInfo(string? paksOrGamePath)
    {
        var normalizedPaks = NormalizePaksDirectory(paksOrGamePath);
        var gameRoot = ResolveGameRoot(normalizedPaks);

        var dirExists = !string.IsNullOrWhiteSpace(normalizedPaks) && Directory.Exists(normalizedPaks);
        var archiveCount = 0;
        if (dirExists)
        {
            try
            {
                archiveCount = Directory.EnumerateFiles(normalizedPaks)
                    .Count(IsArchiveFile);
            }
            catch
            {
                archiveCount = 0;
            }
        }

        string? buildVersion = null;
        string? cloudVersion = null;
        string? changelist = null;
        var suggestedUnreal = EGame.GAME_UE6_0;

        if (!string.IsNullOrWhiteSpace(gameRoot))
        {
            try
            {
                var buildVersionFile = Path.Combine(gameRoot, "Engine", "Build", "Build.version");
                if (File.Exists(buildVersionFile))
                {
                    var obj = JObject.Parse(File.ReadAllText(buildVersionFile));
                    var major = obj["MajorVersion"]?.Value<int>() ?? 6;
                    var minor = obj["MinorVersion"]?.Value<int>() ?? 0;
                    suggestedUnreal = MapSuggestedUnrealVersion(major, minor);

                    changelist = obj["Changelist"]?.Value<long?>()?.ToString();
                    var branch = obj["BranchName"]?.Value<string>();
                    buildVersion = ExtractReleaseVersion(branch);
                }
            }
            catch
            {
                // Non-fatal if metadata is malformed.
            }

            try
            {
                var cloudContentFile = Path.Combine(gameRoot, "Cloud", "cloudcontent.json");
                if (File.Exists(cloudContentFile))
                {
                    var obj = JObject.Parse(File.ReadAllText(cloudContentFile));
                    var rawCloudVer = obj["BuildVersion"]?.Value<string>();
                    cloudVersion = ExtractReleaseVersion(rawCloudVer);
                }
            }
            catch
            {
                // Non-fatal if metadata is malformed.
            }
        }

        var suggestedName = BuildSuggestedProfileName(gameRoot, buildVersion ?? cloudVersion);

        return new DetectedFortniteBuild(
            NormalizedPaksPath: normalizedPaks,
            GameRootPath: gameRoot,
            DirectoryExists: dirExists,
            HasArchiveFiles: archiveCount > 0,
            ArchiveFileCount: archiveCount,
            BuildVersion: buildVersion,
            CloudVersion: cloudVersion,
            Changelist: changelist,
            SuggestedUnrealVersion: suggestedUnreal,
            SuggestedProfileName: suggestedName);
    }

    public static async Task<IReadOnlyList<string>> FindEpicLauncherArchiveDirectoriesAsync()
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfValid(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                return;

            var normalized = NormalizeComparablePath(candidate);
            if (!Directory.Exists(normalized) || !seen.Add(normalized))
                return;

            results.Add(normalized);
        }

        // EGL v2
        try
        {
            var installationsFile = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "com.epicgames.eglv2",
                "installations.jsonl");

            if (File.Exists(installationsFile))
            {
                var installations = new Dictionary<string, EGLV2Entry>(StringComparer.OrdinalIgnoreCase);
                await foreach (var line in File.ReadLinesAsync(installationsFile))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    EGLV2Entry? entry;
                    try
                    {
                        entry = JsonConvert.DeserializeObject<EGLV2Entry>(line);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }

                    if (entry?.InstallationId is not null)
                        installations[entry.InstallationId] = entry;
                }

                foreach (var entry in installations.Values
                             .Where(x => x.Complete
                                         && string.Equals(x.Namespace, "fn", StringComparison.OrdinalIgnoreCase)
                                         && string.Equals(x.ArtifactId, "Fortnite", StringComparison.OrdinalIgnoreCase))
                             .OrderByDescending(x => x.WrittenAt))
                {
                    if (!string.IsNullOrWhiteSpace(entry.Dir))
                        AddIfValid(Path.Combine(entry.Dir, "FortniteGame", "Content", "Paks"));
                }
            }
        }
        catch
        {
            // Ignore Epic Launcher v2 read issues when running restricted.
        }

        // EGL v1
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                var launcherInstalledPath = Path.Combine(drive.Name, "ProgramData", "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat");
                if (!File.Exists(launcherInstalledPath)) continue;

                var list = JsonConvert.DeserializeObject<EGLV1List>(await File.ReadAllTextAsync(launcherInstalledPath));
                var fortniteInfo = list?.InstallationList.FirstOrDefault(x =>
                    string.Equals(x.AppName, "Fortnite", StringComparison.OrdinalIgnoreCase));

                if (!string.IsNullOrWhiteSpace(fortniteInfo?.InstallLocation))
                    AddIfValid(Path.Combine(fortniteInfo.InstallLocation, "FortniteGame", "Content", "Paks"));
            }
        }
        catch
        {
            // Ignore Epic Launcher v1 read issues when running restricted.
        }

        return results;
    }

    public static string? FindMatchingLocalMappings(DirectoryInfo dataFolder, params string?[] versions)
    {
        if (!dataFolder.Exists)
            return null;

        var usmaps = dataFolder.GetFiles("*.usmap");
        if (usmaps.Length == 0)
            return null;

        foreach (var rawVersion in versions)
        {
            var version = rawVersion?.Trim();
            if (string.IsNullOrWhiteSpace(version))
                continue;

            var exact = usmaps.FirstOrDefault(f =>
                Path.GetFileNameWithoutExtension(f.Name).Equals(version, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
                return exact.FullName;

            var contains = usmaps
                .Where(f => Regex.IsMatch(f.Name, $@"(?<![0-9.]){Regex.Escape(version)}(?![0-9])", RegexOptions.IgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (contains is not null)
                return contains.FullName;
        }

        return null;
    }

    private static bool IsArchiveFile(string path)
    {
        foreach (var ext in ArchiveExtensions)
        {
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string? ExtractReleaseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var text = raw.Trim();
        const string marker = "Release-";
        var idx = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
            text = text[(idx + marker.Length)..];

        var clIdx = text.IndexOf("-CL-", StringComparison.OrdinalIgnoreCase);
        if (clIdx >= 0)
            text = text[..clIdx];

        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static string BuildSuggestedProfileName(string gameRoot, string? version)
    {
        var versionPart = !string.IsNullOrWhiteSpace(version) ? $"Fortnite {version}" : "Fortnite";
        if (string.IsNullOrWhiteSpace(gameRoot))
            return versionPart;

        try
        {
            var rootInfo = new DirectoryInfo(gameRoot);
            var folderLabel = rootInfo.Name.Equals("Fortnite", StringComparison.OrdinalIgnoreCase) && rootInfo.Parent is not null
                ? rootInfo.Parent.Name
                : rootInfo.Name;

            if (string.IsNullOrWhiteSpace(folderLabel)
                || folderLabel.Equals("Games", StringComparison.OrdinalIgnoreCase)
                || folderLabel.Equals("Epic Games", StringComparison.OrdinalIgnoreCase)
                || folderLabel.Equals("Fortnite", StringComparison.OrdinalIgnoreCase))
            {
                return versionPart;
            }

            return $"{versionPart} ({folderLabel})";
        }
        catch
        {
            return versionPart;
        }
    }

    private static EGame MapSuggestedUnrealVersion(int major, int minor)
    {
        if (major >= 6)
            return EGame.GAME_UE6_0;

        if (major == 5)
        {
            return minor switch
            {
                >= 8 => EGame.GAME_UE5_8,
                7 => EGame.GAME_UE5_7,
                6 => EGame.GAME_UE5_6,
                5 => EGame.GAME_UE5_5,
                4 => EGame.GAME_UE5_4,
                3 => EGame.GAME_UE5_3,
                2 => EGame.GAME_UE5_2,
                1 => EGame.GAME_UE5_1,
                _ => EGame.GAME_UE5_0
            };
        }

        return EGame.GAME_UE4_LATEST;
    }

    private sealed class EGLV1List
    {
        public List<EGLV1Entry> InstallationList { get; set; } = [];
    }

    private sealed class EGLV1Entry
    {
        public string InstallLocation { get; set; } = string.Empty;
        public string AppName { get; set; } = string.Empty;
    }

    private sealed class EGLV2Entry
    {
        [JsonProperty("installationId")] public string? InstallationId { get; set; }
        [JsonProperty("complete")] public bool Complete { get; set; }
        [JsonProperty("dir")] public string? Dir { get; set; }
        [JsonProperty("namespace")] public string? Namespace { get; set; }
        [JsonProperty("artifactId")] public string? ArtifactId { get; set; }
        [JsonProperty("writtenAt")] public DateTimeOffset? WrittenAt { get; set; }
    }
}
