namespace Sales;

internal static class StaffRoles
{
    public const string Rep = "Field Salesperson";
    public const string Manager = "Sales Manager";
    public const string HeadOffice = "Head Office User";

    /// <summary>
    ///     Response header in which Sales.Api's role-protected endpoints list the caller's current staff
    ///     roles, separated by commas, so that Sales.Web need not ask for them in a second request.
    /// </summary>
    public const string HeaderName = "X-Staff-Roles";

    /// <summary>
    ///     Every role that opens a staff area. Sales.Api reports only these, so a role missing here grants
    ///     no staff access. Each one also needs an area in Sales.Web's <c>StaffAccessFilter</c>.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [Rep, Manager, HeadOffice];
}
