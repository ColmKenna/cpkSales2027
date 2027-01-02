using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;

namespace Sales.Api.Features.Visits;

/// <summary>A product on a submitted call. See <see cref="CallStockLine" />. Unit is what the rep saw the product in.</summary>
internal sealed record StockEntry(
    Guid ProductId, decimal? Count, bool IsLow, UnitOfMeasure Unit = UnitOfMeasure.Each);

/// <summary>How much of a product the location orders. Unit is what the rep saw the product in.</summary>
internal sealed record OrderEntry(Guid ProductId, decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each)
{
    /// <summary>Says what is wrong with the lines that a request has for one order, or null when nothing is.</summary>
    public static string? FindProblem(IReadOnlyList<OrderEntry> lines) =>
        lines.Any(line => line is null) ? "Leave out empty lines."
        : lines.DistinctBy(line => line.ProductId).Count() != lines.Count ? "Enter each product once."
        : lines.Any(line => !Enum.IsDefined(line.Unit) || !ProductMeasure.AnyIn(line.Unit).Allows(line.Quantity))
            ? $"Enter a quantity up to {CallLimits.MaxOrderQuantity}, in whole numbers for Each."
        : null;
}

/// <summary>Says that the location orders one product instead of another. See <see cref="OrderReplacement" />.</summary>
internal readonly record struct ReplacedProduct(Guid ProductId, Guid ReplacementId);

/// <summary>
///     A competitor note on a submitted call. ProductIds has products only when Link says so, and the same goes for
///     CategoryId and RangeId.
/// </summary>
internal sealed record CompetitorNoteEntry(
    string Text, CompetitorNoteLink Link, IReadOnlyList<Guid> ProductIds, int? CategoryId, int? RangeId = null)
{
    /// <summary>Whether a saved note says the same.</summary>
    public bool IsSavedAs(CompetitorNote note) =>
        IsSavedAs(note.Text, note.Link, note.Products.Select(product => product.ProductId), note.CategoryId, note.RangeId);

    /// <summary>Whether a saved note with these values says the same.</summary>
    public bool IsSavedAs(
        string text, CompetitorNoteLink link, IEnumerable<Guid> productIds, int? categoryId, int? rangeId) =>
        (Text, Link, CategoryId, RangeId) == (text, link, categoryId, rangeId) &&
        productIds.ToHashSet().SetEquals(ProductIds);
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

    /// <summary>
    ///     Set when the rep recorded the call on a tablet and sends it now. It is then judged by how things were when they
    ///     recorded it.
    /// </summary>
    public OfflineCapture? Captured { get; init; }

    /// <summary>
    ///     The submission id of the prospect that the rep recorded the call at with a tablet, which need not have known a
    ///     location for it. Null for a call at a location.
    /// </summary>
    public Guid? ProspectId { get; init; }
}

/// <summary>When a rep recorded something on a tablet, by its own clock, and what the tablet knew.</summary>
/// <param name="SnapshotId">The snapshot that it had when they began.</param>
internal sealed record OfflineCapture(Guid SnapshotId, DateTimeOffset At);

/// <summary>What was not so any more when something that a rep recorded on a tablet arrived.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaptureChange>))]
internal enum CaptureChange
{
    /// <summary>The rep can't work at the location now.</summary>
    LocationReassigned = 1,

    /// <summary>The location is closed for good.</summary>
    LocationClosed,

    /// <summary>
    ///     The call did not complete the one-off or a campaign's visit that it would have completed, because that was
    ///     made, missed or cancelled already. Or the rep moved a visit that was made or missed already.
    /// </summary>
    VisitSettled,

    /// <summary>
    ///     The rep has given more free of charge in the month than they may, with what the order gives. Something else took
    ///     from the allowance in the meantime.
    /// </summary>
    OverFreeAllowance,

    /// <summary>
    ///     The prospect does not come from the lead that the rep visited, because that was closed or converted already, or
    ///     never arrived. Or the rep followed up or closed a lead that was closed or converted already.
    /// </summary>
    LeadSettled,

