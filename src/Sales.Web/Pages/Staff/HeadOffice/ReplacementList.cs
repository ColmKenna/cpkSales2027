using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>One end of a product's links, for the partial that lists them.</summary>
/// <param name="Replaces">Whether these are the products that it replaces, and not those that replace it.</param>
public sealed record ReplacementList(Guid ProductId, bool Replaces, LinkedProductDto[] Products);
