namespace Archiving.Domain.Hr;

/// <summary>What a punch is for. Regulation 45/2005 art. 5(2): coming, leaving, and going out during work are each recorded.</summary>
public enum PunchKind { In = 0, Departure = 1, Return = 2, Out = 3 }

/// <summary>A punch as it was taken. <paramref name="Said"/>: what the employee or the device said it was; null = nothing.</summary>
public sealed record PunchMark(long Id, DateTime At, PunchKind? Said = null, bool FromDevice = true);

/// <summary>A punch as it is understood. Inferred: not said so. Counted: false for a repeated or an impossible one.
/// OutOfOrder: it does not follow from the ones before it, so somebody should look.</summary>
public sealed record PunchRead(PunchMark Mark, PunchKind Kind, bool Inferred, bool Counted = true, bool OutOfOrder = false);

/// <summary>An approved request to be away for part of the day.</summary>
public sealed record DepartureLeave(long RequestId, DateTime From, DateTime To)
{
    public int Minutes => (int)(To - From).TotalMinutes;
}

/// <summary>Time away from work inside the shift. To is null while the employee has not come back; Minutes then run to the end of
/// the shift, or to now. Approved: how much of it a request covers.</summary>
public sealed record DepartureSpan(DateTime From, DateTime? To, int Minutes, int Approved, long? RequestId, bool Inferred, bool Open)
{
    public int Over => Math.Max(0, Minutes - Approved);
}

/// <summary>
/// One day of one employee, from the punches: devices and phones together, in the order of the clock. A device is never refused a
/// punch, so whatever it sends has to be made sense of here: people forget to say what a punch is for, and some devices say the
/// same of every one.
/// </summary>
public sealed class PunchDay
{
    /// <summary>Two punches closer than this, saying nothing new, are one.</summary>
    private static readonly TimeSpan Same = TimeSpan.FromMinutes(5);

    public required IReadOnlyList<PunchRead> Punches { get; init; }
    public required IReadOnlyList<DepartureSpan> Departures { get; init; }
    public required IReadOnlyList<AttendanceFinding> Findings { get; init; }
    public DateTime? FirstIn { get; private init; }
    public DateTime? LastOut { get; private init; }
    /// <summary>Out on a departure since then, and the shift is not over.</summary>
    public DateTime? AwaySince { get; private init; }
    public bool Present { get; private init; }

    /// <param name="window">The shift; null when there is none to measure against.</param>
    /// <param name="measure">Without a shift: whether time away counts all the same (no shift is set up) or not (a day off).</param>
    public static PunchDay Read(IEnumerable<PunchMark> marks, ShiftWindow? window, IReadOnlyList<DepartureLeave> approved, DateTime now, bool measure = true)
    {
        var all = marks.Where(m => window is null || m.At >= window.StartLocal - AttendanceClassifier.EarlyWindow && m.At <= window.EndLocal + AttendanceClassifier.LateWindow)
            .OrderBy(m => m.At).ThenBy(m => m.Id).ToList();
        var read = Understand(all, window);
        var counted = read.Where(r => r.Counted).ToList();
        var present = counted.Count > 0 && Arrives(counted[^1].Kind);
        var ended = window is null || now >= window.EndLocal;
        var last = counted.Count > 0 ? counted[^1] : null;
        var left = last is { Kind: PunchKind.Out } ? last.Mark.At : (DateTime?)null;
        var first = counted.FirstOrDefault(r => Arrives(r.Kind))?.Mark.At;

        var spans = new List<(DateTime From, DateTime? To, bool Inferred, bool Edge)>();
        if (window is not null && counted.Count > 1 && first is { } came && Arrives(counted[0].Kind) && came > window.StartLocal) spans.Add((window.StartLocal, came, false, true));
        for (var i = 0; i < counted.Count; i++)
        {
            if (counted[i].Kind != PunchKind.Departure) continue;
            // «Leaving» while still out: back unrecorded, and nobody knows when.
            var back = i + 1 < counted.Count ? counted[i + 1] : null;
            spans.Add((counted[i].Mark.At, back?.Mark.At, counted[i].Inferred || back is { Inferred: true }, false));
        }
        if (window is not null && counted.Count > 1 && left is { } gone && gone < window.EndLocal) spans.Add((gone, window.EndLocal, false, true));

        var free = approved.ToList();
        var departures = new List<DepartureSpan>();
        var findings = new List<AttendanceFinding>();
        var grace = window?.GraceMinutes ?? 0;
        var over = 0;
        if (window is not null || measure)
            foreach (var s in spans)
            {
                var from = window is not null && s.From < window.StartLocal ? window.StartLocal : s.From;
                var until = s.To ?? (window is null ? now : now < window.EndLocal ? now : window.EndLocal);
                if (window is not null && until > window.EndLocal) until = window.EndLocal;
                var minutes = Math.Max(0, (int)Math.Floor((until - from).TotalMinutes));
                if (minutes == 0 && s.Edge) continue;
                // A request covers the time away it falls in, as long as it was asked for, whether it began a little before or after.
                var covers = free.Where(a => a.From < until && from < a.To).ToList();
                foreach (var a in covers) free.Remove(a);
                var allowed = covers.Sum(a => a.Minutes);
                var rest = Math.Max(0, minutes - allowed);
                if (s.Edge)
                {
                    var late = s.From == window!.StartLocal && s.To == first;
                    if (rest > grace) findings.Add(new(late ? AttendanceExceptionKind.Late : AttendanceExceptionKind.EarlyLeave, rest));
                    // Coming late or leaving early is a departure only when one was asked for.
                    if (covers.Count == 0) continue;
                }
                var open = s.To is null && !ended;
                departures.Add(new DepartureSpan(s.From, s.To, minutes, Math.Min(allowed, minutes), covers.FirstOrDefault()?.RequestId, s.Inferred, open));
                if (!s.Edge && !open) over += rest;
            }
        if (window is not null)
        {
            // What is missing is known once the shift is over.
            if (counted.Count == 0) findings.Add(new(AttendanceExceptionKind.Absent, (int)(window.EndLocal - window.StartLocal).TotalMinutes));
            else if (ended && (counted.Count == 1 && last!.Kind != PunchKind.Departure || !Arrives(counted[0].Kind) || present)) findings.Add(new(AttendanceExceptionKind.MissingPunch, 0));
            if (over > grace) findings.Add(new(AttendanceExceptionKind.Departure, over));
        }
        return new PunchDay
        {
            Punches = read, Departures = departures, Findings = findings.OrderBy(f => f.Kind).ToList(), FirstIn = counted.Count > 0 ? counted[0].Mark.At : null,
            LastOut = counted.Count > 1 ? last!.Mark.At : null, Present = present,
            AwaySince = last is { Kind: PunchKind.Departure } && (window is null || now < window.EndLocal) ? last.Mark.At : null,
        };
    }

