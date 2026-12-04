namespace Pia.Services.Exceptions;

/// <summary>A browser failure during the join, stripped of Playwright's text, which can carry the meeting URL.</summary>
public sealed class MeetingJoinException : Exception
{
    public MeetingJoinException(string message)
        : base(message)
    {
    }
}
