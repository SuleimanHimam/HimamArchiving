using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Organization;

/// <summary>One unit of the structure as the tree and chart views show it: its place in the tree, its
/// head's seat and who sits in it, and how many seats and employees it has. Flat; the client nests it.</summary>
public sealed record OrgTreeNodeDto(
    long Id,
    long? ParentId,
    string Name,
    string? NameEn,
    string? Code,
    string Type,
    int SortOrder,
    bool IsActive,
    long? ManagerPositionId,
    string? ManagerSeatTitle,
    string? ManagerName,
    int Seats,
    int VacantSeats,
    int Employees,
    long? SiteId,
    string? SiteName,
    string? ActingManagerName = null,
    DateOnly? ActingManagerUntil = null);

/// <summary>
/// Read side of the structure: the whole tree in one call for the table and chart views, and the
/// structure written back out in the import file's own shape, so a corrected structure can be edited
/// as a file and imported again.
/// </summary>
public interface IOrgStructureService
{
    Task<IReadOnlyList<OrgTreeNodeDto>> TreeAsync(long? institutionId, CancellationToken ct = default);

    /// <summary>The institution's structure as an import file. Fails when it has no single top unit.</summary>
    Task<Result<OrgImportRequest>> ExportAsync(long? institutionId, CancellationToken ct = default);
}
