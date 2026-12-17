# Kiểm tra luồng nghiệp vụ QuanLyKho

**Cập nhật sau khi sửa.** YC-01, XK-01 và KK-01 đã qua kiểm thử lại trên database QA riêng. Yêu cầu trả sửa hiển thị được nhiều dòng. Phiếu xuất và kết quả kiểm kê thay đổi thì màn hình cũ phải mở lại để xác nhận. Các mô tả bên dưới ghi nhận trạng thái trước khi sửa. [Ca kiểm thử trình duyệt](tests/acceptance/browser/warehouse-review-regressions.cjs)

**Phạm vi.** Nhập kho, yêu cầu cấp nội bộ, duyệt, cấp/xuất bán, tồn và kiểm kê. Mốc nguồn là commit `e55aed1` và thay đổi trong workspace hiện tại. Đây là rà soát tĩnh. Các tình huống dưới đây là ca kiểm thử dự kiến trên QA có dữ liệu giả, chưa được chạy. A và B chỉ là ký hiệu hai người thử. [Quy tắc dự án](AGENTS.md) · [Thuật ngữ](GLOSSARY.md) · [Tạo bản sao QA](tests/acceptance/New-UpgradeQa.ps1)

**Kết quả.** 15 phát hiện gồm **3 cao, 11 trung bình, 1 thấp**. Mức **cao** dùng cho lỗi làm tắc bước bắt buộc hoặc có thể dẫn đến ghi sổ dựa trên nội dung người duyệt chưa xem. Mức **trung bình** dùng cho dữ liệu chờ sai, mất dữ liệu nhập, thiếu nhất quán quyền/trạng thái hoặc thao tác cần làm lại. Mức **thấp** dùng cho cảnh báo sai mà đường xử lý chính còn dùng được.

