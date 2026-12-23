namespace Sales.Web.Services;

internal sealed record StaffArea(string Role, string Label, string Folder, string LandingPage)
{
    public string Page => Folder + LandingPage;
}

/// <summary>
///     The staff areas the caller may open now, and the one the requested page belongs to, if allowed.
/// </summary>
internal sealed record StaffNavigation(IReadOnlyList<StaffArea> Allowed, StaffArea? Current)
{
    private static readonly StaffArea[] Areas =
    [
        new(StaffRoles.Rep, "Rep", "/Staff/Rep/", "Home"),
        new(StaffRoles.Manager, "Manager", "/Staff/Manager/", "Visits"),
        new(StaffRoles.HeadOffice, "Head Office", "/Staff/HeadOffice/", "Worklist")
    ];

    public static StaffNavigation For(IReadOnlyCollection<string> roles, string page)
    {
        StaffArea[] allowed = Areas.Where(area => roles.Contains(area.Role, StringComparer.Ordinal)).ToArray();
        return new StaffNavigation(
            allowed,
            allowed.FirstOrDefault(area => page.StartsWith(area.Folder, StringComparison.Ordinal)));
    }
}
