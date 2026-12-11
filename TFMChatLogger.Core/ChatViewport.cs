namespace TFMChatLogger.Core;

/// <summary>Admits only a position-supported append to the last live viewport.</summary>
internal sealed class ChatViewport(long sessionId, bool reconcileHeldRoom = false)
{
    private const int MaximumRows = 80;
    private const int PositionTolerance = 2;
    private IReadOnlyList<ParsedChatMessage> _live = [];
    private ChatRowPosition? _liveBottom;
    private enum Hold { None, Uncertain, PossibleReverseScroll, ReverseScroll }
    private volatile Hold _hold;
    private long _resumeAt;
    private long _retriedResume;
    internal long SessionId { get; } = sessionId;
    internal bool Suspended => _hold != Hold.None;
    internal bool ReverseScrollHeld => _hold is Hold.PossibleReverseScroll or Hold.ReverseScroll;
    internal bool HasUncertainHold => _hold == Hold.Uncertain;
    internal string? HoldKind => Suspended ? _hold.ToString() : null;
    internal long ResumeAt => Interlocked.Read(ref _resumeAt);
    internal bool RequestResume() => Suspended && Interlocked.CompareExchange(ref _resumeAt, System.Diagnostics.Stopwatch.GetTimestamp(), 0) == 0;
    internal void CancelResume() => Interlocked.Exchange(ref _resumeAt, 0);
    internal bool RetryResume(long request) => Interlocked.Exchange(ref _retriedResume, request) != request;
    internal void FinishResume(long request) => Interlocked.CompareExchange(ref _resumeAt, 0, request);
    internal string? RejectionReason => _hold switch
    {
        Hold.ReverseScroll => "Earlier chat moved down in the viewport. Return to the newest messages.",
        Hold.Uncertain or Hold.PossibleReverseScroll => "The OCR rows could not be aligned with the last live chat.",
        _ => null
    };

    internal static ChatRowPosition? OccupiedBottom(ChatRowPosition? bottom,
        IReadOnlyList<ChatRowPosition>? textPositions)
    {
        if (bottom is null || textPositions is null) return bottom;

        // A wrapped or unreadable chat line can extend the baseline only if
        // text evidence connects it to the last positioned message or notice.
        // Derive the expected gap and glyph size from the current chat scale.
        var lineHeight = bottom.Height;
        foreach (var position in textPositions.OrderBy(position => position.Top))
        {
            if (position.FrameWidth != bottom.FrameWidth || position.FrameHeight != bottom.FrameHeight) continue;
            var step = position.Top - bottom.Top;
            if (step > lineHeight * 2) break;
            if (step * 2 < lineHeight || position.Height * 2 < lineHeight || position.Height > lineHeight * 2) continue;
            bottom = position;
        }
        return bottom;
    }

    internal IReadOnlyList<ParsedChatMessage> Observe(IReadOnlyList<ParsedChatMessage> observed,
        ChatRowPosition? bottom, bool resume, bool allowRoomCatchup, out int skipped, out bool connectedResume)
    {
        skipped = 0;
        connectedResume = false;
        if (observed.Count == 0) return [];
        if (observed.Count > MaximumRows || !Ordered(observed))
        {
            if (!Suspended) _hold = Hold.Uncertain;
            return [];
        }
        if ((resume && !reconcileHeldRoom) || _live.Count == 0)
        {
            SetBaseline(observed, bottom);
            return [];
        }
        if (Suspended && _live.Count == observed.Count && _live.Zip(observed).All(pair =>
            ChatSnapshotTracker.Same(pair.First, pair.Second) &&
            PositionDelta(pair.First, pair.Second) is >= -PositionTolerance and <= PositionTolerance))
        {
            skipped = observed.Count;
            connectedResume = resume;
            SetBaseline(observed, bottom);
            return [];
        }
        if (ReverseScrollHeld && !resume) return [];

        // A short textual overlap can coincide with browsing older chat. Use
        // unique positioned rows to check direction before admitting that overlap.
        var reverseRows = 0;
        var forwardShifts = new List<int>();
        var verifiedRoomShifts = new List<int>();
        var newestRoomAnchor = resume ? _live.LastOrDefault(RoomRecovery.VerifiedRoom) : null;
        var newestRoomAligned = false;
        foreach (var row in observed)
        {
            var prior = _live.Where(old => ChatSnapshotTracker.Same(old, row)).Take(2).ToArray();
            if (prior is not [{ } anchor] || observed.Count(other => ChatSnapshotTracker.Same(other, row)) != 1 ||
                PositionDelta(anchor, row) is not { } shift) continue;
            // Recurring notices can be distinct physical rows with the same text.
            if (shift > Math.Max(PositionTolerance, anchor.Position!.Height / 2) &&
                (!reconcileHeldRoom || row.Status == ParsingStatus.Parsed)) reverseRows++;
            if (shift <= PositionTolerance) forwardShifts.Add(shift);
            if (resume && shift <= PositionTolerance && RoomRecovery.VerifiedRoom(anchor) && RoomRecovery.VerifiedRoom(row))
            {
                verifiedRoomShifts.Add(shift);
                newestRoomAligned |= ReferenceEquals(anchor, newestRoomAnchor);
            }
        }
        int? reliableShift = forwardShifts.Count >= 2 && forwardShifts.Max() - forwardShifts.Min() <= PositionTolerance
            ? forwardShifts.Max() : null;
        if (reverseRows >= 2 || reverseRows == 1 && reliableShift is null)
        {
            if (!reconcileHeldRoom || reverseRows >= 2 || _hold == Hold.ReverseScroll) _hold = Hold.ReverseScroll;
            else _hold = Hold.PossibleReverseScroll;
            return [];
        }

        if (resume)
        {
            if (reverseRows > 0) return [];
            // Establish a connection to the last trusted live edge before accepting
            // anything that was already visible on the first post-click capture.
            var verifiedForward = newestRoomAligned && verifiedRoomShifts.Count >= 2 &&
                verifiedRoomShifts.Max() - verifiedRoomShifts.Min() <= PositionTolerance &&
                !observed.Any(row => row.Status == ParsingStatus.SystemNotification &&
                    ChatMessageParser.IsRoomEntryNotice(row.Message) && !_live.Any(old => ChatSnapshotTracker.Same(old, row)));
            if (!verifiedForward) return [];
            if (allowRoomCatchup && !ReverseScrollHeld)
            {
                _hold = Hold.None;
                connectedResume = true;
                return NewTail(observed, 0, verifiedRoomShifts.Max(), out skipped);
            }
            // A linked return is safe as a baseline after browsing or a
            // recording boundary. The intervening rows are not replayed.
            SetBaseline(observed, bottom);
            return [];
        }

        // An isolated matching row moving down can be a separate submission
        // of the same text. Require agreeing forward anchors in that case,
        // and when recovering from an inconclusive read.
        if (!Suspended && reverseRows == 0)
            for (var overlap = Math.Min(_live.Count, observed.Count); overlap > 0; overlap--)
            {
                var start = _live.Count - overlap;
                if (!Aligns(start, observed, overlap, out var shift)) continue;
                return NewTail(observed, overlap, shift, out skipped);
            }

        if (reliableShift is { } forward)
        {
            var tail = NewTail(observed, 0, forward, out skipped);
            if (!Suspended || tail.Count > 0)
            {
                _hold = Hold.None;
                return tail;
            }
        }
        _hold = Hold.Uncertain;
        return [];
    }

