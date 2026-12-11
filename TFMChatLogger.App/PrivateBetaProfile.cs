using System.IO;

namespace TFMChatLogger.App;

internal static class PrivateBetaProfile
{
#if WOODEN_INTERFACE
    internal const string InstanceId = "wooden-gameplay-beta";
    internal const string DirectoryName = "TFMChatLogger.WoodenGameplay";
    internal const string WindowTitle = "TFM Chat Logger · Gameplay Beta";
#else
    internal const string InstanceId = "private-beta-02";
    internal const string DirectoryName = "TFMChatLogger.PrivateBeta02";
    internal const string WindowTitle = "TFM Chat Logger · Private Beta 02";
#endif

    internal static string OpenDatabasePath()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(localData))
            throw new InvalidOperationException("The private beta could not locate your local data folder.");
        var directory = Directory.CreateDirectory(Path.Combine(localData, DirectoryName));
        RejectLink(directory.FullName);
        var path = Path.Combine(directory.FullName, "tfm-chat-logger.db");
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" }) RejectLink(path + suffix);
        return path;
    }

    private static void RejectLink(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("The private beta journal and its folder must be local files, with no redirects.");
        }
        catch (FileNotFoundException) { }
    }
}
