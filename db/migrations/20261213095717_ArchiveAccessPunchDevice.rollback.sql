BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213095717_ArchiveAccessPunchDevice'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Documents]') AND [c].[name] = N'IsRestricted');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Documents] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [Documents] DROP COLUMN [IsRestricted];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213095717_ArchiveAccessPunchDevice'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[DocumentAttachments]') AND [c].[name] = N'Version');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [DocumentAttachments] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [DocumentAttachments] DROP COLUMN [Version];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213095717_ArchiveAccessPunchDevice'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'device_id');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [device_id];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213095717_ArchiveAccessPunchDevice'
)
BEGIN
    DECLARE @var3 nvarchar(max);
    SELECT @var3 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'device_info');
    IF @var3 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var3 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [device_info];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213095717_ArchiveAccessPunchDevice'
)
BEGIN
    DECLARE @var4 nvarchar(max);
    SELECT @var4 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'ip_address');
    IF @var4 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var4 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [ip_address];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213095717_ArchiveAccessPunchDevice'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213095717_ArchiveAccessPunchDevice';
END;

COMMIT;
GO

