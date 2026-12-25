using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     The boxes and lists that narrow a product search, with what is chosen in them now. A page that shows them
///     binds the first four by the same names.
/// </summary>
public sealed record ProductFilterFields(
    string? Search,
    int? BrandId,
    int? SupplierId,
    int? CategoryId,
    SearchChoicesDto Choices,
    string? SearchErrorId = null,
    bool HasSearchError = false)
{
    internal static IEnumerable<SelectListItem> Options(ProductListItemDto[] entries) =>
        entries.Select(entry => Option(entry.Id, entry.Name, entry.IsArchived));

    internal static IEnumerable<SelectListItem> Options(CategoryMatchDto[] categories) =>
        categories.Select(category => Option(category.Id, string.Join(" > ", category.Path), category.IsArchived));

    private static SelectListItem Option(int id, string name, bool isArchived) =>
        new(isArchived ? $"{name} (archived)" : name, id.ToString(CultureInfo.InvariantCulture));
}
