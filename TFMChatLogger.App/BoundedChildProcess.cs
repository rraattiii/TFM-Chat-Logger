using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TFMChatLogger.App;

internal static class BoundedChildProcess
{
    internal static async Task<byte[]> RunAsync(ProcessStartInfo start, byte[] input, int maximumOutput,
        TimeSpan duration, CancellationToken cancellationToken, bool lengthPrefixed = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(duration);
        var token = limit.Token;
        token.ThrowIfCancellationRequested();
        using var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception();
        var limits = new ExtendedLimits
        {
            Basic = new() { Flags = 0x2000 | 0x0008 | 0x0100, ActiveProcessLimit = 1 },
            ProcessMemoryLimit = 768 * 1024 * 1024
        };
        if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
            throw new Win32Exception();

        using var process = Process.Start(start) ?? throw new InvalidOperationException("The local worker could not start.");
        try
        {
            if (!AssignProcessToJobObject(job, process.SafeHandle)) throw new Win32Exception();
            var output = ReadBoundedAsync(process.StandardOutput.BaseStream, maximumOutput, token);
            var error = ReadBoundedAsync(process.StandardError.BaseStream, 16 * 1024, token);
            var send = SendAsync(process, input, token, lengthPrefixed);
            var exit = process.WaitForExitAsync(token);
            var pending = new List<Task> { output, error, send, exit };
            try
            {
                while (pending.Count != 0)
                {
                    var completed = await Task.WhenAny(pending).WaitAsync(token).ConfigureAwait(false);
                    pending.Remove(completed);
                    await completed.ConfigureAwait(false);
                }
            }
            catch
            {
                await limit.CancelAsync().ConfigureAwait(false);
                foreach (var task in pending) _ = ObserveAsync(task);
                throw;
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"The local worker failed (exit {process.ExitCode}).");
            return await output.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The local worker timed out.");
        }
        finally
        {
            // Closing the job terminates the assigned process even if cancellation arrived during stdin.
            job.Dispose();
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch { /* The initiating failure is surfaced by RunAsync. */ }
    }

    private static async Task SendAsync(Process process, byte[] input, CancellationToken token, bool lengthPrefixed)
    {
        await using var stream = process.StandardInput.BaseStream;
        if (lengthPrefixed)
        {
            var length = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, input.Length);
            await stream.WriteAsync(length, token).ConfigureAwait(false);
        }
        await stream.WriteAsync(input, token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximum, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var length = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (length == 0) return output.ToArray();
            if (output.Length + length > maximum)
                throw new InvalidDataException("The local worker exceeded its output limit.");
            output.Write(buffer, 0, length);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits limits, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
