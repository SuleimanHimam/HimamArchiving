BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215140016_ActionsOnEffectiveDate'
)
BEGIN
    EXEC(N'IF EXISTS (SELECT 1 FROM hr.personnel_actions WHERE status = 6 AND is_deleted = 0)
        THROW 51000, N''Approved personnel actions are waiting for their effective date. Cancel them before rolling back.'', 1;')
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215140016_ActionsOnEffectiveDate'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[shift_rosters]') AND [c].[name] = N'gap_notified_on');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [hr].[shift_rosters] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [hr].[shift_rosters] DROP COLUMN [gap_notified_on];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215140016_ActionsOnEffectiveDate'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[hr].[personnel_actions]') AND [c].[name] = N'execution_error');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [hr].[personnel_actions] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [hr].[personnel_actions] DROP COLUMN [execution_error];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215140016_ActionsOnEffectiveDate'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215140016_ActionsOnEffectiveDate';
END;

COMMIT;
GO

