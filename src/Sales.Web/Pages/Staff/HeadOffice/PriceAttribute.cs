using System.ComponentModel.DataAnnotations;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Checks an entered price against the rule that Sales.Api applies. An empty field is left to Required.</summary>
internal sealed class PriceAttribute : ValidationAttribute
{
    public override bool IsValid(object? value) => value is null || value is decimal price && CatalogLimits.IsPrice(price);

    public override string FormatErrorMessage(string name) =>
        $"Enter a price above zero and up to {CatalogLimits.MaxUnitPrice:N0}, with at most two decimal places.";
}
