namespace Pia.Services.Exceptions;

/// <summary>
/// Thrown when the meeting refused the attendee at the lobby. Not a <see cref="MeetingAdmissionTimeoutException"/>:
/// a refusal is a decision, so an unattended retry would only knock again.
/// </summary>
public sealed class MeetingAdmissionDeniedException : Exception
{
    public MeetingAdmissionDeniedException(string message)
        : base(message)
    {
    }
}
