using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>What is registered already, looked up by the names an imported file uses. Read once for the whole file.</summary>
internal sealed class EmployeeRegister
{
    private sealed record UnitRow(long Id, long? ParentId, string Key);
    private sealed record SeatRow(long Id, long OrgUnitId, string Title, string Key, long? OccupantUserId);
    private sealed record Person(long Id, string Name);

    private Dictionary<long, UnitRow> Units { get; init; } = null!;
    private ILookup<string, UnitRow> UnitsByName { get; init; } = null!;
    private Dictionary<long, SeatRow> Seats { get; init; } = null!;
    private ILookup<long, SeatRow> SeatsByUnit { get; init; } = null!;
    private ILookup<long, Person> Seated { get; init; } = null!;
    private ILookup<string, long> Sites { get; init; } = null!;
    private ILookup<(string Category, string Name), long> Lookups { get; init; } = null!;
    private Dictionary<string, long> LoginsByNumber { get; init; } = null!;
    /// <summary>Every account number in use, disabled and deleted accounts included: none is given twice.</summary>
    private HashSet<string> AccountNumbers { get; init; } = null!;
    private Dictionary<string, long> LoginsByEmail { get; init; } = null!;
    private ILookup<string, long> LoginsByName { get; init; } = null!;
    private Dictionary<long, Person> Linked { get; init; } = null!;
    private HashSet<long>? Reach { get; init; }

    public required Dictionary<string, Employee> Employees { get; init; }
    public required HashSet<string> Deleted { get; init; }
    public required Dictionary<long, EmployeeProfile> Profiles { get; init; }
    public required Dictionary<long, LeaveType> LeaveTypes { get; init; }
    /// <summary>Opening balances already recorded.</summary>
    public required HashSet<(long Employee, long Type, int Year)> Opened { get; init; }