    /// <summary>Someone took a position at the location after this one, so that is still where it is.</summary>
    PositionReplaced,

    /// <summary>The rep chose another day for the visit on the website after they moved it, so that one counts.</summary>
    VisitMovedLater,

    /// <summary>The rep had a multi-branch order there on the website, and this one was added to it.</summary>
    OrderMerged,

    /// <summary>Some of the branches that a multi-branch order is for are closed for good or left the chain.</summary>
    BranchesLeft,

    /// <summary>
    ///     The customer's request for another invitation was answered already, so none was sent for this. Or the contact had an
    ///     account or a request for one already.
    /// </summary>
    RequestSettled,

    /// <summary>
    ///     No invitation was sent, because the location is not the rep's or is closed for good, or the contact left it. Or no
    ///     account was requested, because the location is closed for good or the contact can't order there.
    /// </summary>
    CannotInvite,

    /// <summary>The rep chose another sequence for the day on the website after this one, so that one counts.</summary>
    SequencedLater,

    /// <summary>The day that the rep put in sequence is not today any more, so there is nothing to change.</summary>
    DayPassed,

    /// <summary>The rep followed up the lead on the website after they closed it here, so it stays open.</summary>
    LeadFollowedUp,

    /// <summary>
    ///     Head Office had closed the prospect as a duplicate, so nothing about it changed. A call or an order there was
    ///     saved for what the prospect turned out to be.
    /// </summary>
    ProspectClosed,

    /// <summary>The prospect had become a customer, so only details that were missing were added.</summary>
    ProspectConverted,

    /// <summary>Some of the prospect's details were changed since the rep saw them, and those stay.</summary>
    DetailsKept,

    /// <summary>The rep chose another susceptibility on the website after this one, and that one is current.</summary>
    RatedLater,

    /// <summary>
    ///     The rep said on the website that they told the customer what was not supplied, after they took that back here.
    /// </summary>
    ToldLater,

    /// <summary>
    ///     Someone changed or ended the location's temporary closure since the rep's tablet knew of it, and that counts.
    /// </summary>
    ClosureChanged,

    /// <summary>The visit got other minutes since the rep's tablet knew of it, and those count.</summary>
    MinutesChanged
}

/// <summary>A whole range that a rep asks Head Office to assign to a chain or to remove from it.</summary>
internal readonly record struct RangeChange(int RangeId, RangeChangeKind Kind);

/// <summary>A range that a call at a Master Location can propose a change for, or could until one was proposed.</summary>
/// <param name="IsAgreed">Whether the chain has it now, so that it can be removed.</param>
/// <param name="CanAdd">Whether it is an active range that the chain does not have. Otherwise it can't be assigned.</param>
/// <param name="IsWaiting">Whether Head Office has still to decide a change for it here. Until then nobody can propose another.</param>
internal sealed record ReviewedRange(int Id, string Name, bool IsArchived, bool IsAgreed, bool CanAdd, bool IsWaiting)
{
    public RangeChange? AllowedChange() => IsWaiting ? null
        : IsAgreed ? new RangeChange(Id, RangeChangeKind.Remove)
        : CanAdd ? new RangeChange(Id, RangeChangeKind.Assign)
        : null;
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
    ///     A product, a category or a range does not exist, or the rep may not see it now, or a product on the order is
    ///     not on sale now, or a range is archived.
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
    RangesChanged,

    /// <summary>The snapshot that the call names is not the rep's, or the location was not in it.</summary>
    NotInSnapshot
}

internal readonly record struct SaveCallResult(SaveCallStatus Status, int? CallId = null);

