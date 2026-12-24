using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <param name="Search">The text that was searched for.</param>
/// <param name="LinkTo">Where choosing a category leads, from its id.</param>
public sealed record CategoryMatchesModel(CategoryMatchesDto Matches, string? Search, Func<int, string?> LinkTo);
