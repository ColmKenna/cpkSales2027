using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Sales.Web.TagHelpers;

/// <summary>Use the server's validation key even when a group or indexed input posts under a different name.</summary>
[HtmlTargetElement("input", Attributes = "asp-error-key")]
[HtmlTargetElement("select", Attributes = "asp-error-key")]
[HtmlTargetElement("textarea", Attributes = "asp-error-key")]
public sealed class InvalidFieldTagHelper : TagHelper
{
    [HtmlAttributeName("asp-error-key")]
    public string ErrorKey { get; set; } = "";

    [ViewContext, HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (ViewContext.ModelState[ErrorKey]?.Errors.Count > 0)
        {
            output.Attributes.RemoveAll("aria-invalid");
            int describedByIndex = output.Attributes.IndexOfName("aria-describedby");
            if (describedByIndex >= 0)
                output.Attributes.Insert(describedByIndex, new TagHelperAttribute("aria-invalid", "true"));
            else
                output.Attributes.SetAttribute("aria-invalid", "true");
        }
    }
}
