using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Pia.Logging;
using Pia.Services.Exceptions;

namespace Pia.Services.MeetingAttendee;

/// <summary>
/// Joins a Microsoft Teams meeting through an automated Chromium browser (Microsoft.Playwright) and
/// keeps the session alive for the meeting's duration so its audio can be captured by the live
/// transcription pipeline.
///
/// The browser is launched <b>headed but positioned far off-screen</b>: a headed browser gives a
/// real audio render session (the whole reason the attendee can hear the meeting), while the
/// off-screen window position keeps it invisible. The bot joins <b>muted</b> — microphone and
/// camera permissions are simply not granted (Playwright denies by default, with no hanging OS
/// prompt). At the Chromium level audio <b>output</b> is left untouched (we never pass
/// <c>--mute-audio</c> or a fake playback device), so the meeting still renders and can be captured.
///
/// <para>The meeting must not be audible on the device — otherwise the user attending the same call
/// on the same machine gets an echo — and that holds for the on-screen window too. Silence is achieved
/// <i>in-page</i> (not by muting Chromium, which would also kill capture): an init script wraps
/// <c>RTCPeerConnection</c> to collect the inbound audio tracks, and <see cref="StartAudioCaptureAsync"/>
/// taps them through Web Audio while muting the page's media elements. See those members and
/// <c>BrowserAudioCaptureService</c>.</para>
///
/// The join flow is ported from the Node/Playwright blueprint
/// (<c>microsoft-teams-meeting-bot/.../join-procedure.ts</c>): resolve the launcher URL, go to it,
/// "Continue on this browser", type the name, "Join now", wait through the lobby until admitted.
///
/// <para>The live join, lobby and leave flows and the off-screen audio rendering need a real Teams
/// meeting; the unit tests cover only what runs without one.</para>
/// </summary>
public sealed class TeamsMeetingSession : IMeetingSession
{
    /// <summary>
    /// Name of the dedicated <see cref="HttpClient"/> used to resolve the Teams meeting-URL redirect.
    /// The meeting URL is sensitive (it embeds the meeting context / launch params and effectively
    /// grants join access). The URL is kept out of support-attachable logs by the app-wide
    /// <c>SafeUrl</c> sanitisation in <c>HttpLoggingHandler</c>: in Release builds every URL is
    /// reduced to <c>{scheme}://host-NNN</c> (host-only, path and query stripped), so the meeting
    /// join-secret never reaches logs at any level. In Debug builds the full URL appears in
    /// Debug-level output only, which is not included in support attachments.
    /// </summary>
    public const string MeetingRedirectHttpClientName = "meeting-redirect";

    /// <summary>
    /// Teams picks the prejoin language server-side from Accept-Language — the join is anonymous, so
    /// there is no profile to read — and forcing it keeps one DOM for every OS locale.
    /// </summary>
    private const string BrowserLocale = "en-US";

    /// <summary>
    /// Mirror of the Playwright driver's own disabledFeatures, in its order. Chromium keeps only the
    /// last <c>--disable-features</c>, so ours has to re-state Playwright's or its hardening — Cast
    /// and DIAL device discovery among it — silently comes back on.
    /// </summary>
    internal static readonly string[] PlaywrightDisabledFeatures =
    [
        "AvoidUnnecessaryBeforeUnloadCheckSync",
        "BoundaryEventDispatchTracksNodeRemoval",
        "DestroyProfileOnBrowserClose",
        "DialMediaRouteProvider",
        "GlobalMediaControls",
        "HttpsUpgrades",
        "LensOverlay",
        "MediaRouter",
        "PaintHolding",
        "ThirdPartyStoragePartitioning",
        "BlockOriginHeaderModificationOnRedirect",
        "Translate",
        "AutoDeElevate",
        "OptimizationHints",
        "msForceBrowserSignIn",
        "msEdgeUpdateLaunchServicesPreferredVersion",
    ];

    /// <summary>Pia's own additions on top of <see cref="PlaywrightDisabledFeatures"/>.</summary>
    internal static readonly string[] PiaDisabledFeatures =
    [
        // The window is parked off-screen, which computes as occluded and throttles the very renderer
        // whose audio we capture.
        "CalculateNativeWinOcclusion",
        // Chromium's mDNS candidate obfuscation binds UDP 5353 on every interface, which asks a
        // non-admin user for Windows Firewall access mid-join. Local IPs in the SDP are no loss here:
        // the join is anonymous and the SDP never leaves the meeting.
        "WebRtcHideLocalIpsWithMdns",
    ];

    // ---- Centralized selectors / page text (ported from join-procedure.ts) ------------------
    private const string ContinueOnWebSelector = "button[data-tid=\"joinOnWeb\"]";
    private const string HangupButtonSelector = "button[id=\"hangup-button\"]";

    /// <summary>
    /// The lobby's own way out, tried in order: leaving by closing the browser keeps a ghost participant
    /// in the meeting for minutes. The text forms rely on <see cref="BrowserLocale"/>.
    /// </summary>
    internal static readonly string[] LobbyLeaveSelectors =
    [
        "button[data-tid=\"call-hangup\"]",
        "button[aria-label=\"Leave\"]",
        "button[aria-label=\"Cancel\"]",
        "button:has-text(\"Leave\")",
        "button:has-text(\"Cancel\")",
    ];

    /// <summary>Teams' own hang-up shortcut, the last try when no leave control is on screen.</summary>
    private const string HangupShortcut = "Control+Shift+H";

    /// <summary>
    /// Prejoin name box, tried in this order. The placeholder is a localized string and only matches
    /// under <see cref="BrowserLocale"/>, so the attribute forms lead.
    /// </summary>
    internal static readonly string[] NameInputSelectors =
    [
        "input[data-tid=\"prejoin-display-name-input\"]",
        "#prejoin-display-name-input",
        "input[placeholder=\"Type your name\"]",
    ];

    /// <summary>Prejoin join button, tried in this order. See <see cref="NameInputSelectors"/>.</summary>
    internal static readonly string[] JoinNowSelectors =
    [
        "button[data-tid=\"prejoin-join-button\"]",
        "#prejoin-join-button",
        "button:has-text(\"Join now\")",
    ];

    /// <summary>Reads back the locale Teams actually served, so a failed override is visible in the log.</summary>
    private const string LocaleProbeScript = """
        () => { try {
          return JSON.parse(decodeURIComponent(document.head?.getAttribute('data-config') || '')).localeCode || '';
        } catch { return ''; } }
        """;

    /// <summary>Prejoin markup, dumped once (DEBUG) when only a text selector matched, to pin the real ids.</summary>
    private const string PrejoinDomScript = """
        () => {
          const el = document.querySelector('[data-tid="prejoin-dialog"], [class*="prejoin" i]') || document.body;
          return el ? el.outerHTML : '';
        }
        """;
    /// <summary>
    /// Reads the prejoin name box's own validation verdict: Teams sets <c>aria-invalid</c> and points
    /// <c>aria-describedby</c> at the message. Empty string = accepted.
    /// </summary>
    private const string NameRejectionScript = """
        (el) => {
          if (el.getAttribute('aria-invalid') !== 'true') return '';
          const id = el.getAttribute('aria-describedby');
          const msg = id ? document.getElementById(id) : null;
          const text = msg && msg.innerText ? msg.innerText.trim() : '';
          return text || 'no reason given';
        }
        """;

