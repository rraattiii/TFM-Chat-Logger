using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace TFMChatLogger.App;

public static class SearchHighlightBehavior
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string),
        typeof(SearchHighlightBehavior), new PropertyMetadata("", OnChanged));
    public static readonly DependencyProperty QueryProperty = DependencyProperty.RegisterAttached("Query", typeof(string),
        typeof(SearchHighlightBehavior), new PropertyMetadata("", OnChanged));
    public static string GetText(DependencyObject target) => (string)target.GetValue(TextProperty);
    public static void SetText(DependencyObject target, string value) => target.SetValue(TextProperty, value);
    public static string GetQuery(DependencyObject target) => (string)target.GetValue(QueryProperty);
    public static void SetQuery(DependencyObject target, string value) => target.SetValue(QueryProperty, value);

    private static void OnChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not TextBlock block) return;
        block.Inlines.Clear();
        var text = GetText(block) ?? "";
        var query = GetQuery(block)?.Trim() ?? "";
        if (query.Length == 0) { block.Inlines.Add(new Run(text)); return; }
        var start = 0;
        while (start < text.Length)
        {
            var index = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0) { block.Inlines.Add(new Run(text[start..])); break; }
            if (index > start) block.Inlines.Add(new Run(text[start..index]));
            var hit = new Run(text.Substring(index, query.Length)) { FontWeight = FontWeights.SemiBold };
            hit.SetResourceReference(TextElement.BackgroundProperty, "SelectionBrush");
            hit.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
            block.Inlines.Add(hit);
            start = index + query.Length;
        }
    }
}
