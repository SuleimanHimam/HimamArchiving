using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Organization;

/// <summary>One unit of an imported structure. <see cref="Level"/> is the structure's own word for it:
/// presidency, office, advisor, assistant, committee, unit, deputy, directorate, department, section, division.</summary>
public sealed record OrgImportNode(
    string Name, string Level, bool HasDeputyDirector = false, IReadOnlyList<OrgImportNode>? Children = null);

/// <summary>The import file: <c>{ "root": { … } }</c>. Other top-level fields are ignored.</summary>
public sealed record OrgImportRequest(OrgImportNode Root);

/// <summary>What an import did (or, on a dry run, would do).</summary>
public sealed record OrgImportResult(bool DryRun, int UnitsCreated, int UnitsExisting, int SeatsCreated, IReadOnlyList<string> Warnings);

/// <summary>
/// Loads an approved organisational structure from a file rather than from seed data in the code: the
/// real structure is confidential and must never sit in the repository. Additive and idempotent — a unit
/// that already exists under the same parent with the same name is kept as it is, so the import can be
/// run again after the file grows. Every unit gets its manager seat, which approval routing reads.
/// </summary>
public interface IOrgStructureImportService
{
    Task<Result<OrgImportResult>> ImportAsync(OrgImportRequest request, bool dryRun, CancellationToken ct = default);
}
