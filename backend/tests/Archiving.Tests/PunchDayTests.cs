using Archiving.Domain.Hr;
using Xunit;

namespace Archiving.Tests;

/// <summary>The day read from its punches: what each was for, the time out of work, and what no request covers.</summary>
public sealed class PunchDayTests
{
    private static readonly DateOnly Day = new(2026, 12, 16);
    private static readonly ShiftWindow Shift = new(At("08:00"), At("15:00"), 10);

    private static DateTime At(string time) => Day.ToDateTime(TimeOnly.Parse(time));

    /// <summary>"08:00 in, 10:00 departure, 11:40" — a time alone is a punch with nothing said. "*" before it: from a phone.</summary>
    private static PunchMark[] Marks(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select((p, i) =>
    {
        var parts = p.TrimStart('*').Split(' ');
        return new PunchMark(i + 1, At(parts[0]), parts.Length > 1 ? Enum.Parse<PunchKind>(parts[1], true) : null, !p.StartsWith('*'));
    }).ToArray();

    private static PunchDay Read(string punches, string? now = null, params (string From, string To)[] asked) =>
        PunchDay.Read(Marks(punches), Shift, asked.Select((a, i) => new DepartureLeave(i + 1, At(a.From), At(a.To))).ToList(), At(now ?? "23:00"));

    private static string Kinds(PunchDay d) => string.Join(' ', d.Punches.Select(p => (p.Counted ? "" : "-") + p.Kind + (p.OutOfOrder ? "!" : "")));
    private static string Found(PunchDay d) => string.Join(' ', d.Findings.Select(f => $"{f.Kind}:{f.Minutes}"));

    [Theory]
    [InlineData("08:00, 15:00", "In Out", "")]
    [InlineData("08:00, 10:00, 11:00, 15:00", "In Departure Return Out", "Departure:60")]        // nothing said: the order says it
    [InlineData("08:00, 08:01, 15:00", "In -In Out", "")]                                        // pressed twice
    [InlineData("08:00 in, 08:03 in, 15:00 out", "In -In Out", "")]
    [InlineData("08:00 in, 08:20 in, *10:00 departure, *11:00 return, 15:00 in", "In -In Departure Return Out", "Departure:60")]
    [InlineData("08:00, 12:00, 15:00", "In -In Out", "")]                                        // one in the middle says nothing certain
    [InlineData("08:00 in, 10:00 in, 11:00 in, 15:00 in", "In Departure Return Out", "Departure:60")]   // a device left on one key
    [InlineData("08:00 in, 15:00 in", "In Out", "")]
    [InlineData("08:00 out, 15:00 out", "In Out", "")]
    [InlineData("08:00 in, 10:00 out, 11:00 in, 15:00 out", "In Departure Return Out", "Departure:60")]  // «out» and «in» used for a departure
    [InlineData("08:00 in, 10:00 departure, 11:00, 15:00 out", "In Departure Return Out", "Departure:60")]
    [InlineData("08:00, *10:00 departure, 11:00, 15:00", "In Departure Return Out", "Departure:60")]     // out by phone, back at the device
    [InlineData("08:00 in, *10:00 departure, 15:02", "In Departure Out", "Departure:300")]               // never punched back
    [InlineData("08:00 in, *10:00 departure, *10:30 departure, *11:00 return, 15:00 out", "In Departure -Departure! Return Out", "Departure:60")]
    [InlineData("08:00 in, *10:00 return, 15:00 out", "In -Return! Out", "")]
    [InlineData("*10:00 departure, *11:00 return, 15:00 out", "Departure! Return Out", "MissingPunch:0 Departure:60")]   // came in, and it never reached us
    [InlineData("08:00 in, *10:00 departure, *11:00 return", "In Departure Return", "MissingPunch:0 Departure:60")]
    [InlineData("08:30, 14:00", "In Out", "Late:30 EarlyLeave:60")]
    [InlineData("08:00 in", "In", "MissingPunch:0")]
    [InlineData("", "", "Absent:420")]
    public void A_day_is_read_from_its_punches(string punches, string kinds, string found)
    {
        var d = Read(punches);
        Assert.Equal((kinds, found), (Kinds(d), Found(d)));
    }

    [Fact]
    public void A_request_covers_its_own_time_and_not_the_rest_of_the_day()
    {
        // Asked for an hour, out for an hour and forty minutes.
        var over = Read("08:00 in, 10:00 departure, 11:40 return, 15:00 out", null, ("10:00", "11:00"));
        var s = Assert.Single(over.Departures);
        Assert.Equal((100, 60, 40, 1L, false), (s.Minutes, s.Approved, s.Over, s.RequestId!.Value, s.Open));
        Assert.Equal("Departure:40", Found(over));

        // Within what was asked: the time really taken, and nothing to settle.
        var within = Read("08:00 in, 10:15 departure, 10:50 return, 15:00 out", null, ("10:00", "11:00"));
        Assert.Equal((35, 35, ""), (within.Departures[0].Minutes, within.Departures[0].Approved, Found(within)));

        // A departure at ten says nothing of coming at nine.
        Assert.Equal("Late:60", Found(Read("09:00 in, 10:00 departure, 11:00 return, 15:00 out", null, ("10:00", "11:00"))));
        // One asked for at the start or the end of the day covers that, and shows as a departure.
        var edges = Read("09:00, 14:00", null, ("08:00", "09:00"), ("14:00", "15:00"));
        Assert.Equal(("", 2, 120), (Found(edges), edges.Departures.Count, edges.Departures.Sum(x => x.Minutes)));
        Assert.Equal("", Found(Read("08:00, 13:00", null, ("14:00", "15:00"), ("13:00", "14:00"))));
        Assert.Equal("EarlyLeave:60", Found(Read("08:00, 13:00", null, ("14:00", "15:00"))));
    }

    [Fact]
    public void Only_the_time_inside_the_shift_counts()
    {
        var d = Read("08:00 in, 14:00 departure, 16:30 return, 16:40 out");
        Assert.Equal(60, Assert.Single(d.Departures).Minutes);
        Assert.Empty(PunchDay.Read(Marks("08:00 in, 10:00 departure, 11:00 return, 15:00 out"), null, [], At("23:00"), measure: false).Departures);   // a day off
        Assert.Equal(60, Assert.Single(PunchDay.Read(Marks("08:00 in, 10:00 departure, 11:00 return, 15:00 out"), null, [], At("23:00")).Departures).Minutes);
    }

    [Fact]
    public void While_the_day_goes_on_who_is_out_is_out_until_now_and_nothing_is_held_against_them()
    {
        var d = Read("08:00 in, *10:00 departure", "10:25");
        Assert.Equal((At("10:00"), 25, true, ""), (d.AwaySince!.Value, d.Departures[0].Minutes, d.Departures[0].Open, Found(d)));
        Assert.False(d.Present);
        var back = Read("08:00 in, *10:00 departure, *10:25 return", "11:00");
        Assert.Equal((true, null, "Departure:25"), (back.Present, back.AwaySince, Found(back)));
        // The shift is over and nobody came back: out to its end, and no longer «out now».
        var gone = Read("08:00 in, *10:00 departure", "16:00");
        Assert.Equal((null, 300, "Departure:300"), (gone.AwaySince, gone.Departures[0].Minutes, Found(gone)));
    }

    [Fact]
    public void A_night_shift_is_read_across_midnight()
    {
        var w = AttendanceClassifier.Window(Day, new(23, 0), new(7, 0), 10);
        PunchMark M(long id, int day, int h, int m, PunchKind? k) => new(id, Day.AddDays(day).ToDateTime(new TimeOnly(h, m)), k);
        var d = PunchDay.Read([M(1, 0, 22, 55, null), M(2, 1, 2, 0, PunchKind.Departure), M(3, 1, 3, 30, PunchKind.Return), M(4, 1, 7, 5, null)], w, [], Day.AddDays(2).ToDateTime(TimeOnly.MinValue));
        Assert.Equal((90, "Departure:90"), (Assert.Single(d.Departures).Minutes, Found(d)));
    }
}
