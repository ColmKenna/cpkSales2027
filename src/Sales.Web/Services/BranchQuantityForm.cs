using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Sales.Web.Services;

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

    /// <summary>Adds what is wrong with the quantities. Returns false when nothing is.</summary>
    internal bool AddProblems(ModelStateDictionary state, MeasureDto measure, int[] branchIds)
    {
        if (FindProblem(measure, ReadQuantity(forAll, 0m)) is { } problem)
            state.AddModelError(AllKey, problem);
        foreach (BranchEntry entry in entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Quantity)))
        {
            if (FindProblem(measure, Units.Read(entry.Quantity)) is { } wrong)
                state.AddModelError(KeyFor(entry.BranchId), wrong);
        }

        decimal? all = ReadQuantity(forAll, 0m);
        if (state.IsValid && branchIds.All(id => ReadQuantity(EntryFor(id), all!.Value) == 0m))
            state.AddModelError(AllKey, "Enter a quantity here, or for at least one branch");
        return !state.IsValid;
    }

    /// <summary>Puts what <see cref="AddProblems" /> found into one text for a row of the grid, by column.</summary>
    internal static string DescribeProblems(ModelStateDictionary state, IEnumerable<ChainBranchDto> branches) =>
        $"Not saved. {string.Join(" ", branches.Select(branch => (Key: KeyFor(branch.Id), branch.Name))
            .Prepend((Key: AllKey, Name: "All"))
            .Where(column => state[column.Key] is { Errors.Count: > 0 })
            .Select(column => $"{column.Name}: {state[column.Key]!.Errors[0].ErrorMessage}."))}";

    private static decimal? ReadQuantity(string? text, decimal whenEmpty) =>
        string.IsNullOrWhiteSpace(text) ? whenEmpty : Units.Read(text);

    /// <summary>What is wrong with a quantity. Zero gives a branch none, which any product allows.</summary>
    internal static string? FindProblem(MeasureDto measure, decimal? quantity) =>
        quantity == 0m ? null : measure.FindProblem(quantity);
}

/// <summary>What the page shows to enter the quantities of one product for every branch, and for some their own.</summary>
/// <param name="SaveUrl">Where the form is sent.</param>
/// <param name="CancelUrl">Where to go without saving.</param>
public sealed record BranchQuantityView(
    BranchOrder Order, RepProductDto Product, BranchQuantityForm Form, string SaveUrl, string CancelUrl);

/// <summary>Products in the grid under one heading.</summary>
/// <param name="Note">What to add to the heading, or null.</param>
/// <param name="IdPrefix">Starts the id of each row. Its place in the list ends it.</param>
/// <param name="FirstUrl">Where "First page" goes, or null when already on the first page.</param>
/// <param name="NextUrl">Where "Next page" goes, or null when these are all.</param>
public sealed record BranchGridSection(
    string Name, string? Note, RepProductDto[] Products, string IdPrefix, string? FirstUrl, string? NextUrl);

/// <summary>The grid of products and branches. What is on the order comes first, and is left out of the sections.</summary>
/// <param name="SaveUrl">Where the script sends each row that changed.</param>
/// <param name="ChangeUrl">The page to enter the quantities of one product, for a line that needs new ones.</param>
/// <param name="EmptyText">What to say when there is nothing to show.</param>
public sealed record BranchGridView(
    BranchOrder Order,
    BranchGridSection[] Sections,
    string SaveUrl,
    Func<Guid, string> ChangeUrl,
    string EmptyText)
{
    public bool IsEmpty => Order.Lines.Length == 0 && Sections.All(section => section.Products.Length == 0);
}
