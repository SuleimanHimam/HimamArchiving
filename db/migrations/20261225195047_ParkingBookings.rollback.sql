BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261225195047_ParkingBookings'
)
BEGIN
    DROP TABLE [parking].[parking_bookings];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261225195047_ParkingBookings'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261225195047_ParkingBookings';
END;

COMMIT;
GO

