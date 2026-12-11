
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace TFMChatLogger.Core;

public sealed record JournalRecordingDiagnostics(
    long CaptureCount = 0, long SuccessfulOcrCount = 0, long ParsedMessageCount = 0,
    long RejectedMessageCount = 0, long DuplicateCount = 0, long SavedMessageCount = 0,
    string? LastRecordingError = null, string? LastRejectionReason = null, ChatCaptureOutcome? CaptureOutcome = null,
    long RecoveredMessageCount = 0, bool RecoveryStorageFailed = false, string? HistoryHoldKind = null);

public enum JournalRunState { Stopped, Starting, WaitingForGame, ChatUnavailable, Recording, OcrFailure, StorageFailure, Stopping, HistorySuspended }

public interface IJournalRecorder
{
    bool IsRecording { get; }
    bool IsSuspended { get; }
    bool NeedsLatestChat => false;
    bool IsResumingLatestChat => false;
    string? LastError { get; }
    JournalRunState State => IsRecording ? JournalRunState.Recording : JournalRunState.Stopped;
    JournalRecordingDiagnostics Diagnostics { get; }
    event EventHandler? StateChanged;
    Task StartAsync();
    Task StopAsync();
    void IgnoreNextVisibleSnapshot() { }
    void ConfirmLatestChat() { }
}

public sealed class JournalRecorder : IJournalRecorder
{
    private readonly ISettingsStore _settings;
    private readonly IGameSessionService _sessions;
    private readonly IChatRegionCapture _capture;
    private readonly IChatRecognitionService _recognition;
    private readonly IJournalStore _store;
    private readonly Action<long, long, double>? _observeCommit;
    private readonly IRoomRecoveryStore? _roomRecoveryStore;
    private readonly ChatMessageParser _parser = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private Run? _run;
    private int _phase;
    private int _ignoreNextSnapshot;
    private volatile ChatViewport? _viewport;
    private RoomRecovery? _recoveryAfterFocusLoss;
    private JournalRecordingDiagnostics _diagnostics = new();

    private sealed class Run(long sessionId)
    {
        internal long SessionId { get; } = sessionId;
        internal readonly object CallbackGate = new();
        internal readonly ChatSnapshotTracker Tracker = new();
        internal volatile bool Accepting = true;
        internal bool HasBaseline;
        internal bool RequireBaseline;
        internal ChatViewport? Viewport;
        internal RoomRecovery? Recovery;
        internal EventHandler<RecognitionDiagnostic>? Handler;
    }

    public JournalRecorder(ISettingsStore settings, IProcessMonitor monitor, IGameSessionService sessions,
        IChatRegionCapture capture, IChatRecognitionService recognition, IJournalStore store,
        Action<long, long, double>? observeCommit = null, IRoomRecoveryStore? roomRecoveryStore = null)
    {
        _settings = settings;
        _sessions = sessions;
        _capture = capture;
        _recognition = recognition;
        _store = store;
        _observeCommit = observeCommit;
        _roomRecoveryStore = roomRecoveryStore;
        monitor.GameRunningChanged += OnGameRunningChanged;
    }

    public bool IsRecording => Volatile.Read(ref _run) is { Accepting: true };
    private ChatViewport? CurrentViewport => _viewport is { } viewport && _sessions.CurrentSession?.Id == viewport.SessionId
        ? viewport : null;
    public bool NeedsLatestChat => CurrentViewport?.Suspended == true;
    public bool IsResumingLatestChat => CurrentViewport?.ResumeAt > 0;
    public JournalRunState State => (JournalRunState)Volatile.Read(ref _phase);
    public bool IsSuspended => IsRecording && (State is JournalRunState.ChatUnavailable or JournalRunState.WaitingForGame or JournalRunState.HistorySuspended ||
        !_capture.IsJournalGameAvailable || !CanRecord(_settings.Load()));
    public string? LastError { get; private set; }
    public JournalRecordingDiagnostics Diagnostics => Volatile.Read(ref _diagnostics);
    public event EventHandler? StateChanged;

