-- Rename known demo identities in place so all role, audit and warehouse references remain intact.
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]%'
    THROW 51127, N'Chỉ áp dụng đổi tên tài khoản mẫu trên cơ sở demo hoặc kiểm thử.', 1;

DECLARE @Names table (OldName varchar(50) PRIMARY KEY, NewName varchar(50) NOT NULL UNIQUE);
INSERT @Names VALUES
    ('qa-admin','admin'), ('qa-manager','manager'),
    ('qa-operator','operator'), ('qa-operator-b','operator-b'),
    ('qa-sales','sales'), ('qa-supplier-reader','supplier-reader');

SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRANSACTION;
IF EXISTS (
    SELECT 1 FROM @Names n
    JOIN dbo.Users oldAccount ON oldAccount.UserName=n.OldName
    JOIN dbo.Users newAccount ON newAccount.UserName=n.NewName
)
    THROW 51128, N'Tên đăng nhập mới đã tồn tại. Kiểm tra trùng tài khoản trước khi đổi.', 1;

UPDATE u SET UserName=n.NewName
FROM dbo.Users u JOIN @Names n ON u.UserName=n.OldName;
DECLARE @Renamed int=@@ROWCOUNT;
COMMIT;
SELECT @Renamed AS AccountsRenamed;

