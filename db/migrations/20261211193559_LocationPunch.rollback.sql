BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT [FK_attendance_punches_sites_site_id];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DROP INDEX [IX_attendance_punches_site_id] ON [hr].[attendance_punches];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[core].[sites]') AND [c].[name] = N'latitude');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [core].[sites] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [core].[sites] DROP COLUMN [latitude];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[core].[sites]') AND [c].[name] = N'longitude');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [core].[sites] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [core].[sites] DROP COLUMN [longitude];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[core].[sites]') AND [c].[name] = N'punch_radius_meters');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [core].[sites] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [core].[sites] DROP COLUMN [punch_radius_meters];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DECLARE @var3 nvarchar(max);
    SELECT @var3 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'accuracy_meters');
    IF @var3 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var3 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [accuracy_meters];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DECLARE @var4 nvarchar(max);
    SELECT @var4 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'distance_meters');
    IF @var4 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var4 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [distance_meters];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DECLARE @var5 nvarchar(max);
    SELECT @var5 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'latitude');
    IF @var5 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var5 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [latitude];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DECLARE @var6 nvarchar(max);
    SELECT @var6 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'longitude');
    IF @var6 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var6 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [longitude];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DECLARE @var7 nvarchar(max);
    SELECT @var7 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[attendance_punches]') AND [c].[name] = N'site_id');
    IF @var7 IS NOT NULL EXEC(N'ALTER TABLE [hr].[attendance_punches] DROP CONSTRAINT ' + @var7 + ';');
    ALTER TABLE [hr].[attendance_punches] DROP COLUMN [site_id];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261211193559_LocationPunch';
END;

COMMIT;
GO

