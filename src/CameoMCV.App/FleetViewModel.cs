using System.Collections.ObjectModel;
using Avalonia.Threading;
using CameoIFV.Core.Install;
using CameoIFV.Core.Interaction;
using CameoMCV.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CameoMCV.App;

/// <summary>Every server: the list on the Servers tab, and which one the other tabs show.</summary>
public partial class FleetViewModel : ObservableObject
{
    /// <summary>Idle servers measured 420 to 600 MB each; see the guide.</summary>
    private const double GigabytesPerServer = 0.6;

    private readonly McvSession _session;
    private readonly Dictionary<ServerInstance, MainViewModel> _pages = new();
    private readonly ConfirmationGate _closeGate = new(TimeSpan.FromSeconds(8));
    private readonly Progress<InstallProgress> _progress;
    private DispatcherTimer? _timer;
    private bool _syncing;

    public FleetViewModel(McvSession session)
    {
        _session = session;
        _progress = new Progress<InstallProgress>(p => Current?.ShowProgress(p));
        Sync();
        Current = PageFor(session.Servers[0]);
        Current.Notice = session.StartupNotice;
        SelectedRow = Rows[0];
    }

    /// <summary>The window should now show this server's page.</summary>
    public event Action<MainViewModel>? PageChanged;

    public MainViewModel Current { get; private set; }

    public ObservableCollection<ServerRow> Rows { get; } = new();

    [ObservableProperty] private ServerRow? _selectedRow;
    [ObservableProperty] private string _totalUsage = "";
    [ObservableProperty] private string _notice = "";

    public bool IsMany => _session.Servers.Count > 1;

    public decimal? Count
    {
        get => _session.Servers.Count;
        set
        {
            if (value is not { } wanted || (int)wanted == _session.Servers.Count || _syncing)
                return;

            var removingShown = CurrentServer.Number > (int)wanted;
            Notice = _session.SetCount((int)wanted) ? "" : "Stop the extra servers before lowering the number.";
            Sync();
            if (removingShown && !_session.Servers.Contains(CurrentServer))
                Show(_session.Servers[0]);
            else
                Show(CurrentServer);
            OnPropertyChanged(nameof(Count));
            OnPropertyChanged(nameof(IsMany));
        }
    }

    public bool SameSettings
    {
        get => _session.SameSettings;
        set
        {
            if (value == _session.SameSettings)
                return;

            _session.SetSameSettings(value);
            Refresh();
            Show(CurrentServer);
        }
    }

    public string Guidance
    {
        get
        {
            var ram = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0;
            return $"This PC has {Environment.ProcessorCount} processor threads and {ram:F0} GB of memory. "
                + $"Allow about {GigabytesPerServer} GB of free memory for each server. Starting one keeps about one "
                + "processor core busy for half a minute; a server waiting in its lobby uses very little. "
                + "Matches are simulated on the players' own computers.";
        }
    }

    private ServerInstance CurrentServer => _pages.First(p => p.Value == Current).Key;

    public void Begin(IReadOnlyList<int>? startServers)
    {
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, async (_, _) =>
        {
            await _session.TickAsync(_progress);
            Refresh();
        });
        _timer.Start();
        _ = Current.ReloadVersionsAsync();

        if (startServers is null)
            return;

