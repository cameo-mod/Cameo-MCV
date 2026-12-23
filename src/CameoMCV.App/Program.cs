using System.Security.Cryptography;
using System.Text;
using Avalonia;

namespace CameoMCV.App;

/// <summary>
/// --profile &lt;folder&gt; picks a server, --start starts it straight away. Without --profile, a folder
/// named "profile" beside the app is used, so a second copy of the app can be a second server.
/// </summary>
public sealed record StartOptions(string? ProfileDir, bool Start)
{
    public static StartOptions Parse(string[] args)
    {
        var at = Array.IndexOf(args, "--profile");
        var portable = Path.Combine(AppContext.BaseDirectory, "profile");
        var profile = at >= 0 && at + 1 < args.Length ? args[at + 1]
            : Directory.Exists(portable) ? portable
            : null;
        return new StartOptions(profile, args.Contains("--start"));
    }
}

internal static class Program
{
    public const string AfterUpdate = "--after-update";

    /// <summary>Another copy already has this profile open.</summary>
    public static bool AlreadyRunning { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // One app per profile: two would fight over the same settings, data and port.
        var options = StartOptions.Parse(args);
        var key = Path.GetFullPath(options.ProfileDir ?? "default").ToUpperInvariant();
        using var single = new Mutex(false, "Cameo-MCV-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));

        // After a self-update the previous copy is still closing; give it time to let go.
        var wait = args.Contains(AfterUpdate) ? TimeSpan.FromSeconds(30) : TimeSpan.Zero;
        bool first;
        try { first = single.WaitOne(wait); }
        catch (AbandonedMutexException) { first = true; }
        AlreadyRunning = !first;

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            if (first)
                single.ReleaseMutex();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
