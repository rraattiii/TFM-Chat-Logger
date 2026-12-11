using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TFMChatLogger.Core;

namespace TFMChatLogger.App;

internal static class ReviewFixture
{
    public static void Seed(ISettingsStore settings, IGameSessionStore sessions, IJournalBrowserStore journal)
    {
        settings.Save(new AppSettings(HasAcceptedConsent: true));
        var start = new DateTimeOffset(2026, 12, 10, 19, 38, 0, TimeSpan.FromHours(4));
        long session = sessions.Add(new GameSession(0, start.AddDays(-2), start.AddHours(1)));
        int sequence = 0;
        long Add(string sender, string text, DateTimeOffset at, ChatChannel? channel,
            ChatDirection? direction = null, string? partner = null, string? recipient = null,
            ParsingStatus status = ParsingStatus.Parsed) =>
            journal.AddIfNew(new JournalMessage(0, session, sender, recipient, text, at, channel,
                direction, status, partner, recipient is null ? RecipientSource.Unknown : RecipientSource.Visible,
                $"ui-review-{++sequence}"));

        long Whisper(string text, DateTimeOffset at, bool sent = false, ParsingStatus status = ParsingStatus.Parsed) =>
            Add(sent ? "Aster" : "Juniper", text, at, ChatChannel.Whisper,
                sent ? ChatDirection.Outgoing : ChatDirection.Incoming, "Juniper", sent ? "Juniper" : "Aster", status);

        Whisper("That bridge route is much easier if you jump from the second plank.", start.AddDays(-1), true);
        Whisper("I found it! Thanks for marking the spot.", start.AddDays(-1).AddMinutes(1));
        Whisper("Are we still meeting at the lantern room before the race?", start);
        Whisper("Yes, meet by the blue lantern. I'll bring the map we drew yesterday.", start.AddMinutes(1), true);
        var edited = Whisper("Good plan. I think the Iower path is faster when the bridge is crowded.", start.AddMinutes(3));
        journal.CorrectMessage(edited, "Good plan. I think the lower path is faster when the bridge is crowded.");
        Whisper("Let's try both routes once and compare tirnes.", start.AddMinutes(4), true, ParsingStatus.Unrecognized);
        Whisper("I’ll ask the others to wait at the fork. Meet you there in five?", start.AddMinutes(5));
        Whisper("Five works. Save me a spot on the left!", start.AddMinutes(6), true);
        Whisper("Done. The lantern room is quiet now, so this should be a good practice run.", start.AddMinutes(7));

        Add("Milo", "The snow course is open for practice.", start.AddMinutes(9), ChatChannel.Room);
        Add("SableLeafNavigator", "I left the route notes in the tribe room.\nCheck the second page.", start.AddMinutes(8), ChatChannel.Tribe);
        Add("Iris", "Wait for the green light before jumping.", start.AddMinutes(6), ChatChannel.Room);
        Add("Clover", "One more round before I go!", start.AddMinutes(4), ChatChannel.Room);
        Add("Noor", "The shortcut works both ways.", start.AddMinutes(1), ChatChannel.Room);
        Add("Oren", "See you at the next map.", start.AddMinutes(-2), ChatChannel.Room);
        Add("Aster", "I’ll be at the entrance.", start.AddMinutes(-7), ChatChannel.Whisper, ChatDirection.Outgoing);
        var bookmark = Add("Pip", "The festival checkpoint is just past the red flag.", start.AddMinutes(-10), ChatChannel.Room);
        journal.SetFavorite("private:Juniper", true);
        journal.SetBookmarked(bookmark, true);
    }

    public static async Task CaptureAsync(MainWindow window, MainViewModel viewModel, string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            await WriteAsync("journal-dark.png");
            viewModel.UseLightTheme = true;
            var filters = (System.Windows.Controls.Primitives.ToggleButton)window.FindName("FiltersToggle");
            filters.IsChecked = true;
            await WriteAsync("journal-light.png");
            filters.IsChecked = false;
            viewModel.UseLightTheme = false;
            window.ShowPage(1);
            var settings = (System.Windows.Controls.TabControl)window.FindName("SettingsTabs");
            settings.SelectedIndex = 0;
            await WriteAsync("settings-general.png");
            settings.SelectedIndex = 1;
            await WriteAsync("settings-local-data.png");
            window.ShowPage(0);
            viewModel.Browser.SelectedMessage = viewModel.Browser.Messages.LastOrDefault();
            window.OpenSampleInspector();
            window.Width = 790;
            window.Height = 645;
            await WriteAsync("journal-compact.png");
            window.RequestExit(0);
        }
        catch (Exception exception)
        {
            File.WriteAllText(Path.Combine(directory, "capture-error.txt"), exception.ToString());
            window.RequestExit(1);
        }

        async Task WriteAsync(string name)
        {
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var content = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),
                (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, name));
            encoder.Save(file);
        }
    }

    internal sealed class OfflineGame : IProcessMonitor, IAutomaticChatRegionCapture
    {
        public bool IsGameRunning => false;
        public bool IsGameAvailable => false;
        public event EventHandler<bool>? GameRunningChanged { add { } remove { } }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<byte[]?> CaptureChatAsync(CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
        public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken cancellationToken) =>
            Task.FromException<byte[]>(new InvalidOperationException("Sample journal uses fictional data."));
    }
}
