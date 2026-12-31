BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261231105133_LeaveTypeNoticeAndDepartureCap'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[leave_types]') AND [c].[name] = N'max_hours_per_request');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [hr].[leave_types] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [hr].[leave_types] DROP COLUMN [max_hours_per_request];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261231105133_LeaveTypeNoticeAndDepartureCap'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[leave_types]') AND [c].[name] = N'min_notice_days');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [hr].[leave_types] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [hr].[leave_types] DROP COLUMN [min_notice_days];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261231105133_LeaveTypeNoticeAndDepartureCap'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261231105133_LeaveTypeNoticeAndDepartureCap';
END;

COMMIT;
GO

