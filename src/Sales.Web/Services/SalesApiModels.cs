using System.Globalization;
using System.Net;

namespace Sales.Web.Services;

public sealed record CatalogItemDto(Guid Id, string Sku, string Name, decimal UnitPrice, MeasureDto Measure)
{
    public string PriceText => Units.PriceText(UnitPrice, Measure.Unit);
}

/// <summary>The states that a product can be in, and what reps and customers read about them.</summary>
public static class AvailabilityNames
{
    public const string Active = "Active";
    public const string Discontinuing = "Discontinuing";
    public const string RunOut = "RunOut";
    public const string TemporarilyUnavailable = "TemporarilyUnavailable";
    public const string Unavailable = "Unavailable";

    /// <summary>What pages call a state.</summary>
    public static string Text(string availability) => availability switch
    {
        RunOut => "Run-out",
        TemporarilyUnavailable => "Temporarily Unavailable",
        _ => availability
    };

    /// <summary>What to say about a product that is temporarily unavailable.</summary>
    /// <param name="expectedBack">
    ///     Around when it should be back, if that is known. It is less than a year away, so it needs no year.
    /// </param>
    internal static string BackInStock(DateOnly? expectedBack) => expectedBack is { } day
        ? $"Back in stock around {day.ToString("d MMMM", CultureInfo.InvariantCulture)}"
        : "Temporarily out of stock";

    /// <summary>What to say about a product that can be ordered, or null when there is nothing to say.</summary>
    /// <param name="runOutRemaining">How much is left of a product in run-out, in the unit, when that is known.</param>
    /// <param name="replacedBy">The names of the products that replace it.</param>
    internal static string? Notice(
        string availability, decimal? runOutRemaining, string unit, string[] replacedBy) => availability switch
    {
        Discontinuing => "Being discontinued" + (replacedBy.Length > 0 ? $" — replaced by {JoinNames(replacedBy)}" : null),
        RunOut => "Limited stock, no restock — not guaranteed until confirmed by head office" +
            (runOutRemaining is { } remaining ? $". About {Units.Describe(remaining, unit)} left" : null) +
            ReplacedBySentence(replacedBy),
        _ => null
    };

    /// <summary>What replaces a product, to put after what is said about it, or null when nothing does.</summary>
    internal static string? ReplacedBySentence(string[] replacedBy) =>
        replacedBy.Length > 0 ? $". Replaced by {JoinNames(replacedBy)}" : null;

    /// <summary>Lists names that the reader can choose between, such as "A, B or C".</summary>
    private static string JoinNames(string[] names) =>
        names.Length == 1 ? names[0] : $"{string.Join(", ", names[..^1])} or {names[^1]}";
}

/// <summary>A product as the public catalogue shows it.</summary>
/// <param name="Availability">Active, Discontinuing, RunOut or TemporarilyUnavailable.</param>
/// <param name="RunOutRemaining">How much is left of a product in run-out. Null for any other.</param>
/// <param name="ExpectedBack">Around when a product that is temporarily unavailable should be back, when that is known.</param>
public sealed record PublicCatalogItemDto(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    MeasureDto Measure,
    string Availability,
    decimal? RunOutRemaining = null,
    DateOnly? ExpectedBack = null)
{
    /// <summary>The names of the products that replace it. Empty while it is Active.</summary>
    public string[] ReplacedBy { get; init; } = [];

    public bool IsOrderable => Availability != AvailabilityNames.TemporarilyUnavailable;

    public string PriceText => Units.PriceText(UnitPrice, Measure.Unit);

    /// <summary>The name, and what customers should know before they order the product.</summary>
    public string Label => Notice is { } notice ? $"{Name} ({notice})" : Name;

    private string? Notice => IsOrderable
        ? AvailabilityNames.Notice(Availability, RunOutRemaining, Measure.Unit, ReplacedBy)
        : AvailabilityNames.BackInStock(ExpectedBack);
}

