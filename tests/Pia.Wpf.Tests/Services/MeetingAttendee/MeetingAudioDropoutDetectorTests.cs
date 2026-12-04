using Pia.Services.MeetingAttendee;
using Xunit;

namespace Pia.Tests.Services.MeetingAttendee;

public sealed class MeetingAudioDropoutDetectorTests
{
    private static readonly TimeSpan Hop = TimeSpan.FromMilliseconds(50);
    private const float Speech = -25f;
    private const float Silence = -90f;

    [Fact]
    public void SustainedSilence_IsReportedOnceWhenItCrossesTheThreshold()
    {
        var monitor = new MeetingAudioDropoutDetector();
        var hops = (int)(MeetingAudioDropoutDetector.SustainedSilence / Hop);
        long now = 0;

        monitor.OnHop(Speech, Hop, now);
        for (var i = 1; i < hops; i++)
            Assert.Equal(AudioDropoutKind.None, monitor.OnHop(Silence, Hop, now += 50).Kind);

        var report = monitor.OnHop(Silence, Hop, now += 50);
        Assert.Equal(AudioDropoutKind.SustainedSilence, report.Kind);
        Assert.Equal(MeetingAudioDropoutDetector.SustainedSilence, report.Duration);
        Assert.Equal(Silence, report.PeakDb);

        Assert.Equal(AudioDropoutKind.None, monitor.OnHop(Silence, Hop, now += 50).Kind);
    }

    [Fact]
    public void SpeechAfterAReportedSilence_ReportsTheSilentDuration()
    {
        var monitor = new MeetingAudioDropoutDetector();
        var hops = (int)(MeetingAudioDropoutDetector.SustainedSilence / Hop) + 20;
        long now = 0;
        for (var i = 0; i < hops; i++) monitor.OnHop(Silence, Hop, now += 50);

        var back = monitor.OnHop(Speech, Hop, now += 50);

        Assert.Equal(AudioDropoutKind.SilenceEnded, back.Kind);
        Assert.Equal(Hop * hops, back.Duration);
    }

    [Fact]
    public void ShortPauses_AreNotReported()
    {
        var monitor = new MeetingAudioDropoutDetector();
        long now = 0;
        for (var round = 0; round < 5; round++)
        {
            for (var i = 0; i < 600; i++)
                Assert.Equal(AudioDropoutKind.None, monitor.OnHop(Silence, Hop, now += 50).Kind);
            Assert.Equal(AudioDropoutKind.None, monitor.OnHop(Speech, Hop, now += 50).Kind);
        }
    }

    [Fact]
    public void AStreamThatStopsDeliveringFrames_IsReportedOnceAndOnResume()
    {
        var monitor = new MeetingAudioDropoutDetector();
        monitor.OnHop(Speech, Hop, 1_000);
        var stall = (long)MeetingAudioDropoutDetector.FrameStall.TotalMilliseconds;

        Assert.Equal(AudioDropoutKind.None, monitor.CheckStall(1_000 + stall - 1).Kind);
        var stalled = monitor.CheckStall(1_000 + stall);
        Assert.Equal(AudioDropoutKind.FramesStalled, stalled.Kind);
        Assert.Equal(AudioDropoutKind.None, monitor.CheckStall(1_000 + stall * 2).Kind);

        var resumed = monitor.OnHop(Speech, Hop, 1_000 + stall * 3);
        Assert.Equal(AudioDropoutKind.FramesResumed, resumed.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(stall * 3), resumed.Duration);
    }

    [Fact]
    public void NoStallIsReportedBeforeTheFirstFrame()
        => Assert.Equal(AudioDropoutKind.None, new MeetingAudioDropoutDetector().CheckStall(long.MaxValue / 2).Kind);
}
