using CameoIFV.Core.Install;
using CameoIFV.Core.Model;
using CameoIFV.Core.Storage;

namespace CameoMCV.Core;

/// <summary>
/// The app without its window: the servers, the builds on this machine and the update schedule.
/// Settings that belong to the app as a whole (download folder, self-update) are server 1's. The owner calls <see cref="TickAsync"/> about once a second.
/// </summary>
public sealed class McvSession : IDisposable
{
    private readonly Func<DateTimeOffset> _now;
    private readonly string _mapsSource;
    private readonly IReadOnlyList<BuildRoot> _fixedRoots;
    private readonly IServerHost _host;
    private readonly List<ServerInstance> _servers = new();
    private readonly FleetSettings _fleet;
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
        _host = host;
        var firstRun = !File.Exists(paths.ProfileFile);
        _servers.Add(NewInstance(1, paths, ServerProfile.Load(paths.ProfileFile)));
        _fleet = FleetSettings.Load(FleetFile);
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

        for (var number = 2; number <= _fleet.Count; number++)
            Add(number);

        Rescan();
    }

    private string FleetFile => Path.Combine(Paths.ProfileDir, "servers.json");

    public IReadOnlyList<ServerInstance> Servers => _servers;

    private ServerInstance Primary => _servers[0];

    /// <summary>Server 1's saved settings.</summary>
    public ServerProfile Profile => Primary.Profile;

    /// <summary>Server 1's process.</summary>
    public ServerController Server => Primary.Server;

    public bool SameSettings => _fleet.SameSettings;

    /// <summary>Whether this server takes its settings from server 1, and so cannot be edited.</summary>
    public bool IsCopy(ServerInstance server) => _fleet.SameSettings && server.Number > 1;

    /// <summary>The settings a server actually runs with.</summary>
    public ServerProfile Effective(ServerInstance server)
    {
        if (_servers.Count == 1 || !_fleet.SameSettings)
            return server.Profile;

        var shared = Profile.Clone();
        shared.Name = string.IsNullOrWhiteSpace(server.Profile.CustomName)
            ? FleetSettings.Numbered(Profile.Name, server.Number)
            : server.Profile.CustomName;
        shared.CustomName = null;
        if (server.Number > 1)
        {
            shared.Port = Profile.Port + server.Number - 1;
            shared.DataFolder = null;
            shared.ImportedFrom = null;
        }

        return shared;
    }

    /// <summary>Changes the number of servers. A server that is running is never removed.</summary>
    public bool SetCount(int count)
    {
        count = Math.Clamp(count, 1, FleetSettings.MaxServers);
        var busy = _servers.Where(s => s.Number > count && s.Server.IsRunning).Select(s => "#" + s.Number).ToArray();
        if (busy.Length > 0)
        {
            Log($"Stop server {string.Join(", ", busy)} before lowering the number of servers.");
            return false;
        }

        // Settings of a removed server stay on disk and come back if the number is raised again.
        while (_servers.Count > count)
        {
            _servers[^1].Server.Dispose();
            _servers.RemoveAt(_servers.Count - 1);
        }

        while (_servers.Count < count)
            Add(_servers.Count + 1);

        _fleet.Count = count;
        _fleet.Save(FleetFile);
        return true;
    }

    public void SetSameSettings(bool same)
    {
        if (same == _fleet.SameSettings)
            return;

        // Turning it off: each server starts from what it was running with, then is its own.
        if (!same && _servers.Count > 1)
        {
            var current = _servers.Select(Effective).ToArray();
            for (var i = 0; i < _servers.Count; i++)
            {
                _servers[i].Profile = current[i];
                _servers[i].Save();
            }
        }

        // Turning it on: names the player chose stay; numbered defaults go back to following server 1.
        if (same && _servers.Count > 1)
        {
            if (Profile.Name == FleetSettings.Numbered(Profile.Name, 1))
                Profile.Name = Profile.Name[..Profile.Name.LastIndexOf('#')].Trim();
            foreach (var server in _servers)
            {
                var name = server.Profile.Name;
                server.Profile.CustomName = server.Number == 1 || name == FleetSettings.Numbered(Profile.Name, server.Number)
                    ? null
                    : name;
                server.Save();
            }
        }

        _fleet.SameSettings = same;
        _fleet.Save(FleetFile);
    }

    /// <summary>Gives one server the name the player typed. Blank goes back to the default.</summary>
    public void SetName(ServerInstance server, string name)
    {
        name = name.Trim();
        if (_servers.Count > 1 && _fleet.SameSettings)
        {
            server.Profile.CustomName = name.Length == 0 || name == FleetSettings.Numbered(Profile.Name, server.Number)
                ? null
                : name;
        }
        else
        {
            server.Profile.Name = name.Length > 0 ? name : FleetSettings.Numbered(Profile.Name, server.Number);
            server.Profile.CustomName = null;
        }

        server.Save();
    }

    private ServerInstance NewInstance(int number, McvPaths paths, ServerProfile profile)
    {
        var server = new ServerController(_host, _now);
        var instance = new ServerInstance(number, paths, profile, server);
        server.Line += line => Log(instance, line);
        return instance;
    }

    private void Add(int number)
    {
        var paths = new McvPaths(Paths.Home, Path.Combine(Paths.ProfileDir, "servers", number.ToString()));
        ServerProfile profile;
        if (File.Exists(paths.ProfileFile))
        {
            profile = ServerProfile.Load(paths.ProfileFile);
        }
        else
        {
            profile = Profile.Clone();
            profile.Name = FleetSettings.Numbered(Profile.Name, number);
            var taken = _servers.Select(s => s.Profile.Port).ToHashSet();
            var port = Profile.Port + number - 1;
            while (taken.Contains(port))
                port++;
            profile.Port = port;
            profile.DataFolder = null;
            profile.ImportedFrom = null;
            profile.Save(paths.ProfileFile);
        }

        _servers.Add(NewInstance(number, paths, profile));
    }

    /// <summary>Something to tell the player when the app opens.</summary>
    public string StartupNotice { get; private set; } = "";

    /// <summary>A new version of the app is in place; start this executable and close.</summary>
    public event Action<string>? AppRestartRequested;

    /// <summary>The data folder a server runs with. Only server 1 can use the game's own.</summary>
    public string SupportDir(ServerInstance server, ReleaseChannel channel)
        => server.Number == 1 && channel != ReleaseChannel.Beta && Profile.DataFolder is { Length: > 0 } shared
            ? shared
            : server.Paths.SupportDir(channel);

    public string SupportDir(ReleaseChannel channel) => SupportDir(Primary, channel);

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
    public bool TakeOver(string iniFile, ServerInstance? server = null)
    {
        server ??= Primary;
        try
        {
            OldLauncher.TakeOver(server.Profile, iniFile, _gameData);
            if (server.Number > 1)
                server.Profile.DataFolder = null; // two servers cannot share one folder
            server.Save();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log(server, $"Could not read {iniFile}: {e.Message}");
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
    /// <summary>Complete and incomplete builds on this machine, newest first.</summary>
    public IReadOnlyList<ServerBuild> Builds { get; private set; } = Array.Empty<ServerBuild>();

    public bool IsDownloading => _download is not null;

    /// <summary>The last thing the updater did, in words.</summary>
    public string UpdateStatus { get; private set; } = "";

    /// <summary>The build a start would use right now, or null when none is installed.</summary>
    public ServerBuild? NextBuild => NextBuildFor(Primary);

    public ServerBuild? NextBuildFor(ServerInstance server)
    {
        var profile = Effective(server);
        return BuildDiscovery.Choose(Builds, profile.Channel, profile.PinnedTag);
    }

    public void Save() => Primary.Save();

    public void Rescan()
    {
        var library = Paths.Library(Profile);
        var roots = new List<BuildRoot> { new(Path.Combine(library.InstancesDir, "cameo"), "Cameo-MCV") };
        roots.AddRange(_fixedRoots);
        roots.AddRange(Profile.ExtraInstallFolders.Select(f => new BuildRoot(f, "your folder")));
        Builds = BuildDiscovery.Find(roots);
    }

    /// <summary>Ports two configured servers would both use.</summary>
    private string? PortClash(ServerInstance server)
    {
        var port = Effective(server).Port;
        var other = _servers.FirstOrDefault(s => s != server && Effective(s).Port == port);
        return other is null ? null : $"Servers #{server.Number} and #{other.Number} both use port {port}. Give each its own.";
    }

    /// <summary>Why a server cannot be started as set up, or null.</summary>
    public string? Problem(ServerInstance server)
    {
        var errors = Effective(server).Validate();
        return errors.Count > 0 ? string.Join(" ", errors) : PortClash(server);
    }

    public bool Start(ServerInstance? server = null)
    {
        server ??= Primary;
        if (Problem(server) is { } problem)
        {
            Log(server, problem);
            return false;
        }

        server.Save();
        Rescan();
        var target = server;
        return server.Server.Start(() => Resolve(target));
    }

    public void StartAll()
    {
        foreach (var server in _servers.Where(s => !s.Server.IsRunning).ToArray())
            Start(server);
    }

    public void StopAll()
    {
        foreach (var server in _servers)
            server.Server.Stop();
    }

    private LaunchSpec Resolve(ServerInstance server)
    {
        Rescan();
        var profile = Effective(server);
        var build = NextBuildFor(server) ?? throw new InvalidOperationException(
            profile.PinnedTag is null
                ? $"No {profile.Channel} build is installed yet. Use \"Check for updates\" to download one."
                : $"{profile.PinnedTag} is not installed. Use \"Check for updates\" to download it.");

        var support = SupportDir(server, build.Channel);
        if (server.Number == 1 && build.Channel != ReleaseChannel.Beta && UsesGameData)
        {
            // The folder the server has always used already has its maps and message.
            Directory.CreateDirectory(support);
        }
        else
        {
            SupportFolder.Prepare(support, build.Dir, profile.Motd, _mapsSource);
        }

        return new LaunchSpec(build, profile.Port, profile.ToArguments(support), profile.RestartOnCrash);
    }

    /// <summary>Downloads the build a server wants if it is missing, then applies the restart policies.</summary>
    public Task CheckForUpdatesAsync(IProgress<InstallProgress>? progress = null, ServerInstance? server = null)
    {
        server ??= Primary;
        var wanted = (Effective(server).Channel, Effective(server).PinnedTag);
        var affected = _servers.Where(s => s == server
            || (s.Server.IsRunning && Effective(s).AutoUpdate && (Effective(s).Channel, Effective(s).PinnedTag) == wanted));
        return CheckAsync(new[] { wanted }, affected.ToArray(), server, progress);
    }

    private async Task CheckAsync(IReadOnlyList<(ReleaseChannel Channel, string? PinnedTag)> wanted,
        IReadOnlyList<ServerInstance> affected, ServerInstance asking, IProgress<InstallProgress>? progress)
    {
        if (_download is not null)
            return;

        using var cancel = new CancellationTokenSource();
        _download = cancel;
        try
        {
            foreach (var (channel, pinned) in wanted)
            {
                Rescan();
                Report(asking, $"Checking for {channel} builds...");
                var (builds, library) = (Builds, Paths.Library(Profile));
                // Extraction is synchronous work; keep it off the window's thread.
                var result = await Task.Run(() => Updater.EnsureAsync(channel, pinned, builds, library, progress, cancel.Token));
                Rescan();

                Report(asking, result.Outcome switch
                {
                    UpdateOutcome.Installed => $"Downloaded {result.Tag}.",
                    UpdateOutcome.UpToDate => $"{result.Tag} is installed. Nothing to download.",
                    _ when channel == ReleaseChannel.Beta => "No beta build is published yet, or GitHub could not be reached.",
                    _ => "No release found. GitHub may be unreachable.",
                });
            }

            await ApplyNewBuildsAsync(affected);
        }
        catch (OperationCanceledException)
        {
            Report(asking, "Download canceled.");
        }
        catch (Exception e)
        {
            Report(asking, "Update failed: " + e.Message);
        }
        finally
        {
            _download = null;
        }
    }

    public void CancelDownload() => _download?.Cancel();

    private async Task ApplyNewBuildsAsync(IReadOnlyList<ServerInstance> affected)
    {
        foreach (var server in affected)
        {
            var running = server.Server.Running;
            var next = NextBuildFor(server);
            if (running is null || next is null || next.Tag.Equals(running.Tag, StringComparison.OrdinalIgnoreCase))
                continue;

            var policy = Effective(server).Policy;
            if (policy == UpdatePolicy.OnlyOnExit)
                Log(server, $"{next.Tag} is ready and will be used at the next start.");
            else
                server.Server.Restart(waitForMatch: policy == UpdatePolicy.BetweenGames);
        }

        if (!Profile.DeleteOldDownloads)
            return;

        var keep = _servers.SelectMany(s => new[] { s.Server.Running?.Dir, NextBuildFor(s)?.Dir }).OfType<string>().ToArray();
        var (home, found) = (Paths.Library(Profile), Builds);
        await Task.Run(() => BuildUpdater.Prune(home, found, keep));
        Rescan();
    }

    public async Task TickAsync(IProgress<InstallProgress>? progress = null)
    {
        foreach (var server in _servers.ToArray())
            server.Server.Tick();
        await UpdateAppAsync();

        // Scheduled checks run while a server is up, as the old watchdog did.
        var watching = _servers.Where(s => s.Server.IsRunning && Effective(s).AutoUpdate).ToArray();
        if (watching.Length == 0 || _now() < _nextCheck)
            return;

        _nextCheck = _now() + TimeSpan.FromMinutes(Math.Clamp(watching.Min(s => Effective(s).CheckMinutes),
            ServerProfile.MinCheckMinutes, ServerProfile.MaxCheckMinutes));
        var wanted = watching.Select(s => (Effective(s).Channel, Effective(s).PinnedTag)).Distinct().ToArray();
        await CheckAsync(wanted, watching, watching[0], progress);
    }

    /// <summary>Switching versions restarts the app, so it waits until nobody is on any server.</summary>
    public bool SafeToRestartApp
        => !IsDownloading && _servers.All(s => !s.Server.IsRunning
            || (Effective(s).Policy != UpdatePolicy.OnlyOnExit && s.Server.Phase == ServerPhase.Lobby && s.Server.Players.Count == 0));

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

                Log($"Cameo-MCV {_app.Ready} is ready. It restarts into it when nobody is on a server.");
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

    private void Report(ServerInstance server, string status)
    {
        UpdateStatus = status;
        Log(server, status);
    }

    /// <summary>A line about the app as a whole goes in server 1's log.</summary>
    public void Log(string line) => Log(Primary, line);

    private void Log(ServerInstance server, string line)
        => server.Write(line.StartsWith('[') ? line : $"[{_now():yyyy-MM-ddTHH:mm:ss}] {line}");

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
        foreach (var server in _servers)
            server.Server.Dispose();
    }
}
