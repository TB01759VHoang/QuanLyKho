IF OBJECT_ID('dbo.RequestSamples') IS NULL
 CREATE TABLE dbo.RequestSamples(RequestId int PRIMARY KEY REFERENCES dbo.DepartmentRequests,
   Reason nvarchar(250) NOT NULL,Actor int NOT NULL REFERENCES dbo.Users,ChangedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
GO
CREATE OR ALTER VIEW dbo.RequestPerformance AS
WITH delivered AS(
 SELECT l.RequestLineId,SUM(l.Quantity) Issued,MAX(p.PostedAt) LastIssue
 FROM dbo.DepartmentIssueLines l JOIN dbo.StockPostings p ON p.DepartmentIssueId=l.IssueId
 GROUP BY l.RequestLineId
), amounts AS (
 SELECT l.RequestId,MAX(i.LastIssue) LastIssue,
   CAST(AVG(ISNULL(i.Issued,0)*100.0/NULLIF(l.Quantity,0)) AS decimal(8,2)) Filled,
   SUM(CASE WHEN ISNULL(i.Issued,0)<l.Quantity THEN 1 ELSE 0 END) OpenLines
 FROM dbo.DepartmentRequestLines l LEFT JOIN delivered i ON i.RequestLineId=l.LineId GROUP BY l.RequestId
), events AS(
 SELECT RequestId,Action,CreatedAt,LEAD(CreatedAt) OVER(PARTITION BY RequestId ORDER BY CreatedAt,EventId) NextAt
 FROM dbo.DepartmentRequestEvents WHERE Action IN('SUBMITTED','SUBMIT','REVISION','DEPARTMENT','WAREHOUSE','ISSUED','CLOSE','REJECT','CANCEL')
), times AS(
 SELECT RequestId,
  SUM(CASE WHEN Action IN('SUBMITTED','SUBMIT') THEN DATEDIFF_BIG(second,CreatedAt,ISNULL(NextAt,SYSUTCDATETIME())) END) HeadSeconds,
  SUM(CASE WHEN Action='DEPARTMENT' THEN DATEDIFF_BIG(second,CreatedAt,ISNULL(NextAt,SYSUTCDATETIME())) END) ReviewSeconds,
  SUM(CASE WHEN Action='WAREHOUSE' THEN DATEDIFF_BIG(second,CreatedAt,ISNULL(NextAt,SYSUTCDATETIME())) END) PickSeconds
 FROM events GROUP BY RequestId
)
SELECT r.RequestId,r.RequestCode,r.WarehouseId,r.CreatedAt,r.Status,a.Filled,a.OpenLines,a.LastIssue,o.NeededOn,
    t.HeadSeconds,t.ReviewSeconds,t.PickSeconds,
    (SELECT COUNT(*) FROM dbo.DepartmentReceiptCases c JOIN dbo.DepartmentIssues i ON i.IssueId=c.IssueId WHERE i.DepartmentRequestId=r.RequestId) Cases
FROM dbo.DepartmentRequests r JOIN amounts a ON a.RequestId=r.RequestId
LEFT JOIN times t ON t.RequestId=r.RequestId LEFT JOIN dbo.DepartmentOptions o ON o.RequestId=r.RequestId
WHERE r.Status IN('SUBMITTED','DEPARTMENT_APPROVED','APPROVED','PARTIALLY_ISSUED','COMPLETED','CLOSED')
AND NOT EXISTS(SELECT 1 FROM dbo.RequestSamples s WHERE s.RequestId=r.RequestId);
GO
