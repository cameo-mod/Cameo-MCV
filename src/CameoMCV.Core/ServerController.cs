namespace CameoMCV.Core;

/// <summary>What to run: resolved afresh before every launch, so a restart picks up a newer build.</summary>
public sealed record LaunchSpec(ServerBuild Build, int Port, IReadOnlyList<string> Arguments, bool RestartOnCrash);

/// <summary>
/// Keeps one server running: starts it, follows its output, restarts it after a crash or for an
/// update, and stops it. It has no timers of its own; the owner calls <see cref="Tick"/> about once
/// a second. Only the process it started is ever touched.
/// </summary>
public sealed class ServerController : IDisposable
{
    public static readonly TimeSpan CrashRestartDelay = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan SlowRestartDelay = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(2);
    public const int CrashLimit = 5;

    private readonly IServerHost _host;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly ServerLog _log = new();
    private readonly Queue<DateTimeOffset> _crashes = new();

    private Func<LaunchSpec>? _resolve;
    private IServerProcess? _process;
    private LaunchSpec? _spec;
    private DateTimeOffset? _relaunchAt;
    private bool _restartAfterMatch;
    private bool _everStarted;

    public ServerController(IServerHost host, Func<DateTimeOffset>? now = null)
    {
        _host = host;
        _now = now ?? (() => DateTimeOffset.Now);
    }

    /// <summary>Phase, players, build or status changed. May arrive on any thread.</summary>
    public event Action? Changed;

    /// <summary>A line for the log window.</summary>
    public event Action<string>? Line;

    public ServerPhase Phase { get { lock (_gate) return _log.Phase; } }
    public IReadOnlyList<string> Players { get { lock (_gate) return _log.Players.ToArray(); } }
    public ServerBuild? Running { get { lock (_gate) return _process is null ? null : _spec?.Build; } }
    public bool IsRunning { get { lock (_gate) return _resolve is not null; } }
    public bool RestartPending { get { lock (_gate) return _restartAfterMatch; } }
    public DateTimeOffset? StartedAt { get; private set; }
    public ProcessUsage? Usage { get { lock (_gate) return _process?.Usage; } }

    /// <summary>Why the server is not running, when it stopped on its own or could not start.</summary>
    public string? Problem { get; private set; }

    public bool Start(Func<LaunchSpec> resolve)
    {
        lock (_gate)
        {
            if (_resolve is not null)
                return false;

            _resolve = resolve;
            _everStarted = false;
            _crashes.Clear();
            Problem = null;
        }

        Launch();
        return IsRunning;
    }

    public void Stop()
    {
        IServerProcess? process;
        lock (_gate)
        {
            if (_resolve is null)
                return;

            process = Detach();
            _resolve = null;
            _relaunchAt = null;
            _log.Reset(ServerPhase.Stopped);
        }

        Close(process);
        Say("Server stopped.");
        Changed?.Invoke();
    }

    /// <summary>Restart now, or, with <paramref name="waitForMatch"/>, once no match is running.</summary>
    public void Restart(bool waitForMatch)
    {
        lock (_gate)
        {
            if (_resolve is null)
                return;

            if (waitForMatch && _log.Phase == ServerPhase.InMatch)
            {
                _restartAfterMatch = true;
                Say("A match is running; the server restarts when it ends.");
                Changed?.Invoke();
                return;
            }
        }

        Relaunch();
    }

    public void Tick()
    {
        var relaunch = false;
        var opened = false;
        lock (_gate)
        {
            if (_relaunchAt is { } at && _now() >= at)
            {
                _relaunchAt = null;
                relaunch = true;
            }
            else if (_process is not null && _log.Phase == ServerPhase.Starting && _spec is not null && _host.IsPortInUse(_spec.Port))
            {
                _log.Listening();
                opened = true;
            }
        }

        if (relaunch)
            Launch();

        if (opened)
        {
            Say("The server is open for players.");
            Changed?.Invoke();
        }
    }

    public void Dispose() => Stop();

