using System.IO;
using System.Reflection;
using System.Text.Json;

namespace TFMChatLogger.App;

internal sealed class ShutdownDiagnostics(string path, long maxBytes = 256 * 1024)
{
    private static readonly string? Build = typeof(ShutdownDiagnostics).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    private readonly Guid _runId = Guid.NewGuid();
    private readonly object _syncRoot = new();

    public void Record(string eventName, string? stage = null, int? exitCode = null, Exception? failure = null)
    {
        // Callers supply lifecycle labels and enum values. Exception messages can contain user data.
        var entry = JsonSerializer.Serialize(new
        {
            utc = DateTimeOffset.UtcNow, runId = _runId, pid = Environment.ProcessId, build = Build,
            @event = eventName, stage, exitCode, exceptionType = failure?.GetType().FullName, hresult = failure?.HResult
        });
        lock (_syncRoot)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var previous = new FileInfo(path);
                if (previous.Exists && previous.Length >= maxBytes)
                    File.Move(path, Path.ChangeExtension(path, ".previous.jsonl"), overwrite: true);
                File.AppendAllText(path, entry + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
