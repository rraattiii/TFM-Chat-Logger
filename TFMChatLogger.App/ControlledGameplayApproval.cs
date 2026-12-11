namespace TFMChatLogger.App;

// An approval applies to one process, independently of persisted settings.
internal sealed class ControlledGameplayApproval(Action verifyStart, DateTimeOffset? initialExpiry = null,
    Action<DateTimeOffset>? authorized = null, TimeProvider? timeProvider = null)
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private long _expiryTicks = initialExpiry?.UtcTicks ?? 0;
    private int _expiryHandled;

    internal bool Armed => Interlocked.Read(ref _expiryTicks) != 0;
    internal bool CaptureAllowed => _clock.GetUtcNow().UtcTicks < Interlocked.Read(ref _expiryTicks) &&
        Volatile.Read(ref _expiryHandled) == 0;

    internal bool TakeExpiration() => Armed && !CaptureAllowed && Interlocked.Exchange(ref _expiryHandled, 1) == 0;

    internal void Authorize(Action enableJournal)
    {
        lock (_gate)
        {
            if (Armed) throw new InvalidOperationException("Start a new app run to authorize another live test.");
            verifyStart();
            // Save the separate journal authorization while capture is still blocked.
            enableJournal();
            var expires = _clock.GetUtcNow().AddMinutes(12);
            authorized?.Invoke(expires);
            Interlocked.Exchange(ref _expiryTicks, expires.UtcTicks);
        }
    }
}
