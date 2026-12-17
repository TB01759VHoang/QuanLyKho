-- Apply after 056. Existing trips keep their previous handover behavior.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.Deliveries','DeliveryMethod') IS NULL
BEGIN
    DECLARE @ck sysname;
    SELECT @ck=name FROM sys.check_constraints
    WHERE parent_object_id=OBJECT_ID('dbo.Deliveries') AND definition LIKE '%DeliveryStatus%'
        AND definition LIKE '%SHIPPING%' AND definition LIKE '%WAITING%';
    IF @ck IS NULL THROW 55700,'Missing delivery status constraint.',1;
    DECLARE @drop nvarchar(500)=N'ALTER TABLE dbo.Deliveries DROP CONSTRAINT '+QUOTENAME(@ck);
    EXEC sys.sp_executesql @drop;
    ALTER TABLE dbo.Deliveries ADD
        CONSTRAINT CK_Delivery_Status CHECK(DeliveryStatus IN ('DRAFT','WAITING','SHIPPING','DELIVERED','FAILED','CANCELLED')),
        DeliveryMethod varchar(12) NOT NULL CONSTRAINT DF_Delivery_Method DEFAULT 'LEGACY'
            CONSTRAINT CK_Delivery_Method CHECK(DeliveryMethod IN ('LEGACY','INTERNAL','CARRIER','PICKUP')),
        Recipient nvarchar(150), RecipientPhone nvarchar(24), PlannedUtc datetime2,
        DeliveryNote nvarchar(400), Carrier nvarchar(120), SavedLines nvarchar(max),
        SubmissionId uniqueidentifier, Revision rowversion;
END;
GO
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.Deliveries') AND name='UX_Delivery_Submission')
    CREATE UNIQUE INDEX UX_Delivery_Submission ON dbo.Deliveries(SubmissionId) WHERE SubmissionId IS NOT NULL;
COMMIT;
GO
