using System.IO.Compression;
using System.Security.Cryptography;
using CameoIFV.Core.Github;
using CameoIFV.Core.Install;
using CameoIFV.Core.Model;
using CameoIFV.Core.Update;
using CameoMCV.Core;

namespace CameoMCV.Core.Tests;

/// <summary>A stand-in for OpenRA.Server.exe that says what a test tells it to.</summary>
internal sealed class FakeProcess(string executable, IReadOnlyList<string> arguments) : IServerProcess
{
    public string Executable { get; } = executable;
    public IReadOnlyList<string> Arguments { get; } = arguments;
    public bool Stopped { get; private set; }

    public event Action<string>? Output;
    public event Action<int>? Exited;

    public void Start() { }
    public void Stop() => Stopped = true;
    public void Dispose() { }

    public void Say(string line) => Output?.Invoke("[2026-12-26T12:00:00] " + line);
    public void Die(int code = 1) => Exited?.Invoke(code);
}

internal sealed class FakeHost : IServerHost
{
    public List<FakeProcess> Started { get; } = new();
    public FakeProcess Last => Started[^1];
    public HashSet<int> Busy { get; } = new();

    public IServerProcess Create(string executable, IReadOnlyList<string> arguments)
    {
        var process = new FakeProcess(executable, arguments);
        Started.Add(process);
        return process;
    }

    public bool IsPortInUse(int port) => Busy.Contains(port);
}

internal sealed class AppFeed : IReleaseProvider
{
    public Task<IReadOnlyList<ResolvedRelease>> ListAsync(ReleaseSource source, string platform, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ResolvedRelease>>(new[]
        {
            new ResolvedRelease
            {
                Channel = ReleaseChannel.Stable, TagName = "v3.1.0", DisplayName = "v3.1.0", PublishedAt = DateTimeOffset.UtcNow,
                Prerelease = false, AssetUrl = new Uri("https://example/app"), AssetName = "Cameo-MCV-v3.1.0-win-x64.zip",
                AssetSize = 0, AssetId = 9, AssetUpdatedAt = DateTimeOffset.UtcNow,
            },
        });
}

internal sealed class AppPackage : IUpdater
{
    public UpdateMode Mode => UpdateMode.FullDownload;

    public Task UpdateAsync(UpdatePlan plan, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(plan.OutputZipPath)!);
        using var archive = ZipFile.Open(plan.OutputZipPath, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry("Cameo-MCV/Cameo-MCV.exe").Open());
        writer.Write("new");
        return Task.CompletedTask;
    }
}

internal sealed class FakeFeed : IReleaseProvider
{
    public Dictionary<ReleaseChannel, List<string>> Tags { get; } = new()
    {
        [ReleaseChannel.Stable] = new(),
        [ReleaseChannel.Beta] = new(),
    };

    /// <summary>The checksum listed for every release; it matches the default download.</summary>
    public string? Digest { get; set; } = FakeDownload.Digest;

    public Task<IReadOnlyList<ResolvedRelease>> ListAsync(ReleaseSource source, string platform, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ResolvedRelease>>(Tags[source.Channel].Select(tag => new ResolvedRelease
        {
            Channel = source.Channel,
            TagName = tag,
            DisplayName = tag,
            PublishedAt = DateTimeOffset.UtcNow,
            Prerelease = source.Channel == ReleaseChannel.Beta,
            AssetUrl = new Uri("https://example/" + tag),
            AssetName = tag + ".zip",
            AssetSize = 0,
            AssetId = 1,
            AssetUpdatedAt = DateTimeOffset.UtcNow,
            AssetDigest = Digest,
        }).ToList());
}

/// <summary>"Downloads" a zip that has the files a server build needs.</summary>
internal sealed class FakeDownload : IUpdater, IUpdaterFactory
{
    public string[] Files { get; set; } = { "OpenRA.Server.exe", "OpenRA.Game.dll", "netstandard.dll", "mods/cameo/mod.yaml" };
    public UpdateMode Mode => UpdateMode.FullDownload;
    public IUpdater ForPlan(UpdatePlan plan) => this;

    public static byte[] Zip(string[] files)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in files)
                archive.CreateEntry(file).LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        return memory.ToArray();
    }

    /// <summary>What GitHub would list for the default download.</summary>
    public static string Digest => "sha256:" + Convert.ToHexString(SHA256.HashData(Zip(new FakeDownload().Files)));

    public Task UpdateAsync(UpdatePlan plan, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(plan.OutputZipPath)!);
        File.WriteAllBytes(plan.OutputZipPath, Zip(Files));
        return Task.CompletedTask;
    }
}

