using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace CameoMCV.Core;

/// <summary>Processor time used so far and memory in use now.</summary>
public readonly record struct ProcessUsage(TimeSpan Cpu, long Memory);

/// <summary>One run of a server program.</summary>
public interface IServerProcess : IDisposable
{
    /// <summary>A line of standard output or error.</summary>
    event Action<string>? Output;

    /// <summary>The program ended, with its exit code.</summary>
    event Action<int>? Exited;

    void Start();

    /// <summary>What the running program costs, or null when that is not known.</summary>
    ProcessUsage? Usage => null;

    /// <summary>Ends the program and whatever it started, and waits for it to be gone.</summary>
    void Stop();
}

public interface IServerHost
{
    IServerProcess Create(string executable, IReadOnlyList<string> arguments);

    bool IsPortInUse(int port);
}

/// <summary>Runs the real server, without a console window.</summary>
public sealed class SystemServerHost : IServerHost
{
    public IServerProcess Create(string executable, IReadOnlyList<string> arguments)
        => new SystemServerProcess(executable, arguments);

    /// <summary>Reads the machine's listener table; opens no connection.</summary>
    public bool IsPortInUse(int port)
        => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);
}

internal sealed class SystemServerProcess : IServerProcess
{
    private readonly Process _process;
    private KillOnCloseJob? _job;
    private bool _started;

    public SystemServerProcess(string executable, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        _process = new Process { StartInfo = info, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, e) => { if (e.Data is not null) Output?.Invoke(e.Data); };
        _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) Output?.Invoke(e.Data); };
        _process.Exited += (_, _) =>
        {
            // Let the redirected streams finish before reporting the exit.
            _process.WaitForExit();
            Exited?.Invoke(_process.ExitCode);
        };
    }

    public event Action<string>? Output;
    public event Action<int>? Exited;

    public ProcessUsage? Usage
    {
        get
        {
            try
            {
                if (!_started || _process.HasExited)
                    return null;
                _process.Refresh();
                return new ProcessUsage(_process.TotalProcessorTime, _process.WorkingSet64);
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception)
            {
                return null;
            }
        }
    }

    public void Start()
    {
        _process.Start();
        _started = true;
        if (OperatingSystem.IsWindows())
            _job = KillOnCloseJob.TryAssign(_process);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public void Stop()
    {
        if (!_started)
            return;

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(10_000);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
    }

    public void Dispose()
    {
        _job?.Dispose();
        _process.Dispose();
    }
}

/// <summary>A Windows job that takes the server down with the app, even if the app crashes.</summary>
internal sealed class KillOnCloseJob : IDisposable
{
    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;

    private IntPtr _handle;

    private KillOnCloseJob(IntPtr handle) => _handle = handle;

    public static KillOnCloseJob? TryAssign(Process process)
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
            return null;

        var limits = new JobExtendedLimits { Basic = { LimitFlags = KillOnJobClose } };
        if (SetInformationJobObject(handle, ExtendedLimitInformation, ref limits, Marshal.SizeOf<JobExtendedLimits>())
            && AssignProcessToJobObject(handle, process.Handle))
            return new KillOnCloseJob(handle);

        CloseHandle(handle);
        return null;
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
            CloseHandle(_handle);
        _handle = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimits
    {
        public JobBasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JobExtendedLimits info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
