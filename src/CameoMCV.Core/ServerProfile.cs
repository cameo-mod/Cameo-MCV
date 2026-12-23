using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CameoIFV.Core.Model;

namespace CameoMCV.Core;

/// <summary>What to do with a running server once a newer build has been downloaded.</summary>
public enum UpdatePolicy
{
    /// <summary>Restart now if no match is running, otherwise when the match ends.</summary>
    BetweenGames,

    /// <summary>Restart straight away; a running match is dropped.</summary>
    Immediate,

    /// <summary>Leave the server alone; the new build is used at the next start.</summary>
    OnlyOnExit,
}

/// <summary>Everything the player sets for one server, saved as profile.json.</summary>
public sealed class ServerProfile
{
    public const int MinCheckMinutes = 5;
    public const int MaxCheckMinutes = 1440;

    public string Name { get; set; } = "My Cameo Server";
    /// <summary>A name the player typed for one server while servers otherwise share settings.</summary>
    public string? CustomName { get; set; }

    public int Port { get; set; } = 1234;
    public string Password { get; set; } = "";
    public string Motd { get; set; } = "Welcome, have fun and good luck!";
    public bool AdvertiseOnline { get; set; } = true;
    public bool AdvertiseOnLocalNetwork { get; set; } = true;
    public bool DiscoverNatDevices { get; set; }
    public bool EnableSingleplayer { get; set; } = true;
    public bool RequireAuthentication { get; set; }
    public bool RecordReplays { get; set; }
    public bool EnableSyncReports { get; set; }
    public bool EnableVoteKick { get; set; } = true;
    public bool EnableGeoIP { get; set; } = true;
    public bool ShareAnonymizedIPs { get; set; } = true;
    public bool EnableLintChecks { get; set; } = true;
    public string Ban { get; set; } = "";
    public string ProfileIdWhitelist { get; set; } = "";
    public string ProfileIdBlacklist { get; set; } = "";
    public string MapPool { get; set; } = "";
    public string Map { get; set; } = "";

    public ReleaseChannel Channel { get; set; } = ReleaseChannel.Stable;

    /// <summary>A build tag to stay on; null means the newest of the channel.</summary>
    public string? PinnedTag { get; set; }

    public bool AutoUpdate { get; set; } = true;

    /// <summary>Keep Cameo-MCV itself up to date.</summary>
    public bool UpdateApp { get; set; } = true;
    public int CheckMinutes { get; set; } = 15;
    public UpdatePolicy Policy { get; set; } = UpdatePolicy.BetweenGames;
    public bool RestartOnCrash { get; set; } = true;

    /// <summary>Delete all but the two newest downloads of each channel. Off: every version is kept.</summary>
    public bool DeleteOldDownloads { get; set; }

    /// <summary>Where downloaded builds go; null means the app's own folder.</summary>
    public string? LibraryFolder { get; set; }

    /// <summary>
    /// The OpenRA data folder a stable server runs with, when it is not the app's own: a server taken
    /// over from the batch launcher keeps the folder it always used. Beta never uses it.
    /// </summary>
    public string? DataFolder { get; set; }

    /// <summary>The old launcher's folder these settings came from, if they did.</summary>
    public string? ImportedFrom { get; set; }

    /// <summary>More folders to look in for builds extracted by hand.</summary>
    public List<string> ExtraInstallFolders { get; set; } = new();

