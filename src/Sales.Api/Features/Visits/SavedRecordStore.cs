using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

/// <summary>What identifies a product on a saved call or order.</summary>
internal sealed record SavedProduct(string Sku, string Name)
{
    /// <summary>Sorts what has a product by its name. Products that the reader may not see have none, so they come last.</summary>
    public static IEnumerable<T> InNameOrder<T>(IEnumerable<T> lines, Func<T, SavedProduct?> product) =>
        lines.OrderBy(line => product(line) is null)
            .ThenBy(line => product(line)?.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(line => product(line)?.Sku, StringComparer.Ordinal);
}

/// <summary>
///     A product on a saved call. Product is null when the reader may not see it. Unit is what the count is in.
/// </summary>
internal sealed record SavedStockLine(
    Guid ProductId, SavedProduct? Product, decimal? Count, UnitOfMeasure Unit, bool IsLow);

/// <summary>
///     A competitor note on a saved call, or a note about what a prospect sells. Products has a null for each one that
///     the reader may not see. CategoryPath is from the top of the tree down, and null when Link is not a category or
///     the reader may not see it. The same goes for Range.
/// </summary>
internal sealed record SavedCompetitorNote(
    int Number,
    string Text,
    CompetitorNoteLink Link,
    IReadOnlyList<SavedProduct?> Products,
    IReadOnlyList<string>? CategoryPath,
    SavedNoteRange? Range);

/// <summary>A range that a saved note is linked to.</summary>
/// <param name="IsArchived">Whether it is archived now. It was active when the rep chose it.</param>
internal sealed record SavedNoteRange(string Name, bool IsArchived);

/// <summary>A note as it is stored, before it is decided what the reader may see of its link.</summary>
internal sealed record LinkedNote(
    int Number, string Text, CompetitorNoteLink Link, IReadOnlyList<Guid> ProductIds, int? CategoryId, int? RangeId);

/// <summary>What a rep recorded on a call about a campaign.</summary>
/// <param name="CompletedVisit">Whether the campaign's visit was made on this call. A correction keeps it that way.</param>
/// <param name="Choices">The campaign's Outcome List, which a correction can choose from.</param>
internal sealed record SavedOutcome(
    CampaignSummary Campaign, int OutcomeId, bool CompletedVisit, IReadOnlyList<CampaignOutcomeSummary> Choices);

/// <summary>What a rep asked Head Office on a call to change about the ranges of a chain.</summary>
/// <param name="Status">What Head Office decided. While it is only proposed, the rep can take changes off.</param>
/// <param name="DecidedAt">When they decided it, in the reps' local time, or null.</param>
/// <param name="Changes">The ranges to assign first, each group by name.</param>
internal sealed record SavedRangeReview(
    RangeProposalStatus Status, DateTimeOffset? DecidedAt, IReadOnlyList<SavedRangeChange> Changes)
{
    /// <summary>Reads what each call asked for. A call that asked for nothing is left out.</summary>
    /// <param name="nameable">The ranges that the reader may see.</param>
    public static async Task<IReadOnlyDictionary<int, SavedRangeReview>> ReadByCallAsync(
        OrderingDbContext db, IQueryable<ProductRange> nameable, int[] callIds, CancellationToken cancellationToken)
    {
        var proposals = await db.RangeProposals.AsNoTracking()
            .Where(p => callIds.Contains(p.CallId))
            .Select(p => new
            {
                p.CallId,
                p.DecidedAtUtc,
                Changes = p.Changes.Select(change => new
                {
                    change.RangeId,
                    Name = nameable.Any(range => range.Id == change.RangeId) ? change.Range.Name : null,
                    change.Kind,
                    change.IsConfirmed,
                    change.RejectionReason
                }).ToList()
            })
            .ToListAsync(cancellationToken);
        return proposals.ToDictionary(proposal => proposal.CallId, proposal => new SavedRangeReview(
            RangeProposal.StatusOf([.. proposal.Changes.Select(change => change.IsConfirmed)]),
            proposal.DecidedAtUtc is { } decidedAt ? BusinessCalendar.ToLocal(decidedAt) : null,
            [
                .. proposal.Changes
                    .Select(change => new SavedRangeChange(change.RangeId, change.Name, change.Kind)
                    {
                        IsConfirmed = change.IsConfirmed,
                        RejectionReason = change.Name is null ? null : change.RejectionReason
                    })
                    .OrderBy(change => change.Kind)
                    .ThenBy(change => change.Name is null)
                    .ThenBy(change => change.Name, StringComparer.OrdinalIgnoreCase)
            ]));
    }
}

/// <param name="Name">Null when the reader may not see the range.</param>
internal sealed record SavedRangeChange(int RangeId, string? Name, RangeChangeKind Kind)
{
    /// <summary>Whether Head Office confirmed it or rejected it, or null while they have not decided.</summary>
    public bool? IsConfirmed { get; init; }

