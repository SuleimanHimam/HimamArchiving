BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215100758_PunchReviewAndCorrections'
)
BEGIN
    DROP TABLE [hr].[punch_corrections];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215100758_PunchReviewAndCorrections'
)
BEGIN
    DROP TABLE [hr].[refused_punches];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215100758_PunchReviewAndCorrections'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'decided_at');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [decided_at];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215100758_PunchReviewAndCorrections'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'decided_by');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [decided_by];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215100758_PunchReviewAndCorrections'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'decision');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [decision];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215100758_PunchReviewAndCorrections'
)
BEGIN
    DECLARE @var3 nvarchar(max);
    SELECT @var3 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'decision_note');
    IF @var3 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var3 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [decision_note];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215100758_PunchReviewAndCorrections'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215100758_PunchReviewAndCorrections';
END;

COMMIT;
GO

