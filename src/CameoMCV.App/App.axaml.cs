using System.Diagnostics;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CameoIFV.Core.Config;
using CameoIFV.Core.Github;
using CameoIFV.Core.Update;
using CameoMCV.Core;

namespace CameoMCV.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Program.AlreadyRunning)
        {
            desktop.MainWindow = AlreadyRunningWindow();
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime running)
        {
            desktop = running;
            var options = StartOptions.Parse(desktop.Args ?? Array.Empty<string>());
            var session = CreateSession(new McvPaths(profileDir: options.ProfileDir));
            var fleet = new FleetViewModel(session);
            desktop.MainWindow = new MainWindow { DataContext = fleet.Current };
            var arguments = desktop.Args ?? Array.Empty<string>();
            session.AppRestartRequested += executable => Restart(desktop, session, executable, arguments);
            desktop.Exit += (_, _) => session.Dispose();
            fleet.Begin(options.StartServers);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Starts the new version with the same profile, running the server again if it was.</summary>
    private static void Restart(IClassicDesktopStyleApplicationLifetime desktop, McvSession session,
        string executable, string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (var argument in arguments.Where(a => a != "--start" && !a.StartsWith("--start=") && a != Program.AfterUpdate))
            info.ArgumentList.Add(argument);
        var running = session.Servers.Where(s => s.Server.IsRunning).Select(s => s.Number).ToArray();
        if (running.Length > 0)
            info.ArgumentList.Add("--start=" + string.Join(",", running));
        info.ArgumentList.Add(Program.AfterUpdate);

        try
        {
            Process.Start(info);
        }
        catch (Exception e)
        {
            session.Log("The new version is installed but did not start: " + e.Message);
            return;
        }

        // The new copy is waiting for this one to go; leave even if the orderly way fails.
        try
        {
            desktop.Shutdown();
        }
        catch (Exception e)
        {
            session.Log($"Closing for the update: {e}");
            session.Dispose();
            Environment.Exit(0);
        }
    }

    private static Window AlreadyRunningWindow() => new()
    {
        Title = "Cameo-MCV",
        Width = 460,
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        WindowStartupLocation = WindowStartupLocation.CenterScreen,
        Content = new TextBlock
        {
            Margin = new Thickness(20),
            TextWrapping = TextWrapping.Wrap,
            Text = "Cameo-MCV is already open.\n\nTo run more than one server, use the Servers tab in the open window.",
        },
    };

    private static McvSession CreateSession(McvPaths paths)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        http.DefaultRequestHeaders.Add("User-Agent", "Cameo-MCV/1.0");

        // The app's own updates: sweep the previous version, then watch for the next one.
        var exe = Environment.ProcessPath!;
        var context = new SelfUpdateContext(Path.GetDirectoryName(exe)!, Path.GetFileName(exe),
            Path.Combine(paths.Home, "downloads", "app"));
        LauncherSelfUpdater.CleanupPreviousUpdate(context.InstallDir, context.ExecutableName);
        var releases = new GitHubReleaseProvider(http, new ETagStore(Path.Combine(paths.Home, "etags.json")));
        var app = new AppUpdater(releases, new FullDownloadUpdater(http), context,
            AppVersion.IsRelease ? AppVersion.Current : null);

        var catalog = CatalogLoader.Load(Path.Combine(AppContext.BaseDirectory, "catalog.default.json"));
        var updater = new BuildUpdater(
            catalog.Mods.First(m => m.Id == "cameo"),
            releases,
            new UpdaterFactory(http));
        return new McvSession(paths, updater, new SystemServerHost(), app: app);
    }
}
