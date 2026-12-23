using System.Text.RegularExpressions;

namespace CameoMCV.Core;

public enum ServerPhase
{
    Stopped,
    Starting,
    Lobby,
    InMatch,
}

/// <summary>
/// Follows a server from what it prints. The English texts are the engine's
/// mods/common/fluent/common.ftl; a build that rewords them shows as a lobby with no players.
/// </summary>
public sealed partial class ServerLog
{
    private readonly List<string> _players = new();

    public ServerPhase Phase { get; private set; } = ServerPhase.Stopped;

    public IReadOnlyList<string> Players => _players;

    public void Reset(ServerPhase phase)
    {
        Phase = phase;
        _players.Clear();
    }

    /// <summary>The port is open, so players can join.</summary>
    public void Listening()
    {
        if (Phase == ServerPhase.Starting)
            Phase = ServerPhase.Lobby;
    }

    /// <summary>Reads one line of output; returns true when the phase or the players changed.</summary>
    public bool Read(string line)
    {
        // Strip the "[timestamp] " prefix and the invisible marks Fluent puts around names.
        var text = Stamp().Replace(line.Replace("\u2068", "").Replace("\u2069", ""), "").TrimEnd();

        if (text == "Game started.")
        {
            Phase = ServerPhase.InMatch;
            return true;
        }

        // Printed when the last player leaves a match, and when the next lobby is being set up.
        if (text.StartsWith("No one is playing", StringComparison.Ordinal)
            || text.StartsWith("Starting a new server instance", StringComparison.Ordinal))
        {
            Reset(ServerPhase.Starting);
            return true;
        }

        var joined = Joined().Match(text);
        if (joined.Success)
        {
            _players.Add(joined.Groups[1].Value);
            if (Phase == ServerPhase.Starting)
                Phase = ServerPhase.Lobby;
            return true;
        }

        var left = Left().Match(text);
        return left.Success && _players.Remove(left.Groups[1].Value);
    }

    [GeneratedRegex(@"^\[[^\]]*\] ")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"^(.+) has joined the game\.$")]
    private static partial Regex Joined();

    [GeneratedRegex(@"^(.+?)(?: \(Spectator\)| \(Team \d+\))? has (?:disconnected|left)\.$")]
    private static partial Regex Left();
}
