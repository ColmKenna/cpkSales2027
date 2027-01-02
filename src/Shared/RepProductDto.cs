namespace Sales;

/// <summary>The price of one unit on a line with at least this quantity.</summary>
public sealed record PriceStepDto(decimal FromQuantity, decimal Price);

/// <summary>What one of a Customer's Price Tiers asks for a product. It can be the Base Price, or even more.</summary>
public sealed record TierCandidateDto(string TierName, decimal Price);

/// <param name="UnitPrice">What one costs now at the location that it was read for, without tax.</param>
/// <param name="Availability">
///     Active, Discontinuing or RunOut, or TemporarilyUnavailable or Unavailable for a product that can be counted but
///     not ordered.
/// </param>
/// <param name="RunOutRemaining">How much is left of a product that Head Office put in run-out, when that is known.</param>
/// <param name="ExpectedBack">Around when a product that is temporarily unavailable should be back, when that is known.</param>
/// <param name="IsRetired">Whether Head Office retired the product, so that it is unavailable whatever its Ranges are.</param>
/// <param name="IsRemovedAtCutOff">
///     Whether the order cut-off would take the product off a pending order now. One that only ran out stays on.
/// </param>
public sealed record RepProductDto(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    MeasureDto Measure,
    string Availability,
    decimal? RunOutRemaining = null,
    DateOnly? ExpectedBack = null,
    bool IsRetired = false,
    bool IsRemovedAtCutOff = false)
{
    /// <summary>
    ///     The quantity breaks that make it cheaper than <see cref="UnitPrice" /> here, smallest quantity first. Each has
    ///     a lower price than the ones before it.
    /// </summary>
    public PriceStepDto[] Breaks { get; init; } = [];

    /// <summary>Whether to label it <see cref="RepRangeDto.OutsideText" />. The rep can count and order it all the same.</summary>
    public bool IsOutsideRanges { get; init; }

    /// <summary>What the quantity breaks are, such as "10+ at €2.00, 30+ at €1.75".</summary>
    public string BreaksText =>
        string.Join(", ", Breaks.Select(step => Units.BreakText(step.FromQuantity, step.Price, Measure.Unit)));

    /// <summary>What one costs before the Customer's Price Tiers and any quantity break.</summary>
    public decimal BasePrice { get; init; }

    /// <summary>What each of the Customer's Price Tiers asks, lowest first, also when that is not below the Base Price.</summary>
    public TierCandidateDto[] TierPrices { get; init; } = [];

    /// <summary>
    ///     Every quantity break that is in use, smallest quantity first. Unlike <see cref="Breaks" />, it has those that
    ///     make the product no cheaper.
    /// </summary>
    public PriceStepDto[] AllBreaks { get; init; } = [];

    /// <summary>The product with a rep's lower price for one, and only the quantity breaks that beat that.</summary>
    public RepProductDto WithOverride(decimal price) => price < UnitPrice
        ? this with { UnitPrice = price, Breaks = [.. Breaks.Where(step => step.Price < price)] }
        : this;

    /// <summary>
    ///     The products that replace it, without those that the rep may not see. Empty while it is Active. One that is
    ///     not Active either has its own.
    /// </summary>
    public RepProductDto[] Replacements { get; init; } = [];

    /// <summary>The names of the products that replace it, without those that are Unavailable.</summary>
    internal string[] ReplacedBy =>
    [
        .. Replacements.Where(product => product.Availability != AvailabilityNames.Unavailable)
            .Select(product => product.Name)
    ];

    /// <summary>Finds a product that replaces this one, or that replaces one that does.</summary>
    internal RepProductDto? FindReplacement(Guid id) =>
        Array.Find(Replacements, product => product.Id == id) ??
        Replacements.Select(product => product.FindReplacement(id)).FirstOrDefault(product => product is not null);

    /// <summary>Why a product cannot be ordered, to follow <see cref="AvailabilityText" /> or other words.</summary>
    public string UnavailableReason =>
        IsComingBack ? char.ToLowerInvariant(BackInStock[0]) + BackInStock[1..]
        : IsRetired ? "retired"
        : RunOutRemaining <= 0m ? "none left to order, and no restock"
        : "no longer in an active Range";

    /// <summary><see cref="UnavailableReason" />, and what replaces the product.</summary>
    public string UnavailableExplanation => UnavailableReason + AvailabilityNames.ReplacedBySentence(ReplacedBy);

    /// <summary>What to say on its own about a product that cannot be ordered.</summary>
    public string UnavailableNotice => IsComingBack
        ? BackInStock + AvailabilityNames.ReplacedBySentence(ReplacedBy)
        : $"{AvailabilityText}: {UnavailableExplanation}";

    public string AvailabilityText => AvailabilityNames.Text(Availability);

    public bool IsDiscontinuing => Availability == AvailabilityNames.Discontinuing;

    public bool IsOrderable => !IsComingBack && Availability != AvailabilityNames.Unavailable;

    private bool IsComingBack => Availability == AvailabilityNames.TemporarilyUnavailable;

    private string BackInStock => AvailabilityNames.BackInStock(ExpectedBack);

    /// <summary>What the rep should tell the customer about a product that can be ordered, or null.</summary>
    public string? Notice => AvailabilityNames.Notice(Availability, RunOutRemaining, Measure.Unit, ReplacedBy);
}
