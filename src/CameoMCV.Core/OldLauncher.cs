using System.Diagnostics;

namespace CameoMCV.Core;

/// <summary>An installation of the batch launcher (CameoDedicatedServer.bat) found on this machine.</summary>
public sealed record OldSetup(string Folder, string IniFile, DateTime LastUsed);

/// <summary>Where to look, and how many folder levels below it.</summary>
public sealed record SearchRoot(string Folder, int Depth);

/// <summary>
/// Takes over a batch launcher's server: its ini, the server settings and message of the day in the
/// data folder it used, and that folder itself. Nothing of the old launcher is changed.
/// </summary>
public static class OldLauncher
{
    public static IReadOnlyList<SearchRoot> DefaultRoots(bool everywhere)
    {
        var app = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var roots = new List<SearchRoot> { new(app, 1) };
        if (Path.GetDirectoryName(app) is { } parent)
            roots.Add(new(parent, 1));

        if (everywhere)
        {
            roots.Add(new(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), 2));
            roots.Add(new(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), 2));
            roots.Add(new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), 2));
        }

        return roots;
    }

    /// <summary>Every old setup under the roots, the most recently used first.</summary>
    public static IReadOnlyList<OldSetup> Find(IEnumerable<SearchRoot> roots)
    {
        var found = new Dictionary<string, OldSetup>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
            Look(root.Folder, root.Depth, found);
        return found.Values.OrderByDescending(s => s.LastUsed).ToList();
    }

    private static void Look(string folder, int depth, Dictionary<string, OldSetup> found)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return;

        try
        {
            var ini = Path.Combine(folder, "server-config.ini");
            if (File.Exists(ini) && File.Exists(Path.Combine(folder, "CameoDedicatedServer.bat")))
            {
                var used = File.GetLastWriteTimeUtc(ini);
                var log = Path.Combine(folder, "update-watchdog.log");
                if (File.Exists(log) && File.GetLastWriteTimeUtc(log) > used)
                    used = File.GetLastWriteTimeUtc(log);
                found[Path.GetFullPath(folder)] = new OldSetup(Path.GetFullPath(folder), Path.GetFullPath(ini), used);
            }

            if (depth <= 0)
                return;

            foreach (var child in Directory.EnumerateDirectories(folder))
            {
                // Never follow links: they can loop back on themselves. (A synced OneDrive folder is
                // not a link, though it carries the same file attribute.)
                if (new DirectoryInfo(child).LinkTarget is null)
                    Look(child, depth - 1, found);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Ends the old launcher's background updater, which would stop every Cameo server on the machine.
    /// Only the process its pid file names is touched, and only when that process is a PowerShell that
    /// started when the file was written, so a reused process number is left alone.
    /// </summary>
    public static bool StopWatchdog(string folder)
    {
        try
        {
            var file = Path.Combine(folder, "update-watchdog.pid");
            if (!File.Exists(file) || !int.TryParse(File.ReadAllText(file).Trim(), out var id))
                return false;

            using var process = Process.GetProcessById(id);
            if (!IsWatchdog(process.ProcessName, process.StartTime.ToUniversalTime(), File.GetLastWriteTimeUtc(file)))
                return false;

            process.Kill();
            process.WaitForExit(5000);
            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false; // no such process, or not ours to end
        }
    }

    public static bool IsWatchdog(string processName, DateTime startedUtc, DateTime pidWrittenUtc)
        => (processName.Equals("powershell", StringComparison.OrdinalIgnoreCase)
                || processName.Equals("pwsh", StringComparison.OrdinalIgnoreCase))
            && (pidWrittenUtc - startedUtc).Duration() < TimeSpan.FromMinutes(2);

    /// <summary>
    /// Fills a profile from an old setup. <paramref name="gameData"/> is the OpenRA data folder the old
    /// server ran with; when it exists the server keeps using it.
    /// </summary>
    public static void TakeOver(ServerProfile profile, string iniFile, string gameData)
    {
        var lines = File.ReadAllLines(iniFile);

        // The batch launcher left auto-update off unless the ini said otherwise.
        profile.AutoUpdate = false;

        // Settings it never passed on the command line came from the data folder's settings.yaml.
        var settings = Path.Combine(gameData, "settings.yaml");
        if (File.Exists(settings))
            profile.ImportServerSettings(File.ReadAllLines(settings));

        profile.ImportLegacyIni(lines);
        profile.ImportedFrom = Path.GetDirectoryName(Path.GetFullPath(iniFile));

        if (Directory.Exists(gameData))
        {
            profile.DataFolder = Path.GetFullPath(gameData);
            var motd = Path.Combine(gameData, "motd.txt");
            if (File.Exists(motd))
                profile.Motd = File.ReadAllText(motd).Trim();
        }
    }
}
