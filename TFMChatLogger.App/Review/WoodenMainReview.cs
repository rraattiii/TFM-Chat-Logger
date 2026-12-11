#if WOODEN_INTERFACE
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using MenuItem = System.Windows.Controls.MenuItem;
using ScrollViewer = System.Windows.Controls.ScrollViewer;
using TabControl = System.Windows.Controls.TabControl;

namespace TFMChatLogger.App;

internal static class WoodenMainReview
{
    internal static void ReportStartupError(string[] args, Exception exception)
    {
        var argument = Array.IndexOf(args, "--capture-review");
        if (argument < 0 || argument + 1 >= args.Length) return;
        var directory = args[argument + 1];
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "capture-error.txt"), exception.ToString());
    }

    public static async Task CaptureAsync(MainWindow window, MainViewModel model, string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            var browser = model.Browser;
            browser.EnableAsyncReads = false;
            await LayoutAsync();
            Verify(browser.Messages.Count == 17 && browser.Conversations.Any(row => row.Section == "Favorites")
                && browser.Conversations.Any(row => row.Section == "Bookmarks")
                && browser.Conversations.Any(row => row.Section == "Unknown recipients"), "Seeded journal and conversation groups");
            Verify(!model.CanChangeStartup && !model.IsCaptureActive, "Offline review isolation");
            Verify(Find<ComboBox>("ChannelFilter").IsVisible && !Find<ToggleButton>("FiltersToggle").IsChecked.GetValueOrDefault()
                && Find<Button>("SettingsNav").IsVisible && !Find<Button>("JournalNav").IsVisible,
                "Channel and settings are available without opening additional controls");
            Verify(!Find<Button>("MainMessageActions").IsVisible, "Message actions are contextual");
            Verify(Find<ListBox>("MessageList").ActualHeight > 380, "Transcript has room for multiple visible messages");
            Save(window, "journal.png");

            var options = Find<Button>("ConversationOptions");
            Click(options);
            await LayoutAsync();
            var optionsMenu = options.ContextMenu;
            Verify(optionsMenu.IsOpen && optionsMenu.Items.OfType<MenuItem>().Any(item => item.Items.Count == 3),
                "Conversation options and export formats");
            optionsMenu.IsOpen = false;

            browser.SelectedConversation = browser.Conversations.Single(row => row.Key == "private:Juniper");
            Verify(browser.Messages.Count == 9 && browser.HasConversation, "Individual conversation");
            Find<ToggleButton>("FiltersToggle").IsChecked = true;
            browser.SearchText = "lantern";
            browser.SelectedChannel = "Private";
            browser.Search();
            Verify(browser.Messages.Count == 3, "Search and channel filter");
            await LayoutAsync();
            Save(window, "journal-filters.png");
            browser.ClearSearch();
            Find<ToggleButton>("FiltersToggle").IsChecked = false;

            browser.SelectedMessage = browser.Messages.Single(message => message.ShortStatus == "Edited");
            var selected = browser.SelectedMessage;
            var actions = Find<Button>("MainMessageActions");
            await LayoutAsync();
            Click(actions);
            await LayoutAsync();
            var menu = actions.ContextMenu;
            Verify(actions.IsEnabled && menu.IsOpen && ReferenceEquals(menu.DataContext, selected) &&
                menu.Items.OfType<MenuItem>().Count() == 5, "Message actions and selection binding");
            if (menu.Template.FindName("MenuSurface", menu) is FrameworkElement surface)
                Save(surface, "message-actions.png");
            menu.IsOpen = false;
            var before = selected.Record.IsBookmarked;
            browser.ToggleBookmark();
            Verify(browser.Messages.Single(message => message.Record.Id == selected.Record.Id).Record.IsBookmarked != before,
                "Bookmark action changes the fictional journal");
            browser.SelectedMessage = browser.Messages.Single(message => message.Record.Id == selected.Record.Id);
            browser.ToggleBookmark();
            browser.SelectedMessage = browser.Messages.Single(message => message.Record.Id == selected.Record.Id);
            window.OpenSampleInspector();
            await LayoutAsync();
            Verify(Find<FrameworkElement>("Inspector").IsVisible && selected.OriginalText != selected.Record.Message,
                "Inspector and original OCR");
            Save(window, "journal-inspector.png");

            var pause = Find<Button>("RecordingPause");
            pause.Command.Execute(null);
            await LayoutAsync();
            Verify(model.IsPaused && Equals(pause.Content, "Resume") && !model.IsCaptureActive, "Recording pause");
            pause.Command.Execute(null);
            await LayoutAsync();
            Verify(!model.IsPaused && Equals(pause.Content, "Pause") && !model.IsCaptureActive, "Recording resume");

            window.ShowPage(1);
            var settings = Find<TabControl>("SettingsTabs");
            settings.SelectedIndex = 0;
            await LayoutAsync();
            Verify(Find<Button>("JournalNav").IsVisible && !Find<Button>("SettingsNav").IsVisible &&
                Find<Button>("CaptureConsentButton").IsVisible && Find<FrameworkElement>("AutomaticRecordingCheck").IsVisible,
                "Recording and consent settings");
            Save(window, "settings.png");
            var help = Find<ToggleButton>("HowItWorksToggle");
            Verify(help.IsVisible && !Find<FrameworkElement>("HowItWorksPanel").IsVisible, "Help starts collapsed");
            help.IsChecked = true;
            await LayoutAsync();
            Verify(Find<FrameworkElement>("HowItWorksPanel").IsVisible, "Settings help opens inline");
            Save(window, "how-it-works.png");
            help.IsChecked = false;
            settings.SelectedIndex = 1;
            await LayoutAsync();
            var confirmation = new WoodenConfirmation(window, "Delete all chat history",
                "Delete saved chat and conversation favorites? Settings and game session dates will be kept. Exports and backups are separate files.");
            var cancelDefault = false;
            confirmation.Loaded += (_, _) => confirmation.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    cancelDefault = ((Button)confirmation.FindName("Cancel")).IsDefault;
                    Save(confirmation, "parchment-confirmation.png");
                }
                finally { confirmation.Close(); }
            });
            Verify(confirmation.ShowDialog() != true && cancelDefault &&
                File.Exists(Path.Combine(directory, "parchment-confirmation.png")), "Parchment confirmation cancels safely");

            settings.SelectedIndex = 2;
            await LayoutAsync();
            Save(window, "diagnostics.png");
            Click(Find<Button>("OpenOcrTestButton"));
            var ocr = await FindOpenWindowAsync<OcrTestWindow>();
            await LayoutAsync();
            Verify(ocr.Icon == window.Icon && Equals(ocr.Background, ocr.FindResource("BackgroundBrush")),
                "OCR Test uses the wooden palette and application icon");
            Save(ocr, "ocr-test.png");
            ((ScrollViewer)ocr.Content).ScrollToEnd();
            await LayoutAsync();
            Save(ocr, "ocr-results.png");
            ocr.Close();

            Click(Find<Button>("OpenDetailedJournalButton"));
            var journal = await FindOpenWindowAsync<JournalWindow>();
            var conversationFilter = (ComboBox)journal.FindName("JournalConversationFilter");
            await WaitForAsync(() => conversationFilter.Items.Contains("All messages"));
            conversationFilter.SelectedItem = "All messages";
            await LayoutAsync();
            Verify(journal.Icon == window.Icon && Equals(journal.Background, ocr.Background), "Detailed journal shares the wooden palette");
            Save(journal, "detailed-journal.png");
            journal.Close();

            settings.SelectedIndex = 0;
            model.ChangeCaptureConsentCommand.Execute(null);
            await WaitForAsync(() => model.CanChangeCaptureConsent);
            Verify(!model.HasAcceptedConsent && !model.IsCaptureActive, "Withdrawal leaves capture disabled");
            model.ChangeCaptureConsentCommand.Execute(null);
            await LayoutAsync();
            Verify(Find<CheckBox>("CaptureConsentCheck").IsVisible && !Find<Button>("ContinueConsentButton").IsEnabled,
                "Consent prompt requires explicit confirmation");
            Save(window, "consent.png");
            Find<CheckBox>("CaptureConsentCheck").IsChecked = true;
            Find<Button>("ContinueConsentButton").Command.Execute(null);
            await LayoutAsync();
            Verify(model.HasAcceptedConsent && !model.RecordingEnabled && !model.IsCaptureActive,
                "Renewed capture consent leaves journal recording off");

            window.ShowPage(0);
            Click(Find<Button>("CloseInspectorButton"));
            browser.SelectedConversation = browser.Conversations.Single(row => row.Key == "");
            window.Width = 740;
            window.Height = 560;
            await LayoutAsync();
            Verify(Find<Button>("ShowSidebarButton").IsVisible && Find<ListBox>("MessageList").ActualWidth > 450, "Compact layout");
            Save(window, "journal-compact.png");
            SaveTray();
            File.WriteAllText(Path.Combine(directory, "verification.txt"), "Wooden main-window review passed. Fictional SQLite only.");
            window.RequestExit(0);
        }
        catch (Exception exception)
        {
            File.WriteAllText(Path.Combine(directory, "capture-error.txt"), exception.ToString());
            window.RequestExit(1);
        }

        T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        Task LayoutAsync() => window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle).Task;

        async Task<T> FindOpenWindowAsync<T>() where T : Window
        {
            T? opened = null;
            await WaitForAsync(() => (opened = System.Windows.Application.Current.Windows.OfType<T>().SingleOrDefault()) is { IsVisible: true });
            return opened!;
        }

        void SaveTray()
        {
            var menu = window.ReviewTrayMenu;
            Verify(menu.Items.Count == 4 && menu.Items[1].Text == "Open" && menu.Items[3].Text == "Exit",
                "Tray menu keeps its existing actions");
            if (System.Windows.Forms.SystemInformation.HighContrast) return;
            Verify(menu.Renderer is WoodenTrayStyle, "Tray menu uses the wooden palette");
            var anchor = window.PointToScreen(new System.Windows.Point(12, 30));
            menu.Show((int)anchor.X, (int)anchor.Y);
            try
            {
                using var bitmap = new System.Drawing.Bitmap(menu.Width, menu.Height);
                menu.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(Path.Combine(directory, "tray.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            finally { menu.Close(); }
        }

        void Save(FrameworkElement view, string name)
        {
            var content = view is Window { Content: FrameworkElement root } ? root : view;
            var dpi = VisualTreeHelper.GetDpi(content);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, name));
            encoder.Save(file);
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(4)) await Task.Delay(25);
        Verify(condition(), "Wait for review control");
    }

    private static void Verify(bool condition, string action)
    {
        if (!condition) throw new InvalidOperationException($"Wooden main-window review failed: {action}.");
    }

}
#endif
