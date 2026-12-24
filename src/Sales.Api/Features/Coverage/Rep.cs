namespace Sales.Api.Features.Coverage;

/// <summary>
///     A field salesperson that something here refers to. The identity server holds their account, so this
///     keeps only the name they had when a manager last chose them, which stays readable after they leave.
/// </summary>
internal sealed class Rep
{
    /// <summary>As long as the identity server's names can be.</summary>
    public const int MaxNameLength = 256;

    /// <summary>The subject id of their account.</summary>
    public required string Id { get; init; }

    public required string Name { get; set; }
}