        foreach (var server in _session.Servers.Where(s => startServers.Count == 0 || startServers.Contains(s.Number)))
            _session.Start(server);
        Refresh();
    }

    partial void OnSelectedRowChanged(ServerRow? value)
    {
        if (value is not null && !_syncing && Current is not null && value.Server != CurrentServer)
            Show(value.Server);
    }

    public void Show(ServerInstance server)
    {
        Current = PageFor(server);
        _syncing = true;
        SelectedRow = Rows.First(r => r.Server == server);
        _syncing = false;
        Current.Refresh();
        _ = Current.ReloadVersionsAsync();
        PageChanged?.Invoke(Current);
    }

    [RelayCommand]
    private void StartAll()
    {
        Notice = _session.RetireOldUpdater() ?? "";
        _session.StartAll();
        var failed = _session.Servers.Where(s => !s.Server.IsRunning)
            .Select(s => _session.Problem(s) ?? s.Server.Problem).FirstOrDefault(p => p is not null);
        if (failed is not null)
            Notice = failed;
        Refresh();
    }

    [RelayCommand]
    private void StopAll()
    {
        _session.StopAll();
        Notice = "";
        Refresh();
    }

    public void Refresh()
    {
        Current.Refresh();
        double memory = 0, cpu = 0;
        foreach (var row in Rows)
        {
            row.Refresh();
            memory += row.MemoryBytes;
            cpu += row.CpuOfOneCore;
        }

        TotalUsage = memory == 0
            ? ""
            : $"Running servers use {memory / 1073741824.0:F1} GB of memory and {cpu / Environment.ProcessorCount:F0}% of this PC's processor.";
    }

    /// <summary>False the first time while a server runs, so one stray click does not stop it.</summary>
    public bool ConfirmClose()
    {
        if (!_session.Servers.Any(s => s.Server.IsRunning) || _closeGate.Confirm("close", DateTimeOffset.UtcNow))
            return true;

        _closeGate.Arm("close", DateTimeOffset.UtcNow);
        Current.Notice = "Closing stops every running server. Close again to confirm.";
        return false;
    }

    private MainViewModel PageFor(ServerInstance server)
    {
        if (!_pages.TryGetValue(server, out var page))
            _pages[server] = page = new MainViewModel(_session, server, this);
        return page;
    }

    private void Sync()
    {
        _syncing = true;
        foreach (var gone in Rows.Where(r => !_session.Servers.Contains(r.Server)).ToArray())
        {
            Rows.Remove(gone);
            _pages.Remove(gone.Server);
        }

        foreach (var server in _session.Servers.Where(s => Rows.All(r => r.Server != s)))
        {
            Rows.Add(new ServerRow(_session, server, this));
            PageFor(server); // made now, so its log is collected from the start
        }

        foreach (var row in Rows)
            row.Refresh();
        _syncing = false;
    }
}

/// <summary>One line of the Servers tab.</summary>
public partial class ServerRow : ObservableObject
{
    private readonly McvSession _session;
    private readonly FleetViewModel _fleet;
    private TimeSpan _lastCpu;
    private DateTimeOffset _lastSample;

    public ServerRow(McvSession session, ServerInstance server, FleetViewModel fleet)
    {
        _session = session;
        _fleet = fleet;
        Server = server;
    }

    public ServerInstance Server { get; }
    public string Number => "#" + Server.Number;

    [ObservableProperty] private string _state = "Stopped";
    [ObservableProperty] private string _stateColor = "#6B7787";
    [ObservableProperty] private string _info = "";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isStopped = true;

    public double MemoryBytes { get; private set; }
    public double CpuOfOneCore { get; private set; }

    public string Name
    {
        get => _session.Effective(Server).Name;
        set
        {
            if (value is null || value == Name)
                return;

            _session.SetName(Server, value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Label));
            _fleet.Refresh();
        }
    }

    public string Label => $"#{Server.Number}  {Name}";

    public void Refresh()
    {
        IsRunning = Server.Server.IsRunning;
        IsStopped = !IsRunning;
        (State, StateColor) = MainViewModel.Describe(Server.Server.Phase);

        var usage = Server.Server.Usage;
        var now = DateTimeOffset.UtcNow;
        MemoryBytes = usage?.Memory ?? 0;
        if (usage is { } u && now - _lastSample >= TimeSpan.FromSeconds(0.9))
        {
            CpuOfOneCore = _lastSample == default ? 0 : Math.Max(0, (u.Cpu - _lastCpu) / (now - _lastSample) * 100);
            (_lastCpu, _lastSample) = (u.Cpu, now);
        }
        else if (usage is null)
        {
            CpuOfOneCore = 0;
            _lastSample = default;
        }

        var players = Server.Server.Players.Count;
        Info = $"Port {_session.Effective(Server).Port}"
            + (IsRunning ? $"  ·  {players} player{(players == 1 ? "" : "s")}" : "")
            + (usage is null ? "" : $"  ·  {MemoryBytes / 1048576:F0} MB  ·  CPU {CpuOfOneCore:F0}% of a core");
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Label));
    }

    [RelayCommand]
    private void Start()
    {
        _fleet.Notice = _session.RetireOldUpdater() ?? "";
        if (!_session.Start(Server))
            _fleet.Notice = _session.Problem(Server) ?? Server.Server.Problem ?? "The server could not be started.";
        _fleet.Refresh();
    }

    [RelayCommand]
    private void Stop()
    {
        Server.Server.Stop();
        _fleet.Refresh();
    }
}
