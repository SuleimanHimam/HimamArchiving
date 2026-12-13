namespace Archiving.Application.Common.Interfaces;

/// <summary>Appends tamper-evident (hash-chained) entries to the audit trail.</summary>
public interface IAuditWriter
{
    /// <summary>Entries written so far in this request. The request filter adds its general entry only when nothing
    /// more precise was written.</summary>
    int Written => 0;

    Task WriteAsync(
        string action,
        string entityType,
        long entityId,
        string? entityTitle = null,
        string? oldValues = null,
        string? newValues = null,
        CancellationToken ct = default);
}