public abstract class Scratch : IDisposable
{
    protected string Root { get; } = Path.Combine(Path.GetTempPath(), $"mcv-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }

    protected string Build(string folder, params string[] omit)
    {
        var dir = Path.Combine(Root, folder);
        foreach (var file in new[] { "OpenRA.Server.exe", "OpenRA.Game.dll", "netstandard.dll" }.Except(omit))
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, file), "x");
        }
        Directory.CreateDirectory(Path.Combine(dir, "mods", "cameo"));
        return dir;
    }
}

public class ProfileTests : Scratch
{
    [Fact]
    public void Defaults_AreStable_AndValid()
    {
        var profile = new ServerProfile();

        Assert.Equal(ReleaseChannel.Stable, profile.Channel);
        Assert.Empty(profile.Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void APortOutOfRange_IsRefused(int port)
        => Assert.Single(new ServerProfile { Port = port }.Validate());

    [Fact]
    public void Arguments_CarryTheSettings_OnePerEntry()
    {
        var args = new ServerProfile
        {
            Name = "Zhall's \"big\" server",
            Password = "a=b c",
            Ban = "10.0.0.1, 10.0.0.2\n10.0.0.3",
        }.ToArguments(@"C:\a folder\support");

        Assert.Contains("Server.Name=Zhall's \"big\" server", args);
        Assert.Contains("Server.Password=a=b c", args);
        Assert.Contains("Server.Ban=10.0.0.1,10.0.0.2,10.0.0.3", args);
        Assert.Contains(@"Engine.SupportDir=C:\a folder\support", args);
        Assert.DoesNotContain(args, a => a.StartsWith("Server.Map="));
    }

    [Fact]
    public void TheOldIni_IsTakenOver()
    {
        var profile = new ServerProfile();

        profile.ImportLegacyIni(new[]
        {
            "# comment", "Name=Relay", "Port=4321", "Password=hunter2", "AdvertiseOnline=False",
            "AutoUpdate=True", "UpdateCheckHours=0.5", "AutoUpdatePolicy=Immediate", @"AutoUpdateInstallDir=D:\servers",
        });

        Assert.Equal(("Relay", 4321, "hunter2", false), (profile.Name, profile.Port, profile.Password, profile.AdvertiseOnline));
        Assert.Equal((true, 30, UpdatePolicy.Immediate), (profile.AutoUpdate, profile.CheckMinutes, profile.Policy));
        Assert.Equal(new[] { @"D:\servers" }, profile.ExtraInstallFolders);
        Assert.Equal(@"D:\servers", profile.LibraryFolder);
    }

    [Fact]
    public void Profile_SurvivesASaveAndLoad()
    {
        var file = Path.Combine(Root, "profile.json");
        new ServerProfile { Name = "x", Channel = ReleaseChannel.Beta, Policy = UpdatePolicy.OnlyOnExit }.Save(file);

        var loaded = ServerProfile.Load(file);

        Assert.Equal(("x", ReleaseChannel.Beta, UpdatePolicy.OnlyOnExit), (loaded.Name, loaded.Channel, loaded.Policy));
    }
}

public class SupportFolderTests : Scratch
{
    [Fact]
    public void MapsAddedLater_ReachTheServer_WithoutOverwriting()
    {
        var shared = Path.Combine(Root, "maps");
        var support = Path.Combine(Root, "support");
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "one.oramap"), "1");
        SupportFolder.Prepare(support, Root, "hi", shared);

        File.WriteAllText(Path.Combine(shared, "one.oramap"), "changed");
        File.WriteAllText(Path.Combine(shared, "two.oramap"), "2");
        SupportFolder.Prepare(support, Root, "hi", shared);

        var copy = Path.Combine(support, "maps", "cameo");
        Assert.Equal("1", File.ReadAllText(Path.Combine(copy, "one.oramap")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(copy, "two.oramap")));
    }
}

public class BuildDiscoveryTests : Scratch
{
    [Fact]
    public void Newest_IsDecidedByTheRecordedTag_NotTheFolderName()
    {
        // Cameo-IFV installs into "main" and records the tag in a metadata file.
        var main = Build(Path.Combine("ifv", "main"));
        File.WriteAllText(Path.Combine(main, InstallOrchestrator.MetadataFileName), """{"Tag":"playtest-20261224"}""");
        Build(Path.Combine("ifv", "playtest-20260709"));

        var builds = BuildDiscovery.Find(new[] { new BuildRoot(Path.Combine(Root, "ifv"), "Cameo-IFV") });

        Assert.Equal("playtest-20261224", BuildDiscovery.Choose(builds, ReleaseChannel.Stable, null)!.Tag);
    }

