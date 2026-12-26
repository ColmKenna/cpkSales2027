using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>A product on a submitted call. See <see cref="CallStockLine" />. Unit is what the rep saw the product in.</summary>
internal sealed record StockEntry(
    Guid ProductId, decimal? Count, bool IsLow, UnitOfMeasure Unit = UnitOfMeasure.Each);

/// <summary>How much of a product the location orders. Unit is what the rep saw the product in.</summary>
internal sealed record OrderEntry(Guid ProductId, decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each);

/// <summary>Says that the location orders one product instead of another. See <see cref="OrderReplacement" />.</summary>
internal readonly record struct ReplacedProduct(Guid ProductId, Guid ReplacementId);

/// <summary>
///     A competitor note on a submitted call. ProductIds has products only when Link says so, and the same goes for
///     CategoryId.
/// </summary>
internal sealed record CompetitorNoteEntry(
    string Text, CompetitorNoteLink Link, IReadOnlyList<Guid> ProductIds, int? CategoryId)
{
    /// <summary>Whether a saved note says the same.</summary>
    public bool IsSavedAs(CompetitorNote note) =>
        (Text, Link, CategoryId) == (note.Text, note.Link, note.CategoryId) &&
        note.Products.Select(product => product.ProductId).ToHashSet().SetEquals(ProductIds);
}

/// <summary>
///     A call as the rep submits it, already checked by <see cref="CallEndpoints" />. Order is empty when the
///     location ordered nothing. FollowUpOf is the call that it adds to, if any.
/// </summary>
internal sealed record CallSubmission(
    Guid SubmissionId,
    CallChannel Channel,
    string? PitchNotes,
    IReadOnlyList<StockEntry> Stock,
    IReadOnlyList<OrderEntry> Order,
    int? FollowUpOf = null)
{
    /// <summary>In the order that the rep wrote them.</summary>
    public IReadOnlyList<CompetitorNoteEntry> CompetitorNotes { get; init; } = [];

    /// <summary>What products on the order are ordered instead of. Each replacement is on the order.</summary>
    public IReadOnlyList<ReplacedProduct> Replaced { get; init; } = [];

    /// <summary>The outcomes of campaigns, one for each campaign at most.</summary>
    public IReadOnlyList<int> OutcomeIds { get; init; } = [];

    /// <summary>The single one-off visit that the call is for, or null for the location's usual visit.</summary>
    public int? OneOffVisitId { get; init; }

    /// <summary>The ranges to ask Head Office for, each once. Only a call at a Master Location can have any.</summary>
    public IReadOnlyList<RangeChange> RangeChanges { get; init; } = [];
}

/// <summary>A whole range that a rep asks Head Office to assign to a chain or to remove from it.</summary>
internal readonly record struct RangeChange(int RangeId, RangeChangeKind Kind);

/// <summary>A range that a call at a Master Location can propose a change for, or could until one was proposed.</summary>
/// <param name="IsAgreed">Whether the chain has it now, so that it can be removed.</param>
/// <param name="CanAdd">Whether it is an active range that the chain does not have. Otherwise it can't be assigned.</param>
/// <param name="IsWaiting">Whether Head Office has still to decide a change for it here. Until then nobody can propose another.</param>
internal sealed record ReviewedRange(int Id, string Name, bool IsArchived, bool IsAgreed, bool CanAdd, bool IsWaiting)
{
    public bool Allows(RangeChangeKind kind) => !IsWaiting && (kind == RangeChangeKind.Assign ? CanAdd : IsAgreed);
}

/// <summary>A campaign that a call to a location can have an outcome for.</summary>
/// <param name="EndsOn">The last day on which its visit there is on time.</param>
/// <param name="IsOverdue">Whether that has passed.</param>
/// <param name="RoutedTo">Who makes the visit instead of the location's owner, or null when that is the owner or the reader.</param>
/// <param name="IsWaiting">Whether the visit is still to be made. Otherwise a call can't have an outcome for it any more.</param>
/// <param name="Outcomes">The Outcome List.</param>
internal sealed record CallCampaign(
    CampaignSummary Campaign,
    DateOnly EndsOn,
    bool IsOverdue,
    string? RoutedTo,
    bool IsWaiting,
    IReadOnlyList<CampaignOutcomeSummary> Outcomes);