**Tồn âm.** Trong các đường ghi sổ đã đọc, chưa thấy cách thông thường ghi thành công số dư vật lý âm. SQL có CHECK số dư không âm và kiểm đủ lượng theo kho–ô–SKU trong giao dịch. Các lỗi tìm thấy chủ yếu ở phiên bản chứng từ, số hiển thị, phạm vi phản hồi và trạng thái trước ghi sổ. [Ràng buộc Stock](database/WarehouseManagement_Detailed_Full.sql#L426) · [Khóa ghi sổ](database/011_TransferTransit.sql#L214) · [Kiểm số dư](database/011_TransferTransit.sql#L490) · [Chốt cấp nội bộ](database/028_DepartmentRequests.sql#L129)

## 1. Mức cao

### XK-01 · Chốt phiếu xuất theo nội dung mới từ màn hình cũ

- **Bằng chứng.** Form chốt gửi mã yêu cầu ghi sổ, không gửi phiên bản nội dung. Controller kiểm quyền kho rồi chuyển thẳng sang ghi sổ. Trong khi đó, sửa phiếu thay dòng xuất nhưng giữ trạng thái `APPROVED`. SQL xác minh dữ liệu đang lưu, không biết người chốt đã nhìn thấy phiên bản nào. [Form chốt, dòng 46–50](Views/Exports/Details.cshtml#L46) · [Action chốt, dòng 98–109](Controllers/ExportsController.cs#L98) · [Sửa phiếu, dòng 35–67](Controllers/ExportsDrafts.cs#L35)
- **Tái hiện dự kiến trên QA.** A có quyền chốt và mở phiếu chờ xuất 2 đơn vị. B có quyền sửa, đổi thành 3 hoặc đổi ô, giữ đủ tồn và lượng đơn bán. A bấm **Xác nhận chốt xuất** ở trang cũ sau khi B lưu. Đối chiếu lượng và ô trong bút toán với màn hình A đã xem.
- **Kỳ vọng.** Phiên cũ được yêu cầu tải lại, chưa phát sinh bút toán. Kiểm phiên bản cùng khóa với giao dịch ghi. `requestId` chống gửi trùng, phiên bản xác nhận nội dung người dùng nhìn thấy. [Mẫu kiểm phiên bản trong repo](Data/DraftVersion.cs) · [EF Core về xung đột phiên bản](https://learn.microsoft.com/en-us/ef/core/saving/concurrency)

### YC-01 · Yêu cầu sửa từ hai dòng có thể làm trang chi tiết lỗi

- **Bằng chứng.** Form cho chọn nhiều sản phẩm. Service ghi nhiều dòng có `Targeted=1`, commit chuyển phiếu về `DRAFT` rồi controller chuyển về chi tiết. Chi tiết lại đọc các sản phẩm cần sửa bằng `SingleOrDefaultAsync`. Từ hai kết quả trở lên làm truy vấn ném ngoại lệ trong khi trạng thái đã lưu. [Form, dòng 24–39](Views/DepartmentRequests/_Revision.cshtml#L24) · [Lưu nhiều dòng, dòng 134–150](Data/DepartmentReviews.cs#L134) · [Commit, dòng 264–278](Data/DepartmentRequestService.cs#L264) · [Đọc chi tiết, dòng 367–371](Data/DepartmentRequestService.cs#L367) · [Chuyển trang, dòng 140–156](Controllers/DepartmentRequestsController.cs#L140)
- **Tái hiện dự kiến trên QA.** Gửi phiếu có hai sản phẩm. Trưởng phòng mở **Yêu cầu chỉnh sửa**, chọn cả hai dòng và lưu. Mở lại phiếu với người lập. Kiểm trang chi tiết có tải được và hiện đủ hai đề nghị hay không.
- **Kỳ vọng.** Chi tiết hiện hai dòng, giữ mã phiếu và cho phép sửa/gửi lại. Đọc danh sách mục cần sửa theo đúng mô hình nhiều dòng.

### KK-01 · Duyệt kết quả kiểm kê khác số người duyệt đã xem

- **Bằng chứng.** Form duyệt chỉ gửi lý do. Controller khóa phiếu, đọc số thực đếm hiện tại và kiểm ảnh chụp **tồn sổ**. Kiểm ảnh chụp không phát hiện nội dung số đếm đã đổi sau khi mở trang. Nếu có lệch, nó dùng kết quả đang lưu để lập dòng điều chỉnh. [Form duyệt, dòng 81–84](Views/Counts/Details.cshtml#L81) · [Duyệt và kiểm ảnh chụp, dòng 202–222](Controllers/CountsController.cs#L202) · [Lập điều chỉnh, dòng 240–265](Controllers/CountsController.cs#L240)
- **Tái hiện dự kiến trên QA.** Dùng kho ở chế độ kiểm kê thường. Quản lý A mở trang đã đủ số đếm. B sửa một dòng từ khớp tồn sang thừa 1 và lưu. Kho chưa phát sinh giao dịch nào. A duyệt từ tab cũ. So số điều chỉnh được lập với số trên trang A.
- **Kỳ vọng.** Từ chối duyệt bản cũ và hiện số đã thay đổi. Chưa tạo phiếu điều chỉnh cho tới khi người duyệt xem lại. Phiên bản cần bao quát số đếm và đếm lại có hiệu lực.

## 2. Mức trung bình

### NK-01 · Sửa phiếu nhập có thể cộng lượng chờ vượt đơn mua

- **Bằng chứng.** Khi tạo, controller khóa đơn mua và trừ `Waiting` khỏi lượng được nhận. Khi sửa, nó chỉ khóa phiếu đang sửa và dùng quy tắc kiểm phần còn phải nhận, không trừ lượng ở **các phiếu chờ kiểm khác**. View tiến độ cộng tất cả phiếu chờ, nên danh sách có thể hứa nhận vượt số còn lại. SQL vẫn kiểm lượng khi chốt. [Tạo, dòng 52–62](Controllers/ImportsController.cs#L52) · [Sửa, dòng 34–48](Controllers/ImportsDrafts.cs#L34) · [Kiểm dòng, dòng 294–311](Controllers/ImportsController.cs#L294) · [Tổng chờ, dòng 30–38](database/037_Dock.sql#L30) · [Giới hạn chốt, dòng 352–361](database/011_TransferTransit.sql#L352)
- **Tái hiện dự kiến trên QA.** Đơn mua 100, tạo hai phiếu chưa chốt lần lượt 60 và 40. Sửa phiếu 40 thành 60. Mở tiến độ đơn và kiểm tổng lượng chờ.
- **Kỳ vọng.** Chặn sửa vượt 40, tổng chờ tối đa 100. Kiểm theo đơn và loại lượng cũ của chính phiếu đang sửa khỏi phép cộng chờ.

### NK-02 · Lần chốt nhập bị từ chối có thể khóa việc sửa phiếu

- **Bằng chứng.** Action chốt ghi `ReceivingReviews` trước khi gọi thủ tục ghi sổ. Nếu thủ tục từ chối, bản ghi lần xét vẫn còn vì nằm ngoài giao dịch chốt. Khóa ngoại của bản ghi trỏ tới biên bản kiểm. Nhánh sửa xóa biên bản cũ để kiểm lại, bị FK chặn và chỉ hiện lỗi chung. [Ghi xét rồi chốt, dòng 201–220](Controllers/ImportsController.cs#L201) · [FK, dòng 4–7](database/037_Dock.sql#L4) · [Xóa khi sửa, dòng 57–77](Controllers/ImportsDrafts.cs#L57)
- **Tái hiện dự kiến trên QA.** Dùng dữ liệu từ NK-01, kiểm đạt và chốt phiếu thứ nhất 60. Với phiếu thứ hai đang là 60, lưu biên bản hợp lệ rồi chốt để SQL từ chối vì đơn chỉ còn 40. Sửa phiếu thứ hai thành 40. Kiểm liệu lần chốt thất bại có làm mất đường sửa hay không.
- **Kỳ vọng.** Có đường sửa và kiểm lại phiếu chưa ghi sổ, với ghi chú lịch sử rõ. Lần thất bại không tăng tồn hay để tham chiếu khiến phiếu kẹt sửa.

### KK-02 · Hai người ghi hai dòng có thể xóa kết quả của nhau

- **Bằng chứng.** Form gửi toàn bộ dòng, kể cả ô trống, thiếu phiên bản chống dữ liệu cũ. `Record` coi các giá trị trong form là ý định hiện tại, gán lại từng dòng và xóa người/giờ đếm nếu giá trị trống. Bảo vệ người đếm đầu chỉ áp dụng khi `EnforceRecount` bật. Khóa SQL tuần tự hóa ghi, không phát hiện form B đã cũ. [Form, dòng 18–26](Views/Counts/Details.cshtml#L18) · [Record, dòng 164–198](Controllers/CountsController.cs#L164)
- **Tái hiện dự kiến trên QA.** Kho tắt đếm lại, phiếu có hai dòng còn trống. A và B có quyền đếm, cùng mở phiếu. A nhập dòng 1 bằng tồn sổ và lưu. B nhập dòng 2 trên tab cũ, để dòng 1 trống như lúc tải, rồi lưu. Kiểm lại cả hai số và dấu người đếm.
- **Kỳ vọng.** Giữ dòng A đã nhập hoặc báo xung đột để B tải lại. Chỉ ghi các dòng thực sự được sửa hoặc đối chiếu phiên bản.

### KK-03 · Ghi số đếm bỏ qua lỗi hợp lệ của biểu mẫu

- **Bằng chứng.** Model khai báo `[Quantity]` để chỉ nhận số nguyên hợp lệ. `Record` không kiểm `ModelState.IsValid`, tự kiểm qua `DocumentRules.IsAmount` cho phép hai chữ số thập phân, còn giá trị null được coi là bỏ trống. Do đó lỗi binding có thể ghi đè thành null, còn số lẻ bị attribute từ chối vẫn có đường qua phần kiểm của action. [Model, dòng 4–7](Models/CountedInput.cs#L4) · [Attribute, dòng 10–17](Models/QuantityAttribute.cs#L10) · [DocumentRules, dòng 8–9](Data/DocumentRules.cs#L8) · [Record, dòng 175–198](Controllers/CountsController.cs#L175)
- **Ca kiểm chứng QA.** Ở bộ integration của form nghiệp vụ, dùng một phiếu chưa duyệt, có số đếm hợp lệ sẵn. Xác nhận trường số bị báo lỗi binding hoặc lỗi kiểu số không được lưu. Kiểm riêng hai ca hợp lệ là số 0 và chủ động để trống, vì hai ca này khác nhau về nghiệp vụ.
- **Kỳ vọng.** Báo lỗi theo dòng và giữ số thực đếm, người đếm, thời điểm đã lưu cùng trạng thái trước thao tác không hợp lệ.

### TK-01 · Form xuất cho chọn lượng ở ô đang được giữ

- **Bằng chứng.** Form xuất hiện `Stock.Quantity` và kiểm lượng với chính số vật lý đó. Lớp giữ theo ô tính cả lượng đã soạn nội bộ và ô chờ đối chiếu. Trigger chỉ chặn lúc ghi sổ nếu xuất làm số dư của ô thấp hơn lượng được bảo vệ. [Hiển thị ô, dòng 13–20](Views/Exports/Create.cshtml#L13) · [Nguồn số ô, dòng 128–140](Controllers/ExportsController.cs#L128) · [Kiểm lượng, dòng 198–211](Controllers/ExportsController.cs#L198) · [Bảo vệ ô, dòng 22–52](database/039_InternalExceptions.sql#L22) · [Giữ khay, dòng 15–24](database/059_ProtectStagedBatches.sql#L15)
- **Tái hiện dự kiến trên QA.** Một SKU có hai ô A và B cùng tồn 10. Đợt nội bộ đang giữ 8 tại A. Lập phiếu xuất bán 5 từ A, rồi chốt. Kiểm xem công đoạn lập có cho chọn A và liệu ghi sổ bị chặn dù ô B đủ hàng.
- **Kỳ vọng.** Màn lập phân biệt tồn vật lý với lượng có thể lấy, hướng người kho sang ô B. Giữ trigger chống ghi sai ngay cả khi số đã đổi sau lúc lập phiếu.

### KK-04 · Duyệt hồ sơ thiếu kiểm kê vẫn có thể qua khi kho phát sinh ô ngoài ảnh chụp

- **Bằng chứng.** Service hồ sơ thiếu chỉ lấy số dư của cặp ô/SKU đã có trong phiếu. Khi gửi và duyệt, kiểm `Current` của tập đó. Màn hồ sơ cũng dùng cùng tập để báo ảnh chụp còn khớp. Duyệt phiếu kiểm kê chính kiểm thêm số cặp trong toàn kho và trigger 058 chặn ghi sổ khi phát sinh ô mới. [Phạm vi đọc, dòng 23–35](Data/CountShortageWorkflow.cs#L23) · [Gửi, dòng 158–168](Data/CountShortageWorkflow.cs#L158) · [Duyệt hồ sơ, dòng 174–195](Data/CountShortageWorkflow.cs#L174) · [Kiểm toàn kho, dòng 97–105](Controllers/CountRecounts.cs#L97) · [Guard SQL](database/058_CountSnapshotCoverage.sql#L5)
- **Tái hiện dự kiến trên QA.** Bật workflow thiếu kiểm kê. Chụp toàn kho, lập hồ sơ thiếu và hoàn tất đếm lại nếu cấu hình yêu cầu. Sau đó ghi một phiếu nhập hợp lệ vào cặp ô/SKU chưa có trong ảnh chụp, giữ nguyên các ô cũ. Gửi và duyệt hồ sơ thiếu rồi mở bước duyệt kiểm kê chính.
- **Kỳ vọng.** Hồ sơ báo ảnh chụp không còn khớp và dừng ngay khi gửi hoặc duyệt. Không đợi tới bước lập hoặc ghi phiếu điều chỉnh.

### Q-01 · Đối soát đợt cấp trả phản hồi khác nhau trước khi kiểm đủ phạm vi

- **Bằng chứng.** Service kiểm trạng thái đợt trước khi kiểm người báo thuộc đúng phòng/chủ phiếu, hoặc người quản lý có quyền tại kho. Controller xử lý lỗi nghiệp vụ và từ chối quyền theo hai nhánh phản hồi khác nhau. Điều này có thể làm lộ phân biệt về trạng thái tài nguyên ngoài phạm vi. Các nhánh ghi dữ liệu có kiểm quyền sau đó. [Service, dòng 165–180 và 199–202](Data/DepartmentReviews.cs#L165) · [Action, dòng 207–226](Controllers/DepartmentRequestsController.cs#L207)
- **Ca kiểm chứng QA về quyền.** Với tài khoản thử được cấp quyền đọc cơ bản, bộ test truy cập tài nguyên phải xác nhận kết quả từ chối nhất quán với mọi hồ sơ nằm ngoài phòng/kho được giao, không trả thông tin trạng thái và không ghi dữ liệu. Đối chiếu với ca hợp lệ của chủ phiếu và người quản lý kho.
- **Kỳ vọng.** Kiểm quyền trên tài nguyên trước khi trả chi tiết tình trạng đợt. [Microsoft Learn về quyền trên tài nguyên](https://learn.microsoft.com/en-us/aspnet/core/security/authorization/resource-based)

### Q-02 · Trang chi tiết hiện nút duyệt cho người không có cặp duyệt độc lập

- **Bằng chứng.** Mô hình chi tiết hiện nút khi người dùng là người duyệt phòng của phiếu `SUBMITTED`. Khi thực hiện, phía máy chủ còn yêu cầu người đó thuộc `WorkApprovalPairs`, bao gồm người duyệt kho khác người duyệt phòng, chủ phiếu và người lập. [Điều kiện hiển thị, dòng 395–404](Data/DepartmentRequestService.cs#L395) · [Nút duyệt, dòng 49–54](Views/DepartmentRequests/Details.cshtml#L49) · [Điều kiện chốt, dòng 232–237](Data/DepartmentRequestService.cs#L232) · [Cặp độc lập, dòng 67–76](database/056_RoleWork.sql#L67)
- **Tái hiện dự kiến trên QA.** Phòng ban có hai người phụ trách A, B. B đồng thời là người duyệt kho duy nhất tại kho của phiếu. Người thứ ba gửi phiếu. B mở trang chi tiết, xem trạng thái nút. A có thể duyệt phòng để B duyệt kho.
- **Kỳ vọng.** Nút duyệt phòng và lời hướng dẫn thể hiện đúng điều kiện hiện tại của từng người. Quy tắc độc lập phía máy chủ vẫn áp dụng.

### YC-02 · Một phiếu cần lấy từ hơn 50 ô có thể chặn cả danh sách soạn

- **Bằng chứng.** Bộ phân bổ ném lỗi cho toàn bộ phương án nếu bất kỳ phiếu nào vượt 50 dòng lấy. Action quay về danh sách yêu cầu. Hướng dẫn “tách cấp phiếu đó” gặp giới hạn tương tự ở cấp thủ công, nơi phiếu **chỉ nhận đủ** còn phải cấp đủ mỗi dòng ngay trong một lần. [Allocator, dòng 94–115](Data/DepartmentAllocator.cs#L94) · [Xử lý lỗi trang soạn, dòng 13–22](Controllers/DepartmentBatchesController.cs#L13) · [Giới hạn cấp riêng, dòng 280–289 và 307–311](Data/DepartmentRequestService.cs#L280) · [Kiểm số dòng ở SQL](database/028_DepartmentRequests.sql#L89)
- **Tái hiện dự kiến trên QA.** Một phiếu chỉ nhận đủ cần 51 đơn vị của SKU nằm hiện tại ở 51 ô, mỗi ô có 1. Cùng kho có phiếu thứ hai lấy một sản phẩm khác, chỉ cần một ô. Mở **Soạn theo đợt** bằng tài khoản kho.
- **Kỳ vọng.** Chỉ phiếu vượt giới hạn cần hướng xử lý riêng. Phiếu nhỏ vẫn có thể được soạn. Với phiếu chỉ nhận đủ, cần quy tắc đổi nguồn hoặc chia đợt đáp ứng đúng thỏa thuận trước khi đề nghị cấp từng phần.

### YC-03 · Cấp theo phiếu cũ vẫn có thể ghi sau khi phiếu đã được sửa và duyệt lại

- **Bằng chứng.** Form cấp thủ công gửi mã chống gửi lặp, thiếu phiên bản phiếu. Khi sửa số lượng của cùng sản phẩm, dòng gốc giữ nguyên ID. Thủ tục khóa phiếu và kiểm trạng thái, lượng, quyền **hiện hành**. Khi phiếu được duyệt lại và lượng trên tab cũ vẫn còn hợp lệ, thiếu cơ sở để phát hiện người cấp đang nhìn nội dung cũ. [Form, dòng 87–95](Views/DepartmentRequests/Details.cshtml#L87) · [Action, dòng 166–177](Controllers/DepartmentRequestsController.cs#L166) · [Giữ dòng khi sửa, dòng 117–125](Data/DepartmentRequestService.cs#L117) · [Chốt SQL, dòng 94–132](database/028_DepartmentRequests.sql#L94)
- **Tái hiện dự kiến trên QA.** Người kho mở phiếu đã duyệt xin 5, chưa nhận soạn theo đợt. Trưởng phòng trả sửa. Người lập giữ cùng SKU và kho nhưng đổi 5 thành 8 rồi xin duyệt lại cả hai cấp. Người kho xác nhận cấp 5 từ tab đã mở trước.
- **Kỳ vọng.** Yêu cầu đối chiếu phiếu đã duyệt lại trước khi cấp. Lượt xem mới mới được ghi sổ; phép gửi lại hợp lệ của lượt đã ghi tiếp tục được nhận diện.

### NK-04 · Kiểm hàng có thể hoàn thành sau khi người khác đã hủy phiếu

- **Bằng chứng.** `Inspect` kiểm `CHECKING` và dữ liệu dòng trước khi mở giao dịch ghi biên bản. Action hủy có thể đổi sang `CANCELLED` giữa hai mốc. Các trigger biên bản ở SQL nền chặn sửa `COMPLETED`, thiếu điều kiện tương đương cho `CANCELLED`. Biên bản có thể được ghi và trả thông báo thành công trên phiếu đã hủy. [Kiểm trước khi ghi, dòng 123–139](Controllers/ImportsController.cs#L123) · [Giao dịch, dòng 165–180](Controllers/ImportsController.cs#L165) · [Hủy, dòng 84–93](Controllers/ImportsDrafts.cs#L84) · [Trigger, dòng 1257–1285](database/WarehouseManagement_Detailed_Full.sql#L1257)
- **Ca kiểm chứng QA.** Với hai người đều có quyền đúng vai trò, dùng điểm đồng bộ trong harness QA để ca kiểm hàng đã đọc phiếu `CHECKING`, sau đó ca hủy hoàn tất, rồi để ca kiểm tiếp tục lưu. Đối chiếu biên bản và trạng thái cuối.
- **Kỳ vọng.** Sau khi hủy hoàn tất, lượt kiểm đang chờ phải bị từ chối và không thêm biên bản. Kiểm trạng thái lại trong giao dịch cùng khóa với hủy. Số dư và sổ giữ nguyên ở ca này.

## 3. Mức thấp

### NK-03 · Cảnh báo chờ ô cách ly còn hiện sau khi người khác đã kiểm hợp lệ

- **Bằng chứng.** Nháp thiếu ô cách ly lưu theo từng người kiểm. Khi một người lưu biên bản hợp lệ, chỉ nháp của người vừa lưu bị xóa. View ưu tiên đánh dấu `Blocked` nếu còn **bất kỳ** nháp nào của phiếu, nên danh sách vẫn báo “Có hàng lỗi chờ ô cách ly”. [Ghi nháp, dòng 142–152](Controllers/ImportsController.cs#L142) · [Xóa nháp, dòng 176–179](Controllers/ImportsController.cs#L176) · [Cờ blocked, dòng 8–12](database/045_ReceiptPriority.sql#L8) · [Thông báo](Views/Imports/Index.cshtml#L14)
- **Tái hiện dự kiến trên QA.** A và B đều có quyền kiểm nhập. A lưu tạm số hàng lỗi vì chưa chọn ô cách ly. B hoàn tất biên bản với ô hợp lệ. Trước khi chốt nhập, mở danh sách chờ kiểm.
- **Kỳ vọng.** Cảnh báo theo biên bản hiện hành, hoặc thể hiện rõ nháp cũ chỉ còn là lịch sử.

## 4. Những hàng rào đã thấy và ca kiểm tra cần giữ

| Phạm vi | Hàng rào trong mã và tiêu chí kiểm lại |
|---|---|
| Tồn âm, tranh cùng tồn | `PostStockDocument` khóa ghi sổ, cộng dồn lượng xuất rồi kiểm với số dư. Cấp nội bộ kiểm số dòng còn lại, số vật lý và khả dụng sau giữ. Ca QA hai người cùng phải lấy 4 từ số dư 5, chỉ một thao tác được ghi, tồn cuối và lịch sử đồng nhất. [SQL 011, dòng 214–224 và 490–508](database/011_TransferTransit.sql#L214) · [Cấp nội bộ, dòng 129–149](database/028_DepartmentRequests.sql#L129) |
| Ghi trùng, đổi trạng thái | `StockPostings.RequestId` duy nhất; SQL kiểm trạng thái và replay gắn đúng chứng từ/người. Nội bộ kiểm thêm nội dung đã dùng mã yêu cầu. Kiểm gửi lại cùng thao tác chỉ có một bút toán. [Khóa request](database/WarehouseManagement_Detailed_Full.sql#L732) · [SQL 011, dòng 224–265](database/011_TransferTransit.sql#L224) · [Cấp nội bộ, dòng 110–118](database/028_DepartmentRequests.sql#L110) |
| Duyệt đúng người | Các bước duyệt yêu cầu nội bộ kiểm chủ phiếu, người lập, cấp duyệt trước, kho được giao và phiên bản. Đơn mua cũng dùng khóa và phiên bản dữ liệu. Giữ ca cùng duyệt một phiếu chỉ một bước thành công, tự duyệt bị chặn theo chính sách. [Duyệt yêu cầu](Data/DepartmentRequestService.cs#L203) · [Duyệt đơn mua](Controllers/PurchasesController.cs#L212) |
| Phạm vi kho và bảo mật tồn | Đọc tồn/lịch sử có policy và bộ lọc kho; kiểm thiếu nội bộ trả danh sách sản phẩm thiếu. Ca QA người lập yêu cầu không nhận được số dư; vai trò thiếu quyền hoặc kho khác bị từ chối thống nhất, với số dư và lịch sử giữ nguyên. [Tồn](Controllers/InventoryController.cs#L10) · [Kiểm thiếu](Controllers/DepartmentRequestsController.cs#L90) · [Kiểm theo kho](tests/acceptance/browser/cross-warehouse-ui-test.cjs) |
| Ảnh chụp và báo cáo | Báo cáo cân đối phân phạm vi kho và đọc trong giao dịch; kiểm kê chính kiểm khớp ô/tồn từ ảnh chụp, SQL 058 chặn ô mới trước khi post. Ca QA đối chiếu tồn đóng kỳ với sổ, giữ riêng hàng cách ly. [Balance](Controllers/InventoryBalance.cs#L18) · [Kiểm ảnh chụp](Controllers/CountRecounts.cs#L97) · [058](database/058_CountSnapshotCoverage.sql#L5) |

Trình tự xử lý đề xuất khi được cho phép sửa là **XK-01 → KK-01 → YC-01**, sau đó sửa các lỗi nhập kho và kiểm kê ảnh hưởng dữ liệu chờ, kiểm lại phân quyền cùng kho/khác kho, rồi thử các ca soạn nhiều phiếu và báo cáo. Ngưỡng nghiệm thu đối với mọi ca ghi là trạng thái, số lượng theo ô và bút toán phải khớp. [Bộ kiểm quyền và nghiệp vụ](tests/QuanLyKho.IntegrationTests/RoleAcceptance.cs) · [Bộ kiểm đồng thời](tests/acceptance/Run-Concurrency.ps1)
