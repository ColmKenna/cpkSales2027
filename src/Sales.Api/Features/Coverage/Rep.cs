namespace Sales.Api.Features.Coverage;

/// <summary>
///     A field salesperson that something here refers to. The identity server holds their account, so this
///     keeps only the name they had when a manager last chose them, which stays readable after they leave, and what
///     a manager lets them do.
/// </summary>
internal sealed class Rep
{
    /// <summary>As long as the identity server's names can be.</summary>
    public const int MaxNameLength = 256;

    /// <summary>The subject id of their account.</summary>
    public required string Id { get; init; }

    public required string Name { get; set; }

    /// <summary>
    ///     How many % the rep may take off a price by themselves, from 0 to below 100. It is 0 until a manager sets it, and
    ///     then they cannot lower any.
    /// </summary>
    public decimal DiscountPercent { get; set; }
}
