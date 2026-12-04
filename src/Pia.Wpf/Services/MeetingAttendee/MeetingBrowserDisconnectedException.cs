namespace Pia.Services.Exceptions;

/// <summary>The meeting browser's connection dropped in the lobby; a fresh browser is worth one unattended retry.</summary>
public sealed class MeetingBrowserDisconnectedException : Exception
{
    public MeetingBrowserDisconnectedException(string message)
        : base(message)
    {
    }
}
