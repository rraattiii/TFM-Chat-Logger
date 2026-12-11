using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace TFMChatLogger.App;

internal static class TrustedOcrPackage
{
    private static readonly Lazy<Dictionary<string, string>> Manifest = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("TfmOcrFiles.json")
            ?? throw new InvalidOperationException("The pinned OCR manifest is unavailable.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException("The pinned OCR manifest is empty.");
    });

    internal static IDisposable Verify(string directory)
    {
        var approved = Manifest.Value;
        var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var handles = new List<FileStream>();
        try
        {
            CheckDirectory(directory);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var name = Path.GetFileName(path);
                if (name.Equals("tessdata", StringComparison.OrdinalIgnoreCase))
                {
                    CheckDirectory(path);
                    foreach (var data in Directory.EnumerateFileSystemEntries(path))
                        CheckFile(data, "tessdata/" + Path.GetFileName(data));
                }
                else CheckFile(path, name);
            }
            if (observed.Count != approved.Count)
                throw new InvalidDataException("The pinned OCR package is incomplete.");
            return new PackageLease(handles);
        }
        catch
        {
            foreach (var handle in handles) handle.Dispose();
            throw;
        }

        void CheckFile(string path, string name)
        {
            if (!approved.TryGetValue(name, out var hash) || !observed.Add(name) ||
                (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("The OCR folder contains an unexpected file.");
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            handles.Add(file);
            if (file.Length > 100_000_000 || !Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An OCR component failed its integrity check.");
        }
    }

    private static void CheckDirectory(string directory)
    {
        var attributes = File.GetAttributes(directory);
        if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The OCR folder must be an ordinary directory.");
    }

    internal static ProcessStartInfo CreateStartInfo(string directory)
    {
        var start = new ProcessStartInfo(Path.Combine(directory, "tesseract.exe"))
        {
            WorkingDirectory = directory, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        start.Environment.Clear();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["SystemRoot"] = windows;
        start.Environment["WINDIR"] = windows;
        start.Environment["PATH"] = Environment.SystemDirectory;
        start.Environment["OMP_THREAD_LIMIT"] = "1";
        foreach (var argument in new[] { "stdin", "stdout", "--tessdata-dir", Path.Combine(directory, "tessdata"),
            "-l", "eng", "--psm", "6" })
            start.ArgumentList.Add(argument);
        return start;
    }

    private sealed class PackageLease(List<FileStream> files) : IDisposable
    {
        public void Dispose()
        {
            foreach (var file in files) file.Dispose();
        }
    }
}
