using System.Globalization;

namespace Sales;

/// <summary>A branch that is not closed for good.</summary>
/// <param name="Closure">Its temporary closure that has not ended, which can be still to come.</param>
/// <param name="RepName">Who owns it, or null when nobody does.</param>
/// <param name="IsReaders">Whether the signed-in rep owns it.</param>
/// <param name="CanOpen">Whether the signed-in rep may work there, and not only see it listed.</param>
public sealed record ChainBranchDto(
    int Id, string Name, string Town, ClosedDaysDto? Closure, string? RepName, bool IsReaders, bool CanOpen)
{
    public string RepText => IsReaders ? "Your Location" : RepName is null ? "No rep yet" : $"Rep: {RepName}";

    /// <summary>Such as "Temporarily closed until 14 Oct 2026", or null when no closure is recorded.</summary>
    public string? DescribeClosure(DateOnly today) => Closure is null ? null
        : Closure.StartsOn <= today ? $"Temporarily closed until {Closure.EndsOn.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}"
        : Closure.Describe(today);

    /// <summary>Such as "2 branches that are closed for good are not listed.", or null when there are none.</summary>
    internal static string? DescribeClosed(int count) => count switch
    {
        0 => null,
        1 => "1 branch that is closed for good is not listed.",
        _ => $"{count} branches that are closed for good are not listed."
    };
}

/// <summary>What one branch gets of a product. Zero is none.</summary>
public sealed record BranchQuantityDto(int BranchId, decimal Quantity);

/// <summary>A product that is ordered for several branches.</summary>
/// <param name="Product">Null when the signed-in rep or customer may no longer see it.</param>
/// <param name="Quantity">What every branch gets that is not in Adjustments. It can be zero.</param>
/// <param name="Unit">What the quantities are in.</param>
/// <param name="Adjustments">The chosen branches that have a quantity of their own.</param>
/// <param name="NeedsNewQuantity">Whether how the product is sold changed, so that the quantities don't fit.</param>
public sealed record MultiBranchLineDto(
    Guid ProductId,
    RepProductDto? Product,
    decimal Quantity,
    string Unit,
    BranchQuantityDto[] Adjustments,
    bool NeedsNewQuantity)
{
    public string Name => Product?.Name ?? "Unavailable product";

    /// <summary>What the rep has to do before the line can be ordered, or null when it is fine.</summary>
    public string? Problem =>
        Product is null ? "No longer available to you. Remove it."
        : !Product.IsOrderable ? "It can't be ordered now. Remove it, or keep it in case it comes back."
        : NeedsNewQuantity ? $"Now sold {(Product.Measure.IsEach ? "as Each, " : null)}{Product.Measure.RuleText}. Choose Change to enter the quantities again."
        : null;

    public decimal QuantityFor(int branchId) =>
        Array.Find(Adjustments, adjustment => adjustment.BranchId == branchId)?.Quantity ?? Quantity;
}

/// <summary>What every page needs of an order for several branches, whether a rep or a customer builds it.</summary>
/// <param name="Branches">Every branch that it can be for.</param>
/// <param name="ChosenIds">The branches that it is for.</param>
public abstract record BranchOrder(DateOnly Today, ChainBranchDto[] Branches, int[] ChosenIds, MultiBranchLineDto[] Lines)
{
    public ChainBranchDto[] ChosenBranches => [.. Branches.Where(branch => ChosenIds.Contains(branch.Id))];

    /// <summary>The line of a product, or null when it is not on the order.</summary>
    public MultiBranchLineDto? Find(Guid productId) => Array.Find(Lines, line => line.ProductId == productId);

    /// <summary>Such as "24 × 9 branches, 1 adjusted".</summary>
    public string Summarize(MultiBranchLineDto line) =>
        QuantitySummary.Describe(line.Quantity, line.Unit, [.. ChosenIds.Select(line.QuantityFor)]);

    /// <summary>What all the branches get together, such as "3 products, 690 units".</summary>
    public string TotalText => $"{(Lines.Length == 1 ? "1 product" : $"{Lines.Length} products")}, " +
        QuantitySummary.AddUp(Lines.SelectMany(line => ChosenIds.Select(id => (line.QuantityFor(id), line.Unit))));

    /// <summary>What one branch gets, by product, without those that it gets none of.</summary>
    public (MultiBranchLineDto Line, decimal Quantity)[] SplitFor(int branchId) =>
        [.. Lines.Select(line => (line, line.QuantityFor(branchId))).Where(part => part.Item2 > 0m)];

    /// <summary>How many branches get anything, which is how many Orders the split makes.</summary>
    public int SplitCount => ChosenIds.Count(id => SplitFor(id).Length > 0);

    /// <summary>Such as "6 lines, 138 units", or "No order".</summary>
    public string DescribeSplit(int branchId) => SplitFor(branchId) switch
    {
        [] => "No order",
        var parts => $"{(parts.Length == 1 ? "1 line" : $"{parts.Length} lines")}, " +
            QuantitySummary.AddUp(parts.Select(part => (part.Quantity, part.Line.Unit)))
    };
}

/// <summary>How the pages put the quantities of several branches in words. multi-branch-order.js says the same.</summary>
internal static class QuantitySummary
{
    /// <summary>
    ///     Such as "24 × 9 branches, 1 adjusted". A branch counts as adjusted when it gets something else than the others.
    /// </summary>
    /// <param name="forAll">What every branch gets that was not adjusted.</param>
    /// <param name="quantities">What each branch gets.</param>
    public static string Describe(decimal forAll, string unit, IReadOnlyCollection<decimal> quantities)
    {
        int same = quantities.Count(quantity => quantity == forAll);
        int others = quantities.Count - same;
        if (forAll == 0m)
            return others == 0 ? "None for any branch" : $"Only for {Branches(others)}";
        string shared = $"{Units.Describe(forAll, unit)} × {Branches(same)}";
        return others == 0 ? shared
            : same == 0 ? $"{Branches(others)}, {(others == 1 ? "adjusted" : "all adjusted")}"
            : $"{shared}, {others} adjusted";
    }

    /// <summary>Such as "138 units", or "138 units and 2.5 kg" when some are sold by measure.</summary>
    public static string AddUp(IEnumerable<(decimal Quantity, string Unit)> parts)
    {
        string[] sums =
        [
            .. parts.GroupBy(part => part.Unit)
                .Select(group => (Unit: group.Key, Sum: group.Sum(part => part.Quantity)))
                .Where(total => total.Sum > 0m)
                .OrderBy(total => Array.FindIndex(Units.All, unit => unit.Unit == total.Unit))
                .Select(total => total.Unit != Units.Each ? Units.Describe(total.Sum, total.Unit)
                    : total.Sum == 1m ? "1 unit"
                    : $"{Units.Format(total.Sum)} units")
        ];
        return sums.Length == 0 ? "0 units" : string.Join(" and ", sums);
    }

    public static string Branches(int count) => count == 1 ? "1 branch" : $"{count} branches";
}