/// <summary>Records what a rep did on a call.</summary>
internal sealed class CallStore(
    OrderingDbContext db, CoverageStore coverage, RepProductStore products, TimeProvider timeProvider,
    SnapshotReader? snapshots = null)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>
    ///     Records a call at an open location that is assigned to the rep now, with a draft of what it ordered. Submitting the same call again returns the first
    ///     one, even if the location was closed, or it or a product was taken from the rep, since. A product's unit, minimum or
    ///     step can change while the rep records the call. The call is saved with what they entered, and a draft that
    ///     no longer fits cannot be submitted. A visit completes every recurring visit that the location is waiting for,
    ///     and those of campaigns with an outcome that does so. One that was for a single one-off completes that instead of
    ///     the recurring visits. A call from a tablet is saved whatever happened to the location, the products or the visits
    ///     since the snapshot that it names, and counts for the moment when the rep recorded it.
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

        (SaveCallResult? failure, DateTimeOffset capturedAt) =
            await ValidateBeforeSaveAsync(locationId, repId, submission, originalId, cancellationToken);
        if (failure is not null)
            return failure.Value;

        List<Guid> visibleReplaced = await ReadVisibleReplacedAsync(repId, submission, cancellationToken);
        return await PersistCallAsync(
            locationId, repId, submission, originalId, capturedAt, visibleReplaced, cancellationToken);
    }

    private async Task<(SaveCallResult? Failure, DateTimeOffset CapturedAt)> ValidateBeforeSaveAsync(
        int locationId, string repId, CallSubmission submission, int? originalId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (submission.Captured is { } captured)
        {
            SnapshotEntry? snapshot = await (snapshots?.ReadAsync(db, captured.SnapshotId, repId, cancellationToken)
                ?? SnapshotReader.LoadAsync(db, captured.SnapshotId, repId, cancellationToken, SnapshotFacts.Unpack));
            if (snapshot is null || (submission.ProspectId is null && !snapshot.ContainsLocation(locationId)))
                return (new SaveCallResult(SaveCallStatus.NotInSnapshot), now);
            if (submission.RangeChanges.Count > 0 &&
                !CouldPropose(snapshot.Facts, locationId, submission.RangeChanges))
                return (new SaveCallResult(SaveCallStatus.RangesChanged), now);
            now = captured.Clamp(snapshot.TakenAtUtc, now);
        }
        else if (!await coverage.IsAssignedAsync(locationId, repId, cancellationToken))
            return (new SaveCallResult(SaveCallStatus.NotAssigned), now);
        else if (await db.IsClosedForGoodAsync(locationId, cancellationToken))
            return (new SaveCallResult(SaveCallStatus.LocationClosed), now);

        if (submission.FollowUpOf is not null && originalId is null)
            return (new SaveCallResult(SaveCallStatus.OriginalNotFound), now);

        Guid[] productIds =
        [
            .. submission.Stock.Select(line => line.ProductId)
                .Union(submission.Order.Select(line => line.ProductId))
                .Union(submission.CompetitorNotes.SelectMany(note => note.ProductIds))
        ];
        return !await CanRecordAsync(repId, submission, productIds, cancellationToken)
            ? (new SaveCallResult(SaveCallStatus.ProductUnavailable), now)
            : (null, now);
    }

    // One that the rep may no longer see is left out, because the order no longer shows it either.
    private async Task<List<Guid>> ReadVisibleReplacedAsync(
        string repId, CallSubmission submission, CancellationToken cancellationToken)
    {
        Guid[] replacedIds = [.. submission.Replaced.Select(replaced => replaced.ProductId).Distinct()];
        return replacedIds.Length == 0
            ? []
            : await products.VisibleTo(repId).Where(item => replacedIds.Contains(item.Id))
                .Select(item => item.Id)
                .ToListAsync(cancellationToken);
    }

    // Two copies of one submission can arrive together. The index lets one in, and the other finds it.
    private Task<SaveCallResult> PersistCallAsync(
        int locationId,
        string repId,
        CallSubmission submission,
        int? originalId,
        DateTimeOffset capturedAt,
        List<Guid> visibleReplaced,
        CancellationToken cancellationToken) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            DateOnly today = submission.Captured is null ? _calendar.Today : BusinessCalendar.DayOf(capturedAt);
            List<VisitOutcome>? outcomes = await ReadOutcomesAsync(locationId, today, submission, cancellation);
            if (outcomes is null)
                return await FindSavedAsync(locationId, repId, submission, originalId, cancellation) ??
                    new SaveCallResult(SaveCallStatus.VisitChanged);

            // The first copy of this submission can have proposed the same just now.
            if (submission.Captured is null && !await CanProposeAsync(locationId, repId, submission.RangeChanges, cancellation))
                return await FindSavedAsync(locationId, repId, submission, originalId, cancellation) ??
                    new SaveCallResult(SaveCallStatus.RangesChanged);

            Call call = NewCall(locationId, repId, submission, originalId, capturedAt, visibleReplaced, outcomes);
            SaveCallResult? other = null;
            if (!await db.TryInsertAsync(
                    call,
                    async () => (other = await FindSavedAsync(
                        locationId, repId, submission, originalId, cancellation)) is not null,
                    cancellation))
                return other!.Value;

            await CompleteInPersonVisitsAsync(call, locationId, today, outcomes, cancellation);
            return new SaveCallResult(SaveCallStatus.Saved, call.Id);
        }, cancellationToken);

    // A phone call is not a visit, so the location still waits for one.
    private async Task CompleteInPersonVisitsAsync(
        Call call, int locationId, DateOnly today, List<VisitOutcome> outcomes, CancellationToken cancellationToken)
    {
        if (call.Channel != CallChannel.InPerson)
            return;

        await db.VisitsMadeOn(locationId, today, call.OneOffVisitId).CompleteAsync(call.Id, cancellationToken);
        int[] completed = [.. outcomes.Where(outcome => outcome.CompletesVisit).Select(outcome => outcome.VisitDueId)];
        if (completed.Length > 0)
            await db.CampaignVisitsOn(locationId, today).Where(due => completed.Contains(due.Id))
                .CompleteAsync(call.Id, cancellationToken);
    }

    private sealed record VisitOutcome(int VisitDueId, int OutcomeId, bool CompletesVisit);

    private async Task<List<VisitOutcome>?> ReadOutcomesAsync(
        int locationId, DateOnly today, CallSubmission submission, CancellationToken cancellation)
    {
        // What a rep recorded on a tablet stays on the call, also when the visit was settled in the meantime.
        IQueryable<VisitDue> campaignVisits = db.CampaignVisitsOn(locationId, today);
        IQueryable<VisitDue> oneOffVisits = db.OneOffVisitsOn(locationId, today);
        if (submission.Captured is not null)
        {
            campaignVisits = db.VisitDues.Where(due => due.LocationId == locationId && due.CampaignId != null);
            oneOffVisits = db.VisitDues.Where(due => due.LocationId == locationId).WhereSingleOneOff();
        }

        var outcomes = submission.OutcomeIds.Count == 0
            ? []
            : await campaignVisits
                .Join(
                    db.CampaignOutcomes.Where(outcome => submission.OutcomeIds.Contains(outcome.Id)),
                    due => due.CampaignId,
                    outcome => outcome.CampaignId,
                    (due, outcome) => new VisitOutcome(due.Id, outcome.Id, outcome.CompletesVisit))
                .ToListAsync(cancellation);

        // The first copy of this submission can have completed the visit just now.
        if (outcomes.Count != submission.OutcomeIds.Count ||
            outcomes.DistinctBy(outcome => outcome.VisitDueId).Count() != outcomes.Count ||
            (submission.OneOffVisitId is { } oneOffId &&
                !await oneOffVisits.AnyAsync(due => due.Id == oneOffId, cancellation)))
            return null;

        return outcomes;
    }

    // Every retry needs a fresh graph. An earlier insert can have left assigned ids on unsaved rows.
    // The rep is saved already, because what gives them the location refers to them.
    private static Call NewCall(
        int locationId, string repId, CallSubmission submission, int? originalId, DateTimeOffset now,
        List<Guid> visibleReplaced, List<VisitOutcome> outcomes) => new()
    {
        SubmissionId = submission.SubmissionId,
        LocationId = locationId,
        RepId = repId,
        FollowUpOfId = originalId,
        OneOffVisitId = submission.OneOffVisitId,
        Channel = submission.Channel,
        CapturedAtUtc = now,
        SnapshotId = submission.Captured?.SnapshotId,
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
                CategoryId = note.CategoryId,
                RangeId = note.RangeId
            })
        ],
        Outcomes =
        [
            .. outcomes.Select(outcome => new CallOutcome
            {
                VisitDueId = outcome.VisitDueId, OutcomeId = outcome.OutcomeId
            })
        ],
        RangeProposal = NewRangeProposal(submission),
        Orders = NewDraftOrders(locationId, repId, submission, now, visibleReplaced)
    };

    private static LocationOrder[] NewDraftOrders(
        int locationId, string repId, CallSubmission submission, DateTimeOffset now, List<Guid> visibleReplaced) =>
        submission.Order.Count == 0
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

    private static RangeProposal? NewRangeProposal(CallSubmission submission) =>
        submission.RangeChanges.Count == 0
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
            };

    private async Task<bool> CanRecordAsync(
        string repId, CallSubmission submission, Guid[] productIds, CancellationToken cancellationToken)
    {
        // The rep could see them when they recorded the call.
        if (submission.Captured is not null)
            return await products.ExistAsync(productIds, submission.CompetitorNotes, cancellationToken);

        Dictionary<Guid, RepProduct> visible = (await products.ReadAsync(repId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        return visible.Count == productIds.Length &&
            submission.Order.All(line => visible[line.ProductId].IsOrderable) &&
            await products.CanLinkNotesAsync(repId, submission.CompetitorNotes, cancellationToken);
    }

    /// <summary>Says what changed between recording a saved call on a tablet and now, so that the rep can be told.</summary>
    public async Task<IReadOnlyList<CaptureChange>> ReadChangesAsync(
        int callId, string repId, CancellationToken cancellationToken = default)
    {
        var call = await db.Calls.AsNoTracking()
            .Where(c => c.Id == callId)
            .Select(c => new
            {
                c.LocationId,
                IsVisitSettled = c.Channel == CallChannel.InPerson && db.VisitDues.Any(due => due.CallId != callId &&
                    (due.Id == c.OneOffVisitId || c.Outcomes.Any(o => o.VisitDueId == due.Id && o.Outcome.CompletesVisit)))
            })
            .SingleAsync(cancellationToken);
        List<CaptureChange> changes = [];
        if (!await coverage.IsAssignedAsync(call.LocationId, repId, cancellationToken))
            changes.Add(CaptureChange.LocationReassigned);
        if (await db.IsClosedForGoodAsync(call.LocationId, cancellationToken))
            changes.Add(CaptureChange.LocationClosed);
        if (call.IsVisitSettled)
            changes.Add(CaptureChange.VisitSettled);
        return changes;
    }

    /// <summary>
    ///     Lists the ranges of a chain and the active ones that it could have, by name. The list is empty when the location
    ///     is not a Master Location. Returns null when it is not assigned to the rep now.
    /// </summary>
    public async Task<IReadOnlyList<ReviewedRange>?> ReadReviewedRangesAsync(
        int locationId, string repId, CancellationToken cancellationToken = default) =>
        await coverage.IsAssignedAsync(locationId, repId, cancellationToken)
            ? [.. (await ReadChainReviewsAsync([locationId], repId, cancellationToken))[locationId]]
            : null;

    /// <summary>Reads all the requested chains together. The caller has checked the rep's access to the locations.</summary>
    public async Task<ILookup<int, ReviewedRange>> ReadChainReviewsAsync(
        int[] locationIds, string repId, CancellationToken cancellationToken)
    {
        IQueryable<ProductRange> active = products.RangesOf(repId);
        var reviews =
            from master in db.Locations.AsNoTracking()
            where locationIds.Contains(master.Id) && db.Locations.Any(branch => branch.MasterLocationId == master.Id)
            from range in products.NameableTo(repId)
            let agreed = db.AgreedRanges.Any(a => a.MasterLocationId == master.Id && a.RangeId == range.Id)
            where agreed || active.Any(a => a.Id == range.Id)
            orderby range.NormalizedName, range.Id
            select new
            {
                master.Id,
                Range = new ReviewedRange(range.Id, range.Name, range.IsArchived, agreed, !agreed,
                    db.RangeProposals.Any(proposal => proposal.Call.LocationId == master.Id &&
                        proposal.DecidedAtUtc == null && proposal.Changes.Any(change => change.RangeId == range.Id)))
            };
        return (await reviews.ToListAsync(cancellationToken)).ToLookup(row => row.Id, row => row.Range);
    }

    private async Task<bool> CanProposeAsync(
        int locationId, string repId, IReadOnlyList<RangeChange> changes, CancellationToken cancellationToken)
    {
        if (changes.Count == 0)
            return true;

        ILookup<int, ReviewedRange> reviews = await ReadChainReviewsAsync([locationId], repId, cancellationToken);
        Dictionary<int, ReviewedRange> ranges = reviews[locationId].ToDictionary(range => range.Id);
        return changes.All(change => ranges.GetValueOrDefault(change.RangeId)?.AllowedChange() == change);
    }

    private static bool CouldPropose(SnapshotFacts? facts, int locationId, IReadOnlyList<RangeChange> changes) =>
        facts is not null && facts.RangeChanges.TryGetValue(locationId, out RangeChange[]? allowed) &&
        changes.All(allowed.Contains);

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

        IQueryable<VisitDue> waiting = db.CampaignVisitsOn(locationId, _calendar.Today);
        return await DescribeCampaigns(
                db.VisitDues.Where(due => waiting.Any(visit => visit.Id == due.Id) ||
                    (due.LocationId == locationId && db.CampaignOutcomes.Any(outcome =>
                        outcome.CampaignId == due.CampaignId && chosenIds.Contains(outcome.Id)))),
                repId)
            .Select(row => row.Campaign)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    ///     Lists the campaigns of each of these locations that a call there today can have an outcome for. The caller knows
    ///     that the locations are the rep's.
    /// </summary>
    public async Task<ILookup<int, CallCampaign>> ReadWaitingCampaignsAsync(
        IReadOnlyCollection<int> locationIds, string repId, CancellationToken cancellationToken) =>
        (await DescribeCampaigns(
                db.CampaignVisitsOn(_calendar.Today).Where(due => locationIds.Contains(due.LocationId)), repId)
            .ToListAsync(cancellationToken))
        .ToLookup(row => row.LocationId, row => row.Campaign);

    private IQueryable<LocationCampaign> DescribeCampaigns(IQueryable<VisitDue> visits, string repId)
    {
        DateOnly today = _calendar.Today;
        IQueryable<VisitDue> waiting = db.CampaignVisitsOn(today);
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        return visits.AsNoTracking()
            .OrderBy(due => due.EndsOn)
            .ThenBy(due => due.Id)
            .Select(due => new LocationCampaign(due.LocationId, new CallCampaign(
                campaigns.First(campaign => campaign.Id == due.CampaignId),
                due.EndsOn,
                due.EndsOn < today,
                due.RoutedToId != repId ? due.RoutedTo!.Name : null,
                waiting.Any(visit => visit.Id == due.Id),
                db.CampaignOutcomes.Where(outcome => outcome.CampaignId == due.CampaignId)
                    .OrderBy(outcome => outcome.Position)
                    .Select(outcome => new CampaignOutcomeSummary(outcome.Id, outcome.Name, outcome.CompletesVisit))
                    .ToList())));
    }

    private sealed record LocationCampaign(int LocationId, CallCampaign Campaign);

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

        IQueryable<VisitDue> waiting = db.OneOffVisitsOn(locationId, _calendar.Today);
        return await DescribeOneOffs(
                db.VisitDues.Where(due => due.LocationId == locationId &&
                    (waiting.Any(visit => visit.Id == due.Id) || due.Id == chosenId)),
                repId)
            .Select(row => row.OneOff)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    ///     Lists the single one-offs of each of these locations that a call there today can be for. The caller knows that
    ///     the locations are the rep's.
    /// </summary>
    public async Task<ILookup<int, CallOneOff>> ReadWaitingOneOffsAsync(
        IReadOnlyCollection<int> locationIds, string repId, CancellationToken cancellationToken) =>
        (await DescribeOneOffs(
                db.OneOffVisitsOn(_calendar.Today).Where(due => locationIds.Contains(due.LocationId)), repId)
            .ToListAsync(cancellationToken))
        .ToLookup(row => row.LocationId, row => row.OneOff);

    private IQueryable<LocationOneOff> DescribeOneOffs(IQueryable<VisitDue> visits, string repId)
    {
        DateOnly today = _calendar.Today;
        IQueryable<VisitDue> waiting = db.OneOffVisitsOn(today);
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        return visits.AsNoTracking()
            .WhereSingleOneOff()
            .OrderBy(due => due.EndsOn)
            .ThenBy(due => due.Id)
            .Select(due => new LocationOneOff(due.LocationId, new CallOneOff(
                oneOffs.First(oneOff => oneOff.Id == due.Id),
                due.EndsOn,
                due.EndsOn < today,
                due.RoutedToId != repId ? due.RoutedTo!.Name : null,
                waiting.Any(visit => visit.Id == due.Id))));
    }

    private sealed record LocationOneOff(int LocationId, CallOneOff OneOff);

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

        // A tablet sends a call again only when the reply was lost, and by then the rep may have corrected it on the website.
        if (call.Revision > 0 && call.SnapshotId is { } snapshotId && snapshotId == submission.Captured?.SnapshotId)
            return new SaveCallResult(SaveCallStatus.Saved, call.Id);

        return Matches(call, locationId, submission, originalId)
            ? new SaveCallResult(SaveCallStatus.Saved, call.Id)
            : new SaveCallResult(SaveCallStatus.SavedDifferently);
    }

    private static bool Matches(Call call, int locationId, CallSubmission submission, int? originalId) =>
        (call.LocationId, call.FollowUpOfId, call.Channel, call.OneOffVisitId, call.PitchNotes) ==
        (locationId, originalId, submission.Channel, submission.OneOffVisitId, submission.PitchNotes) &&
        call.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
            .ToHashSet().SetEquals(submission.Stock) &&
        MatchesNotes(call, submission) &&
        call.Outcomes.Select(outcome => outcome.OutcomeId).ToHashSet().SetEquals(submission.OutcomeIds) &&
        (call.RangeProposal?.Changes ?? []).Select(change => new RangeChange(change.RangeId, change.Kind))
            .ToHashSet().SetEquals(submission.RangeChanges) &&
        MatchesOrder(call, submission);

    private static bool MatchesNotes(Call call, CallSubmission submission) =>
        call.CompetitorNotes.Count == submission.CompetitorNotes.Count &&
        call.CompetitorNotes.OrderBy(note => note.Number).Zip(submission.CompetitorNotes)
            .All(pair => pair.Second.IsSavedAs(pair.First));

    // What was ordered on a call from a tablet comes by itself, and may have arrived before the call does again.
    private static bool MatchesOrder(Call call, CallSubmission submission) =>
        submission.Captured is not null ||
        call.Orders.SelectMany(order => order.Lines)
            .Where(line => !line.IsReward)
            .Select(line => new OrderEntry(line.ProductId, line.Quantity, line.Unit))
            .ToHashSet().SetEquals(submission.Order);
}
