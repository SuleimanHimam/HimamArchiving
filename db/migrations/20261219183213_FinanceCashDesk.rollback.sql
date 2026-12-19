BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219183213_FinanceCashDesk'
)
BEGIN
    DROP TABLE [fin].[cash_counts];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219183213_FinanceCashDesk'
)
BEGIN
    DROP TABLE [fin].[receipts];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219183213_FinanceCashDesk'
)
BEGIN
    DROP TABLE [fin].[shifts];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219183213_FinanceCashDesk'
)
BEGIN
    DROP TABLE [fin].[tariffs];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219183213_FinanceCashDesk'
)
BEGIN
    DROP TABLE [fin].[bank_deposits];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219183213_FinanceCashDesk'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219183213_FinanceCashDesk';
END;

COMMIT;
GO

