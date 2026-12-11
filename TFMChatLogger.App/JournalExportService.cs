using System.Text;
using System.Text.Json;
using System.IO;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.App;

public static class JournalExportService
{
    public static int Export(IJournalBrowserStore store, string? conversationKey, string destinationPath, string format,
        ChatChannel? channel = null)
    {
        format = format.ToUpperInvariant();
        if (format is not ("TXT" or "CSV" or "JSON")) throw new ArgumentException("Choose TXT, CSV, or JSON.", nameof(format));
        var recoveryEnabled = store is SqliteJournalStore { RoomRecoveryEnabled: true };
        var destination = JournalFileOutput.NewDestination(destinationPath, store.DatabasePath);
        var count = 0;
        JournalFileOutput.WriteNew(destination, stream =>
        {
            using var writer = format == "JSON" ? new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }) : null;
            using var text = format == "JSON" ? null : new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            if (format == "JSON") writer!.WriteStartArray();
            if (format == "CSV") text!.WriteLine("Id,SessionId,Sender,Recipient,Message,OriginalRecognizedText,ObservedAt,Channel,Direction,RecognitionStatus,IsCorrected,IsBookmarked,CorrectedSender"
                + (recoveryEnabled ? ",EstimatedAt,RecoveredAt" : ""));

            var query = new JournalSearch(ConversationKey: conversationKey, Channel: channel, PageSize: 500);
            var first = store.Search(query);
            var pages = Math.Max(1, (int)Math.Ceiling(first.TotalCount / 500.0));
            for (var page = pages - 1; page >= 0; page--)
            {
                var result = page == 0 ? first : store.Search(query with { Page = page });
                foreach (var message in result.Messages)
                {
                    if (format == "JSON") JsonSerializer.Serialize(writer!, message);
                    else if (format == "CSV") text!.WriteLine(string.Join(",", new[]
                    {
                        message.Id.ToString(), message.SessionId.ToString(), message.Sender, message.Recipient,
                        message.Message, message.OriginalRecognizedText, message.ObservedAt.ToString("O"),
                        message.Channel?.ToString(), message.Direction?.ToString(), message.RecognitionStatus.ToString(),
                        message.IsCorrected.ToString(), message.IsBookmarked.ToString(), message.CorrectedSender
                    }.Concat(recoveryEnabled ? [message.Recovery?.EstimatedAt?.ToString("O"), message.Recovery?.RecoveredAt.ToString("O")] : [])
                        .Select(Csv)));
                    else
                    {
                        var sender = message.CorrectedSender is null ? message.Sender ?? "Unknown" :
                            $"{message.CorrectedSender} (OCR username: {message.Sender ?? "Unknown"})";
                        var time = message.Recovery is { } recovery
                            ? $"{(recovery.EstimatedAt is { } estimate ? $"{estimate:O} estimated" : "time unknown")}; recovered {recovery.RecoveredAt:O}"
                            : $"{message.ObservedAt:O}";
                        text!.WriteLine($"[{time}] [{message.Channel}] {sender} → {message.Recipient ?? "?"}: {message.Message} (OCR {(message.IsCorrected ? "corrected; original: " + message.OriginalRecognizedText : "unverified")})");
                    }
                    count++;
                }
            }
            if (format == "JSON") { writer!.WriteEndArray(); writer.Flush(); }
            text?.Flush();
        });
        return count;
    }

    private static string Csv(string? value)
    {
        value ??= "";
        if (value.Length > 0 && "=+-@\t\r\n".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