    private static bool Arrives(PunchKind k) => k is PunchKind.In or PunchKind.Return;

    private static List<PunchRead> Understand(List<PunchMark> marks, ShiftWindow? window)
    {
        // A device left on one key says «in» of every punch, or «out»: that says nothing.
        var keys = marks.Where(m => m.FromDevice && m.Said is not null).ToList();
        var stuck = keys.Count > 1 && keys[0].Said is PunchKind.In or PunchKind.Out && keys.All(m => m.Said == keys[0].Said);
        PunchKind? Said(PunchMark m) => stuck && m.FromDevice ? null : m.Said;

        var kept = new List<PunchMark>();
        var repeated = new HashSet<long>();
        foreach (var m in marks)
            if (kept.Count > 0 && m.At - kept[^1].At < Same && (Said(m) is null || Said(m) == Said(kept[^1]))) repeated.Add(m.Id); else kept.Add(m);

        var read = new List<PunchRead>();
        var counted = -1;       // index in read of the last one that counts
        var present = false;
        void Take(PunchMark m, PunchKind k, bool inferred, bool odd = false)
        {
            // «Out», and then back: that was a departure nobody said was one.
            if (Arrives(k) && counted >= 0 && read[counted].Kind == PunchKind.Out) read[counted] = read[counted] with { Kind = PunchKind.Departure, Inferred = true };
            read.Add(new PunchRead(m, k, inferred, OutOfOrder: odd));
            counted = read.Count - 1;
            present = Arrives(k);
        }

        for (var i = 0; i < kept.Count; i++)
        {
            var m = kept[i];
            var said = Said(m);
            var started = counted >= 0;
            switch (said)
            {
                case PunchKind.Return when present:
                case PunchKind.Departure when started && !present && read[counted].Kind == PunchKind.Departure:
                    read.Add(new PunchRead(m, said.Value, false, Counted: false, OutOfOrder: true));
                    continue;
                case PunchKind.Return: Take(m, PunchKind.Return, false, odd: !started); continue;
                case PunchKind.Departure: Take(m, PunchKind.Departure, false, odd: !present); continue;
                case PunchKind.In when !present: Take(m, started ? PunchKind.Return : PunchKind.In, started); continue;
                case PunchKind.Out when present || started && read[counted].Kind == PunchKind.Departure: Take(m, PunchKind.Out, false); continue;
                case PunchKind.Out when !started && kept.Count == 1: Take(m, PunchKind.Out, false); continue;
            }
            // Nothing was said, or what was said cannot be. The order says the rest.
            if (!present)
            {
                var closes = started && i == kept.Count - 1 && window is not null && m.At >= window.EndLocal.AddMinutes(-window.GraceMinutes) && read[counted].Kind == PunchKind.Departure;
                Take(m, closes ? PunchKind.Out : started ? PunchKind.Return : PunchKind.In, true);
                continue;
            }
            var run = 1;
            while (i + run < kept.Count && Said(kept[i + run]) is null) run++;
            var next = i + run < kept.Count ? Said(kept[i + run]) : null;
            var goes = next is { } n && !Arrives(n) ? run % 2 == 0 : run % 2 == 1;
            if (goes) Take(m, i == kept.Count - 1 ? PunchKind.Out : PunchKind.Departure, true);
            // A «departure» after it shows they were still there: pressed again, no more. With nothing said to the end of the day it
            // is neither out nor in, and somebody asks rather than it being passed over in silence (QA 19/12).
            else read.Add(new PunchRead(m, PunchKind.In, true, Counted: false, OutOfOrder: next is null));
        }
        read.AddRange(marks.Where(m => repeated.Contains(m.Id)).Select(m => new PunchRead(m, Said(m) ?? PunchKind.In, true, Counted: false)));
        return read.OrderBy(r => r.Mark.At).ThenBy(r => r.Mark.Id).ToList();
    }
}
