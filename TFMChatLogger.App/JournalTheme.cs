using System.Windows;

namespace TFMChatLogger.App;

public static class JournalTheme
{
    public static void Apply()
    {
        var dictionaries = System.Windows.Application.Current?.Resources.MergedDictionaries;
        if (dictionaries is not { Count: > 0 }) return;
#if WOODEN_INTERFACE
        var supporting = new Uri("/TFMChatLogger.App;component/Review/WoodenSupportingControls.xaml", UriKind.Relative);
        if (!dictionaries.Any(dictionary => dictionary.Source == supporting))
            dictionaries.Add(new ResourceDictionary { Source = supporting });
#endif
        var source = new Uri("/TFMChatLogger.App;component/Themes/WoodenPalette.xaml", UriKind.Relative);
        var current = dictionaries[0];
        if (current.Source == source && current.MergedDictionaries.Count > 0) return;

        var palette = current.Source == source ? current : new ResourceDictionary { Source = source };
        try
        {
            palette.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml")
            });
        }
        catch (Exception exception) when (exception is System.IO.IOException or System.Windows.Markup.XamlParseException or InvalidOperationException)
        {
            System.Diagnostics.Trace.TraceWarning("Fluent theme unavailable: {0}", exception.Message);
        }
        if (!ReferenceEquals(current, palette)) dictionaries[0] = palette;
    }
}
