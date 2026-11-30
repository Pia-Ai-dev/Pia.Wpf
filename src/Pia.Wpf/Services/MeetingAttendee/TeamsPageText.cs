using System.Text.RegularExpressions;

namespace Pia.Services.MeetingAttendee;

internal enum LobbyPage
{
    Unknown,
    Waiting,
    Denied,
    NoResponse,
}

/// <summary>
/// Reads Teams state from the page's visible text. English is what the forced browser locale serves;
/// the German forms cover a client that ignored it. Each pattern names the meeting, because the bot's
/// refused microphone and camera put "access denied" wording on the same pages.
/// </summary>
internal static partial class TeamsPageText
{
    /// <summary>Capped: the screens matched here are short, and a long chat should not cost every poll.</summary>
    internal const string ReadScript = """
        () => { try { return (document.body && document.body.innerText || '').slice(0, 20000); } catch { return ''; } }
        """;

    public static LobbyPage ClassifyLobby(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return LobbyPage.Unknown;
        if (DeniedPattern().IsMatch(text)) return LobbyPage.Denied;
        if (NoResponsePattern().IsMatch(text)) return LobbyPage.NoResponse;
        if (WaitingPattern().IsMatch(text)) return LobbyPage.Waiting;
        return LobbyPage.Unknown;
    }

    public static bool IsMeetingEndedScreen(string? text)
        => !string.IsNullOrWhiteSpace(text) && MeetingEndedPattern().IsMatch(text);

    [GeneratedRegex(@"denied\s+access\s+to\s+(the|this)\s+meeting|access\s+to\s+(the|this)\s+meeting\s+(was\s+|has\s+been\s+)?denied|Zugriff\s+auf\s+(die|diese)\s+Besprechung\b[^.\n]{0,40}\bverweigert", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeniedPattern();

    [GeneratedRegex(@"no\s*one\s+(has\s+)?responded|nobody\s+(has\s+)?responded|niemand\s+(hat\s+(\w+\s+){0,5})?geantwortet", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoResponsePattern();

    [GeneratedRegex(@"someone\s+will\s+let\s+you\s+in\s+shortly", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WaitingPattern();

    [GeneratedRegex(@"(the|this)\s+meeting\s+(has\s+)?ended|you('ve|\s+have)?\s+left\s+the\s+(meeting|call)|removed\s+you\s+from\s+(the|this)\s+meeting|Besprechung\s+wurde\s+beendet|Sie\s+wurden\s+aus\s+der\s+Besprechung\s+entfernt", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MeetingEndedPattern();
}