    public static async Task<EmployeeRegister> LoadAsync(AppDbContext db, IAccessScope scope, EmployeeImportOptions options, CancellationToken ct)
    {
        // Deleted ones too: their numbers and accounts are not given again.
        var all = await db.Employees.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
        var current = all.Where(e => !e.IsDeleted).ToList();
        var units = (await db.OrgUnits.AsNoTracking().Where(u => u.IsActive).Select(u => new { u.Id, u.ParentId, u.Name }).ToListAsync(ct))
            .Select(u => new UnitRow(u.Id, u.ParentId, ArabicText.Key(u.Name))).ToList();
        var seats = (await db.Positions.AsNoTracking().Where(p => p.IsActive)
                .Select(p => new { p.Id, p.OrgUnitId, p.Title, p.CurrentOccupantUserId }).ToListAsync(ct))
            .Select(p => new SeatRow(p.Id, p.OrgUnitId, p.Title, ArabicText.Key(p.Title), p.CurrentOccupantUserId)).ToList();
        var users = (await db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => new { u.Id, u.Email, u.AccountNumber }).ToListAsync(ct))
            .Select(u => (u.Id, Email: u.Email.ToLowerInvariant(), u.AccountNumber)).ToList();
        var numbers = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.AccountNumber != null)
            .Select(u => u.AccountNumber!).ToListAsync(ct);
        var sites = await db.Sites.AsNoTracking().Where(s => s.IsActive).Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        var lookups = await db.Lookups.AsNoTracking().Where(l => l.IsActive).Select(l => new { l.Id, l.Category, l.Name }).ToListAsync(ct);
        var (annual, casual) = (options.AnnualLeaveTypeId ?? 0, options.CasualLeaveTypeId ?? 0);
        var opened = await db.LeaveBalanceMovements.AsNoTracking()
            .Where(m => m.Kind == LeaveMovementKind.Opening && (m.LeaveTypeId == annual || m.LeaveTypeId == casual))
            .Select(m => new { m.EmployeeId, m.LeaveTypeId, m.Year }).ToListAsync(ct);

        return new EmployeeRegister
        {
            Units = units.ToDictionary(u => u.Id),
            UnitsByName = units.ToLookup(u => u.Key),
            Seats = seats.ToDictionary(s => s.Id),
            SeatsByUnit = seats.ToLookup(s => s.OrgUnitId),
            Seated = current.Where(e => e.PositionId is not null && e.Status != EmployeeStatus.Terminated)
                .ToLookup(e => e.PositionId!.Value, e => new Person(e.Id, e.FullName)),
            Sites = sites.ToLookup(s => ArabicText.Key(s.Name), s => s.Id),
            Lookups = lookups.ToLookup(l => (l.Category, ArabicText.Key(l.Name)), l => l.Id),
            LoginsByNumber = users.Where(u => u.AccountNumber is not null).ToDictionary(u => u.AccountNumber!, u => u.Id),
            AccountNumbers = numbers.ToHashSet(),
            LoginsByEmail = users.Where(u => u.Email.Length > 0).GroupBy(u => u.Email).ToDictionary(g => g.Key, g => g.First().Id),
            LoginsByName = users.Where(u => u.Email.Length > 0).ToLookup(u => u.Email.Split('@')[0], u => u.Id),
            Linked = all.Where(e => e.UserId is not null).ToDictionary(e => e.UserId!.Value, e => new Person(e.Id, e.FullName)),
            Reach = (await EmployeeService.ReachedUnitsAsync(db, scope, ct))?.ToHashSet(),
            Employees = current.ToDictionary(e => e.EmployeeNumber, StringComparer.OrdinalIgnoreCase),
            Deleted = all.Where(e => e.IsDeleted).Select(e => e.EmployeeNumber).ToHashSet(StringComparer.OrdinalIgnoreCase),
            Profiles = await db.EmployeeProfiles.AsNoTracking().ToDictionaryAsync(p => p.EmployeeId, ct),
            LeaveTypes = await db.LeaveTypes.AsNoTracking().Where(t => t.Id == annual || t.Id == casual).ToDictionaryAsync(t => t.Id, ct),
            Opened = opened.Select(m => (m.EmployeeId, m.LeaveTypeId, m.Year)).ToHashSet(),
        };
    }

    /// <summary>Whether the caller may work on the employees of a unit.</summary>
    public bool Reaches(long unitId) => Reach is null || Reach.Contains(unitId);

    /// <summary>A unit by its name. A name several units share is written with the one above it: «الدائرة / القسم».</summary>
    public (long? Id, string? Problem) Unit(string name)
    {
        var found = UnitsByName[ArabicText.Key(name)].ToList();
        if (found.Count == 0 && name.Contains('/'))
        {
            var path = name.Split('/').Select(ArabicText.Key).Where(p => p.Length > 0).ToList();
            if (path.Count > 1) found = UnitsByName[path[^1]].Where(u => IsUnder(u, path.Take(path.Count - 1))).ToList();
        }
        return found.Count switch
        {
            0 => (null, $"الوحدة «{name}» غير موجودة في الهيكل التنظيمي"),
            > 1 => (null, $"يوجد {found.Count} وحدات باسم «{name}». اكتبها مع الوحدة الأعلى: الدائرة / القسم"),
            _ when !Reaches(found[0].Id) => (null, $"الوحدة «{name}» خارج نطاق صلاحيتك"),
            _ => (found[0].Id, null),
        };
    }

    /// <summary>Whether the units named are above this one, the nearest last. Others may be between them.</summary>
    private bool IsUnder(UnitRow unit, IEnumerable<string> above)
    {
        var left = new Stack<string>(above);
        var seen = new HashSet<long>();
        for (var id = unit.ParentId; left.Count > 0 && id is { } parent && seen.Add(parent) && Units.TryGetValue(parent, out var up); id = up.ParentId)
            if (up.Key == left.Peek()) left.Pop();
        return left.Count == 0;
    }

    /// <summary>A seat of the unit by its title, or by how the title starts when only one starts so («رئيس قسم»).</summary>
    public (long? Id, string? Problem) Seat(long unitId, string title)
    {
        var key = ArabicText.Key(title);
        var seats = SeatsByUnit[unitId].ToList();
        var found = seats.Where(s => s.Key == key).ToList();
        if (found.Count == 0) found = seats.Where(s => s.Key.StartsWith(key + " ", StringComparison.Ordinal)).ToList();
        if (found.Count == 1) return (found[0].Id, null);
        var known = seats.Count == 0 ? "لا مقاعد في هذه الوحدة" : $"مقاعد الوحدة: {string.Join("، ", seats.Take(5).Select(s => s.Title))}";
        return (null, found.Count > 1 ? $"يوجد أكثر من مقعد باسم «{title}» في الوحدة. {known}" : $"المنصب «{title}» غير موجود في الوحدة. {known}");
    }

    /// <summary>Who holds a seat, other than the employee being placed. The same test the seat itself applies (SeatOccupancy).</summary>
    public string? SeatHolder(long seatId, long? employeeId, long? userId)
    {
        if (Seated[seatId].FirstOrDefault(p => p.Id != employeeId) is { } holder) return holder.Name;
        return Seats[seatId].OccupantUserId is { } occupant && occupant != userId
            ? Linked.GetValueOrDefault(occupant)?.Name ?? "حساب غير مرتبط بموظف" : null;
    }

    public long? Site(string name) => First(Sites[ArabicText.Key(name)]);
    public long? Lookup(string category, string name) => First(Lookups[(category, ArabicText.Key(name))]);

    /// <summary>An account by its account number, by its whole address, or by the part before the @ («DOMAIN\user» too)
    /// when only one has it.</summary>
    public long? Login(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (LoginsByNumber.TryGetValue(Auth.AuthService.NormalizeAccountNumber(name), out var byNumber)) return byNumber;
        var key = name.Trim().ToLowerInvariant();
        if (LoginsByEmail.TryGetValue(key, out var id)) return id;
        if (key.Contains('@')) return null;
        var matches = LoginsByName[key[(key.LastIndexOf('\\') + 1)..]].ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>The active account whose account number is <paramref name="number"/>.</summary>
    public long? ByNumber(string number) => LoginsByNumber.TryGetValue(Auth.AuthService.NormalizeAccountNumber(number), out var id) ? id : null;

    /// <summary>Whether any account, active or not, already has this account number.</summary>
    public bool NumberTaken(string number) => AccountNumbers.Contains(Auth.AuthService.NormalizeAccountNumber(number));

    public string? AccountHolder(long userId, long? employeeId) =>
        Linked.GetValueOrDefault(userId) is { } holder && holder.Id != employeeId ? holder.Name : null;

    private static long? First(IEnumerable<long> ids) => ids.Select(id => (long?)id).FirstOrDefault();
}
