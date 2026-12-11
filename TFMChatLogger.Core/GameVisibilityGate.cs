using System.Diagnostics;

namespace TFMChatLogger.Core;

public static class GameVisibilityGate
{
    public static async Task WaitUntilVisibleAsync(IChatRegionCapture capture,TimeSpan timeout,CancellationToken cancellationToken=default)
    {
        var timer=Stopwatch.StartNew();
        while(!capture.IsGameAvailable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(timer.Elapsed>=timeout)
                throw new InvalidOperationException("Transformice did not become visible before recording start timed out.");
            await Task.Delay(TimeSpan.FromMilliseconds(100),cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}
