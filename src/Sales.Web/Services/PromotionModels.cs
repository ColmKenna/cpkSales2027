namespace Sales.Web.Services;

/// <summary>What a Buy X Get Y promotion offers.</summary>
/// <param name="TriggerName">The product to buy, or the Range when <paramref name="IsRange" /> is true.</param>
/// <param name="RewardPrice">What one of the reward costs, without tax. Zero when it is free.</param>
/// <param name="MaxRepeats">How often one Order can earn the reward, or null without a limit.</param>
public sealed record PromotionTermsDto(
    string Name,
    string TriggerName,
    bool IsRange,
    decimal TriggerQuantity,
    string TriggerUnit,
    string RewardName,
    decimal RewardQuantity,
    string RewardUnit,
    decimal RewardPrice,
    int? MaxRepeats)
{
    public bool IsFree => RewardPrice == 0m;

    /// <summary>Such as "Buy 10 SPF30, get 2 Aftersun free" or "Buy 10 from Suncare, get 2 Aftersun at €5.00 each".</summary>
    public string Text =>
        $"Buy {Units.Describe(TriggerQuantity, TriggerUnit)}{(IsRange ? " from" : null)} {TriggerName}, " +
        $"get {DescribeReward(RewardQuantity)}";

    /// <summary>Some of the reward, such as "4 Aftersun free".</summary>
    internal string DescribeReward(decimal quantity) =>
        $"{Units.Describe(quantity, RewardUnit)} {RewardName} {(IsFree ? "free" : $"at {Units.RateText(RewardPrice, RewardUnit)}")}";

    /// <summary>Such as "At most 3 times on one Order".</summary>
    public string RepeatText => MaxRepeats switch
    {
        null => "As often as an Order earns it",
        1 => "Once on one Order",
        var times => $"At most {times} times on one Order"
    };
}

/// <summary>A promotion that applies to an Order, or that the Order has earned.</summary>
/// <param name="Terms">Null when the signed-in rep may not see one of its products.</param>
/// <param name="Quantity">How much of the reward the Order gets.</param>
/// <param name="Discount">What that takes off the total. Zero for a free reward, which has a line of its own.</param>
public record OrderOfferDto(PromotionTermsDto? Terms, decimal Quantity, decimal Discount)
{
    /// <summary>What to call the offer.</summary>
    public string Name => Terms?.Name ?? "An offer on a product that is no longer available to you";

    /// <summary>What the Order gets, such as "2 Aftersun free" or "2 Aftersun at €5.00 each". Null without the terms.</summary>
    public string? GetsText => Quantity == 0m ? null : Terms?.DescribeReward(Quantity);
}
