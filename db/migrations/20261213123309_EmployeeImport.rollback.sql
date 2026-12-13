BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213123309_EmployeeImport'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[pay_elements]') AND [c].[name] = N'applies_to_daily_wage');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [hr].[pay_elements] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [hr].[pay_elements] DROP COLUMN [applies_to_daily_wage];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213123309_EmployeeImport'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[leave_types]') AND [c].[name] = N'applies_to_daily_wage');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [hr].[leave_types] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [hr].[leave_types] DROP COLUMN [applies_to_daily_wage];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213123309_EmployeeImport'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[employee_profiles]') AND [c].[name] = N'gender');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [hr].[employee_profiles] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [hr].[employee_profiles] DROP COLUMN [gender];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213123309_EmployeeImport'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213123309_EmployeeImport';
END;

COMMIT;
GO

