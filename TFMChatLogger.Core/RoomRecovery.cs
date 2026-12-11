using System.Security.Cryptography;

namespace TFMChatLogger.Core;

public sealed record RoomRecoveryWindow(long DeletedThrough, IReadOnlyList<JournalMessage> LiveRows);
public sealed record RoomRecoveryGap(JournalMessage Older, JournalMessage Newer, IReadOnlyList<ParsedChatMessage> Rows,
    DateTimeOffset SnapshotAt);

public interface IRoomRecoveryStore
{
    RoomRecoveryWindow? LoadRoomRecoveryWindow(long sessionId);
    int SaveRoomRecoveryGap(RoomRecoveryGap gap, long deletedThrough, Func<bool> captureStillAllowed);
}

internal sealed class RoomRecovery(IRoomRecoveryStore store, long previousLiveId)
{
    private const int MaxRows = 80;
    private Dictionary<(long, long), Evidence> _pending = [];
    private readonly HashSet<(long, long)> _settled = [];
    private long _anchorFloor = previousLiveId;
    private long _deletionBoundary;
    private bool _continuityInterrupted;
    internal bool CanJoinHeldInterval => !_continuityInterrupted;

    private sealed record Evidence(byte[] CropHash, ParsedChatMessage[] Rows);

    internal void ResetEvidence(bool interrupted = false)
    {
        _pending.Clear();
        _continuityInterrupted |= interrupted;
    }

    internal int Observe(long sessionId, RecognitionDiagnostic diagnostic, IReadOnlyList<ParsedChatMessage> rows,
        bool liveAppend, bool preserveEvidence, Func<bool> captureStillAllowed)
    {
        if (!diagnostic.RecognitionPerformed || diagnostic.Error is not null ||
            !diagnostic.CaptureAvailable || diagnostic.RoomRows is null || diagnostic.PreviewPng is not { Length: > 0 } crop)
        {
            if (!preserveEvidence) ResetEvidence();
            return 0;
        }

        var hasRoomNotice = rows.Any(row => row.Status == ParsingStatus.SystemNotification &&
            ChatMessageParser.IsRoomEntryNotice(row.Message));
        if (hasRoomNotice) ResetEvidence(interrupted: true);
        if (!liveAppend && preserveEvidence) return 0;
        var previous = _pending;
        _pending = [];
        if (!liveAppend || !captureStillAllowed() || store.LoadRoomRecoveryWindow(sessionId) is not { } window)
            return 0;
        if (_continuityInterrupted)
        {
            // Start a new anchor range after a capture interruption or room transition.
            if (window.LiveRows is [.., var last]) _anchorFloor = Math.Max(_anchorFloor, last.Id);
            _continuityInterrupted = hasRoomNotice;
            return 0;
        }
        if (_deletionBoundary != window.DeletedThrough)
        {
            _deletionBoundary = window.DeletedThrough;
            previous = [];
        }

        var journal = window.LiveRows;
        if (rows.Count is < 3 or > MaxRows || rows.Any(row => row.Position is null) ||
            journal is not [.., var latest] || !Matches(rows[^1], latest) ||
            rows.Zip(rows.Skip(1)).Any(pair => pair.First.Position!.Top >= pair.Second.Position!.Top)) return 0;
        var matches = rows.Select(row => journal.Select((entry, index) => (entry, index))
            .Where(item => Matches(row, item.entry)).Take(2).ToArray()).ToArray();
        var anchors = Enumerable.Range(0, rows.Count).Where(index => matches[index].Length == 1 &&
            rows.Count(row => Matches(row, matches[index][0].entry)) == 1).ToArray();
        if (anchors.Zip(anchors.Skip(1)).Any(pair => matches[pair.First][0].index >= matches[pair.Second][0].index)) return 0;

        var cropHash = SHA256.HashData(crop);
        var recovered = 0;
        foreach (var (left, right) in anchors.Zip(anchors.Skip(1)))
        {
            if (right - left < 2) continue;
            var older = matches[left][0];
            var newer = matches[right][0];
            var key = (older.entry.Id, newer.entry.Id);
            if (_settled.Contains(key) || newer.index != older.index + 1 ||
                older.entry.Id <= Math.Max(window.DeletedThrough, _anchorFloor)) continue;
            var candidates = rows.Skip(left + 1).Take(right - left - 1).ToArray();
            if (!candidates.All(VerifiedRoom) || candidates.Any(row => journal.Any(entry => Matches(row, entry)))) continue;
            if (previous.TryGetValue(key, out var first) && !cropHash.AsSpan().SequenceEqual(first.CropHash))
            {
                _settled.Add(key);
                // Conflicting observations require manual review. This build provides no save path for them.
                if (first.Rows.Length == candidates.Length && first.Rows.Zip(candidates).All(pair =>
                        pair.First.Username == pair.Second.Username && pair.First.Message == pair.Second.Message))
                {
                    recovered += store.SaveRoomRecoveryGap(new(older.entry, newer.entry, candidates, diagnostic.Timestamp),
                        window.DeletedThrough, captureStillAllowed);
                }
                continue;
            }
            _pending[key] = new(cropHash, candidates);
        }
        return recovered;
    }

    internal static bool VerifiedRoom(ParsedChatMessage row) => row is
        { Channel: ChatChannel.Room, Direction: null, Recipient: null, Status: ParsingStatus.Parsed,
          Visual: not null, HasUnverifiedContinuation: false } && !string.IsNullOrWhiteSpace(row.Username) &&
        !string.IsNullOrWhiteSpace(row.Message);

    private static bool Matches(ParsedChatMessage row, JournalMessage entry) => VerifiedRoom(row) &&
        entry.Channel == ChatChannel.Room && entry.Direction is null && entry.Recipient is null &&
        row.Username == entry.Sender && row.Message == (entry.OriginalRecognizedText ?? entry.Message);
}
