using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Supply;

// اللوازم والمخازن. Enum values travel as their names. Quantities decimal, money decimal(18,2).

// ---- Settings, catalogue, warehouses, quotas ----

public sealed record SupplySettingsDto(IReadOnlyDictionary<string, long?> Workflows, decimal? ReplacementCostPercent,
    int? WarrantyAlertDays, int? SuspendedRequestDays, int? StagnantDays, int? CountOverdueDays,
    IReadOnlyList<ApprovalPathDto> Paths,
    /// <summary>Who a work order may be given to. Empty = anybody who can sign in.</summary>
    IReadOnlyList<long>? TechnicianIds = null);
/// <summary>An approval path a supply document may take. Not active: still linked, but nothing can be submitted on it.</summary>
public sealed record ApprovalPathDto(long Id, string Name, bool IsActive);
public sealed record SaveSupplySettingsRequest(IReadOnlyDictionary<string, long?> Workflows, decimal? ReplacementCostPercent,
    int? WarrantyAlertDays, int? SuspendedRequestDays, int? StagnantDays, int? CountOverdueDays, IReadOnlyList<long>? TechnicianIds = null);

public sealed record ItemCategoryDto(long Id, long? ParentId, string Code, string Name, string Kind, bool IsActive, int ItemCount, string RowVersion);
public sealed record SaveItemCategoryRequest(long? ParentId, string Code, string Name, string Kind, bool IsActive, string? RowVersion = null);

public sealed record ItemDto(long Id, string Code, string Name, long CategoryId, string CategoryName, string Kind, string Unit,
    decimal? ReorderLevel, decimal? MinLevel, int? UsefulLifeMonths, int? WarrantyMonths, bool IsActive, string RowVersion);
public sealed record SaveItemRequest(string Code, string Name, long CategoryId, string Unit, decimal? ReorderLevel, decimal? MinLevel,
    int? UsefulLifeMonths, int? WarrantyMonths, bool IsActive, string? RowVersion = null);

/// <summary>Catalogue row with stock per warehouse (دليل الأصناف). Total = sum over warehouses; Low = total ≤ reorder level.</summary>
public sealed record ItemStockDto(ItemDto Item, IReadOnlyDictionary<long, decimal> ByWarehouse, decimal Total, bool Low);

public sealed record WarehouseDto(long Id, string Code, string Name, string Kind, long? SiteId, string? SiteName,
    long? KeeperEmployeeId, string? KeeperName, bool IsActive, bool IsMine, string RowVersion,
    /// <summary>The count that holds its movements until it is approved; null when none does.</summary>
    string? FrozenBy = null);
public sealed record SaveWarehouseRequest(string Code, string Name, string Kind, long? SiteId, long? KeeperEmployeeId, bool IsActive,
    string? RowVersion = null);

public sealed record MonthlyQuotaDto(long Id, long OrgUnitId, string OrgUnitName, long ItemId, string ItemName, string Unit,
    long WarehouseId, string WarehouseName, decimal Quantity, bool IsActive);
public sealed record SaveMonthlyQuotaRequest(long OrgUnitId, long ItemId, long WarehouseId, decimal Quantity, bool IsActive);