    private IReadOnlyList<ParsedChatMessage> NewTail(IReadOnlyList<ParsedChatMessage> observed, int matched,
        int shift, out int skipped)
    {
        // The physical end of the last accepted view can be below its last
        // successfully parsed message when an adjacent line carries chat text.
        var last = _liveBottom ?? _live[^1].Position!;
        var projectedBottom = RelativeTop(last) + shift + PositionTolerance;
        skipped = matched;
        while (skipped < observed.Count && RelativeTop(observed[skipped].Position!) <= projectedBottom) skipped++;
        return observed.Skip(skipped).ToArray();
    }

    private bool Aligns(int start, IReadOnlyList<ParsedChatMessage> current, int count, out int shift)
    {
        shift = 0;
        int? scroll = null;
        ParsedChatMessage? firstAnchor = null;
        var independentAnchors = false;
        for (var i = 0; i < count; i++)
        {
            var old = _live[start + i];
            var next = current[i];
            if (!ChatSnapshotTracker.Same(old, next)) continue;
            if (PositionDelta(old, next) is not { } delta || delta > PositionTolerance ||
                scroll is { } expected && Math.Abs(expected - delta) > PositionTolerance) return false;
            scroll ??= delta;
            independentAnchors |= firstAnchor is not null && !ChatSnapshotTracker.Same(firstAnchor, old);
            firstAnchor ??= old;
        }
        if (scroll is null) return false;
        // Generic notifications can recur with identical text. For a quiet
        // room, an already baselined entry notice can anchor its first message.
        if (!independentAnchors && firstAnchor is { Status: ParsingStatus.SystemNotification } notice &&
            !(_live.Count == 1 && ChatMessageParser.IsRoomEntryNotice(notice.Message))) return false;
        for (var i = 0; i < count; i++)
        {
            var old = _live[start + i];
            var next = current[i];
            if (ChatSnapshotTracker.Same(old, next)) continue;
            if (!independentAnchors || PositionDelta(old, next) is not { } delta ||
                Math.Abs(delta - scroll.Value) > PositionTolerance ||
                !ChatSnapshotTracker.IsOcrVariant(old, next, scroll.Value + next.Position!.FrameHeight - old.Position!.FrameHeight))
                return false;
        }
        shift = scroll.Value;
        return true;
    }

    internal void SetBaseline(IReadOnlyList<ParsedChatMessage> rows, ChatRowPosition? bottom = null)
    {
        _live = rows.ToArray();
        _liveBottom = bottom;
        _hold = Hold.None;
    }

    internal void Reset()
    {
        CancelResume();
        SetBaseline([]);
    }

    private static int? PositionDelta(ParsedChatMessage previous, ParsedChatMessage current) =>
        previous.Position is { } a && current.Position is { } b &&
        a.FrameWidth == b.FrameWidth ? RelativeTop(b) - RelativeTop(a) : null;

    // The crop's top can change with the panel layout. Its bottom is anchored
    // above the composer, so comparing distances from there removes that shift.
    private static int RelativeTop(ChatRowPosition position) => position.Top - position.FrameHeight;

    private static bool Ordered(IReadOnlyList<ParsedChatMessage> rows)
    {
        var previousTop = -1;
        foreach (var row in rows)
        {
            if (row.Position is not { } position || position.Top <= previousTop) return false;
            previousTop = position.Top;
        }
        return true;
    }
}