    /// <summary>Why they rejected it. Null too when the reader may not see the range, because it can be named there.</summary>
    public string? RejectionReason { get; init; }
}

/// <summary>
///     A call that another one is linked to. RepName is who recorded it, or null when the reader did. At is in the
///     reps' local time.
/// </summary>
internal sealed record LinkedCall(int Id, CallChannel Channel, DateTimeOffset At, string? RepName);

/// <summary>
///     A call as it was saved or last corrected, with the orders taken on it and their states now. A correction
///     says which Revision it is for. RepName is who recorded it, or null when the reader did, who alone can
///     correct it. IsAssigned says whether the location is the reader's now. At is in the reps' local time.
///     Original is the call that a follow-up adds to, or null when the reader may not see it. FollowUps are the ones
///     that add to this call, earliest first. OneOff is the single one-off visit that the call was for, or null.
///     RangeReview is null when the call proposed no range changes.
/// </summary>
internal sealed record SavedCallRecord(
    int Id,
    int Revision,
    LocationSummary Location,
    bool IsAssigned,
    CallChannel Channel,
    DateTimeOffset At,
    string? RepName,
    string? PitchNotes,
    IReadOnlyList<SavedStockLine> Stock,
    IReadOnlyList<SavedCompetitorNote> CompetitorNotes,
    IReadOnlyList<SavedOutcome> Outcomes,
    OneOffSummary? OneOff,
    SavedRangeReview? RangeReview,
    IReadOnlyList<RecordedOrder> Orders,
    bool IsFollowUp,
    LinkedCall? Original,
    IReadOnlyList<LinkedCall> FollowUps);

/// <summary>
///     Says that the rep lowered a line's price from InsteadOf. Reason is null when the reader may not see the product,
///     because the rep can have named it there.
/// </summary>
internal sealed record SavedOverride(decimal InsteadOf, string? Reason);

/// <summary>
///     An offer that applies to a submitted order. Terms is null when the reader may not see one of its products, because
///     its name can give them away. Quantity is how much of the reward the order gets, or how many sets (1 for a spend
///     threshold), and
///     Discount what that takes off the total, which is zero for a free reward.
/// </summary>
internal sealed record SavedOffer(PromotionTerms? Terms, decimal Quantity, decimal Discount)
{
    /// <summary>
    ///     Whether some of a bundle or a mix and match was taken off the order at its cut-off, or so much of the order that
    ///     it no longer reaches its spend threshold. Discount is then only what is left of it.
    /// </summary>
    public bool IsPartial { get; init; }

    /// <summary>
    ///     Describes all the offers on an order, which <see cref="ReadAsync" /> loaded.
    /// </summary>
    /// <param name="maySee">Whether the reader may see a product.</param>
    /// <param name="lines">Every line of the order.</param>
    public static IReadOnlyList<SavedOffer> FromAll(
        List<LocationOrderOffer> offers, Func<Guid, bool> maySee, IReadOnlyCollection<OrderedLine> lines)
    {
        HashSet<Guid> paid = [.. lines.Where(line => line is { IsFree: false, IsReward: false }).Select(line => line.ProductId)];
        return offers.ConvertAll(offer => From(offer, maySee) with
        {
            IsPartial = offer.Promotion switch
            {
                BundlePromotion or MixAndMatchPromotion => !paid.IsSupersetOf(UsedBy(offer)),
                SpendThresholdPromotion threshold => Spend() < threshold.MinimumSpend,
                _ => false
            }
        });

        // What the order comes to after its other offers, before the rep lowered any price.
        decimal Spend() =>
            lines.Sum(line => Quantities.Cost(line.Quantity, line.PriceBeforeOverride ?? line.UnitPrice ?? 0m)) -
            offers.Where(offer => offer.Promotion is not SpendThresholdPromotion).Sum(offer => offer.Discount);
    }

