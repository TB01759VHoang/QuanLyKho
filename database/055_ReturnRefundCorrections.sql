SET XACT_ABORT ON;
IF OBJECT_ID('dbo.ReturnRefunds','U') IS NULL THROW 55501,'Apply 054 before 055.',1;
IF OBJECT_ID('dbo.ReturnRefundCorrections','U') IS NULL
 CREATE TABLE dbo.ReturnRefundCorrections(
    RefundId int PRIMARY KEY REFERENCES dbo.ReturnRefunds,
    Actor int NOT NULL REFERENCES dbo.Users,
    Reason nvarchar(250) NOT NULL CHECK(LEN(Reason)>0),
    CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
 );
GO
