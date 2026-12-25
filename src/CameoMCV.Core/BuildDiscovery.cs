using System.Text.RegularExpressions;
using CameoIFV.Core.Install;
using CameoIFV.Core.Model;

namespace CameoMCV.Core;

/// <summary>A Cameo build on this machine that a server could run from.</summary>
public sealed record ServerBuild(string Tag, string Dir, ReleaseChannel Channel, string Source)
{
    /// <summary>Its install record is there but cannot be read, so it is only run when picked by name.</summary>
    public bool Damaged { get; init; }

    /// <summary>What "newest" is decided by: the yyyymmdd in the tag, or for a tag without one the day it was installed.</summary>
    public int Date { get; init; }

    private static readonly string[] Required = { "OpenRA.Server.exe", "OpenRA.Game.dll", "netstandard.dll" };

    public string ServerExecutable => Path.Combine(Dir, "OpenRA.Server.exe");

    /// <summary>Files a server needs that this build lacks; empty when it is complete.</summary>
    public IReadOnlyList<string> Missing()
    {
        var missing = Required.Where(f => !File.Exists(Path.Combine(Dir, f))).ToList();
        if (!Directory.Exists(Path.Combine(Dir, "mods", "cameo")))
            missing.Add("mods/cameo");
        return missing;
    }

    public string Label => $"{Tag}  ·  {Source}";

    /// <summary>Whether a picked version means this build: its tag, or the name of its folder.</summary>
    public bool IsNamed(string name)
        => Tag.Equals(name, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(Dir).Equals(name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A folder to search, and what to call builds found there.</summary>
public sealed record BuildRoot(string Folder, string Source);

public static partial class BuildDiscovery
{
    /// <summary>
    /// Every build in the given folders, newest first. A folder counts when it, or a direct
    /// subfolder of it, contains OpenRA.Server.exe.
    /// </summary>
    public static IReadOnlyList<ServerBuild> Find(IEnumerable<BuildRoot> roots)
    {
        var builds = new Dictionary<string, ServerBuild>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (!Directory.Exists(root.Folder))
                continue;

            IEnumerable<string> folders;
            try
            {
                folders = Directory.EnumerateDirectories(root.Folder).Prepend(root.Folder).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var dir in folders)
            {
                var full = Path.GetFullPath(dir);
                if (builds.ContainsKey(full) || !File.Exists(Path.Combine(full, "OpenRA.Server.exe")))
                    continue;

                // Half-finished installs carry these suffixes until they are swapped into place.
                var name = Path.GetFileName(full);
                if (name.Contains(".staging-") || name.Contains(".backup-") || name.Contains(".old-"))
                    continue;

                builds[full] = Describe(full, root.Source);
            }
        }

        return builds.Values
            .OrderByDescending(b => b.Date)
            .ThenByDescending(b => b.Tag, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The build to run: the pinned one, or the newest complete one of the channel.</summary>
    public static ServerBuild? Choose(IReadOnlyList<ServerBuild> newestFirst, ReleaseChannel channel, string? pinnedTag)
        => newestFirst.FirstOrDefault(b =>
            b.Channel == channel
            && (pinnedTag is null ? !b.Damaged : b.IsNamed(pinnedTag))
            && b.Missing().Count == 0);

    /// <summary>The yyyymmdd in a tag such as playtest-20260709, or 0.</summary>
    public static int TagDate(string tag)
    {
        var match = EightDigits().Match(tag);
        return match.Success ? int.Parse(match.Value) : 0;
    }

    [GeneratedRegex(@"(?<!\d)20\d{6}(?!\d)")]
    private static partial Regex EightDigits();

    /// <summary>A hand-packed test build says what it is on the first line of its README_PLAYTEST.txt.</summary>
    private static string? PlaytestName(string dir)
    {
        const string lead = "Cameo DEV playtest ";
        try
        {
            var file = Path.Combine(dir, "README_PLAYTEST.txt");
            var first = File.Exists(file) ? File.ReadLines(file).FirstOrDefault()?.Trim() : null;
            return first?.StartsWith(lead, StringComparison.OrdinalIgnoreCase) == true ? first[lead.Length..].Trim() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The release a build's own manifest names, or null for one that names none.</summary>
    private static string? ManifestVersion(string dir)
    {
        try
        {
            var file = Path.Combine(dir, "mods", "cameo", "mod.yaml");
            if (!File.Exists(file))
                return null;

            var line = File.ReadLines(file)
                .SkipWhile(l => !l.StartsWith("Metadata:", StringComparison.Ordinal))
                .Skip(1)
                .TakeWhile(l => l.Length == 0 || char.IsWhiteSpace(l[0]))
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith("Version:", StringComparison.Ordinal));
            var version = line?["Version:".Length..].Trim();
            return version is not null && ReleaseName().IsMatch(version) ? version : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^(beta|playtest|release)-20\d{6}(-\d+|\w*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseName();

    private static ServerBuild Describe(string dir, string source)
    {
        var metadata = InstallRecord.Read(dir);
        var damaged = metadata is null && File.Exists(Path.Combine(dir, InstallOrchestrator.MetadataFileName));
        var playtest = metadata is null ? PlaytestName(dir) : null;
        // With no record, the build says what it is: a beta unpacked by hand must not pass for stable.
        var tag = !string.IsNullOrWhiteSpace(metadata?.Tag) ? metadata.Tag
            : playtest ?? ManifestVersion(dir) ?? Path.GetFileName(dir);
        var channel = InstallRecord.IsBetaFolder(dir) ? ReleaseChannel.Beta
            : metadata?.Channel
                ?? (playtest is not null || tag.StartsWith("beta-", StringComparison.OrdinalIgnoreCase)
                    ? ReleaseChannel.Beta
                    : ReleaseChannel.Stable);
        var date = TagDate(tag);
        if (date == 0 && metadata?.InstalledAt is { } installed)
            date = int.Parse(installed.UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
        return new ServerBuild(tag, dir, channel, source) { Damaged = damaged, Date = date };
    }
}