    [Fact]
    public void AReleaseTaggedWithoutADate_CountsFromWhenItWasInstalled()
    {
        var undated = Build(Path.Combine("v", "christmas"));
        File.WriteAllText(Path.Combine(undated, InstallOrchestrator.MetadataFileName),
            """{"Tag":"release-christmas","InstalledAt":"2026-12-26T10:00:00+00:00"}""");
        Build(Path.Combine("v", "playtest-20260709"));

        var builds = BuildDiscovery.Find(new[] { new BuildRoot(Path.Combine(Root, "v"), "x") });

        Assert.Equal("release-christmas", BuildDiscovery.Choose(builds, ReleaseChannel.Stable, null)!.Tag);
    }

    [Fact]
    public void Channels_AreNotMixed_AndIncompleteBuildsAreSkipped()
    {
        Build(Path.Combine("v", "beta-20261226"));
        Build(Path.Combine("v", "playtest-20261201"), "netstandard.dll");
        Build(Path.Combine("v", "playtest-20260709"));

        var builds = BuildDiscovery.Find(new[] { new BuildRoot(Path.Combine(Root, "v"), "x") });

        Assert.Equal("playtest-20260709", BuildDiscovery.Choose(builds, ReleaseChannel.Stable, null)!.Tag);
        Assert.Equal("beta-20261226", BuildDiscovery.Choose(builds, ReleaseChannel.Beta, null)!.Tag);
        Assert.Null(BuildDiscovery.Choose(builds, ReleaseChannel.Stable, "playtest-20261201"));
    }
}

public class PlaytestBuildTests : Scratch
{
    [Fact]
    public void AHandPackedTestBuild_CountsAsBeta_UnderItsOwnName()
    {
        var dir = Build(Path.Combine("v", "Cameo"));
        File.WriteAllLines(Path.Combine(dir, "README_PLAYTEST.txt"),
            new[] { "Cameo DEV playtest Cameo-DEV-20261223-220906-ae561dc0", "Mod ae561dc0" });

        var build = Assert.Single(BuildDiscovery.Find(new[] { new BuildRoot(Path.Combine(Root, "v"), "your folder") }));

        Assert.Equal(("Cameo-DEV-20261223-220906-ae561dc0", ReleaseChannel.Beta), (build.Tag, build.Channel));
    }
}

public class UnpackedByHandTests : Scratch
{
    private string Unpacked(string folder, string version)
    {
        var dir = Build(Path.Combine("v", folder));
        File.WriteAllLines(Path.Combine(dir, "mods", "cameo", "mod.yaml"),
            new[] { "Metadata:", "\tTitle: mod_title", "\tVersion: " + version, "", "PackageFormats: Mix" });
        return dir;
    }

    private IReadOnlyList<ServerBuild> Found() => BuildDiscovery.Find(new[] { new BuildRoot(Path.Combine(Root, "v"), "next to the app") });

    [Fact]
    public void ABetaUnpackedByHand_IsABeta_WhateverItsFolderIsCalled()
    {
        Unpacked("CameoMod-beta-20261224-x64-winportable-beta", "beta-20261224");
        Unpacked("Cameo", "playtest-20260709");

        var builds = Found();

        Assert.Equal("playtest-20260709", BuildDiscovery.Choose(builds, ReleaseChannel.Stable, null)!.Tag);
        Assert.Equal("beta-20261224", BuildDiscovery.Choose(builds, ReleaseChannel.Beta, null)!.Tag);
    }

    [Fact]
    public void ASecondBetaOfTheDay_UnpackedByHand_IsABeta_AndTheNewerOne()
    {
        Unpacked("first", "beta-20261224");
        Unpacked("CameoMod-beta-20261224-2-x64-winportable-beta", "beta-20261224-2");
        Unpacked("Cameo", "playtest-20260709");

        var builds = Found();

        Assert.Equal("playtest-20260709", BuildDiscovery.Choose(builds, ReleaseChannel.Stable, null)!.Tag);
        Assert.Equal("beta-20261224-2", BuildDiscovery.Choose(builds, ReleaseChannel.Beta, null)!.Tag);
    }

    [Fact]
    public void AVersionPinnedByFolderName_IsStillFound()
    {
        Unpacked("my build", "playtest-20260709");

        Assert.Equal("playtest-20260709", BuildDiscovery.Choose(Found(), ReleaseChannel.Stable, "my build")!.Tag);
    }