    /// <summary>Fluent UI (Northstar) modal backdrop that can layer over the prejoin screen.</summary>
    private const string DialogOverlaySelector = ".ui-dialog__overlay";
    /// <summary>
    /// Button inside the "Are you sure you don't want audio or video?" (get-user-media) modal the Teams
    /// web prejoin shows when the bot grants no mic/camera permission. Clicking it dismisses the modal
    /// and lets the join proceed. Verified against the live DOM (2026-06-26): the modal does NOT close on
    /// Escape, which is why the prior Escape-only dismissal left the <see cref="DialogOverlaySelector"/>
    /// scrim intercepting the "Join now" click. <c>data-focus-target</c> is stable across the localized
    /// button label.
    /// </summary>
    private const string GumContinueSelector = "button[data-focus-target=\"gum-continue\"]";

    // ---- Roster (participant list) ----------------------------------------------------------------
    /// <summary>
    /// Toggle that opens the "People" roster panel. The aria-label entries are localized and only match
    /// under <see cref="BrowserLocale"/>; a comma list resolves in DOM order, not in the order written.
    /// </summary>
    private const string RosterButtonSelector =
        "#roster-button, button[data-tid=\"roster-button\"], " +
        "button[aria-label*=\"People\" i], button[aria-label*=\"participant\" i]";
    /// <summary>
    /// Selector matching a single roster row; used only to detect that the panel is populated. The
    /// verified person-row marker is <c>[data-tid^="attendeesInMeeting-..."]</c>; <c>[role="treeitem"]</c>
    /// is kept as a looser fallback (it also matches the "In this meeting (N)" section-header row, so it
    /// is used only for the populated-check, never for name extraction).
    /// </summary>
    private const string RosterItemSelector = "[data-tid^=\"attendeesInMeeting-\"], [role=\"treeitem\"]";

    /// <summary>
    /// In-page extractor for the visible roster names. Tries a few row selectors in priority order and,
    /// per row, prefers an explicit title node, then the row's aria-label, then its text — taking the
    /// first line so trailing status text ("Muted", role) is dropped. Returns a (possibly empty) string
    /// array. Kept resilient to selector drift because the live DOM cannot be observed here.
    /// </summary>
    private const string RosterNamesScript = """
        () => {
          // Verified against the live Teams web roster (2026-06-26): each person row in the People panel
          // is a [data-tid="attendeesInMeeting-<display name>"] element whose aria-label is
          // "<name>, <role?>, <mute state>", so the name is the first comma-separated segment. The older
          // roster-list-item / roster-list-title / participantStatesText selectors no longer exist.
          let rows = Array.from(document.querySelectorAll('[data-tid^="attendeesInMeeting-"]'));
          // Fallback when the panel is not open: the on-stage video tiles carry the display name as the
          // data-tid of a node inside a [role="menuitem"]; filter out the non-name helper tids.
          if (!rows.length) {
            rows = Array.from(document.querySelectorAll('[role="menuitem"] [data-tid]'))
              .filter(e => {
                const t = e.getAttribute('data-tid') || '';
                return t && !/^(participant-avatar|voice-level|ai-interpreter)/.test(t);
              });
          }
          const names = [];
          for (const r of rows) {
            let name = '';
            const aria = r.getAttribute('aria-label');
            if (aria) name = aria.split(',')[0].trim();
            if (!name) name = (r.getAttribute('data-tid') || '').replace(/^attendeesInMeeting-/, '').trim();
            if (name) names.push(name);
          }
          return names;
        }
        """;

    /// <summary>In-page capture of the roster region's markup, logged once (DEBUG) to refine the selectors.</summary>
    private const string RosterDomScript = """
        () => {
          const panel = document.querySelector('[data-tid^="calling-roster"], [role="tree"], [data-tid="roster-list"]');
          return panel ? panel.outerHTML : (document.body ? document.body.innerHTML.slice(0, 4000) : '');
        }
        """;

    // ---- Silent in-browser audio capture ---------------------------------------------------------
    /// <summary>Name of the Playwright function the page calls to ship PCM/format to the host.</summary>
    private const string AudioBindingName = "__piaAudioSink";

    /// <summary>
    /// Init script (added to the context BEFORE the first navigation) that wraps
    /// <c>RTCPeerConnection</c> so every inbound (remote) audio track is collected into
    /// <c>window.__piaRemoteTracks</c> as Teams negotiates the call. It must run before Teams creates
    /// its peer connection, hence the init script. It does NOT mute anything and does NOT start capture
    /// — muting is deferred to <see cref="AudioCaptureStartScript"/> so a failed/degraded capture never
    /// leaves the meeting silent.
    /// </summary>
    private const string AudioHookInitScript = """
        (() => {
          if (window.__piaAudioHooked) return;
          window.__piaAudioHooked = true;
          const remoteTracks = new Set();
          window.__piaRemoteTracks = remoteTracks;
          const OrigPC = window.RTCPeerConnection;
          if (!OrigPC) return;
          const Wrapped = function (...args) {
            const pc = new OrigPC(...args);
            try {
              pc.addEventListener('track', (e) => {
                try {
                  const tr = e && e.track;
                  if (tr && tr.kind === 'audio') {
                    remoteTracks.add(tr);
                    tr.addEventListener('ended', () => { try { remoteTracks.delete(tr); } catch (_) {} });
                    if (typeof window.__piaConnectTrack === 'function') window.__piaConnectTrack(tr);
                  }
                } catch (_) {}
              });
            } catch (_) {}
            return pc;
          };
          Wrapped.prototype = OrigPC.prototype;
          try { Object.setPrototypeOf(Wrapped, OrigPC); } catch (_) {}
          try { window.RTCPeerConnection = Wrapped; } catch (_) {}
          try { window.webkitRTCPeerConnection = Wrapped; } catch (_) {}
        })();
        """;

    /// <summary>
    /// Started post-admission once the PCM binding exists. Builds a Web Audio graph that taps every
    /// collected remote track and a <c>ScriptProcessorNode → gain(0) → destination</c> chain — the
    /// gain-0 sink makes the graph pump (so <c>onaudioprocess</c> fires and we get PCM) while emitting
    /// silence. <c>ScriptProcessorNode</c> is used over <c>AudioWorklet</c> deliberately: it needs no
    /// blob/module URL, so Teams' CSP can't block it. Each remote track is also attached to a muted
    /// <c>&lt;audio&gt;</c> element — the known Chrome quirk (crbug 121673) is that a remote WebRTC
    /// track only feeds Web Audio if it is ALSO sunk to a media element; a muted element satisfies that
    /// without reaching the speakers. Speaker muting (sweep + observer + play hook) is armed only on the
    /// FIRST captured track, so a meeting with no remote audio (capture impossible) is never muted.
    /// Returns a short status string for host-side logging.
    /// </summary>
    private const string AudioCaptureStartScript = """
        () => {
          try {
            if (window.__piaCaptureStarted) return 'already';
            const post = window.__piaAudioSink;
            if (typeof post !== 'function') return 'no-binding';
            window.__piaCaptureStarted = true;

            const ctx = new (window.AudioContext || window.webkitAudioContext)();
            window.__piaCtx = ctx;
            try { if (ctx.resume) ctx.resume(); } catch (_) {}
            const inputGain = ctx.createGain(); inputGain.gain.value = 1;
            const proc = ctx.createScriptProcessor(4096, 1, 1);
            const silent = ctx.createGain(); silent.gain.value = 0;
            let pumping = false;

            proc.onaudioprocess = (ev) => {
              try {
                const ch = ev.inputBuffer.getChannelData(0);
                const f32 = new Float32Array(ch);
                const bytes = new Uint8Array(f32.buffer);
                let bin = ''; const CH = 0x8000;
                for (let i = 0; i < bytes.length; i += CH) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + CH));
                post(window.btoa(bin));
              } catch (_) {}
            };

            const muteEl = (el) => { try { el.muted = true; el.volume = 0; } catch (_) {} };
            const sweep = () => { try { document.querySelectorAll('audio,video').forEach(muteEl); } catch (_) {} };
            window.__piaMuteState = { interval: 0, observer: null, origPlay: null };
            const beginMuting = () => {
              if (window.__piaMuteState.interval) return;
              sweep();
              try {
                const mo = new MutationObserver(() => sweep());
                mo.observe(document.documentElement, { subtree: true, childList: true });
                window.__piaMuteState.observer = mo;
              } catch (_) {}
              try {
                const proto = HTMLMediaElement.prototype;
                window.__piaMuteState.origPlay = proto.play;
                proto.play = function (...a) { muteEl(this); return window.__piaMuteState.origPlay.apply(this, a); };
              } catch (_) {}
              try { window.__piaMuteState.interval = window.setInterval(sweep, 1000); } catch (_) {}
            };

            const connected = new WeakSet();
            window.__piaConnectTrack = (tr) => {
              try {
                if (!tr || connected.has(tr)) return;
                connected.add(tr);
                const ms = new MediaStream([tr]);
                const a = document.createElement('audio'); a.muted = true; a.volume = 0; a.srcObject = ms;
                try { const p = a.play(); if (p && p.catch) p.catch(() => {}); } catch (_) {}
                (window.__piaSinks = window.__piaSinks || []).push(a);
                ctx.createMediaStreamSource(ms).connect(inputGain);
                if (!pumping) {
                  pumping = true;
                  inputGain.connect(proc); proc.connect(silent); silent.connect(ctx.destination);
                  try { if (ctx.resume) ctx.resume(); } catch (_) {}
                  beginMuting();
                }
              } catch (_) {}
            };

            post('f:' + Math.round(ctx.sampleRate) + ':1');
            Array.from(remoteTracks_()).forEach(window.__piaConnectTrack);
            function remoteTracks_() { return window.__piaRemoteTracks || []; }
            return 'started:' + (window.__piaRemoteTracks ? window.__piaRemoteTracks.size : 0);
          } catch (e) { return 'error:' + (e && e.message ? e.message : String(e)); }
        }
        """;

