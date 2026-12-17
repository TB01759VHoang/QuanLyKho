SET XACT_ABORT ON;
IF OBJECT_ID('dbo.DriverTrips') IS NULL
BEGIN
 CREATE TABLE dbo.DriverTrips(
    AssignmentId int IDENTITY PRIMARY KEY,DeliveryId int NOT NULL REFERENCES dbo.Deliveries,
    DriverId int NOT NULL REFERENCES dbo.Users,AssignedBy int NOT NULL REFERENCES dbo.Users,
    Parcels int NOT NULL CHECK(Parcels BETWEEN 1 AND 9999),
    AssignedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),ExpiresAt datetime2 NOT NULL,EndedAt datetime2,
    EndReason varchar(20), EndedBy int REFERENCES dbo.Users);
 CREATE UNIQUE INDEX UX_DriverTrips_Active ON dbo.DriverTrips(DeliveryId) WHERE EndedAt IS NULL;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_Delivery_EndDriver ON dbo.Deliveries AFTER UPDATE AS
BEGIN
 SET NOCOUNT ON;
 UPDATE a SET EndedAt=SYSUTCDATETIME(),EndReason=CASE WHEN i.DeliveryStatus<>'SHIPPING' THEN i.DeliveryStatus ELSE 'ADDRESS' END
 FROM dbo.DriverTrips a JOIN inserted i ON i.DeliveryId=a.DeliveryId JOIN deleted d ON d.DeliveryId=i.DeliveryId
 WHERE a.EndedAt IS NULL AND (i.DeliveryStatus<>'SHIPPING' OR ISNULL(i.DeliveryAddress,'')<>ISNULL(d.DeliveryAddress,''));
END;
GO
CREATE OR ALTER VIEW dbo.TripDrivers AS
SELECT DISTINCT u.UserId,u.UserName FROM dbo.Users u
JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
JOIN dbo.UserRoles r ON r.UserId=u.UserId JOIN dbo.RolePermissions l ON l.RoleId=r.RoleId JOIN dbo.Permissions p ON p.PermissionId=l.PermissionId
WHERE p.PermissionCode='ASSIGNED_DRIVE' AND u.IsActive=1 AND e.IsActive=1;
GO
