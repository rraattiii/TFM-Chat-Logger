using TFMChatLogger.Core;

namespace TFMChatLogger.App;

/// <summary>
/// Runs only while the player has enabled local journal recording. Visibility,
/// consent, calibration, and pause are rechecked before every automatic start.
/// </summary>
public sealed class AutomaticJournalController(
    ISettingsStore settings, IProcessMonitor monitor, IGameSessionService sessions,
    IChatRegionCapture capture, IChatRecognitionService recognition, IJournalRecorder journal,
    IJournalStore? store = null, TimeProvider? clock = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private int _suspensions;
    private DateTimeOffset _retryAfter;
    private DateTimeOffset _nextRetention;
    public event Action<string, int>? RetentionStatusChanged;
    public event Action<string>? BackgroundFailure;

    public void Start()
    {
        if (_loop is not null) return;
        _stop = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try { await CheckOnceAsync(cancellationToken).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    BackgroundFailure?.Invoke("Background journal check failed. " + ex.Message);
                }
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async Task CheckOnceAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = settings.Load();
            var now = _clock.GetUtcNow();
            if (store is not null && state.RetentionDays > 0 && now >= _nextRetention)
            {
                _nextRetention = now.AddMinutes(5);
                try
                {
                    await journal.StopAsync().ConfigureAwait(false);
                    var count = await Task.Run(() => store.DeleteBefore(now.AddDays(-state.RetentionDays))).ConfigureAwait(false);
                    if (count > 0) journal.IgnoreNextVisibleSnapshot();
                    RetentionStatusChanged?.Invoke($"History limit checked. Messages deleted: {count}.", count);
                }
                catch (Exception ex) { RetentionStatusChanged?.Invoke("Could not apply the history limit. " + ex.Message, 0); }
            }
            state = settings.Load();
            var authorized = state.HasAcceptedConsent && state.JournalConsent && state.RecordingEnabled &&
                !state.IsPaused && (capture is IAutomaticChatRegionCapture ||
                    state is { RecordingRegionConfirmed: true, Region.IsValid: true });
            if (!authorized || !monitor.IsGameRunning)
            {
                if (journal.IsRecording || journal.State is JournalRunState.Starting or JournalRunState.Stopping)
                    await journal.StopAsync().ConfigureAwait(false);
                return;
            }
            if (Volatile.Read(ref _suspensions) != 0 || journal.IsRecording || recognition.IsRecording ||
                sessions.CurrentSession is null || !capture.IsJournalGameAvailable || DateTimeOffset.UtcNow < _retryAfter)
                return;
            try
            {
                await journal.StartAsync();
                _retryAfter = DateTimeOffset.MinValue;
            }
            catch
            {
                // JournalRecorder exposes the error through its in-app diagnostics.
                _retryAfter = DateTimeOffset.UtcNow.AddSeconds(5);
            }
        }
        finally { _gate.Release(); }
    }

    public async Task SuspendForOcrTestAsync()
    {
        Interlocked.Increment(ref _suspensions);
        await _gate.WaitAsync();
        try { if (journal.IsRecording) await journal.StopAsync(); }
        finally { _gate.Release(); }
    }

    public void ResumeAfterOcrTest() => Interlocked.Decrement(ref _suspensions);

    internal async Task RunMaintenanceAsync(Func<Task> operation, bool protectVisibleChat = true)
    {
        Interlocked.Increment(ref _suspensions);
        await _gate.WaitAsync();
        try
        {
            await journal.StopAsync();
            if (protectVisibleChat) journal.IgnoreNextVisibleSnapshot();
            await operation();
        }
        finally
        {
            Interlocked.Decrement(ref _suspensions);
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        var stop = _stop;
        if (stop is null) return;
        stop.Cancel();
        if (_loop is not null) await _loop.ConfigureAwait(false);
        stop.Dispose();
        _stop = null;
        _loop = null;
    }
}