    /// <summary>Tears the in-page tap down and unmutes the page's media elements. Best-effort.</summary>
    private const string AudioCaptureStopScript = """
        () => {
          try {
            const st = window.__piaMuteState;
            if (st) {
              try { if (st.interval) window.clearInterval(st.interval); } catch (_) {}
              try { if (st.observer) st.observer.disconnect(); } catch (_) {}
              try { if (st.origPlay) HTMLMediaElement.prototype.play = st.origPlay; } catch (_) {}
            }
            try { document.querySelectorAll('audio,video').forEach((el) => { try { el.muted = false; el.volume = 1; } catch (_) {} }); } catch (_) {}
            try { (window.__piaSinks || []).forEach((a) => { try { a.srcObject = null; } catch (_) {} }); } catch (_) {}
            window.__piaSinks = [];
            try { if (window.__piaCtx && window.__piaCtx.close) window.__piaCtx.close(); } catch (_) {}
            window.__piaCtx = null;
            window.__piaCaptureStarted = false;
            window.__piaConnectTrack = null;
            return 'stopped';
          } catch (e) { return 'error:' + (e && e.message ? e.message : String(e)); }
        }
        """;

    // ---- Timeouts (ms) ----------------------------------------------------------------------
    private const float ContinueOnWebTimeoutMs = 30_000;
    private const float NameInputTimeoutMs = 15_000;
    /// <summary>How long the name box may still read "invalid" after filling before we believe it.</summary>
    private const int NameValidationTimeoutMs = 2_000;
    private const float JoinNowWaitTimeoutMs = 30_000;
    /// <summary>Pause between candidate-selector rounds in <see cref="WaitForFirstAsync"/>.</summary>
    private const int SelectorRetryDelayMs = 250;
    /// <summary>Poll cadence while waiting in the lobby / waiting for the meeting to end.</summary>
    private const int PollIntervalMs = 2_000;
    /// <summary>Bound on the short clicks and reads made while probing the page.</summary>
    private const float ProbeTimeoutMs = 1_000;
    /// <summary>
    /// How long the in-call controls may stay missing before the meeting counts as ended: a Teams
    /// re-render, reconnect or reload hides them for a while.
    /// </summary>
    private static readonly TimeSpan EndGracePeriod = TimeSpan.FromSeconds(20);
    private const float LeaveClickTimeoutMs = 3_000;
    /// <summary>How long a teardown waits for an in-flight page read before leaving without the gate.</summary>
    private static readonly TimeSpan TeardownPageGateWait = TimeSpan.FromSeconds(2);
    /// <summary>Timeout for the real "Join now" click before falling back to a synthetic click.</summary>
    private const float JoinNowClickTimeoutMs = 10_000;
    /// <summary>How long we wait for a dismissed prejoin dialog overlay to detach.</summary>
    private const float DialogDismissTimeoutMs = 2_000;
    /// <summary>How long we wait for the roster panel to populate after clicking the People button.</summary>
    private const float RosterOpenTimeoutMs = 5_000;
    /// <summary>
    /// How long we wait for the hangup control to detach after clicking it, confirming the call is
    /// actually tearing down before we close the browser (so leaving never depends on an RTC timeout).
    /// </summary>
    private const float LeaveConfirmTimeoutMs = 5_000;
    /// <summary>Per-step budget for closing the Playwright context/browser before killing the process tree.</summary>
    private const int BrowserCloseTimeoutMs = 5_000;

    private readonly ILogger<TeamsMeetingSession> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly BrowserLaunchSpec _launchSpec;

    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;

    private int? _browserProcessId;
    private DateTime? _browserProcessStart;
    private bool _enteredLobbyRaised;
    private bool _rosterDomLogged;
    private bool _prejoinDomLogged;
    private bool _audioBindingExposed;
    private volatile bool _captureArmed;
    private bool _reloadHookAttached;

