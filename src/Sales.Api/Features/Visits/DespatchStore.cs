using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>How much of a product was despatched on a day.</summary>
internal sealed record LineDespatch(DateOnly On, decimal Quantity);

/// <summary>The first and last day that a despatch recorded now can be for.</summary>
internal sealed record DespatchWindow(DateOnly First, DateOnly Last)
{
    /// <summary>Returns null when the order has nothing to despatch.</summary>
    public static DespatchWindow? For(
        LocationOrderState state,
        DespatchProgress despatched,
        DateTimeOffset? acceptedAt,
        DateTimeOffset? submittedAt,
        DateOnly today)
    {
        if (state != LocationOrderState.Accepted || despatched == DespatchProgress.All)
            return null;

        // Orders accepted before the cut-off was built have no time of acceptance.
        return new DespatchWindow(
            (acceptedAt ?? submittedAt) is { } released
                ? DateOnly.FromDateTime(BusinessCalendar.ToLocal(released).DateTime)
                : today,
            today);
    }
}

/// <summary>How much of a product was sent, already checked by <see cref="HeadOfficeOrderEndpoints" />.</summary>
internal sealed record DespatchEntry(Guid ProductId, decimal Quantity);

/// <summary>
///     A despatch to record. Revision is the order's when Head Office opened it, so that two people cannot both
///     record the same report.
/// </summary>
internal sealed record NewDespatch(
    Guid SubmissionId, int Revision, DateOnly DespatchedOn, IReadOnlyCollection<DespatchEntry> Lines);

internal enum RecordDespatchStatus
{
    Done,

    /// <summary>There is no such order, or it is a draft.</summary>
    NotFound,

    /// <summary>The order has nothing to despatch, or it changed after Head Office opened it.</summary>
    OrderChanged,

    /// <summary>The day is in the future, or before the order was accepted.</summary>
    InvalidDate,

    /// <summary>A product that is sold as Each has part of one.</summary>
    NotWhole,

    /// <summary>A product is not on the order, or has less outstanding.</summary>
    TooMany
}

/// <param name="Despatched">How much of the order has been sent now. None unless the despatch was recorded.</param>
/// <param name="Outstanding">How much can still be sent of each product that has too much. Empty otherwise.</param>
internal sealed record RecordDespatchResult(
    RecordDespatchStatus Status, DespatchProgress Despatched, IReadOnlyDictionary<Guid, decimal> Outstanding)
{
    public RecordDespatchResult(RecordDespatchStatus status, DespatchProgress despatched = DespatchProgress.None)
        : this(status, despatched, new Dictionary<Guid, decimal>())
    {
    }
}

/// <summary>A line of an order as it is stored.</summary>
internal sealed record OrderedLine(
    Guid ProductId,
    bool IsFree,
    decimal Quantity,
    UnitOfMeasure Unit,
    decimal? UnitPrice,
    decimal? PriceBeforeOverride,
    string? OverrideReason)
{
    /// <summary>Whether it is the free reward of an offer.</summary>
    public bool IsReward { get; init; }

    /// <summary>Where the line comes when a product has several and only some of it was sent.</summary>
    internal int DespatchOrder => IsReward ? 2 : IsFree ? 1 : 0;
}

/// <summary>Records what the warehouse reports that it sent of accepted orders.</summary>
internal sealed class DespatchStore(OrderingDbContext db, BusinessCalendar calendar, TimeProvider timeProvider)
{
    /// <summary>Records a despatch. Sending the same one again succeeds without recording it twice.</summary>
    /// <param name="recordedById">The Head Office user who records it.</param>
    public async Task<RecordDespatchResult> RecordAsync(
        int orderId, string recordedById, NewDespatch despatch, CancellationToken cancellationToken = default)
    {
        LocationOrder? order = await LoadAsync(orderId, cancellationToken);
        if (order is null)
            return new RecordDespatchResult(RecordDespatchStatus.NotFound);
        if (order.Despatches.SingleOrDefault(d => d.SubmissionId == despatch.SubmissionId) is { } earlier)
            return IsSame(earlier, despatch)
                ? new RecordDespatchResult(RecordDespatchStatus.Done, order.Despatched)
                : new RecordDespatchResult(RecordDespatchStatus.OrderChanged);

        DespatchWindow? window = DespatchWindow.For(
            order.State, order.Despatched, order.AcceptedAtUtc, order.SubmittedAtUtc, calendar.Today);
        if (window is null || order.Revision != despatch.Revision)
            return new RecordDespatchResult(RecordDespatchStatus.OrderChanged);
        if (despatch.DespatchedOn < window.First || despatch.DespatchedOn > window.Last)
            return new RecordDespatchResult(RecordDespatchStatus.InvalidDate);

        HashSet<Guid> wholeOnly =
            [.. order.Lines.Where(line => line.Unit == UnitOfMeasure.Each).Select(line => line.ProductId)];
        if (despatch.Lines.Any(line => wholeOnly.Contains(line.ProductId) && !decimal.IsInteger(line.Quantity)))
            return new RecordDespatchResult(RecordDespatchStatus.NotWhole);

        Dictionary<Guid, decimal> outstanding = order.Lines
            .GroupBy(line => line.ProductId, line => line.Quantity)
            .ToDictionary(product => product.Key, product => product.Sum());
        foreach (DespatchLine line in order.Despatches.SelectMany(d => d.Lines))
            outstanding[line.ProductId] -= line.Quantity;
        Dictionary<Guid, decimal> tooMany = despatch.Lines
            .Where(line => line.Quantity > outstanding.GetValueOrDefault(line.ProductId))
            .ToDictionary(line => line.ProductId, line => outstanding.GetValueOrDefault(line.ProductId));
        if (tooMany.Count > 0)
            return new RecordDespatchResult(RecordDespatchStatus.TooMany, DespatchProgress.None, tooMany);

        order.Despatches.Add(new Despatch
        {
            SubmissionId = despatch.SubmissionId,
            DespatchedOn = despatch.DespatchedOn,
            RecordedAtUtc = timeProvider.GetUtcNow(),
            RecordedById = recordedById,
            Lines =
            [
                .. despatch.Lines.Select(line =>
                    new DespatchLine { ProductId = line.ProductId, Quantity = line.Quantity })
            ]
        });
        order.Despatched = outstanding.Values.Sum() == despatch.Lines.Sum(line => line.Quantity)
            ? DespatchProgress.All
            : DespatchProgress.Part;
        order.Revision++;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new RecordDespatchResult(RecordDespatchStatus.Done, order.Despatched);
        }
        catch (DbUpdateException) when (!cancellationToken.IsCancellationRequested)
        {
            // Another request changed the order first. It can be a copy of this one, which is then recorded.
            if (await ReadRevisionAsync(orderId, cancellationToken) == despatch.Revision)
                throw;
        }

