using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Data;

public sealed class StockPostingService(WarehouseDbContext db)
{
    public Task PostAsync(string documentType, int id, int employeeId, Guid requestId, CancellationToken cancellationToken, bool lotAdapterTransaction = false) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            lotAdapterTransaction ? (FormattableString)$"EXEC dbo.PostStockDocument @RequestId={requestId}, @DocumentType={documentType}, @DocumentId={id}, @EmployeeId={employeeId}, @LotAdapterTransaction=1" : $"EXEC dbo.PostStockDocument @RequestId={requestId}, @DocumentType={documentType}, @DocumentId={id}, @EmployeeId={employeeId}",
            cancellationToken);

    public Task ShipTransferAsync(int id, int employeeId, int warehouseId, Guid requestId, CancellationToken ct, bool lotAdapterTransaction = false) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            lotAdapterTransaction ? (FormattableString)$"EXEC dbo.PostStockDocument @RequestId={requestId}, @DocumentType='TRANSFER_SHIP', @DocumentId={id}, @EmployeeId={employeeId}, @MovementWarehouseId={warehouseId}, @LotAdapterTransaction=1" : $"EXEC dbo.PostStockDocument @RequestId={requestId}, @DocumentType='TRANSFER_SHIP', @DocumentId={id}, @EmployeeId={employeeId}, @MovementWarehouseId={warehouseId}", ct);

    public Task ReceiveTransferAsync(int id, int employeeId, int warehouseId, Guid requestId, string lines, string? note, CancellationToken ct, bool lotAdapterTransaction = false) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            lotAdapterTransaction ? (FormattableString)$"EXEC dbo.PostStockDocument @RequestId={requestId}, @DocumentType='TRANSFER_RECEIVE', @DocumentId={id}, @EmployeeId={employeeId}, @TransferLines={lines}, @TransferNote={note}, @MovementWarehouseId={warehouseId}, @LotAdapterTransaction=1" : $"EXEC dbo.PostStockDocument @RequestId={requestId}, @DocumentType='TRANSFER_RECEIVE', @DocumentId={id}, @EmployeeId={employeeId}, @TransferLines={lines}, @TransferNote={note}, @MovementWarehouseId={warehouseId}", ct);

    public static bool IsUserConflict(int number) => number is >= 51100 and <= 51299 or >= 51505 and <= 51512 or >= 51805 and <= 51813 or >= 51905 and <= 51911 or >= 52005 and <= 52014 or >= 52305 and <= 52314 or >= 52505 and <= 52514 or >= 52705 and <= 52713 or >= 52960 and <= 52964 or 53201 or 53202 or 53701 or 53702 or 54001 or 54002 or 54203 or 54401 or 54601 or 54701 or 1205;

    public static string MessageFor(SqlException exception) => MessageFor(exception.Number);

    public static string MessageFor(int number) => number switch
    {
        >= 52960 and <= 52964 => "Hồ sơ xử lý thiếu chưa được duyệt hoặc số kiểm kê đã thay đổi. Mở lại hồ sơ để đối chiếu trước khi chốt.",
        54701 => "Mức còn sau chuyển dưới ngưỡng. Quản lý kho nguồn cần xem lại và xác nhận.",
        51102 => "Đang có lượt chốt khác. Hãy thử lại.",
        51103 => "Mã yêu cầu chốt đã thuộc về chứng từ hoặc người dùng khác.",
        51104 => "Nhân viên thực hiện đã ngừng hoạt động.",
        51105 => "Chứng từ chưa sẵn sàng để chốt.",
        51106 => "Chứng từ chưa có dòng hàng.",
        51107 => "Sản phẩm, kho hoặc ô không hợp lệ cho thao tác này.",
        51108 => "Phiếu nhập phải khớp với đơn mua đã duyệt.",
        51109 => "Tổng lượng nhập vượt số lượng đã đặt.",
        51110 => "Cần biên bản kiểm mới nhất đủ số lượng. Hàng lỗi phải có ô cách ly hợp lệ của kho nhận.",
        51111 => "Phiếu xuất phải khớp với đơn bán đã duyệt.",
        51112 => "Tổng lượng xuất vượt số lượng trên đơn.",
        51113 => "Cần phiếu xuất đã chốt và ô cách ly nếu hàng trả bị hỏng.",
        51114 or 51116 => "Số lượng trả vượt chứng từ gốc.",
        51127 => "Chuyển giữa hai kho cần xác nhận xuất và nhận riêng.",
        51128 => "Số nhận hoặc thất lạc vượt phần đang vận chuyển, hoặc phiếu đã được cập nhật. Kiểm tra lại chi tiết.",
        51130 => "Kho trên phiếu đã thay đổi. Mở lại phiếu để xác nhận.",
        51129 => "Nhập lý do khi nhận thiếu hoặc xác nhận thất lạc.",
        51126 => "Hàng lỗi phải xuất trả từ đúng ô cách ly đã ghi nhận.",
        51115 => "Cần phiếu nhập gốc đã chốt.",
        51117 or 51119 => "Kết quả kiểm kê hoặc tồn lúc chụp không còn khớp.",
        54601 => "Lô đang thu hồi. Kiểm tra hồ sơ truy vết.",
        54401 => "Kho đích cần xác nhận ô nhận trước khi ghi sổ.",
        54203 => "Kỳ đã khóa. Lập phiếu điều chỉnh trong kỳ hiện tại.",
        54001 => "Đơn bán đã giảm số lượng. Kiểm tra lại phần còn được xuất.",
        54002 => "Số trả vượt phần khách đã ký nhận.",
        53701 => "Kết quả kiểm đã đổi. Đối chiếu biên bản mới trước khi chốt.",
        53702 => "Đơn mua đã đóng phần còn lại.",
        53201 => "Ô đang giữ hàng cho đợt xuất nội bộ. Hoàn tất hoặc trả đợt soạn trước khi giảm tồn ô này.",
        53202 => "Phiếu đã có người nhận soạn. Kiểm tra đợt xuất nội bộ đang mở.",
        51122 => "Số xuất vượt phần còn giữ của dòng đơn.",
        51121 => "Nghiệp vụ này sẽ giảm tồn xuống dưới lượng đã giữ cho đơn bán. Quản lý cần xử lý phần cam kết trước khi ghi sổ.",
        51118 => "Không đủ tồn ở vị trí nguồn.",
        51505 => "Nghiệp vụ theo lô này chưa sẵn sàng. Chưa được bật theo dõi lô trước khi hoàn tất tích hợp.",
        51506 => "Liên kết ghi sổ lô không còn hợp lệ. Quản lý cần kiểm tra chứng từ và lịch sử ghi sổ.",
        51507 => "Cần phân bổ lô đầy đủ theo biên bản kiểm hàng mới nhất. Mở lại phiếu để kiểm tra.",
        51508 => "Dòng hàng, số đạt/lỗi, vị trí, hệ số hoặc giá đã thay đổi. Kiểm tra và lập lại phân bổ lô.",
        51509 or 51512 => "Tồn lô và tồn tổng chưa khớp. Dừng ghi sổ để quản lý đối soát.",
        51510 => "Mã lô, ngày sản xuất hoặc hạn dùng không khớp lô hiện có. Kiểm tra lại nhãn và phân bổ.",
        51511 => "Tổng biến động lô không khớp phiếu nhập. Kiểm tra phân bổ trước khi ghi sổ.",
        51805 => "Liên kết ghi sổ xuất lô không hợp lệ. Kiểm tra chứng từ và lịch sử ghi sổ.",
        51806 => "Ngày kho hoặc chính sách hạn đã thay đổi. Tải lại và lập phân bổ xuất mới.",
        51807 => "Phiếu, dòng nguồn, hệ số hoặc giá không còn khớp phân bổ lô. Mở lại phiếu để kiểm tra.",
        51808 => "Tồn, phiên bản hoặc điều kiện lô đã thay đổi. Cần phân bổ lại trước khi xuất.",
        51809 or 51813 => "Tồn lô và tồn tổng chưa khớp. Dừng xuất để quản lý đối soát.",
        51810 => "Xuất lô sẽ ảnh hưởng phần giữ còn lại của đơn này hoặc đơn khác. Kiểm tra lại cam kết.",
        51811 => "Thứ tự FEFO/FIFO hiện tại khác phân bổ đã lưu. Tải lại danh sách lấy hàng.",
        51812 => "Biến động xuất lô không khớp phiếu xuất. Kiểm tra lại nguồn và phân bổ.",
        51905 => "Liên kết ghi sổ trả khách theo lô không hợp lệ hoặc đã được ghi. Kiểm tra lịch sử trước khi thử lại.",
        51906 => "Cần phân bổ trả khách đầy đủ trên phiên bản phiếu hiện tại. Tải lại phiếu để kiểm tra.",
        51907 => "Lô, dòng xuất gốc, tình trạng hoặc ô nhận đã thay đổi. Kiểm tra lại phân bổ trả khách.",
        51908 => "Lượng trả vượt lô xuất gốc hoặc hàng trả cũ chưa rõ lô. Dừng để quản lý đối soát nguồn.",
        51909 or 51911 => "Tồn lô và tồn tổng chưa khớp. Dừng trả khách để quản lý đối soát.",
        51910 => "Biến động trả khách theo lô không khớp phiếu. Kiểm tra phân bổ từng dòng.",
        52005 => "Liên kết ghi sổ trả NCC theo lô không hợp lệ hoặc đã ghi. Kiểm tra lịch sử trước khi thử lại.",
        52006 => "Cần phân bổ trả NCC đầy đủ trên phiếu hiện tại. Tải lại phiếu để kiểm tra.",
        52007 => "Lô nhập gốc, nhóm đạt/lỗi hoặc ô nguồn không còn khớp phiếu trả NCC.",
        52008 => "Lượng trả vượt lô nhập gốc hoặc dữ liệu nhập/trả cũ chưa đối soát được. Dừng để quản lý kiểm tra.",
        52009 or 52014 => "Tồn lô và tồn tổng chưa khớp. Dừng trả NCC để quản lý đối soát.",
        52010 => "Tồn hoặc phiên bản lô nguồn đã thay đổi. Cần phân bổ lại phiếu trả NCC.",
        52011 => "Ngày kho hoặc chính sách hạn đã đổi. Tải lại và lập phân bổ trả NCC mới.",
        52012 => "Trả NCC sẽ làm thiếu hàng đủ điều kiện đang giữ cho đơn bán. Xử lý cam kết trước khi ghi sổ.",
        52013 => "Biến động trả NCC theo lô không khớp phiếu. Kiểm tra từng dòng nguồn.",
        52305 => "Phiếu điều chỉnh theo lô cần gắn với kiểm kê hai lần đã được phê duyệt độc lập. Kiểm tra liên kết và lịch sử ghi sổ.",
        52306 => "Kết quả kiểm kê, người kiểm hoặc phê duyệt không còn khớp dữ liệu đã xác nhận. Dừng ghi sổ để quản lý kiểm tra.",
        52307 => "Biến động điều chỉnh không khớp kết quả kiểm kê đã duyệt. Kiểm tra từng ô và sản phẩm.",
        52308 => "Theo dõi lô, quy tắc hạn hoặc trạng thái sản phẩm, kho, ô đã thay đổi. Cần kiểm tra lại phê duyệt kiểm kê.",
        52309 => "Ngày địa phương hoặc chính sách kho đã thay đổi. Tải lại và kiểm tra điều kiện lô trước khi ghi sổ.",
        52310 => "Tồn tổng hoặc phiên bản tồn đã thay đổi sau khi chụp kiểm kê. Dừng ghi sổ và kiểm kê lại.",
        52311 => "Tồn, phiên bản hoặc thông tin lô đã thay đổi sau khi chụp kiểm kê. Dừng ghi sổ và kiểm kê lại.",
        52312 => "Kiểm kê sẽ làm thiếu hàng đủ điều kiện đang giữ cho đơn bán. Xử lý cam kết trước khi ghi sổ.",
        52313 or 52314 => "Biến động kiểm kê theo lô và tồn tổng chưa khớp. Dừng ghi sổ để quản lý đối soát.",
        52505 => "Cần phiếu chuyển chưa ghi sổ và phân bổ lô mới nhất. Kiểm tra loại chuyển, lịch sử và cấu hình theo dõi.",
        52506 => "Dòng chuyển, ô nguồn–đích, cấu hình SKU hoặc mốc đầu kỳ không còn khớp phân bổ. Tải lại phiếu để kiểm tra.",
        52507 => "Ngày địa phương hoặc chính sách kho nguồn đã thay đổi. Tải lại và xác nhận phân bổ chuyển lô mới.",
        52508 => "Biến động chuyển lô không khớp đầy đủ từng dòng native. Dừng ghi sổ để kiểm tra nguồn–đích.",
        52509 or 52514 => "Tồn lô và tồn tổng chưa khớp. Dừng chuyển kho để quản lý đối soát.",
        52510 => "Tồn, phiên bản, nhận diện hoặc tuổi kho của lô nguồn đã thay đổi. Cần phân bổ lại trước khi chuyển.",
        52511 => "Chuyển hàng đủ điều kiện sẽ làm thiếu phần đang giữ cho đơn bán. Xử lý cam kết trước khi ghi sổ.",
        52512 => "Thứ tự FEFO/FIFO hoặc phân chia lô trên từng dòng chuyển đã đổi. Tải lại danh sách lấy hàng.",
        52513 => "Lượng chuyển vượt tồn lô ban đầu hoặc sức chứa số liệu của ô đích. Kiểm tra từng ô và lô trước khi ghi sổ.",
        52705 => "Cần đúng nháp nhận mới nhất chưa ghi sổ, cùng phiếu và nhân viên. Kiểm tra lịch sử trước khi thử lại.",
        52706 => "Dòng chuyển, cấu hình SKU, mốc đầu kỳ hoặc đầy đủ phân bổ đã đổi. Tải lại nháp nhận để kiểm tra.",
        52707 => "Ngày địa phương hoặc chính sách kho đích đã đổi. Lập lại nháp nhận trước khi ghi sổ.",
        52708 => "Pending theo lô/native đã đổi hoặc có nhận cũ thiếu audit. Dừng để quản lý đối soát nguồn, không suy diễn lô.",
        52709 => "Hai lượng nhận/mất, quyền xác nhận mất, ghi chú hoặc biến động native không khớp nháp đã lưu.",
        52710 => "Nhận diện lô nguồn hoặc phiên bản số dư đích đã đổi. Kiểm tra nguồn và lập lại nháp nhận.",
        52711 => "Lô đích còn tồn dương nhưng thiếu/tuổi nhận tương lai. Đối soát nguồn tuổi cũ trước khi nhận thêm.",
        52712 => "Tồn lô và tồn tổng tại kho đích chưa khớp. Dừng nhận để quản lý đối soát.",
        52713 => "Số dư lô đích sau nhận vượt miền số lượng cơ sở. Kiểm tra sức chứa số liệu của từng ô/lô.",
        1205 => "Thao tác trùng thời điểm với yêu cầu khác. Hãy thử lại.",
        _ => "Không thể chốt. Vui lòng kiểm tra dữ liệu của phiếu."
    };
}
