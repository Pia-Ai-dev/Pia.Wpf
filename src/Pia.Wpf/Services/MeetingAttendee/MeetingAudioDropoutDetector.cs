namespace Pia.Services.MeetingAttendee;

internal enum AudioDropoutKind
{
    None,
    SustainedSilence,
    SilenceEnded,
    FramesStalled,
    FramesResumed,
}

internal readonly record struct AudioDropoutEvent(AudioDropoutKind Kind, TimeSpan Duration, float PeakDb = 0f);

/// <summary>
/// Spots a tapped meeting stream that went quiet after audio had started: silence is counted in audio
/// time from the hops, a stream that stops delivering frames at all only shows on the wall clock.
/// </summary>
internal sealed class MeetingAudioDropoutDetector
{
    internal const float SilenceDbfs = -60f;
    internal static readonly TimeSpan SustainedSilence = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan FrameStall = TimeSpan.FromSeconds(30);

    private readonly object _lock = new();
    private TimeSpan _silent;
    private float _silentPeakDb = float.NegativeInfinity;
    private bool _silenceReported;
    private long? _lastFrameMs;
    private long _stallStartMs;
    private bool _stallReported;

    public AudioDropoutEvent OnHop(float rmsDb, TimeSpan hopDuration, long nowMs)
    {
        lock (_lock)
        {
            _lastFrameMs = nowMs;
            if (_stallReported)
            {
                _stallReported = false;
                return new AudioDropoutEvent(AudioDropoutKind.FramesResumed, TimeSpan.FromMilliseconds(nowMs - _stallStartMs));
            }

            if (rmsDb > SilenceDbfs)
            {
                var ended = _silenceReported
                    ? new AudioDropoutEvent(AudioDropoutKind.SilenceEnded, _silent, _silentPeakDb)
                    : default;
                _silent = TimeSpan.Zero;
                _silentPeakDb = float.NegativeInfinity;
                _silenceReported = false;
                return ended;
            }

            _silent += hopDuration;
            if (rmsDb > _silentPeakDb) _silentPeakDb = rmsDb;
            if (_silenceReported || _silent < SustainedSilence) return default;

            _silenceReported = true;
            return new AudioDropoutEvent(AudioDropoutKind.SustainedSilence, _silent, _silentPeakDb);
        }
    }

    public AudioDropoutEvent CheckStall(long nowMs)
    {
        lock (_lock)
        {
            if (_lastFrameMs is not long last || _stallReported || nowMs - last < FrameStall.TotalMilliseconds)
                return default;

            _stallReported = true;
            _stallStartMs = last;
            return new AudioDropoutEvent(AudioDropoutKind.FramesStalled, TimeSpan.FromMilliseconds(nowMs - last));
        }
    }
}