    private bool HasChatRegion(AppSettings settings) => _capture is IAutomaticChatRegionCapture ||
        settings is { Region.IsValid: true, RecordingRegionConfirmed: true };
    private bool CanRecord(AppSettings settings) =>
        settings is { HasAcceptedConsent: true, JournalConsent: true, RecordingEnabled: true, IsPaused: false } &&
        HasChatRegion(settings);

    public async Task StartAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        Run? startingRun = null;
        try
        {
            if (_run is not null || _recognition.IsRecording)
                throw new InvalidOperationException("Stop the current OCR test or recording first.");
            SetState(JournalRunState.Starting);
            var settings = _settings.Load();
            if (!settings.HasAcceptedConsent) throw new InvalidOperationException("Consent is required before recording.");
            if (!settings.JournalConsent) throw new InvalidOperationException("Allow local journal storage in Settings first.");
            if (!settings.RecordingEnabled) throw new InvalidOperationException("Enable automatic recording in Settings first.");
            if (settings.IsPaused) throw new InvalidOperationException("Recording is paused.");
            if (!HasChatRegion(settings))
                throw new InvalidOperationException("Preview and confirm the visible chat-only region before journal recording.");
            if (!_capture.IsJournalGameAvailable) throw new InvalidOperationException("Transformice is unavailable in the selected recording mode.");
            var session = _sessions.CurrentSession ?? throw new InvalidOperationException("No active Transformice session.");

            IReadOnlyList<JournalMessage> recent;
            bool requireBaseline;
            try
            {
                (recent, requireBaseline) = await Task.Run(() =>
                    (_store.GetRecentForSession(session.Id, 50), _store.NeedsFreshCaptureBaseline())).ConfigureAwait(false);
            }
            catch
            {
                SetState(JournalRunState.StorageFailure);
                throw;
            }
            if (!CanRecord(_settings.Load()) || !_capture.IsJournalGameAvailable || _sessions.CurrentSession?.Id != session.Id)
                throw new InvalidOperationException("Recording authorization or game visibility changed before capture started.");

            var run = startingRun = new Run(session.Id);
            if (_capture is IAutomaticChatRegionCapture { HasViewportEvidence: true })
            {
                if (_viewport?.SessionId != session.Id) _viewport = new ChatViewport(session.Id,
                    reconcileHeldRoom: _roomRecoveryStore is not null);
                run.Viewport = _viewport;
                if (_roomRecoveryStore is not null)
                {
                    if (_viewport.HasUncertainHold) run.Recovery = _recoveryAfterFocusLoss;
                    run.Recovery ??= new RoomRecovery(_roomRecoveryStore, recent.Count == 0 ? 0 : recent.Max(row => row.Id));
                    _recoveryAfterFocusLoss = null;
                }
            }
            run.RequireBaseline = requireBaseline || Volatile.Read(ref _ignoreNextSnapshot) != 0;
            run.Tracker.Seed(recent.Select(AsParsed).ToArray());
            run.Handler = (_, diagnostic) => OnDiagnostic(run, diagnostic);
            Volatile.Write(ref _run, run);
            Volatile.Write(ref _diagnostics, new JournalRecordingDiagnostics());
            LastError = null;
            _recognition.DiagnosticUpdated += run.Handler;
            SetState(_capture is IAutomaticChatRegionCapture ? JournalRunState.ChatUnavailable : JournalRunState.Recording);
            var work = _recognition.StartJournalAsync(session.Id);
            if (work.IsFaulted || work.IsCanceled) await work.ConfigureAwait(false);
            _ = ObserveCompletionAsync(run, work);
        }
        catch (Exception ex)
        {
            if (startingRun is not null)
            {
                Detach(startingRun);
                SetState(JournalRunState.OcrFailure);
            }
            else if (_run is null && State == JournalRunState.Starting) SetState(JournalRunState.Stopped);
            if (_run is null)
            {
                RecordError(ex.Message);
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
            throw;
        }
        finally { _lifecycle.Release(); }
    }

    public Task StopAsync()
    {
        _viewport?.CancelResume();
        return StopOwnedAsync(null, JournalRunState.Stopped, stopRecognition: true, discardViewport: _roomRecoveryStore is not null);
    }

