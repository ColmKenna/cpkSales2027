using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Branches;

/// <summary>
///     What a rep orders at a Master Location for several of its branches, built on this tablet. A Sync makes it their
///     multi-branch order on the website, where they save a Draft Order for each branch.
/// </summary>
public sealed class CapturedBranchOrder : LocationWork
{
    /// <summary>The branches that it is for. A later snapshot can lack one, and then the website leaves it out.</summary>
    public List<ChosenBranch> Branches { get; init; } = [];

    /// <summary>What the rep entered.</summary>
    public List<BranchOrderLine> Lines { get; init; } = [];

    [JsonIgnore] public override string Title => Branches.Count == 0
        ? "Multi-branch order"
        : $"Multi-branch order for {QuantitySummary.Branches(Branches.Count)}";

    [JsonIgnore] public override string Kind => "Multi-branch order";
    [JsonIgnore] public override string Page => $"branch-orders/{Id}";

    [JsonIgnore]
    internal override string WebsitePage => $"rep/locations/{LocationId}/multi-branch-order?step=products";

    [JsonIgnore] internal int[] BranchIds => [.. Branches.Select(branch => branch.Id)];

    internal BranchOrderLine? Find(Guid productId) => Lines.Find(line => line.ProductId == productId);

    /// <summary>
    ///     Chooses the branches. One that is added gets what every branch gets, and one that is taken off loses the
    ///     quantities of its own, as on the website.
    /// </summary>
    internal void Choose(IEnumerable<ChosenBranch> branches)
    {
        ChosenBranch[] chosen = [.. branches];
        Branches.Clear();
        Branches.AddRange(chosen);
        foreach (BranchOrderLine line in Lines)
            line.Own.RemoveAll(own => chosen.All(branch => branch.Id != own.BranchId));
    }

    /// <summary>What each branch gets, without the lines whose quantities can't be read.</summary>
    /// <param name="branches">The chain as the snapshot has it, for the closures of its branches, or null.</param>
    internal BranchOrder Split(DateOnly today, ChainBranchDto[]? branches) => new BranchSplit(
        today,
        [
            .. Branches.Select(chosen => Array.Find(branches ?? [], branch => branch.Id == chosen.Id) ??
                new ChainBranchDto(chosen.Id, chosen.Name, chosen.Town, null, null, false, false))
        ],
        BranchIds,
        [.. Lines.Select(line => line.Read()).OfType<MultiBranchLineDto>()]);

    internal override (string Path, JsonContent Content) ToRequest() => (
        $"locations/{LocationId}/captured-branch-orders",
        JsonContent.Create(
            new BranchOrderUpload(
                Id,
                new Capture(SnapshotId, SavedAt!.Value),
                BranchIds,
                [
                    .. Lines.Select(line => line.Read()!).Select(line =>
                        new BranchLineUpload(line.ProductId, line.Quantity, line.Unit, line.Adjustments))
                ]),
            TabletJson.Default.BranchOrderUpload));

    private sealed record BranchSplit(
        DateOnly Today, ChainBranchDto[] Branches, int[] ChosenIds, MultiBranchLineDto[] Lines)
        : BranchOrder(Today, Branches, ChosenIds, Lines);
}

/// <summary>A branch that a multi-branch order is for, as it was called when the rep chose it.</summary>
public sealed record ChosenBranch(int Id, string Name, string Town)
{
    internal static ChosenBranch Of(ChainBranchDto branch) => new(branch.Id, branch.Name, branch.Town);
}

/// <summary>A product on a multi-branch order, with the quantities as the rep types them.</summary>
public sealed class BranchOrderLine
{
    public required Guid ProductId { get; init; }
    public required string Name { get; init; }
    public required string Sku { get; init; }
    public required string Unit { get; set; }

    /// <summary>What is in the box for every branch.</summary>
    public string? ForAll { get; set; }

    /// <summary>What was typed for branches that get something else. Empty is what every branch gets.</summary>
    public List<BranchEntry> Own { get; init; } = [];

    [JsonIgnore] internal BranchQuantityForm Form => new(ForAll, Own);

    internal static BranchOrderLine Of(SnapshotProduct product) => new()
    {
        ProductId = product.Id,
        Name = product.Name,
        Sku = product.Sku,
        Unit = product.Unit,
        ForAll = Units.Format(product.Minimum)
    };

    internal void SetOwn(int branchId, string? quantity)
    {
        if (Own.Find(entry => entry.BranchId == branchId) is { } known)
            known.Quantity = quantity;
        else
            Own.Add(new BranchEntry { BranchId = branchId, Quantity = quantity });
    }

    /// <summary>Forgets the quantities when the product is sold by another unit since they were typed.</summary>
    internal void Follow(SnapshotProduct product)
    {
        if (product.Unit == Unit)
            return;

        (Unit, ForAll) = (product.Unit, null);
        Own.Clear();
    }

    /// <summary>What is typed as numbers, or null when it isn't any.</summary>
    internal MultiBranchLineDto? Read() => Form.Read() is var (forAll, own)
        ? new MultiBranchLineDto(ProductId, null, forAll, Unit, [.. own], false)
        : null;
}

/// <summary>A multi-branch order as the server takes it.</summary>
internal sealed record BranchOrderUpload(Guid SubmissionId, Capture Captured, int[] BranchIds, BranchLineUpload[] Lines);

/// <param name="Quantity">What every branch gets that is not in Adjustments.</param>
internal sealed record BranchLineUpload(Guid ProductId, decimal Quantity, string Unit, BranchQuantityDto[] Adjustments);