public interface ISupplyCatalogService
{
    Task<SupplySettingsDto> GetSettingsAsync(CancellationToken ct = default);
    Task<Result<SupplySettingsDto>> SaveSettingsAsync(SaveSupplySettingsRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<ItemCategoryDto>> CategoriesAsync(CancellationToken ct = default);
    Task<Result<ItemCategoryDto>> SaveCategoryAsync(long? id, SaveItemCategoryRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<ItemDto>> ItemsAsync(bool activeOnly, CancellationToken ct = default);
    Task<Result<ItemDto>> SaveItemAsync(long? id, SaveItemRequest request, CancellationToken ct = default);

    /// <summary>All warehouses (names are not sensitive: requesters pick one). IsMine marks the caller's scope.</summary>
    Task<IReadOnlyList<WarehouseDto>> WarehousesAsync(CancellationToken ct = default);
    Task<Result<WarehouseDto>> SaveWarehouseAsync(long? id, SaveWarehouseRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<MonthlyQuotaDto>> QuotasAsync(CancellationToken ct = default);
    Task<Result<MonthlyQuotaDto>> SaveQuotaAsync(long? id, SaveMonthlyQuotaRequest request, CancellationToken ct = default);
    Task<Result<bool>> DeleteQuotaAsync(long id, CancellationToken ct = default);
}

/// <summary>Update: items already in the catalogue take what the file says, instead of staying as they are. Kind: what the rows
/// that do not say it are, for a list of one type.</summary>
public sealed record ItemImportOptions(bool Update, string? Kind, bool DryRun);
/// <summary>Row = the line in the sheet. An error leaves the row out, a warning does not.</summary>
public sealed record ItemImportIssue(string Sheet, int Row, string Code, bool IsError, string Message);
public sealed record ItemImportCategory(string Name, string Kind, int Items);
public sealed record ItemImportResult(bool DryRun, int Rows, int Added, int Updated, int Unchanged, int Failed,
    IReadOnlyList<ItemImportIssue> Issues, IReadOnlyList<ItemImportCategory> NewCategories, IReadOnlyList<string> NotStored);

/// <summary>The item catalogue from a workbook. It brings in items and their categories, and no quantities: stock enters by an approved document.</summary>
public interface IItemImportService
{
    byte[] Template();
    Task<Result<ItemImportResult>> ImportAsync(Stream file, ItemImportOptions options, CancellationToken ct = default);
}

// ---- Stock, assets, custody, dashboard, reports ----

public sealed record AssetQuery(string? Search, string? Status, long? ItemId, long? WarehouseId, long? EmployeeId, long? OrgUnitId,
    int Page = 1, int PageSize = 25);

public sealed record AssetDto(long Id, string AssetNumber, string Barcode, long ItemId, string ItemName, string? SerialNumber,
    string Status, string Condition, long? WarehouseId, string? WarehouseName, string? HolderType, long? HolderEmployeeId,
    long? HolderOrgUnitId, string? HolderName, DateOnly? PurchaseDate, decimal? Value, DateOnly? WarrantyEndDate,
    DateOnly? LastCountedDate, string RowVersion,
    /// <summary>In the holder's own list: the return waiting for the keeper to receive it.</summary>
    string? PendingReturn = null);

public sealed record SaveAssetRequest(string? SerialNumber, decimal? Value, DateOnly? PurchaseDate, DateOnly? WarrantyEndDate, string? Reason, string? RowVersion);
public sealed record AssetEventDto(DateTime At, string Kind, string? DocumentNumber, long? DocumentId, string Description);
public sealed record AssetWorkOrderDto(long Id, string Number, string Description, string Status, decimal Cost, DateTime CreatedAt);
public sealed record AssetCardDto(AssetDto Asset, IReadOnlyList<AssetEventDto> History, IReadOnlyList<AssetWorkOrderDto> Maintenance,
    int FaultCount, decimal MaintenanceCost, bool SuggestReplacement);

public sealed record CustodyQuery(long? EmployeeId, long? OrgUnitId, bool IncludeStaff = true);
/// <summary>كشف العهدة: open custody of an employee, or of a unit (its own + its staff's), plus the unit's consumption this month.</summary>
public sealed record CustodySheetDto(IReadOnlyList<AssetDto> Assets, int AssetCount, decimal TotalValue, decimal ConsumptionThisMonth);

/// <summary>Somebody who answers for pieces now: an employee, or a unit itself when the employee is null.</summary>
public sealed record CustodyHolderDto(long? EmployeeId, string? EmployeeNumber, string? EmployeeName, long OrgUnitId, string OrgUnitName,
    int AssetCount, decimal TotalValue);
/// <summary>The warehouses and units whose quantities are left out of what the caller is shown: they are counting them.</summary>
public sealed record BlindDto(IReadOnlyList<string> Names);

public sealed record SupplyAlertDto(string Kind, string Title, string? Detail, string? Link);
public sealed record ConsumptionPointDto(int Year, int Month, long OrgUnitId, string OrgUnitName, decimal Quantity);
public sealed record LowStockDto(long ItemId, string ItemName, string Unit, decimal Balance, decimal? ReorderLevel, decimal? MinLevel);
public sealed record SupplyDashboardDto(int CriticalStock, int PendingRequests, int OpenWorkOrders, int AssetsInCustody,
    IReadOnlyList<LowStockDto> LowStock, IReadOnlyList<ConsumptionPointDto> Consumption,
    IReadOnlyList<IssueRequestDto> AwaitingFulfilment, IReadOnlyList<WorkOrderDto> WorkOrders, IReadOnlyList<SupplyAlertDto> Alerts);

public sealed record ItemCardLineDto(DateOnly Date, string? DocumentNumber, long DocumentId, string DocumentType, long WarehouseId,
    string WarehouseName, decimal In, decimal Out, decimal Balance);
public sealed record ItemCardDto(ItemDto Item, decimal Opening, IReadOnlyList<ItemCardLineDto> Lines, decimal Closing);
public sealed record WarehouseBalanceDto(long ItemId, string ItemCode, string ItemName, string Unit, string Kind, long WarehouseId,
    string WarehouseName, decimal Balance);
public sealed record ConsumptionRowDto(long OrgUnitId, string OrgUnitName, long ItemId, string ItemName, string Unit,
    decimal Quantity, decimal PreviousQuantity);
public sealed record MaintenanceCostRowDto(long? AssetId, string? AssetNumber, string? ItemName, int Orders, decimal Cost);
public sealed record StagnantItemDto(long ItemId, string ItemName, string Unit, decimal Balance, DateOnly? LastMovement);

/// <summary>Items on hand that have not moved for <paramref name="Days"/> days.</summary>
public sealed record StagnantReportDto(int Days, IReadOnlyList<StagnantItemDto> Items);

/// <summary>A file to print or to open in Excel.</summary>
public sealed record SupplyFile(byte[] Content, string ContentType, string FileName);

/// <summary>What a report is asked for. Each report reads the parts it needs; Format is "pdf" (default) or "xlsx".</summary>
public sealed record ReportFileQuery(string? Format = null, long? WarehouseId = null, long? ItemId = null, DateOnly? From = null, DateOnly? To = null,
    long? EmployeeId = null, long? OrgUnitId = null, int? Days = null);

/// <summary>An employee as the supply screens pick one: a name and a number, nothing from the employee file.</summary>
public sealed record SupplyEmployeeDto(long Id, string EmployeeNumber, string FullName, string? JobTitle = null, string? OrgUnitName = null);

public interface ISupplyStockService
{
    /// <summary>Active employees custody may be given to: all of them for whoever keeps a warehouse, else the caller's units.</summary>
    Task<IReadOnlyList<SupplyEmployeeDto>> EmployeesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ItemStockDto>> CatalogueStockAsync(CancellationToken ct = default);
    /// <summary>Null while the caller is counting that warehouse.</summary>
    Task<IReadOnlyDictionary<long, decimal>?> AvailableAsync(long warehouseId, CancellationToken ct = default);
    Task<PagedResult<AssetDto>> AssetsAsync(AssetQuery query, CancellationToken ct = default);
    Task<Result<AssetDto>> FindByBarcodeAsync(string barcode, CancellationToken ct = default);
    Task<Result<AssetCardDto>> AssetCardAsync(long id, CancellationToken ct = default);
    /// <summary>What was bought and for how much, put right after the piece was recorded.</summary>
    Task<Result<AssetDto>> UpdateAssetAsync(long id, SaveAssetRequest request, CancellationToken ct = default);
    Task<Result<CustodySheetDto>> CustodyAsync(CustodyQuery query, CancellationToken ct = default);
    /// <summary>Everybody with something in their custody, in the caller's scope.</summary>
    Task<IReadOnlyList<CustodyHolderDto>> CustodyHoldersAsync(CancellationToken ct = default);
    Task<BlindDto> BlindAsync(CancellationToken ct = default);
    /// <summary>The signed-in employee's own custody (self-service / employee file).</summary>
    Task<IReadOnlyList<AssetDto>> MyCustodyAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AssetDto>> EmployeeCustodyAsync(long employeeId, CancellationToken ct = default);
    Task<SupplyDashboardDto> DashboardAsync(CancellationToken ct = default);

    Task<IReadOnlyList<WarehouseBalanceDto>> BalancesReportAsync(long? warehouseId, CancellationToken ct = default);
    Task<Result<ItemCardDto>> ItemCardAsync(long itemId, long? warehouseId, DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<ConsumptionRowDto>> ConsumptionReportAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<MaintenanceCostRowDto>> MaintenanceReportAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    /// <summary>Days null = the supply setting.</summary>
    Task<StagnantReportDto> StagnantReportAsync(int? days = null, CancellationToken ct = default);
    /// <summary>A report on paper or in Excel: balances, item-card, consumption, maintenance, stagnant or custody. Audited.</summary>
    Task<Result<SupplyFile>> ReportFileAsync(string report, ReportFileQuery query, CancellationToken ct = default);
}

// ---- Documents (المحاضر) ----

public sealed record DocumentQuery(string? Type, string? Status, string? Search, int Page = 1, int PageSize = 25);

public sealed record DocumentLineDto(long Id, long ItemId, string ItemName, string ItemKind, string Unit, decimal Quantity,
    long? AssetId, string? AssetNumber, string? SerialNumber, string? Barcode, string? Condition, decimal? UnitValue,
    DateOnly? PurchaseDate, long? WarehouseId, long? HolderEmployeeId, long? HolderOrgUnitId, string? Note,
    string? FromName = null);

public sealed record SupplyDocumentDto(long Id, string? Number, string Type, string Status, DateOnly DocDate, string Title, string? Notes,
    long? WarehouseId, string? WarehouseName, long? TargetWarehouseId, string? TargetWarehouseName,
    long? RecipientEmployeeId, long? RecipientOrgUnitId, string? RecipientName, string? Supplier, string? InvoiceNumber,
    string? ReceivedByName, long? IssueRequestId, long? CountCycleId, long? WorkOrderId, long? ApprovalRequestId,
    DateTime? ExecutedAt, string? DecisionNote, string? CreatedByName, DateTime CreatedAt, IReadOnlyList<DocumentLineDto> Lines,
    string RowVersion, long? RequesterUserId = null, string? DisposalReason = null, string? DisposalCommittee = null);

public sealed record SaveDocumentLine(long ItemId, decimal Quantity, long? AssetId, string? SerialNumber, string? Barcode,
    string? Condition, decimal? UnitValue, DateOnly? PurchaseDate, long? WarehouseId, long? HolderEmployeeId, long? HolderOrgUnitId,
    string? Note);

/// <param name="Conditions">The condition each piece came back in, by line; what is not named stays as written.</param>
public sealed record ConfirmReceiptRequest(IReadOnlyDictionary<long, string>? Conditions);
public sealed record ReturnCustodyRequest(IReadOnlyList<long> AssetIds, long WarehouseId, string? Note);
public sealed record RefuseReturnRequest(string? Reason);

public sealed record SaveDocumentRequest(string Type, DateOnly DocDate, string Title, string? Notes, long? WarehouseId,
    long? TargetWarehouseId, long? RecipientEmployeeId, long? RecipientOrgUnitId, string? Supplier, string? InvoiceNumber,
    string? ReceivedByName, IReadOnlyList<SaveDocumentLine> Lines, string? RowVersion = null,
    string? DisposalReason = null, string? DisposalCommittee = null);

public sealed record DocumentCountsDto(IReadOnlyDictionary<string, int> ByType, int Total);

public interface ISupplyDocumentService
{
    Task<PagedResult<SupplyDocumentDto>> ListAsync(DocumentQuery query, CancellationToken ct = default);
    Task<DocumentCountsDto> CountsAsync(CancellationToken ct = default);
    Task<Result<SupplyDocumentDto>> GetAsync(long id, CancellationToken ct = default);
    Task<Result<SupplyDocumentDto>> CreateAsync(SaveDocumentRequest request, CancellationToken ct = default);
    Task<Result<SupplyDocumentDto>> UpdateAsync(long id, SaveDocumentRequest request, CancellationToken ct = default);
    /// <summary>Numbers the document and sends it into its type's approval path.</summary>
    Task<Result<SupplyDocumentDto>> SubmitAsync(long id, CancellationToken ct = default);
    Task<Result<SupplyDocumentDto>> CancelAsync(long id, CancellationToken ct = default);
    /// <summary>Takes back a document still with its approvers, as a draft again (a count's adjustment: cancelled, and the
    /// count goes back to its result). For whoever submitted it, or the system administrator.</summary>
    Task<Result<SupplyDocumentDto>> WithdrawAsync(long id, string reason, CancellationToken ct = default);
    /// <summary>Who holds the document now and who decided each level.</summary>
    Task<Result<Core.ApprovalProgressDto>> ProgressAsync(long id, CancellationToken ct = default);
    /// <summary>MOV: the receiving keeper confirms; only now does stock leave one warehouse and enter the other.</summary>
    /// <summary>The receiving keeper's word: a transfer arrived, or an employee's returned pieces did, as they came back.</summary>
    Task<Result<SupplyDocumentDto>> ConfirmReceiptAsync(long id, ConfirmReceiptRequest? request = null, CancellationToken ct = default);
    /// <summary>The caller hands pieces of their own custody back: they stay theirs until the warehouse's keeper confirms.</summary>
    Task<Result<string>> ReturnMineAsync(ReturnCustodyRequest request, CancellationToken ct = default);
    /// <summary>The keeper did not receive what an employee said they returned. The custody stays as it was.</summary>
    Task<Result<SupplyDocumentDto>> RefuseReturnAsync(long id, string reason, CancellationToken ct = default);
    /// <summary>The document on paper. Printing is audited.</summary>
    Task<Result<SupplyFile>> PrintAsync(long id, CancellationToken ct = default);
}

// ---- Issue requests (طلبات الصرف) ----

public sealed record IssueRequestQuery(string? Status, bool Mine, int Page = 1, int PageSize = 25);
public sealed record IssueRequestLineDto(long Id, long ItemId, string ItemName, string ItemKind, string Unit, decimal Quantity,
    decimal IssuedQuantity,
    /// <summary>Null when the caller is counting that warehouse.</summary>
    decimal? Available,
    /// <summary>Pieces of the same item the employee holds already (not for a department's request).</summary>
    int AlreadyHeld = 0);
public sealed record IssueRequestDto(long Id, string? Number, long RequesterEmployeeId, string? RequesterName, long OrgUnitId,
    string? OrgUnitName, bool ForDepartment, long WarehouseId, string? WarehouseName, string Justification, string Status,
    long? ApprovalRequestId, DateTime? DecidedAt, DateTime? SuspendedAt, string? DecisionNote, DateTime CreatedAt,
    IReadOnlyList<IssueRequestLineDto> Lines, IReadOnlyList<long> DocumentIds, string RowVersion, long? RequesterUserId = null,
    string? SuspendedByName = null, IReadOnlyList<IssueRequestDocumentDto>? Documents = null);
/// <summary>A document the request was issued by.</summary>
public sealed record IssueRequestDocumentDto(long Id, string? Number, DateOnly DocDate, string Status);
public sealed record SaveIssueRequestLine(long ItemId, decimal Quantity);
public sealed record SaveIssueRequest(long? EmployeeId, bool ForDepartment, long WarehouseId, string Justification,
    IReadOnlyList<SaveIssueRequestLine> Lines, string? RowVersion = null);
/// <summary>The keeper's fulfilment: quantities per line, and the asset pieces picked by barcode for asset items.</summary>
public sealed record FulfilLine(long LineId, decimal Quantity, IReadOnlyList<long>? AssetIds);
public sealed record FulfilIssueRequest(IReadOnlyList<FulfilLine> Lines, string? ReceivedByName, string? RowVersion);
/// <param name="Reason">"Exists": this month's request is there already, with its number and state. "NoHead": the department has no head to raise it for.</param>
public sealed record QuotaSkipDto(string OrgUnitName, string Reason, string? RequestNumber, string? RequestStatus);
public sealed record QuotaRunResult(int Created, IReadOnlyList<QuotaSkipDto> Skipped);

public interface IIssueRequestService
{
    Task<PagedResult<IssueRequestDto>> ListAsync(IssueRequestQuery query, CancellationToken ct = default);
    Task<Result<IssueRequestDto>> GetAsync(long id, CancellationToken ct = default);
    Task<Result<IssueRequestDto>> CreateAsync(SaveIssueRequest request, CancellationToken ct = default);
    Task<Result<IssueRequestDto>> UpdateAsync(long id, SaveIssueRequest request, CancellationToken ct = default);
    Task<Result<IssueRequestDto>> SubmitAsync(long id, CancellationToken ct = default);
    Task<Result<IssueRequestDto>> CancelAsync(long id, CancellationToken ct = default);
    /// <summary>Keeper: nothing more will be issued. What was issued stays and the request ends as issued; with nothing
    /// issued it is cancelled. The reason is required, and the requester is told.</summary>
    Task<Result<IssueRequestDto>> CloseAsync(long id, string reason, CancellationToken ct = default);
    /// <summary>Takes back a request still with its approvers: for whoever submitted it, or the system administrator.</summary>
    Task<Result<IssueRequestDto>> WithdrawAsync(long id, string reason, CancellationToken ct = default);
    /// <summary>Who holds the request now and who decided each level.</summary>
    Task<Result<Core.ApprovalProgressDto>> ProgressAsync(long id, CancellationToken ct = default);
    /// <summary>Keeper: issue what is available as an executed ISS document; the rest stays pending.</summary>
    Task<Result<IssueRequestDto>> FulfilAsync(long id, FulfilIssueRequest request, CancellationToken ct = default);
    /// <summary>Keeper: nothing available — suspend and raise a shortage alert.</summary>
    Task<Result<IssueRequestDto>> SuspendAsync(long id, string reason, CancellationToken ct = default);
    /// <summary>Creates and submits this month's request for every department with an active quota. Idempotent per month.</summary>
    Task<Result<QuotaRunResult>> RunQuotasAsync(int year, int month, CancellationToken ct = default);
}

// ---- Counts (الجرد) ----

public sealed record CountCycleDto(long Id, string? Number, string Name, string Scope, long? WarehouseId, string? WarehouseName,
    long? OrgUnitId, string? OrgUnitName, long? SiteId, string? SiteName, DateOnly PlannedDate, bool FreezeMovements, string Status,
    IReadOnlyList<long> CommitteeEmployeeIds, IReadOnlyList<string> CommitteeNames, int EntryCount, long? AdjustmentDocumentId,
    DateTime? ClosedAt, bool IsCommitteeMember, string RowVersion, long? CustodianEmployeeId = null, string? CustodianName = null,
    string? OrganizerName = null);
public sealed record SaveCountCycleRequest(string Name, string Scope, long? WarehouseId, long? OrgUnitId, long? SiteId,
    DateOnly PlannedDate, bool FreezeMovements, IReadOnlyList<long> CommitteeEmployeeIds, string? RowVersion = null,
    long? CustodianEmployeeId = null);
/// <summary>The blind sheet: what to look for, never how many are expected.</summary>
public sealed record CountSheetLineDto(long ItemId, string ItemCode, string ItemName, string Unit, string Kind, long? WarehouseId,
    string? WarehouseName);
public sealed record CountEntryDto(long Id, long? ItemId, string? ItemName, long? WarehouseId, decimal? Quantity, string? Barcode,
    long? AssetId, string? AssetNumber, string? Condition, string? Note, DateTime CreatedAt);
public sealed record SaveCountEntry(long? ItemId, long? WarehouseId, decimal? Quantity, string? Barcode, string? Condition, string? Note);
public sealed record CountVarianceDto(long Id, string Kind, long? ItemId, string? ItemName, long? AssetId, string? AssetNumber,
    string? Barcode, long? WarehouseId, string? WarehouseName, decimal Expected, decimal Counted, decimal Difference,
    string? CountedCondition, string? Description, string? Justification);

public interface ISupplyCountService
{
    Task<IReadOnlyList<CountCycleDto>> ListAsync(CancellationToken ct = default);
    Task<Result<CountCycleDto>> GetAsync(long id, CancellationToken ct = default);
    Task<Result<CountCycleDto>> CreateAsync(SaveCountCycleRequest request, CancellationToken ct = default);
    Task<Result<CountCycleDto>> UpdateAsync(long id, SaveCountCycleRequest request, CancellationToken ct = default);
    Task<Result<CountCycleDto>> StartAsync(long id, CancellationToken ct = default);
    Task<Result<IReadOnlyList<CountSheetLineDto>>> SheetAsync(long id, CancellationToken ct = default);
    Task<Result<IReadOnlyList<CountEntryDto>>> EntriesAsync(long id, CancellationToken ct = default);
    /// <summary>Records a count. The response never carries the expected quantity (blind count, standards §8.3).</summary>
    Task<Result<CountEntryDto>> EnterAsync(long id, SaveCountEntry entry, CancellationToken ct = default);
    Task<Result<bool>> DeleteEntryAsync(long id, long entryId, CancellationToken ct = default);
    /// <summary>Ends counting and compares with the records, on the server.</summary>
    Task<Result<IReadOnlyList<CountVarianceDto>>> ReconcileAsync(long id, CancellationToken ct = default);
    Task<Result<IReadOnlyList<CountVarianceDto>>> VariancesAsync(long id, CancellationToken ct = default);
    Task<Result<CountVarianceDto>> JustifyAsync(long id, long varianceId, string justification, CancellationToken ct = default);
    /// <summary>All variances justified → ADJ document into approval (or close outright when there are none).</summary>
    Task<Result<CountCycleDto>> SettleAsync(long id, CancellationToken ct = default);
    Task<Result<CountCycleDto>> CancelAsync(long id, CancellationToken ct = default);
}

// ---- Maintenance (الصيانة) ----

public sealed record WorkOrderQuery(string? Folder, string? Search, int Page = 1, int PageSize = 25);
public sealed record WorkOrderDto(long Id, string Number, long? AssetId, string? AssetNumber, string? ItemName, string? Location,
    long? SiteId, string Description, long ReporterEmployeeId, string? ReporterName, long? AssigneeEmployeeId, string? AssigneeName,
    string Status, string? Assessment, decimal? LaborHours, decimal LaborCost, decimal PartsCost, DateTime CreatedAt,
    DateTime? ClosedAt, string? Outcome, bool SuggestReplacement, IReadOnlyList<long> DocumentIds, string RowVersion, bool CanCancel = false,
    /// <summary>The caller may move it on: maintenance, or the technician it was given to.</summary>
    bool CanWork = false,
    /// <summary>Only the technician it was given to says it is done.</summary>
    bool CanClose = false, bool CanIssueParts = false,
    /// <summary>What the technician asked for, and how much of each was issued.</summary>
    IReadOnlyList<WorkOrderPartDto>? RequestedParts = null,
    IReadOnlyList<WorkOrderIssueDto>? IssuedParts = null,
    string? ShortageNote = null, DateTime? ShortageAt = null);
/// <param name="Stores">Where there is some, for whoever issues or manages: the maintenance store, or one to move it from.</param>
public sealed record WorkOrderPartDto(long ItemId, string ItemName, string Unit, decimal Quantity, decimal Issued, IReadOnlyList<PartStoreDto>? Stores = null);
public sealed record PartStoreDto(string WarehouseName, decimal Quantity, bool IsMaintenance);
public sealed record WorkOrderIssueDto(string ItemName, string Unit, decimal Quantity, long DocumentId, string? DocumentNumber, DateOnly Date);
public sealed record RequestPartsRequest(IReadOnlyList<SaveIssueRequestLine> Lines, string? RowVersion);
public sealed record ShortageRequest(string? Note, string? RowVersion);
/// <summary>The piece a fault is about to be reported on.</summary>
public sealed record FaultAssetDto(string AssetNumber, string ItemName, string? HolderName);
public sealed record CancelWorkOrderRequest(string? Reason, string? RowVersion);
/// <param name="Barcode">What is written on the piece: its barcode, its asset number or its serial number.</param>
/// <param name="AssetId">A piece of the caller's own custody, picked from the list.</param>
public sealed record ReportFaultRequest(string? Barcode, string? Location, long? SiteId, string Description, long? AssetId = null);
public sealed record UpdateWorkOrderRequest(long? AssigneeEmployeeId, string Status, string? Assessment, string? RowVersion);
public sealed record WorkOrderPartsRequest(long WarehouseId, IReadOnlyList<SaveIssueRequestLine> Lines, string? RowVersion);
/// <param name="Repaired">Said by the technician, never assumed: null is refused.</param>
public sealed record CloseWorkOrderRequest(bool? Repaired, decimal? LaborHours, decimal LaborCost, string Outcome, string? RowVersion);
public sealed record WorkOrderCountsDto(int Open, int Mine, int Closed);

public interface IMaintenanceService
{
    Task<PagedResult<WorkOrderDto>> ListAsync(WorkOrderQuery query, CancellationToken ct = default);
    Task<WorkOrderCountsDto> CountsAsync(CancellationToken ct = default);
    Task<Result<WorkOrderDto>> GetAsync(long id, CancellationToken ct = default);
    Task<Result<WorkOrderDto>> ReportAsync(ReportFaultRequest request, CancellationToken ct = default);
    Task<Result<WorkOrderDto>> UpdateAsync(long id, UpdateWorkOrderRequest request, CancellationToken ct = default);
    /// <summary>Issues maintenance supplies on the work order (executed ISS document from a maintenance warehouse).</summary>
    Task<Result<WorkOrderDto>> IssuePartsAsync(long id, WorkOrderPartsRequest request, CancellationToken ct = default);
    Task<Result<WorkOrderDto>> CloseAsync(long id, CloseWorkOrderRequest request, CancellationToken ct = default);
    /// <summary>The technician says what the repair needs; the order then waits for the store.</summary>
    Task<Result<WorkOrderDto>> RequestPartsAsync(long id, RequestPartsRequest request, CancellationToken ct = default);
    /// <summary>The keeper says it is not in the store, to whoever decides what to bring.</summary>
    Task<Result<WorkOrderDto>> ReportShortageAsync(long id, ShortageRequest request, CancellationToken ct = default);
    /// <summary>Whom an order may be given to.</summary>
    Task<IReadOnlyList<SupplyEmployeeDto>> TechniciansAsync(CancellationToken ct = default);
    /// <summary>A report made by mistake: by whoever made it while nobody has taken it up, or by maintenance.</summary>
    Task<Result<WorkOrderDto>> CancelAsync(long id, CancelWorkOrderRequest request, CancellationToken ct = default);
    /// <summary>The piece with this barcode, if a fault can be reported on it.</summary>
    Task<Result<FaultAssetDto>> FaultAssetAsync(string code, CancellationToken ct = default);
}

// ---- Opening balances (الأرصدة الافتتاحية) ----

public sealed record OpeningErrorDto(int Line, string Message);
public sealed record OpeningImportDto(long Id, string FileName, string Stage, int RowCount, string Status,
    IReadOnlyList<OpeningErrorDto> Errors, long? DocumentId, string? DocumentNumber, string? DocumentStatus, DateTime CreatedAt);
/// <param name="Stage">The department this file covers, when the warehouse's opening comes in parts.</param>
public sealed record UploadOpeningRequest(string FileName, long WarehouseId, string? Stage, string Content);
public sealed record OpeningWarehouseDto(long Id, string Name, DateOnly? LockedOn);
/// <summary>The warehouses the caller answers for, and what was uploaded for them.</summary>
public sealed record OpeningStatusDto(IReadOnlyList<OpeningWarehouseDto> Warehouses, IReadOnlyList<OpeningImportDto> Imports);

public interface IOpeningBalanceService
{
    string Template();
    Task<OpeningStatusDto> StatusAsync(CancellationToken ct = default);
    /// <summary>Checks the file; when clean, creates the draft SUP-OPN document. Errors come back as a report.</summary>
    Task<Result<OpeningImportDto>> UploadAsync(UploadOpeningRequest request, CancellationToken ct = default);
    Task<Result<OpeningStatusDto>> LockAsync(long warehouseId, CancellationToken ct = default);
}
