using System.Text.RegularExpressions;

namespace TFMChatLogger.Core;

public enum ParsingStatus { Parsed, SystemNotification, Unrecognized }

// These are temporary diagnostic observations. Unknown identity and direction stay null.
public sealed record ParsedChatMessage(
    string? Username, string Message, DateTimeOffset ObservedAt,
    ChatChannel? Channel, ChatDirection? Direction, ParsingStatus Status,
    string? Recipient = null, string? ConversationUsername = null, bool HasUnverifiedContinuation = false,
    RoomRowVisual? Visual = null, ChatRowPosition? Position = null);

public sealed record ChatParseResult(IReadOnlyList<ParsedChatMessage> Messages, int UnrecognizedLineCount);

public sealed class ChatMessageParser
{
    // Verified against the player's supplied chat screenshot. The outgoing line
    // does not display a recipient; leave it unknown rather than infer one.
    private static readonly Regex VisibleOutgoingWhisper = new(
        @"^<\s*\[(?<self>[^\[\]\r\n]{1,40})\]\s+(?<message>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VisibleIncomingWhisper = new(
        @"^>\s*\[(?<sender>[^\[\]\r\n]{1,40})\]\s*\[(?<self>[^\[\]\r\n]{1,40})\]\s+(?<message>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Whisper = new(
        @"^Whisper\s+(?<direction>from|to)\s+\[(?<name>[^\[\]\r\n:]{1,40})\]\s*:\s*(?<message>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ChannelHeader = new(
        @"^\[(?<channel>Room|Tribe)\]\s*\[(?<name>[^\[\]\r\n:]{1,40})\]\s*:?\s*(?<message>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BracketHeader = new(
        @"^\[(?<name>[^\[\]\r\n:]{1,40})\]\s*:?\s+(?<message>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ColonHeader = new(
        @"^(?<name>[\p{L}\p{M}\p{N}_-]{1,40})\s*:\s+(?<message>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SystemLine = new(
        @"^(?:Cheese\s+(?:result|collected|gathered)\b|Thanks to .+, we gathered \d+ cheese!?$|(?:\*?\S+\s+)?is now your shaman, follow them!?$|Shaman\s+(?:announcement|is|has)\b|Room\s+announcement\b|Achievement\s+(?:unlocked|notification)\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RoomEntryNotice = new(
        @"^You just entered room \[[^\[\]\r\n]{1,64}\]\.(?:\s+Type /room\b|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsRoomEntryNotice(string text) => RoomEntryNotice.IsMatch(text);

    public ChatParseResult Parse(string? text, DateTimeOffset observedAt, bool allowUnverifiedContinuation = true,
        RoomRowEvidence? roomRows = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return new([], 0);
        var messages = new List<ParsedChatMessage>();
        var unrecognized = 0;
        var lastVerifiedRoomLine = -2;
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var raw = lines[index];
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var priorCount = messages.Count;
            var line = raw.Trim();
            Match match;
            if (SystemLine.IsMatch(line) || IsRoomEntryNotice(line))
            {
                messages.Add(new(null, line, observedAt, null, null, ParsingStatus.SystemNotification));
            }
            else if ((match = VisibleIncomingWhisper.Match(line)).Success)
            {
                var sender = match.Groups["sender"].Value.Trim();
                var self = match.Groups["self"].Value.Trim();
                messages.Add(new(sender, match.Groups["message"].Value.Trim(), observedAt,
                    ChatChannel.Whisper, ChatDirection.Incoming, ParsingStatus.Parsed, self, sender));
            }
            else if ((match = VisibleOutgoingWhisper.Match(line)).Success)
            {
                messages.Add(new(match.Groups["self"].Value.Trim(), match.Groups["message"].Value.Trim(),
                    observedAt, ChatChannel.Whisper, ChatDirection.Outgoing, ParsingStatus.Parsed));
            }
            else if ((match = Whisper.Match(line)).Success)
            {
                var name = match.Groups["name"].Value.Trim();
                var outgoing = match.Groups["direction"].Value.Equals("to", StringComparison.OrdinalIgnoreCase);
                messages.Add(new(outgoing ? null : name, match.Groups["message"].Value.Trim(), observedAt,
                    ChatChannel.Whisper, outgoing ? ChatDirection.Outgoing : ChatDirection.Incoming,
                    ParsingStatus.Parsed, outgoing ? name : null, name));
            }
            else if ((match = ChannelHeader.Match(line)).Success)
            {
                var channel = match.Groups["channel"].Value.Equals("Tribe", StringComparison.OrdinalIgnoreCase)
                    ? ChatChannel.Tribe : ChatChannel.Room;
                messages.Add(new(match.Groups["name"].Value.Trim(), match.Groups["message"].Value.Trim(),
                    observedAt, channel, null, ParsingStatus.Parsed));
            }
            else if ((match = BracketHeader.Match(line)).Success)
            {
                var verified = roomRows?.Headers.Contains(index) == true;
                messages.Add(new(match.Groups["name"].Value.Trim(), match.Groups["message"].Value.Trim(), observedAt,
                    verified ? ChatChannel.Room : null, null, ParsingStatus.Parsed,
                    Visual: verified ? roomRows?.VisualRows?.GetValueOrDefault(index) : null));
                if (verified) lastVerifiedRoomLine = index;
            }
            else if ((lastVerifiedRoomLine != index - 1 || roomRows?.Continuations.Contains(index) != true) &&
                     (match = ColonHeader.Match(line)).Success)
            {
                messages.Add(new(match.Groups["name"].Value.Trim(), match.Groups["message"].Value.Trim(),
                    observedAt, null, null, ParsingStatus.Parsed));
            }
            else if (messages.Count > 0 && messages[^1].Status == ParsingStatus.Parsed &&
                     line[0] is not ('<' or '>' or '[' or ']'))
            {
                var prior = messages[^1];
                var verified = prior.Channel == ChatChannel.Room && lastVerifiedRoomLine == index - 1 &&
                    roomRows?.Continuations.Contains(index) == true;
                if (verified || allowUnverifiedContinuation && char.IsWhiteSpace(raw[0]))
                    messages[^1] = prior with
                    {
                        Message = prior.Message + "\n" + line,
                        HasUnverifiedContinuation = prior.HasUnverifiedContinuation || !verified,
                        Visual = verified && prior.Visual is { } header &&
                            roomRows?.VisualRows?.GetValueOrDefault(index) is { } continuation
                            ? header with { InkFingerprint = unchecked(header.InkFingerprint * 1099511628211UL ^ continuation.InkFingerprint) }
                            : null
                    };
                else unrecognized++;
                if (verified) lastVerifiedRoomLine = index;
            }
            else unrecognized++;
            if (messages.Count > priorCount && roomRows?.Positions?.GetValueOrDefault(index) is { } position)
                messages[^1] = messages[^1] with { Position = position };
        }
        return new(messages, unrecognized);
    }
}

