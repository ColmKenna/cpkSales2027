namespace Sales;

/// <summary>Limits that Sales.Api and Sales.Web share for customers, their locations and their contacts.</summary>
internal static class CustomerDirectory
{
    public const int MaxNameLength = 100;
    public const int MaxAddressLength = 300;

    // Count each line break once, including when a browser sends it as CRLF.
    public static string? CleanAddress(string? address) =>
        address?.ReplaceLineEndings("\n").Trim() is { Length: > 0 } cleaned ? cleaned : null;
}