    [Fact]
    public void AnUnfilledVersion_LeavesTheFolderName()
    {
        Unpacked("source build", "{DEV_VERSION}");

        Assert.Equal("source build", Assert.Single(Found()).Tag);
    }
}

public class DamagedInstallTests : Scratch
{
    [Fact]
    public void ADamagedRecord_IsNeverPickedOnItsOwn_AndABetaFolderStaysBeta()
    {
        var damaged = Build(Path.Combine("v", "playtest-20261224"));
        File.WriteAllText(Path.Combine(damaged, InstallOrchestrator.MetadataFileName), "{ half");
        var beta = Build(Path.Combine("v", "playtest-20261225+beta"));
        File.WriteAllText(Path.Combine(beta, InstallOrchestrator.MetadataFileName), "{ half");
        Build(Path.Combine("v", "playtest-20260709"));

        var builds = BuildDiscovery.Find(new[] { new BuildRoot(Path.Combine(Root, "v"), "x") });

        Assert.Equal("playtest-20260709", BuildDiscovery.Choose(builds, ReleaseChannel.Stable, null)!.Tag);
        Assert.Equal(ReleaseChannel.Beta, builds.Single(b => b.Dir.EndsWith("+beta")).Channel);
        Assert.Equal("playtest-20261224", BuildDiscovery.Choose(builds, ReleaseChannel.Stable, "playtest-20261224")!.Tag);
    }
}

public class ControllerTests : Scratch
{
    private readonly FakeHost _host = new();
    private DateTimeOffset _now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private string _tag = "playtest-1";

    private ServerController Started(bool restartOnCrash = true)
    {
        var controller = new ServerController(_host, () => _now);
        Assert.True(controller.Start(() => new LaunchSpec(
            new ServerBuild(_tag, Root, ReleaseChannel.Stable, "x"), 1234, new[] { "Game.Mod=cameo" }, restartOnCrash)));
        return controller;
    }

    [Fact]
    public void FollowsLobbyMatchAndPlayers()
    {
        var server = Started();
        Assert.Equal(ServerPhase.Starting, server.Phase);

        _host.Busy.Add(1234);
        server.Tick();
        Assert.Equal(ServerPhase.Lobby, server.Phase);

        _host.Last.Say("\u2068Ada\u2069 has joined the game.");
        _host.Last.Say("Bo has joined the game.");
        _host.Last.Say("Game started.");
        _host.Last.Say("Bo (Team 2) has disconnected.");

        Assert.Equal(ServerPhase.InMatch, server.Phase);
        Assert.Equal(new[] { "Ada" }, server.Players);

        _host.Last.Say("Ada has disconnected.");
        _host.Last.Say("No one is playing, shutting down...");
        Assert.Equal(ServerPhase.Starting, server.Phase);
        Assert.Empty(server.Players);
    }

    [Fact]
    public void ARestartBetweenGames_WaitsForTheMatchToEnd()
    {
        var server = Started();
        _host.Last.Say("Ada has joined the game.");
        _host.Last.Say("Game started.");
        _tag = "playtest-2";

        server.Restart(waitForMatch: true);
        Assert.Single(_host.Started);
        Assert.True(server.RestartPending);

        _host.Last.Say("No one is playing, shutting down...");

        Assert.Equal(2, _host.Started.Count);
        Assert.True(_host.Started[0].Stopped);
        Assert.Equal("playtest-2", server.Running!.Tag);
    }

    [Fact]
    public void ARestartBetweenGames_IsImmediateInTheLobby()
    {
        var server = Started();
        _host.Last.Say("Ada has joined the game.");

        server.Restart(waitForMatch: true);

        Assert.Equal(2, _host.Started.Count);
    }

    [Fact]
    public void ACrash_RestartsAfterADelay()
    {
        var server = Started();
        _host.Last.Die();

        server.Tick();
        Assert.Single(_host.Started);

        _now += ServerController.CrashRestartDelay;
        server.Tick();
        Assert.Equal(2, _host.Started.Count);
    }

    [Fact]
    public void ACrashLoop_IsSlowedDown_NotAbandoned()
    {
        var server = Started();
        for (var i = 0; i < ServerController.CrashLimit; i++)
        {
            _host.Last.Die();
            _now += ServerController.CrashRestartDelay;
            server.Tick();
        }

        Assert.Equal(ServerController.CrashLimit, _host.Started.Count);
        Assert.True(server.IsRunning);
        Assert.Contains("every 5 minutes", server.Problem);

        _now += ServerController.SlowRestartDelay;
        server.Tick();
        Assert.Equal(ServerController.CrashLimit + 1, _host.Started.Count);
    }

