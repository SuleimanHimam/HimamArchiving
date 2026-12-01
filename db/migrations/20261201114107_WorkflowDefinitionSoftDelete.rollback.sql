BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201114107_WorkflowDefinitionSoftDelete'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[WorkflowDefinitions]') AND [c].[name] = N'DeletedAt');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [WorkflowDefinitions] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [WorkflowDefinitions] DROP COLUMN [DeletedAt];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201114107_WorkflowDefinitionSoftDelete'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[WorkflowDefinitions]') AND [c].[name] = N'DeletedBy');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [WorkflowDefinitions] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [WorkflowDefinitions] DROP COLUMN [DeletedBy];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201114107_WorkflowDefinitionSoftDelete'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[WorkflowDefinitions]') AND [c].[name] = N'IsDeleted');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [WorkflowDefinitions] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [WorkflowDefinitions] DROP COLUMN [IsDeleted];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201114107_WorkflowDefinitionSoftDelete'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201114107_WorkflowDefinitionSoftDelete';
END;

COMMIT;
GO

