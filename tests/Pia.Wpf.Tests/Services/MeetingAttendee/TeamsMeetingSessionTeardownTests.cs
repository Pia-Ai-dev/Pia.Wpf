using System.Diagnostics;
using System.Net.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using NSubstitute;
using Pia.Services.Exceptions;
using Pia.Services.MeetingAttendee;
using Xunit;

namespace Pia.Tests.Services.MeetingAttendee;

/// <summary>
/// Drives <see cref="TeamsMeetingSession"/>'s leave and teardown against substituted Playwright handles,
/// so no browser is launched.
/// </summary>
public sealed class TeamsMeetingSessionTeardownTests
{
    private const string HangupSelector = "button[id=\"hangup-button\"]";

    [Fact]
    public async Task LeaveAndDispose_RacingOnACancelledJoin_CloseEachHandleOnce()
    {
        var rig = new Rig();
        var contextClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Context.CloseAsync(Arg.Any<BrowserContextCloseOptions?>()).Returns(contextClose.Task);

        var stopwatch = Stopwatch.StartNew();
        var leave = rig.Session.LeaveAsync();
        var dispose = rig.Session.DisposeAsync().AsTask();
        contextClose.SetResult();
        await Task.WhenAll(leave, dispose).WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        stopwatch.Stop();

        await rig.Context.Received(1).CloseAsync(Arg.Any<BrowserContextCloseOptions?>());
        await rig.Browser.Received(1).CloseAsync(Arg.Any<BrowserCloseOptions?>());
        rig.Playwright.Received(1).Dispose();
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Teardown took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task Teardown_RunAgain_DoesNotTouchTheClosedHandles()
    {
        var rig = new Rig();

        await rig.Session.LeaveAsync();
        await rig.Session.DisposeAsync();

        await rig.Context.Received(1).CloseAsync(Arg.Any<BrowserContextCloseOptions?>());
        await rig.Browser.Received(1).CloseAsync(Arg.Any<BrowserCloseOptions?>());
        _ = rig.Page.Received(1).IsClosed;
    }

    [Fact]
    public async Task Leave_InTheLobby_ClicksTheLobbyLeaveControl()
    {
        var rig = new Rig();
        var leave = rig.Visible("button[aria-label=\"Leave\"]");

        await rig.Session.LeaveAsync();

        await leave.Received(1).ClickAsync(Arg.Any<LocatorClickOptions?>());
        await rig.Locator(HangupSelector).DidNotReceive().ClickAsync(Arg.Any<LocatorClickOptions?>());
        await rig.Page.Keyboard.DidNotReceive().PressAsync(Arg.Any<string>(), Arg.Any<KeyboardPressOptions?>());
    }

    [Fact]
    public async Task Leave_InTheCall_HangsUpAndWaitsForTheControlToGo()
    {
        var rig = new Rig();
        var hangup = rig.Visible(HangupSelector);

        await rig.Session.LeaveAsync();

        await hangup.Received(1).ClickAsync(Arg.Any<LocatorClickOptions?>());
        await hangup.Received(1).WaitForAsync(Arg.Is<LocatorWaitForOptions?>(o => o != null && o.State == WaitForSelectorState.Hidden));
        foreach (var selector in TeamsMeetingSession.LobbyLeaveSelectors)
            await rig.Locator(selector).DidNotReceive().ClickAsync(Arg.Any<LocatorClickOptions?>());
    }

    [Fact]
    public async Task Leave_WithNoControlOnScreen_SendsTheHangupShortcut()
    {
        var rig = new Rig();

        await rig.Session.LeaveAsync();

        await rig.Page.Keyboard.Received(1).PressAsync(Arg.Is("Control+Shift+H"), Arg.Any<KeyboardPressOptions?>());
    }

    [Fact]
    public async Task Leave_OnAClosedPage_SkipsTheLeaveAttemptButStillCloses()
    {
        var rig = new Rig();
        rig.Page.IsClosed.Returns(true);

        await rig.Session.LeaveAsync();

        rig.Page.DidNotReceive().Locator(Arg.Any<string>(), Arg.Any<PageLocatorOptions?>());
        await rig.Context.Received(1).CloseAsync(Arg.Any<BrowserContextCloseOptions?>());
    }

    [Fact]
    public async Task Leave_WhenTheHangupClickThrows_StillClosesTheBrowser()
    {
        var rig = new Rig();
        var hangup = rig.Visible(HangupSelector);
        hangup.ClickAsync(Arg.Any<LocatorClickOptions?>()).Returns(Task.FromException(new PlaywrightException("detached")));

        await rig.Session.LeaveAsync();

        await rig.Browser.Received(1).CloseAsync(Arg.Any<BrowserCloseOptions?>());
    }

    [Fact]
    public async Task Leave_WhenTheHangupClickThrows_FallsBackToTheShortcut()
    {
        var rig = new Rig();
        var hangup = rig.Visible(HangupSelector);
        hangup.ClickAsync(Arg.Any<LocatorClickOptions?>()).Returns(Task.FromException(new TimeoutException("re-rendered")));

        await rig.Session.LeaveAsync();

        await rig.Page.Keyboard.Received(1).PressAsync(Arg.Is("Control+Shift+H"), Arg.Any<KeyboardPressOptions?>());
    }

    [Fact]
    public async Task Leave_WhenTheHangupControlStaysVisible_FallsBackToTheShortcut()
    {
        var rig = new Rig();
        var hangup = rig.Visible(HangupSelector);
        hangup.WaitForAsync(Arg.Any<LocatorWaitForOptions?>()).Returns(Task.FromException(new TimeoutException("still visible")));

        await rig.Session.LeaveAsync();

        await rig.Page.Keyboard.Received(1).PressAsync(Arg.Is("Control+Shift+H"), Arg.Any<KeyboardPressOptions?>());
    }

    [Fact]
    public async Task Leave_WhenTheHangupDidNotTake_SkipsTheLobbyControlsThatCouldMatchIt()
    {
        var rig = new Rig();
        var hangup = rig.Visible(HangupSelector);
        hangup.WaitForAsync(Arg.Any<LocatorWaitForOptions?>()).Returns(Task.FromException(new TimeoutException("still visible")));
        var lobbyLeave = rig.Visible(TeamsMeetingSession.LobbyLeaveSelectors[0]);

        await rig.Session.LeaveAsync();

        await lobbyLeave.DidNotReceive().ClickAsync(Arg.Any<LocatorClickOptions?>());
        await rig.Page.Keyboard.Received(1).PressAsync(Arg.Is("Control+Shift+H"), Arg.Any<KeyboardPressOptions?>());
    }

    [Fact]
    public async Task StartAudioCapture_WhenTheScriptFails_KeepsThePageErrorOutOfTheException()
    {
        var rig = new Rig();
        rig.Page.EvaluateAsync<string?>(Arg.Any<string>(), Arg.Any<object?>())
            .Returns("error:Blocked at https://teams.example/meeting-secret");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rig.Session.StartAudioCaptureAsync((_, _) => { }, _ => { }, TestContext.Current.CancellationToken));

        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
        Assert.Contains("(error)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Leave_OnAHungPage_GivesUpAfterTheBudgetAndStillCloses()
    {
        var rig = new Rig();
        rig.Session.LeaveBudget = TimeSpan.FromMilliseconds(200);
        rig.Locator(HangupSelector).IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>())
            .Returns(new TaskCompletionSource<bool>().Task);

        await rig.Session.LeaveAsync().WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);

        await rig.Browser.Received(1).CloseAsync(Arg.Any<BrowserCloseOptions?>());
    }

