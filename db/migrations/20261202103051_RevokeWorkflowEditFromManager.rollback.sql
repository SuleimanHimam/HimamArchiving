BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202103051_RevokeWorkflowEditFromManager'
)
BEGIN
    INSERT INTO [RolePermissions] ([RoleId], [PermissionId])
    SELECT r.[Id], p.[Id]
    FROM [Roles] r
    CROSS JOIN [Permissions] p
    WHERE r.[Name] = N'Manager' AND p.[Code] = N'Workflow.Edit'
      AND NOT EXISTS (SELECT 1 FROM [RolePermissions] x WHERE x.[RoleId] = r.[Id] AND x.[PermissionId] = p.[Id]);
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202103051_RevokeWorkflowEditFromManager'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202103051_RevokeWorkflowEditFromManager';
END;

COMMIT;
GO

