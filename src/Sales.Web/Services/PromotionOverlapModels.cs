namespace Sales.Web.Services;

/// <summary>What came of adding a promotion.</summary>
/// <param name="Id">Null when it was not added, because Head Office has to see what beats it first.</param>
/// <param name="Overlaps">The promotions that beat it. Empty once it is added.</param>
public sealed record AddedPromotionDto(int? Id, PromotionOverlapDto[] Overlaps);

/// <summary>A live or scheduled promotion that beats a new one, with an Order that shows it.</summary>
/// <param name="Order">
///     The smallest Order that earns the new promotion and gets the other one instead. Empty for a Spend Threshold.
/// </param>
/// <param name="Spend">What that Order comes to for a Spend Threshold, and otherwise null.</param>
/// <param name="Saving">What the other promotion saves on that Order at Base Prices.</param>
/// <param name="AddedSaving">What the new one would save on it. It is never more than <paramref name="Saving" />.</param>
/// <param name="Others">How many other products earn the new promotion by themselves.</param>
/// <param name="OthersBeaten">For how many of those the other promotion wins too.</param>
public sealed record PromotionOverlapDto(
    PromotionDto Promotion,
    OrderedProductDto[] Order,
    decimal? Spend,
    decimal Saving,
    decimal AddedSaving,
    int Others,
    int OthersBeaten)
{
    /// <summary>
    ///     Such as "On an Order for 10 SPF30, “Summer” saves €24.00 and this promotion saves €16.00, so the Customer gets
    ///     “Summer”."
    /// </summary>
    public string Text => Saving == AddedSaving
        ? $"On {OrderText}, both save {Saving:C}. The Customer gets {Name}, because it was created first."
        : $"On {OrderText}, {Name} saves {Saving:C} and this promotion saves {AddedSaving:C}, so the Customer gets {Name}.";

    /// <summary>Such as "It also wins for 3 of the 11 other products in this promotion." Null when it does not.</summary>
    public string? OthersText => OthersBeaten switch
    {
        0 => null,
        1 when Others == 1 => "It also wins for the other product in this promotion.",
        _ when OthersBeaten == Others => $"It also wins for each of the {Others} other products in this promotion.",
        _ => $"It also wins for {OthersBeaten} of the {Others} other products in this promotion."
    };

    private string Name => $"“{Promotion.Terms.Name}”";

    private string OrderText => Spend is { } spend
        ? $"an Order that comes to {spend:C}"
        : $"an Order for {string.Join(" and ", Order.Select(product => $"{Units.Describe(product.Quantity, product.Unit)} {product.Name}"))}";
}

public sealed record OrderedProductDto(string Name, decimal Quantity, string Unit);
