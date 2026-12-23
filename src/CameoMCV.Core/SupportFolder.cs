using CameoIFV.Core.Install;

namespace CameoMCV.Core;

/// <summary>Gets a server's support folder ready for one build.</summary>
public static class SupportFolder
{
    /// <summary>
    /// Copies in any of the player's custom maps the server does not have yet (never moving or
    /// overwriting), carries maps forward to this build's version folder, and writes the message of the day.
    /// </summary>
    public static void Prepare(string supportDir, string buildDir, string motd, string mapsSource)
    {
        Directory.CreateDirectory(supportDir);

        var target = Path.Combine(supportDir, "maps", "cameo");
        if (Directory.Exists(mapsSource))
        {
            try
            {
                CopyTree(mapsSource, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A missing custom map must not stop the server from starting.
            }
        }

        if (ModManifestReader.TryGetUserMapFolder(buildDir, "cameo", out var userMapFolder))
            MapMigrator.CarryForward(supportDir, userMapFolder);

        File.WriteAllText(Path.Combine(supportDir, "motd.txt"), motd);
    }

    public static string SharedMapsFolder()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenRA", "maps", "cameo");

    private static void CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var copy = Path.Combine(target, Path.GetFileName(file));
            if (!File.Exists(copy))
                File.Copy(file, copy);
        }
        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyTree(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}