    [Fact]
    public void ARestartThatCannotStart_IsTriedAgain()
    {
        var server = Started();
        _host.Last.Die();
        _host.Busy.Add(1234);
        _now += ServerController.CrashRestartDelay;
        server.Tick();
        Assert.True(server.IsRunning);

        _host.Busy.Clear();
        _now += ServerController.CrashRestartDelay;
        server.Tick();
        Assert.Equal(2, _host.Started.Count);
    }

    [Fact]
    public void Stop_EndsOurProcess_AndNothingRestarts()
    {
        var server = Started();

        server.Stop();
        _host.Last.Die();
        _now += TimeSpan.FromMinutes(1);
        server.Tick();

        Assert.True(_host.Last.Stopped);
        Assert.Single(_host.Started);
        Assert.Equal(ServerPhase.Stopped, server.Phase);
    }

    [Fact]
    public void ABusyPort_IsReported_AndNothingIsStarted()
    {
        _host.Busy.Add(1234);
        var controller = new ServerController(_host);

        Assert.False(controller.Start(() => new LaunchSpec(
            new ServerBuild("t", Root, ReleaseChannel.Stable, "x"), 1234, Array.Empty<string>(), true)));

        Assert.Empty(_host.Started);
        Assert.Contains("1234", controller.Problem);
    }
}

public class SessionTests : Scratch
{
    private readonly FakeHost _host = new();
    private readonly FakeFeed _feed = new();
    private readonly FakeDownload _download = new();
    private DateTimeOffset _now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private AppUpdater? _app;

