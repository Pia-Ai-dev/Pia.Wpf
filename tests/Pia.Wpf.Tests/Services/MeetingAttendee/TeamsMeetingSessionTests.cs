using System.Text.Json;
using Pia.Services.MeetingAttendee;
using Xunit;

namespace Pia.Tests.Services.MeetingAttendee;

/// <summary>
/// Unit tests for the pieces of <see cref="TeamsMeetingSession"/> reachable without a live browser: the
/// browser PID lookup, and the shape of the selectors that a localized Teams client breaks.
/// </summary>
public class TeamsMeetingSessionTests
{
    [Fact]
    public void ParseBrowserProcessId_PicksTheBrowserEntry()
    {
        var info = Json("""
            {"processInfo":[{"type":"browser","id":44920,"cpuTime":0.27},{"type":"GPU","id":37316,"cpuTime":0.04},
            {"type":"network.mojom.NetworkService","id":31932,"cpuTime":0.06}]}
            """);

        Assert.Equal(44920, TeamsMeetingSession.ParseBrowserProcessId(info));
    }

    [Theory]
    [InlineData("""{"processInfo":[{"type":"GPU","id":1}]}""")]
    [InlineData("""{"processInfo":[{"type":"browser","id":1},{"type":"browser","id":2}]}""")]
    [InlineData("""{"processInfo":[{"type":"browser","id":0}]}""")]
    [InlineData("""{"processInfo":[{"type":"browser","id":"12"}]}""")]
    [InlineData("""{"processInfo":{}}""")]
    [InlineData("""{}""")]
    [InlineData("""[]""")]
    public void ParseBrowserProcessId_WithoutExactlyOneValidBrowserEntry_ReturnsNull(string json)
    {
        // A guessed PID can belong to the user's own Chrome or Edge, which shares the exe.
        Assert.Null(TeamsMeetingSession.ParseBrowserProcessId(Json(json)));
    }

    [Fact]
    public void ParseBrowserProcessId_WithNoResult_ReturnsNull()
        => Assert.Null(TeamsMeetingSession.ParseBrowserProcessId(null));

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static TheoryData<string, string[]> JoinPathSelectors() => new()
    {
        { nameof(TeamsMeetingSession.NameInputSelectors), TeamsMeetingSession.NameInputSelectors },
        { nameof(TeamsMeetingSession.JoinNowSelectors), TeamsMeetingSession.JoinNowSelectors },
    };

    public static TheoryData<string, string[]> AllSelectorLists() => new()
    {
        { nameof(TeamsMeetingSession.NameInputSelectors), TeamsMeetingSession.NameInputSelectors },
        { nameof(TeamsMeetingSession.JoinNowSelectors), TeamsMeetingSession.JoinNowSelectors },
        { nameof(TeamsMeetingSession.LobbyLeaveSelectors), TeamsMeetingSession.LobbyLeaveSelectors },
    };

    [Theory]
    [MemberData(nameof(JoinPathSelectors))]
    public void JoinPathSelectors_LeadWithALocaleProofSelector(string name, string[] selectors)
    {
        // The German prejoin renders "Geben Sie Ihren Namen ein", so a text match cannot be the
        // primary net even though the forced locale usually keeps it working.
        Assert.NotEmpty(selectors);

        var first = selectors[0];
        Assert.True(
            first.Contains("data-tid", StringComparison.Ordinal) || first.StartsWith('#'),
            $"{name}[0] must be attribute- or id-based, but was '{first}'.");
        Assert.DoesNotContain(":has-text(", first);
        Assert.DoesNotContain("placeholder=", first);
    }

    [Theory]
    [MemberData(nameof(AllSelectorLists))]
    public void JoinPathSelectors_HaveNoStructuralCatchAll(string name, string[] selectors)
    {
        // A bare ":visible" would match whatever input/button happens to be on screen and act on the
        // wrong element successfully — worse than the clean timeout it would be replacing.
        var structural = selectors.Where(s => s.Contains(":visible", StringComparison.Ordinal)).ToArray();
        Assert.True(
            structural.Length == 0,
            $"{name} must not use a structural catch-all: {string.Join(", ", structural)}");
    }

    [Theory]
    [MemberData(nameof(AllSelectorLists))]
    public void JoinPathSelectors_AreDistinct(string name, string[] selectors)
    {
        Assert.True(
            selectors.Length == selectors.Distinct(StringComparer.Ordinal).Count(),
            $"{name} has duplicate entries.");
    }
}