// Tracks visible sequence overlap, rather than discarding equal message text forever.
public sealed class ChatSnapshotTracker
{
    private const int MaxTrackedLines = 80;
    private const int MaxRecognitionGap = 2;
    private IReadOnlyList<ParsedChatMessage> _previous = [];
    public int DuplicateCount { get; private set; }

    public IReadOnlyList<ParsedChatMessage> Accept(ChatParseResult snapshot)
    {
        var current = snapshot.Messages;
        if (current.Count == 0) return []; // Empty/error OCR cannot erase the overlap anchor.
        var overlap = 0;
        for (var count = Math.Min(_previous.Count, current.Count); count > 0; count--)
        {
            if (Enumerable.Range(0, count).All(i => Same(_previous[_previous.Count - count + i], current[i])))
            { overlap = count; break; }
        }
        if (overlap < Math.Min(_previous.Count, current.Count) && current.Count <= MaxTrackedLines &&
            FindOverlapWithRecognitionErrors(current) is { } matches && matches.Count > overlap)
        {
            return MergeWithPrevious(current, matches);
        }
        DuplicateCount += overlap;
        _previous = current.TakeLast(MaxTrackedLines).ToArray();
        return current.Skip(overlap).ToArray();
    }

    // A letter misread or a skipped line must not make the rest of a visible
    // conversation look new. Require multiple unchanged lines in the same order
    // near the scroll boundary before reconciling a changed snapshot.
    private List<LineMatch>? FindOverlapWithRecognitionErrors(IReadOnlyList<ParsedChatMessage> current)
    {
        var lengths = new int[_previous.Count + 1, current.Count + 1];
        for (int old = _previous.Count - 1; old >= 0; old--)
            for (int next = current.Count - 1; next >= 0; next--)
                lengths[old, next] = Same(_previous[old], current[next])
                    ? 1 + lengths[old + 1, next + 1]
                    : Math.Max(lengths[old + 1, next], lengths[old, next + 1]);

        if (lengths[0, 0] < 2) return null;

        var anchors = new List<LineMatch>();
        for (int old = 0, next = 0; old < _previous.Count && next < current.Count;)
        {
            if (Same(_previous[old], current[next]))
                anchors.Add(new(old++, next++));
            else if (lengths[old + 1, next] >= lengths[old, next + 1])
                old++; // Prefer the earliest current occurrence of a repeated line.
            else
                next++;
        }

        var first = anchors[0];
        var last = anchors[^1];
        if (first.Current > MaxRecognitionGap || _previous.Count - 1 - last.Previous > MaxRecognitionGap ||
            last.Previous - first.Previous + 1 - anchors.Count > MaxRecognitionGap ||
            last.Current - first.Current + 1 - anchors.Count > MaxRecognitionGap)
            return null;

        var matches = new List<LineMatch>();
        var scroll = VerifiedScroll(current, anchors);
        for (int step = Math.Min(first.Previous, first.Current); step > 0; step--)
            AddIfOcrVariant(first.Previous - step, first.Current - step);
        for (int index = 0; index < anchors.Count; index++)
        {
            var anchor = anchors[index];
            matches.Add(anchor);
            if (index + 1 >= anchors.Count) continue;
            var following = anchors[index + 1];
            if (following.Previous - anchor.Previous != following.Current - anchor.Current) continue;
            for (int step = 1; step < following.Current - anchor.Current; step++)
                AddIfOcrVariant(anchor.Previous + step, anchor.Current + step);
        }
        for (int step = 1; last.Previous + step < _previous.Count && last.Current + step < current.Count; step++)
            if (!AddIfOcrVariant(last.Previous + step, last.Current + step)) break;
        return matches;

        bool AddIfOcrVariant(int old, int next)
        {
            if (!IsOcrVariant(_previous[old], current[next], scroll)) return false;
            matches.Add(new(old, next));
            return true;
        }
    }

