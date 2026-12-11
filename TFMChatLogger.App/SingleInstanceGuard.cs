using System.Threading;

namespace TFMChatLogger.App;

public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexPrefix = "Local\\TFMChatLogger.SingleInstance.";
    private const string OpenSignalPrefix = "Local\\TFMChatLogger.OpenExisting.";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle? _openSignal;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;

    public bool IsPrimary { get; }

    public SingleInstanceGuard(string instanceId = "app")
    {
        _mutex = new Mutex(true, MutexPrefix + instanceId, out var createdNew);
        IsPrimary = createdNew;
        if (IsPrimary)
            _openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSignalPrefix + instanceId);
    }

    public void Listen(Action openExisting)
    {
        if (!IsPrimary) throw new InvalidOperationException("Only the primary instance can listen.");
        _listener = Task.Run(() =>
        {
            while (!_stop.IsCancellationRequested)
            {
                if (_openSignal!.WaitOne(250) && !_stop.IsCancellationRequested)
                    openExisting();
            }
        });
    }

    public static void SignalExisting(string instanceId = "app")
    {
        try { using var signal = EventWaitHandle.OpenExisting(OpenSignalPrefix + instanceId); signal.Set(); }
        catch (WaitHandleCannotBeOpenedException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Wait(TimeSpan.FromSeconds(1));
        _openSignal?.Dispose();
        if (IsPrimary) _mutex.ReleaseMutex();
        _mutex.Dispose();
        _stop.Dispose();
    }
}
