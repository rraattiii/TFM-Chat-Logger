namespace TFMChatLogger.App;

public static class AppLaunchPolicy
{
    // The startup entry uses --tray; an explicit tray shortcut can use it too.
    // A normal shortcut launch explicitly requests the main interface, even when another instance exists.
    public static bool ShouldOpenWindow(IEnumerable<string> arguments) =>
        !arguments.Contains("--tray", StringComparer.OrdinalIgnoreCase);
}
