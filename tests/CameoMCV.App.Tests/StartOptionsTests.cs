namespace CameoMCV.App.Tests;

/// <summary>What the app is told to start, including by itself after an update.</summary>
public class StartOptionsTests
{
    [Fact]
    public void WithoutStart_NothingIsStarted()
        => Assert.Null(StartOptions.Parse(new[] { "--after-update" }).StartServers);

    [Fact]
    public void Start_MeansEveryServer_AsVersion100PassesIt()
        => Assert.Empty(StartOptions.Parse(new[] { "--start", "--after-update" }).StartServers!);

    [Fact]
    public void StartWithNumbers_MeansOnlyThose()
        => Assert.Equal(new[] { 1, 3 }, StartOptions.Parse(new[] { "--profile", "p", "--start=1,3" }).StartServers);
}