        // The revision has moved on, so this ends at a check above.
        return await RecordAsync(orderId, recordedById, despatch, cancellationToken);
    }

    /// <summary>Reads what was despatched of each product on an order, earliest first, with one entry for each day.</summary>
    public static async Task<ILookup<Guid, LineDespatch>> ReadAsync(
        OrderingDbContext db, int orderId, CancellationToken cancellationToken) =>
        (await ReadByOrderAsync(db, [orderId], cancellationToken))[orderId];

    /// <summary>Does what <see cref="ReadAsync" /> does for several orders, and has an entry for each of them.</summary>
    public static async Task<IReadOnlyDictionary<int, ILookup<Guid, LineDespatch>>> ReadByOrderAsync(
        OrderingDbContext db, int[] orderIds, CancellationToken cancellationToken)
    {
        var lines = (await db.Despatches.AsNoTracking()
                .Where(despatch => orderIds.Contains(despatch.OrderId))
                .SelectMany(despatch => despatch.Lines, (despatch, line) =>
                    new { despatch.OrderId, line.ProductId, despatch.DespatchedOn, line.Quantity })
                .ToListAsync(cancellationToken))
            .ToLookup(line => line.OrderId);
        return orderIds.ToDictionary(orderId => orderId, orderId => lines[orderId]
            .GroupBy(line => (line.ProductId, line.DespatchedOn), line => line.Quantity)
            .OrderBy(day => day.Key.DespatchedOn)
            .ToLookup(day => day.Key.ProductId, day => new LineDespatch(day.Key.DespatchedOn, day.Sum())));
    }

    /// <summary>
    ///     Says what was sent of one line, from <see cref="ReadAsync" />. The warehouse reports each product as a whole, so
    ///     when an order also has some of it free, what was sent first counts for the line that is paid for, and the
    ///     reward of an offer comes last.
    /// </summary>
    /// <param name="lines">Every line of the order.</param>
    public static IReadOnlyList<LineDespatch> ShareOf(
        OrderedLine line, IEnumerable<OrderedLine> lines, ILookup<Guid, LineDespatch> despatches)
    {
        decimal ahead = lines
            .Where(other => other.ProductId == line.ProductId && other.DespatchOrder < line.DespatchOrder)
            .Sum(other => other.Quantity);
        decimal room = line.Quantity;
        List<LineDespatch> share = [];
        foreach (LineDespatch despatch in despatches[line.ProductId])
        {
            decimal before = Math.Min(ahead, despatch.Quantity);
            decimal quantity = Math.Min(room, despatch.Quantity - before);
            ahead -= before;
            room -= quantity;
            if (quantity > 0m)
                share.Add(despatch with { Quantity = quantity });
        }

        return share;
    }

    /// <summary>Loads a submitted order with its lines and despatches, all from the same revision.</summary>
    private async Task<LocationOrder?> LoadAsync(int orderId, CancellationToken cancellationToken)
    {
        while (true)
        {
            db.ChangeTracker.Clear();
            LocationOrder? order = await db.LocationOrders
                .Include(o => o.Lines)
                .Include(o => o.Despatches).ThenInclude(d => d.Lines)
                .AsSplitQuery()
                .SingleOrDefaultAsync(o => o.Id == orderId && o.State != LocationOrderState.Draft, cancellationToken);

            // These are several queries, and another request can save a despatch between them.
            if (order is null || await ReadRevisionAsync(orderId, cancellationToken) == order.Revision)
                return order;
        }
    }

    private Task<int> ReadRevisionAsync(int orderId, CancellationToken cancellationToken) => db.LocationOrders
        .Where(order => order.Id == orderId)
        .Select(order => order.Revision)
        .SingleAsync(cancellationToken);

    private static bool IsSame(Despatch earlier, NewDespatch despatch) =>
        earlier.DespatchedOn == despatch.DespatchedOn && despatch.Lines.ToHashSet().SetEquals(
            earlier.Lines.Select(line => new DespatchEntry(line.ProductId, line.Quantity)));
}