    private async Task StopOwnedAsync(Run? expected, JournalRunState endState, bool stopRecognition, bool discardViewport = false)
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            var run = _run;
            if (expected is not null && !ReferenceEquals(run, expected)) return;
            if (discardViewport)
            {
                _viewport = null;
                _recoveryAfterFocusLoss = null;
            }
            if (run is null) return;
            run.Accepting = false;
            if (endState is not JournalRunState.StorageFailure) SetState(JournalRunState.Stopping);
            try
            {
                if (stopRecognition) await _recognition.StopAsync().ConfigureAwait(false);
            }
            finally
            {
                // Also drain an already-dispatched callback from an alternative recognition implementation.
                await Task.Run(() => { lock (run.CallbackGate) { } }).ConfigureAwait(false);
                Detach(run);
                SetState(endState);
            }
        }
        finally { _lifecycle.Release(); }
    }

    private void Detach(Run run)
    {
        run.Accepting = false;
        _recognition.DiagnosticUpdated -= run.Handler;
        Volatile.Write(ref _run, null);
    }

    private async Task ObserveCompletionAsync(Run run, Task work)
    {
        try { await work.ConfigureAwait(false); }
        catch (Exception ex) when (run.Accepting)
        {
            RecordError(ex.Message);
            await StopOwnedAsync(run, JournalRunState.OcrFailure, stopRecognition: false).ConfigureAwait(false);
            return;
        }
        catch { /* A stopped run cannot publish errors into its successor. */ }
        if (run.Accepting)
            await StopOwnedAsync(run, JournalRunState.Stopped, stopRecognition: false).ConfigureAwait(false);
    }

    private void OnGameRunningChanged(object? sender, bool running)
    {
        if (!running)
        {
            Interlocked.Exchange(ref _ignoreNextSnapshot, 0);
            _viewport?.CancelResume();
        }
        if (!running && Volatile.Read(ref _run) is { } run)
        {
            run.Accepting = false;
            _ = StopOwnedAsync(run, JournalRunState.WaitingForGame, stopRecognition: true);
        }
    }

    private void OnDiagnostic(Run run, RecognitionDiagnostic diagnostic)
    {
        lock (run.CallbackGate)
        {
            if (!run.Accepting || !ReferenceEquals(Volatile.Read(ref _run), run)) return;
            try { RecordSnapshot(run, diagnostic); }
            catch (Exception ex)
            {
                run.Viewport?.CancelResume();
                run.Accepting = false;
                RecordError("Journal storage stopped: " + ex.Message);
                SetState(JournalRunState.StorageFailure);
                _ = StopOwnedAsync(run, JournalRunState.StorageFailure, stopRecognition: true);
            }
        }
    }

    private void RecordSnapshot(Run run, RecognitionDiagnostic diagnostic)
    {
        var counts = Diagnostics;
        Volatile.Write(ref _diagnostics, counts with
        {
            CaptureCount = counts.CaptureCount + (diagnostic.CapturePerformed ? 1 : 0),
            SuccessfulOcrCount = counts.SuccessfulOcrCount + (diagnostic.RecognitionPerformed && diagnostic.Error is null ? 1 : 0),
            LastRecordingError = diagnostic.Error ?? counts.LastRecordingError,
            CaptureOutcome = diagnostic.CaptureOutcome ?? counts.CaptureOutcome
        });
        var settings = _settings.Load();
        if (_sessions.CurrentSession?.Id != run.SessionId)
        {
            run.Accepting = false;
            RecordError("Game session changed. Recording stopped.");
            _ = StopOwnedAsync(run, JournalRunState.WaitingForGame, stopRecognition: true);
            return;
        }
        var gameAvailable = _capture.IsJournalGameAvailable;
        if (!settings.RecordRoom) run.Recovery?.ResetEvidence(interrupted: true);
        var authorized = CanRecord(settings);
        if (!authorized || !gameAvailable || !diagnostic.CaptureAvailable)
        {
            if (!authorized || run.Viewport?.HasUncertainHold != true)
                run.Recovery?.ResetEvidence(interrupted: true);
            if (!authorized)
            {
                if (_roomRecoveryStore is not null) run.Viewport?.Reset();
                else run.Viewport?.CancelResume();
            }
            LastError = diagnostic.Error;
            if (!gameAvailable && diagnostic.RecognitionPerformed && diagnostic.Error is null)
                RestartAfterInterruptedWrite(run);
            else
                SetState(gameAvailable ? JournalRunState.ChatUnavailable : JournalRunState.WaitingForGame);
            return;
        }
        LastError = diagnostic.Error;
        if (diagnostic.Error is not null)
        {
            if (run.Viewport?.HasUncertainHold != true) run.Recovery?.ResetEvidence();
            SetState(JournalRunState.OcrFailure);
            return;
        }
        var resumeAt = run.Viewport?.ResumeAt ?? 0;
        if (resumeAt != 0 && (!diagnostic.RecognitionPerformed || diagnostic.CaptureStartTick < resumeAt)) return;
        if (string.IsNullOrWhiteSpace(diagnostic.Text))
        {
            if (diagnostic.RecognitionPerformed && run.Viewport?.HasUncertainHold != true) run.Recovery?.ResetEvidence();
            if (resumeAt != 0 && run.Viewport!.RetryResume(resumeAt)) _recognition.InvalidateFrame();
            SetState(run.Viewport?.Suspended == true ? JournalRunState.HistorySuspended : JournalRunState.Recording);
            return;
        }

        var unrestricted = settings.RecordRoom && settings.RecordPrivate && settings.RecordTribe;
        var parsed = _parser.Parse(diagnostic.Text, diagnostic.Timestamp, allowUnverifiedContinuation: unrestricted,
            roomRows: diagnostic.RoomRows);
        var players = parsed.Messages.Where(message => message.Status == ParsingStatus.Parsed).ToArray();
        var eligible = players.Count(message => Allowed(message, settings));
        var rejected = parsed.Messages.Count - eligible + parsed.UnrecognizedLineCount;
        var baselineOnly = !run.HasBaseline && run.RequireBaseline;
        long duplicates;
        IReadOnlyList<ParsedChatMessage> fresh;
        var observed = players;
        ChatRowPosition? bottom = null;
        bool connectedResume = false;
        bool preserveRecoveryEvidence = false;
        if (run.Viewport is { } viewport)
        {
            // Positioned system notifications can connect two views even when
            // the OCR engine misses every overlapping player line.
            observed = parsed.Messages.Where(message => message.Status == ParsingStatus.Parsed ||
                message.Status == ParsingStatus.SystemNotification && message.Position is not null).ToArray();
            // TSV can emit separate blocks out of visual order.
            if (observed.Any(message => message.Position is not null))
                observed = observed.Where(message => message.Position is not null).ToArray();
            Array.Sort(observed, (left, right) => Nullable.Compare(left.Position?.Top, right.Position?.Top));
            var chatText = diagnostic.RoomRows?.ChatTextPositions;
            if (chatText is not null)
            {
                observed = observed.Where(message => IsIdentifiedChatRow(message) ||
                    message.Position is { } position && chatText.Contains(position)).ToArray();
                // A detached interface label can look like an unclassified
                // player line. Only keep those within the occupied chat block.
                var anchor = observed.LastOrDefault(IsIdentifiedChatRow) ?? observed.LastOrDefault();
                bottom = ChatViewport.OccupiedBottom(anchor?.Position, chatText);
                if (bottom is { } end)
                    observed = observed.Where(message => IsIdentifiedChatRow(message) ||
                        message.Position!.Top <= end.Top).ToArray();
            }
            else
                bottom = observed.LastOrDefault()?.Position;
            resumeAt = viewport.ResumeAt;
            if (resumeAt != 0 && (!diagnostic.RecognitionPerformed || diagnostic.CaptureStartTick < resumeAt)) return;
            var confirmed = resumeAt != 0;
            fresh = viewport.Observe(observed, bottom, confirmed, allowRoomCatchup: run.Recovery?.CanJoinHeldInterval == true,
                out var overlap, out connectedResume);
            if (confirmed)
            {
                if (observed.Length > 0 && !viewport.Suspended)
                {
                    viewport.FinishResume(resumeAt);
                    if (!connectedResume) run.Recovery?.ResetEvidence(interrupted: true);
                }
                else if (viewport.RetryResume(resumeAt)) _recognition.InvalidateFrame();
            }
            if (viewport.ReverseScrollHeld) run.Recovery?.ResetEvidence(interrupted: true);
            preserveRecoveryEvidence = viewport.HasUncertainHold || connectedResume;
            if (baselineOnly && fresh.Count > 0)
            {
                viewport.SetBaseline(observed, bottom);
                overlap += fresh.Count;
                fresh = [];
            }
            duplicates = observed.Take(overlap).Count(message => message.Status == ParsingStatus.Parsed);
            if (observed.Length > 0 && !viewport.Suspended) run.HasBaseline = true;
        }
        else
        {
            var before = run.Tracker.DuplicateCount;
            if (players.Length > 0 && baselineOnly) run.Tracker.Seed(players);
            if (players.Length > 0) run.HasBaseline = true;
            fresh = run.Tracker.Accept(new ChatParseResult(players, 0));
            duplicates = run.Tracker.DuplicateCount - before;
        }
        Volatile.Write(ref _diagnostics, Diagnostics with { HistoryHoldKind = run.Viewport?.HoldKind });
        SetState(run.Viewport?.Suspended == true ? JournalRunState.HistorySuspended : JournalRunState.Recording);
        var processed = 0;
        var savedRoom = false;
        try
        {
            for (var index = 0; index < fresh.Count; index++)
            {
                // A transaction already underway can finish. StopAsync drains this callback before acknowledging the stop.
                if (!run.Accepting || _sessions.CurrentSession?.Id != run.SessionId || run.Viewport?.ResumeAt > 0) break;
                if (!_capture.IsJournalGameAvailable)
                {
                    RestartAfterInterruptedWrite(run);
                    break;
                }
                var current = _settings.Load();
                if (!CanRecord(current)) break;
                var message = fresh[index];
                // A multiline entry can survive a mid-snapshot preference change only if every
                // continuation was admitted using visual room evidence instead of indentation.
                if (connectedResume && !RoomRecovery.VerifiedRoom(message) ||
                    !Allowed(message, current) || message.HasUnverifiedContinuation &&
                    !(current.RecordRoom && current.RecordPrivate && current.RecordTribe))
                {
                    processed++;
                    continue;
                }
                var outcome = _store.AddWithOutcome(new JournalMessage(0, run.SessionId, message.Username, message.Recipient,
                    message.Message, message.ObservedAt, message.Channel, message.Direction, message.Status,
                    message.ConversationUsername, message.Recipient is null ? RecipientSource.Unknown : RecipientSource.Visible,
                    EvidenceKey(diagnostic.Timestamp, index, message)));
                processed++;
                if (outcome.Inserted)
                {
                    savedRoom |= message.Channel == ChatChannel.Room;
                    if (diagnostic.CaptureStartTick != 0)
                        _observeCommit?.Invoke(diagnostic.CaptureStartTick, outcome.Id,
                            System.Diagnostics.Stopwatch.GetElapsedTime(diagnostic.CaptureStartTick).TotalMilliseconds);
                    counts = Diagnostics;
                    Volatile.Write(ref _diagnostics, counts with { SavedMessageCount = counts.SavedMessageCount + 1 });
                }
            }
        }
        finally
        {
            // A stopped run can keep its acknowledged prefix without dropping
            // rows that were still waiting to commit when visibility changed.
            if (run.Viewport is { } activeViewport && fresh.Count > 0 && processed > 0)
                activeViewport.SetBaseline(observed.Take(observed.Length - fresh.Count + processed).ToArray(),
                    processed == fresh.Count ? bottom : null);
        }
        if (run.Recovery is { } recovery && diagnostic.RecognitionPerformed)
        {
            bool CaptureStillAllowed() => run.Accepting && run.Viewport is { Suspended: false, ResumeAt: 0 } &&
                _sessions.CurrentSession?.Id == run.SessionId && _capture.IsJournalGameAvailable;
            try
            {
                var recovered = recovery.Observe(run.SessionId, diagnostic, observed,
                    !baselineOnly && (resumeAt == 0 || connectedResume) && savedRoom && processed == fresh.Count,
                    preserveRecoveryEvidence, CaptureStillAllowed);
                if (recovered != 0)
                {
                    counts = Diagnostics;
                    Volatile.Write(ref _diagnostics, counts with
                    {
                        SavedMessageCount = counts.SavedMessageCount + recovered,
                        RecoveredMessageCount = counts.RecoveredMessageCount + recovered
                    });
                }
            }
            catch (Exception)
            {
                // Keep ordinary recording available if experimental storage fails.
                run.Recovery = null;
                Volatile.Write(ref _diagnostics, Diagnostics with { RecoveryStorageFailed = true });
            }
        }
        counts = Diagnostics;
        Volatile.Write(ref _diagnostics, counts with
        {
            ParsedMessageCount = counts.ParsedMessageCount + players.Length,
            RejectedMessageCount = counts.RejectedMessageCount + rejected,
            DuplicateCount = counts.DuplicateCount + duplicates,
            LastRejectionReason = run.Viewport?.RejectionReason ??
                (rejected > 0 ? RejectionReason(parsed, settings) : counts.LastRejectionReason)
        });
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void IgnoreNextVisibleSnapshot() => Interlocked.Exchange(ref _ignoreNextSnapshot, 1);

    public void ConfirmLatestChat()
    {
        if (!CanRecord(_settings.Load()) || CurrentViewport?.RequestResume() != true) return;
        _recognition.InvalidateFrame();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RestartAfterInterruptedWrite(Run run)
    {
        // The frame hash and snapshot tracker can already contain rows that
        // were not committed. Restart with the journal's persisted snapshot.
        if (run.Viewport?.HasUncertainHold == true)
            _recoveryAfterFocusLoss = run.Recovery;
        run.Accepting = false;
        _ = StopOwnedAsync(run, JournalRunState.WaitingForGame, stopRecognition: true);
    }

    private void RecordError(string message)
    {
        LastError = message;
        Volatile.Write(ref _diagnostics, Diagnostics with { LastRecordingError = message });
    }

    private void SetState(JournalRunState state)
    {
        Volatile.Write(ref _phase, (int)state);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsIdentifiedChatRow(ParsedChatMessage message) =>
        message.Status == ParsingStatus.SystemNotification || message.Channel is not (null or ChatChannel.Unknown);

    private static bool Allowed(ParsedChatMessage message, AppSettings settings) =>
        message.Status == ParsingStatus.Parsed && !string.IsNullOrWhiteSpace(message.Message) &&
        message.Channel switch
        {
            ChatChannel.Room => settings.RecordRoom,
            ChatChannel.Tribe => settings.RecordTribe,
            ChatChannel.Whisper => settings.RecordPrivate,
            null or ChatChannel.Unknown => settings.RecordRoom && settings.RecordPrivate && settings.RecordTribe,
            _ => false
        };

    private static string RejectionReason(ChatParseResult result,AppSettings settings) =>
        result.Messages.Any(m=>m.Status==ParsingStatus.Parsed && (m.Channel is null or ChatChannel.Unknown) &&
            !(settings.RecordRoom && settings.RecordPrivate && settings.RecordTribe))
            ? "Unclassified channel excluded because a channel setting is off."
            : result.UnrecognizedLineCount>0 ? "Some OCR lines could not be parsed."
            : "System notifications or unsupported lines were excluded.";

    private static ParsedChatMessage AsParsed(JournalMessage message) => new(
        message.Sender, message.OriginalRecognizedText ?? message.Message, message.ObservedAt, message.Channel, message.Direction,
        message.RecognitionStatus,
        message.RecipientSource == RecipientSource.ManuallyAssociated ? null : message.Recipient,
        message.RecipientSource == RecipientSource.ManuallyAssociated ? null : message.ConversationUsername);

    private static string EvidenceKey(DateTimeOffset at, int index, ParsedChatMessage message)
    {
        var data = $"{at:O}|{index}|{message.Username}|{message.Recipient}|{message.Message}|{message.Channel}|{message.Direction}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
    }
}