    /// <summary>A batch launcher on the desktop, with the data folder its server used.</summary>
    private string OldSetup()
    {
        var folder = Path.Combine(Root, "desktop", "Cameo Server Launcher");
        var data = Path.Combine(Root, "OpenRA");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(folder, "CameoDedicatedServer.bat"), "@echo off");
        File.WriteAllLines(Path.Combine(folder, "server-config.ini"),
            new[] { "Name=Relay", "Port=4321", "EnableSingleplayer=False" });
        File.WriteAllLines(Path.Combine(data, "settings.yaml"), new[]
        {
            "Player:", "\tName: someone", "Server:", "\tName: the game's own lobby", "\tBan: 10.0.0.9",
            "\tEnableVoteKick: False", "Debug:", "\tMapPool: not-a-server-key",
        });
        File.WriteAllText(Path.Combine(data, "motd.txt"), "Be kind");
        return folder;
    }

    [Fact]
    public async Task AnOldServer_IsTakenOver_AndKeepsItsDataFolder()
    {
        var folder = OldSetup();
        var before = Directory.GetFiles(folder).ToDictionary(f => f, File.ReadAllText);
        _feed.Tags[ReleaseChannel.Stable].Add("playtest-20261201");

        using var session = Session();
        await session.CheckForUpdatesAsync();
        Assert.True(session.Start());

        var profile = session.Profile;
        Assert.Equal(("Relay", 4321, false, false, "10.0.0.9", "Be kind", ""),
            (profile.Name, profile.Port, profile.EnableSingleplayer, profile.EnableVoteKick, profile.Ban, profile.Motd, profile.MapPool));
        Assert.False(profile.AutoUpdate); // the old launcher had it off unless the ini said otherwise
        Assert.Contains("Engine.SupportDir=" + Path.Combine(Root, "OpenRA"), _host.Last.Arguments);
        Assert.Contains(folder, session.StartupNotice);
        Assert.Equal(before, Directory.GetFiles(folder).ToDictionary(f => f, File.ReadAllText));
    }

    [Fact]
    public async Task Beta_NeverRunsInTheSharedDataFolder()
    {
        OldSetup();
        _feed.Tags[ReleaseChannel.Beta].Add("beta-20261226");
        using var session = Session();
        session.Profile.Channel = ReleaseChannel.Beta;

        await session.CheckForUpdatesAsync();
        Assert.True(session.Start());

        Assert.Contains("Engine.SupportDir=" + session.Paths.SupportDir(ReleaseChannel.Beta), _host.Last.Arguments);
    }

    [Fact]
    public void ExtractedOverTheOldLauncher_AfterAnEarlierRun_ItIsStillTakenOver()
    {
        using (var fresh = Session())
            fresh.Save();
        var folder = OldSetup();

        using var session = Session(new SearchRoot(folder, 1));

        Assert.Equal("Relay", session.Profile.Name);
    }

    [Fact]
    public void TheFolderTheAppWasPutIn_WinsOverOtherSetups()
    {
        var here = OldSetup();
        var other = Path.Combine(Root, "desktop", "newer copy");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "CameoDedicatedServer.bat"), "@echo off");
        File.WriteAllText(Path.Combine(other, "server-config.ini"), "Name=Other");
        File.SetLastWriteTimeUtc(Path.Combine(other, "server-config.ini"), DateTime.UtcNow.AddDays(1));

        using var session = Session(new SearchRoot(here, 0), new SearchRoot(Path.Combine(Root, "desktop"), 2));

        Assert.Equal("Relay", session.Profile.Name);
        Assert.Contains("newer copy", session.StartupNotice);
    }

    [Fact]
    public void TheOldUpdater_IsStopped_AndOnlyThat()
    {
        var folder = Path.Combine(Root, "old");
        Directory.CreateDirectory(folder);
        using var watchdog = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
            "-NoProfile -NonInteractive -Command Start-Sleep -Seconds 30") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            File.WriteAllText(Path.Combine(folder, "update-watchdog.pid"), watchdog.Id.ToString());

            Assert.True(OldLauncher.StopWatchdog(folder));
            Assert.True(watchdog.HasExited);
        }
        finally
        {
            if (!watchdog.HasExited) watchdog.Kill();
        }

        // A number since taken by some other program is left alone.
        Assert.False(OldLauncher.IsWatchdog("notepad", DateTime.UtcNow, DateTime.UtcNow));
        Assert.False(OldLauncher.IsWatchdog("powershell", DateTime.UtcNow, DateTime.UtcNow.AddHours(-3)));
    }

    [Fact]
    public void TheTakeOver_HappensOnce()
    {
        OldSetup();
        using (var first = Session())
        {
            first.Profile.Name = "Renamed";
            first.Save();
        }

        using var second = Session();

        Assert.Equal("Renamed", second.Profile.Name);
        Assert.Equal("", second.StartupNotice);
    }

    [Fact]
    public async Task ANewVersionOfTheApp_WaitsForAnEmptyServer()
    {
        var install = Path.Combine(Root, "app");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "Cameo-MCV.exe"), "old");
        _app = new AppUpdater(new AppFeed(), new AppPackage(),
            new SelfUpdateContext(install, "Cameo-MCV.exe", Path.Combine(Root, "dl")), new Version(3, 0, 0),
            versionOnDisk: _ => new Version(3, 0, 0));
        _feed.Tags[ReleaseChannel.Stable].Add("playtest-20261201");
        using var session = Session();
        var restarts = new List<string>();
        session.AppRestartRequested += restarts.Add;
        session.Profile.UpdateApp = false;
        await session.CheckForUpdatesAsync();
        session.Start();
        _host.Last.Say("Ada has joined the game.");

        session.Profile.UpdateApp = true;
        await session.TickAsync();
        Assert.Empty(restarts);
        Assert.Equal("old", File.ReadAllText(Path.Combine(install, "Cameo-MCV.exe")));

        _host.Last.Say("Ada has left.");
        await session.TickAsync();

        Assert.Single(restarts);
        Assert.Equal("new", File.ReadAllText(Path.Combine(install, "Cameo-MCV.exe")));
    }

    [Fact]
    public void TheAppUpdatesFromItsOwnRepository()
        => Assert.Equal("cameo-mod/Cameo-MCV", AppUpdater.Source().Repository);

    private McvSession Session(params SearchRoot[] oldLauncherRoots)
    {
        var cameo = new ModDefinition
        {
            Id = "cameo",
            DisplayName = "Cameo",
            Sources = { new() { Channel = ReleaseChannel.Stable }, new() { Channel = ReleaseChannel.Beta } },
        };
        return new McvSession(new McvPaths(Path.Combine(Root, "home")), new BuildUpdater(cameo, _feed, _download), _host,
            otherRoots: Array.Empty<BuildRoot>(), now: () => _now, mapsSource: Path.Combine(Root, "no maps"),
            gameData: Path.Combine(Root, "OpenRA"),
            oldLauncherRoots: oldLauncherRoots.Length > 0 ? oldLauncherRoots : new[] { new SearchRoot(Path.Combine(Root, "desktop"), 2) },
            app: _app);
    }

    [Fact]
    public async Task EveryDownloadIsKept_ByDefault()
    {
        using var session = Session();
        foreach (var tag in new[] { "playtest-20261201", "playtest-20261202", "playtest-20261203" })
        {
            _feed.Tags[ReleaseChannel.Stable].Insert(0, tag);
            await session.CheckForUpdatesAsync();
        }

        Assert.Equal(3, session.Builds.Count);
    }

    [Fact]
    public void AnExistingMessageOfTheDay_IsTakenOverOnFirstRun()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Path.Combine(Root, "OpenRA"));
        File.WriteAllText(Path.Combine(Root, "OpenRA", "motd.txt"), "Relay rules\n");

        using var session = Session();

        Assert.Equal("Relay rules", session.Profile.Motd);
    }

    private async Task<McvSession> TwoServers(string name = "MisledCameo US West")
    {
        _feed.Tags[ReleaseChannel.Stable].Add("playtest-20261201");
        var session = Session();
        session.Profile.Name = name;
        session.SetCount(2);
        await session.CheckForUpdatesAsync();
        return session;
    }

    [Fact]
    public void OneServer_KeepsItsNameAndPort()
    {
        using var session = Session();
        session.Profile.Name = "MisledCameo US West";

        var only = Assert.Single(session.Servers);
        Assert.Equal(("MisledCameo US West", 1234), (session.Effective(only).Name, session.Effective(only).Port));
    }

    [Fact]
    public async Task SameSettings_NumberTheNames_CountThePortsUp_AndKeepDataApart()
    {
        using var session = await TwoServers();
        session.Profile.Password = "hunter2";

        session.StartAll();

        Assert.Equal(2, _host.Started.Count);
        var (one, two) = (_host.Started[0].Arguments, _host.Started[1].Arguments);
        Assert.Contains("Server.Name=MisledCameo US West #1", one);
        Assert.Contains("Server.Name=MisledCameo US West #2", two);
        Assert.Contains("Server.ListenPort=1234", one);
        Assert.Contains("Server.ListenPort=1235", two);
        Assert.Contains("Server.Password=hunter2", two);
        Assert.NotEqual(one.Single(a => a.StartsWith("Engine.SupportDir=")), two.Single(a => a.StartsWith("Engine.SupportDir=")));
    }

    [Fact]
    public async Task TheirOwnSettings_StartFromWhatTheyShared_AndThenDiffer()
    {
        using var session = await TwoServers();

        session.SetSameSettings(false);
        session.Servers[1].Profile.Name = "Beginners only";
        session.Servers[1].Profile.Password = "new";

        Assert.Equal("MisledCameo US West #1", session.Effective(session.Servers[0]).Name);
        Assert.Equal(("Beginners only", 1235, "new"),
            (session.Effective(session.Servers[1]).Name, session.Effective(session.Servers[1]).Port, session.Effective(session.Servers[1]).Password));
        Assert.Equal("", session.Profile.Password);
    }

    [Fact]
    public async Task TwoServersOnOnePort_AreRefused()
    {
        using var session = await TwoServers();
        session.SetSameSettings(false);
        session.Servers[1].Profile.Port = 1234;

        Assert.False(session.Start(session.Servers[1]));
        Assert.Contains("port 1234", session.Problem(session.Servers[1]));
        Assert.Empty(_host.Started);
    }

    [Fact]
    public async Task FewerServers_KeepTheirSettings_AndARunningOneIsNotRemoved()
    {
        using var session = await TwoServers();
        session.SetSameSettings(false);
        session.Servers[1].Profile.Name = "Keep me";
        session.Servers[1].Save();
        session.Start(session.Servers[1]);

        Assert.False(session.SetCount(1));
        session.Servers[1].Server.Stop();
        Assert.True(session.SetCount(1));
        session.SetCount(2);

        Assert.Equal("Keep me", session.Servers[1].Profile.Name);
    }

    [Fact]
    public async Task TheSetup_SurvivesARestartOfTheApp()
    {
        using (var first = await TwoServers())
            first.Save();

        using var second = Session();

        Assert.Equal(2, second.Servers.Count);
        Assert.Equal("MisledCameo US West #2", second.Effective(second.Servers[1]).Name);
    }

    [Fact]
    public async Task OneDownload_UpdatesEveryServer_EachWhenItIsFree()
    {
        using var session = await TwoServers();
        session.StartAll();
        await session.TickAsync();
        _host.Started[0].Say("Ada has joined the game.");
        _host.Started[0].Say("Game started.");

        _feed.Tags[ReleaseChannel.Stable].Insert(0, "playtest-20261226");
        _now += TimeSpan.FromMinutes(16);
        await session.TickAsync();

        Assert.Equal("playtest-20261201", session.Servers[0].Server.Running!.Tag);
        Assert.Equal("playtest-20261226", session.Servers[1].Server.Running!.Tag);
    }

    [Fact]
    public async Task AServerCanHaveItsOwnName_WhileTheRestStaysShared()
    {
        using var session = await TwoServers();
        session.Profile.Password = "hunter2";

        session.SetName(session.Servers[1], "MisledCameo Beginners");

        Assert.Equal("MisledCameo US West #1", session.Effective(session.Servers[0]).Name);
        Assert.Equal(("MisledCameo Beginners", "hunter2"),
            (session.Effective(session.Servers[1]).Name, session.Effective(session.Servers[1]).Password));

        session.SetName(session.Servers[1], "");
        Assert.Equal("MisledCameo US West #2", session.Effective(session.Servers[1]).Name);
    }

    [Fact]
    public async Task OwnNames_SurviveTurningSharedSettingsOffAndOn()
    {
        using var session = await TwoServers();
        session.SetName(session.Servers[1], "Beginners");

        session.SetSameSettings(false);
        session.SetSameSettings(true);

        Assert.Equal(new[] { "MisledCameo US West #1", "Beginners" },
            session.Servers.Select(s => session.Effective(s).Name));
    }

    [Theory]
    [InlineData("Relay", "Relay #3")]
    [InlineData("Relay #1", "Relay #3")]
    public void ANumberAlreadyInTheName_IsReplaced(string name, string expected)
        => Assert.Equal(expected, FleetSettings.Numbered(name, 3));

    [Fact]
    public async Task DownloadsStableByDefault_AndRunsIt()
    {
        _feed.Tags[ReleaseChannel.Stable].Add("playtest-20261201");
        _feed.Tags[ReleaseChannel.Beta].Add("beta-20261226");
        using var session = Session();

        await session.CheckForUpdatesAsync();
        Assert.True(session.Start());

        Assert.Equal("playtest-20261201", session.Server.Running!.Tag);
        Assert.DoesNotContain(session.Builds, b => b.Channel == ReleaseChannel.Beta);
    }

    [Fact]
    public async Task Beta_RunsWithItsOwnDataFolder()
    {
        _feed.Tags[ReleaseChannel.Beta].Add("beta-20261226");
        using var session = Session();
        session.Profile.Channel = ReleaseChannel.Beta;

        await session.CheckForUpdatesAsync();
        Assert.True(session.Start());

        Assert.Contains("Engine.SupportDir=" + session.Paths.SupportDir(ReleaseChannel.Beta), _host.Last.Arguments);
        Assert.False(Directory.Exists(session.Paths.SupportDir(ReleaseChannel.Stable)));
    }

    [Fact]
    public async Task AutoUpdate_RestartsOntoTheNewBuild_AfterTheMatch()
    {
        _feed.Tags[ReleaseChannel.Stable].Add("playtest-20261201");
        using var session = Session();
        session.Profile.AutoUpdate = true;
        await session.CheckForUpdatesAsync();
        session.Start();
        await session.TickAsync();
        _host.Last.Say("Ada has joined the game.");
        _host.Last.Say("Game started.");

        _feed.Tags[ReleaseChannel.Stable].Insert(0, "playtest-20261226");
        _now += TimeSpan.FromMinutes(16);
        await session.TickAsync();
        Assert.Equal("playtest-20261201", session.Server.Running!.Tag);

        _host.Last.Say("No one is playing, shutting down...");
        Assert.Equal("playtest-20261226", session.Server.Running!.Tag);
    }

    [Fact]
    public async Task ADownloadMissingFiles_IsRemoved_AndReported()
    {
        _feed.Tags[ReleaseChannel.Stable].Add("playtest-20261201");
        _download.Files = new[] { "OpenRA.Server.exe" };
        _feed.Digest = null; // a stable release without a checksum still installs, and is then checked for files
        using var session = Session();

        await session.CheckForUpdatesAsync();

        Assert.Empty(session.Builds);
        Assert.Contains("netstandard.dll", session.UpdateStatus);
    }

    [Fact]
    public async Task OldDownloads_ArePruned_OnlyWhenAsked()
    {
        using var session = Session();
        session.Profile.DeleteOldDownloads = true;
        foreach (var tag in new[] { "playtest-20261201", "playtest-20261202", "playtest-20261203" })
        {
            _feed.Tags[ReleaseChannel.Stable].Insert(0, tag);
            await session.CheckForUpdatesAsync();
        }

        Assert.Equal(new[] { "playtest-20261203", "playtest-20261202" }, session.Builds.Select(b => b.Tag));
    }
}