/// <summary>A single one-off visit that a call to a location can be for.</summary>
/// <param name="EndsOn">The last day on which the visit is on time.</param>
/// <param name="IsOverdue">Whether that has passed.</param>
/// <param name="RoutedTo">Who makes the visit instead of the location's owner, or null when that is the owner or the reader.</param>
/// <param name="IsWaiting">Whether the visit is still to be made. Otherwise a call can't be for it any more.</param>
internal sealed record CallOneOff(
    OneOffSummary OneOff, DateOnly EndsOn, bool IsOverdue, string? RoutedTo, bool IsWaiting);

internal enum SaveCallStatus
{
    Saved,

    /// <summary>The rep does not own the location now, or it does not exist.</summary>
    NotAssigned,

    /// <summary>The location is closed for good.</summary>
    LocationClosed,

    /// <summary>The call to follow up was not made at the location.</summary>
    OriginalNotFound,

    /// <summary>The submission id was used already, for a call that recorded something else.</summary>
    SavedDifferently,

    /// <summary>
    ///     A product or a category does not exist, or the rep may not see it now, or a product on the order is not on
    ///     sale now.
    /// </summary>
    ProductUnavailable,

    /// <summary>
    ///     An outcome is not for a visit that the location waits for now. The visit was made, missed or cancelled since,
    ///     or another outcome is for the same campaign. Or the one-off that the call is for is not waiting any more.
    /// </summary>
    VisitChanged,

    /// <summary>
    ///     A range can't be assigned or removed as proposed. It was agreed, removed, archived or proposed since, or the
    ///     location is not a Master Location.
    /// </summary>
    RangesChanged
}

internal readonly record struct SaveCallResult(SaveCallStatus Status, int? CallId = null);

