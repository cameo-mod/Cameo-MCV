using System.Diagnostics;
using System.Reflection;
using CameoIFV.Core.Github;
using CameoIFV.Core.Model;
using CameoIFV.Core.Update;

namespace CameoMCV.Core;

/// <summary>Keeps Cameo-MCV itself current, with the launcher's self-updater.</summary>
public sealed class AppUpdater
{
    public const string Repository = "cameo-mod/Cameo-MCV";

    /// <summary>Where Cameo-MCV is released.</summary>
    public static ReleaseSource Source() => new()
    {
        Channel = ReleaseChannel.Stable,
        Repository = Repository,
        Assets = new() { ["windows"] = new AssetFilter { AssetSuffix = "-win-x64.zip" } },
    };

    private readonly LauncherUpdateChecker _checker;
    private readonly LauncherSelfUpdater _updater;
    private readonly SelfUpdateContext _context;
    private readonly Version? _current;
    private readonly Func<string, Version?> _versionOnDisk;
    private string? _package;

    public AppUpdater(IReleaseProvider releases, IUpdater downloader, SelfUpdateContext context, Version? current,
        Func<string, Version?>? versionOnDisk = null)
    {
        _checker = new LauncherUpdateChecker(releases, Source());
        _updater = new LauncherSelfUpdater(downloader);
        _context = context;
        _current = current;
        _versionOnDisk = versionOnDisk ?? ReadVersion;
    }

    /// <summary>The newer version waiting to be switched to, such as "v3.1.0"; null when none is.</summary>
    public string? Ready { get; private set; }

    /// <summary>Downloads a newer release if there is one. Does nothing in a development build.</summary>
    public async Task<bool> CheckAsync(CancellationToken cancellationToken)
    {
        if (_current is null || Ready is not null)
            return Ready is not null;

        var update = await _checker.CheckAsync(_current, "windows", includePrerelease: false, cancellationToken);
        if (update is null)
            return false;

        // A second copy sharing this folder may already have put the new version in place.
        var onDisk = _versionOnDisk(Path.Combine(_context.InstallDir, _context.ExecutableName));
        _package = onDisk >= update.Version
            ? null
            : await _updater.DownloadAsync(update, _context, null, cancellationToken);
        Ready = update.DisplayVersion;
        return true;
    }

    /// <summary>Puts the new version in place and returns the executable to start.</summary>
    public string Install()
    {
        try
        {
            LoadEverything();
            return _package is null
                ? Path.Combine(_context.InstallDir, _context.ExecutableName)
                : _updater.Install(_package, _context);
        }
        finally
        {
            _package = null;
            Ready = null;
        }
    }

    /// <summary>
    /// The published app is one file that reads each of its libraries from itself on first use. After
    /// the swap that file is the new version, so anything not loaded by then cannot be, and starting
    /// the new copy fails. Load them all while the file is still ours.
    /// </summary>
    private static void LoadEverything()
    {
        if (Assembly.GetEntryAssembly() is not { } entry)
            return;

        var seen = new HashSet<string>();
        var waiting = new Queue<Assembly>();
        waiting.Enqueue(entry);
        while (waiting.Count > 0)
        {
            foreach (var name in waiting.Dequeue().GetReferencedAssemblies())
            {
                if (!seen.Add(name.FullName))
                    continue;

                try { waiting.Enqueue(Assembly.Load(name)); }
                catch (Exception e) when (e is IOException or BadImageFormatException) { }
            }
        }
    }

    private static Version? ReadVersion(string executable)
        => File.Exists(executable) ? AppVersion.Parse(FileVersionInfo.GetVersionInfo(executable).ProductVersion) : null;
}