    private int? VerifiedScroll(IReadOnlyList<ParsedChatMessage> current, IReadOnlyList<LineMatch> anchors)
    {
        RoomRowVisual? firstVisual = null;
        int? offset = null;
        var distinct = false;
        foreach (var anchor in anchors)
        {
            if (_previous[anchor.Previous].Visual is not { } previous || current[anchor.Current].Visual is not { } next ||
                !SameInk(previous, next)) continue;
            var delta = next.Top - previous.Top;
            if (offset is { } value && Math.Abs(value - delta) > 2) return null;
            distinct |= firstVisual is not null && firstVisual.InkFingerprint != previous.InkFingerprint;
            firstVisual ??= previous;
            offset ??= delta;
        }
        return distinct ? offset : null;
    }

    private IReadOnlyList<ParsedChatMessage> MergeWithPrevious(IReadOnlyList<ParsedChatMessage> current,
        IReadOnlyList<LineMatch> matches)
    {
        var timeline = new List<ParsedChatMessage>();
        var fresh = new List<ParsedChatMessage>();
        int old = matches[0].Previous;
        int next = 0;
        foreach (var match in matches)
        {
            while (old < match.Previous) timeline.Add(_previous[old++] with { Visual = null });
            AddFreshUntil(match.Current);
            timeline.Add(_previous[old++] with { Visual = current[next].Visual });
            next++;
        }
        while (old < _previous.Count) timeline.Add(_previous[old++] with { Visual = null });
        AddFreshUntil(current.Count);
        DuplicateCount += matches.Count;
        _previous = timeline.TakeLast(MaxTrackedLines).ToArray();
        return fresh;

        void AddFreshUntil(int limit)
        {
            while (next < limit)
            {
                var line = current[next++];
                fresh.Add(line);
                timeline.Add(line);
            }
        }
    }