public sealed record OrderDto(
    Guid Id,
    string CustomerSubjectId,
    Guid CatalogItemId,
    string ItemName,
    decimal Quantity,
    string Unit,
    decimal UnitPrice,
    decimal TotalPrice,
    DateTimeOffset CreatedAtUtc)
{
    public string QuantityText => Units.Describe(Quantity, Unit);
}

public sealed record CreateOrderDto(Guid CatalogItemId, decimal Quantity);

public sealed record ApiInfoDto(string Service, string Architecture, string[] Modules, DateTimeOffset ServerTimeUtc);

public sealed record CatalogPageDto(IReadOnlyList<PublicCatalogItemDto> Items, string? NextCursor);

public sealed record OrderPageDto(IReadOnlyList<OrderDto> Items, string? NextCursor);

public sealed record ApiCallResult<T>(bool Succeeded, T? Value, string? ErrorMessage)
{
    internal HttpStatusCode? StatusCode { get; init; }

    /// <summary>The caller's current staff roles, when a role-protected endpoint reported them.</summary>
    internal string[]? StaffRoles { get; init; }
}

/// <summary>How much of an order the warehouse has sent, as the API names it.</summary>
internal static class DespatchProgressNames
{
    public const string Part = "Part";
    public const string All = "All";

    /// <summary>What an order's state is called on the page.</summary>
    public static string DescribeState(string state, string despatched) => despatched switch
    {
        Part => $"{state}, partly despatched",
        All => $"{state} (all despatched)",
        _ => state
    };

    /// <summary>What to add to an order in a list of one state, or null when nothing was sent.</summary>
    public static string? Describe(string despatched) => despatched switch
    {
        Part => "Partly despatched",
        All => "All despatched",
        _ => null
    };
}

public sealed record LineDespatchDto(DateOnly On, decimal Quantity);

public sealed record SavedProductDto(string Sku, string Name);

/// <summary>Says that the rep lowered the price of a line on a submitted order.</summary>
/// <param name="InsteadOf">What one cost without it.</param>
/// <param name="Reason">Null when the signed-in rep may not see the product.</param>
public sealed record SavedOverrideDto(decimal InsteadOf, string? Reason);

/// <param name="Product">Null when the signed-in rep may not see it.</param>
/// <param name="Unit">What the quantity, the price and the despatches are in, as it was fixed for the order.</param>
/// <param name="UnitPrice">Without tax, as it was fixed for the order.</param>
/// <param name="Despatches">What was sent of it, earliest first, with one entry for each day.</param>
public sealed record SavedOrderLineDto(
    Guid ProductId,
    SavedProductDto? Product,
    decimal Quantity,
    string Unit,
    decimal UnitPrice,
    LineDespatchDto[] Despatches)
{
    /// <summary>Whether the rep gave it free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it is the free reward of an offer.</summary>
    public bool IsReward { get; init; }

    /// <summary>Null when the rep did not lower the price.</summary>
    public SavedOverrideDto? Override { get; init; }

    /// <summary>How much was not sent yet.</summary>
    public decimal Outstanding => Quantity - Despatches.Sum(despatch => despatch.Quantity);

    public decimal Total => Quantities.Cost(Quantity, UnitPrice);

    /// <summary>
    ///     What was ordered at which price, such as "2.5 kg at €4.80 per kg", "4 free of charge" or "6 at €9.25 each
    ///     (Price Override, instead of €10.00)".
    /// </summary>
    public string OrderedText => IsReward
        ? $"{Units.Describe(Quantity, Unit)} free with an offer"
        : IsFree
        ? $"{Units.Describe(Quantity, Unit)} free of charge"
        : $"{Units.Describe(Quantity, Unit)} at {Units.RateText(UnitPrice, Unit)}" +
            (Override is { } lowered ? $" (Price Override, instead of {lowered.InsteadOf:C})" : null);
}