    /// <summary>Describes an offer on an order that has lost nothing at its cut-off.</summary>
    public static SavedOffer From(LocationOrderOffer offer, Func<Guid, bool> maySee) => new(
        UsedBy(offer).All(maySee) ? PromotionTerms.Of(offer.Promotion, maySee) : null,
        offer.Quantity,
        offer.Discount);

    /// <summary>The products to look up before describing the offers.</summary>
    public static IEnumerable<Guid> ProductsOf(IEnumerable<LocationOrderOffer> offers) =>
        offers.SelectMany(offer => offer.Promotion.NamedProductIds.Union(UsedBy(offer))).Distinct();

    // A mix and match works without most of its products, so only those that it uses matter.
    private static IEnumerable<Guid> UsedBy(LocationOrderOffer offer) => offer.Promotion is MixAndMatchPromotion
        ? offer.Matches.Select(match => match.ProductId)
        : offer.Promotion.NamedProductIds;

    /// <summary>Reads an order's offers with their promotions, in the order in which those were created.</summary>
    public static Task<List<LocationOrderOffer>> ReadAsync(
        OrderingDbContext db, int orderId, CancellationToken cancellationToken) =>
        ReadAsync(db, [orderId], cancellationToken);

    /// <summary>The same for several orders together.</summary>
    public static Task<List<LocationOrderOffer>> ReadAsync(
        OrderingDbContext db, IReadOnlyCollection<int> orderIds, CancellationToken cancellationToken) =>
        db.LocationOrderOffers.AsNoTracking()
            .Include(offer => ((BuyXGetYPromotion)offer.Promotion).TriggerProduct)
            .Include(offer => ((BuyXGetYPromotion)offer.Promotion).TriggerRange)
            .Include(offer => ((BuyXGetYPromotion)offer.Promotion).RewardProduct)
            .Include(offer => ((BundlePromotion)offer.Promotion).Items).ThenInclude(item => item.Product)
            .Include(offer => ((MixAndMatchPromotion)offer.Promotion).Range)
            .Include(offer => ((MixAndMatchPromotion)offer.Promotion).Category)
            .Include(offer => ((MixAndMatchPromotion)offer.Promotion).Products).ThenInclude(product => product.Product)
            .Include(offer => offer.Matches)
            .AsSplitQuery()
            .Where(offer => orderIds.Contains(offer.OrderId))
            .OrderBy(offer => offer.PromotionId)
            .ToListAsync(cancellationToken);
}

/// <summary>
///     A line on a submitted order at its fixed price, in the unit that it was ordered in. Product is null when the
///     reader may not see it. Despatches are what was sent of it, earliest first.
/// </summary>
internal sealed record SavedOrderLine(
    Guid ProductId,
    SavedProduct? Product,
    decimal Quantity,
    UnitOfMeasure Unit,
    decimal UnitPrice,
    IReadOnlyList<LineDespatch> Despatches)
{
    /// <summary>Whether the rep gave it free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it is the free reward of an offer.</summary>
    public bool IsReward { get; init; }

    /// <summary>Null when the rep did not lower the price.</summary>
    public SavedOverride? Override { get; init; }

    /// <summary>Describes a line of a submitted order. Submitting it fixed the price of every line.</summary>
    /// <param name="lines">Every line of the order.</param>
    /// <param name="despatches">What was sent of the order, from <see cref="DespatchStore.ReadAsync" />.</param>
    public static SavedOrderLine From(
        OrderedLine line,
        SavedProduct? product,
        IEnumerable<OrderedLine> lines,
        ILookup<Guid, LineDespatch> despatches) =>
        new(
            line.ProductId,
            product,
            line.Quantity,
            line.Unit,
            line.UnitPrice!.Value,
            DespatchStore.ShareOf(line, lines, despatches))
        {
            IsFree = line.IsFree,
            IsReward = line.IsReward,
            Override = line.PriceBeforeOverride is { } before
                ? new SavedOverride(before, product is null ? null : line.OverrideReason)
                : null
        };
}

/// <summary>
///     What was taken off an order at its cut-off. ToldAt is when the rep who took the order said that they told the
///     customer, or null. SettledAt is when the first call at the location after the cut-off was, which settles it too,
///     or null when there was none. The times are in the reps' local time.
/// </summary>
internal sealed record SavedNotSupplied(
    DateTimeOffset? ToldAt, DateTimeOffset? SettledAt, IReadOnlyList<RepNotSuppliedLine> Lines);

/// <summary>The call that an order was taken on.</summary>
internal sealed record OrderCall(int Id, CallChannel Channel);

/// <summary>
///     A submitted order and its state now. RepName is who took it, or null when the reader did. OrderedBy is the
///     Master Location that ordered it for this branch, or null when the location did. Call is null when it was taken without one. CutOffAt is when a pending order is accepted, and null for any other. NotSupplied is
///     null when the order lost nothing at its cut-off. The times are in the reps' local time.
/// </summary>
internal sealed record SavedOrderRecord(
    int Id,
    LocationSummary Location,
    LocationOrderState State,
    DespatchProgress Despatched,
    DateTimeOffset TakenAt,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? CutOffAt,
    string? RepName,
    string? OrderedBy,
    OrderCall? Call,
    SavedNotSupplied? NotSupplied,
    IReadOnlyList<SavedOrderLine> Lines,
    IReadOnlyList<SavedOffer> Offers)
{
    /// <summary>Whether the location is a prospect's, which accepting an order makes a customer's.</summary>
    public bool IsProspect { get; init; }

    /// <summary>Whether the customer placed it online, so that no rep took it. RepName is then the buyer.</summary>
    public bool IsOnline { get; init; }

    /// <summary>Whether it is for the reader to tell the customer what was not supplied.</summary>
    public bool IsReadersToTell { get; init; }

    /// <summary>Whether the rep flagged this order for Head Office attention.</summary>
    public bool IsFlagged { get; init; }

    /// <summary>Optional note written by the rep when flagging this order for Head Office.</summary>
    public string? FlagNote { get; init; }

    /// <summary>When Head Office rejected this order, or null.</summary>
    public DateTimeOffset? RejectedAt { get; init; }

    /// <summary>Reason shown to reps and customers when the order is rejected. HoldNote is never exposed here.</summary>
    public string? RejectionReason { get; init; }
}

/// <summary>
///     Reads saved calls and submitted orders without changing them. A rep sees their own for good, and those of
///     other reps while the location is assigned to them, which is what the location's page lists.
/// </summary>
internal sealed class SavedRecordStore(
    OrderingDbContext db, CoverageStore coverage, RepProductStore products, OrderCutOff cutOff)
{
    private sealed record CallStockRow(Guid ProductId, decimal? Count, UnitOfMeasure Unit, bool IsLow);

    private sealed class OrderSnapshot
    {
        public required LocationOrderState State { get; init; }
        public required DespatchProgress Despatched { get; init; }
        public required DateTimeOffset CapturedAtUtc { get; init; }
        public required DateTimeOffset? SubmittedAtUtc { get; init; }
        public required DateTimeOffset? AcceptedAtUtc { get; init; }
        public required string? RepId { get; init; }
        public required string RepName { get; init; }
        public required bool IsProspect { get; init; }
        public required bool IsFlagged { get; init; }
        public required string? FlagNote { get; init; }
        public required DateTimeOffset? RejectedAtUtc { get; init; }
        public required string? RejectionReason { get; init; }
        public required string? OrderedBy { get; init; }
        public required OrderCall? Call { get; init; }
        public required List<RemovedLine> NotSupplied { get; init; }
        public required List<OrderedLine> Lines { get; init; }
    }

    /// <summary>Reads a call, or returns null when the rep may not see it.</summary>
    public async Task<SavedCallRecord?> ReadCallAsync(
        int locationId, string repId, int callId, CancellationToken cancellationToken = default)
    {
        bool isAssigned = await coverage.IsAssignedAsync(locationId, repId, cancellationToken);
        var call = await db.Calls.AsNoTracking()
            .Where(c => c.Id == callId && c.LocationId == locationId && (isAssigned || c.RepId == repId))
            .Select(c => new
            {
                c.Revision,
                c.Channel,
                c.CapturedAtUtc,
                c.RepId,
                RepName = c.Rep.Name,
                c.PitchNotes,
                c.FollowUpOfId,
                c.OneOffVisitId,
                Stock = c.StockLines
                    .Select(line => new CallStockRow(line.ProductId, line.Count, line.Unit, line.IsLow))
                    .ToList(),
                Notes = c.CompetitorNotes.OrderBy(note => note.Number).Select(note => new LinkedNote(
                    note.Number,
                    note.Text,
                    note.Link,
                    note.Products.Select(product => product.ProductId).ToList(),
                    note.CategoryId,
                    note.RangeId)).ToList()
            })
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancellationToken);
        if (call is null)
            return null;

        List<RecordedOrder> orders = await ReadCallOrdersAsync(callId, repId, cancellationToken);
        List<SavedOutcome> outcomes = await ReadOutcomesAsync(callId, cancellationToken);
        LinkedCall[] links = await ReadLinksAsync(callId, call.FollowUpOfId, isAssigned, repId, cancellationToken);
        Dictionary<Guid, SavedProduct> visible = await ReadProductsAsync(
            repId, [.. call.Stock.Select(line => line.ProductId)], cancellationToken);

        return new SavedCallRecord(
            callId,
            call.Revision,
            await ReadLocationAsync(locationId, cancellationToken),
            isAssigned,
            call.Channel,
            BusinessCalendar.ToLocal(call.CapturedAtUtc),
            call.RepId == repId ? null : call.RepName,
            call.PitchNotes,
            OrderStockLines(call.Stock, visible),
            await products.DescribeNotesAsync(repId, call.Notes, cancellationToken),
            outcomes,
            await ReadOneOffAsync(call.OneOffVisitId, cancellationToken),
            (await SavedRangeReview.ReadByCallAsync(db, products.NameableTo(repId), [callId], cancellationToken))
                .GetValueOrDefault(callId),
            orders,
            call.FollowUpOfId is not null,
            Array.Find(links, link => link.Id == call.FollowUpOfId),
            [.. links.Where(link => link.Id != call.FollowUpOfId)]);
    }