    public void Clear() { _previous = []; DuplicateCount = 0; }
    public void Seed(IReadOnlyList<ParsedChatMessage> recent)
    {
        _previous = recent.TakeLast(MaxTrackedLines).ToArray();
        DuplicateCount = 0;
    }

    private static bool SameAuthorAndType(ParsedChatMessage a, ParsedChatMessage b) =>
        a.Username == b.Username && a.Recipient == b.Recipient &&
        a.Channel == b.Channel &&
        a.Direction == b.Direction && a.Status == b.Status;

    internal static bool Same(ParsedChatMessage a, ParsedChatMessage b) =>
        a.Message == b.Message && SameAuthorAndType(a, b);

    internal static bool IsOcrVariant(ParsedChatMessage a, ParsedChatMessage b, int? scroll)
    {
        if (a.Visual is not null || b.Visual is not null)
        {
            return scroll is { } offset && a.Visual is { } previous && b.Visual is { } next &&
                a.Channel == ChatChannel.Room && b.Channel == ChatChannel.Room &&
                a.Direction == b.Direction && a.Recipient == b.Recipient && a.Status == b.Status &&
                SameInk(previous, next) && Math.Abs(next.Top - previous.Top - offset) <= 2 &&
                SameOrMinorNameChange(a.Username, b.Username) && MinorEdit(NormalizeBody(a.Message), NormalizeBody(b.Message));
        }
        if (!SameAuthorAndType(a, b)) return false;
        var first = NormalizeBody(a.Message);
        var second = NormalizeBody(b.Message);
        if (first.Length != second.Length || first.Length < 4) return false;

        bool changed = false;
        for (int index = 0; index < first.Length; index++)
        {
            if (first[index] == second[index]) continue;
            if (changed || !Confusable(first[index], second[index])) return false;
            changed = true;
        }
        return true;
    }

    private static bool SameInk(RoomRowVisual a, RoomRowVisual b) =>
        a.FrameWidth == b.FrameWidth && a.Height == b.Height && a.InkFingerprint == b.InkFingerprint;

    private static string NormalizeBody(string message) =>
        string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool SameOrMinorNameChange(string? a, string? b)
    {
        if (a == b) return true;
        if (a is null || b is null) return false;
        var ai = a.IndexOf('#');
        var bi = b.IndexOf('#');
        if ((ai < 0) != (bi < 0)) return false;
        if (ai >= 0 && !a.AsSpan(ai).SequenceEqual(b.AsSpan(bi))) return false;
        return MinorEdit(a, b);
    }

    private static bool MinorEdit(string a, string b)
    {
        if (a == b) return true;
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        if (a.Length > b.Length) (a, b) = (b, a);
        var first = 0;
        while (first < a.Length && a[first] == b[first]) first++;
        var right = first + 1;
        var left = a.Length == b.Length ? right : first;
        return a.AsSpan(Math.Min(left, a.Length)).SequenceEqual(b.AsSpan(Math.Min(right, b.Length)));
    }

    private static bool Confusable(char first, char second) =>
        ("lIi1|".Contains(first) && "lIi1|".Contains(second)) ||
        ("0Oo".Contains(first) && "0Oo".Contains(second));

    private readonly record struct LineMatch(int Previous, int Current);
}
