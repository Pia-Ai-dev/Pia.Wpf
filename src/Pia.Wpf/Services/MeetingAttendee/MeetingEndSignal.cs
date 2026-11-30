namespace Pia.Services.MeetingAttendee;

public enum MeetingEndReason
{
    Cancelled,
    EndScreenShown,
    InCallControlsGone,
    PageClosed,
    ProbeFailed,
}

/// <param name="ProbeExceptionType">Type name only: a Playwright message carries selectors and URLs.</param>
public sealed record MeetingEndSignal(MeetingEndReason Reason, string? ProbeExceptionType = null)
{
    public static MeetingEndSignal Cancelled { get; } = new(MeetingEndReason.Cancelled);
}
