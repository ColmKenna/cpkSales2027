using System.Globalization;

namespace Sales;

/// <summary>What was typed for one branch. Empty is what every branch gets.</summary>
public sealed class BranchEntry
{
    public int BranchId { get; set; }
    public string? Quantity { get; set; }
}

/// <summary>
///     The quantities of one product for the branches of an order, as they were typed: one for every branch, and some
///     branches with their own.
/// </summary>
public sealed class BranchQuantityForm(string? forAll, IReadOnlyCollection<BranchEntry> entries)
{
    /// <summary>What the message about the quantity for every branch is stored under, and the name of its box.</summary>
    public const string AllKey = "AllQuantity";

    /// <summary>What the message about a branch's quantity is stored under.</summary>
    internal static string KeyFor(int branchId) => string.Create(CultureInfo.InvariantCulture, $"branch-{branchId}");

    /// <summary>The quantity for every branch that has no own one, as it was typed.</summary>
    public string? ForAll => forAll;

    /// <summary>What an order has of a product now. It is empty when the product is sold by another unit since.</summary>
    internal static BranchQuantityForm Of(MultiBranchLineDto? line, RepProductDto product) =>
        line is not null && line.Unit == product.Measure.Unit
            ? new BranchQuantityForm(
                Units.Format(line.Quantity),
                [
                    .. line.Adjustments.Select(own => new BranchEntry
                    {
                        BranchId = own.BranchId, Quantity = Units.Format(own.Quantity)
                    })
                ])
            : new BranchQuantityForm(null, []);

    internal string? EntryFor(int branchId) => entries.FirstOrDefault(entry => entry.BranchId == branchId)?.Quantity;

    /// <summary>What was typed, without the branches that get the same as the others. Null when it has no number.</summary>
    internal (decimal ForAll, List<BranchQuantityDto> Adjustments)? Read()
    {
        List<BranchQuantityDto> adjustments = [];
        foreach (BranchEntry entry in entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Quantity)))
        {
            if (Units.Read(entry.Quantity) is not { } quantity)
                return null;
            adjustments.Add(new BranchQuantityDto(entry.BranchId, quantity));
        }

        return ReadQuantity(forAll, 0m) is { } all ? (all, adjustments) : null;
    }

    /// <summary>What <see cref="QuantitySummary.Describe" /> says about the boxes, or null while one doesn't fit.</summary>
    internal string? Summarize(MeasureDto measure, int[] branchIds)
    {
        if (ReadQuantity(forAll, 0m) is not { } all || FindProblem(measure, all) is not null)
            return null;
        decimal?[] each = [.. branchIds.Select(id => ReadQuantity(EntryFor(id), all))];
        return each.Any(quantity => quantity is null || FindProblem(measure, quantity) is not null) ||
            each.All(quantity => quantity == 0m)
            ? null
            : QuantitySummary.Describe(all, measure.Unit, [.. each.Select(quantity => quantity!.Value)]);
    }

    /// <summary>
    ///     What is wrong with the quantities, by the branch that has it, or null for the quantity for every branch.
    /// </summary>
    internal List<(int? BranchId, string Text)> FindProblems(MeasureDto measure, int[] branchIds)
    {
        List<(int?, string)> problems = [];
        decimal? all = ReadQuantity(forAll, 0m);
        if (FindProblem(measure, all) is { } problem)
            problems.Add((null, problem));
        foreach (BranchEntry entry in entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Quantity)))
        {
            if (FindProblem(measure, Units.Read(entry.Quantity)) is { } wrong)
                problems.Add((entry.BranchId, wrong));
        }

        if (problems.Count == 0 && branchIds.All(id => ReadQuantity(EntryFor(id), all!.Value) == 0m))
            problems.Add((null, "Enter a quantity here, or for at least one branch"));
        return problems;
    }

    private static decimal? ReadQuantity(string? text, decimal whenEmpty) =>
        string.IsNullOrWhiteSpace(text) ? whenEmpty : Units.Read(text);

    /// <summary>What is wrong with a quantity. Zero gives a branch none, which any product allows.</summary>
    internal static string? FindProblem(MeasureDto measure, decimal? quantity) =>
        quantity == 0m ? null : measure.FindProblem(quantity);
}