    // A draft is still being written, so only the rep who is writing it sees it.
    private Task<List<RecordedOrder>> ReadCallOrdersAsync(
        int callId, string repId, CancellationToken cancellationToken) =>
        db.LocationOrders.AsNoTracking()
            .Where(order => order.CallId == callId &&
                (order.RepId == repId || order.State != LocationOrderState.Draft))
            .OrderBy(order => order.Id)
            .Select(order => new RecordedOrder(order.Id, order.State, order.Despatched))
            .ToListAsync(cancellationToken);

    private Task<OneOffSummary?> ReadOneOffAsync(int? oneOffVisitId, CancellationToken cancellationToken) =>
        oneOffVisitId is { } oneOffId
            ? db.OneOffSummaries().SingleOrDefaultAsync(oneOff => oneOff.Id == oneOffId, cancellationToken)
            : Task.FromResult<OneOffSummary?>(null);

    // What the rep found out comes before what nobody checked.
    private static SavedStockLine[] OrderStockLines(
        List<CallStockRow> stock, Dictionary<Guid, SavedProduct> visible) =>
    [
        .. SavedProduct.InNameOrder(
                stock.Select(line => new SavedStockLine(
                    line.ProductId, visible.GetValueOrDefault(line.ProductId), line.Count, line.Unit, line.IsLow)),
                line => line.Product)
            .OrderBy(line => line is { Count: null, IsLow: false })
    ];

