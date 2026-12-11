using System.Windows;
using Brush = System.Windows.Media.Brush;

namespace TFMChatLogger.App;

public sealed class JournalContextMenu : System.Windows.Controls.ContextMenu
{
    private static readonly string[] Palette = ["PanelBrush", "TextBrush", "LineBrush", "HoverBrush", "MutedBrush"];

    protected override void OnOpened(RoutedEventArgs e)
    {
        // A closed popup lives outside the window's resource tree and can miss
        // a theme change. Resolve the current palette from its owner on open.
        foreach (var key in Palette)
        {
            var resource = (PlacementTarget as FrameworkElement)?.TryFindResource(key) ??
                System.Windows.Application.Current?.TryFindResource(key);
            if (resource is not null) Resources[key] = resource;
        }
        if (Resources["PanelBrush"] is Brush panel) SetCurrentValue(BackgroundProperty, panel);
        if (Resources["TextBrush"] is Brush text) SetCurrentValue(ForegroundProperty, text);
        if (Resources["LineBrush"] is Brush line) SetCurrentValue(BorderBrushProperty, line);
        base.OnOpened(e);
    }
}
