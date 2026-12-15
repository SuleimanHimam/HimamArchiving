BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215092511_SupplyOpeningPerWarehouse'
)
BEGIN
    ALTER TABLE [supply].[opening_balance_imports] DROP CONSTRAINT [FK_opening_balance_imports_warehouses_warehouse_id];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215092511_SupplyOpeningPerWarehouse'
)
BEGIN
    DROP INDEX [IX_opening_balance_imports_warehouse_id] ON [supply].[opening_balance_imports];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215092511_SupplyOpeningPerWarehouse'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[supply].[warehouses]') AND [c].[name] = N'opening_locked_on');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [supply].[warehouses] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [supply].[warehouses] DROP COLUMN [opening_locked_on];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215092511_SupplyOpeningPerWarehouse'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[supply].[opening_balance_imports]') AND [c].[name] = N'warehouse_id');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [supply].[opening_balance_imports] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [supply].[opening_balance_imports] DROP COLUMN [warehouse_id];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215092511_SupplyOpeningPerWarehouse'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[supply].[documents]') AND [c].[name] = N'disposal_committee');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [supply].[documents] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [supply].[documents] DROP COLUMN [disposal_committee];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215092511_SupplyOpeningPerWarehouse'
)
BEGIN
    DECLARE @var3 nvarchar(max);
    SELECT @var3 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[supply].[documents]') AND [c].[name] = N'disposal_reason');
    IF @var3 IS NOT NULL EXEC(N'ALTER TABLE [supply].[documents] DROP CONSTRAINT ' + @var3 + ';');
    ALTER TABLE [supply].[documents] DROP COLUMN [disposal_reason];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215092511_SupplyOpeningPerWarehouse'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215092511_SupplyOpeningPerWarehouse';
END;

COMMIT;
GO