    private void Relaunch()
    {
        IServerProcess? process;
        lock (_gate)
        {
            if (_resolve is null)
                return;

            process = Detach();
            _log.Reset(ServerPhase.Starting);
        }

        Close(process);
        Launch();
    }

    private void Launch()
    {
        IServerProcess process;
        LaunchSpec spec;
        lock (_gate)
        {
            if (_resolve is null || _process is not null)
                return;

            _restartAfterMatch = false;
            _relaunchAt = null;
            try
            {
                spec = _resolve();
                if (_host.IsPortInUse(spec.Port))
                    throw new InvalidOperationException(
                        $"Port {spec.Port} is already in use. Another server may be running; pick a different port or close it.");

                process = _host.Create(spec.Build.ServerExecutable, spec.Arguments);
                process.Output += line => OnOutput(process, line);
                process.Exited += code => OnExited(process, code);
                _process = process;
                _spec = spec;
                _log.Reset(ServerPhase.Starting);
                StartedAt = _now();
                process.Start();
                _everStarted = true;
                if (_crashes.Count < CrashLimit)
                    Problem = null;
            }
            catch (Exception e)
            {
                Detach()?.Dispose();
                Say("Could not start the server: " + e.Message);

                // A first start the player is watching just fails. A restart of a server that was
                // running, perhaps unattended, is tried again.
                if (_everStarted && _spec is { RestartOnCrash: true })
                {
                    ScheduleRestart(e.Message);
                }
                else
                {
                    _resolve = null;
                    _log.Reset(ServerPhase.Stopped);
                    Problem = e.Message;
                }

                Changed?.Invoke();
                return;
            }
        }

        Say($"Starting {spec.Build.Tag} from {spec.Build.Dir}");
        Changed?.Invoke();
    }

    private void OnOutput(IServerProcess process, string line)
    {
        bool changed, matchOver;
        lock (_gate)
        {
            if (process != _process)
                return;

            var before = _log.Phase;
            changed = _log.Read(line);
            matchOver = before == ServerPhase.InMatch && _log.Phase == ServerPhase.Starting && _restartAfterMatch;
        }

        Say(line);
        if (changed)
            Changed?.Invoke();
        if (matchOver)
            Relaunch();
    }

    private void OnExited(IServerProcess process, int code)
    {
        var restartNow = false;
        lock (_gate)
        {
            if (process != _process)
                return; // one we stopped ourselves

            Detach()?.Dispose();
            _log.Reset(ServerPhase.Stopped);
            Say($"The server exited with code {code}.");

            if (_restartAfterMatch)
            {
                restartNow = true;
            }
            else if (_spec is { RestartOnCrash: true })
            {
                ScheduleRestart($"The server exited with code {code}.");
            }
            else
            {
                Problem = $"The server exited with code {code}.";
                _resolve = null;
                Say(Problem);
            }
        }

        if (restartNow)
            Launch();
        Changed?.Invoke();
    }

    /// <summary>Restart shortly; after repeated failures in a row, only every few minutes.</summary>
    private void ScheduleRestart(string reason)
    {
        var now = _now();
        _crashes.Enqueue(now);
        while (_crashes.Count > CrashLimit)
            _crashes.Dequeue();

        var looping = _crashes.Count == CrashLimit && now - _crashes.Peek() <= CrashWindow + SlowRestartDelay * (CrashLimit - 1);
        var delay = looping ? SlowRestartDelay : CrashRestartDelay;
        Problem = looping
            ? $"The server keeps failing, so it is retried every {SlowRestartDelay.TotalMinutes:F0} minutes. The log says why."
            : null;

        _relaunchAt = now + delay;
        _log.Reset(ServerPhase.Starting);
        Say($"{reason} Restarting in {delay.TotalSeconds:F0} seconds.");
    }

    private IServerProcess? Detach()
    {
        var process = _process;
        _process = null;
        _restartAfterMatch = false;
        return process;
    }

    private static void Close(IServerProcess? process)
    {
        process?.Stop();
        process?.Dispose();
    }

    private void Say(string line) => Line?.Invoke(line);
}
