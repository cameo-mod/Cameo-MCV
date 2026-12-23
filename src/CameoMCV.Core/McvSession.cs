using CameoIFV.Core.Install;
using CameoIFV.Core.Model;
using CameoIFV.Core.Storage;

namespace CameoMCV.Core;

/// <summary>
/// The app without its window: the profile, the builds on this machine, the running server and the
/// update schedule. The owner calls <see cref="TickAsync"/> about once a second.
/// </summary>
public sealed class McvSession : IDisposable
{
    private readonly Func<DateTimeOffset> _now;
    private readonly string _mapsSource;
    private readonly IReadOnlyList<BuildRoot> _fixedRoots;
    private readonly object _logGate = new();
    private readonly string _gameData;
    private readonly AppUpdater? _app;
    private DateTimeOffset _nextCheck;
    private DateTimeOffset _nextAppCheck;
    private bool _checkingApp;
    private CancellationTokenSource? _download;

    public McvSession(McvPaths paths, BuildUpdater updater, IServerHost host,
        IReadOnlyList<BuildRoot>? otherRoots = null, Func<DateTimeOffset>? now = null, string? mapsSource = null,
        string? gameData = null, IReadOnlyList<SearchRoot>? oldLauncherRoots = null, AppUpdater? app = null)
    {
        Paths = paths;
        Updater = updater;
        _now = now ?? (() => DateTimeOffset.Now);
        _mapsSource = mapsSource ?? SupportFolder.SharedMapsFolder();
        _fixedRoots = otherRoots ?? DefaultRoots();
        _app = app;
        _gameData = gameData ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenRA");
        var firstRun = !File.Exists(paths.ProfileFile);
        Profile = ServerProfile.Load(paths.ProfileFile);
        Server = new ServerController(host, _now);
        Server.Line += Log;
        _nextCheck = _now();
        _nextAppCheck = _now();

        var roots = oldLauncherRoots ?? OldLauncher.DefaultRoots(
            everywhere: paths.ProfileDir.Equals(paths.Home, StringComparison.OrdinalIgnoreCase));
        if (firstRun)
        {
            FirstRun(roots);
        }
        else
        {
            // Extracted over the old launcher after an earlier first run: take that one over now.
            if (Profile.ImportedFrom is null && roots.Count > 0 && OldLauncher.Find(new[] { roots[0] with { Depth = 0 } }) is [var here])
                TookOver(here, Array.Empty<OldSetup>());
            LoadMotd();
        }

        Rescan();
    }

    /// <summary>Something to tell the player when the app opens.</summary>
    public string StartupNotice { get; private set; } = "";

    /// <summary>A new version of the app is in place; start this executable and close.</summary>
    public event Action<string>? AppRestartRequested;

    /// <summary>The data folder a channel's server runs with.</summary>
    public string SupportDir(ReleaseChannel channel)
        => channel != ReleaseChannel.Beta && Profile.DataFolder is { Length: > 0 } shared
            ? shared
            : Paths.SupportDir(channel);

    public bool UsesGameData => Profile.DataFolder is { Length: > 0 };

    public void UseGameData(bool use)
    {
        Profile.DataFolder = use ? _gameData : null;
        LoadMotd();
        Save();
    }

