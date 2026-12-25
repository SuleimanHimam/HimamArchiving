-- The old index allows a plate once among the parked cars of a crossing. Stops before changing anything when some share one.
IF EXISTS (
    SELECT 1 FROM [parking].[parking_requests] WHERE [status] = 0 AND [is_deleted] = 0
    GROUP BY [site_id], [plate_key] HAVING COUNT(*) > 1
)
    THROW 50000, N'Parked cars share a plate: cancel the repeated requests first.', 1;

BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224100130_ParkingSamePlate'
)
BEGIN
    DROP INDEX [IX_parking_requests_site_id_plate_key] ON [parking].[parking_requests];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224100130_ParkingSamePlate'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_parking_requests_site_id_plate_key] ON [parking].[parking_requests] ([site_id], [plate_key]) WHERE [status] = 0 AND [is_deleted] = 0');
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224100130_ParkingSamePlate'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224100130_ParkingSamePlate';
END;

COMMIT;
GO

