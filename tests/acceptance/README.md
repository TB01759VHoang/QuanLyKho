# Bộ nghiệm thu mã tự sinh

Run-Acceptance.ps1 hiện chạy autocode-ui-test.cjs (tạo danh mục/phiếu không nhập mã, tạo đồng thời, giữ mã khi sửa), kiểm thửSQLcạnh tranh/FK/rollback và8nhóm WebApplicationFactory. Các phần21ca và bài UI gõ mã bên dưới là baseline lịch sử; không còn chạy mặc định. Dữ liệu Acceptance tách riêng khỏi demo thương mại. Máy nhóm muốn mở demo dùng database/Setup-CommercialDemo.ps1.

# Nghiệm thu và demo

## Bản demo cố định 123456

Tài khoản admin, manager, operator, operator-b và sales trên demo dùng chung mật khẩu 123456. Xem ../../docs/HuongDan_Test_TungRole_123456.md. Set-DemoPassword.ps1 đặt lại mật khẩu các tài khoản demo và đồng bộ credential; chỉ hoạt động trên database thử. Run-Acceptance.ps1 -FixedDemoPassword tái tạo cấu hình này trên máy khác, thêm -ReuseTestDatabase nếu DB thử đã có. Khi không bật tùy chọn này, runner sử dụng credential cục bộ hoặc cách tạo mật khẩu bên dưới.


Bộ test dùng SQL Server thật và Edge thật qua Playwright, cùng WebApplicationFactory<Program>. Các ca dùng dữ liệu thử tách biệt. Cần PowerShell 7, .NET SDK 10, sqlcmd, Node.js, module Playwright và Edge.

## Chạy đầy đủ

Từ thư mục source, cung cấp đường dẫn Node/Playwright đã cài. Module phải là thư mục module playwright có package.json:

```powershell
$demoPassword=Read-Host 'Mật khẩu demo, tối thiểu 12 ký tự' -AsSecureString
.\tests\acceptance\Run-Acceptance.ps1 -Server 'lpc:.\SQLEXPRESS' -Database 'QuanLyKho_Integration_Acceptance' -NodePath 'C:\Program Files\nodejs\node.exe' -PlaywrightModule 'C:\tools\qlk-tests\node_modules\playwright' -DemoPassword $demoPassword
```

Nếu cần cài Playwright: tại thư mục công cụ riêng chạy npm install playwright. Bộ test dùng Edge sẵn trên máy; đổi -EdgePath nếu đường dẫn khác mặc định.

Runner restore/build solution, kiểm tra tên DB, cài schema 55 bảng khi tên chưa tồn tại, bootstrap quản trị, seed vai trò và hai kho, mở web tại 127.0.0.1:51863, chạy các bài trình duyệt/SQL, đối soát và chạy test tích hợp. Web thử dừng trong finally kể cả khi có lỗi. Giới hạn đăng nhập 10 lần/phút vẫn hoạt động nên runner có thể đợi cửa sổ giới hạn trước ca tiếp theo.

Không xóa hoặc ghi đè database đã tồn tại. Chỉ chấp nhận tiền tố QuanLyKho_Integration_. Để chạy lại trên cùng database thử, thêm -ReuseTestDatabase. Ca dùng mã riêng mỗi lượt, không yêu cầu xóa dữ liệu. Khi dùng lại, mật khẩu lấy từ out/demo.credential đã sinh ở lượt đầu; -DemoPassword áp dụng lúc chưa có tệp credential. Giữ tệp này cho các lượt lặp lại trên cùng DB.

Log, ảnh, mã chứng từ và results.json được ghi trong out/yyyyMMdd-HHmmss. Chỉ tạo results.json có 21 PASS khi toàn bộ tiến trình thành công; lỗi tạo failure.log và trả exit code khác 0. FreshSchema cho biết schema được tạo mới trong chính lượt đó hay sử dụng DB thử đã có. Chứng cứ cài mới nằm trong install.log của lượt đầu.

Tệp out/demo.credential dùng Windows DPAPI của tài khoản đang chạy, không đưa vào Git hoặc gửi nhóm. Nếu không truyền -DemoPassword, runner sinh mật khẩu ngẫu nhiên. Tài khoản demo:

| Tài khoản | Vai trò / phạm vi |
|---|---|
| admin | Admin, tất cả kho và quản trị |
| manager | Manager, quyền nghiệp vụ, kho A/B |
| operator | Warehouse Staff, tác nghiệp được cấp, chỉ A |
| operator-b | Warehouse Staff, tác nghiệp được cấp, chỉ B |
| sales | Nhân viên kinh doanh, lập đơn và tra tồn ở kho A khi có bộ bán hàng demo |

Các vai trò seed là dữ liệu demo, chỉnh lại quyền thực tế trong Quản trị. Người kho không có quyền duyệt/chốt trong bộ seed; quản lý có quyền này. Bộ test tạo thêm vai trò chỉ đọc và vai trò không xem giá để kiểm chứng máy chủ.

## Mở và dừng demo đã chuẩn bị