    private async Task<List<SavedOutcome>> ReadOutcomesAsync(int callId, CancellationToken cancellationToken)
    {
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        return await (
                from outcome in db.CallOutcomes.AsNoTracking()
                where outcome.CallId == callId
                join due in db.VisitDues on outcome.VisitDueId equals due.Id
                orderby due.EndsOn, due.Id
                select new SavedOutcome(
                    campaigns.First(campaign => campaign.Id == due.CampaignId),
                    outcome.OutcomeId,
                    due.CallId == callId,
                    db.CampaignOutcomes.Where(choice => choice.CampaignId == due.CampaignId)
                        .OrderBy(choice => choice.Position)
                        .Select(choice => new CampaignOutcomeSummary(choice.Id, choice.Name, choice.CompletesVisit))
                        .ToList()))
            .ToListAsync(cancellationToken);
    }

    private async Task<LinkedCall[]> ReadLinksAsync(
        int callId, int? originalId, bool isAssigned, string repId, CancellationToken cancellationToken)
    {
        var linked = await db.Calls.AsNoTracking()
            .Where(c => (c.Id == originalId || c.FollowUpOfId == callId) && (isAssigned || c.RepId == repId))
            .OrderBy(c => c.CapturedAtUtc)
            .ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Channel, c.CapturedAtUtc, c.RepId, RepName = c.Rep.Name })
            .ToListAsync(cancellationToken);
        return
        [
            .. linked.Select(c => new LinkedCall(
                c.Id, c.Channel, BusinessCalendar.ToLocal(c.CapturedAtUtc), c.RepId == repId ? null : c.RepName))
        ];
    }

    /// <summary>Reads a submitted order, or returns null when it is a draft or the rep may not see it.</summary>
    public async Task<SavedOrderRecord?> ReadOrderAsync(
        int locationId, string repId, int orderId, CancellationToken cancellationToken = default)
    {
        bool isAssigned = await coverage.IsAssignedAsync(locationId, repId, cancellationToken);
        OrderSnapshot? order = await ReadOrderSnapshotAsync(locationId, repId, orderId, isAssigned, cancellationToken);
        if (order is null)
            return null;

        List<LocationOrderOffer> offers = await SavedOffer.ReadAsync(db, orderId, cancellationToken);
        Dictionary<Guid, SavedProduct> visible = await ReadProductsAsync(
            repId,
            [
                .. order.Lines.Select(line => line.ProductId)
                    .Union(order.NotSupplied.Select(line => line.ProductId))
                    .Union(SavedOffer.ProductsOf(offers))
            ],
            cancellationToken);
        SavedNotSupplied? notSupplied = await DescribeRemovedAsync(locationId, order.NotSupplied, visible, cancellationToken);
        ILookup<Guid, LineDespatch> despatches = await DespatchStore.ReadAsync(db, orderId, cancellationToken);
        return new SavedOrderRecord(
            orderId,
            await ReadLocationAsync(locationId, cancellationToken),
            order.State,
            order.Despatched,
            BusinessCalendar.ToLocal(order.CapturedAtUtc),
            ToLocalOrNull(order.SubmittedAtUtc),
            ToLocalOrNull(order.AcceptedAtUtc),
            order is { State: LocationOrderState.Pending, SubmittedAtUtc: { } pendingSince }
                ? BusinessCalendar.ToLocal(cutOff.NextAfter(pendingSince))
                : null,
            order.RepId == repId ? null : order.RepName,
            order.OrderedBy,
            order.Call,
            notSupplied,
            OrderSavedLines(order.Lines, visible, despatches),
            SavedOffer.FromAll(offers, visible.ContainsKey, order.Lines))
        {
            IsProspect = order.IsProspect,
            IsOnline = order.RepId is null,
            IsReadersToTell = await IsReadersToTellAsync(order.RepId, repId, locationId, cancellationToken),
            IsFlagged = order.IsFlagged,
            FlagNote = order.FlagNote,
            RejectedAt = ToLocalOrNull(order.RejectedAtUtc),
            RejectionReason = order.RejectionReason
        };
    }

    private Task<OrderSnapshot?> ReadOrderSnapshotAsync(
        int locationId, string repId, int orderId, bool isAssigned, CancellationToken cancellationToken) =>
        db.LocationOrders.AsNoTracking()
            .Where(o => o.Id == orderId && o.LocationId == locationId && o.State != LocationOrderState.Draft &&
                (isAssigned || o.RepId == repId))
            .Select(o => new OrderSnapshot
            {
                State = o.State,
                Despatched = o.Despatched,
                CapturedAtUtc = o.CapturedAtUtc,
                SubmittedAtUtc = o.SubmittedAtUtc,
                AcceptedAtUtc = o.AcceptedAtUtc,
                RepId = o.RepId,
                RepName = o.Rep != null ? o.Rep.Name : o.CustomerContact!.Name + " (online)",
                IsProspect = o.Location.Customer.IsProspect,
                IsFlagged = o.IsFlagged,
                FlagNote = o.FlagNote,
                RejectedAtUtc = o.RejectedAtUtc,
                RejectionReason = o.RejectionReason,
                OrderedBy = o.OrderedBy == null ? null : o.OrderedBy.Name + ", " + o.OrderedBy.Town.Name,
                Call = o.Call == null ? null : new OrderCall(o.Call.Id, o.Call.Channel),
                NotSupplied = o.NotSuppliedLines.Select(line => new RemovedLine(
                    line.ProductId, line.IsFree, line.IsReward, line.Quantity, line.Unit, line.Reason,
                    line.RemovedAtUtc, line.ToldAtUtc)).ToList(),
                Lines = o.Lines
                    .Select(line => new OrderedLine(
                        line.ProductId,
                        line.IsFree,
                        line.Quantity,
                        line.Unit,
                        line.UnitPrice,
                        line.PriceBeforeOverride,
                        line.OverrideReason) { IsReward = line.IsReward })
                    .ToList()
            })
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancellationToken);

    private static DateTimeOffset? ToLocalOrNull(DateTimeOffset? value) =>
        value is { } utc ? BusinessCalendar.ToLocal(utc) : null;

    private Task<bool> IsReadersToTellAsync(
        string? takenBy, string repId, int locationId, CancellationToken cancellationToken) =>
        takenBy is { } owner
            ? Task.FromResult(owner == repId)
            : coverage.OwnedBy(repId).AnyAsync(l => l.Id == locationId, cancellationToken);

    private static SavedOrderLine[] OrderSavedLines(
        List<OrderedLine> lines, Dictionary<Guid, SavedProduct> visible, ILookup<Guid, LineDespatch> despatches) =>
    [
        .. SavedProduct.InNameOrder(
            lines.OrderBy(line => line.DespatchOrder).Select(line => SavedOrderLine.From(
                line, visible.GetValueOrDefault(line.ProductId), lines, despatches)),
            line => line.Product)
    ];

    private sealed record RemovedLine(
        Guid ProductId, bool IsFree, bool IsReward, decimal Quantity, UnitOfMeasure Unit,
        NotSuppliedReason Reason, DateTimeOffset RemovedAtUtc, DateTimeOffset? ToldAtUtc);

    private async Task<SavedNotSupplied?> DescribeRemovedAsync(
        int locationId, List<RemovedLine> lines, IReadOnlyDictionary<Guid, SavedProduct> visible,
        CancellationToken cancellationToken)
    {
        if (lines.Count == 0)
            return null;

        // An order loses all its lines at once, so each of them says the same about the whole order.
        DateTimeOffset removedAt = lines[0].RemovedAtUtc;
        DateTimeOffset? settledAt = await db.Calls
            .Where(call => call.LocationId == locationId && call.CapturedAtUtc > removedAt)
            .MinAsync(call => (DateTimeOffset?)call.CapturedAtUtc, cancellationToken);
        return new SavedNotSupplied(
            lines[0].ToldAtUtc is { } told ? BusinessCalendar.ToLocal(told) : null,
            settledAt is { } settled ? BusinessCalendar.ToLocal(settled) : null,
            [
                .. SavedProduct.InNameOrder(
                    lines.OrderBy(line => line.IsFree).ThenBy(line => line.IsReward).Select(line => new RepNotSuppliedLine(
                        line.ProductId,
                        visible.GetValueOrDefault(line.ProductId),
                        line.Quantity,
                        line.Unit,
                        line.Reason) { IsFree = line.IsFree, IsReward = line.IsReward }),
                    line => line.Product)
            ]);
    }

    private Task<LocationSummary> ReadLocationAsync(int locationId, CancellationToken cancellationToken) =>
        db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId)
            .Select(l => new LocationSummary(
                l.Id,
                l.Name,
                new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)))
            .SingleAsync(cancellationToken);

    private async Task<Dictionary<Guid, SavedProduct>> ReadProductsAsync(
        string repId, Guid[] productIds, CancellationToken cancellationToken) =>
        (await products.ReadAsync(repId, productIds, cancellationToken))
        .ToDictionary(product => product.Id, product => new SavedProduct(product.Sku, product.Name));
}
