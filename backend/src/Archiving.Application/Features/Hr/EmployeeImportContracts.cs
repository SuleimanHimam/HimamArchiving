using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Hr;

/// <summary>The leave types the two opening-balance columns go to. Without one its column is left out.</summary>
public sealed record EmployeeImportOptions(long? AnnualLeaveTypeId, long? CasualLeaveTypeId, bool DryRun);

/// <summary>Something about a row: an error leaves the row out, a warning does not. Never quotes a sensitive value.</summary>
public sealed record EmployeeImportIssue(int Row, string? EmployeeNumber, bool IsError, string Message);

/// <param name="Added">New employees.</param>
/// <param name="Completed">Employees already registered who had something missing filled in.</param>
/// <param name="Unchanged">Employees already registered with nothing to add.</param>
/// <param name="Failed">Rows left out because of an error.</param>
/// <param name="NotStored">Filled columns the platform has no place for, by their title.</param>
public sealed record EmployeeImportResult(bool DryRun, int Rows, int Added, int Completed, int Unchanged, int Failed,
    IReadOnlyList<EmployeeImportIssue> Issues, IReadOnlyList<string> NotStored);

/// <summary>
/// Brings the staff already in service in from the Excel template the Authority fills in, once at launch. New staff come
/// through an approved hire action. Uploading the file again is safe: nobody is added twice and nothing already entered is
/// overwritten, only what is missing is filled in.
/// </summary>
public interface IEmployeeImportService
{
    byte[] Template();
    Task<Result<EmployeeImportResult>> ImportAsync(Stream file, EmployeeImportOptions options, CancellationToken ct = default);
}
