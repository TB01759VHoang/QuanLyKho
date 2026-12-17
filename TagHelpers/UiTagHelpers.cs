using Microsoft.AspNetCore.Razor.TagHelpers;

namespace QuanLyKho.TagHelpers;

[HtmlTargetElement("ui-icon")]
public sealed class UiIconTagHelper : TagHelper
{
    public string Name { get; set; } = "box";
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "svg";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Attributes.RemoveAll("name");
        output.Attributes.SetAttribute("viewBox", "0 0 24 24");
        output.Attributes.SetAttribute("fill", "none");
        output.Attributes.SetAttribute("stroke", "currentColor");
        output.Attributes.SetAttribute("stroke-width", "1.65");
        output.Attributes.SetAttribute("stroke-linecap", "round");
        output.Attributes.SetAttribute("stroke-linejoin", "round");
        output.Attributes.SetAttribute("aria-hidden", "true");
        output.Attributes.SetAttribute("focusable", "false");
        output.Attributes.SetAttribute("class", "ui-icon " + (output.Attributes["class"]?.Value?.ToString() ?? ""));
        output.Content.SetHtmlContent(Name switch
        {
            "grid" => "<rect x='3' y='3' width='7' height='7' rx='2'/><rect x='14' y='3' width='7' height='7' rx='2'/><rect x='3' y='14' width='7' height='7' rx='2'/><rect x='14' y='14' width='7' height='7' rx='2'/>",
            "warehouse" => "<path d='m3 9 9-6 9 6v12H3Z'/><path d='M8 21V11h8v10M8 15h8M8 18h8'/>",
            "in" => "<path d='M12 3v12m-4-4 4 4 4-4M4 15v6h16v-6'/>",
            "out" => "<path d='M12 15V3m-4 4 4-4 4 4M4 15v6h16v-6'/>",
            "search" => "<circle cx='10.5' cy='10.5' r='6.5'/><path d='m16 16 5 5'/>",
            "plus" => "<path d='M12 5v14M5 12h14'/>",
            "arrow" => "<path d='M5 12h14m-5-5 5 5-5 5'/>",
            "chevron" => "<path d='m9 6 6 6-6 6'/>",
            "check" => "<path d='m5 12 4 4L19 6'/>",
            "clock" => "<circle cx='12' cy='12' r='9'/><path d='M12 7v5l3 2'/>",
            "users" => "<circle cx='9' cy='8' r='3'/><path d='M3 21v-3a6 6 0 0 1 12 0v3m1-16a3 3 0 0 1 0 6m3 10v-3a6 6 0 0 0-2-4'/>",
            "truck" => "<path d='M3 5h11v12H3Zm11 4h4l3 4v4h-7'/><circle cx='7' cy='18' r='2'/><circle cx='17' cy='18' r='2'/>",
            "transfer" => "<path d='M3 7h17m-4-4 4 4-4 4M21 17H4m4-4-4 4 4 4'/>",
            "return" => "<path d='M9 10 4 5l5-4M4 5h9a7 7 0 0 1 0 14h-2'/>",
            "clipboard" => "<rect x='5' y='5' width='14' height='16' rx='2'/><rect x='9' y='2' width='6' height='5' rx='1'/><path d='m9 14 2 2 4-4'/>",
            "settings" => "<path d='M4 7h16M4 17h16'/><circle cx='8' cy='7' r='3' fill='currentColor' stroke='none'/><circle cx='16' cy='17' r='3' fill='currentColor' stroke='none'/>",
            "help" => "<circle cx='12' cy='12' r='9'/><path d='M9.5 9a2.5 2.5 0 1 1 4 2c-1.5.8-1.5 1.3-1.5 2.5M12 17h.01'/>",
            "logout" => "<path d='M9 4H4v16h5m5-13 5 5-5 5M9 12h11'/>",
            "menu" => "<path d='M4 6h16M4 12h16M4 18h16'/>",
            "filter" => "<path d='M4 7h16M7 12h10M10 17h4'/>",
            "save" => "<path d='M4 3h12l5 5v12a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1ZM7 3v6h9V3M7 21v-8h10v8'/>",
            "edit" => "<path d='m14 5 5 5M4 20l5-1L21 7a2 2 0 0 0-5-5L4 14Z'/>",
            "trash" => "<path d='M3 6h18M9 6V3h6v3M5 6l1 15h12l1-15M10 10v7m4-7v7'/>",
            "shield" => "<path d='m12 2 8 4v6c0 5-8 10-8 10S4 17 4 12V6Z'/><path d='m8 12 3 3 5-6'/>",
            "eye" => "<path d='M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12'/><circle cx='12' cy='12' r='3'/>",
            "file" => "<path d='M14 2H5v20h14V7ZM14 2v6h5M8 12h8m-8 4h5'/>",
            _ => "<path d='m3 7 9-5 9 5v10l-9 5-9-5Zm0 0 9 5 9-5m-9 5v10M7.5 4.5l9 5'/>"
        });
    }
}

public static class UiStatus
{
    public static string Text(string code) => code switch
    {
        "NEW" => "Bản nháp", "APPROVED" => "Đã duyệt", "CHECKING" => "Chờ kiểm hàng",
        "PARTIAL" => "Một phần", "IN_TRANSIT" => "Đang vận chuyển", "PREPARING" => "Đang chuẩn bị", "COMPLETED" => "Hoàn tất",
        "CANCELLED" => "Đã hủy", "COUNTING" => "Đang kiểm kê", "CLOSED" => "Đã đóng",
        "DRAFT" => "Bản nháp", "WAITING" => "Chờ bàn giao", "SHIPPING" => "Đang giao", "DELIVERED" => "Đã giao",
        "FAILED" => "Giao thất bại", "REJECTED" => "Từ chối", "PASS" => "Kiểm đạt", "FAIL" => "Không đạt",
        _ => code
    };
    public static string Tone(string code) => code switch
    {
        "COMPLETED" or "CLOSED" or "DELIVERED" or "PASS" => "success",
        "CHECKING" or "COUNTING" or "WAITING" or "PARTIAL" or "IN_TRANSIT" => "warning",
        "CANCELLED" or "FAILED" or "REJECTED" or "FAIL" => "danger",
        "APPROVED" or "SHIPPING" or "PREPARING" => "info",
        _ => "neutral"
    };
}

[HtmlTargetElement("status-badge")]
public sealed class StatusBadgeTagHelper : TagHelper
{
    public string Value { get; set; } = "";
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "span";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Attributes.RemoveAll("value");
        output.Attributes.SetAttribute("class", "status-badge tone-" + UiStatus.Tone(Value));
        output.Attributes.SetAttribute("data-status", Value);
        output.Content.SetContent(UiStatus.Text(Value));
    }
}

