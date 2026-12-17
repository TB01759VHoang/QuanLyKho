-- Extended internal requests. Run after 028 on each upgraded catalog.
SET XACT_ABORT ON;
SET NOCOUNT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('dbo.PostDepartmentIssue','P') IS NULL
    THROW 53000,'Apply 028 first in a separate session.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 53000,'Stock posting busy.',1;
IF OBJECT_ID('dbo.CK_DepartmentRequests_State','C') IS NULL
BEGIN
    DECLARE @old sysname;
    SELECT @old=name FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.DepartmentRequests')
        AND parent_column_id=COLUMNPROPERTY(OBJECT_ID('dbo.DepartmentRequests'),'Status','ColumnId')
        AND is_system_named=1 AND definition LIKE '%PARTIALLY_ISSUED%';
    IF @old IS NULL THROW 53001,'Review custom request state constraint first.',1;
    DECLARE @stmt nvarchar(400)=N'ALTER TABLE dbo.DepartmentRequests DROP CONSTRAINT '+QUOTENAME(@old);
    EXEC sys.sp_executesql @stmt;
    ALTER TABLE dbo.DepartmentRequests WITH CHECK ADD CONSTRAINT CK_DepartmentRequests_State
        CHECK(Status IN('DRAFT','SUBMITTED','DEPARTMENT_APPROVED','APPROVED','PARTIALLY_ISSUED','COMPLETED','REJECTED','CANCELLED','CLOSED'));
END;
IF OBJECT_ID('dbo.DepartmentLineUnits') IS NULL
BEGIN
    CREATE TABLE dbo.DepartmentLineUnits(
        LineId int NOT NULL PRIMARY KEY REFERENCES dbo.DepartmentRequestLines(LineId) ON DELETE CASCADE,
        UnitName nvarchar(200) NOT NULL);
    INSERT dbo.DepartmentLineUnits(LineId,UnitName)
    SELECT l.LineId,u.UnitName FROM dbo.DepartmentRequestLines l
    JOIN dbo.Products p ON p.ProductId=l.ProductId JOIN dbo.Units u ON u.UnitId=p.UnitId;
END;
IF OBJECT_ID('dbo.DepartmentRevisionLines') IS NULL
    CREATE TABLE dbo.DepartmentRevisionLines(
        EventId bigint NOT NULL REFERENCES dbo.DepartmentRequestEvents(EventId),
        ProductId int NOT NULL REFERENCES dbo.Products(ProductId),
        Quantity decimal(18,2) NOT NULL, Targeted bit NOT NULL,
        PRIMARY KEY(EventId,ProductId));
IF OBJECT_ID('dbo.DepartmentHandoffs') IS NULL
    CREATE TABLE dbo.DepartmentHandoffs(
        IssueId int NOT NULL PRIMARY KEY REFERENCES dbo.DepartmentIssues(IssueId),
        ReceiverUserId int NOT NULL REFERENCES dbo.Users(UserId),
        ReceivedAt datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME());
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentLineUnits_Capture ON dbo.DepartmentRequestLines AFTER INSERT AS
BEGIN
    SET NOCOUNT ON;
    INSERT dbo.DepartmentLineUnits(LineId,UnitName)
    SELECT l.LineId,u.UnitName FROM inserted l JOIN dbo.Products p ON p.ProductId=l.ProductId
    JOIN dbo.Units u ON u.UnitId=p.UnitId;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentHandoffs_Validate ON dbo.DepartmentHandoffs AFTER INSERT,UPDATE,DELETE AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS(SELECT 1 FROM deleted) THROW 53002,'Acknowledgements are immutable.',1;
    IF EXISTS(SELECT 1 FROM inserted h
        JOIN dbo.DepartmentIssues d ON d.IssueId=h.IssueId
        JOIN dbo.DepartmentRequests r ON r.RequestId=d.DepartmentRequestId
        WHERE r.CreatedByUserId<>h.ReceiverUserId OR NOT EXISTS(
            SELECT 1 FROM dbo.StockPostings s WHERE s.DepartmentIssueId=d.IssueId))
        THROW 53003,'Only the requester can acknowledge a posted issue.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentRevisionLines_Frozen ON dbo.DepartmentRevisionLines INSTEAD OF UPDATE,DELETE AS
    THROW 53004,'Revision snapshots are immutable.',1;
GO
COMMIT;
