BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213084945_DepartureMonthlyLimit'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[leave_types]') AND [c].[name] = N'monthly_limit_hours');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [hr].[leave_types] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [hr].[leave_types] DROP COLUMN [monthly_limit_hours];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213084945_DepartureMonthlyLimit'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213084945_DepartureMonthlyLimit';
END;

COMMIT;
GO

