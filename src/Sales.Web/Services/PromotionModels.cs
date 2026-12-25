using System.Text.Json.Serialization;

namespace Sales.Web.Services;

/// <summary>What a promotion offers.</summary>
[JsonDerivedType(typeof(BuyXGetYTermsDto), "BuyXGetY")]
[JsonDerivedType(typeof(BundleTermsDto), "Bundle")]
[JsonDerivedType(typeof(MixAndMatchTermsDto), "MixAndMatch")]
[JsonDerivedType(typeof(SpendThresholdTermsDto), "SpendThreshold")]
public abstract record PromotionTermsDto(string Name)
{
    /// <summary>Which of the four kinds it is, such as "Bundle".</summary>
    [JsonIgnore] public abstract string ShapeName { get; }

    /// <summary>The whole offer in one line.</summary>
    [JsonIgnore] public abstract string Text { get; }

    /// <summary>How often one Order can have it.</summary>
    [JsonIgnore] public abstract string RepeatText { get; }

    /// <summary>What an Order gets of it.</summary>
    /// <param name="quantity">How much of a reward, or how many sets.</param>
    internal abstract string DescribeGets(decimal quantity);
}

/// <summary>What a Buy X Get Y promotion offers.</summary>
/// <param name="TriggerName">The product to buy, or the Range when <paramref name="IsRange" /> is true.</param>
/// <param name="RewardPrice">What one of the reward costs, without tax. Zero when it is free.</param>
/// <param name="MaxRepeats">How often one Order can earn the reward, or null without a limit.</param>
public sealed record BuyXGetYTermsDto(
    string Name,
    string TriggerName,
    bool IsRange,
    decimal TriggerQuantity,
    string TriggerUnit,
    string RewardName,
    decimal RewardQuantity,
    string RewardUnit,
    decimal RewardPrice,
    int? MaxRepeats) : PromotionTermsDto(Name)
{
    public override string ShapeName => "Buy X Get Y";

    public bool IsFree => RewardPrice == 0m;

    /// <summary>Such as "Buy 10 SPF30, get 2 Aftersun free" or "Buy 10 from Suncare, get 2 Aftersun at €5.00 each".</summary>
    public override string Text =>
        $"Buy {Units.Describe(TriggerQuantity, TriggerUnit)}{(IsRange ? " from" : null)} {TriggerName}, " +
        $"get {DescribeGets(RewardQuantity)}";

    /// <summary>Such as "4 Aftersun free".</summary>
    internal override string DescribeGets(decimal quantity) =>
        $"{Units.Describe(quantity, RewardUnit)} {RewardName} {(IsFree ? "free" : $"at {Units.RateText(RewardPrice, RewardUnit)}")}";

    /// <summary>Such as "At most 3 times on one Order".</summary>
    public override string RepeatText => MaxRepeats switch
    {
        null => "As often as an Order earns it",
        1 => "Once on one Order",
        var times => $"At most {times} times on one Order"
    };
}

/// <summary>What a Bundle promotion offers.</summary>
/// <param name="Price">What one set of the items costs, without tax.</param>
public sealed record BundleTermsDto(string Name, decimal Price, BundleItemTermsDto[] Items) : PromotionTermsDto(Name)
{
    public override string ShapeName => "Bundle";

    /// <summary>Such as "1 Aftersun + 1 Lip Balm + 1 SPF30 for €18.00".</summary>
    public override string Text =>
        $"{string.Join(" + ", Items.Select(item => $"{Units.Describe(item.Quantity, item.Unit)} {item.ProductName}"))} for {Price:C}";

    public override string RepeatText => "For every full set on an Order";

    /// <summary>Such as "1 set for €18.00" or "2 sets at €18.00 each".</summary>
    internal override string DescribeGets(decimal quantity) =>
        quantity == 1m ? $"1 set for {Price:C}" : $"{Units.Format(quantity)} sets at {Price:C} each";
}

public sealed record BundleItemTermsDto(string ProductName, decimal Quantity, string Unit);

/// <summary>What a Mix and Match promotion offers.</summary>
/// <param name="Quantity">How many products it takes. They can be the same one.</param>
/// <param name="Price">What that many cost together, without tax.</param>
/// <param name="SourceName">The Range or category to choose from, or null when it is <paramref name="ProductNames" />.</param>
/// <param name="ProductNames">The products to choose from that the reader may see.</param>
public sealed record MixAndMatchTermsDto(
    string Name, int Quantity, decimal Price, string? SourceName, string[] ProductNames) : PromotionTermsDto(Name)
{
    public override string ShapeName => "Mix and Match";

    /// <summary>Such as "Any 3 from Suncare for €25.00" or "Any 3 from Aftersun, Lip Balm or SPF30 for €25.00".</summary>
    public override string Text => $"Any {Quantity} from {ChoiceText} for {Price:C}";

    public override string RepeatText => $"For every {Quantity} on an Order, starting with the highest prices";

    /// <summary>Such as "3 for €25.00" or "2 sets of 3 at €25.00 each".</summary>
    internal override string DescribeGets(decimal quantity) => quantity == 1m
        ? $"{Quantity} for {Price:C}"
        : $"{Units.Format(quantity)} sets of {Quantity} at {Price:C} each";

    /// <summary>What to choose from, such as "Suncare" or "Aftersun, Lip Balm or SPF30".</summary>
    internal string ChoiceText => SourceName ?? ListedNames;

    private string ListedNames => ProductNames.Length > 1
        ? $"{string.Join(", ", ProductNames[..^1])} or {ProductNames[^1]}"
        : string.Concat(ProductNames);
}

/// <summary>What a Spend Threshold promotion offers.</summary>
/// <param name="MinimumSpend">What the Order must come to, without tax.</param>
/// <param name="Discount">What it takes off the Order.</param>
public sealed record SpendThresholdTermsDto(string Name, decimal MinimumSpend, decimal Discount) : PromotionTermsDto(Name)
{
    public override string ShapeName => "Spend Threshold";

    /// <summary>Such as "Spend €500.00, get €25.00 off".</summary>
    public override string Text => $"Spend {MinimumSpend:C}, get {Discount:C} off";

    public override string RepeatText => "Once on one Order";

    internal override string DescribeGets(decimal quantity) => "On the whole Order";
}

/// <summary>A promotion that applies to an Order, or that the Order has earned.</summary>
/// <param name="Terms">Null when the signed-in rep may not see one of its products.</param>
/// <param name="Quantity">How much of the reward the Order gets, or how many sets. It is 1 for a Spend Threshold.</param>
/// <param name="Discount">What that takes off the total. Zero for a free reward, which has a line of its own.</param>
public record OrderOfferDto(PromotionTermsDto? Terms, decimal Quantity, decimal Discount)
{
    /// <summary>
    ///     Whether some of a bundle or a mix and match was taken off the Order at its cut-off, or so much that the Order no
    ///     longer reaches its Spend Threshold. Discount is then for what is left.
    /// </summary>
    public bool IsPartial { get; init; }

    /// <summary>What to call the offer.</summary>
    public string Name => Terms?.Name ?? "An offer on a product that is no longer available to you";

    /// <summary>What the Order gets, such as "2 Aftersun free" or "1 set for €18.00". Null without the terms.</summary>
    public string? GetsText =>
        Quantity == 0m ? null
        : IsPartial ? "Its share for what could be supplied"
        : Terms?.DescribeGets(Quantity);
}
