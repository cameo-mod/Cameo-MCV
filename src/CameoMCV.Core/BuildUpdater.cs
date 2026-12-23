using CameoIFV.Core.Github;
using CameoIFV.Core.Install;
using CameoIFV.Core.Model;
using CameoIFV.Core.Storage;
using CameoIFV.Core.Update;

namespace CameoMCV.Core;

public enum UpdateOutcome
{
    /// <summary>The wanted build is already on this machine.</summary>
    UpToDate,

    /// <summary>A build was downloaded and verified.</summary>
    Installed,

    /// <summary>The channel lists nothing, or GitHub could not be reached.</summary>
    NothingPublished,
}

public sealed record UpdateResult(UpdateOutcome Outcome, string? Tag);

/// <summary>Downloads server builds for a channel, with the launcher's own installer.</summary>
public sealed class BuildUpdater
{
    /// <summary>Complete builds kept per channel in the app's library, newest first.</summary>
    public const int KeptPerChannel = 2;

    private readonly ModDefinition _cameo;
    private readonly IReleaseProvider _releases;
    private readonly IUpdaterFactory _updaters;
    private readonly string _platform;

    public BuildUpdater(ModDefinition cameo, IReleaseProvider releases, IUpdaterFactory updaters, string platform = "windows")
    {
        _cameo = cameo;
        _releases = releases;
        _updaters = updaters;
        _platform = platform;
    }

    public IReadOnlyList<ReleaseChannel> Channels => _cameo.Sources.Select(s => s.Channel).ToArray();

    /// <summary>How long the version picker reuses a list. GitHub allows 60 anonymous requests an hour.</summary>
    public static readonly TimeSpan ListReuse = TimeSpan.FromMinutes(5);

    private readonly Dictionary<ReleaseChannel, (DateTimeOffset At, IReadOnlyList<ResolvedRelease> Releases)> _listed = new();

    /// <summary>The channel's releases for showing in a list; a recent answer is reused.</summary>
    public async Task<IReadOnlyList<ResolvedRelease>> ListAsync(ReleaseChannel channel, CancellationToken cancellationToken)
    {
        lock (_listed)
            if (_listed.TryGetValue(channel, out var recent) && DateTimeOffset.UtcNow - recent.At < ListReuse)
                return recent.Releases;

        return await FetchAsync(channel, cancellationToken);
    }

    private async Task<IReadOnlyList<ResolvedRelease>> FetchAsync(ReleaseChannel channel, CancellationToken cancellationToken)
    {
        var releases = await _releases.ListAsync(_cameo.Sources.First(s => s.Channel == channel), _platform, cancellationToken);
        if (releases.Count > 0)
            lock (_listed)
                _listed[channel] = (DateTimeOffset.UtcNow, releases);
        return releases;
    }

    /// <summary>
    /// Makes sure the pinned build, or else the channel's newest, is on this machine.
    /// <paramref name="installed"/> is what the machine already has, from any folder.
    /// </summary>
    public async Task<UpdateResult> EnsureAsync(
        ReleaseChannel channel,
        string? pinnedTag,
        IReadOnlyList<ServerBuild> installed,
        LauncherPaths library,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var releases = await FetchAsync(channel, cancellationToken);
        var wanted = pinnedTag is null
            ? releases.FirstOrDefault()
            : releases.FirstOrDefault(r => r.TagName.Equals(pinnedTag, StringComparison.OrdinalIgnoreCase));
        if (wanted is null)
            return new UpdateResult(UpdateOutcome.NothingPublished, pinnedTag);

        if (BuildDiscovery.Choose(installed, channel, wanted.TagName) is not null)
            return new UpdateResult(UpdateOutcome.UpToDate, wanted.TagName);

        var installer = new InstallOrchestrator(library, new UpdatePlanner(library), _updaters);
        var result = await installer.InstallAsync(_cameo, wanted, progress, cancellationToken);

        var build = new ServerBuild(wanted.TagName, result.InstanceDir, channel, "Cameo-MCV");
        var missing = build.Missing();
        if (missing.Count > 0)
        {
            Directory.Delete(result.InstanceDir, recursive: true);
            throw new InvalidDataException(
                $"{wanted.TagName} was downloaded but lacks {string.Join(", ", missing)}, so it was removed.");
        }

        return new UpdateResult(UpdateOutcome.Installed, wanted.TagName);
    }

    /// <summary>
    /// Removes old builds this app downloaded. Never touches another program's folders, a build
    /// this app did not install, or one named in <paramref name="keepDirs"/>.
    /// </summary>
    public static void Prune(LauncherPaths library, IReadOnlyList<ServerBuild> newestFirst, IEnumerable<string> keepDirs)
    {
        var mine = Path.GetFullPath(Path.Combine(library.InstancesDir, "cameo")) + Path.DirectorySeparatorChar;
        var keep = new HashSet<string>(keepDirs, StringComparer.OrdinalIgnoreCase);

        foreach (var channel in newestFirst.Where(b => b.Source == "Cameo-MCV").GroupBy(b => b.Channel))
        {
            foreach (var build in channel.Skip(KeptPerChannel))
            {
                if (keep.Contains(build.Dir)
                    || !build.Dir.StartsWith(mine, StringComparison.OrdinalIgnoreCase)
                    || InstallRecord.Read(build.Dir) is null)
                    continue;

                try { Directory.Delete(build.Dir, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