```powershell
.\tests\acceptance\Start-Demo.ps1 -CopyPassword
# Mở http://127.0.0.1:51864, đăng nhập admin hoặc tài khoản demo khác.
# -CopyPassword chép mật khẩu demo vào clipboard khi bạn yêu cầu.
.\tests\acceptance\Stop-Demo.ps1
```

Start-Demo dùng DB thử đã chuẩn bị, kiểm tra HTTP rồi lưu PID kèm thời điểm khởi động. Stop-Demo chỉ dừng đúng process đã ghi. Với database khác, truyền cùng -Database/-Server như khi chạy nghiệm thu.

## Ánh xạ bằng chứng 21 ca

| Mã | Bằng chứng chính |
|---|---|
| BASE-01 | sdk.log, build.log |
| BASE-02 | agile-stage1-smoke.log, integration.log |
| AUTH-01 | agile-stage1-smoke.log, integration.log |
| AUTH-02 | cross-warehouse-ui-test.log, final-ui-test.log, final-verify.log |
| AUTH-03 | agile-stage1-smoke.log, integration.log |
| MD-01 | catalog-ui-test.log, negative-stock.log |
| IN-01 | purchase-ui-test.log, stage4-ui-test.log |
| IN-02 | purchase-ui-test.log, stage23-db-tests.log |
| OUT-01 | sales-ui-test.log |
| OUT-02 | concurrency.log, negative-stock.log |
| OUT-03 | concurrency.log, hai session SQL độc lập |
| TX-01 | sales-ui-test.log, stage23-db-tests.log |
| TX-02 | stage23-db-tests.log, negative-stock.log, concurrency.log |
| DELIVERY-01 | sales-ui-test.log, stage23-db-tests.log |
| TRANSFER-01 | stage4-ui-test.log, negative-stock.log |
| RETURN-01 | stage4-ui-test.log |
| RETURN-02 | stage4-ui-test.log, negative-stock.log |
| COUNT-01 | stage4-ui-test.log, stale-count-ui-test.log, final-ui-test.log, final-verify.log |
| LEDGER-01 | concurrency.log, final-verify.log, integration.log |
| UI-01 | final-ui-test.log, ảnh work/form-validation.png, dashboard-mobile.png |
| E2E-01 | stage4-ui-test.log, final-verify.log, work/canonical-inventory.png |

Bổ sung ngoài 21 ca: sửa/hủy nháp và tab cũ (drafts-ui-test/stock-drafts-ui-test), quyền xem giá (price-role-ui-test), quản trị và thu hồi phiên (admin-dashboard-ui-test), ranh giới số decimal và giới hạn đăng nhập (integration.log).

Kịch bản đối soát SKU E2E riêng: nhập12, xuất3, khách trả1, chuyển2 A→B, trả NCC1 tại A, kiểm kê +3. Số dư A10/B2, 7 biến động. Dữ liệu QA-PROD phục vụ ca khác có số dư riêng.

Test tích hợp là console runner; chạy riêng sau khi đã có fixtures:

```powershell
$credential=Import-Clixml '.\tests\acceptance\out\demo.credential'
$env:ConnectionStrings__DefaultConnection='Server=lpc:.\SQLEXPRESS;Database=QuanLyKho_Integration_Acceptance;Integrated Security=true;Encrypt=true;TrustServerCertificate=true'
$env:QLK_TEST_PASSWORD=$credential.GetNetworkCredential().Password
try { dotnet run --project '.\tests\QuanLyKho.IntegrationTests' }
finally { Remove-Item Env:QLK_TEST_PASSWORD }
```

Bộ test không đo tải lớn, HA/backup hoặc triển khai production. Những việc này cần môi trường và tiêu chí riêng.




## Kiểm tra trải nghiệm desktop

Bản UI mới ưu tiên desktop1366/1440/1920. Sau khi mở demo bằng mật khẩu123456, chạy Run-Experience.ps1 với -BaseUrl http://localhost:5164, -NodePath và -PlaywrightModule như đường dẫn đã dùng ở Run-Acceptance.ps1. Script thử hiện/ẩn mật khẩu, Ctrl K, phím mũi tên/Enter/Esc, lọc sản phẩm, tạm tính, thêm/xóa dòng, lọc ngày, kiểm hàng nhanh, menu theo quyền và chụp desktop. Kết quả nằm trong out/desktop-yyyyMMdd-HHmmss. Bộ này bổ sung cho21ca nghiệp vụ.


## NCC và nguồn hàng

Run-SupplierWorkspace.ps1 chạy các ca NCC trên DB Acceptance cố định, mặc định tự build/khởi động/dừng QA51863. Cần thêm Python3 để tạo file XLSX kiểm thử; truyền -NodePath và -PlaywrightModule như bộ chính. Chuẩn bị DB bằng Run-Acceptance.ps1 -FixedDemoPassword trước. Chỉ dùng -UseRunningQaServer khi QA51863 đã trỏ đúng DB. Các ca gồm hồ sơ và phiên bản, liên hệ/địa chỉ/ngân hàng, xóa có phạm vi, giá/nguồn hàng, bộ lọc, NCC ngừng hợp tác, Excel nguyên tử và phân quyền/phạm vi kho. Xem docs/HoanThien_NhaCungCap.md.

