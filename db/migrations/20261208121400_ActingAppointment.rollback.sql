BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208121400_ActingAppointment'
)
BEGIN
    ALTER TABLE [Positions] DROP CONSTRAINT [FK_Positions_Users_ActingUserId];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208121400_ActingAppointment'
)
BEGIN
    DROP INDEX [IX_Positions_ActingUserId] ON [Positions];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208121400_ActingAppointment'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Positions]') AND [c].[name] = N'ActingUntil');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Positions] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [Positions] DROP COLUMN [ActingUntil];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208121400_ActingAppointment'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Positions]') AND [c].[name] = N'ActingUserId');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [Positions] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [Positions] DROP COLUMN [ActingUserId];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208121400_ActingAppointment'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208121400_ActingAppointment';
END;

COMMIT;
GO

