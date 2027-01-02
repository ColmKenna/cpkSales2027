using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.StockAllocation;
using Sales.Api.Features.Targets;

namespace Sales.Api.Features.Visits;

/// <summary>A submitted order in Head Office's list. The time is in the reps' local time.</summary>
internal sealed record HeadOfficeOrder(
    int Id,
    string Customer,
    string Location,
    string Town,
    string RepName,
    DateTimeOffset SubmittedAt,
    DespatchProgress Despatched)
{
    /// <summary>Whether the location is a prospect's, which accepting the order makes a customer's.</summary>
    public bool IsProspect { get; init; }
    public string? LargeAnnotation { get; init; }

    /// <summary>Current revision of the order, sent back on Hold/Release/Reject requests.</summary>
    public int Revision { get; init; }

    public DateTimeOffset? HeldAt { get; init; }
    public string? HoldNote { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }
    public string? RejectionReason { get; init; }
}

/// <summary>The Held Orders queue (H-06), ordered oldest hold first.</summary>
internal sealed record HeldOrderQueue(int Count, IReadOnlyList<HeadOfficeOrder> Items);

/// <summary>What a rep wrote down about a location before it was a customer's, besides its address.</summary>
/// <param name="CustomerSince">The day in Ireland on which it became a customer, or null while it is a prospect.</param>
/// <param name="IsFirstOrder">Whether accepting this order made it one.</param>
internal sealed record OrderProspect(
    string? MainContact, string? LocationType, DateOnly? CustomerSince, bool IsFirstOrder);

/// <summary>One page of orders. Next is the id of the last order shown, or null on the last page.</summary>
internal sealed record HeadOfficeOrderList(IReadOnlyList<HeadOfficeOrder> Items, int? Next);

/// <summary>A line that was taken off an order at its cut-off, in the unit that it was ordered in.</summary>
internal sealed record NotSuppliedOrderLine(
    Guid ProductId, SavedProduct Product, decimal Quantity, UnitOfMeasure Unit, NotSuppliedReason Reason)
{
    /// <summary>Whether it was free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it was the free reward of an offer.</summary>
    public bool IsReward { get; init; }
}

/// <summary>A product on an order that Head Office currently watches.</summary>
internal sealed record WatchedOrderProduct(Guid ProductId, string Sku, string Name, string? Note);

/// <summary>A product on a pending order that is currently unavailable and will be removed at the cut-off.</summary>
internal sealed record UnavailableOrderProduct(Guid ProductId, string Sku, string Name, NotSuppliedReason Reason);

/// <summary>A run-out product on an order whose total ordered quantity exceeds what Head Office set for run-out.</summary>
internal sealed record OversoldOrderProduct(
    Guid ProductId, string Sku, string Name, decimal OversoldBy, UnitOfMeasure Unit);

/// <summary>Unshipped quantity of a product released to the warehouse via Stock Allocation.</summary>
internal sealed record ReleasedOrderProduct(
    Guid ProductId, string Sku, string Name, decimal ReleasedQuantity, UnitOfMeasure Unit);

/// <summary>
///     A submitted order as Head Office sees it. Only a despatch can be recorded on it, which says which Revision it
///     is for. The times are in the reps' local time. CutOffAt is when a pending order is accepted, and null for any
///     other. OrderedBy is the Master Location that ordered it for this branch, or null. DespatchWindow is null when there is nothing to despatch.
/// </summary>
internal sealed record HeadOfficeOrderDetails(
    int Id,
    int Revision,
    CustomerSummary Customer,
    LocationSummary Location,
    LocationOrderState State,
    DespatchProgress Despatched,
    string RepName,
    string? OrderedBy,
    DateTimeOffset TakenAt,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? CutOffAt,
    DespatchWindow? DespatchWindow,
    IReadOnlyList<SavedOrderLine> Lines,
    IReadOnlyList<NotSuppliedOrderLine> NotSupplied,
    IReadOnlyList<SavedOffer> Offers)
{
    /// <summary>The location's street address now, if known. Until conversion the prospect holds it.</summary>
    public string? Address { get; init; }

    /// <summary>Null for a location that never was a prospect's.</summary>
    public OrderProspect? Prospect { get; init; }

    /// <summary>Whether the rep flagged this order for Head Office attention.</summary>
    public bool IsFlagged { get; init; }
    public string? LargeAnnotation { get; init; }

    /// <summary>Optional note written by the rep when flagging this order for Head Office.</summary>
    public string? FlagNote { get; init; }

    /// <summary>Whether this non-prospect location has no prior accepted orders.</summary>
    public bool IsNewLocation { get; init; }

    /// <summary>Products on this order that Head Office currently watches, deduplicated by product.</summary>
    public IReadOnlyList<WatchedOrderProduct> WatchedProducts { get; init; } = [];

    /// <summary>Products on a pending order that are unavailable and will be removed at cut-off.</summary>
    public IReadOnlyList<UnavailableOrderProduct> UnavailableLines { get; init; } = [];

    /// <summary>Run-out products on this order whose total ordered quantity exceeds the run-out quantity.</summary>
    public IReadOnlyList<OversoldOrderProduct> OversoldProducts { get; init; } = [];

    /// <summary>Products on this order whose demand exceeds available stock.</summary>
    public IReadOnlyList<StockShortfallProduct> StockShortfalls { get; init; } = [];

    /// <summary>Unshipped quantities released to the warehouse via Stock Allocation.</summary>
    public IReadOnlyList<ReleasedOrderProduct> WarehouseReleases { get; init; } = [];

    public DateTimeOffset? HeldAt { get; init; }
    public string? HoldNote { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }
    public string? RejectionReason { get; init; }
}