    /// <summary>Plain-language problems that stop the server from starting.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
            errors.Add("Give the server a name.");
        if (Port is < 1 or > 65535)
            errors.Add("The port must be between 1 and 65535.");
        if (CheckMinutes is < MinCheckMinutes or > MaxCheckMinutes)
            errors.Add($"The update check interval must be {MinCheckMinutes} to {MaxCheckMinutes} minutes.");
        foreach (var (value, label) in new[] { (ProfileIdWhitelist, "whitelist"), (ProfileIdBlacklist, "blacklist") })
            if (Split(value).Any(id => !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                errors.Add($"The profile {label} takes OpenRA profile numbers only.");
        return errors;
    }

    /// <summary>The command line for OpenRA.Server.exe, one entry per argument.</summary>
    public IReadOnlyList<string> ToArguments(string supportDir)
    {
        var args = new List<string>
        {
            "Game.Mod=cameo",
            "Engine.SupportDir=" + supportDir,
            "Server.Name=" + Name.Trim(),
            "Server.ListenPort=" + Port.ToString(CultureInfo.InvariantCulture),
            "Server.Password=" + Password,
            "Server.AdvertiseOnline=" + AdvertiseOnline,
            "Server.AdvertiseOnLocalNetwork=" + AdvertiseOnLocalNetwork,
            "Server.DiscoverNatDevices=" + DiscoverNatDevices,
            "Server.EnableSingleplayer=" + EnableSingleplayer,
            "Server.RequireAuthentication=" + RequireAuthentication,
            "Server.RecordReplays=" + RecordReplays,
            "Server.EnableSyncReports=" + EnableSyncReports,
            "Server.EnableVoteKick=" + EnableVoteKick,
            "Server.EnableGeoIP=" + EnableGeoIP,
            "Server.ShareAnonymizedIPs=" + ShareAnonymizedIPs,
            "Server.EnableLintChecks=" + EnableLintChecks,
            "Server.Ban=" + string.Join(",", Split(Ban)),
            "Server.ProfileIDWhitelist=" + string.Join(",", Split(ProfileIdWhitelist)),
            "Server.ProfileIDBlacklist=" + string.Join(",", Split(ProfileIdBlacklist)),
            "Server.MapPool=" + string.Join(",", Split(MapPool)),
        };

        if (!string.IsNullOrWhiteSpace(Map))
            args.Add("Server.Map=" + Map.Trim());

        return args;
    }

    /// <summary>Entries of a list field: commas, spaces or new lines separate them.</summary>
    public static IReadOnlyList<string> Split(string value)
        => value.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Takes over the settings of a server-config.ini written by the old batch launcher.
    /// Keys it does not have keep their current value.
    /// </summary>
    public void ImportLegacyIni(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            var split = line.IndexOf('=');
            if (line.StartsWith('#') || split <= 0)
                continue;

            var key = line[..split].Trim().ToLowerInvariant();
            var value = line[(split + 1)..].Trim();
            bool Flag(bool current) => bool.TryParse(value, out var b) ? b : current;

            switch (key)
            {
                case "name": Name = value; break;
                case "port": if (int.TryParse(value, out var port)) Port = port; break;
                case "password": Password = value; break;
                case "advertiseonline": AdvertiseOnline = Flag(AdvertiseOnline); break;
                case "advertiseonlocalnetwork": AdvertiseOnLocalNetwork = Flag(AdvertiseOnLocalNetwork); break;
                case "enablesingleplayer": EnableSingleplayer = Flag(EnableSingleplayer); break;
                case "recordreplays": RecordReplays = Flag(RecordReplays); break;
                case "requireauthentication": RequireAuthentication = Flag(RequireAuthentication); break;
                case "enablesyncreports": EnableSyncReports = Flag(EnableSyncReports); break;
                case "autoupdate": AutoUpdate = Flag(AutoUpdate); break;
                case "updatecheckhours":
                    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var hours))
                        CheckMinutes = (int)Math.Clamp(Math.Round(hours * 60), MinCheckMinutes, MaxCheckMinutes);
                    break;
                case "autoupdatepolicy":
                    if (Enum.TryParse<UpdatePolicy>(value, ignoreCase: true, out var policy)) Policy = policy;
                    break;
                case "autoupdateinstalldir":
                    // "IFV" and "Launcher" are searched anyway; a path is one more place to look.
                    if (value.Length > 0 && !value.Equals("IFV", StringComparison.OrdinalIgnoreCase)
                        && !value.Equals("Launcher", StringComparison.OrdinalIgnoreCase))
                    {
                        // A chosen folder is also where downloads keep going.
                        LibraryFolder = value;
                        if (!ExtraInstallFolders.Contains(value, StringComparer.OrdinalIgnoreCase))
                            ExtraInstallFolders.Add(value);
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Takes the server settings the old launcher did not pass itself from an OpenRA settings.yaml.
    /// </summary>
    public void ImportServerSettings(IEnumerable<string> lines)
    {
        var inServer = false;
        foreach (var line in lines)
        {
            if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                inServer = line.TrimEnd() == "Server:";
                continue;
            }

            var split = line.IndexOf(':');
            if (!inServer || split <= 0)
                continue;

            var key = line[..split].Trim();
            var value = line[(split + 1)..].Trim();
            bool Flag(bool current) => bool.TryParse(value, out var b) ? b : current;

            switch (key)
            {
                case "Ban": Ban = value; break;
                case "ProfileIDWhitelist": ProfileIdWhitelist = value; break;
                case "ProfileIDBlacklist": ProfileIdBlacklist = value; break;
                case "MapPool": MapPool = value; break;
                case "Map": Map = value; break;
                case "EnableVoteKick": EnableVoteKick = Flag(EnableVoteKick); break;
                case "EnableGeoIP": EnableGeoIP = Flag(EnableGeoIP); break;
                case "ShareAnonymizedIPs": ShareAnonymizedIPs = Flag(ShareAnonymizedIPs); break;
                case "EnableLintChecks": EnableLintChecks = Flag(EnableLintChecks); break;
                case "DiscoverNatDevices": DiscoverNatDevices = Flag(DiscoverNatDevices); break;
            }
        }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public ServerProfile Clone()
        => JsonSerializer.Deserialize<ServerProfile>(JsonSerializer.Serialize(this, Json), Json)!;

    public static ServerProfile Load(string file)
    {
        if (!File.Exists(file))
            return new ServerProfile();

        try
        {
            return JsonSerializer.Deserialize<ServerProfile>(File.ReadAllText(file), Json) ?? new ServerProfile();
        }
        catch (JsonException)
        {
            // Keep the unreadable file for the player to repair; start from defaults.
            File.Copy(file, file + ".unreadable", overwrite: true);
            return new ServerProfile();
        }
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, file, overwrite: true);
    }
}
