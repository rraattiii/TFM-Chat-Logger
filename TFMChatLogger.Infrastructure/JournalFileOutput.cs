using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace TFMChatLogger.Infrastructure;

public static class JournalFileOutput
{
    public static string NewDestination(string destination, string databasePath)
    {
        var path = Path.GetFullPath(destination);
        var database = Path.GetFullPath(databasePath);
        if (path.Equals(database, StringComparison.OrdinalIgnoreCase) ||
            new[] { "-wal", "-shm", "-journal" }.Any(suffix => path.Equals(database + suffix, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Choose a file outside the active journal and its transaction files.");
        if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.Length < 3 || path[1] != ':' || path.AsSpan(2).Contains(':') ||
            Path.GetFileName(path).EndsWith('.') || Path.GetFileName(path).EndsWith(' ')))
            throw new InvalidOperationException("Choose an ordinary file on a local drive.");
        CheckParentFolders(path);
        if (OperatingSystem.IsWindows() && SameDatabaseDirectory(path, database))
        {
            var name = Path.GetFileName(path);
            var live = Path.GetFileName(database);
            if (new[] { "", "-wal", "-shm", "-journal" }.Any(suffix => name.Equals(live + suffix, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Choose a file outside the active journal and its transaction files.");
        }
        if (File.Exists(path) || Directory.Exists(path))
            throw new InvalidOperationException("Choose an unused filename. Existing files are preserved.");
        return path;
    }

    private static bool SameDatabaseDirectory(string destination, string database) =>
        FinalFolder(Path.GetDirectoryName(destination)!).Equals(FinalFolder(Path.GetDirectoryName(database)!),
            StringComparison.OrdinalIgnoreCase);

    private static string FinalFolder(string folder)
    {
        const uint readAttributes = 0x80;
        const uint backupSemantics = 0x02000000;
        using var handle = CreateFile(folder, readAttributes, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception();
        var path = new StringBuilder(32_768);
        var length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, 0);
        if (length == 0 || length >= path.Capacity) throw new Win32Exception();
        return path.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        IntPtr attributes, FileMode disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    public static void WriteNew(string destination, Action<FileStream> write)
    {
        var folder = Path.GetDirectoryName(destination)!;
        var staging = Path.Combine(folder, $".tfm-write-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                write(output);
                output.Flush(flushToDisk: true);
            }
            CheckParentFolders(destination);
            File.Move(staging, destination, overwrite: false);
            created = false;
        }
        finally
        {
            if (created) File.Delete(staging);
        }
    }

    private static void CheckParentFolders(string path)
    {
        for (var folder = new DirectoryInfo(Path.GetDirectoryName(path)!); folder is not null; folder = folder.Parent)
        {
            var attributes = File.GetAttributes(folder.FullName);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || !attributes.HasFlag(FileAttributes.Directory))
                throw new InvalidOperationException("Choose a folder without Windows links or junctions.");
        }
    }
}
