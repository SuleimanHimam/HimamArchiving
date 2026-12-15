BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215211410_WorkOrderParts'
)
BEGIN
    DROP TABLE [supply].[work_order_parts];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215211410_WorkOrderParts'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[supply].[work_orders]') AND [c].[name] = N'shortage_at');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [supply].[work_orders] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [supply].[work_orders] DROP COLUMN [shortage_at];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215211410_WorkOrderParts'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[supply].[work_orders]') AND [c].[name] = N'shortage_note');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [supply].[work_orders] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [supply].[work_orders] DROP COLUMN [shortage_note];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215211410_WorkOrderParts'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215211410_WorkOrderParts';
END;

COMMIT;
GO

