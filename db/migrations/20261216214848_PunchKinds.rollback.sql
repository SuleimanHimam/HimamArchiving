BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216214848_PunchKinds'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[punch_corrections]') AND [c].[name] = N'kind');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [hr].[punch_corrections] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [hr].[punch_corrections] DROP COLUMN [kind];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216214848_PunchKinds'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'kind');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [kind];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216214848_PunchKinds'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216214848_PunchKinds';
END;

COMMIT;
GO

