-- Use sqlcmd -f 65001 when reading this UTF-8 seed script.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF UNICODE(SUBSTRING(N'Phòng',3,1))<>242
    THROW 52900,'Read this UTF-8 script with sqlcmd -f 65001.',1;
IF DB_NAME()<>N'QuanLyKho_Integration_DepartmentRequests_20261207_Run01'
    THROW 52900,'Only run against the dedicated department QA copy.',1;
IF OBJECT_ID(N'dbo.DepartmentRequests',N'U') IS NULL
    THROW 52900,'The dedicated QA schema is required.',1;

DECLARE @people TABLE(UserId int PRIMARY KEY,OldName nvarchar(50),NewName nvarchar(50),FullName nvarchar(120),DepartmentId int);
INSERT @people VALUES
(1,N'admin',N'admin',N'Nguyễn Minh Anh',NULL),
(2,N'manager',N'manager',N'Trần Hoàng Nam',1),
(3,N'operator',N'operator',N'Lê Thu Hà',1),
(4,N'operator-b',N'operator-b',N'Phạm Đức Huy',1),
(5,N'sales',N'sales',N'Nguyễn Khánh Linh',3),
(6,N'req195425003',N'minh.hanhchinh',N'Vũ Đức Minh',4),
(7,N'head195425003',N'lan.hanhchinh',N'Nguyễn Ngọc Lan',4),
(8,N'other195425003',N'bao.kythuat',N'Hoàng Quốc Bảo',5),
(9,N'pb587057536',N'mai.ketoan',N'Trần Ngọc Mai',2),
(10,N'tp587057536',N'trang.ketoan',N'Đỗ Thu Trang',2),
(11,N'req200355020',N'tuan.sanxuat',N'Phạm Anh Tuấn',6),
(12,N'head200355020',N'dung.sanxuat',N'Nguyễn Tiến Dũng',6),
(13,N'other200355020',N'thao.muahang',N'Phan Thanh Thảo',7),
(14,N'req200428060',N'phuong.marketing',N'Lê Thanh Phương',8),
(15,N'head200428060',N'huong.marketing',N'Trần Mai Hương',8),
(16,N'other200428060',N'nam.duan',N'Bùi Hải Nam',9),
(17,N'pb587699947',N'linh.ketoan',N'Nguyễn Hoài Linh',2),
(18,N'tp587699947',N'huyen.ketoan',N'Võ Thanh Huyền',2),
(19,N'req201657007',N'an.cskh',N'Trần Minh An',10),
(20,N'head201657007',N'thuy.cskh',N'Nguyễn Thanh Thủy',10),
(21,N'other201657007',N'khanh.chatluong',N'Đặng Minh Khánh',11);
DECLARE @departments TABLE(DepartmentId int PRIMARY KEY,DepartmentName nvarchar(100));
INSERT @departments VALUES
(1,N'Phòng Kho vận'),(2,N'Phòng Kế toán'),(3,N'Phòng Kinh doanh'),
(4,N'Phòng Hành chính - Nhân sự'),(5,N'Phòng Kỹ thuật'),(6,N'Phòng Sản xuất'),
(7,N'Phòng Mua hàng'),(8,N'Phòng Marketing'),(9,N'Phòng Dự án'),
(10,N'Phòng Chăm sóc khách hàng'),(11,N'Phòng Kiểm soát chất lượng');

BEGIN TRANSACTION;
IF EXISTS(SELECT 1 FROM @people p LEFT JOIN dbo.Users u ON u.UserId=p.UserId
    WHERE u.UserId IS NULL OR u.UserName NOT IN(p.OldName,p.NewName) OR u.EmployeeId IS NULL)
    THROW 52900,'QA identities changed: review the explicit account mapping first.',1;
IF EXISTS(SELECT 1 FROM @departments d LEFT JOIN dbo.Departments existing ON existing.DepartmentId=d.DepartmentId WHERE existing.DepartmentId IS NULL)
    THROW 52900,'A referenced QA department is missing.',1;

-- Guard credentials and identity links while changing only demo names and affiliations.
DECLARE @credentials TABLE(UserId int,PasswordHash nvarchar(max),EmployeeId int,IsActive bit);
INSERT @credentials SELECT UserId,PasswordHash,EmployeeId,IsActive FROM dbo.Users;
DECLARE @stock decimal(38,2)=(SELECT SUM(Quantity) FROM dbo.Stock);
DECLARE @postings bigint=(SELECT COUNT_BIG(*) FROM dbo.StockPostings);
DECLARE @requests bigint=(SELECT COUNT_BIG(*) FROM dbo.DepartmentRequests);
UPDATE d SET DepartmentName=p.DepartmentName FROM dbo.Departments d JOIN @departments p ON p.DepartmentId=d.DepartmentId;
IF NOT EXISTS(SELECT 1 FROM dbo.Departments WHERE DepartmentName=N'Phòng Công nghệ thông tin')
    INSERT dbo.Departments(DepartmentName) VALUES(N'Phòng Công nghệ thông tin');
DECLARE @it int=(SELECT DepartmentId FROM dbo.Departments WHERE DepartmentName=N'Phòng Công nghệ thông tin');
UPDATE @people SET DepartmentId=@it WHERE UserId=1;
UPDATE u SET UserName=p.NewName FROM dbo.Users u JOIN @people p ON p.UserId=u.UserId;
UPDATE e SET FullName=p.FullName,DepartmentId=p.DepartmentId
    FROM dbo.Employees e JOIN dbo.Users u ON u.EmployeeId=e.EmployeeId JOIN @people p ON p.UserId=u.UserId;
IF EXISTS(SELECT UserId,PasswordHash,EmployeeId,IsActive FROM dbo.Users EXCEPT SELECT * FROM @credentials)
    OR EXISTS(SELECT * FROM @credentials EXCEPT SELECT UserId,PasswordHash,EmployeeId,IsActive FROM dbo.Users)
    THROW 52900,'Credential or identity links changed unexpectedly.',1;
IF @stock<>(SELECT SUM(Quantity) FROM dbo.Stock) OR @postings<>(SELECT COUNT_BIG(*) FROM dbo.StockPostings)
    OR @requests<>(SELECT COUNT_BIG(*) FROM dbo.DepartmentRequests)
    THROW 52900,'Warehouse data changed unexpectedly.',1;
COMMIT;
SELECT u.UserId,u.UserName,e.FullName,d.DepartmentName FROM dbo.Users u
    JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId JOIN dbo.Departments d ON d.DepartmentId=e.DepartmentId ORDER BY u.UserId;
PRINT 'Updated company demo identities; passwords, user IDs, roles, warehouse grants and stock preserved.';