/// <summary>
///     Reads submitted orders for Head Office, which sees every location and product. A draft is still the rep's own,
///     so it is never found.
/// </summary>
internal sealed class HeadOfficeOrderStore(OrderingDbContext db, OrderCutOff cutOff, BusinessCalendar calendar,
    LargeBaselineStore? baselineStore = null)
{
    private readonly LargeBaselineStore _baselines = baselineStore ?? new LargeBaselineStore(db);
    private const decimal LargeThreshold = 3m;

    internal static string? DescribeLarge(LargeBaseline? baseline)
    {
        if (baseline == null || baseline.Multiple <= LargeThreshold)
            return null;

        string scope = baseline.Source == BaselineSource.Range ? "Large (matching Range lines)" : "Large";
        return FormattableString.Invariant($"{scope}: {baseline.Multiple:0.0}× expected pace for {baseline.Month:MMMM}.");
    }

    private const int PageLimit = CursorPagination.DefaultPageLimit;

    /// <summary>
    ///     Lists the orders in a state: oldest hold first for Held, and last submitted first for the others. Returns null
    ///     when the order to continue after does not exist.
    /// </summary>
    public async Task<HeadOfficeOrderList?> ListAsync(
        LocationOrderState state, int? after, CancellationToken cancellationToken = default)
    {
        IQueryable<LocationOrder>? orders = await ApplyCursorAsync(
            Submitted().Where(order => order.State == state), state, after, cancellationToken);
        if (orders is null)
            return null;

        var rows = await orders
            .Take(PageLimit + 1)
            .Select(order => new
            {
                order.Id,
                order.Revision,
                Customer = order.Location.Customer.Name,
                Location = order.Location.Name,
                Town = order.Location.Town.Name,
                RepName = order.Rep != null ? order.Rep.Name : order.CustomerContact!.Name + " (online)",
                order.SubmittedAtUtc,
                order.Despatched,
                order.Location.Customer.IsProspect,
                order.HeldAtUtc,
                order.HoldNote,
                order.RejectedAtUtc,
                order.RejectionReason
            })
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Id : null;
        var baselines = await _baselines.ReadAsync([.. rows.Select(row => row.Id)], cancellationToken);
        return new HeadOfficeOrderList(
            rows.ConvertAll(row => new HeadOfficeOrder(
                row.Id,
                row.Customer,
                row.Location,
                row.Town,
                row.RepName,
                BusinessCalendar.ToLocal(row.SubmittedAtUtc!.Value),
                row.Despatched)
            {
                LargeAnnotation = DescribeLarge(baselines.GetValueOrDefault(row.Id)),
                IsProspect = row.IsProspect,
                Revision = row.Revision,
                HeldAt = ToLocalOrNull(row.HeldAtUtc),
                HoldNote = row.HoldNote,
                RejectedAt = ToLocalOrNull(row.RejectedAtUtc),
                RejectionReason = row.RejectionReason
            }),
            next);
    }

    /// <summary>Returns the count of held orders and the oldest 50 of them, oldest hold first.</summary>
    public async Task<HeldOrderQueue> ListHeldQueueAsync(CancellationToken cancellationToken = default)
    {
        int count = await Submitted().CountAsync(order => order.State == LocationOrderState.Held, cancellationToken);
        HeadOfficeOrderList? list = await ListAsync(LocationOrderState.Held, after: null, cancellationToken);
        return new HeldOrderQueue(count, list?.Items ?? []);
    }

    /// <summary>Reads an order, or returns null when there is none or it is a draft.</summary>
    public async Task<HeadOfficeOrderDetails?> FindAsync(int orderId, CancellationToken cancellationToken = default)
    {
        OrderSnapshot? order = await ReadOrderSnapshotAsync(orderId, cancellationToken);
        if (order is null)
            return null;

        // The order was read first, so a despatch recorded since then makes its revision out of date.
        ILookup<Guid, LineDespatch> despatches = await DespatchStore.ReadAsync(db, orderId, cancellationToken);
        List<LocationOrderOffer> offers = await SavedOffer.ReadAsync(db, orderId, cancellationToken);
        bool isNewLocation = await IsNewLocationAsync(order, orderId, cancellationToken);
        IReadOnlyList<UnavailableOrderProduct> unavailableLines = await ReadUnavailableLinesAsync(order, cancellationToken);
        IReadOnlyList<OversoldOrderProduct> oversoldProducts = await ReadOversoldProductsAsync(order, cancellationToken);
        IReadOnlyList<StockShortfallProduct> stockShortfalls =
            await ReadStockShortfallsAsync(order, orderId, despatches, cancellationToken);
        IReadOnlyList<ReleasedOrderProduct> warehouseReleases =
            await ReadWarehouseReleasesAsync(order, orderId, despatches, cancellationToken);
        Dictionary<int, LargeBaseline> baselines = await _baselines.ReadAsync([orderId], cancellationToken);

        return BuildOrderDetails(
            orderId,
            order,
            new OrderEnrichments(
                despatches,
                offers,
                isNewLocation,
                unavailableLines,
                oversoldProducts,
                stockShortfalls,
                warehouseReleases,
                DescribeLarge(baselines.GetValueOrDefault(orderId))));
    }

    private Task<IQueryable<LocationOrder>?> ApplyCursorAsync(
        IQueryable<LocationOrder> orders, LocationOrderState state, int? after, CancellationToken cancellationToken) =>
        state == LocationOrderState.Held
            ? ApplyHeldCursorAsync(orders, after, cancellationToken)
            : ApplySubmittedCursorAsync(orders, after, cancellationToken);

    private async Task<IQueryable<LocationOrder>?> ApplyHeldCursorAsync(
        IQueryable<LocationOrder> orders, int? after, CancellationToken cancellationToken)
    {
        if (after is not null)
        {
            DateTimeOffset? lastHeld = await Submitted()
                .Where(order => order.Id == after)
                .Select(order => order.HeldAtUtc)
                .SingleOrDefaultAsync(cancellationToken);
            if (lastHeld is null)
                return null;

            orders = orders.Where(order =>
                order.HeldAtUtc > lastHeld || (order.HeldAtUtc == lastHeld && order.Id > after));
        }

        return orders.OrderBy(order => order.HeldAtUtc).ThenBy(order => order.Id);
    }

    private async Task<IQueryable<LocationOrder>?> ApplySubmittedCursorAsync(
        IQueryable<LocationOrder> orders, int? after, CancellationToken cancellationToken)
    {
        if (after is not null)
        {
            // The order can have changed state since the last page, and still marks the place.
            DateTimeOffset? last = await Submitted()
                .Where(order => order.Id == after)
                .Select(order => order.SubmittedAtUtc)
                .SingleOrDefaultAsync(cancellationToken);
            if (last is null)
                return null;

            orders = orders.Where(order =>
                order.SubmittedAtUtc < last || (order.SubmittedAtUtc == last && order.Id < after));
        }

        return orders.OrderByDescending(order => order.SubmittedAtUtc).ThenByDescending(order => order.Id);
    }

    private Task<OrderSnapshot?> ReadOrderSnapshotAsync(int orderId, CancellationToken cancellationToken) =>
        Submitted()
            .Where(o => o.Id == orderId)
            .Select(o => new OrderSnapshot
            {
                Revision = o.Revision,
                State = o.State,
                Despatched = o.Despatched,
                IsFlagged = o.IsFlagged,
                FlagNote = o.FlagNote,
                IsProspectCustomer = o.Location.Customer.IsProspect,
                Customer = new CustomerSummary(o.Location.CustomerId, o.Location.Customer.Name),
                Location = new LocationSummary(
                    o.LocationId,
                    o.Location.Name,
                    new TownSummary(
                        o.Location.TownId,
                        o.Location.Town.Name,
                        o.Location.Town.County.Name,
                        o.Location.Town.County.Region.Name),
                    o.Location.PermanentClosures.Any(c => c.ReopenedAtUtc == null)),
                RepName = o.Rep != null ? o.Rep.Name : o.CustomerContact!.Name + " (online)",
                OrderedBy = o.OrderedBy == null ? null : o.OrderedBy.Name + ", " + o.OrderedBy.Town.Name,
                CapturedAtUtc = o.CapturedAtUtc,
                SubmittedAtUtc = o.SubmittedAtUtc,
                AcceptedAtUtc = o.AcceptedAtUtc,
                HeldAtUtc = o.HeldAtUtc,
                HoldNote = o.HoldNote,
                RejectedAtUtc = o.RejectedAtUtc,
                RejectionReason = o.RejectionReason,
                Address = o.Location.Customer.IsProspect
                    ? db.Prospects.Where(p => p.LocationId == o.LocationId).Select(p => p.Address).FirstOrDefault()
                    : o.Location.Address,
                Prospect = db.Prospects.Where(p => p.LocationId == o.LocationId)
                    .Select(p => new ProspectSnapshot
                    {
                        MainContact = p.MainContact,
                        LocationType = p.LocationType!.Name,
                        ConvertedAtUtc = p.ConvertedAtUtc,
                        ConvertedByOrderId = p.ConvertedByOrderId
                    })
                    .FirstOrDefault(),
                Lines = o.Lines
                    .Select(line => new OrderLineSnapshot
                    {
                        Ordered = new OrderedLine(
                            line.ProductId,
                            line.IsFree,
                            line.Quantity,
                            line.Unit,
                            line.UnitPrice,
                            line.PriceBeforeOverride,
                            line.OverrideReason) { IsReward = line.IsReward },
                        Sku = line.Product.Sku,
                        Name = line.Product.Name,
                        IsWatched = line.Product.IsWatched,
                        WatchedNote = line.Product.WatchedNote,
                        MarkedAs = line.Product.MarkedAs,
                        ProductUnit = line.Product.Unit,
                        QuantityBeforeRunOut = line.QuantityBeforeRunOut
                    })
                    .ToList(),
                NotSupplied = o.NotSuppliedLines
                    .Select(line => new NotSuppliedOrderLine(
                        line.ProductId,
                        new SavedProduct(line.Product.Sku, line.Product.Name),
                        line.Quantity,
                        line.Unit,
                        line.Reason) { IsFree = line.IsFree, IsReward = line.IsReward })
                    .ToList()
            })
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<bool> IsNewLocationAsync(
        OrderSnapshot order, int orderId, CancellationToken cancellationToken) =>
        !order.IsProspectCustomer &&
        order.Prospect?.ConvertedByOrderId != orderId &&
        !await db.LocationOrders.AnyAsync(
            other => other.LocationId == order.Location.Id &&
                other.State == LocationOrderState.Accepted &&
                other.Id != orderId &&
                (order.AcceptedAtUtc == null ||
                 other.AcceptedAtUtc < order.AcceptedAtUtc ||
                 (other.AcceptedAtUtc == order.AcceptedAtUtc && other.Id < orderId)),
            cancellationToken);

    private async Task<IReadOnlyList<UnavailableOrderProduct>> ReadUnavailableLinesAsync(
        OrderSnapshot order, CancellationToken cancellationToken)
    {
        if (order.State is not (LocationOrderState.Pending or LocationOrderState.Held) || order.Lines.Count == 0)
            return [];

        Guid[] productIds = [.. order.Lines.Select(line => line.Ordered.ProductId).Distinct()];
        HashSet<Guid> kept = await db.KeptItems()
            .Where(item => productIds.Contains(item.Id))
            .Select(item => item.Id)
            .ToHashSetAsync(cancellationToken);
        return
        [
            .. OrderDistinctProducts(order.Lines.Where(line => !kept.Contains(line.Ordered.ProductId)))
                .Select(line => new UnavailableOrderProduct(
                    line.Ordered.ProductId, line.Sku, line.Name, line.MarkedAs.ToNotSuppliedReason()))
        ];
    }

    private async Task<IReadOnlyList<OversoldOrderProduct>> ReadOversoldProductsAsync(
        OrderSnapshot order, CancellationToken cancellationToken)
    {
        if (order.State is not (LocationOrderState.Pending or LocationOrderState.Held or LocationOrderState.Accepted))
            return [];

        Guid[] runOutIds =
        [
            .. order.Lines
                .Where(line => line.MarkedAs == ProductAvailability.RunOut &&
                    line.Ordered.Unit == line.ProductUnit &&
                    line.Ordered.Quantity > line.QuantityBeforeRunOut)
                .Select(line => line.Ordered.ProductId)
                .Distinct()
        ];
        if (runOutIds.Length == 0)
            return [];

        Dictionary<Guid, decimal> oversold = await db.RunOutStocks()
            .Where(stock => runOutIds.Contains(stock.ProductId) && stock.Remaining < 0m)
            .ToDictionaryAsync(stock => stock.ProductId, stock => -stock.Remaining, cancellationToken);
        return
        [
            .. OrderDistinctProducts(order.Lines.Where(line => oversold.ContainsKey(line.Ordered.ProductId)))
                .Select(line => new OversoldOrderProduct(
                    line.Ordered.ProductId,
                    line.Sku,
                    line.Name,
                    oversold[line.Ordered.ProductId],
                    line.ProductUnit))
        ];
    }

    private Task<IReadOnlyList<StockShortfallProduct>> ReadStockShortfallsAsync(
        OrderSnapshot order, int orderId, ILookup<Guid, LineDespatch> despatches, CancellationToken cancellationToken) =>
        StockShortfallQueryService.ReadOrderShortfallsAsync(
            db,
            orderId,
            order.State,
            [
                .. order.Lines.Select(line => new OrderLineDemand(
                    line.Ordered.ProductId,
                    line.Sku,
                    line.Name,
                    line.Ordered.Quantity,
                    line.Ordered.Unit,
                    line.MarkedAs,
                    line.ProductUnit))
            ],
            despatches,
            cancellationToken);

    private async Task<IReadOnlyList<ReleasedOrderProduct>> ReadWarehouseReleasesAsync(
        OrderSnapshot order, int orderId, ILookup<Guid, LineDespatch> despatches, CancellationToken cancellationToken)
    {
        if (order.State != LocationOrderState.Accepted)
            return [];

        Dictionary<Guid, decimal> queued = await StockQuantityCalculator.ReadOrderWarehouseReleasesAsync(
            db, orderId, despatches, cancellationToken);
        if (queued.Count == 0)
            return [];

        return
        [
            .. OrderDistinctProducts(order.Lines.Where(line => queued.ContainsKey(line.Ordered.ProductId)))
                .Select(line => new ReleasedOrderProduct(
                    line.Ordered.ProductId, line.Sku, line.Name, queued[line.Ordered.ProductId], line.ProductUnit))
        ];
    }

    private HeadOfficeOrderDetails BuildOrderDetails(int orderId, OrderSnapshot order, OrderEnrichments enrichments)
    {
        DateTimeOffset submittedAt = order.SubmittedAtUtc!.Value;
        OrderedLine[] orderedLines = [.. order.Lines.Select(line => line.Ordered)];
        return new HeadOfficeOrderDetails(
            orderId,
            order.Revision,
            order.Customer,
            order.Location,
            order.State,
            order.Despatched,
            order.RepName,
            order.OrderedBy,
            BusinessCalendar.ToLocal(order.CapturedAtUtc),
            BusinessCalendar.ToLocal(submittedAt),
            ToLocalOrNull(order.AcceptedAtUtc),
            order.State == LocationOrderState.Pending
                ? BusinessCalendar.ToLocal(cutOff.NextAfter(submittedAt))
                : null,
            DespatchWindow.For(order.State, order.Despatched, order.AcceptedAtUtc, submittedAt, calendar.Today),
            [
                .. order.Lines
                    .OrderBy(line => line.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(line => line.Sku, StringComparer.Ordinal)
                    .ThenBy(line => line.Ordered.DespatchOrder)
                    .Select(line => SavedOrderLine.From(
                        line.Ordered,
                        new SavedProduct(line.Sku, line.Name),
                        orderedLines,
                        enrichments.Despatches))
            ],
            [
                .. order.NotSupplied
                    .OrderBy(line => line.Product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(line => line.Product.Sku, StringComparer.Ordinal)
                    .ThenBy(line => line.IsFree)
                    .ThenBy(line => line.IsReward)
            ],
            SavedOffer.FromAll(enrichments.Offers, maySee: _ => true, orderedLines))
        {
            Address = order.Address,
            Prospect = order.Prospect is { } prospect
                ? new OrderProspect(
                    prospect.MainContact,
                    prospect.LocationType,
                    prospect.ConvertedAtUtc is { } since ? BusinessCalendar.DayOf(since) : null,
                    prospect.ConvertedByOrderId == orderId)
                : null,
            LargeAnnotation = enrichments.LargeAnnotation,
            IsFlagged = order.IsFlagged,
            FlagNote = order.FlagNote,
            IsNewLocation = enrichments.IsNewLocation,
            WatchedProducts =
            [
                .. OrderDistinctProducts(order.Lines.Where(line => line.IsWatched))
                    .Select(line => new WatchedOrderProduct(
                        line.Ordered.ProductId, line.Sku, line.Name, line.WatchedNote))
            ],
            UnavailableLines = enrichments.UnavailableLines,
            OversoldProducts = enrichments.OversoldProducts,
            StockShortfalls = enrichments.StockShortfalls,
            WarehouseReleases = enrichments.WarehouseReleases,
            HeldAt = ToLocalOrNull(order.HeldAtUtc),
            HoldNote = order.HoldNote,
            RejectedAt = ToLocalOrNull(order.RejectedAtUtc),
            RejectionReason = order.RejectionReason
        };
    }

    private static IEnumerable<OrderLineSnapshot> OrderDistinctProducts(IEnumerable<OrderLineSnapshot> lines) =>
        lines
            .OrderBy(line => line.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(line => line.Sku, StringComparer.Ordinal)
            .DistinctBy(line => line.Ordered.ProductId);

    private static DateTimeOffset? ToLocalOrNull(DateTimeOffset? value) =>
        value is { } utc ? BusinessCalendar.ToLocal(utc) : null;

    private IQueryable<LocationOrder> Submitted() => db.LocationOrders.AsNoTracking()
        .Where(order => order.State != LocationOrderState.Draft && order.SubmittedAtUtc != null);

    private sealed class OrderSnapshot
    {
        public required int Revision { get; init; }
        public required LocationOrderState State { get; init; }
        public required DespatchProgress Despatched { get; init; }
        public required bool IsFlagged { get; init; }
        public required string? FlagNote { get; init; }
        public required bool IsProspectCustomer { get; init; }
        public required CustomerSummary Customer { get; init; }
        public required LocationSummary Location { get; init; }
        public required string RepName { get; init; }
        public required string? OrderedBy { get; init; }
        public required DateTimeOffset CapturedAtUtc { get; init; }
        public required DateTimeOffset? SubmittedAtUtc { get; init; }
        public required DateTimeOffset? AcceptedAtUtc { get; init; }
        public required DateTimeOffset? HeldAtUtc { get; init; }
        public required string? HoldNote { get; init; }
        public required DateTimeOffset? RejectedAtUtc { get; init; }
        public required string? RejectionReason { get; init; }
        public required string? Address { get; init; }
        public required ProspectSnapshot? Prospect { get; init; }
        public required List<OrderLineSnapshot> Lines { get; init; }
        public required List<NotSuppliedOrderLine> NotSupplied { get; init; }
    }

    private sealed class ProspectSnapshot
    {
        public required string? MainContact { get; init; }
        public required string? LocationType { get; init; }
        public required DateTimeOffset? ConvertedAtUtc { get; init; }
        public required int? ConvertedByOrderId { get; init; }
    }

    private sealed class OrderLineSnapshot
    {
        public required OrderedLine Ordered { get; init; }
        public required string Sku { get; init; }
        public required string Name { get; init; }
        public required bool IsWatched { get; init; }
        public required string? WatchedNote { get; init; }
        public required ProductAvailability MarkedAs { get; init; }
        public required UnitOfMeasure ProductUnit { get; init; }
        public required decimal QuantityBeforeRunOut { get; init; }
    }

    private sealed record OrderEnrichments(
        ILookup<Guid, LineDespatch> Despatches,
        List<LocationOrderOffer> Offers,
        bool IsNewLocation,
        IReadOnlyList<UnavailableOrderProduct> UnavailableLines,
        IReadOnlyList<OversoldOrderProduct> OversoldProducts,
        IReadOnlyList<StockShortfallProduct> StockShortfalls,
        IReadOnlyList<ReleasedOrderProduct> WarehouseReleases,
        string? LargeAnnotation);
}
