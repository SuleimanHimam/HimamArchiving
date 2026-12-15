BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    ALTER TABLE [supply].[count_cycles] DROP CONSTRAINT [FK_count_cycles_employees_custodian_employee_id];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    DROP INDEX [IX_count_cycles_custodian_employee_id] ON [supply].[count_cycles];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Documents]') AND [c].[name] = N'LockedAtUtc');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Documents] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [Documents] DROP COLUMN [LockedAtUtc];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[DispositionCertificates]') AND [c].[name] = N'Paper');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [DispositionCertificates] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [DispositionCertificates] DROP COLUMN [Paper];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[DispositionCertificates]') AND [c].[name] = N'PaperBoxCode');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [DispositionCertificates] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [DispositionCertificates] DROP COLUMN [PaperBoxCode];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    DECLARE @var3 nvarchar(max);
    SELECT @var3 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[DispositionCertificates]') AND [c].[name] = N'PaperNote');
    IF @var3 IS NOT NULL EXEC(N'ALTER TABLE [DispositionCertificates] DROP CONSTRAINT ' + @var3 + ';');
    ALTER TABLE [DispositionCertificates] DROP COLUMN [PaperNote];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    DECLARE @var4 nvarchar(max);
    SELECT @var4 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[supply].[count_cycles]') AND [c].[name] = N'custodian_employee_id');
    IF @var4 IS NOT NULL EXEC(N'ALTER TABLE [supply].[count_cycles] DROP CONSTRAINT ' + @var4 + ';');
    ALTER TABLE [supply].[count_cycles] DROP COLUMN [custodian_employee_id];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    DECLARE @var5 nvarchar(max);
    SELECT @var5 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[core].[approval_requests]') AND [c].[name] = N'barred_user_ids');
    IF @var5 IS NOT NULL EXEC(N'ALTER TABLE [core].[approval_requests] DROP CONSTRAINT ' + @var5 + ';');
    ALTER TABLE [core].[approval_requests] DROP COLUMN [barred_user_ids];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261215085814_ArchiveLockCountApprover';
END;

COMMIT;
GO

