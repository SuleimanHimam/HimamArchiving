namespace Archiving.Domain.Hr;

/// <summary>Why a location punch deserves a second look. None of them proves anything: HR decides.</summary>
public enum PunchDoubt
{
    /// <summary>The same device punched for someone else on that day.</summary>
    SharedDevice = 0,
    /// <summary>To the last digit the same point on several days: a real fix drifts by a few metres.</summary>
    SamePoint = 1,
    /// <summary>A metre or better: phones do not reach it, programs that fake a location do.</summary>
    TooExact = 2,
    /// <summary>Too far from the employee's previous punch for the time between them.</summary>
    TooFast = 3,
    /// <summary>The first punch from this device, by someone who has punched from another.</summary>
    NewDevice = 4,
    /// <summary>Taken on a day of approved leave, whatever it was taken with.</summary>
    OnLeave = 5,
    /// <summary>It does not follow from the ones before it: back without having left, or leaving twice.</summary>
    OutOfOrder = 6,
}

public sealed record PunchFact(long Id, long EmployeeId, DateTime At, DateOnly Day, decimal Latitude, decimal Longitude, int? AccuracyMeters, string? DeviceId);

/// <summary>The checks behind the report of doubtful punches. The thresholds are ours, interim until the Authority sets its own.</summary>
public static class PunchReview
{
    public const int SamePointDays = 3;
    public const int ExactMeters = 1;
    public const double MaxSpeedKmh = 150, MinJumpMeters = 2000;

    /// <param name="punches">Every location punch of the period.</param>
    /// <param name="firstUse">For each employee and device, the id of the punch that first came from it, over all time.</param>
    /// <param name="firstDevice">The device each employee ever punched from first.</param>
    public static Dictionary<long, List<PunchDoubt>> Check(IReadOnlyList<PunchFact> punches, IReadOnlyDictionary<(long Employee, string Device), long> firstUse,
        IReadOnlyDictionary<long, string> firstDevice)
    {
        var doubts = new Dictionary<long, List<PunchDoubt>>();
        void Add(long id, PunchDoubt why)
        {
            if (!doubts.TryGetValue(id, out var list)) doubts[id] = list = [];
            if (!list.Contains(why)) list.Add(why);
        }

        foreach (var g in punches.Where(p => p.DeviceId is not null).GroupBy(p => (p.DeviceId, p.Day)))
            if (g.Select(p => p.EmployeeId).Distinct().Count() > 1)
                foreach (var p in g) Add(p.Id, PunchDoubt.SharedDevice);

        foreach (var g in punches.GroupBy(p => (p.EmployeeId, p.Latitude, p.Longitude)))
            if (g.Select(p => p.Day).Distinct().Count() >= SamePointDays)
                foreach (var p in g) Add(p.Id, PunchDoubt.SamePoint);

        foreach (var p in punches.Where(p => p.AccuracyMeters is <= ExactMeters)) Add(p.Id, PunchDoubt.TooExact);

        foreach (var mine in punches.GroupBy(p => p.EmployeeId))
        {
            PunchFact? last = null;
            foreach (var p in mine.OrderBy(p => p.At))
            {
                if (last is not null)
                {
                    var meters = Geo.DistanceMeters((double)last.Latitude, (double)last.Longitude, (double)p.Latitude, (double)p.Longitude);
                    var hours = Math.Max((p.At - last.At).TotalHours, 1d / 3600);
                    if (meters >= MinJumpMeters && meters / 1000 / hours > MaxSpeedKmh) Add(p.Id, PunchDoubt.TooFast);
                }
                last = p;
                if (p.DeviceId is { } device && firstDevice.GetValueOrDefault(p.EmployeeId) is { } usual && usual != device
                    && firstUse.GetValueOrDefault((p.EmployeeId, device)) == p.Id)
                    Add(p.Id, PunchDoubt.NewDevice);
            }
        }
        return doubts;
    }
}
