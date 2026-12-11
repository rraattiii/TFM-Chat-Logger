using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TFMChatLogger.App;

public static class JournalTheme
{
    public static void Apply(bool light)
    {
        var dictionaries = System.Windows.Application.Current?.Resources.MergedDictionaries;
        if (dictionaries is not { Count: > 0 }) return;
        var name = light ? "Light" : "Dark";
#if WOODEN_INTERFACE
        var paletteName = light ? name : "WoodenPalette";
        var supporting = new Uri("/TFMChatLogger.App;component/Review/WoodenSupportingControls.xaml", UriKind.Relative);
        if (!dictionaries.Any(dictionary => dictionary.Source == supporting))
            dictionaries.Add(new ResourceDictionary { Source = supporting });
#else
        var paletteName = name;
#endif
        var source = new Uri($"/TFMChatLogger.App;component/Themes/{paletteName}.xaml", UriKind.Relative);
        var current = dictionaries[0];
        if (current.Source == source && current.MergedDictionaries.Count > 0) return;

        var palette = current.Source == source ? current : new ResourceDictionary { Source = source };
        try
        {
            palette.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{name}.xaml")
            });
        }
        catch (Exception exception) when (exception is System.IO.IOException or System.Windows.Markup.XamlParseException or InvalidOperationException)
        {
            System.Diagnostics.Trace.TraceWarning("Fluent theme unavailable: {0}", exception.Message);
        }
        if (!ReferenceEquals(current, palette)) dictionaries[0] = palette;
    }
}

public sealed class SectionHeaderVisibility : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Equals(value, "Overview") ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        System.Windows.Data.Binding.DoNothing;
}
