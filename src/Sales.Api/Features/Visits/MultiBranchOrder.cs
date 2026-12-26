using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     What a rep builds at a Master Location to order for several of its branches at once. It is not an order: saving it
///     makes one draft <see cref="LocationOrder" /> for each branch and deletes it. A rep has at most one for each chain.
/// </summary>
internal sealed class MultiBranchOrder
{
    public int Id { get; init; }
    public required int MasterLocationId { get; init; }
    public Location MasterLocation { get; init; } = null!;
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>Goes up with every change, so that two requests that change it at once cannot both save.</summary>
    public int Revision { get; set; }

    public ICollection<MultiBranchOrderBranch> Branches { get; init; } = [];
    public ICollection<MultiBranchOrderLine> Lines { get; init; } = [];
}

/// <summary>A branch that a <see cref="MultiBranchOrder" /> is for. It can have closed for good or left the chain since.</summary>
internal sealed class MultiBranchOrderBranch
{
    public int OrderId { get; init; }
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;
}

/// <summary>One product on a <see cref="MultiBranchOrder" />.</summary>
internal sealed class MultiBranchOrderLine
{
    public int OrderId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    /// <summary>What every branch gets unless it has an adjustment. It is zero when only the adjusted ones get any.</summary>
    public required decimal Quantity { get; set; }

    /// <summary>What the quantities are in: the product's unit when the rep entered them.</summary>
    public required UnitOfMeasure Unit { get; set; }

    /// <summary>
    ///     The branches that the rep gave a quantity of their own. They keep it when <see cref="Quantity" /> changes, even
    ///     if the two are the same for a while.
    /// </summary>
    public ICollection<MultiBranchOrderAdjustment> Adjustments { get; init; } = [];
}

/// <summary>What one branch gets of a product instead of what the others get. Zero leaves the branch out.</summary>
internal sealed class MultiBranchOrderAdjustment
{
    public int OrderId { get; init; }
    public Guid ProductId { get; init; }
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;
    public required decimal Quantity { get; set; }
}
