using Pia.Services.MeetingAttendee;
using Xunit;

namespace Pia.Tests.Services.MeetingAttendee;

public sealed class MeetingEndDetectorTests
{
    [Fact]
    public void ControlsMissing_EndsOnlyAfterTheConfiguredRun()
    {
        var detector = new MeetingEndDetector(3);

        Assert.Null(detector.Observe(MeetingProbe.ControlsMissing));
        Assert.Null(detector.Observe(MeetingProbe.ControlsMissing));
        var end = detector.Observe(MeetingProbe.ControlsMissing);

        Assert.Equal(new MeetingEndSignal(MeetingEndReason.InCallControlsGone), end);
    }

    [Fact]
    public void InCall_ResetsTheRun()
    {
        // A Teams re-render or reload hides the controls for a few polls; the call is not over.
        var detector = new MeetingEndDetector(3);

        detector.Observe(MeetingProbe.ControlsMissing);
        detector.Observe(MeetingProbe.Failed, "PlaywrightException");
        Assert.Null(detector.Observe(MeetingProbe.InCall));
        Assert.Equal(0, detector.ConsecutiveMisses);

        Assert.Null(detector.Observe(MeetingProbe.ControlsMissing));
        Assert.Null(detector.Observe(MeetingProbe.ControlsMissing));
    }

    [Fact]
    public void FailedProbes_CountTowardTheRun_AndReportTheExceptionType()
    {
        var detector = new MeetingEndDetector(2);

        Assert.Null(detector.Observe(MeetingProbe.Failed, "PlaywrightException"));
        var end = detector.Observe(MeetingProbe.Failed, "TimeoutException");

        Assert.Equal(new MeetingEndSignal(MeetingEndReason.ProbeFailed, "TimeoutException"), end);
    }

    [Fact]
    public void MixedRun_ReportsTheLastProbe()
    {
        var detector = new MeetingEndDetector(2);

        detector.Observe(MeetingProbe.Failed, "PlaywrightException");
        var end = detector.Observe(MeetingProbe.ControlsMissing);

        Assert.Equal(MeetingEndReason.InCallControlsGone, end!.Reason);
    }

    [Fact]
    public void EndScreen_EndsOnTheSecondSightingInARow()
    {
        var detector = new MeetingEndDetector(10);

        Assert.Null(detector.Observe(MeetingProbe.EndScreen));
        Assert.Equal(MeetingEndReason.EndScreenShown, detector.Observe(MeetingProbe.EndScreen)!.Reason);
    }

    [Fact]
    public void EndScreen_SeenOnceBetweenInCallProbes_DoesNotEnd()
    {
        var detector = new MeetingEndDetector(10);

        Assert.Null(detector.Observe(MeetingProbe.EndScreen));
        Assert.Null(detector.Observe(MeetingProbe.InCall));
        Assert.Null(detector.Observe(MeetingProbe.EndScreen));
        Assert.Null(detector.Observe(MeetingProbe.ControlsMissing));
        Assert.Null(detector.Observe(MeetingProbe.EndScreen));
    }

    [Fact]
    public void ClosedPage_EndsAtOnce()
        => Assert.Equal(MeetingEndReason.PageClosed, new MeetingEndDetector(10).Observe(MeetingProbe.PageClosed)!.Reason);

    [Fact]
    public void ZeroMisses_IsRejected()
        => Assert.Throws<ArgumentOutOfRangeException>(() => new MeetingEndDetector(0));
}
