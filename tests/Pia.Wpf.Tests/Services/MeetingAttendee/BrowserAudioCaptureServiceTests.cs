using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Pia.Services.MeetingAttendee;
using Xunit;

namespace Pia.Tests.Services.MeetingAttendee;

public sealed class BrowserAudioCaptureServiceTests
{
    private static readonly byte[] OneChunk = new byte[4096 * sizeof(float)];

    [Fact]
    public async Task Start_ReceivingAudio_ArmsTheStallWatchdogUntilStopped()
    {
        var session = Substitute.For<IMeetingSession>();
        session.StartAudioCaptureAsync(Arg.Any<Action<int, int>>(), Arg.Any<Action<byte[]>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                ci.Arg<Action<int, int>>()(48_000, 1);
                ci.Arg<Action<byte[]>>()(OneChunk);
                return Task.CompletedTask;
            });
        var capture = new BrowserAudioCaptureService(session, NullLogger<BrowserAudioCaptureService>.Instance);

        await capture.StartAsync(TestContext.Current.CancellationToken);
        Assert.True(capture.HasStallWatchdog);

        await capture.StopAsync(TestContext.Current.CancellationToken);
        Assert.False(capture.HasStallWatchdog);
    }

    [Fact]
    public async Task FormatAnnouncedAgainAtANewRate_ResamplesFromTheNewRate()
    {
        var session = Substitute.For<IMeetingSession>();
        Action<int, int>? onFormat = null;
        Action<byte[]>? onPcm = null;
        session.StartAudioCaptureAsync(Arg.Any<Action<int, int>>(), Arg.Any<Action<byte[]>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                onFormat = ci.Arg<Action<int, int>>();
                onPcm = ci.Arg<Action<byte[]>>();
                onFormat(16_000, 1);
                onPcm(new byte[1_600 * sizeof(float)]);
                return Task.CompletedTask;
            });
        var capture = new BrowserAudioCaptureService(session, NullLogger<BrowserAudioCaptureService>.Instance);
        await capture.StartAsync(TestContext.Current.CancellationToken);
        var hopsAt16k = Drain(capture);

        onFormat!(48_000, 1);
        onPcm!(new byte[4_800 * sizeof(float)]);
        var hopsAt48k = Drain(capture);

        await capture.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, hopsAt16k);
        Assert.InRange(hopsAt48k, 1, 3);
    }

    [Fact]
    public async Task Stop_LandingRightAfterTheFirstFrame_LeavesNoWatchdogBehind()
    {
        var session = Substitute.For<IMeetingSession>();
        BrowserAudioCaptureService? capture = null;
        session.StartAudioCaptureAsync(Arg.Any<Action<int, int>>(), Arg.Any<Action<byte[]>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                ci.Arg<Action<int, int>>()(48_000, 1);
                ci.Arg<Action<byte[]>>()(OneChunk);
                capture!.StopAsync().GetAwaiter().GetResult();
                return Task.CompletedTask;
            });
        capture = new BrowserAudioCaptureService(session, NullLogger<BrowserAudioCaptureService>.Instance);

        await capture.StartAsync(TestContext.Current.CancellationToken);

        Assert.False(capture.HasStallWatchdog);
        Assert.False(capture.IsRunning);
    }

    private static int Drain(BrowserAudioCaptureService capture)
    {
        var hops = 0;
        while (capture.Reader.TryRead(out _)) hops++;
        return hops;
    }
}
