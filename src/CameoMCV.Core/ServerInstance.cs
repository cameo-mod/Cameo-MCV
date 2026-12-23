using System.Text.Json;
using System.Text.RegularExpressions;

namespace CameoMCV.Core;

/// <summary>One of the servers the app runs. Number 1 is the server a single-server setup has.</summary>
public sealed class ServerInstance
{
    private readonly object _logGate = new();

    internal ServerInstance(int number, McvPaths paths, ServerProfile profile, ServerController server)
    {
        Number = number;
        Paths = paths;
        Profile = profile;
        Server = server;
    }

    public int Number { get; }

    /// <summary>This server's own settings, data and log.</summary>
    public McvPaths Paths { get; }

    /// <summary>What is saved for this server. With shared settings only server 1's is used.</summary>
    public ServerProfile Profile { get; internal set; }

    public ServerController Server { get; }

    public event Action<string>? LineLogged;

    public void Save() => Profile.Save(Paths.ProfileFile);

    internal void Write(string stamped)
    {
        lock (_logGate)
        {
            try
            {
                var file = new FileInfo(Paths.LogFile);
                file.Directory!.Create();
                if (file.Exists && file.Length > 5 * 1024 * 1024)
                    File.Move(file.FullName, file.FullName + ".old", overwrite: true);
                File.AppendAllText(Paths.LogFile, stamped + Environment.NewLine);
            }
            catch (IOException) { }
        }

        LineLogged?.Invoke(stamped);
    }
}

/// <summary>How many servers there are and whether they share one set of settings (servers.json).</summary>
public sealed partial class FleetSettings
{
    public const int MaxServers = 16;

    public int Count { get; set; } = 1;

    /// <summary>Every server copies server 1, with a numbered name and the next port up.</summary>
    public bool SameSettings { get; set; } = true;

    public static FleetSettings Load(string file)
    {
        try
        {
            var loaded = File.Exists(file) ? JsonSerializer.Deserialize<FleetSettings>(File.ReadAllText(file)) : null;
            loaded ??= new FleetSettings();
            loaded.Count = Math.Clamp(loaded.Count, 1, MaxServers);
            return loaded;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return new FleetSettings();
        }
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>"Name #3", replacing a number the name already ends with.</summary>
    public static string Numbered(string name, int number) => $"{TrailingNumber().Replace(name.Trim(), "")} #{number}";

    [GeneratedRegex(@"\s*#\d+$")]
    private static partial Regex TrailingNumber();
}
