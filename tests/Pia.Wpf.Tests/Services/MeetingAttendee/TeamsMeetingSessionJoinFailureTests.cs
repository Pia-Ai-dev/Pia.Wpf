using Microsoft.Playwright;
using Pia.Services.MeetingAttendee;
using Xunit;

namespace Pia.Tests.Services.MeetingAttendee;

public sealed class TeamsMeetingSessionJoinFailureTests
{
    private const string LauncherUrl =
        "https://teams.microsoft.com/dl/launcher/launcher.html?url=%2F_%23%2Fl%2Fmeetup-join%2F19%3Ameeting_SECRET%40thread.v2";

    [Fact]
    public void ToJoinFailure_OnANavigationTimeout_DropsTheCallLogWithTheUrl()
    {
        AssertSanitized(new TimeoutException(
            $"Timeout 30000ms exceeded.\nCall log:\n  - navigating to \"{LauncherUrl}\", waiting until \"domcontentloaded\""));
    }

    [Fact]
    public void ToJoinFailure_OnANetworkError_DropsTheMessageWithTheUrl()
    {
        AssertSanitized(new PlaywrightException($"net::ERR_NAME_NOT_RESOLVED at {LauncherUrl}"));
    }

    private static void AssertSanitized(Exception failure)
    {
        var sanitized = TeamsMeetingSession.ToJoinFailure(failure);

        Assert.DoesNotContain("SECRET", sanitized.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("teams.microsoft.com", sanitized.ToString(), StringComparison.Ordinal);
        Assert.Null(sanitized.InnerException);
        Assert.Contains(failure.GetType().Name, sanitized.Message, StringComparison.Ordinal);
    }
}
