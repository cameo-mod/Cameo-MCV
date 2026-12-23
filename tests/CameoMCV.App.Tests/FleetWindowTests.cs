using CameoIFV.Core.Github;
using CameoIFV.Core.Model;
using CameoIFV.Core.Update;
using CameoMCV.Core;

namespace CameoMCV.App.Tests;

/// <summary>The window's logic for several servers, without a window.</summary>
public class FleetWindowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"mcv-window-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class NoReleases : IReleaseProvider
    {
        public Task<IReadOnlyList<ResolvedRelease>> ListAsync(ReleaseSource source, string platform, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ResolvedRelease>>(Array.Empty<ResolvedRelease>());
    }

    private sealed class NoServers : IServerHost
    {
        public IServerProcess Create(string executable, IReadOnlyList<string> arguments) => throw new InvalidOperationException();
        public bool IsPortInUse(int port) => false;
    }

    private McvSession Session()
    {
        var cameo = new ModDefinition
        {
            Id = "cameo",
            DisplayName = "Cameo",
            Sources = { new() { Channel = ReleaseChannel.Stable }, new() { Channel = ReleaseChannel.Beta } },
        };
        var updater = new BuildUpdater(cameo, new NoReleases(), new UpdaterFactory(new HttpClient()));
        return new McvSession(new McvPaths(Path.Combine(_root, "home")), updater, new NoServers(),
            otherRoots: Array.Empty<BuildRoot>(), mapsSource: Path.Combine(_root, "none"),
            gameData: Path.Combine(_root, "OpenRA"), oldLauncherRoots: Array.Empty<SearchRoot>());
    }

    [Fact]
    public void LoweringTheNumber_WhileLookingAtARemovedServer_ShowsServerOne()
    {
        using var session = Session();
        var fleet = new FleetViewModel(session) { Count = 3 };
        fleet.Show(session.Servers[2]);

        fleet.Count = 1;

        Assert.Single(fleet.Rows);
        Assert.True(fleet.Current.IsPrimary);
        Assert.False(fleet.IsMany);
    }

    [Fact]
    public void ACopy_CannotBeEdited_UntilSharedSettingsAreOff()
    {
        using var session = Session();
        session.Profile.Name = "MisledCameo US West";
        var fleet = new FleetViewModel(session) { Count = 2 };
        fleet.Show(session.Servers[1]);

        Assert.False(fleet.Current.IsEditable);
        Assert.Equal("MisledCameo US West #2", fleet.Current.DisplayName);

        fleet.SameSettings = false;
        Assert.True(fleet.Current.IsEditable);

        fleet.Rows[1].Name = "Beginners";
        Assert.Equal("Beginners", fleet.Current.DisplayName);
    }
}