    private void FirstRun(IReadOnlyList<SearchRoot> roots)
    {
        var old = OldLauncher.Find(roots);

        // The folder the app was put in (the first place searched) wins over a more recently used one.
        var here = roots.Count > 0 ? Path.GetFullPath(roots[0].Folder) : null;
        var chosen = old.FirstOrDefault(o => o.Folder.Equals(here, StringComparison.OrdinalIgnoreCase))
            ?? old.FirstOrDefault();
        if (chosen is not null && TookOver(chosen, old.Where(o => o != chosen).ToArray()))
            return;

        // No old server: only a message of the day written for one is worth carrying over.
        try
        {
            var motd = Path.Combine(_gameData, "motd.txt");
            if (File.Exists(motd))
                Profile.Motd = File.ReadAllText(motd).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private bool TookOver(OldSetup chosen, IReadOnlyList<OldSetup> others)
    {
        if (!TakeOver(chosen.IniFile))
            return false;

        StartupNotice = $"Took over your server settings from {chosen.Folder}. Your settings file there was not changed.";
        if (OldLauncher.StopWatchdog(chosen.Folder))
            StartupNotice += " Stopped the old launcher's background updater.";
        if (others.Count > 0)
            StartupNotice += $" {others.Count} more old setup(s) were found: "
                + string.Join(", ", others.Select(o => o.Folder)) + ". Use Import on the Version page to take one of those instead.";
        Log(StartupNotice);
        return true;
    }

    /// <summary>Takes over the settings of a batch launcher's server-config.ini.</summary>
    public bool TakeOver(string iniFile)
    {
        try
        {
            OldLauncher.TakeOver(Profile, iniFile, _gameData);
            Save();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Could not read {iniFile}: {e.Message}");
            return false;
        }
    }

    /// <summary>With a shared data folder, motd.txt there is the truth.</summary>
    private void LoadMotd()
    {
        if (Profile.DataFolder is not { Length: > 0 } folder)
            return;

        try
        {
            var file = Path.Combine(folder, "motd.txt");
            if (File.Exists(file))
                Profile.Motd = File.ReadAllText(file).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Writes a message of the day the player just edited into a shared data folder.</summary>
    public void SaveMotd()
    {
        if (Profile.DataFolder is not { Length: > 0 } folder)
            return;

        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "motd.txt"), Profile.Motd);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log("Could not save the message of the day: " + e.Message);
        }
    }

    /// <summary>Ends the old launcher's updater if it is running again; says so when it did.</summary>
    public string? RetireOldUpdater()
    {
        if (Profile.ImportedFrom is not { } folder || !OldLauncher.StopWatchdog(folder))
            return null;

        const string message = "Stopped the old launcher's background updater, which would have stopped this server.";
        Log(message);
        return message;
    }

    public McvPaths Paths { get; }
    public BuildUpdater Updater { get; }
    public ServerProfile Profile { get; }
    public ServerController Server { get; }

    /// <summary>Complete and incomplete builds on this machine, newest first.</summary>
    public IReadOnlyList<ServerBuild> Builds { get; private set; } = Array.Empty<ServerBuild>();

    public bool IsDownloading => _download is not null;

    /// <summary>The last thing the updater did, in words.</summary>
    public string UpdateStatus { get; private set; } = "";

    public event Action<string>? LineLogged;

    /// <summary>The build a start would use right now, or null when none is installed.</summary>
    public ServerBuild? NextBuild => BuildDiscovery.Choose(Builds, Profile.Channel, Profile.PinnedTag);

    public void Save() => Profile.Save(Paths.ProfileFile);

    public void Rescan()
    {
        var library = Paths.Library(Profile);
        var roots = new List<BuildRoot> { new(Path.Combine(library.InstancesDir, "cameo"), "Cameo-MCV") };
        roots.AddRange(_fixedRoots);
        roots.AddRange(Profile.ExtraInstallFolders.Select(f => new BuildRoot(f, "your folder")));
        Builds = BuildDiscovery.Find(roots);
    }

    public bool Start()
    {
        var errors = Profile.Validate();
        if (errors.Count > 0)
        {
            Log(string.Join(" ", errors));
            return false;
        }

        Save();
        Rescan();
        return Server.Start(Resolve);
    }

    private LaunchSpec Resolve()
    {
        Rescan();
        var build = NextBuild ?? throw new InvalidOperationException(
            Profile.PinnedTag is null
                ? $"No {Profile.Channel} build is installed yet. Use \"Check for updates\" to download one."
                : $"{Profile.PinnedTag} is not installed. Use \"Check for updates\" to download it.");

        var support = SupportDir(build.Channel);
        if (build.Channel != ReleaseChannel.Beta && UsesGameData)
        {
            // The folder the server has always used already has its maps and message.
            Directory.CreateDirectory(support);
        }
        else
        {
            SupportFolder.Prepare(support, build.Dir, Profile.Motd, _mapsSource);
        }
        return new LaunchSpec(build, Profile.Port, Profile.ToArguments(support), Profile.RestartOnCrash);
    }

    /// <summary>Downloads the wanted build if it is missing, then applies the restart policy.</summary>
    public async Task CheckForUpdatesAsync(IProgress<InstallProgress>? progress = null)
    {
        if (_download is not null)
            return;

        using var cancel = new CancellationTokenSource();
        _download = cancel;
        try
        {
            Rescan();
            var channel = Profile.Channel;
            Report($"Checking for {channel} builds...");
            var (pinned, builds, library) = (Profile.PinnedTag, Builds, Paths.Library(Profile));
            // Extraction is synchronous work; keep it off the window's thread.
            var result = await Task.Run(() => Updater.EnsureAsync(channel, pinned, builds, library, progress, cancel.Token));
            Rescan();

            switch (result.Outcome)
            {
                case UpdateOutcome.NothingPublished:
                    Report(channel == ReleaseChannel.Beta
                        ? "No beta build is published yet, or GitHub could not be reached."
                        : "No release found. GitHub may be unreachable.");
                    break;
                case UpdateOutcome.UpToDate:
                    Report($"{result.Tag} is installed. Nothing to download.");
                    break;
                case UpdateOutcome.Installed:
                    Report($"Downloaded {result.Tag}.");
                    break;
            }

            await ApplyNewBuildAsync();
        }
        catch (OperationCanceledException)
        {
            Report("Download canceled.");
        }
        catch (Exception e)
        {
            Report("Update failed: " + e.Message);
        }
        finally
        {
            _download = null;
        }
    }

    public void CancelDownload() => _download?.Cancel();

    private async Task ApplyNewBuildAsync()
    {
        var running = Server.Running;
        var next = NextBuild;
        if (running is not null && next is not null && !next.Tag.Equals(running.Tag, StringComparison.OrdinalIgnoreCase))
        {
            if (Profile.Policy == UpdatePolicy.OnlyOnExit)
                Log($"{next.Tag} is ready and will be used at the next start.");
            else
                Server.Restart(waitForMatch: Profile.Policy == UpdatePolicy.BetweenGames);
        }

        if (!Profile.DeleteOldDownloads)
            return;

        var keep = new[] { Server.Running?.Dir, next?.Dir }.OfType<string>();
        var (home, found, kept) = (Paths.Library(Profile), Builds, keep.ToArray());
        await Task.Run(() => BuildUpdater.Prune(home, found, kept));
        Rescan();
    }

    public async Task TickAsync(IProgress<InstallProgress>? progress = null)
    {
        Server.Tick();
        await UpdateAppAsync();

        // Scheduled checks run while the server is up, as the old watchdog did.
        if (!Profile.AutoUpdate || !Server.IsRunning || _now() < _nextCheck)
            return;

        _nextCheck = _now() + TimeSpan.FromMinutes(Math.Clamp(Profile.CheckMinutes,
            ServerProfile.MinCheckMinutes, ServerProfile.MaxCheckMinutes));
        await CheckForUpdatesAsync(progress);
    }

    /// <summary>Switching versions restarts the app, so it waits until nobody is on the server.</summary>
    public bool SafeToRestartApp
        => !IsDownloading && (!Server.IsRunning
            || (Profile.Policy != UpdatePolicy.OnlyOnExit && Server.Phase == ServerPhase.Lobby && Server.Players.Count == 0));

    private async Task UpdateAppAsync()
    {
        if (_app is null || !Profile.UpdateApp || _checkingApp)
            return;

        _checkingApp = true;
        try
        {
            if (_app.Ready is null)
            {
                if (_now() < _nextAppCheck)
                    return;

                _nextAppCheck = _now() + TimeSpan.FromHours(1);
                if (!await Task.Run(() => _app.CheckAsync(CancellationToken.None)))
                    return;

                Log($"Cameo-MCV {_app.Ready} is ready. It restarts into it when nobody is on the server.");
            }

            if (!SafeToRestartApp)
                return;

            AppRestartRequested?.Invoke(_app.Install());
        }
        catch (Exception e)
        {
            Log("Cameo-MCV could not update itself: " + e.Message);
        }
        finally
        {
            _checkingApp = false;
        }
    }

    private void Report(string status)
    {
        UpdateStatus = status;
        Log(status);
    }

    public void Log(string line)
    {
        var stamped = line.StartsWith('[') ? line : $"[{_now():yyyy-MM-ddTHH:mm:ss}] {line}";
        lock (_logGate)
        {
            try
            {
                var file = new FileInfo(Paths.LogFile);
                file.Directory!.Create();
                if (file.Exists && file.Length > 5 * 1024 * 1024)
                    File.Move(file.FullName, file.FullName + ".old", overwrite: true);
                File.AppendAllText(Paths.LogFile, stamped + Environment.NewLine);
            }
            catch (IOException) { }
        }

        LineLogged?.Invoke(stamped);
    }

    /// <summary>Cameo-IFV's libraries, the old launcher's downloads, and folders beside the app.</summary>
    public static IReadOnlyList<BuildRoot> DefaultRoots()
    {
        var roots = new List<BuildRoot>();

        var ifv = new LauncherSettingsStore();
        var libraries = ifv.ResolveKnownLibraryRoots(ifv.Load()).ToList();
        var fromEnvironment = Environment.GetEnvironmentVariable("CAMEO_LIBRARY");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            libraries.Add(fromEnvironment);
        roots.AddRange(libraries.Select(l => new BuildRoot(Path.Combine(l, "instances", "cameo"), "Cameo-IFV")));

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        roots.Add(new BuildRoot(Path.Combine(local, "CameoServerLauncher", "versions"), "old launcher"));

        var beside = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        roots.Add(new BuildRoot(beside, "next to the app"));
        if (Path.GetDirectoryName(beside) is { } parent)
            roots.Add(new BuildRoot(parent, "next to the app"));

        return roots;
    }

    public void Dispose()
    {
        CancelDownload();
        Server.Dispose();
    }
}
