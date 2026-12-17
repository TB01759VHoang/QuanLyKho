SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.ReferenceValues','V') IS NULL THROW 55200,'Apply 051 before 052.',1;
IF OBJECT_ID('dbo.ReceiptActions','U') IS NULL
BEGIN
 CREATE TABLE dbo.ReceiptActions(
    CaseId int PRIMARY KEY REFERENCES dbo.DepartmentReceiptCases,
    IssueId int NOT NULL REFERENCES dbo.DepartmentIssues, LineId int NOT NULL REFERENCES dbo.DepartmentRequestLines,
    Decision varchar(12) NOT NULL CHECK(Decision IN ('VERIFIED','REPLACE','COUNT')),
    Replacement int NULL REFERENCES dbo.DepartmentRequests,
    CHECK(Replacement IS NULL OR Decision='REPLACE'));
 CREATE UNIQUE INDEX UX_OneReplacementPerLine ON dbo.ReceiptActions(IssueId,LineId) WHERE Decision='REPLACE';
 CREATE UNIQUE INDEX UX_ReplacementRequest ON dbo.ReceiptActions(Replacement) WHERE Replacement IS NOT NULL;
 CREATE TABLE dbo.ReceiptPhotos(CaseId int PRIMARY KEY REFERENCES dbo.DepartmentReceiptCases,
    FileType varchar(4) NOT NULL CHECK(FileType IN ('jpg','png')),Bytes varbinary(max) NOT NULL CHECK(DATALENGTH(Bytes) BETWEEN 8 AND 2097152));
END;
IF OBJECT_ID('dbo.DepartmentReaders','U') IS NULL
BEGIN
 CREATE TABLE dbo.DepartmentReaders(RequestId int NOT NULL REFERENCES dbo.DepartmentRequests,OwnerId int NOT NULL REFERENCES dbo.Users,
    ReaderId int NOT NULL REFERENCES dbo.Users,AssignedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY(RequestId,ReaderId), CHECK(OwnerId<>ReaderId));
END;
COMMIT;
GO
