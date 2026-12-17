using System.Globalization;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.TagHelpers;

[HtmlTargetElement("input", Attributes = "[type=number]", TagStructure = TagStructure.WithoutEndTag)]
[HtmlTargetElement("input", Attributes = "asp-for", TagStructure = TagStructure.WithoutEndTag)]
public sealed class WholeNumberInputTagHelper : TagHelper
{
    [HtmlAttributeName("asp-for")] public ModelExpression? For { get; set; }
    public override int Order => int.MaxValue;
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        string? type = output.Attributes["type"]?.Value?.ToString();
        Type? modelType = For is null ? null : Nullable.GetUnderlyingType(For.Metadata.ModelType) ?? For.Metadata.ModelType;
        if (type == "hidden" || type != "number" && modelType != typeof(decimal)) return;
        output.Attributes.SetAttribute("type", "number");
        output.Attributes.SetAttribute("step", "1");
        output.Attributes.SetAttribute("inputmode", "numeric");
        output.Attributes.SetAttribute("data-whole-number", "");
        if (For?.Metadata.ValidatorMetadata.OfType<QuantityAttribute>().Any(a => a.Positive) == true)
            output.Attributes.SetAttribute("min", "1");
        else if (!output.Attributes.ContainsName("min")) output.Attributes.SetAttribute("min", "0");
        foreach (string name in new[] { "value", "min", "max" })
        {
            if (!decimal.TryParse(output.Attributes[name]?.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal amount)) continue;
            if (name == "min" && amount > 0 && amount < 1) amount = 1;
            output.Attributes.SetAttribute(name, InputNumbers.Input(amount));
        }
    }
}
