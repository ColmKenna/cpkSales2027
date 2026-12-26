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

    /// <summary>
    ///     How much of products that are being discontinued the rep may give free of charge in a calendar month, over all
    ///     their orders. One piece, kilogram, litre or metre counts as 1. It is 0 until a manager sets it.
    /// </summary>
    public int FreePerMonth { get; set; }

    /// <summary>
    ///     Goes up when the rep gives more free of charge. Two orders that do so at once cannot both save, so together
    ///     they never go over <see cref="FreePerMonth" />.
    /// </summary>
    public int FreeRevision { get; set; }

    /// <summary>
    ///     How long the rep works on a day. Null until a manager sets it together with <see cref="TravelMinutes" />, and
    ///     then <see cref="WorkingDay.Usual" /> applies.
    /// </summary>
    public int? WorkingDayMinutes { get; set; }

    /// <summary>The Travel Allowance that counts for each of the rep's visits.</summary>
    public int? TravelMinutes { get; set; }
}
