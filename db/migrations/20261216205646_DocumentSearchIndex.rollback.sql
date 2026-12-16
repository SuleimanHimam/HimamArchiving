BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216205646_DocumentSearchIndex'
)
BEGIN
    DROP TABLE [DocumentWords];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216205646_DocumentSearchIndex'
)
BEGIN
    DROP TABLE [SearchWords];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216205646_DocumentSearchIndex'
)
BEGIN
    DROP INDEX [IX_DocumentAttachments_WordsIndexedAt] ON [DocumentAttachments];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216205646_DocumentSearchIndex'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Documents]') AND [c].[name] = N'SearchText');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Documents] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [Documents] DROP COLUMN [SearchText];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216205646_DocumentSearchIndex'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[DocumentAttachments]') AND [c].[name] = N'WordsIndexedAt');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [DocumentAttachments] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [DocumentAttachments] DROP COLUMN [WordsIndexedAt];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216205646_DocumentSearchIndex'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216205646_DocumentSearchIndex';
END;

COMMIT;
GO