    /// <summary>Caps the leave attempt, so a hung page cannot hold up closing the browser.</summary>
    internal TimeSpan LeaveBudget { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long, in total, we wait to be admitted after clicking "Join now".</summary>
    internal TimeSpan AdmissionTimeout { get; set; } = TimeSpan.FromSeconds(120);

    // Serializes all page access that can run concurrently once the meeting is live: WaitForEndAsync's
    // 2 s hangup poll (on the orchestrator's watch loop), the teardown's leave attempt, and
    // GetAttendeeNamesAsync (on the orchestrator's roster-snapshot loop). Playwright forbids concurrent
    // operations on one IPage, so without this the roster poll would intermittently collide with the
    // hangup poll. Acquired per individual page op and released before any Task.Delay, so the long-lived
    // poll never starves the roster read. Not disposed: its AvailableWaitHandle is never accessed, so it
    // allocates no unmanaged handle, and skipping Dispose sidesteps a teardown race with an in-flight read.
    private readonly SemaphoreSlim _pageGate = new(1, 1);

    // LeaveAsync and DisposeAsync both arrive on a cancelled join. Each run tears down whatever is open
    // at that moment, so a browser assigned after one run is still closed by the next.
    private readonly SemaphoreSlim _teardownGate = new(1, 1);
    private volatile bool _teardownRequested;

    public event EventHandler? EnteredLobby;

    public TeamsMeetingSession(
        BrowserLaunchSpec launchSpec,
        IHttpClientFactory httpClientFactory,
        ILogger<TeamsMeetingSession> logger)
    {
        _launchSpec = launchSpec ?? throw new ArgumentNullException(nameof(launchSpec));
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _logger = logger;
    }

    public async Task JoinAsync(string meetingUrl, string displayName, CancellationToken cancellationToken = default)
    {
        try
        {
            await JoinCoreAsync(meetingUrl, displayName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            _logger.SensitiveDebug("Teams meeting join failed in the browser: {Detail}", ex.ToString());
            throw ToJoinFailure(ex);
        }
    }

    // Playwright's message and call log can name the launcher URL, which lets anyone join the meeting.
    internal static MeetingJoinException ToJoinFailure(Exception ex)
        => new($"Joining the Teams meeting failed in the browser ({ex.GetType().Name}).");

    private async Task JoinCoreAsync(string meetingUrl, string displayName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(meetingUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        if (_browser is not null)
            throw new InvalidOperationException("This session has already joined a meeting.");

        cancellationToken.ThrowIfCancellationRequested();

        // Resolve the launcher URL (follow the meeting-URL redirect) BEFORE handing it to Playwright,
        // then apply the pure transform. The redirect-follow is the only network step here; the URL
        // mutation itself is the unit-tested pure function.
        var launcherUrl = await ResolveLauncherUrlAsync(meetingUrl, cancellationToken).ConfigureAwait(false);

        await LaunchBrowserAsync(cancellationToken).ConfigureAwait(false);

        if (_teardownRequested)
        {
            await CloseBrowserAsync().ConfigureAwait(false);
            throw new OperationCanceledException("The meeting session was closed while its browser was launching.");
        }

        await ResolveBrowserProcessAsync().ConfigureAwait(false);

        // Hidden window ⇒ suppress its taskbar button so no orphan button appears. Best-effort: a miss
        // is cosmetic (a visible button), never a join failure. The on-screen window keeps its button.
        if (!_launchSpec.ShowWindow && _browserProcessId is int rootPid)
        {
            try
            {
                await BrowserWindowChrome.SuppressTaskbarButtonAsync(rootPid, _logger, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Suppressing the meeting browser taskbar button failed; continuing");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var page = _page ?? throw new InvalidOperationException("Browser page was not created.");

        // Step 1: open the launcher and continue on the web (rather than the native app).
        _logger.LogDebug("Navigating to Teams launcher URL");
        await page.GotoAsync(launcherUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded })
            .ConfigureAwait(false);

        await LogServedLocaleAsync(page).ConfigureAwait(false);

        await page.WaitForSelectorAsync(
            ContinueOnWebSelector,
            new PageWaitForSelectorOptions { Timeout = ContinueOnWebTimeoutMs }).ConfigureAwait(false);
        await page.ClickAsync(ContinueOnWebSelector).ConfigureAwait(false);
        _logger.LogDebug("Clicked 'Continue on this browser'");

        cancellationToken.ThrowIfCancellationRequested();

        // Step 2: enter the display name and join.
        var (nameInput, nameSelector) = await WaitForFirstAsync(page, NameInputSelectors, NameInputTimeoutMs)
            .ConfigureAwait(false);
        await nameInput.FillAsync(displayName).ConfigureAwait(false);
        await EnsureNameAcceptedAsync(nameInput, displayName).ConfigureAwait(false);

        var (joinNow, joinSelector) = await WaitForFirstAsync(page, JoinNowSelectors, JoinNowWaitTimeoutMs)
            .ConfigureAwait(false);

        await LogPrejoinDomAsync(page, nameSelector, joinSelector).ConfigureAwait(false);

        // The new Teams web prejoin can layer a modal over the screen that swallows the click on
        // "Join now". Best-effort dismiss it, then click — falling back to a synthetic DOM click if
        // an overlay still intercepts the real pointer event.
        await DismissBlockingDialogAsync(page).ConfigureAwait(false);
        await ClickJoinNowAsync(joinNow).ConfigureAwait(false);
        _logger.LogDebug("Clicked 'Join now'; awaiting admission");

        // Step 3: wait for admission. The bot may sit in the lobby ("Someone will let you in
        // shortly") until a host admits it; admission is signalled by the hangup control appearing.
        await WaitForAdmissionAsync(page, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Meeting attendee admitted to the call");
    }

    public async Task<MeetingEndSignal> WaitForEndAsync(CancellationToken cancellationToken = default)
    {
        var page = _page;
        if (page is null) return new MeetingEndSignal(MeetingEndReason.PageClosed);

        var detector = new MeetingEndDetector((int)Math.Ceiling(EndGracePeriod.TotalMilliseconds / PollIntervalMs));
        while (true)
        {
            try
            {
                await _pageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return MeetingEndSignal.Cancelled;
            }

            MeetingEndSignal? end;
            try
            {
                // A hung driver never answers the probe; cancelling must still end the wait.
                var (probe, failureType) = await ProbeInCallAsync(page).WaitAsync(cancellationToken).ConfigureAwait(false);
                end = detector.Observe(probe, failureType);
                if (end is null && probe != MeetingProbe.InCall)
                    _logger.LogDebug("In-call controls missing ({Probe}, {Misses} in a row)", probe, detector.ConsecutiveMisses);
            }
            catch (OperationCanceledException)
            {
                return MeetingEndSignal.Cancelled;
            }
            finally
            {
                _pageGate.Release();
            }

            if (end is not null) return end;

            try
            {
                await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return MeetingEndSignal.Cancelled;
            }
        }
    }

    private static async Task<(MeetingProbe Probe, string? FailureType)> ProbeInCallAsync(IPage page)
    {
        if (page.IsClosed) return (MeetingProbe.PageClosed, null);
        try
        {
            if (await page.Locator(HangupButtonSelector).First.IsVisibleAsync().ConfigureAwait(false))
                return (MeetingProbe.InCall, null);

            var text = await page.EvaluateAsync<string?>(TeamsPageText.ReadScript).ConfigureAwait(false);
            return (TeamsPageText.IsMeetingEndedScreen(text) ? MeetingProbe.EndScreen : MeetingProbe.ControlsMissing, null);
        }
        catch (Exception ex)
        {
            return page.IsClosed ? (MeetingProbe.PageClosed, null) : (MeetingProbe.Failed, ex.GetType().Name);
        }
    }

    public Task LeaveAsync() => CloseBrowserAsync();

    public async Task<IReadOnlyList<string>> GetAttendeeNamesAsync(CancellationToken cancellationToken = default)
    {
        var page = _page;
        if (page is null) return Array.Empty<string>();

        // One page op at a time (see _pageGate): block until the hangup poll / leave probe releases.
        await _pageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureRosterOpenAsync(page).WaitAsync(cancellationToken).ConfigureAwait(false);

            var names = await page.EvaluateAsync<string[]>(RosterNamesScript).WaitAsync(cancellationToken).ConfigureAwait(false);

            // First read only, so the roster selectors can be refined from a real run; names stay Debug-only.
            if (!_rosterDomLogged)
            {
                _rosterDomLogged = true;
                try
                {
                    var dom = await page.EvaluateAsync<string?>(RosterDomScript).WaitAsync(cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(dom))
                        _logger.SensitiveDebug("Meeting roster DOM sample: {RosterDom}", Truncate(dom, 2_000));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Roster DOM sample capture failed");
                }
            }

            if (names is null || names.Length == 0) return Array.Empty<string>();

            // Filter before trimming: the obvious trim-then-filter form yields List<string?>.
            return names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Reading the meeting roster failed; returning no attendees for this snapshot");
            return Array.Empty<string>();
        }
        finally
        {
            _pageGate.Release();
        }
    }

    public async Task StartAudioCaptureAsync(
        Action<int, int> onFormat,
        Action<byte[]> onPcm,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onFormat);
        ArgumentNullException.ThrowIfNull(onPcm);
        var page = _page ?? throw new InvalidOperationException("Browser page was not created.");

        // "f:<rate>:<ch>" announces the format, anything else is base64 Float32 PCM. On the context, so it
        // survives a reload; runs on Playwright's dispatch thread, so it must not block. PCM is never logged.
        if (!_audioBindingExposed && _context is not null)
        {
            await _context.ExposeFunctionAsync<string>(AudioBindingName, msg =>
            {
                try
                {
                    if (string.IsNullOrEmpty(msg)) return;
                    if (msg.StartsWith("f:", StringComparison.Ordinal))
                    {
                        var parts = msg.Split(':');
                        if (parts.Length >= 3
                            && int.TryParse(parts[1], out var rate)
                            && int.TryParse(parts[2], out var channels))
                        {
                            onFormat(rate, channels);
                        }
                        return;
                    }

                    onPcm(Convert.FromBase64String(msg));
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "In-browser audio binding callback failed for one message");
                }
            }).ConfigureAwait(false);
            _audioBindingExposed = true;
        }

        // Armed before the first evaluation, so a reload that lands while it runs is still caught.
        _captureArmed = true;
        if (!_reloadHookAttached)
        {
            page.DOMContentLoaded += OnPageReloaded;
            _reloadHookAttached = true;
        }

        string status;
        try
        {
            await _pageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                status = CaptureStatusCode(await page.EvaluateAsync<string>(AudioCaptureStartScript).ConfigureAwait(false));
            }
            finally
            {
                _pageGate.Release();
            }
        }
        catch
        {
            _captureArmed = false;
            throw;
        }

        _logger.LogInformation("In-browser audio capture armed: {Status}", status);

        // Throwing degrades to the audible loopback. "started:0" is not a failure: tracks can connect late.
        if (!IsCaptureRunning(status))
        {
            _captureArmed = false;
            throw new InvalidOperationException($"In-browser audio capture failed to arm ({status}).");
        }
    }

    // A reload discards the in-page tap and its speaker muting; only the RTC hook returns by itself.
    private void OnPageReloaded(object? sender, IPage page)
    {
        if (!_captureArmed || _teardownRequested || page.IsClosed) return;
        _ = RearmCaptureAsync(page);
    }

    private async Task RearmCaptureAsync(IPage page)
    {
        try
        {
            await _pageGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_captureArmed || _teardownRequested) return;
                var status = CaptureStatusCode(await page.EvaluateAsync<string>(AudioCaptureStartScript).ConfigureAwait(false));
                if (IsCaptureRunning(status))
                    _logger.LogWarning("Meeting page reloaded; in-browser audio capture re-armed: {Status}", status);
                else
                    _logger.LogWarning("Meeting page reloaded; re-arming in-browser audio capture failed: {Status}", status);
            }
            finally
            {
                _pageGate.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Re-arming in-browser audio capture after a page reload failed ({ExceptionType})", ex.GetType().Name);
        }
    }

    // The script's "error:<message>" carries page text, which stays out of the log.
    private static string CaptureStatusCode(string? status) => status switch
    {
        null => "none",
        _ when status.StartsWith("error:", StringComparison.Ordinal) => "error",
        _ => status,
    };

    private static bool IsCaptureRunning(string status) => status is not ("none" or "no-binding" or "error");

    public async Task StopAudioCaptureAsync()
    {
        _captureArmed = false;
        var page = _page;
        if (page is null) return;

        try
        {
            await _pageGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var status = await page.EvaluateAsync<string>(AudioCaptureStopScript).ConfigureAwait(false);
                _logger.LogDebug("In-browser audio capture stopped: {Status}", CaptureStatusCode(status));
            }
            finally
            {
                _pageGate.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Stopping in-browser audio capture failed (page already gone?)");
        }
    }

    /// <summary>
    /// Best-effort: if the roster panel is not already populated, click the "People" toggle and wait
    /// briefly for rows to appear. Swallows every failure — the caller reads whatever is rendered.
    /// </summary>
    private async Task EnsureRosterOpenAsync(IPage page)
    {
        try
        {
            if (await page.Locator(RosterItemSelector).First
                    .IsVisibleAsync().ConfigureAwait(false))
            {
                return;
            }

            var button = page.Locator(RosterButtonSelector).First;
            if (await button.IsVisibleAsync().ConfigureAwait(false))
            {
                await button.ClickAsync(new LocatorClickOptions { Timeout = ProbeTimeoutMs }).ConfigureAwait(false);
                await page.Locator(RosterItemSelector).First
                    .WaitForAsync(new LocatorWaitForOptions
                    {
                        State = WaitForSelectorState.Visible,
                        Timeout = RosterOpenTimeoutMs,
                    }).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Opening the meeting roster panel failed; reading whatever is rendered");
        }
    }

    /// <summary>
    /// First visible match for <paramref name="selectors"/> in array order, plus the selector that hit.
    /// A comma-joined selector cannot express priority — it resolves in DOM order.
    /// </summary>
    private static async Task<(ILocator Locator, string Selector)> WaitForFirstAsync(
        IPage page, string[] selectors, float totalTimeoutMs)
    {
        var deadline = Environment.TickCount64 + (long)totalTimeoutMs;
        do
        {
            // Without this a closed page fails every candidate silently and surfaces as a selector
            // timeout, blaming the selectors for a dead browser.
            if (page.IsClosed)
                throw new InvalidOperationException("The meeting page closed while waiting for the prejoin controls.");

            foreach (var selector in selectors)
            {
                try
                {
                    var locator = page.Locator(selector).First;
                    if (await locator.IsVisibleAsync().ConfigureAwait(false))
                    {
                        return (locator, selector);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Not in the DOM yet, or unsupported on this Teams build: fall through to the next.
                }
            }

            await Task.Delay(SelectorRetryDelayMs).ConfigureAwait(false);
        }
        while (Environment.TickCount64 < deadline);

        throw new TimeoutException(
            $"No candidate selector became visible within {totalTimeoutMs} ms: {string.Join(" | ", selectors)}");
    }

    /// <summary>True for the localized text nets, which only match while the forced locale holds.</summary>
    private static bool IsTextSelector(string selector)
        => selector.Contains("placeholder=", StringComparison.Ordinal)
            || selector.Contains(":has-text(", StringComparison.Ordinal);

    /// <summary>
    /// Logs the locale Teams served. A value other than <see cref="BrowserLocale"/> means the override
    /// did not reach the server and the localized selectors are the ones carrying the join.
    /// </summary>
    private async Task LogServedLocaleAsync(IPage page)
    {
        try
        {
            var locale = await page.EvaluateAsync<string?>(LocaleProbeScript).ConfigureAwait(false);
            _logger.LogInformation("Teams web client locale: {LocaleCode}", locale ?? "(unknown)");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not read the Teams client locale");
        }
    }

    /// <summary>
    /// Dumps the prejoin markup once when only a localized text selector matched — the one case where
    /// the real element ids are still unknown. Silent when an attribute selector carried the join.
    /// </summary>
    private async Task LogPrejoinDomAsync(IPage page, string nameSelector, string joinSelector)
    {
        if (_prejoinDomLogged || (!IsTextSelector(nameSelector) && !IsTextSelector(joinSelector))) return;

        _prejoinDomLogged = true;
        _logger.LogDebug(
            "Prejoin matched on a localized selector (name: {NameSelector}, join: {JoinSelector}); dumping the DOM",
            nameSelector, joinSelector);
        try
        {
            // The prejoin DOM carries the display name and meeting context ⇒ DEBUG-only.
            var dom = await page.EvaluateAsync<string?>(PrejoinDomScript).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(dom))
                _logger.SensitiveDebug("Meeting prejoin DOM sample: {PrejoinDom}", Truncate(dom, 4_000));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Prejoin DOM sample capture failed");
        }
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max];

    public async ValueTask DisposeAsync()
    {
        await CloseBrowserAsync().ConfigureAwait(false);
    }

    internal void AttachBrowserForTests(IPlaywright playwright, IBrowser browser, IBrowserContext context, IPage page)
    {
        _playwright = playwright;
        _browser = browser;
        _context = context;
        _page = page;
    }

    /// <summary>
    /// Follows the meeting-URL redirect(s) to the launcher URL, then applies the pure
    /// <see cref="TeamsMeetingUrl.BuildLauncherUrl"/> transform. If the redirect-follow fails we fall
    /// back to transforming the original URL — the launch params still suppress the native dialog.
    /// </summary>
    private async Task<string> ResolveLauncherUrlAsync(string meetingUrl, CancellationToken cancellationToken)
    {
        string resolved;
        try
        {
            // Use the dedicated client whose pipeline has HttpLoggingHandler removed: the meeting URL
            // is sensitive (it grants join access) and must never reach the support-attachable logs.
            var client = _httpClientFactory.CreateClient(MeetingRedirectHttpClientName);
            using var response = await client
                .GetAsync(meetingUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            resolved = response.RequestMessage?.RequestUri?.ToString() ?? meetingUrl;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not follow meeting-URL redirect; using the original URL");
            resolved = meetingUrl;
        }

        return TeamsMeetingUrl.BuildLauncherUrl(resolved);
    }

    /// <summary>
    /// The Chromium switches for one launch. Static and internal so the test gate can assert the
    /// single <c>--disable-features</c> still carries the Playwright list it would otherwise replace.
    /// </summary>
    internal static string[] BuildLaunchArgs(BrowserLaunchSpec spec)
    {
        var args = new List<string>
        {
            // Allow media to start playing without a user gesture so meeting audio renders.
            // NOTE: deliberately NO --mute-audio and NO fake audio output device — muting output
            // or faking the playback device would kill the very audio we need to capture.
            "--autoplay-policy=no-user-gesture-required",
            // One switch for both lists, because Chromium honours only the last occurrence. Never add
            // an --enable-features here either: Playwright passes its own and we would erase it.
            $"--disable-features={string.Join(',', PlaywrightDisabledFeatures.Concat(PiaDisabledFeatures))}",
            "--disable-backgrounding-occluded-windows",
            "--disable-renderer-backgrounding",
            "--disable-background-timer-throttling",
            // Chromium's own UI language and its default Accept-Language; the context Locale set after
            // launch is what Teams actually reads, but a system Chrome/Edge should not disagree with it.
            $"--lang={BrowserLocale}",
        };
        if (!spec.ShowWindow)
        {
            // Far off-screen + a real size so the page lays out yet nothing is visible on screen.
            args.Add("--window-position=-32000,-32000");
            args.Add("--window-size=1280,720");
        }
        // else: no off-screen args — the window opens on-screen; the in-page tap still keeps it silent.

        return [.. args];
    }

    private async Task LaunchBrowserAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _playwright = await Microsoft.Playwright.Playwright.CreateAsync().ConfigureAwait(false);

        var options = new BrowserTypeLaunchOptions
        {
            // Headed: required so Chromium creates a real audio render session we can capture.
            Headless = false,
            Args = BuildLaunchArgs(_launchSpec),
        };
        // Exactly one of Channel / ExecutablePath is set (mutually exclusive in Playwright): a Channel
        // drives a system/branded install (Chrome/Edge), an ExecutablePath the bundled / arbitrary build.
        if (_launchSpec.Channel is not null)
            options.Channel = _launchSpec.Channel;
        else
            options.ExecutablePath = _launchSpec.ExecutablePath;

        try
        {
            _browser = await _playwright.Chromium.LaunchAsync(options).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Surface launch failures as a distinct type so the orchestrator can degrade a system
            // browser (Chrome/Edge channel) — which may be absent or blocked by enterprise policy — to
            // the always-available bundled Chromium, without retrying genuine join failures.
            var which = _launchSpec.Channel is not null ? $"channel '{_launchSpec.Channel}'" : "bundled Chromium";
            throw new BrowserLaunchException($"Failed to launch the meeting browser ({which}).", ex);
        }

        // Microphone/camera are intentionally NOT granted: the bot joins muted with no hanging OS
        // prompt. We do not fake the input device either (deny-by-default is enough for the first
        // shot; --use-fake-device-for-media-stream remains an option if a fake mic is later needed).
        // Locale drives Accept-Language and navigator.language through CDP, so it lands the same way on
        // the bundled Chromium and on a system Chrome/Edge channel — whatever language that install is.
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            Permissions = [],
            Locale = BrowserLocale,
        }).ConfigureAwait(false);

        // Arm the RTCPeerConnection track-collection hook BEFORE the first navigation so it is in place
        // when Teams creates its peer connection. The actual tap + speaker muting starts later in
        // StartAudioCaptureAsync (so a failed capture never mutes the meeting). Armed for the on-screen
        // window too: the tap is per-page, and an audible window echoes into whatever else is playing
        // the same meeting.
        await _context.AddInitScriptAsync(AudioHookInitScript).ConfigureAwait(false);

        _page = await _context.NewPageAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the browser for its own process id. A Chrome or Edge channel shares its exe with the user's
    /// browser, so nothing outside the browser can tell the two apart.
    /// </summary>
    private async Task ResolveBrowserProcessAsync()
    {
        if (_browser is null) return;
        try
        {
            var cdp = await _browser.NewBrowserCDPSessionAsync().ConfigureAwait(false);
            try
            {
                var info = await cdp.SendAsync("SystemInfo.getProcessInfo").ConfigureAwait(false);
                if (ParseBrowserProcessId(info) is not int pid) return;

                using var process = Process.GetProcessById(pid);
                _browserProcessStart = process.StartTime;
                _browserProcessId = pid;
            }
            finally
            {
                await cdp.DetachAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug("Could not resolve the meeting browser process id ({ExceptionType})", ex.GetType().Name);
        }
    }

    internal static int? ParseBrowserProcessId(JsonElement? processInfo)
    {
        if (processInfo is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("processInfo", out var entries)
            || entries.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        int? found = null;
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String
                || type.GetString() != "browser"
                || !entry.TryGetProperty("id", out var id)
                || id.ValueKind != JsonValueKind.Number
                || !id.TryGetInt32(out var pid)
                || pid <= 0)
            {
                continue;
            }

            if (found is not null) return null;
            found = pid;
        }

        return found;
    }

    /// <summary>
    /// Confirms Teams accepted the prejoin name before we try to join on it. The box takes letters,
    /// digits, single spaces and <c>- ' . _ @</c> only; anything else leaves "Join now" disabled.
    /// </summary>
    private async Task EnsureNameAcceptedAsync(ILocator nameInput, string displayName)
    {
        // FillAsync sets the React-controlled box in one shot, which it has been seen to swallow part
        // of; retyping keystroke-by-keystroke is the reliable second attempt.
        var typed = await nameInput.InputValueAsync().ConfigureAwait(false);
        if (!string.Equals(typed, displayName, StringComparison.Ordinal))
        {
            _logger.LogWarning("Prejoin name box kept {Kept} of {Sent} characters; retyping",
                typed.Length, displayName.Length);
            await nameInput.ClearAsync().ConfigureAwait(false);
            await nameInput.PressSequentiallyAsync(displayName).ConfigureAwait(false);

            // A truncated name can still validate, so joining on it would drop the AI disclosure
            // silently — refuse instead.
            typed = await nameInput.InputValueAsync().ConfigureAwait(false);
            if (!string.Equals(typed, displayName, StringComparison.Ordinal))
                throw new InvalidOperationException("The Teams prejoin box would not take the assistant's full display name.");
        }

        var deadline = Environment.TickCount64 + NameValidationTimeoutMs;
        string reason;
        do
        {
            reason = await nameInput.EvaluateAsync<string>(NameRejectionScript).ConfigureAwait(false) ?? string.Empty;
            if (reason.Length == 0) return;
            await Task.Delay(SelectorRetryDelayMs).ConfigureAwait(false);
        }
        while (Environment.TickCount64 < deadline);

        // Teams leaves "Join now" disabled on a rejected name, so without this the join would only fail
        // two minutes later as an admission timeout — and be retried, forever, by the scheduler.
        _logger.SensitiveDebug("Teams rejected the prejoin display name {DisplayName}", displayName);
        throw new InvalidOperationException($"Teams rejected the assistant's display name: {reason}");
    }

    /// <summary>
    /// Best-effort dismissal of the Fluent UI (Northstar) modal that the new Teams web prejoin can
    /// layer over the screen — a <c>.ui-dialog__overlay</c> scrim that intercepts pointer events and
    /// makes a real click on "Join now" time out (51+ retries over 30s in the field).
    ///
    /// We do not have a positive identification of the dialog: the browser is launched far
    /// off-screen (so the audio render session is real but nothing is visible), which means it
    /// cannot be observed interactively. So this captures the dialog's text to the DEBUG-only log —
    /// a single re-run then reveals whether it is a consent gate, a permissions modal, or a promo —
    /// and attempts an Escape dismiss (most Northstar dialogs close on Escape). The DispatchEvent
    /// fallback in <see cref="ClickJoinNowAsync"/> covers overlays that survive Escape.
    /// </summary>
    private async Task DismissBlockingDialogAsync(IPage page)
    {
        try
        {
            var overlay = page.Locator(DialogOverlaySelector).First;
            if (!await overlay.IsVisibleAsync().ConfigureAwait(false))
            {
                return;
            }

            // The dialog text can embed the meeting subject (sensitive), so it is logged only in
            // DEBUG builds — SensitiveDebug and its argument evaluation are erased from release IL.
            try
            {
                var dialogText = await page.GetByRole(AriaRole.Dialog).First
                    .InnerTextAsync(new LocatorInnerTextOptions { Timeout = ProbeTimeoutMs })
                    .ConfigureAwait(false);
                _logger.SensitiveDebug(
                    "Prejoin dialog overlay is blocking 'Join now': {DialogText}", dialogText);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Prejoin dialog overlay present but its text could not be read");
            }

            // The get-user-media modal ("Are you sure you don't want audio or video?") that appears
            // because the bot grants no mic/camera does NOT close on Escape — its "Continue without audio
            // or video" button does. Click that button (a few attempts, as the modal can re-render) and
            // wait for the overlay to detach; fall back to Escape for any other Northstar dialog that has
            // no such button. The DispatchEvent fallback in ClickJoinNowAsync covers an overlay that still
            // survives this.
            var continueButton = page.Locator(GumContinueSelector).First;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (!await overlay.IsVisibleAsync().ConfigureAwait(false))
                {
                    _logger.LogDebug("Prejoin dialog overlay dismissed");
                    return;
                }

                try
                {
                    if (await continueButton.IsVisibleAsync().ConfigureAwait(false))
                    {
                        await continueButton.ClickAsync(new LocatorClickOptions { Timeout = ProbeTimeoutMs })
                            .ConfigureAwait(false);
                        _logger.LogDebug("Clicked 'Continue without audio or video' to dismiss the prejoin dialog");
                    }
                    else
                    {
                        await page.Keyboard.PressAsync("Escape").ConfigureAwait(false);
                        _logger.LogDebug("Prejoin dialog had no continue button; pressed Escape");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Prejoin dialog dismiss attempt failed; retrying");
                }

                try
                {
                    await overlay.WaitForAsync(new LocatorWaitForOptions
                    {
                        State = WaitForSelectorState.Hidden,
                        Timeout = DialogDismissTimeoutMs,
                    }).ConfigureAwait(false);
                    _logger.LogDebug("Prejoin dialog overlay detached");
                    return;
                }
                catch (TimeoutException)
                {
                    // Still present — loop and try again.
                }
            }

            _logger.LogDebug("Prejoin dialog overlay survived dismissal; will dispatch the Join now click directly");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Prejoin dialog dismissal probe failed; continuing to click");
        }
    }

    /// <summary>
    /// Clicks "Join now", falling back to a synthetic DOM click if a stray overlay still intercepts
    /// the real pointer event. A normal click (and <c>Force = true</c>) routes a mouse event through
    /// the button's page coordinates, so an intercepting overlay swallows it; <c>DispatchEvent</c>
    /// dispatches the click straight to the button element and skips hit-testing.
    /// </summary>
    private async Task ClickJoinNowAsync(ILocator joinNow)
    {
        try
        {
            await joinNow.ClickAsync(new LocatorClickOptions { Timeout = JoinNowClickTimeoutMs })
                .ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            _logger.LogDebug(ex, "Real click on 'Join now' was intercepted; dispatching a synthetic click");
            await joinNow.DispatchEventAsync("click").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until the bot is admitted (hangup control present), raising <see cref="EnteredLobby"/> once
    /// when the lobby shows. A refusal or Teams' own no-response page ends the wait at once.
    /// </summary>
    internal async Task WaitForAdmissionAsync(IPage page, CancellationToken cancellationToken)
    {
        // A crashed renderer leaves IsClosed false; only the Crash event tells it apart from a slow lobby.
        var crashed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCrash(object? sender, IPage crashedPage) => crashed.TrySetResult();

        page.Crash += OnCrash;
        try
        {
            await PollForAdmissionAsync(page, _browser, crashed.Task, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            page.Crash -= OnCrash;
        }
    }

    private async Task PollForAdmissionAsync(
        IPage page, IBrowser? browser, Task crashed, CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)AdmissionTimeout.TotalMilliseconds;

        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var lobby = LobbyPage.Unknown;
            try
            {
                if (await page.Locator(HangupButtonSelector).First.IsVisibleAsync().ConfigureAwait(false))
                    return;

                lobby = TeamsPageText.ClassifyLobby(
                    await page.EvaluateAsync<string?>(TeamsPageText.ReadScript).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfBrowserGone(page, browser, crashed);
                _logger.LogDebug("Admission probe failed ({ExceptionType}); will retry", ex.GetType().Name);
            }

            switch (lobby)
            {
                case LobbyPage.Denied:
                    _logger.LogInformation("Teams denied the meeting attendee access from the lobby");
                    throw new MeetingAdmissionDeniedException("The meeting denied the attendee access from the lobby.");
                case LobbyPage.NoResponse:
                    _logger.LogInformation("Teams reported that nobody responded to the attendee's lobby request");
                    throw new MeetingAdmissionTimeoutException("Nobody in the meeting responded to the attendee's lobby request.");
                case LobbyPage.Waiting when !_enteredLobbyRaised:
                    _enteredLobbyRaised = true;
                    _logger.LogDebug("Meeting attendee is in the lobby, waiting to be admitted");
                    RaiseEnteredLobby();
                    break;
            }

            await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        // The browser can go during the last poll interval, and that is not a lobby nobody answered.
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfBrowserGone(page, browser, crashed);
        throw new MeetingAdmissionTimeoutException(
            $"Meeting attendee was not admitted within {AdmissionTimeout.TotalSeconds:N0} seconds.");
    }

    private void ThrowIfBrowserGone(IPage page, IBrowser? browser, Task crashed)
    {
        var closed = page.IsClosed || crashed.IsCompleted;
        // A dropped driver connection disconnects the browser but leaves the page open.
        if (!closed && browser is not { IsConnected: false }) return;

        if (_teardownRequested)
            throw new OperationCanceledException("The meeting session was closed while waiting in the lobby.");
        if (!closed)
            throw new MeetingBrowserDisconnectedException("The connection to the meeting browser was lost while waiting in the lobby.");
        throw new InvalidOperationException("The meeting browser window closed or crashed while waiting in the lobby.");
    }

    private void RaiseEnteredLobby()
    {
        var handler = EnteredLobby;
        if (handler is null) return;
        try { handler.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { _logger.LogDebug(ex, "EnteredLobby subscriber threw"); }
    }

    /// <summary>
    /// Leaves the call or lobby, then tears down context → browser → Playwright, swallowing per-step
    /// failures. Serialized, and each handle is nulled as it is released.
    /// </summary>
    private async Task CloseBrowserAsync()
    {
        _teardownRequested = true;
        await _teardownGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var page = _page;
            _page = null;
            if (page is not null)
                await TryLeaveCallAsync(page).ConfigureAwait(false);

            var closedCleanly = true;

            var context = _context;
            _context = null;
            if (context is not null)
                closedCleanly &= await CloseWithTimeoutAsync(context.CloseAsync(), "context").ConfigureAwait(false);

            var browser = _browser;
            _browser = null;
            if (browser is not null)
            {
                // Not DisposeAsync as well: on an already-closed browser it re-enters the close path on a
                // torn-down connection and throws an internal NullReferenceException.
                closedCleanly &= await CloseWithTimeoutAsync(browser.CloseAsync(), "browser").ConfigureAwait(false);
            }

            // A headed Chromium still in a live call can block its own teardown.
            if (!closedCleanly)
                TryKillBrowserProcessTree();

            // Dispose waits for the driver process to exit, which a hung driver never does.
            var playwright = _playwright;
            _playwright = null;
            if (playwright is not null)
                await CloseWithTimeoutAsync(Task.Run(playwright.Dispose), "driver").ConfigureAwait(false);
        }
        finally
        {
            _teardownGate.Release();
        }
    }

    /// <summary>
    /// Best-effort clean exit before the browser closes: hang up in the call, or leave the lobby.
    /// Bounded by <see cref="LeaveBudget"/>, and never throws.
    /// </summary>
    private async Task TryLeaveCallAsync(IPage page)
    {
        if (page.IsClosed) return;

        var gated = await _pageGate.WaitAsync(TeardownPageGateWait).ConfigureAwait(false);
        using var expiry = new CancellationTokenSource();
        try
        {
            var leaving = LeaveCallAsync(page, expiry.Token);
            if (await Task.WhenAny(leaving, Task.Delay(LeaveBudget)).ConfigureAwait(false) != leaving)
            {
                expiry.Cancel();
                _ = leaving.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                _logger.LogWarning(
                    "Leaving the meeting did not finish within {Seconds:N0}s; closing the browser", LeaveBudget.TotalSeconds);
            }
        }
        finally
        {
            if (gated) _pageGate.Release();
        }
    }

    // Once the budget expires, an abandoned attempt must not send the closing page another command.
    private async Task LeaveCallAsync(IPage page, CancellationToken expired)
    {
        HangUpOutcome outcome;
        try
        {
            outcome = await TryHangUpAsync(page, expired).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Hang-up probe failed ({ExceptionType}); trying the other leave controls", ex.GetType().Name);
            outcome = HangUpOutcome.NoControl;
        }

        if (outcome == HangUpOutcome.Left) return;

        // In the call, the lobby "Leave" selectors can match the very control that just failed.
        if (outcome == HangUpOutcome.NoControl && await TryLobbyLeaveAsync(page, expired).ConfigureAwait(false)) return;

        try
        {
            if (expired.IsCancellationRequested) return;
            await page.Keyboard.PressAsync(HangupShortcut).ConfigureAwait(false);
            _logger.LogInformation("No leave control took; sent the Teams hang-up shortcut");
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Sending the Teams hang-up shortcut failed ({ExceptionType})", ex.GetType().Name);
        }
    }

    /// <summary>True once a lobby leave control was clicked, or once the budget expired and nothing more may be sent.</summary>
    private async Task<bool> TryLobbyLeaveAsync(IPage page, CancellationToken expired)
    {
        foreach (var selector in LobbyLeaveSelectors)
        {
            try
            {
                expired.ThrowIfCancellationRequested();
                var leave = page.Locator(selector).First;
                if (!await leave.IsVisibleAsync().ConfigureAwait(false)) continue;

                expired.ThrowIfCancellationRequested();
                await leave.ClickAsync(new LocatorClickOptions { Timeout = ProbeTimeoutMs }).ConfigureAwait(false);
                _logger.LogInformation("Meeting attendee clicked leave control {Selector} before closing", selector);
                return true;
            }
            catch (OperationCanceledException)
            {
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Leave control {Selector} failed ({ExceptionType})", selector, ex.GetType().Name);
            }
        }

        return false;
    }

    private enum HangUpOutcome
    {
        NoControl,
        Left,
        DidNotTake,
    }

    private async Task<HangUpOutcome> TryHangUpAsync(IPage page, CancellationToken expired)
    {
        var hangup = page.Locator(HangupButtonSelector).First;
        if (!await hangup.IsVisibleAsync().ConfigureAwait(false)) return HangUpOutcome.NoControl;

        try
        {
            expired.ThrowIfCancellationRequested();
            await hangup.ClickAsync(new LocatorClickOptions { Timeout = LeaveClickTimeoutMs }).ConfigureAwait(false);
            expired.ThrowIfCancellationRequested();
            await hangup.WaitForAsync(new LocatorWaitForOptions
            {
                State = WaitForSelectorState.Hidden,
                Timeout = LeaveConfirmTimeoutMs,
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug("Hanging up did not take ({ExceptionType})", ex.GetType().Name);
            return HangUpOutcome.DidNotTake;
        }

        _logger.LogInformation("Meeting attendee hung up");
        return HangUpOutcome.Left;
    }

    /// <summary>
    /// Awaits a Playwright close call but gives up after <see cref="BrowserCloseTimeoutMs"/>. Returns false
    /// on a timeout, leaving the abandoned task observed.
    /// </summary>
    private async Task<bool> CloseWithTimeoutAsync(Task closeTask, string what)
    {
        var finished = await Task.WhenAny(closeTask, Task.Delay(BrowserCloseTimeoutMs)).ConfigureAwait(false);
        if (finished == closeTask)
        {
            try { await closeTask.ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogDebug(ex, "Browser {What} close threw", what); }
            return true;
        }

        _ = closeTask.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        _logger.LogWarning(
            "Meeting browser {What} close did not complete within {Ms}ms", what, BrowserCloseTimeoutMs);
        return false;
    }

    /// <summary>
    /// Last-resort teardown after a close timed out. The start time guards against the browser having
    /// exited and its PID been reused by an unrelated process.
    /// </summary>
    private void TryKillBrowserProcessTree()
    {
        if (_browserProcessId is not int pid || _browserProcessStart is not DateTime started)
        {
            _logger.LogInformation("Meeting browser close timed out and its process is unknown; not killing anything");
            return;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            // Holding the handle keeps the id from being reused between the identity check and the kill.
            _ = process.SafeHandle;
            if (process.StartTime != started)
            {
                _logger.LogInformation("Meeting browser process already exited; not killing the reused id");
                return;
            }

            process.Kill(entireProcessTree: true);
            _logger.LogInformation("Killed the meeting browser process tree");
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Killing the meeting browser process tree failed ({ExceptionType})", ex.GetType().Name);
        }
    }
}
