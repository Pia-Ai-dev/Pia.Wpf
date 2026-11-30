using Pia.Services.MeetingAttendee;
using Xunit;

namespace Pia.Tests.Services.MeetingAttendee;

public sealed class TeamsPageTextTests
{
    [Theory]
    [InlineData("Sorry, but you were denied access to the meeting.")]
    [InlineData("SORRY, BUT YOU WERE DENIED ACCESS TO THE MEETING.")]
    [InlineData("Leider wurde Ihnen der Zugriff auf die Besprechung verweigert.")]
    public void ClassifyLobby_Denial(string text)
        => Assert.Equal(LobbyPage.Denied, TeamsPageText.ClassifyLobby(text));

    [Theory]
    [InlineData("Sorry, but no one responded to your request to join.")]
    [InlineData("Nobody responded to your request to join the meeting")]
    [InlineData("Leider hat niemand geantwortet.")]
    [InlineData("Niemand hat auf Ihre Anfrage geantwortet")]
    public void ClassifyLobby_NoResponse(string text)
        => Assert.Equal(LobbyPage.NoResponse, TeamsPageText.ClassifyLobby(text));

    [Fact]
    public void ClassifyLobby_Waiting()
        => Assert.Equal(LobbyPage.Waiting, TeamsPageText.ClassifyLobby("Hi Pia's assistant\nSomeone will let you in shortly"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Join now\nType your name")]
    [InlineData("Access request sent")]
    [InlineData("Microphone access denied")]
    [InlineData("Camera access was denied. Check your browser settings.")]
    [InlineData("Your browser denied access to your microphone")]
    [InlineData("Zugriff auf Mikrofon und Kamera verweigert")]
    public void ClassifyLobby_Unknown(string? text)
        => Assert.Equal(LobbyPage.Unknown, TeamsPageText.ClassifyLobby(text));

    [Fact]
    public void ClassifyLobby_DenialWinsOverTheWaitingText()
        => Assert.Equal(LobbyPage.Denied, TeamsPageText.ClassifyLobby(
            "Someone will let you in shortly\nSorry, but you were denied access to the meeting."));

    [Theory]
    [InlineData("The meeting has ended")]
    [InlineData("This meeting ended")]
    [InlineData("You left the meeting")]
    [InlineData("You've left the call")]
    [InlineData("Someone removed you from the meeting")]
    [InlineData("Die Besprechung wurde beendet")]
    [InlineData("Sie wurden aus der Besprechung entfernt")]
    public void IsMeetingEndedScreen_Matches(string text)
        => Assert.True(TeamsPageText.IsMeetingEndedScreen(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Reconnecting...")]
    [InlineData("Meeting chat\nPeople\nLeave")]
    [InlineData("Call ended 12:04")]
    [InlineData("Alex hat die Besprechung verlassen")]
    public void IsMeetingEndedScreen_RejectsInCallText(string? text)
        => Assert.False(TeamsPageText.IsMeetingEndedScreen(text));
}
