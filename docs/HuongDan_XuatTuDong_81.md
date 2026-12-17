# Xuất kho theo đợt và nghiệm thu 81 tình huống

Ngày 14/12/2026 · [Kết quả từng mã](NghiemThu_81_TinhHuong.md) · [Nhật ký](NghiemThu_81_KiemTra.txt) · [Yêu cầu gốc](TinhHuong_TheoVaiTro_20261214.csv)

## Thử một buổi xuất kho

Mở [bản thử trên máy này](http://127.0.0.1:52974/DepartmentBatches?warehouseId=1). Chọn **Đăng nhập nhanh** và tìm `operator`. Nếu được đưa về trang chủ, chọn **Xuất nội bộ → Xuất tự động theo đợt**. Dữ liệu thử độc lập với kho vận hành.

1. Chọn kho và **Gửi trước, cấp trước** rồi **Xem phân bổ**. So sánh từng cột đã cấp, cần thêm, đợt này, còn chờ và ô lấy. Bước này chưa giữ hàng.
2. Chọn **Nhận soạn** để chốt danh sách và giữ phần có thể cấp trong 30 phút. Phiếu phải qua cả trưởng phòng và quản lý kho. Phiếu mới sau mốc chốt chờ đợt sau.
3. Lấy hàng theo ô rồi chia vào khay theo từng phiếu. Khi đổi ca, mở **Lưu khay tạm hoặc bàn giao ca**, ghi nơi cất, số đã lấy và người tiếp nhận. Đợt có khay lưu có 12 giờ để tiếp tục soạn hoặc chốt. Khi hết giờ, mở lại màn Soạn theo đợt để xem lượng đã lấy theo ô. Hàng tiếp tục được giữ đến khi người phụ trách hoặc quản lý xác nhận đã trả đúng ô và bỏ đợt. Người đã bàn giao mất quyền chốt đợt đó.
4. Đối chiếu mã, ô và lượng thực lấy, đánh dấu xác nhận rồi chọn **Xác nhận xuất … phiếu và ghi sổ** đúng kho. Một lần xác nhận ghi riêng cho từng phiếu có hàng. Nếu ghi lỗi giữa chừng, toàn bộ lần ghi được hoàn tác. Gửi lại cùng đợt đã thành công không trừ tiếp.
5. Mở **Biên nhận của tôi** khi mất kết nối. Nếu số liệu thay đổi, xem lại phân bổ. Trả hàng về đúng ô trước khi bỏ đợt. Với hàng thiếu thực tế, báo lệch ô và chuyển kiểm kê. Không xác nhận lấy đủ khi thiếu.
6. Nhân viên xác nhận theo từng đợt hoặc báo nhận lệch kèm ảnh. Người khác có quyền đối soát quyết định hướng xử lý. Chỉ phần thiếu đã xác minh được đề nghị cấp bù một lần qua hai bước duyệt. Phiếu gốc chỉ hoàn tối đa lượng thực nhận, trừ phần đã hoàn hoặc đang chờ kiểm.

## Khi nhiều phòng cùng cần hàng

Ví dụ ba phiếu cùng mã lần lượt xin 6, 5 và 4 ram, đều cho nhận từng phần. Kho có 10 ram khả dụng.

| Lần cấp | Phiếu đầu | Phiếu thứ hai | Phiếu thứ ba | Còn chờ sau đợt |
|---|---:|---:|---:|---|
| Buổi sáng | 6 | 4 | 0 | Phiếu thứ hai thiếu 1, phiếu thứ ba thiếu 4 |
| Nhập đạt và ghi sổ thêm 5 | 0 | 1 | 4 | Đủ cả ba |

Kho phải mở đợt mới sau khi có hàng. Hệ thống bỏ qua phiếu chưa duyệt, không tạo chứng từ rỗng, không tự lấy phần giữ cho đơn bán. Người yêu cầu chỉ thấy tiến độ và hẹn phản hồi, không thấy tồn hay ô. Khi sửa tăng số lượng, phần tăng xếp theo lần gửi bổ sung.

| Quy tắc | Khi dùng |
|---|---|
| Gửi trước, cấp trước | Mặc định. Phân riêng từng mã theo thứ tự gửi, giữ thứ tự phần thiếu. |
| Khẩn đã duyệt trước | Quản lý xác nhận và ghi lý do. Cờ khẩn có hiệu lực 8 giờ, không vượt cam kết khác. |
| Chỉ cấp phiếu đủ hàng | Chờ đến khi đủ toàn bộ mã trên một phiếu. Có thể cấp phiếu sau nếu đủ. |
| Chia theo tỷ lệ còn cần | Chia theo nhu cầu từng mã, lấy số nguyên và ưu tiên phần dư lớn. |

Yêu cầu chỉ nhận đủ được tôn trọng ở mọi chế độ. Mỗi phiếu tối đa 50 phân bổ ô trong một lần. Khi vượt, tách cấp trước. Sản phẩm theo lô và sản phẩm ngừng hoạt động cần xử lý riêng.

## Các quyết định cần biết trước vận hành

- Trưởng phòng có thể đề nghị sửa từng dòng, ghi lý do và số gợi ý. Nhân viên sửa hoặc giữ số kèm giải trình rồi gửi lại trên cùng mã. Đổi mã hàng phải duyệt lại từ đầu. Muốn thu hồi phiếu đang soạn cần giải phóng đợt trước. Khi đã cấp, chỉ dừng phần còn lại.
- Chưa có hạn mức mua hoặc ngưỡng giảm giá riêng của doanh nghiệp. Mặc định mọi đơn mua mới và mọi giảm giá so với giá niêm yết cần người duyệt độc lập.
- Báo cáo giá trị tham khảo KT05 khóa mặc định. Giá mẫu dùng bình quân gia quyền theo lượng nhập đã ghi sổ. Cần kế toán xác nhận phương pháp và phạm vi chi phí trước khi mở. Lô hàng chỉ được thử riêng, vẫn khóa xuất nội bộ theo lô.
- Thử trên SQL Server và Edge tại máy này. Đã thử HTTPS cục bộ, hai phiên đăng nhập, tình huống mất kết nối SQL, khung nhìn 390 và 1366 px. Chưa thử từ Internet, hai mạng độc lập, thiết bị quét thật hay điện thoại vật lý. Không công khai bản có đăng nhập nhanh.

## Mở lại và kiểm tra

Từ thư mục dự án trong PowerShell 7, nếu cổng 52974 đã dừng và muốn dùng lại dữ liệu bản thử ngày 14/12, chạy

```powershell
.\tests\acceptance\Start-DepartmentDemo.ps1 -Database QuanLyKho_Integration_Upgrade_b25bf477f8b54033b324f5078684cfd2 -Server '.\SQLEXPRESS' -Port 52974 -Configuration Release -PublishedWeb '.\output\releases\20261214-055843-116\web'
```

Để tạo bản thử mới trên cổng trống và chạy lại kiểm tra, dùng các lệnh dưới. Bản sao QA từ snapshot có 028 được áp dụng 029–052 hai lần và kiểm tra toàn vẹn. Cài mới dùng bộ riêng. Mỗi lần chạy giữ lại cơ sở dữ liệu QA và nhật ký trong `tests/acceptance/out`. Cần SQL Express, quyền khôi phục QA, .NET 10, Node, Edge, Playwright và axe-core ở đường dẫn thử của dự án.

```powershell
dotnet restore QuanLyKho.sln
.\tests\acceptance\Invoke-RoleChecks.ps1 -Server '.\SQLEXPRESS'
.\tests\acceptance\Invoke-RoleChecks.ps1 -Server '.\SQLEXPRESS' -WithLots
.\tests\acceptance\Invoke-UpgradeChecks.ps1 -Server '.\SQLEXPRESS' -TlsPort 52943
.\tests\acceptance\Run-Acceptance.ps1 -Server '.\SQLEXPRESS' -NodePath (Get-Command node).Source -PlaywrightModule (Resolve-Path 'output/impeccable-ui-tools/node_modules/playwright').Path
.\scripts\Start-UpgradePreview.ps1 -Server '.\SQLEXPRESS' -Port 52975
$env:QLK_DEPARTMENT_TEST_URL='http://127.0.0.1:52975'
$env:QLK_ROLE_QA_ID=(Invoke-WebRequest "$env:QLK_DEPARTMENT_TEST_URL/DemoAccounts").Headers['x-qlk-isolated-run'][0]
node tests/acceptance/browser/role-workflows.cjs
```

Chạy trình duyệt trên bản mới tạo vì kịch bản sẽ tạo và ghi sổ các phiếu thử. Đối chiếu nhật ký đợt đã nghiệm thu dưới đây. Khi chạy đợt mới, thay ba mã bằng phần cuối tên bản sao vai trò, thu hồi lô và trình duyệt tương ứng.

```powershell
& .\tests\acceptance\Test-RoleCoverage.ps1 -RoleId 8cf1bcfcf4cc45a2b40db75fecd300dd -RecallId 789f50558d284a50aeaf93b5afd2598e -BrowserId edd68b6da6b143ad805d939d546cc639
```

Lệnh đối chiếu kiểm số mã và mức ưu tiên trong CSV, sự hiện diện của các bước được dẫn trong bảng, kiểm tra FEFO và kết quả bảy lượt đo giao diện. Các bước có thể dùng chung giữa nhiều tình huống, có cả bước đăng nhập. Phạm vi mỗi tình huống được ghi riêng trong bảng nghiệm thu.
