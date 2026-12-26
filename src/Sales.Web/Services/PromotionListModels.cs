namespace Sales.Web.Services;

/// <summary>The API's names for where a promotion is in its life.</summary>
internal static class PromotionStatusNames
{
    public const string Live = "Live";
    public const string Scheduled = "Scheduled";
    public const string Ended = "Ended";

    /// <summary>Live comes first, because that is what the list shows without a choice.</summary>
    public static readonly string[] All = [Live, Scheduled, Ended];
}

/// <param name="Next">The id to continue after, or null on the last page.</param>
public sealed record PromotionPageDto(ListedPromotionDto[] Items, int? Next);

/// <param name="ProductCount">
///     How many products can count towards it, with the reward. Null for a promotion on whole Orders.
/// </param>
/// <param name="Obstacle">Why no Order can earn it now, or null.</param>
/// <param name="EndedEarlyOn">The day on which Head Office ended it, or null when it did not.</param>
/// <param name="IsCancelled">Whether Head Office ended it before it started.</param>
public sealed record ListedPromotionDto(
    PromotionDto Promotion,
    int? ProductCount,
    PromotionObstacleDto? Obstacle,
    DateOnly? EndedEarlyOn,
    bool IsCancelled)
{
    /// <summary>Such as "Bundle · 3 products".</summary>
    public string ShapeText => $"{Promotion.Terms.ShapeName} · {ProductCount switch
    {
        null => "Whole Order",
        1 => "1 product",
        var count => $"{count} products"
    }}";

    /// <summary>
    ///     Such as "From 1 Oct 2026 to 31 Oct 2026", with "Ended early on 12 Oct 2026" or "Cancelled on 20 Sep 2026".
    /// </summary>
    public string PeriodText => EndedEarlyOn is not { } day ? Promotion.PeriodText
        : $"{(Promotion.EndsOn is null ? $"From {PromotionDto.FormatDay(Promotion.StartsOn)}" : Promotion.PeriodText)}. " +
          $"{(IsCancelled ? "Cancelled" : Promotion.EndsOn is null ? "Ended" : "Ended early")} on {PromotionDto.FormatDay(day)}";
}

/// <summary>Why no Order can earn a promotion now.</summary>
/// <param name="Reason">ProductsUnavailable, UnitChanged, RangeArchived or NothingAvailable.</param>
/// <param name="Products">The products that are the reason. Empty when it is all of them, or the Range.</param>
public sealed record PromotionObstacleDto(string Reason, ObstacleProductDto[] Products)
{
    /// <summary>What to say after the names of <see cref="Products" />, or by itself when there are none.</summary>
    public string Text => Reason switch
    {
        "ProductsUnavailable" => "can't be ordered now.",
        "UnitChanged" => Products.Length == 1
            ? "is sold by another unit than when this was created."
            : "are sold by another unit than when this was created.",
        "RangeArchived" => "Its Range is archived.",
        _ => "None of the products to choose from can be ordered now."
    };
}

public sealed record ObstacleProductDto(Guid Id, string Name);
