namespace TFMChatLogger.Core;

// Experimental. Tracks positions only within an accepted live viewport.
// The journal remains responsible for authorization and channel filtering.
internal sealed class SpatialChatViewport
{
    private const int MaxBands = 80;
    private const int ReferenceLimit = 3;
    private readonly List<Reference> _live = [];
    private readonly HashSet<RowId> _pending = [];
    private readonly List<RowId> _offered = [];
    private long _frontier;
    private volatile Hold _hold;

    private enum Hold { None, Uncertain, Reverse }
    private sealed record Reference(ChatInkFrame Frame, long Offset);
    private readonly record struct RowId(long Top, ulong Fingerprint);
    private readonly record struct Alignment(int? Shift, bool Ambiguous = false);

    internal bool Suspended => _hold != Hold.None;
    internal string? RejectionReason => _hold switch
    {
        Hold.Reverse => "Earlier chat moved down in the viewport. Return to the newest messages.",
        Hold.Uncertain => "The chat pixels could not be aligned with the last live chat.",
        _ => null
    };

    internal IReadOnlyList<ParsedChatMessage> Observe(ChatInkFrame? frame,
        IReadOnlyList<ParsedChatMessage> messages, ChatRowPosition? ocrTail, bool reset)
    {
        _offered.Clear();
        if (frame is null || frame.Bands.Count is 0 or > MaxBands)
        {
            if (_live.Count != 0 && !Suspended) Suspend(Hold.Uncertain);
            return [];
        }
        if (reset || _live.Count == 0)
        {
            Seed(frame, ocrTail);
            return [];
        }

        var latest = _live[^1];
        if (_hold == Hold.Reverse)
        {
            if (frame.TailTop == frame.Bands[^1].Top && SameView(latest.Frame, frame))
            {
                // Exact return to the frozen live baseline. This frame contributes no new rows.
                Seed(frame, ocrTail);
            }
            return [];
        }
        if (!FindOffset(frame, out var offset))
        {
            Suspend(Hold.Uncertain);
            return [];
        }
        if (offset > latest.Offset)
        {
            Suspend(Hold.Reverse);
            return [];
        }

        var current = new Reference(frame, offset);
        var ids = frame.Bands.Select(band => Identify(current, band)).ToArray();
        _pending.IntersectWith(ids);
        foreach (var id in ids)
            if (id.Top > _frontier + 2) _pending.Add(id);
        _frontier = Math.Max(_frontier, Tail(current, ocrTail));
        _hold = Hold.None;
        if (!SameView(latest.Frame, frame))
        {
            _live.Add(current);
            if (_live.Count > ReferenceLimit) _live.RemoveAt(0);
        }

        var fresh = new List<ParsedChatMessage>();
        var offered = new HashSet<RowId>();
        foreach (var message in messages)
        {
            if (message.Status != ParsingStatus.Parsed || message.Position is not { } position ||
                position.FrameWidth != frame.Width || position.FrameHeight != frame.Height) continue;
            var index = FindBand(frame.Bands, position);
            if (index < 0 || !_pending.Contains(ids[index]) || !offered.Add(ids[index])) continue;
            _offered.Add(ids[index]);
            fresh.Add(message);
        }
        return fresh;
    }

    internal void Acknowledge(int processed)
    {
        for (var i = 0; i < processed; i++) _pending.Remove(_offered[i]);
    }

    internal void DiscardPending()
    {
        _pending.Clear();
        _offered.Clear();
        if (_live.Count > 1) _live.RemoveRange(0, _live.Count - 1);
    }

    private void Seed(ChatInkFrame frame, ChatRowPosition? ocrTail)
    {
        _live.Clear();
        DiscardPending();
        var origin = new Reference(frame, 0);
        _live.Add(origin);
        _frontier = Tail(origin, ocrTail);
        _hold = Hold.None;
    }

    private void Suspend(Hold reason)
    {
        _pending.Clear();
        _hold = reason;
    }

    private bool FindOffset(ChatInkFrame current, out long offset)
    {
        offset = 0;
        var latest = _live[^1];
        if (current.Width != latest.Frame.Width) return false;
        if (SameView(latest.Frame, current))
        {
            offset = latest.Offset;
            return true;
        }

        long? agreement = null;
        for (var i = _live.Count - 1; i >= 0; i--)
        {
            var reference = _live[i];
            var alignment = EstimateShift(reference.Frame, current);
            if (alignment.Ambiguous && i == _live.Count - 1) return false;
            if (alignment.Shift is not { } shift) continue;
            var translated = reference.Offset + shift;
            if (agreement is { } prior && prior != translated) return false;
            agreement = translated;
        }
        if (agreement is not { } supported) return false;
        offset = supported;
        return true;
    }

    private static Alignment EstimateShift(ChatInkFrame previous, ChatInkFrame current)
    {
        // Each unique mask contributes at most one pair. Equal-looking repeated
        // rows cannot vote, but still get distinct identities after alignment.
        var before = UniqueBands(previous);
        var votes = new Dictionary<int, int>();
        foreach (var (key, next) in UniqueBands(current))
        {
            if (!before.TryGetValue(key, out var last)) continue;
            var movement = RelativeTop(current, next) - RelativeTop(previous, last);
            votes[movement] = votes.GetValueOrDefault(movement) + 1;
        }
        var groups = votes.Where(pair => pair.Value >= 2).OrderByDescending(pair => pair.Value).Take(2).ToArray();
        if (groups.Length == 0) return new(null);
        // A second well-supported offset is evidence of an unstable layout.
        return groups.Length == 1 ? new(groups[0].Key) : new(null, Ambiguous: true);
    }

    private static Dictionary<(int, ulong), ChatInkBand> UniqueBands(ChatInkFrame frame) =>
        frame.Bands.GroupBy(band => (band.Height, band.Fingerprint)).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());

    private static bool SameView(ChatInkFrame a, ChatInkFrame b) =>
        a.Width == b.Width && a.TailTop - a.Height == b.TailTop - b.Height &&
        a.Bands.Count == b.Bands.Count && a.Bands.Zip(b.Bands).All(pair =>
            pair.First.Height == pair.Second.Height && pair.First.Fingerprint == pair.Second.Fingerprint &&
            RelativeTop(a, pair.First) == RelativeTop(b, pair.Second));

    private static int FindBand(IReadOnlyList<ChatInkBand> bands, ChatRowPosition position)
    {
        var match = -1;
        for (var i = 0; i < bands.Count; i++)
        {
            var band = bands[i];
            var overlap = Math.Min(band.Top + band.Height, position.Top + position.Height) -
                          Math.Max(band.Top, position.Top);
            if (overlap <= 0 || overlap * 2 < Math.Min(band.Height, position.Height)) continue;
            if (match >= 0) return -1;
            match = i;
        }
        return match;
    }

    private static int RelativeTop(ChatInkFrame frame, ChatInkBand band) => band.Top - frame.Height;
    private static long Tail(Reference reference, ChatRowPosition? ocrTail)
    {
        var frame = reference.Frame;
        var bottom = frame.TailTop ?? frame.Bands[^1].Top;
        if (ocrTail is { } position && position.FrameHeight == frame.Height && position.FrameWidth == frame.Width)
            bottom = Math.Max(bottom, position.Top);
        return bottom - frame.Height - reference.Offset;
    }

    private static RowId Identify(Reference reference, ChatInkBand band) =>
        new(RelativeTop(reference.Frame, band) - reference.Offset, band.Fingerprint);
}
