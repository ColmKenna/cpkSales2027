namespace Sales;

/// <summary>Limits that Sales.Api and Sales.Web share for what a Specialist covers.</summary>
internal static class SpecialistLimits
{
    /// <summary>The most groups of conditions in one scope, of which a location has to match one.</summary>
    public const int MaxGroups = 10;
}
