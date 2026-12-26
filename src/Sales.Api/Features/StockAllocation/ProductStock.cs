using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

/// <summary>
///     Head Office's recorded warehouse stock figure for a product, in the product's Unit of Measure. Products without
///     a row are not tracked for shortfall unless they are oversold in Run-out.
/// </summary>
internal sealed class ProductStock
{
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    public decimal OnHand { get; set; }

    public required DateTimeOffset UpdatedAtUtc { get; set; }

    public required string UpdatedById { get; set; }

    public int Revision { get; set; }
}

/// <summary>
///     A dated incoming warehouse delivery recorded by Head Office, in the product's Unit of Measure. Soft-removed via
///     <see cref="RemovedAtUtc" /> so future allocation references stay intact.
/// </summary>
internal sealed class IncomingStock
{
    public int Id { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    public required decimal Quantity { get; set; }
    public required DateOnly ExpectedOn { get; set; }
    public string? Note { get; set; }

    public required DateTimeOffset RecordedAtUtc { get; set; }
    public required string RecordedById { get; set; }
    public DateTimeOffset? RemovedAtUtc { get; set; }
}

/// <summary>
///     A batch or single-order Partial Release confirmed by Head Office (H-11), queuing allocated stock to the warehouse.
/// </summary>
internal sealed class AllocationRelease
{
    public int Id { get; init; }
    public required Guid SubmissionId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
    public required UnitOfMeasure Unit { get; init; }
    public required DateTimeOffset ReleasedAtUtc { get; init; }
    public required string ReleasedById { get; init; }
    public ICollection<AllocationReleaseLine> Lines { get; init; } = [];
}

/// <summary>
///     One Waiting Order's share in an <see cref="AllocationRelease" />. A batch release writes 0 for orders that were
///     passed over so Head Office sees them flagged on subsequent runs.
/// </summary>
internal sealed class AllocationReleaseLine
{
    public int ReleaseId { get; init; }
    public required int OrderId { get; init; }
    public LocationOrder Order { get; init; } = null!;
    public required decimal ReleasedQuantity { get; init; }
}

/// <summary>
///     One shared unreleased Draft Allocation per product persisted across Head Office sessions (SA-005).
/// </summary>
internal sealed class AllocationDraft
{
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
    public required DateTimeOffset SavedAtUtc { get; set; }
    public required string SavedById { get; set; }
    public int Revision { get; set; }
    public ICollection<AllocationDraftLine> Lines { get; init; } = [];
    public ICollection<AllocationDraftIncoming> IncludedIncoming { get; init; } = [];
}

internal sealed class AllocationDraftLine
{
    public Guid ProductId { get; init; }
    public required int OrderId { get; init; }
    public LocationOrder Order { get; init; } = null!;
    public required decimal AllocatedQuantity { get; set; }
}

internal sealed class AllocationDraftIncoming
{
    public Guid ProductId { get; init; }
    public required int IncomingStockId { get; init; }
    public IncomingStock IncomingStock { get; init; } = null!;
}
