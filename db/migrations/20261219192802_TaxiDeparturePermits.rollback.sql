BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219192802_TaxiDeparturePermits'
)
BEGIN
    DROP TABLE [parking].[departure_permits];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219192802_TaxiDeparturePermits'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219192802_TaxiDeparturePermits';
END;

COMMIT;
GO

