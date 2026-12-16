BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216225239_AttachmentSoftDelete'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[DocumentAttachments]') AND [c].[name] = N'DeletedAt');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [DocumentAttachments] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [DocumentAttachments] DROP COLUMN [DeletedAt];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216225239_AttachmentSoftDelete'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[DocumentAttachments]') AND [c].[name] = N'DeletedBy');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [DocumentAttachments] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [DocumentAttachments] DROP COLUMN [DeletedBy];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216225239_AttachmentSoftDelete'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[DocumentAttachments]') AND [c].[name] = N'IsDeleted');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [DocumentAttachments] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [DocumentAttachments] DROP COLUMN [IsDeleted];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216225239_AttachmentSoftDelete'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216225239_AttachmentSoftDelete';
END;

COMMIT;
GO