    [Fact]
    public async Task Leave_WhenALobbyControlClickThrows_StillSendsTheShortcut()
    {
        var rig = new Rig();
        var lobbyLeave = rig.Visible(TeamsMeetingSession.LobbyLeaveSelectors[0]);
        lobbyLeave.ClickAsync(Arg.Any<LocatorClickOptions?>()).Returns(Task.FromException(new TimeoutException("re-rendered")));

        await rig.Session.LeaveAsync();

        await rig.Page.Keyboard.Received(1).PressAsync(Arg.Is("Control+Shift+H"), Arg.Any<KeyboardPressOptions?>());
    }

    [Fact]
    public async Task Leave_AfterTheBudgetExpired_SendsTheClosingPageNoClick()
    {
        var rig = new Rig();
        rig.Session.LeaveBudget = TimeSpan.FromMilliseconds(200);
        var probe = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hangup = rig.Locator(HangupSelector);
        hangup.IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>()).Returns(probe.Task);

        await rig.Session.LeaveAsync().WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        probe.SetResult(true);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        await hangup.DidNotReceive().ClickAsync(Arg.Any<LocatorClickOptions?>());
        await rig.Page.Keyboard.DidNotReceive().PressAsync(Arg.Any<string>(), Arg.Any<KeyboardPressOptions?>());
    }

    [Fact]
    public async Task WaitForAdmission_WhenTheRendererCrashes_FailsInsteadOfTimingOut()
    {
        var rig = new Rig();
        rig.Locator(HangupSelector).IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>())
            .Returns(Task.FromException<bool>(new PlaywrightException("Target crashed")));

        var waiting = rig.Session.WaitForAdmissionAsync(rig.Page, TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        rig.Page.Crash += Raise.Event<EventHandler<IPage>>(rig.Page, rig.Page);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            waiting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Reload_WhileCaptureIsArmed_ArmsTheTapAgain()
    {
        var rig = new Rig();
        await rig.Session.StartAudioCaptureAsync((_, _) => { }, _ => { }, TestContext.Current.CancellationToken);
        Assert.Equal(1, rig.CaptureStarts());

        rig.Page.DOMContentLoaded += Raise.Event<EventHandler<IPage>>(rig.Page, rig.Page);

        await WaitUntilAsync(() => rig.CaptureStarts() == 2);
    }

    [Fact]
    public async Task Reload_AfterCaptureStopped_LeavesThePageAlone()
    {
        var rig = new Rig();
        await rig.Session.StartAudioCaptureAsync((_, _) => { }, _ => { }, TestContext.Current.CancellationToken);
        await rig.Session.StopAudioCaptureAsync();

        rig.Page.DOMContentLoaded += Raise.Event<EventHandler<IPage>>(rig.Page, rig.Page);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(1, rig.CaptureStarts());
    }

    [Fact]
    public async Task WaitForAdmission_WhenTheWindowIsClosed_FailsAtOnceInsteadOfTimingOut()
    {
        var rig = new Rig();
        rig.Locator(HangupSelector).IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>())
            .Returns(Task.FromException<bool>(new PlaywrightException("Target page, context or browser has been closed")));
        rig.Page.IsClosed.Returns(true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rig.Session.WaitForAdmissionAsync(rig.Page, TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaitForAdmission_WhenTeardownClosedThePage_IsACancellation()
    {
        var rig = new Rig();
        rig.Locator(HangupSelector).IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>())
            .Returns(Task.FromException<bool>(new PlaywrightException("Target page, context or browser has been closed")));
        await rig.Session.LeaveAsync();
        rig.Page.IsClosed.Returns(true);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            rig.Session.WaitForAdmissionAsync(rig.Page, TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaitForAdmission_WhenTheBrowserConnectionIsLost_FailsAtOnceAsDisconnected()
    {
        var rig = new Rig();
        rig.Locator(HangupSelector).IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>())
            .Returns(Task.FromException<bool>(new PlaywrightException("Target page, context or browser has been closed")));
        // A dropped driver connection disconnects the browser but never closes the page.
        rig.Browser.IsConnected.Returns(false);

        await Assert.ThrowsAsync<MeetingBrowserDisconnectedException>(() =>
            rig.Session.WaitForAdmissionAsync(rig.Page, TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaitForAdmission_WhenTheBrowserIsLostByTheDeadline_ReportsTheLossNotATimeout()
    {
        var rig = new Rig();
        rig.Session.AdmissionTimeout = TimeSpan.Zero;
        rig.Browser.IsConnected.Returns(false);

        await Assert.ThrowsAsync<MeetingBrowserDisconnectedException>(() =>
            rig.Session.WaitForAdmissionAsync(rig.Page, TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaitForAdmission_WhenTeardownDisconnectedTheBrowser_IsACancellation()
    {
        var rig = new Rig();
        rig.Session.LeaveBudget = TimeSpan.FromMilliseconds(100);
        var probe = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Locator(HangupSelector).IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>()).Returns(probe.Task);
        // Closing the browser disconnects it and fails the admission probe still waiting on it.
        var connected = true;
        rig.Browser.IsConnected.Returns(_ => Volatile.Read(ref connected));
        rig.Browser.CloseAsync(Arg.Any<BrowserCloseOptions?>()).Returns(_ =>
        {
            Volatile.Write(ref connected, false);
            probe.TrySetException(new PlaywrightException("Target page, context or browser has been closed"));
            return Task.CompletedTask;
        });

        var waiting = rig.Session.WaitForAdmissionAsync(rig.Page, TestContext.Current.CancellationToken);
        await rig.Session.LeaveAsync().WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            waiting.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaitForEnd_WithAProbeThatNeverAnswers_StillEndsWhenCancelled()
    {
        var rig = new Rig();
        rig.Locator(HangupSelector).IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>())
            .Returns(new TaskCompletionSource<bool>().Task);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));

        var end = await rig.Session.WaitForEndAsync(cts.Token)
            .WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);

        Assert.Equal(MeetingEndReason.Cancelled, end.Reason);
    }

    [Fact]
    public async Task WaitForEnd_OnAClosedPage_ReportsPageClosedAtOnce()
    {
        var rig = new Rig();
        rig.Page.IsClosed.Returns(true);

        var end = await rig.Session.WaitForEndAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(MeetingEndReason.PageClosed, end.Reason);
    }

    [Fact]
    public async Task WaitForEnd_OnTheMeetingEndedScreen_ReportsItOnTheSecondPoll()
    {
        var rig = new Rig();
        rig.Page.EvaluateAsync<string?>(Arg.Any<string>(), Arg.Any<object?>()).Returns("The meeting has ended");

        var end = await rig.Session.WaitForEndAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);

        Assert.Equal(MeetingEndReason.EndScreenShown, end.Reason);
    }

    [Fact]
    public async Task WaitForEnd_WhenControlsBlinkOut_KeepsWaitingUntilCancelled()
    {
        var rig = new Rig();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(3));

        var end = await rig.Session.WaitForEndAsync(cts.Token);

        Assert.Equal(MeetingEndReason.Cancelled, end.Reason);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition not met within 3s.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private sealed class Rig
    {
        private readonly Dictionary<string, ILocator> _locators = new(StringComparer.Ordinal);

        public IPlaywright Playwright { get; } = Substitute.For<IPlaywright>();
        public IBrowser Browser { get; } = Substitute.For<IBrowser>();
        public IBrowserContext Context { get; } = Substitute.For<IBrowserContext>();
        public IPage Page { get; } = Substitute.For<IPage>();
        public TeamsMeetingSession Session { get; }

        public Rig()
        {
            Context.CloseAsync(Arg.Any<BrowserContextCloseOptions?>()).Returns(Task.CompletedTask);
            Browser.CloseAsync(Arg.Any<BrowserCloseOptions?>()).Returns(Task.CompletedTask);
            Browser.IsConnected.Returns(true);
            Page.IsClosed.Returns(false);
            Page.EvaluateAsync<string?>(Arg.Any<string>(), Arg.Any<object?>()).Returns(string.Empty);
            Page.Locator(Arg.Any<string>(), Arg.Any<PageLocatorOptions?>())
                .Returns(ci => Locator(ci.ArgAt<string>(0)));

            Session = new TeamsMeetingSession(
                new BrowserLaunchSpec(@"C:\fake\chrome.exe", null, ShowWindow: false),
                Substitute.For<IHttpClientFactory>(),
                NullLogger<TeamsMeetingSession>.Instance);
            Session.AttachBrowserForTests(Playwright, Browser, Context, Page);
        }

        public ILocator Locator(string selector)
        {
            lock (_locators)
            {
                if (_locators.TryGetValue(selector, out var existing)) return existing;

                var locator = Substitute.For<ILocator>();
                locator.First.Returns(locator);
                locator.IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>()).Returns(false);
                locator.ClickAsync(Arg.Any<LocatorClickOptions?>()).Returns(Task.CompletedTask);
                locator.WaitForAsync(Arg.Any<LocatorWaitForOptions?>()).Returns(Task.CompletedTask);
                _locators[selector] = locator;
                return locator;
            }
        }

        public int CaptureStarts() => Page.ReceivedCalls().Count(c =>
            c.GetMethodInfo().Name == nameof(IPage.EvaluateAsync)
            && c.GetArguments()[0] is string script
            && script.Contains("__piaCaptureStarted = true", StringComparison.Ordinal));

        public ILocator Visible(string selector)
        {
            var locator = Locator(selector);
            locator.IsVisibleAsync(Arg.Any<LocatorIsVisibleOptions?>()).Returns(true);
            return locator;
        }
    }
}
