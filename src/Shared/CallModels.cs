namespace Sales;

/// <summary>A category that a rep can link a note to or look in.</summary>
public sealed record RepCategoryDto(int Id, string[] Path);

/// <summary>An active Range that a rep can link a note to or look in.</summary>
public sealed record RepRangeDto(int Id, string Name)
{
    /// <summary>What to call products and Ranges that are not among those assigned to the rep. It never stops the rep.</summary>
    public const string OutsideText = "Outside your ranges";

    /// <summary>Whether the rep has Ranges and this is not one of them. Without any, a rep has every Range.</summary>
    public bool IsOutside { get; init; }
}

/// <summary>A brand that the rep is a Specialist for.</summary>
public sealed record RepBrandDto(int Id, string Name);

/// <param name="LastCount">Null when the last Stock Check did not have the product, or nobody counted it.</param>
/// <param name="LastUnit">What the last count is in.</param>
public sealed record SuggestedProductDto(
    Guid Id,
    string Sku,
    string Name,
    bool WasOnLastCheck,
    decimal? LastCount,
    string LastUnit,
    bool WasLow,
    bool IsOnRecentOrder)
{
    /// <summary>Why the product is on the list.</summary>
    public string SourceText => string.Join(", ", new[]
    {
        WasOnLastCheck ? $"Last Stock Check: {DescribeStock(LastCount, LastUnit, WasLow)}" : null,
        IsOnRecentOrder ? "Recent Order" : null
    }.OfType<string>());

    /// <summary>What a Stock Check says about a product.</summary>
    internal static string DescribeStock(decimal? count, string unit, bool isLow) => (count, isLow) switch
    {
        (null, false) => "Not checked",
        (null, true) => "Low, not counted",
        _ => $"{Units.Describe(count.Value, unit)}{(isLow ? ", Low" : null)}"
    };
}

/// <summary>Another call that a call is linked to.</summary>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="RepName">Who recorded it, or null when the signed-in rep did.</param>
public sealed record LinkedCallDto(int Id, string Channel, DateTimeOffset At, string? RepName);

/// <param name="LastCheckedAt">Null when the location has never had a Stock Check.</param>
public sealed record SuggestedStockDto(DateTimeOffset? LastCheckedAt, SuggestedProductDto[] Items);

/// <param name="Level">The count at or below which the location is low on the product.</param>
/// <param name="Unit">What the level is in.</param>
public sealed record LowStockLevelDto(Guid ProductId, decimal Level, string Unit)
{
    /// <summary>What a page says beneath a count that is at or below the level.</summary>
    public string HintText => $"Below low-stock level ({Units.Describe(Level, Unit)})";
}

/// <param name="Id">Null for one that is not saved yet.</param>
public sealed record CampaignOutcomeDto(string Name, bool CompletesVisit, int? Id = null)
{
    public string EffectText => CompletesVisit ? "Completes the visit" : "The visit stays due";
}

/// <summary>A campaign that a call to a location can have an outcome for.</summary>
/// <param name="EndsOn">When its visit there is due.</param>
/// <param name="RoutedTo">Who makes the visit instead of the location's rep. Null when that is the location's rep or the reader.</param>
/// <param name="IsWaiting">Whether the visit is still to be made. Otherwise a call can't have an outcome for it any more.</param>
public sealed record CallCampaignDto(
    CampaignDto Campaign,
    DateOnly EndsOn,
    bool IsOverdue,
    string? RoutedTo,
    bool IsWaiting,
    CampaignOutcomeDto[] Outcomes)
{
    /// <summary>Such as "Due by Fri 16 Oct 2026. Aoife makes this visit."</summary>
    public string DueText => DescribeDue(EndsOn, IsOverdue, RoutedTo);

    internal static string DescribeDue(DateOnly endsOn, bool isOverdue, string? routedTo) =>
        $"{(isOverdue ? "Overdue since" : "Due by")} {VisitDueDto.Format(endsOn)}." +
        (routedTo is null ? null : $" {routedTo} makes this visit.");
}

/// <summary>A single one-off visit that a call to a location can be for.</summary>
/// <param name="EndsOn">When the visit is due.</param>
/// <param name="RoutedTo">Who makes the visit instead of the location's rep. Null when that is the location's rep or the reader.</param>
/// <param name="IsWaiting">Whether the visit is still to be made. Otherwise a call can't be for it any more.</param>
public sealed record CallOneOffDto(
    OneOffDto OneOff, DateOnly EndsOn, bool IsOverdue, string? RoutedTo, bool IsWaiting)
{
    /// <summary>Such as "Due by Fri 16 Oct 2026. Aoife makes this visit."</summary>
    public string DueText => CallCampaignDto.DescribeDue(EndsOn, IsOverdue, RoutedTo);
}

/// <param name="Unit">What the count is in, as the rep saw it.</param>
public sealed record StockEntryDto(Guid ProductId, decimal? Count, bool IsLow, string Unit);
