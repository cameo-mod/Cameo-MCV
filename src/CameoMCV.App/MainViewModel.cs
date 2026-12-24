using System.Collections.ObjectModel;
using Avalonia.Threading;
using CameoIFV.Core.Install;
using CameoIFV.Core.Interaction;
using CameoIFV.Core.Model;
using CameoIFV.Core.Update;
using CameoMCV.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CameoMCV.App;

/// <summary>One entry of the version picker. A null tag means "newest".</summary>
public sealed record VersionChoice(string? Tag, string Label)
{
    public override string ToString() => Label;
}

public partial class MainViewModel : ObservableObject
{
    private const int LogLines = 400;

    private readonly McvSession _session;
    private readonly ServerInstance _server;
    private readonly Queue<string> _log = new();
    private bool _filling;

    public MainViewModel(McvSession session, ServerInstance server, FleetViewModel fleet)
    {
        _session = session;
        _server = server;
        Fleet = fleet;
        Channels = session.Updater.Channels;
        server.LineLogged += line => Dispatcher.UIThread.Post(() => AppendLog(line));
        server.Server.Changed += () => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public FleetViewModel Fleet { get; }

    /// <summary>What this server runs with; the same object as its saved settings unless it copies server 1.</summary>
    public ServerProfile Profile => _session.IsCopy(_server) ? _session.Effective(_server) : _server.Profile;

    /// <summary>Settings that belong to the app, not to one server.</summary>
    public ServerProfile AppProfile => _session.Profile;

    public bool IsEditable => !_session.IsCopy(_server);
    public bool IsCopy => !IsEditable;
    public bool IsPrimary => _server.Number == 1;
    public string DisplayName => _session.Effective(_server).Name;
    public IReadOnlyList<ReleaseChannel> Channels { get; }
    public IReadOnlyList<UpdatePolicy> Policies { get; } = Enum.GetValues<UpdatePolicy>();
    public ObservableCollection<VersionChoice> Versions { get; } = new();
    public ObservableCollection<string> Players { get; } = new();

    [ObservableProperty] private string _phaseText = "Stopped";
    [ObservableProperty] private string _phaseColor = "#6B7787";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private string _buildText = "";
    [ObservableProperty] private string _playersText = "No players";
    [ObservableProperty] private string _updateStatus = "";
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isStopped = true;
    [ObservableProperty] private VersionChoice? _selectedVersion;

    public ReleaseChannel Channel
    {
        get => Profile.Channel;
        set
        {
            if (Profile.Channel == value)
                return;

            Profile.Channel = value;
            Profile.PinnedTag = null; // a tag belongs to the channel it came from
            _server.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsBeta));
            OnPropertyChanged(nameof(DataFolderText));
            _ = ReloadVersionsAsync();
            Refresh();
        }
    }

    public bool IsBeta => Profile.Channel == ReleaseChannel.Beta;

    public string ServerName
    {
        get => Profile.Name;
        set { Profile.Name = value ?? ""; Changed(); }
    }

    public decimal? Port
    {
        get => Profile.Port;
        set { if (value is { } v) { Profile.Port = (int)v; Changed(); } }
    }

    public decimal? CheckMinutes
    {
        get => Profile.CheckMinutes;
        set { if (value is { } v) { Profile.CheckMinutes = (int)v; Changed(); } }
    }

    public string LibraryFolder => _session.Profile.LibraryFolder ?? _session.Paths.Home;

    public string DataFolderText => "Server data: " + _session.SupportDir(_server, Profile.Channel);

    public string AppVersionText => AppVersion.IsRelease
        ? "Cameo-MCV " + AppVersion.Raw
        : "Development build; it does not update itself.";

    public bool UseGameData
    {
        get => IsPrimary && _session.UsesGameData;
        set
        {
            if (!IsPrimary || value == _session.UsesGameData)
                return;

            _session.UseGameData(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Motd));
            OnPropertyChanged(nameof(DataFolderText));
        }
    }

    public string Motd
    {
        get => Profile.Motd;
        set
        {
            if (value is null || value == Profile.Motd || !IsEditable)
                return;

            Profile.Motd = value;
            if (IsPrimary)
                _session.SaveMotd();
            Changed();
        }
    }

    partial void OnSelectedVersionChanged(VersionChoice? value)
    {
        if (_filling || value is null)
            return;

        if (!IsEditable)
            return;

        Profile.PinnedTag = value.Tag;
        _server.Save();
        Refresh();
    }

    /// <summary>Saves after a control bound straight to <see cref="Profile"/> was used.</summary>
    public void Changed()
    {
        if (IsEditable)
            _server.Save();
        if (IsPrimary)
            _session.Save(); // app-wide boxes write into server 1's settings
        if (IsRunning)
            Notice = "Changes apply the next time the server starts.";
        Refresh();
    }

    [RelayCommand]
    private void Start()
    {
        Notice = _session.RetireOldUpdater() ?? "";
        if (!_session.Start(_server))
        {
            Notice = _session.Problem(_server) ?? _server.Server.Problem ?? "The server could not be started.";
            if (Profile.ImportedFrom is not null && Notice.Contains("already in use"))
                Notice += " If your old launcher's window is still open, close it.";
        }
        Fleet.Refresh();
    }

    [RelayCommand]
    private void Stop()
    {
        _server.Server.Stop();
        Notice = "";
        Fleet.Refresh();
    }

    [RelayCommand]
    private void Restart() => _server.Server.Restart(waitForMatch: false);

    [RelayCommand]
    private async Task CheckNowAsync()
    {
        IsDownloading = true;
        await _session.CheckForUpdatesAsync(new Progress<InstallProgress>(ShowProgress), _server);
        IsDownloading = false;
        ProgressValue = 0;
        await ReloadVersionsAsync();
        Refresh();
    }

    [RelayCommand]
    private void CancelDownload() => _session.CancelDownload();

    [RelayCommand]
    private void OpenData() => Open(_session.SupportDir(_server, Profile.Channel));

    [RelayCommand]
    private void OpenReplays() => Open(Path.Combine(_session.SupportDir(_server, Profile.Channel), "Replays"));

    [RelayCommand]
    private void OpenMaps() => Open(Path.Combine(_session.SupportDir(_server, Profile.Channel), "maps", "cameo"));

    [RelayCommand]
    private void OpenLogs() => Open(Path.GetDirectoryName(_server.Paths.LogFile)!);

    [RelayCommand]
    private void OpenAppFolder() => Open(AppContext.BaseDirectory);

    [RelayCommand]
    private void OpenGuide()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(AppContext.BaseDirectory, "README.txt")) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Notice = "Could not open the guide: " + e.Message;
        }
    }

    private void Open(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            FolderOpener.Open(folder);
        }
        catch (Exception e)
        {
            Notice = "Could not open the folder: " + e.Message;
        }
    }

    public void ImportIni(string file)
    {
        Notice = _session.TakeOver(file, _server) ? "Settings imported." : "Could not read that file.";
        Refresh();
    }

    public void SetLibraryFolder(string folder)
    {
        _session.Profile.LibraryFolder = folder;
        _session.Save();
        _session.Rescan();
        OnPropertyChanged(nameof(LibraryFolder));
        _ = ReloadVersionsAsync();
        Refresh();
    }

    /// <summary>Adds a folder holding an unpacked build, such as a test build a developer sent.</summary>
    public void AddBuildFolder(string folder)
    {
        if (!_session.Profile.ExtraInstallFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            _session.Profile.ExtraInstallFolders.Add(folder);
        _session.Save();
        _session.Rescan();
        var found = _session.Builds.Where(b => b.Dir.StartsWith(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)).ToList();
        Notice = found.Count == 0
            ? "No server build in that folder (it needs OpenRA.Server.exe)."
            : "Added " + string.Join(", ", found.Select(b => $"{b.Tag} ({b.Channel})")) + ".";
        _ = ReloadVersionsAsync();
        Refresh();
    }

    public async Task ReloadVersionsAsync()
    {
        var channel = Profile.Channel;
        var published = new List<string>();
        try
        {
            var releases = await _session.Updater.ListAsync(channel, CancellationToken.None);
            published = releases.Take(10).Select(r => r.TagName).ToList();
        }
        catch (Exception e)
        {
            AppendLog("Could not list releases: " + e.Message);
        }

        if (channel != Profile.Channel)
            return; // the player switched channels while we were asking

        _session.Rescan();
        var installed = _session.Builds.Where(b => b.Channel == channel && b.Missing().Count == 0).ToList();
        var choices = new List<VersionChoice> { new(null, "Newest (recommended)") };
        choices.AddRange(installed.GroupBy(b => b.Tag).Select(g => new VersionChoice(g.Key, g.First().Label)));
        choices.AddRange(published.Where(t => installed.All(b => !b.Tag.Equals(t, StringComparison.OrdinalIgnoreCase)))
            .Select(t => new VersionChoice(t, t + "  ·  download")));
        if (Profile.PinnedTag is { } pinned && choices.All(c => c.Tag != pinned))
            choices.Add(new VersionChoice(pinned,
                installed.FirstOrDefault(b => b.IsNamed(pinned))?.Label ?? pinned + "  ·  not installed"));

        _filling = true;
        Versions.Clear();
        foreach (var choice in choices)
            Versions.Add(choice);
        SelectedVersion = Versions.First(c => c.Tag == Profile.PinnedTag);
        _filling = false;
        Refresh();
    }

    public void ShowProgress(InstallProgress p)
    {
        if (p.Phase == InstallPhase.Downloading && p.TotalBytes > 0)
        {
            ProgressValue = p.Fraction * 100;
            UpdateStatus = $"Downloading {p.BytesTransferred / 1048576.0:F0} of {p.TotalBytes / 1048576.0:F0} MB";
        }
        else if (p.Phase != InstallPhase.Downloading)
        {
            UpdateStatus = p.Phase + "...";
        }
    }

    public static (string Text, string Color) Describe(ServerPhase phase) => phase switch
    {
        ServerPhase.Starting => ("Starting", "#C48F1B"),
        ServerPhase.Lobby => ("Lobby open", "#2E8B57"),
        ServerPhase.InMatch => ("Match running", "#3B7DD8"),
        _ => ("Stopped", "#6B7787"),
    };

    public void Refresh()
    {
        var server = _server.Server;
        IsRunning = server.IsRunning;
        IsStopped = !IsRunning;
        IsDownloading = _session.IsDownloading;
        if (!IsDownloading)
            UpdateStatus = _session.UpdateStatus;

        (PhaseText, PhaseColor) = Describe(server.Phase);
        OnPropertyChanged(nameof(DisplayName));

        var build = server.Running ?? _session.NextBuildFor(_server);
        BuildText = build?.Tag ?? "No build installed";
        Detail = server.Problem
            ?? (server.RestartPending ? "Restarting for an update when this match ends."
            : IsRunning ? $"Port {Profile.Port}  ·  up since {server.StartedAt:HH:mm}"
            : $"Port {Profile.Port}");

        var players = server.Players;
        PlayersText = players.Count == 0 ? "No players" : players.Count == 1 ? "1 player" : $"{players.Count} players";
        if (!players.SequenceEqual(Players))
        {
            Players.Clear();
            foreach (var player in players)
                Players.Add(player);
        }
    }

    private void AppendLog(string line)
    {
        _log.Enqueue(line);
        while (_log.Count > LogLines)
            _log.Dequeue();
        LogText = string.Join(Environment.NewLine, _log);
    }
}
