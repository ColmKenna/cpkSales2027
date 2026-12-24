using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>A link to another call at the same location.</summary>
public sealed record LinkedCallRow(int LocationId, LinkedCallDto Call);
