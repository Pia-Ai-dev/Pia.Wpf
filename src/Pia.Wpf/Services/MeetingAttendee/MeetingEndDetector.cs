namespace Pia.Services.MeetingAttendee;

internal enum MeetingProbe
{
    InCall,
    ControlsMissing,
    EndScreen,
    PageClosed,
    Failed,
}

/// <summary>
/// Turns per-poll probes into an end decision. A re-render, reconnect or reload hides the in-call
/// controls for a few polls, so only a closed page ends at once and an end screen must be seen twice.
/// </summary>
internal sealed class MeetingEndDetector
{
    private const int EndScreensToEnd = 2;

    private readonly int _missesToEnd;
    private int _endScreens;

    public MeetingEndDetector(int missesToEnd)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(missesToEnd, 1);
        _missesToEnd = missesToEnd;
    }

    public int ConsecutiveMisses { get; private set; }

    public MeetingEndSignal? Observe(MeetingProbe probe, string? failureType = null)
    {
        _endScreens = probe == MeetingProbe.EndScreen ? _endScreens + 1 : 0;
        switch (probe)
        {
            case MeetingProbe.InCall:
                ConsecutiveMisses = 0;
                return null;
            case MeetingProbe.PageClosed:
                return new MeetingEndSignal(MeetingEndReason.PageClosed);
            case MeetingProbe.EndScreen when _endScreens >= EndScreensToEnd:
                return new MeetingEndSignal(MeetingEndReason.EndScreenShown);
        }

        ConsecutiveMisses++;
        if (ConsecutiveMisses < _missesToEnd) return null;

        return probe switch
        {
            MeetingProbe.Failed => new MeetingEndSignal(MeetingEndReason.ProbeFailed, failureType),
            MeetingProbe.EndScreen => new MeetingEndSignal(MeetingEndReason.EndScreenShown),
            _ => new MeetingEndSignal(MeetingEndReason.InCallControlsGone),
        };
    }
}
