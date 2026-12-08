BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208101157_ApprovalStandIn'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[WorkflowTasks]') AND [c].[name] = N'StandInForUserId');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [WorkflowTasks] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [WorkflowTasks] DROP COLUMN [StandInForUserId];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208101157_ApprovalStandIn'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[WorkflowStages]') AND [c].[name] = N'IsHrAudit');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [WorkflowStages] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [WorkflowStages] DROP COLUMN [IsHrAudit];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208101157_ApprovalStandIn'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261208101157_ApprovalStandIn';
END;

COMMIT;
GO

