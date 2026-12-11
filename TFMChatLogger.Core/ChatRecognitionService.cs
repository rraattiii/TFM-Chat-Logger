using System.Diagnostics;
using System.Security.Cryptography;

namespace TFMChatLogger.Core;

public sealed class ChatRecognitionService : IChatRecognitionService
{
    private readonly ISettingsStore _settings;
    private readonly IChatRegionCapture _capture;
    private readonly IOcrEngine _engine;
    private readonly object _gate = new();
    private Run? _run;
    private int _frameRevision;
    private sealed class Run(CancellationToken cancellationToken)
    {
        internal CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    public bool IsRecording { get { lock (_gate) return _run is not null; } }
    public event EventHandler<RecognitionDiagnostic>? DiagnosticUpdated;
    public void InvalidateFrame() => Interlocked.Increment(ref _frameRevision);

    public ChatRecognitionService(ISettingsStore settings, IChatRegionCapture capture, IOcrEngine engine)
    { _settings = settings; _capture = capture; _engine = engine; }

    public Task StartAsync(long sessionId, CancellationToken cancellationToken = default) =>
        StartCoreAsync(false, cancellationToken);

    public Task StartJournalAsync(long sessionId, CancellationToken cancellationToken = default) =>
        StartCoreAsync(true, cancellationToken);

    private async Task StartCoreAsync(bool journal, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var automaticCapture = journal ? _capture as IAutomaticChatRegionCapture : null;
        bool GameAvailable() => journal ? _capture.IsJournalGameAvailable : _capture.IsGameAvailable;
        bool IsAuthorized(AppSettings state) => state.HasAcceptedConsent && !state.IsPaused &&
            (!journal || state.JournalConsent && state.RecordingEnabled) &&
            (automaticCapture is not null || state.Region is { IsValid: true } &&
                (!journal || state.RecordingRegionConfirmed));
        var settings = _settings.Load();
        if (!IsAuthorized(settings)) throw new InvalidOperationException("Recording requires consent, an unpaused session, and a valid chat region.");
        if (!GameAvailable()) throw new InvalidOperationException(journal
            ? "Transformice is unavailable in the selected recording mode."
            : "Transformice must be visible and active.");
        Run run;
        lock (_gate)
        {
            if (_run is not null) throw new InvalidOperationException("The previous OCR run is still active or stopping.");
            _run = run = new Run(cancellationToken);
        }
        var stop = run.Stop;
        byte[]? previousFrameHash = null;
        ChatRegion? previousRegion = null;
        var frameRevision = Volatile.Read(ref _frameRevision);
        await Task.Run(async () =>
        {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var state = _settings.Load();
                if (!IsAuthorized(state) || !GameAvailable())
                {
                    previousFrameHash = null;
                    previousRegion = null;
                    DiagnosticUpdated?.Invoke(this, new("", TimeSpan.Zero, "Recognition suspended: consent, pause, game visibility, or calibration changed.", null, DateTimeOffset.UtcNow, false,
                        CaptureOutcome: automaticCapture is null ? null : ChatCaptureOutcome.WindowUnavailable));
                    await Task.Delay(500, stop.Token).ConfigureAwait(false);
                    continue;
                }
                var timer = Stopwatch.StartNew();
                var captureStartTick = 0L;
                var captured = false;
                var ocrAttempted = false;
                var failed = false;
                ChatCaptureOutcome? captureOutcome = null;
                try
                {
                    var revision = Volatile.Read(ref _frameRevision);
                    if (revision != frameRevision)
                    {
                        previousFrameHash = null;
                        frameRevision = revision;
                    }
                    captureStartTick = Stopwatch.GetTimestamp();
                    var frame = automaticCapture is null ? null :
                        await automaticCapture.CaptureJournalFrameAsync(stop.Token).ConfigureAwait(false);
                    captureOutcome = frame?.Outcome;
                    var png = automaticCapture is null
                        ? await _capture.CaptureAsync(state.Region!, stop.Token).ConfigureAwait(false)
                        : frame?.Image;
                    if (png is null)
                    {
                        DiagnosticUpdated?.Invoke(this, new("", timer.Elapsed, null,
                            null, DateTimeOffset.UtcNow, false, CaptureOutcome: captureOutcome));
                        await Task.Delay(750, stop.Token).ConfigureAwait(false);
                        continue;
                    }
                    stop.Token.ThrowIfCancellationRequested();
                    if (!IsAuthorized(_settings.Load()) || !GameAvailable()) continue;
                    captured = true;
                    var frameHash = SHA256.HashData(png);
                    var manualRegion = automaticCapture is null ? state.Region : null;
                    if (previousRegion == manualRegion && previousFrameHash is not null &&
                        frameHash.AsSpan().SequenceEqual(previousFrameHash) && revision == Volatile.Read(ref _frameRevision))
                    {
                        DiagnosticUpdated?.Invoke(this, new("", timer.Elapsed, null, null, DateTimeOffset.UtcNow,
                            CapturePerformed: true, CaptureOutcome: frame is null ? null : ChatCaptureOutcome.Unchanged));
                        await Task.Delay(750, stop.Token).ConfigureAwait(false);
                        continue;
                    }
                    ocrAttempted = true;
                    var located = automaticCapture is not null && _engine is IJournalOcrEngine journalEngine
                        ? await journalEngine.RecognizeJournalAsync(png, stop.Token).ConfigureAwait(false)
                        : null;
                    var text = located?.Text ?? await _engine.RecognizeAsync(png, stop.Token).ConfigureAwait(false);
                    stop.Token.ThrowIfCancellationRequested();
                    if (!IsAuthorized(_settings.Load()) || !GameAvailable()) continue;
                    previousFrameHash = frameHash;
                    previousRegion = manualRegion;
                    DiagnosticUpdated?.Invoke(this, new(text, timer.Elapsed, null, png, DateTimeOffset.UtcNow,
                        CapturePerformed: true, RecognitionPerformed: true, CaptureStartTick: captureStartTick,
                        RoomRows: located?.RoomRows, CaptureOutcome: captureOutcome));
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (stop.IsCancellationRequested) break;
                    failed = true;
                    previousFrameHash = null;
                    DiagnosticUpdated?.Invoke(this, new("", timer.Elapsed, ex.Message, null, DateTimeOffset.UtcNow,
                        captured, captured, ocrAttempted, captureStartTick, CaptureOutcome: captureOutcome));
                }
                await Task.Delay(failed ? 3000 : 750, stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            lock (_gate)
            {
                _run = null;
                stop.Dispose();
                run.Finished.TrySetResult();
            }
        }
        }).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? finished;
        lock (_gate)
        {
            finished = _run?.Finished.Task;
            _run?.Stop.Cancel();
        }
        if (finished is not null) await finished.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}
