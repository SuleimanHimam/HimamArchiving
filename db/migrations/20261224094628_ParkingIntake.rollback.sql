BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224094628_ParkingIntake'
)
BEGIN
    DROP TABLE [parking].[document_hash_keys];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224094628_ParkingIntake'
)
BEGIN
    DROP TABLE [parking].[request_events];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224094628_ParkingIntake'
)
BEGIN
    DROP TABLE [parking].[request_photos];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224094628_ParkingIntake'
)
BEGIN
    DROP TABLE [parking].[parking_requests];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224094628_ParkingIntake'
)
BEGIN
    DROP TABLE [parking].[lots];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224094628_ParkingIntake'
)
BEGIN
    DROP TABLE [parking].[vehicle_types];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224094628_ParkingIntake'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224094628_ParkingIntake';
END;

COMMIT;
GO

