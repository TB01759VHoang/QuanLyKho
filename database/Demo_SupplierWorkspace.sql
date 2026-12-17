SET XACT_ABORT ON;
IF DB_NAME()<>'QuanLyKho_Integration_Demo' THROW 52910,'Only commercial demo.',1;
BEGIN TRANSACTION;
IF NOT EXISTS(SELECT 1 FROM dbo.SupplierGroups WHERE GroupName=N'Phân phối văn phòng phẩm') INSERT dbo.SupplierGroups(GroupName) VALUES(N'Phân phối văn phòng phẩm');
IF NOT EXISTS(SELECT 1 FROM dbo.SupplierGroups WHERE GroupName=N'Nhà nhập khẩu') INSERT dbo.SupplierGroups(GroupName) VALUES(N'Nhà nhập khẩu');
IF NOT EXISTS(SELECT 1 FROM dbo.SupplierGroups WHERE GroupName=N'Nhà sản xuất nội địa') INSERT dbo.SupplierGroups(GroupName) VALUES(N'Nhà sản xuất nội địa');
UPDATE dbo.Products SET OriginType=CASE WHEN ProductCode IN('SP-000006','SP-000009','SP-000012') THEN 'IMPORTED' ELSE 'DOMESTIC' END,
 CountryOfOrigin=CASE WHEN ProductCode='SP-000006' THEN N'Nhật Bản' WHEN ProductCode IN('SP-000009','SP-000012') THEN N'Trung Quốc' ELSE N'Việt Nam' END
WHERE OriginType='UNKNOWN' AND ProductCode IN('SP-000001','SP-000002','SP-000003','SP-000004','SP-000005','SP-000006','SP-000007','SP-000008','SP-000009','SP-000010','SP-000011','SP-000012','SP-000013');
UPDATE s SET SupplierGroupId=g.SupplierGroupId, LegalName=s.SupplierName, PaymentTermDays=30, DefaultLeadTimeDays=3,
 MinimumOrderValue=500000, ReturnPolicy=N'Đổi hàng lỗi do sản xuất trong 7 ngày, kèm phiếu nhập và biên bản kiểm hàng.',WarrantyPolicy=N'Theo chính sách từng mặt hàng; xác nhận trước khi đặt mua.', Notes=N'Hồ sơ minh họa phục vụ demo. Điều khoản không phải hợp đồng thực tế.',ModifiedAt=SYSUTCDATETIME()
FROM dbo.Suppliers s JOIN dbo.SupplierGroups g ON g.GroupName=CASE s.SupplierCode WHEN 'NCC-000002' THEN N'Nhà nhập khẩu' WHEN 'NCC-000003' THEN N'Nhà sản xuất nội địa' ELSE N'Phân phối văn phòng phẩm' END
WHERE s.SupplierCode IN('NCC-000001','NCC-000002','NCC-000003') AND s.SupplierGroupId IS NULL;
INSERT dbo.ProductSuppliers(ProductId,SupplierId,SupplierProductCode,PurchasePrice,MinOrderQuantity,OrderMultiple,LeadTimeDays,ValidFrom)
SELECT p.ProductId,s.SupplierId,'CAT-'+RIGHT(p.ProductCode,6),CASE p.ProductId WHEN 1 THEN 58000 WHEN 2 THEN 65000 WHEN 3 THEN 18000 WHEN 4 THEN 25000 WHEN 5 THEN 12000 WHEN 6 THEN 280000 ELSE 15000 END,CASE WHEN p.ProductId=6 THEN 2 ELSE 5 END,1,CASE WHEN p.OriginType='IMPORTED' THEN 7 ELSE 3 END,DATEFROMPARTS(2026,11,1)
FROM dbo.Products p JOIN dbo.Suppliers s ON s.SupplierCode=CASE WHEN p.ProductCode IN('SP-000006','SP-000009','SP-000012') THEN 'NCC-000002' WHEN p.ProductCode IN('SP-000005','SP-000010','SP-000011') THEN 'NCC-000003' ELSE 'NCC-000001' END
WHERE p.ProductCode IN('SP-000001','SP-000002','SP-000003','SP-000004','SP-000005','SP-000006','SP-000007','SP-000008','SP-000009','SP-000010','SP-000011','SP-000012')
AND NOT EXISTS(SELECT 1 FROM dbo.ProductSuppliers ps WHERE ps.ProductId=p.ProductId AND ps.SupplierId=s.SupplierId);
INSERT dbo.SupplierContacts(SupplierId,ContactName,Phone,Email,Position,IsPrimary)
SELECT s.SupplierId,CASE s.SupplierCode WHEN 'NCC-000001' THEN N'Nguyễn Thu Trang' WHEN 'NCC-000002' THEN N'Trần Minh Đức' ELSE N'Lê Hoàng Phương' END,s.Phone,s.Email,N'Phụ trách kinh doanh',1
FROM dbo.Suppliers s WHERE s.SupplierCode IN('NCC-000001','NCC-000002','NCC-000003') AND NOT EXISTS(SELECT 1 FROM dbo.SupplierContacts c WHERE c.SupplierId=s.SupplierId);
INSERT dbo.SupplierAddresses(SupplierId,Address,AddressType,IsPrimary)
SELECT s.SupplierId,CASE s.SupplierCode WHEN 'NCC-000001' THEN N'Văn phòng minh họa, phường Cầu Giấy, Hà Nội' WHEN 'NCC-000002' THEN N'Kho minh họa, phường Hải Châu, Đà Nẵng' ELSE N'Văn phòng minh họa, phường Thanh Xuân, Hà Nội' END,'OFFICE',1
FROM dbo.Suppliers s WHERE s.SupplierCode IN('NCC-000001','NCC-000002','NCC-000003') AND NOT EXISTS(SELECT 1 FROM dbo.SupplierAddresses a WHERE a.SupplierId=s.SupplierId);
COMMIT;
