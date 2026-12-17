SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.PurchaseProgress') IS NULL THROW 53800,'Apply 037 before 038.',1;
IF OBJECT_ID('dbo.DepartmentOptions') IS NULL
BEGIN
 CREATE TABLE dbo.DepartmentOptions(RequestId int PRIMARY KEY REFERENCES dbo.DepartmentRequests,
   NeededOn date NULL,Impact nvarchar(250) NULL,WholeOnly bit NOT NULL DEFAULT 0,AllowAlternative bit NOT NULL DEFAULT 0);
 CREATE TABLE dbo.RequestAttempts(Actor int NOT NULL REFERENCES dbo.Users,Attempt uniqueidentifier NOT NULL,
   Payload char(64) NOT NULL,RequestId int NOT NULL UNIQUE REFERENCES dbo.DepartmentRequests,PRIMARY KEY(Actor,Attempt));
 CREATE TABLE dbo.DepartmentPickNotes(NoteId int IDENTITY PRIMARY KEY,BatchId uniqueidentifier NOT NULL REFERENCES dbo.DepartmentBatches,
   Actor int NOT NULL REFERENCES dbo.Users,Receiver int NOT NULL REFERENCES dbo.Users,Tray nvarchar(80) NOT NULL,
   ProgressJson nvarchar(max) NOT NULL CHECK(ISJSON(ProgressJson)=1),CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
END;
GO
COMMIT;
GO
