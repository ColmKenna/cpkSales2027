namespace Sales;

/// <summary>Limits that Sales.Api and Sales.Web share for reassigning locations as a named batch.</summary>
internal static class BatchLimits
{
    public const int MaxNameLength = 100;

    /// <summary>
    ///     The most locations in one batch. Each is one field of a form, and ASP.NET Core reads at most 1,024 of those.
    /// </summary>
    public const int MaxLocations = 1000;
}
