using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Core;

// RowVersion travels as base64. It is ignored on create and mandatory on update: an update is rejected
// when the token is missing or when the row has changed since the caller read it.

public sealed record SiteDto(long Id, string Name, string? NameEn, string Code, bool IsActive, string RowVersion,
    decimal? Latitude = null, decimal? Longitude = null, int? PunchRadiusMeters = null);

/// <summary>Latitude and Longitude go together: both or neither.</summary>
public sealed record SaveSiteRequest(string Name, string? NameEn, string Code, bool IsActive = true, string? RowVersion = null,
    decimal? Latitude = null, decimal? Longitude = null, int? PunchRadiusMeters = null);

public sealed record SiteLocationDto(
    long Id, long SiteId, string Name, string? NameEn, string Code, string Kind, bool IsActive, string RowVersion);

public sealed record SaveSiteLocationRequest(
    string Name, string? NameEn, string Code, string Kind, bool IsActive = true, string? RowVersion = null);

public sealed record EmployeeDto(
    long Id, string EmployeeNumber, string FullName, string? FullNameEn, string Category, string Status,
    long OrgUnitId, string? OrgUnitName, long? PositionId, string JobTitle, long? SiteId, string? SiteName,
    DateOnly? HireDate, long? UserId, string RowVersion, string? UserName = null,
    /// <summary>Where they are seconded today, and until when.</summary>
    string? SecondedSiteName = null, DateOnly? SecondedUntil = null);

/// <summary>Links the employee to a login account (or unlinks it with a null <see cref="UserId"/>). The account
/// is what self-service, approvals and "my requests" use to find the employee behind the signed-in user.</summary>
public sealed record LinkEmployeeAccountRequest(long? UserId, string? RowVersion);

public sealed record SetEmployeeSiteRequest(long SiteId, string? RowVersion);

/// <summary>HR correcting a category filed wrongly (مثبّت، عقد، مياومة). The reason is kept in the audit trail.</summary>
public sealed record SetEmployeeCategoryRequest(string Category, string? Reason, string? RowVersion);

/// <summary>The same for several at once. Those who already have one are left as they are.</summary>
public sealed record FillEmployeeSitesRequest(long SiteId, IReadOnlyList<long> EmployeeIds);
public sealed record FillEmployeeSitesResult(int Filled, int Skipped);

/// <summary>A login account already held by an employee. The name is withheld (null) when that
/// employee is outside the caller's scope: the picker only needs to know the account is taken.</summary>
public sealed record LinkedAccountDto(long UserId, long EmployeeId, string? EmployeeName);

/// <summary>Status is absent on purpose: it changes through personnel actions, not through an edit.</summary>
public sealed record SaveEmployeeRequest(
    string EmployeeNumber, string FullName, string? FullNameEn, string Category,
    long OrgUnitId, long? PositionId, string JobTitle, long? SiteId,
    DateOnly? HireDate, long? UserId, string? RowVersion = null);

public sealed record EmployeeListQuery(
    string? Search = null, long? OrgUnitId = null, long? SiteId = null,
    string? Category = null, string? Status = null, int Page = 1, int PageSize = 20, bool WithoutSite = false);

public interface ISiteService
{
    Task<IReadOnlyList<SiteDto>> ListAsync(CancellationToken ct = default);
    Task<Result<SiteDto>> CreateAsync(SaveSiteRequest request, CancellationToken ct = default);
    Task<Result<SiteDto>> UpdateAsync(long id, SaveSiteRequest request, CancellationToken ct = default);
    Task<Result<bool>> DeleteAsync(long id, CancellationToken ct = default);

    Task<IReadOnlyList<SiteLocationDto>> ListLocationsAsync(long siteId, CancellationToken ct = default);
    Task<Result<SiteLocationDto>> CreateLocationAsync(long siteId, SaveSiteLocationRequest request, CancellationToken ct = default);
    Task<Result<SiteLocationDto>> UpdateLocationAsync(long id, SaveSiteLocationRequest request, CancellationToken ct = default);
    Task<Result<bool>> DeleteLocationAsync(long id, CancellationToken ct = default);
}

public interface IEmployeeService
{
    Task<PagedResult<EmployeeDto>> ListAsync(EmployeeListQuery query, CancellationToken ct = default);
    Task<Result<EmployeeDto>> GetAsync(long id, CancellationToken ct = default);
    Task<Result<EmployeeDto>> CreateAsync(SaveEmployeeRequest request, CancellationToken ct = default);
    Task<Result<EmployeeDto>> UpdateAsync(long id, SaveEmployeeRequest request, CancellationToken ct = default);
    Task<Result<bool>> DeleteAsync(long id, CancellationToken ct = default);
    /// <summary>The place of work of somebody registered without one (launch data). Once there is one, it changes through an
    /// approved transfer, like the grade and the appointment type.</summary>
    Task<Result<FillEmployeeSitesResult>> FillSitesAsync(FillEmployeeSitesRequest request, CancellationToken ct = default);
    Task<Result<EmployeeDto>> SetSiteAsync(long id, SetEmployeeSiteRequest request, CancellationToken ct = default);
    Task<Result<EmployeeDto>> SetCategoryAsync(long id, SetEmployeeCategoryRequest request, CancellationToken ct = default);
    Task<Result<EmployeeDto>> LinkAccountAsync(long id, LinkEmployeeAccountRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<LinkedAccountDto>> LinkedAccountsAsync(CancellationToken ct = default);
}
