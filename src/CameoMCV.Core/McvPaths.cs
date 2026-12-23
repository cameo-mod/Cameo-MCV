using CameoIFV.Core.Storage;

namespace CameoMCV.Core;

/// <summary>
/// Where the app keeps things. <see cref="Home"/> holds downloaded builds and is shared; the
/// profile folder holds one server's settings, data and log, so a second server is a second folder.
/// </summary>
public sealed class McvPaths
{
    public McvPaths(string? home = null, string? profileDir = null)
    {
        Home = Path.GetFullPath(home ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cameo-MCV"));
        ProfileDir = Path.GetFullPath(profileDir ?? Home);
    }

    public string Home { get; }
    public string ProfileDir { get; }

    public string ProfileFile => Path.Combine(ProfileDir, "profile.json");
    public string LogFile => Path.Combine(ProfileDir, "logs", "mcv.log");

    public LauncherPaths Library(ServerProfile profile)
        => new(string.IsNullOrWhiteSpace(profile.LibraryFolder) ? Home : Path.GetFullPath(profile.LibraryFolder), Home);

    /// <summary>The server's own support folder. Beta builds never write into the stable one.</summary>
    public string SupportDir(CameoIFV.Core.Model.ReleaseChannel channel)
        => Path.Combine(ProfileDir, channel == CameoIFV.Core.Model.ReleaseChannel.Beta ? "support-beta" : "support");
}
