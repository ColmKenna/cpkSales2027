namespace Sales;

/// <summary>Limits that Sales.Api and Sales.Web share for Prospects.</summary>
internal static class ProspectRules
{
    public const int MaxNotesLength = 2000;

    public const int MaxAddressLength = CustomerDirectory.MaxAddressLength;

    /// <summary>For why a rep chose a Susceptibility.</summary>
    public const int MaxSusceptibilityNotesLength = 500;
}