/// <summary>Records what a rep did on a call.</summary>
internal sealed class CallStore(
    OrderingDbContext db, CoverageStore coverage, RepProductStore products, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>
    ///     Records a call at an open location that is assigned to the rep now, with a draft of what it ordered. Submitting the same call again returns the first
    ///     one, even if the location was closed, or it or a product was taken from the rep, since. A product's unit, minimum or
    ///     step can change while the rep records the call. The call is saved with what they entered, and a draft that
    ///     no longer fits cannot be submitted. A visit completes every recurring visit that the location is waiting for,
    ///     and those of campaigns with an outcome that does so. One that was for a single one-off completes that instead of
    ///     the recurring visits.
    /// </summary>
    public async Task<SaveCallResult> SaveAsync(
        int locationId, string repId, CallSubmission submission, CancellationToken cancellationToken = default)
    {
        // Whoever the location is assigned to sees every call there, so they can follow up another rep's.
        int? originalId = submission.FollowUpOf is { } followUpOf
            ? await db.Calls.Where(c => c.Id == followUpOf && c.LocationId == locationId)
                .Select(c => (int?)(c.FollowUpOfId ?? c.Id))
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        if (await FindSavedAsync(locationId, repId, submission, originalId, cancellationToken) is { } saved)
            return saved;
        if (!await coverage.IsAssignedAsync(locationId, repId, cancellationToken))
            return new SaveCallResult(SaveCallStatus.NotAssigned);
        if (await db.IsClosedForGoodAsync(locationId, cancellationToken))
            return new SaveCallResult(SaveCallStatus.LocationClosed);
        if (submission.FollowUpOf is not null && originalId is null)
            return new SaveCallResult(SaveCallStatus.OriginalNotFound);

        Guid[] productIds =
        [
            .. submission.Stock.Select(line => line.ProductId)
                .Union(submission.Order.Select(line => line.ProductId))
                .Union(submission.CompetitorNotes.SelectMany(note => note.ProductIds))
        ];
        Dictionary<Guid, RepProduct> visible = (await products.ReadAsync(repId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        if (visible.Count != productIds.Length ||
            submission.Order.Any(line => !visible[line.ProductId].IsOrderable) ||
            !await CanSeeCategoriesAsync(repId, submission.CompetitorNotes, cancellationToken))
            return new SaveCallResult(SaveCallStatus.ProductUnavailable);

        // One that the rep may no longer see is left out, because the order no longer shows it either.
        Guid[] replacedIds = [.. submission.Replaced.Select(replaced => replaced.ProductId).Distinct()];
        List<Guid> visibleReplaced = replacedIds.Length == 0
            ? []
            : await products.VisibleTo(repId).Where(item => replacedIds.Contains(item.Id))
                .Select(item => item.Id)
                .ToListAsync(cancellationToken);

        DateTimeOffset now = timeProvider.GetUtcNow();

        // Two copies of one submission can arrive together. The index lets one in, and the other finds it.
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            DateOnly today = _calendar.Today;
            var outcomes = submission.OutcomeIds.Count == 0
                ? []
                : await db.CampaignVisitsOn(locationId, today)
                    .Join(
                        db.CampaignOutcomes.Where(outcome => submission.OutcomeIds.Contains(outcome.Id)),
                        due => due.CampaignId,
                        outcome => outcome.CampaignId,
                        (due, outcome) => new { VisitDueId = due.Id, OutcomeId = outcome.Id, outcome.CompletesVisit })
                    .ToListAsync(cancellation);

            // The first copy of this submission can have completed the visit just now.
            if (outcomes.Count != submission.OutcomeIds.Count ||
                outcomes.DistinctBy(outcome => outcome.VisitDueId).Count() != outcomes.Count ||
                (submission.OneOffVisitId is { } oneOffId &&
                    !await db.OneOffVisitsOn(locationId, today).AnyAsync(due => due.Id == oneOffId, cancellation)))
                return await FindSavedAsync(locationId, repId, submission, originalId, cancellation) ??
                    new SaveCallResult(SaveCallStatus.VisitChanged);

            // The first copy of this submission can have proposed the same just now.
            if (!await CanProposeAsync(locationId, repId, submission.RangeChanges, cancellation))
                return await FindSavedAsync(locationId, repId, submission, originalId, cancellation) ??
                    new SaveCallResult(SaveCallStatus.RangesChanged);

            Call call = NewCall([
                .. outcomes.Select(outcome => new CallOutcome
                {
                    VisitDueId = outcome.VisitDueId, OutcomeId = outcome.OutcomeId
                })
            ]);
            SaveCallResult? other = null;
            if (!await db.TryInsertAsync(
                    call,
                    async () => (other = await FindSavedAsync(
                        locationId, repId, submission, originalId, cancellation)) is not null,
                    cancellation))
                return other!.Value;

            // A phone call is not a visit, so the location still waits for one.
            if (call.Channel == CallChannel.InPerson)
            {
                await db.VisitsMadeOn(locationId, today, call.OneOffVisitId).CompleteAsync(call.Id, cancellation);
                int[] completed =
                    [.. outcomes.Where(outcome => outcome.CompletesVisit).Select(outcome => outcome.VisitDueId)];
                if (completed.Length > 0)
                    await db.VisitDues.Where(due => completed.Contains(due.Id)).CompleteAsync(call.Id, cancellation);
            }

            return new SaveCallResult(SaveCallStatus.Saved, call.Id);
        }, cancellationToken);

        // A transaction that starts again needs a new one, because the first has the ids of rows that are gone.
        Call NewCall(CallOutcome[] outcomes)
        {
            LocationOrder[] orders = submission.Order.Count == 0
                ? []
                :
                [
                    new LocationOrder
                    {
                        LocationId = locationId,
                        RepId = repId,
                        State = LocationOrderState.Draft,
                        CapturedAtUtc = now,
                        Lines =
                        [
                            .. submission.Order.Select(line => new LocationOrderLine
                            {
                                ProductId = line.ProductId, Quantity = line.Quantity, Unit = line.Unit
                            })
                        ],
                        Replacements =
                        [
                            .. submission.Replaced.Distinct()
                                .Where(replaced => visibleReplaced.Contains(replaced.ProductId))
                                .Select(replaced => new OrderReplacement
                                {
                                    ProductId = replaced.ProductId, ReplacementId = replaced.ReplacementId
                                })
                        ]
                    }
                ];

            // The rep is saved already, because what gives them the location refers to them.
            return new Call
            {
                SubmissionId = submission.SubmissionId,
                LocationId = locationId,
                RepId = repId,
                FollowUpOfId = originalId,
                OneOffVisitId = submission.OneOffVisitId,
                Channel = submission.Channel,
                CapturedAtUtc = now,
                PitchNotes = submission.PitchNotes,
                StockLines =
                [
                    .. submission.Stock.Select(line => new CallStockLine
                    {
                        ProductId = line.ProductId, Count = line.Count, IsLow = line.IsLow, Unit = line.Unit
                    })
                ],
                CompetitorNotes =
                [
                    .. submission.CompetitorNotes.Select((note, index) => new CompetitorNote
                    {
                        Number = index + 1,
                        Text = note.Text,
                        Link = note.Link,
                        Products = [.. note.ProductIds.Select(id => new CompetitorNoteProduct { ProductId = id })],
                        CategoryId = note.CategoryId
                    })
                ],
                Outcomes = outcomes,
                RangeProposal = submission.RangeChanges.Count == 0
                    ? null
                    : new RangeProposal
                    {
                        CallId = 0,
                        Changes =
                        [
                            .. submission.RangeChanges.Select(change => new ProposedRangeChange
                            {
                                RangeId = change.RangeId, Kind = change.Kind
                            })
                        ]
                    },
                Orders = orders
            };
        }
    }

    /// <summary>
    ///     Lists the ranges of a chain and the active ones that it could have, by name. The list is empty when the location
    ///     is not a Master Location. Returns null when it is not assigned to the rep now.
    /// </summary>
    public async Task<IReadOnlyList<ReviewedRange>?> ReadReviewedRangesAsync(
        int locationId, string repId, CancellationToken cancellationToken = default) =>
        await coverage.IsAssignedAsync(locationId, repId, cancellationToken)
            ? await ReviewedRanges(locationId, repId).ToListAsync(cancellationToken)
            : null;

    private IQueryable<ReviewedRange> ReviewedRanges(int locationId, string repId)
    {
        IQueryable<ProductRange> active = products.RangesOf(repId);
        IQueryable<AgreedRange> agreed = db.AgreedRanges.Where(a => a.MasterLocationId == locationId);
        IQueryable<ProposedRangeChange> waiting = db.RangeProposals
            .Where(proposal => proposal.Call.LocationId == locationId && proposal.DecidedAtUtc == null)
            .SelectMany(proposal => proposal.Changes);
        return products.NameableTo(repId)
            .Where(range => db.Locations.Any(branch => branch.MasterLocationId == locationId) &&
                (active.Any(a => a.Id == range.Id) || agreed.Any(a => a.RangeId == range.Id)))
            .OrderBy(range => range.NormalizedName)
            .ThenBy(range => range.Id)
            .Select(range => new ReviewedRange(
                range.Id,
                range.Name,
                range.IsArchived,
                agreed.Any(a => a.RangeId == range.Id),
                active.Any(a => a.Id == range.Id) && !agreed.Any(a => a.RangeId == range.Id),
                waiting.Any(change => change.RangeId == range.Id)));
    }

    private async Task<bool> CanProposeAsync(
        int locationId, string repId, IReadOnlyList<RangeChange> changes, CancellationToken cancellationToken)
    {
        if (changes.Count == 0)
            return true;

        Dictionary<int, ReviewedRange> ranges = await ReviewedRanges(locationId, repId)
            .ToDictionaryAsync(range => range.Id, cancellationToken);
        return changes.All(change => ranges.GetValueOrDefault(change.RangeId)?.Allows(change.Kind) == true);
    }

    /// <summary>
    ///     Lists the campaigns that a call to a location today can have an outcome for, first deadline first. Anyone who
    ///     visits can record it, also when the visit was routed to somebody else. Returns null when the location is not
    ///     assigned to the rep now.
    /// </summary>
    /// <param name="chosenIds">Outcomes that the rep has chosen. Their campaigns are listed even if the visit is not waiting.</param>
    public async Task<IReadOnlyList<CallCampaign>?> ReadCampaignsAsync(
        int locationId, string repId, IReadOnlyCollection<int> chosenIds, CancellationToken cancellationToken = default)
    {
        if (!await coverage.IsAssignedAsync(locationId, repId, cancellationToken))
            return null;

        DateOnly today = _calendar.Today;
        IQueryable<VisitDue> waiting = db.CampaignVisitsOn(locationId, today);
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        return await db.VisitDues.AsNoTracking()
            .Where(due => waiting.Any(visit => visit.Id == due.Id) ||
                (due.LocationId == locationId && db.CampaignOutcomes.Any(outcome =>
                    outcome.CampaignId == due.CampaignId && chosenIds.Contains(outcome.Id))))
            .OrderBy(due => due.EndsOn)
            .ThenBy(due => due.Id)
            .Select(due => new CallCampaign(
                campaigns.First(campaign => campaign.Id == due.CampaignId),
                due.EndsOn,
                due.EndsOn < today,
                due.RoutedToId != repId ? due.RoutedTo!.Name : null,
                waiting.Any(visit => visit.Id == due.Id),
                db.CampaignOutcomes.Where(outcome => outcome.CampaignId == due.CampaignId)
                    .OrderBy(outcome => outcome.Position)
                    .Select(outcome => new CampaignOutcomeSummary(outcome.Id, outcome.Name, outcome.CompletesVisit))
                    .ToList()))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    ///     Lists the single one-offs that a call to a location today can be for, first deadline first. Anyone who visits
    ///     can make one, also when it was routed to somebody else. Returns null when the location is not assigned to the
    ///     rep now.
    /// </summary>
    /// <param name="chosenId">The one that the rep has chosen, or null. It is listed even if it is not waiting.</param>
    public async Task<IReadOnlyList<CallOneOff>?> ReadOneOffsAsync(
        int locationId, string repId, int? chosenId, CancellationToken cancellationToken = default)
    {
        if (!await coverage.IsAssignedAsync(locationId, repId, cancellationToken))
            return null;

        DateOnly today = _calendar.Today;
        IQueryable<VisitDue> waiting = db.OneOffVisitsOn(locationId, today);
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        return await db.VisitDues.AsNoTracking()
            .Where(due => due.LocationId == locationId &&
                (waiting.Any(visit => visit.Id == due.Id) || due.Id == chosenId))
            .WhereSingleOneOff()
            .OrderBy(due => due.EndsOn)
            .ThenBy(due => due.Id)
            .Select(due => new CallOneOff(
                oneOffs.First(oneOff => oneOff.Id == due.Id),
                due.EndsOn,
                due.EndsOn < today,
                due.RoutedToId != repId ? due.RoutedTo!.Name : null,
                waiting.Any(visit => visit.Id == due.Id)))
            .ToListAsync(cancellationToken);
    }

    private async Task<bool> CanSeeCategoriesAsync(
        string repId, IReadOnlyList<CompetitorNoteEntry> notes, CancellationToken cancellationToken)
    {
        int[] categoryIds = [.. notes.Select(note => note.CategoryId).OfType<int>().Distinct()];
        return categoryIds.Length == 0 ||
            !categoryIds.Except((await products.ReadCategoriesAsync(repId, cancellationToken)).Select(c => c.Id)).Any();
    }

    private async Task<SaveCallResult?> FindSavedAsync(
        int locationId,
        string repId,
        CallSubmission submission,
        int? originalId,
        CancellationToken cancellationToken)
    {
        Call? call = await db.Calls.AsNoTracking()
            .Include(c => c.StockLines)
            .Include(c => c.CompetitorNotes).ThenInclude(note => note.Products)
            .Include(c => c.Outcomes)
            .Include(c => c.RangeProposal).ThenInclude(proposal => proposal!.Changes)
            .Include(c => c.Orders).ThenInclude(order => order.Lines)
            .AsSplitQuery()
            .SingleOrDefaultAsync(
                c => c.RepId == repId && c.SubmissionId == submission.SubmissionId, cancellationToken);
        if (call is null)
            return null;

        bool isSame = call.LocationId == locationId &&
            call.FollowUpOfId == originalId &&
            call.Channel == submission.Channel &&
            call.OneOffVisitId == submission.OneOffVisitId &&
            call.PitchNotes == submission.PitchNotes &&
            call.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
                .ToHashSet().SetEquals(submission.Stock) &&
            call.CompetitorNotes.Count == submission.CompetitorNotes.Count &&
            call.CompetitorNotes.OrderBy(note => note.Number).Zip(submission.CompetitorNotes)
                .All(pair => pair.Second.IsSavedAs(pair.First)) &&
            call.Outcomes.Select(outcome => outcome.OutcomeId).ToHashSet().SetEquals(submission.OutcomeIds) &&
            (call.RangeProposal?.Changes ?? []).Select(change => new RangeChange(change.RangeId, change.Kind))
                .ToHashSet().SetEquals(submission.RangeChanges) &&
            call.Orders.SelectMany(order => order.Lines)
                .Where(line => !line.IsReward)
                .Select(line => new OrderEntry(line.ProductId, line.Quantity, line.Unit))
                .ToHashSet().SetEquals(submission.Order);
        return isSame
            ? new SaveCallResult(SaveCallStatus.Saved, call.Id)
            : new SaveCallResult(SaveCallStatus.SavedDifferently);
    }
}
