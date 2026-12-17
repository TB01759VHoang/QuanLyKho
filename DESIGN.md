---
name: Quản lý kho thương mại
description: Giao diện vận hành kho theo hệ thiết kế hiện có của dự án.
colors:
  canvas: "#f5f5f7"
  surface: "#ffffff"
  ink: "#1d1d1f"
  muted: "#64646d"
  ink-secondary: "#51515b"
  accent: "#0071e3"
  on-accent: "#ffffff"
  accent-hover: "#0061c3"
  accent-active: "#0058b1"
  accent-soft: "#edf5ff"
  accent-border: "#d5e5f8"
  link: "#0068d1"
  link-hover: "#004e9f"
  line: "#e5e5ea"
  control-border: "#94949d"
  surface-sidebar: "#fbfbfd"
  surface-subtle: "#fafafc"
  surface-hover: "#f1f5fc"
  success: "#247344"
  success-soft: "#edf7f0"
  warning: "#996619"
  warning-soft: "#fff7e7"
  info: "#376aaa"
  info-soft: "#edf4ff"
  danger: "#b84848"
  danger-soft: "#fff0f0"
  error: "#bb3434"
typography:
  body:
    fontFamily: '-apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif'
    fontSize: "15px"
    fontWeight: 400
    lineHeight: 1.6
  button:
    fontSize: "14px"
    fontWeight: 600
  page-title:
    fontSize: "30px"
    fontWeight: 650
    lineHeight: 1.25
    letterSpacing: "-.045em"
  compact-title:
    fontSize: "27px"
    fontWeight: 650
  compact-number:
    fontSize: "22px"
    fontWeight: 600
  panel-title:
    fontSize: "17px"
    fontWeight: 650
  field-label:
    fontSize: "13px"
    fontWeight: 550
  table-heading:
    fontSize: "11px"
    fontWeight: 500
  helper:
    fontSize: "12px"
  mobile-input:
    fontSize: "16px"
rounded:
  panel: "16px"
  control: "10px"
components:
  button-primary:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
    padding: "10px 17px"
---

# Hệ giao diện quản lý kho

## Overview

Bản ghi hệ giao diện đã được lựa chọn trong [cẩm nang dự án](design-system/MASTER.md): gọn, chuyên nghiệp, dễ thao tác, theo cảm hứng Apple. Đây là công cụ để nhập/xuất, tra cứu và duyệt chứng từ; ưu tiên độ rõ ràng và tính nhất quán khi làm việc với dữ liệu.

Razor MVC và Bootstrap được giữ nguyên. Tài liệu này mô tả hệ đang dùng để Impeccable nhận ngữ cảnh, không đặt ra một phong cách thay thế.

## Colors

Các token CSS được khai báo tại `wwwroot/css/site.css`, trong `:root`. Dùng `--canvas` cho nền, `--surface` cho panel, `--ink` cho nội dung và `--muted` cho chữ phụ. Màu chữ phụ phải đủ tương phản trên nền thực tế; không dùng giảm opacity cho hướng dẫn cần đọc.

`--accent` dành cho hành động chính/focus, `--link` cho liên kết nội dung. Chữ trên nút xanh dùng `--on-accent`. Những liên kết nằm trong đoạn văn có gạch chân mặc định; menu và nút giữ kiểu riêng.

Các cặp `--success`/`--success-soft`, `--warning`/`--warning-soft`, `--info`/`--info-soft`, `--danger`/`--danger-soft` mang ý nghĩa trạng thái. Luôn kèm tên trạng thái bằng chữ. Giá trị đặc thù chỉ dùng cho một chi tiết được giữ tại component, không tạo token cho mọi giá trị đơn lẻ.

## Typography

Một họ font hệ thống theo các giá trị frontmatter. Chữ thân bài desktop 15px, nút 14px; input mobile 16px để tránh tự zoom. Tiêu đề trang 30px và tiêu đề panel 17px, có điều chỉnh theo viewport hoặc màn hình riêng. Phân cấp bằng heading đúng ngữ nghĩa và class riêng, không dùng h3 chỉ để tạo chữ nhỏ dưới một h1.

Mã chứng từ và số liệu có thể dùng font monospace/tabular numerals. Văn bản, nhãn, thông báo và hướng dẫn dùng tiếng Việt. Trang lỗi giữ mã tham chiếu, hướng dẫn kiểm tra kết quả trước khi thực hiện lại thao tác nghiệp vụ.

## Layout

Desktop từ 992px dùng sidebar 238px và phần nội dung linh hoạt, rộng tối đa 1540px. Mobile dưới 992px dùng offcanvas; vùng nav vẫn là landmark điều hướng, wrapper modal phải nhận role dialog hợp lệ khi mở.

Bảng nhiều cột chuyển thành thẻ có nhãn trên mobile, giữ nguyên control, dữ liệu và model binding. Bảng khi in giữ bố cục bảng. Kiểm tra 320/375/430px, tablet 768px, ngang 844×390 và desktop 1440px; không tràn ngang toàn trang.

## Elevation & Depth

Bề mặt trắng, đường viền nhẹ, shadow dùng ít. Giữ các lớp z-index theo Bootstrap để menu và modal có focus đúng. Hiệu ứng không được cản việc đọc, nhập liệu hoặc bịt hành động chính.

## Shapes

Panel dùng `--radius` 16px; control thường bo 10px. Icon SVG đồng nhất; nút icon cần tên truy cập. Vùng chạm mobile tối thiểu 44×44 CSS px; control nhập liệu mobile cao ít nhất 48px. Kiểm tra kích thước vùng bấm thực, không chỉ kích thước hình vẽ.

## Components

- Panel, heading trang, nhóm lọc và nhóm thao tác tái sử dụng class hiện có.
- Nhóm thao tác theo hàng dùng `.row-actions`. Mắt mở chi tiết, bút sửa, đĩa lưu và thùng rác xóa. Nút chỉ có biểu tượng giữ tên truy cập và chú thích theo đối tượng. Nút xác nhận nghiệp vụ giữ nhãn chữ. Xóa dữ liệu dùng POST có xác nhận.
- Trên màn hình nghiệp vụ, dùng `compact-actions.css` để thu gọn nút và tiêu đề. Vùng chạm tối thiểu 44 px trên điện thoại. Tiêu đề thay đổi trong khoảng 22–27 px.
- Mở rộng/thu gọn bằng summary có vùng chạm đủ cao; nút đóng modal đạt 44×44px trên mobile.
- Tìm nhanh dùng nhãn chính khớp tên truy cập; phím tắt hiển thị tách khỏi accessible name và được khai báo qua `aria-keyshortcuts`.
- Form giữ nguyên tên trường, token CSRF, phiên sửa, số nguyên và các điều kiện phân quyền.

## Do's and Don'ts

- Dùng màu ngữ nghĩa đã có khi cùng mục đích; kiểm tra chữ thường tối thiểu 4,5:1 trên nền được render.
- Có focus ring và đường thao tác bằng bàn phím; tôn trọng reduced motion.
- Giữ số liệu thực, trạng thái tiếng Việt và các ràng buộc nghiệp vụ hiện có.
- Không thêm KPI/biểu đồ giả, đổi framework hoặc đổi bảng màu khi chỉ sửa khả năng sử dụng.
- Khi sửa theme/token, kiểm tra modal, menu mobile, bảng, trạng thái trống/lỗi và bản in cùng các trang bình thường.
