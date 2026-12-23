namespace Sales;

internal static class StaffRoles
{
    public const string Rep = "Field Salesperson";
    public const string Manager = "Sales Manager";
    public const string HeadOffice = "Head Office User";

    /// <summary>
    ///     Every role that opens a staff area. Sales.Api reports only these, so a role missing here grants
    ///     no staff access. Each one also needs an area in Sales.Web's <c>StaffAccessFilter</c>.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [Rep, Manager, HeadOffice];
}
