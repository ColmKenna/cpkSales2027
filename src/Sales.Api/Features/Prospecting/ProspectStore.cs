using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>A prospect as a rep entered it, already checked by <see cref="ProspectEndpoints" />.</summary>
/// <param name="LeadId">The lead that they visited, or null when they walked in without one.</param>
/// <param name="SusceptibilityNotes">Why they chose it, or null.</param>
internal sealed record ProspectEntry(
    Guid SubmissionId,
    int? LeadId,
    string Name,
    int TownId,
    Susceptibility Susceptibility,
    string? SusceptibilityNotes,
    string? Notes)
{
    /// <summary>What it sells, in the order that the rep wrote it.</summary>
    public IReadOnlyList<CompetitorNoteEntry> Sells { get; init; } = [];

    /// <summary>What the rep's device read in the shop, or null.</summary>
    public PositionReading? Position { get; init; }

    /// <summary>
    ///     Set when the rep saved it on a tablet and sends it now. It is then judged by how things were when they saved it.
    /// </summary>
    public OfflineCapture? Captured { get; init; }

    /// <summary>On a tablet, the <see cref="Lead.SubmissionId" /> of the lead that they visited, or null.</summary>
    public Guid? LeadSubmissionId { get; init; }

    /// <summary>Whether a saved prospect says the same.</summary>
    public bool IsSavedAs(Prospect prospect) =>
        (Captured is null ? prospect.LeadId == LeadId : prospect.LeadId is null || prospect.LeadId == LeadId) &&
        (Name, TownId, Notes, Position) == (prospect.Name, prospect.TownId, prospect.Notes, prospect.Position) &&
        prospect.SusceptibilityRatings.MinBy(rating => rating.Id) is { } first &&
        (first.Susceptibility, first.Notes) == (Susceptibility, SusceptibilityNotes) &&
        prospect.SellingNotes.Count == Sells.Count &&
        prospect.SellingNotes.OrderBy(note => note.Number).Zip(Sells).All(pair => pair.Second.IsSavedAs(
            pair.First.Text, pair.First.Link, pair.First.Products.Select(product => product.ProductId),
            pair.First.CategoryId, pair.First.RangeId));
}

internal sealed record ProspectSummary(int Id, string Name, TownSummary Town);

/// <summary>A prospect in the rep's own list.</summary>
/// <param name="Susceptibility">What the rep thought last. Null when they were not asked.</param>
/// <param name="SavedOn">The day in Ireland on which the rep saved it.</param>
/// <param name="ToComplete">What the rep still has to add.</param>
/// <param name="Outcome">How Head Office closed it as a duplicate, or null while the rep can go on with it.</param>
/// <param name="HasMerged">Whether another prospect was merged into it.</param>
internal sealed record RepProspect(
    int Id,
    string Name,
    TownSummary Town,
    Susceptibility? Susceptibility,
    DateOnly SavedOn,
    IReadOnlyList<ProspectDetail> ToComplete,
    ProspectOutcome? Outcome = null,
    bool HasMerged = false)
{
    /// <summary>The day in Ireland on which an accepted order made it a customer, or null.</summary>
    public DateOnly? CustomerSince { get; init; }
}

/// <summary>How Head Office closed a prospect as a duplicate, as far as whoever reads it may know.</summary>
/// <param name="DecidedOn">In Ireland.</param>
/// <param name="RepName">
///     Who has the location that was kept, or the prospect that goes on. Null when nobody has it, or when their name is not
///     known.
/// </param>
/// <param name="IsOwn">Whether that is the rep who saved this prospect.</param>
/// <param name="Customer">Null for another rep's location, which this rep must not find out about.</param>
/// <param name="LastOrderedOn">When a location that was handed over last ordered before that.</param>
/// <param name="MergedInto">The prospect that goes on.</param>
internal sealed record ProspectOutcome(
    DuplicateOutcome Outcome,
    DateOnly DecidedOn,
    string? RepName,
    bool IsOwn,
    CustomerSummary? Customer,
    LocationSummary? Location,
    DateOnly? LastOrderedOn,
    ProspectSummary? MergedInto);

/// <summary>What one rep wrote about a prospect. One that others were merged into has several.</summary>
/// <param name="RepName">Null when it is not known.</param>
/// <param name="IsOwn">Whether whoever reads it wrote it.</param>
/// <param name="Rating">The latest, or null when the rep was not asked.</param>
internal sealed record ProspectVisit(
    int ProspectId,
    string Name,
    string? RepName,
    bool IsOwn,
    DateOnly SavedOn,
    ProspectRating? Rating,
    IReadOnlyList<SavedCompetitorNote> Sells,
    string? Notes,
    PositionReading? Position);

/// <summary>What the rep adds after the visit, already checked by <see cref="ProspectEndpoints" />. Each is null until then.</summary>
internal sealed record ProspectDetails(string? Address, string? MainContact, int? LocationTypeId);

/// <param name="RatedOn">The day in Ireland on which the rep thought so.</param>
internal sealed record ProspectRating(Susceptibility Susceptibility, string? Notes, DateOnly RatedOn);

/// <summary>All that the rep saved about a prospect.</summary>
/// <param name="Revision">Which version of the details this is. Changing them needs it.</param>
/// <param name="Ratings">Latest first. Empty for a prospect that was saved before reps were asked.</param>
/// <param name="ToComplete">What the rep still has to add.</param>
/// <param name="LocationTypes">Those to choose from: the active ones, and the one that it has.</param>
internal sealed record ProspectRecord(
    int Id,
    int Revision,
    string Name,
    TownSummary Town,
    DateOnly SavedOn,
    ProspectDetails Details,
    IReadOnlyList<ProspectRating> Ratings,
    IReadOnlyList<SavedCompetitorNote> Sells,
    string? Notes,
    PositionReading? Position,
    IReadOnlyList<ProspectDetail> ToComplete,
    IReadOnlyList<TypeChoice> LocationTypes)
{
    /// <summary>How Head Office closed it as a duplicate. Nothing about it can be changed then.</summary>
    public ProspectOutcome? Outcome { get; init; }

    /// <summary>
    ///     The day in Ireland on which an accepted order made it a customer, or null. The rep can then still add details that
    ///     are missing, and change nothing else.
    /// </summary>
    public DateOnly? CustomerSince { get; init; }

    /// <summary>Where its calls and orders are, or null while there were none.</summary>
    public int? LocationId { get; init; }

    /// <summary>What was written about the prospects that were merged into it, oldest first.</summary>
    public IReadOnlyList<ProspectVisit> Merged { get; init; } = [];
}

/// <summary>A prospect as its rep's tablet shows it, mostly one that they can go on with.</summary>
/// <param name="SubmissionId">See <see cref="Prospect.SubmissionId" />. The tablet can have captured the prospect itself.</param>
/// <param name="Ratings">Latest first. Empty for a prospect that was saved before reps were asked.</param>
/// <param name="Sells">What it sells, in the rep's words. Apps from before SellingNotes show only this.</param>
internal sealed record OpenProspect(
    Guid SubmissionId,
    string Name,
    TownSummary Town,
    DateOnly SavedOn,
    ProspectDetails Details,
    IReadOnlyList<ProspectRating> Ratings,
    IReadOnlyList<string> Sells,
    string? Notes,
    PositionReading? Position)
{
    /// <summary>Whether it has a location for calls and orders. That can be somebody else's by now.</summary>
    public bool HasLocation { get; init; }

    /// <summary>What it sells, with what each note is linked to.</summary>
    public IReadOnlyList<SavedCompetitorNote> SellingNotes { get; init; } = [];

    /// <summary>What was written about the prospects that were merged into it, oldest first.</summary>
    public IReadOnlyList<ProspectVisit> Merged { get; init; } = [];
}

/// <summary>A prospect that its rep can't go on with any more, as their tablet shows it.</summary>
/// <param name="SettledOn">The day in Ireland on which it became a customer, or Head Office closed it.</param>
/// <param name="Outcome">
///     How Head Office closed it, or null when it became a customer. It names the prospect that goes on only when that is
///     the rep's own.
/// </param>
/// <param name="MergedIntoId">The <see cref="Prospect.SubmissionId" /> of that one, or null.</param>
internal sealed record SettledProspect(
    OpenProspect Prospect, DateOnly SettledOn, ProspectOutcome? Outcome, Guid? MergedIntoId);

/// <param name="Latest">Latest first.</param>
/// <param name="HasEarlier">Whether there are more than those.</param>
internal sealed record SettledProspects(IReadOnlyList<SettledProspect> Latest, bool HasEarlier);

/// <summary>What a rep changed about a prospect with a tablet, already checked by <see cref="ProspectEndpoints" />.</summary>
/// <param name="ProspectSubmissionId">See <see cref="Prospect.SubmissionId" />.</param>
/// <param name="Seen">The details that the tablet had when the rep changed them.</param>
/// <param name="Chosen">The details after that.</param>
/// <param name="Susceptibility">Null when the rep did not change it.</param>
/// <param name="SusceptibilityNotes">Why they chose it, or null.</param>
internal sealed record ProspectUpdate(
    Guid ProspectSubmissionId,
    ProspectDetails Seen,
    ProspectDetails Chosen,
    Susceptibility? Susceptibility,
    string? SusceptibilityNotes,
    OfflineCapture Captured);

internal enum UpdateProspectStatus
{
    Saved,

    /// <summary>The snapshot that the update names is not the rep's.</summary>
    NotInSnapshot,

    /// <summary>The rep has no such prospect.</summary>
    NotFound,

    /// <summary>Head Office deleted the location type.</summary>
    TypeNotFound
}

/// <param name="Saved">Has a value when it was saved.</param>
internal readonly record struct UpdateProspectResult(UpdateProspectStatus Status, SavedCapture? Saved = null);

/// <param name="ToComplete">What the rep still has to add after the change.</param>
internal sealed record ProspectProgress(IReadOnlyList<ProspectDetail> ToComplete);

internal enum CompleteProspectStatus
{
    Saved,

    /// <summary>The rep has no such prospect.</summary>
    NotFound,

    /// <summary>There is no such location type, or it is archived and not the one that the prospect has.</summary>
    TypeNotAvailable,

    /// <summary>The details were changed since the caller read them.</summary>
    DetailsChanged,

    /// <summary>
    ///     Head Office closed it as a duplicate, or it became a customer and the change is to something that it had already.
    /// </summary>
    Closed
}

internal readonly record struct CompleteProspectResult(CompleteProspectStatus Status, ProspectProgress? Progress = null);

/// <summary>What a new prospect starts from.</summary>
/// <param name="Lead">The lead that the rep is visiting. Only an active or stale one can become a prospect.</param>
/// <param name="Towns">The towns that the lead's text ends with, such as "New chemist, Main Street Arklow".</param>
internal sealed record ProspectStart(LeadSummary Lead, TownMatches Towns);

internal enum CreateProspectStatus
{
    Created,

    /// <summary>The rep has no such lead.</summary>
    LeadNotFound,

    /// <summary>There is no such town, or it is archived.</summary>
    TownNotFound,

    /// <summary>A product or a category that it is linked to does not exist, or the rep may not see it now.</summary>
    ProductUnavailable,

    /// <summary>The snapshot that the prospect names is not the rep's.</summary>
    NotInSnapshot,

    /// <summary>
    ///     The lead is scheduled, dead or converted, or the submission id belongs to a prospect that says something else.
    /// </summary>
    Refused
}

/// <param name="IsWithoutLead">Whether the rep visited a lead with a tablet that this could not convert.</param>
internal readonly record struct CreateProspectResult(
    CreateProspectStatus Status, ProspectSummary? Prospect = null, bool IsWithoutLead = false);

/// <summary>Keeps each rep's own prospects, with or without a lead that they came from.</summary>
internal sealed class ProspectStore(
    OrderingDbContext db, TimeProvider timeProvider, LeadStore leads, GeographyStore geography, RepProductStore products)
{
    /// <summary>How many prospects that the rep can't go on with a tablet gets.</summary>
    public const int MaxSettled = 50;

    /// <summary>Lists the rep's prospects, newest first.</summary>
    public async Task<IReadOnlyList<RepProspect>> ListAsync(string repId, CancellationToken cancellationToken = default)
    {
        var prospects = await db.Prospects.AsNoTracking()
            .Where(p => p.RepId == repId)
            .OrderByDescending(p => p.Id)
            .Select(p => new
            {
                p.Id,
                p.Name,
                Town = new TownSummary(p.TownId, p.Town.Name, p.Town.County.Name, p.Town.County.Region.Name),
                Susceptibility = p.SusceptibilityRatings.OrderByDescending(rating => rating.RatedAtUtc)
                    .ThenByDescending(rating => rating.Id)
                    .Select(rating => (Susceptibility?)rating.Susceptibility)
                    .FirstOrDefault(),
                p.CreatedAtUtc,
                p.Address,
                p.MainContact,
                p.LocationTypeId,
                p.ConvertedAtUtc,
                HasMerged = db.Prospects.Any(other => other.MergedIntoId == p.Id)
            })
            .ToListAsync(cancellationToken);
        Dictionary<int, ProspectOutcome> outcomes =
            await ReadOutcomesAsync(db.Prospects.Where(p => p.RepId == repId), cancellationToken);
        return prospects.ConvertAll(p => new RepProspect(
            p.Id, p.Name, p.Town, p.Susceptibility, BusinessCalendar.DayOf(p.CreatedAtUtc),
            Prospect.FindMissing(p.Address, p.MainContact, p.LocationTypeId), outcomes.GetValueOrDefault(p.Id), p.HasMerged)
        {
            CustomerSince = p.ConvertedAtUtc is { } since ? BusinessCalendar.DayOf(since) : null
        });
    }

    /// <summary>Returns null when the rep has no such prospect.</summary>
    public async Task<ProspectRecord?> FindAsync(
        string repId, int prospectId, CancellationToken cancellationToken = default)
    {
        Prospect? prospect = await db.Prospects.AsNoTracking()
            .Include(p => p.Town.County.Region)
            .Include(p => p.SusceptibilityRatings)
            .Include(p => p.SellingNotes).ThenInclude(note => note.Products)
            .AsSplitQuery()
            .SingleOrDefaultAsync(p => p.Id == prospectId && p.RepId == repId, cancellationToken);
        if (prospect is null)
            return null;

        List<TypeChoice> types = await db.LocationTypes.AsNoTracking()
            .Where(type => !type.IsArchived || type.Id == prospect.LocationTypeId)
            .OrderBy(type => type.NormalizedName)
            .Select(type => new TypeChoice(type.Id, type.Name, type.IsArchived))
            .ToListAsync(cancellationToken);
        return new ProspectRecord(
            prospect.Id,
            prospect.Revision,
            prospect.Name,
            new TownSummary(
                prospect.TownId, prospect.Town.Name, prospect.Town.County.Name, prospect.Town.County.Region.Name),
            BusinessCalendar.DayOf(prospect.CreatedAtUtc),
            new ProspectDetails(prospect.Address, prospect.MainContact, prospect.LocationTypeId),
            [.. prospect.ListRatings().Select(Describe)],
            await products.DescribeNotesAsync(repId, NotesOf(prospect), cancellationToken),
            prospect.Notes,
            prospect.Position,
            Prospect.FindMissing(prospect.Address, prospect.MainContact, prospect.LocationTypeId),
            types)
        {
            Outcome = (await ReadOutcomesAsync(db.Prospects.Where(p => p.Id == prospectId), cancellationToken))
                .GetValueOrDefault(prospectId),
            CustomerSince = prospect.ConvertedAtUtc is { } since ? BusinessCalendar.DayOf(since) : null,
            LocationId = prospect.LocationId,
            Merged = await ReadVisitsAsync(repId, db.Prospects.Where(p => p.MergedIntoId == prospectId), cancellationToken)
        };
    }

    /// <summary>Reads how Head Office closed those of some prospects that they did, by prospect.</summary>
    public async Task<Dictionary<int, ProspectOutcome>> ReadOutcomesAsync(
        IQueryable<Prospect> prospects, CancellationToken cancellationToken)
    {
        var rows = await prospects.AsNoTracking()
            .Where(p => p.Outcome != null)
            .Select(p => new
            {
                p.Id,
                p.RepId,
                Outcome = p.Outcome!.Value,
                ClosedAtUtc = p.ClosedAtUtc!.Value,
                p.CoveredById,
                CoveredBy = p.CoveredBy!.Name,
                Customer = p.DuplicateOf == null
                    ? null
                    : new CustomerSummary(p.DuplicateOf.CustomerId, p.DuplicateOf.Customer.Name),
                Location = p.DuplicateOf == null
                    ? null
                    : new LocationSummary(
                        p.DuplicateOf.Id,
                        p.DuplicateOf.Name,
                        new TownSummary(
                            p.DuplicateOf.TownId,
                            p.DuplicateOf.Town.Name,
                            p.DuplicateOf.Town.County.Name,
                            p.DuplicateOf.Town.County.Region.Name),
                        p.DuplicateOf.PermanentClosures.Any(c => c.ReopenedAtUtc == null)),
                LastOrderedAtUtc = db.LocationOrders
                    .Where(order => order.LocationId == p.DuplicateOfId && order.State == LocationOrderState.Accepted &&
                        order.AcceptedAtUtc <= p.ClosedAtUtc)
                    .Max(order => (DateTimeOffset?)order.CapturedAtUtc),
                MergedInto = p.MergedInto == null
                    ? null
                    : new ProspectSummary(
                        p.MergedInto.Id,
                        p.MergedInto.Name,
                        new TownSummary(
                            p.MergedInto.TownId,
                            p.MergedInto.Town.Name,
                            p.MergedInto.Town.County.Name,
                            p.MergedInto.Town.County.Region.Name)),
                KeptRepId = p.MergedInto!.RepId,
                KeptRep = db.Reps.Where(rep => rep.Id == p.MergedInto!.RepId).Select(rep => rep.Name).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Id, row =>
        {
            bool isOwn = (row.CoveredById ?? row.KeptRepId) == row.RepId;
            bool isTheirs = isOwn || row.Outcome == DuplicateOutcome.HandedOver;
            return new ProspectOutcome(
                row.Outcome,
                BusinessCalendar.DayOf(row.ClosedAtUtc),
                row.CoveredBy ?? row.KeptRep,
                isOwn,
                isTheirs ? row.Customer : null,
                isTheirs ? row.Location : null,
                row.Outcome == DuplicateOutcome.HandedOver && row.LastOrderedAtUtc is { } orderedAt
                    ? BusinessCalendar.DayOf(orderedAt)
                    : null,
                row.MergedInto);
        });
    }

    /// <summary>Reads what the reps wrote about some prospects, oldest first.</summary>
    /// <param name="repId">Who reads it. Null for Head Office, who may see every product.</param>
    public async Task<IReadOnlyList<ProspectVisit>> ReadVisitsAsync(
        string? repId, IQueryable<Prospect> prospects, CancellationToken cancellationToken) =>
        [.. (await ReadVisitsByProspectAsync(repId, prospects, cancellationToken)).Select(row => row.Visit)];

    private async Task<List<(Prospect Prospect, ProspectVisit Visit)>> ReadVisitsByProspectAsync(
        string? repId, IQueryable<Prospect> prospects, CancellationToken cancellationToken)
    {
        List<Prospect> rows = await prospects.AsNoTracking()
            .Include(p => p.SusceptibilityRatings)
            .Include(p => p.SellingNotes).ThenInclude(note => note.Products)
            .AsSplitQuery()
            .OrderBy(p => p.Id)
            .ToListAsync(cancellationToken);
        string[] repIds = [.. rows.Select(row => row.RepId).Distinct()];
        Dictionary<string, string> names = await db.Reps.AsNoTracking()
            .Where(rep => repIds.Contains(rep.Id))
            .ToDictionaryAsync(rep => rep.Id, rep => rep.Name, cancellationToken);

        ILookup<int, SavedCompetitorNote> notes = await DescribeNotesAsync(repId, rows, cancellationToken);
        return rows.ConvertAll(row => (row, new ProspectVisit(
            row.Id,
            row.Name,
            names.GetValueOrDefault(row.RepId),
            row.RepId == repId,
            BusinessCalendar.DayOf(row.CreatedAtUtc),
            row.ListRatings().FirstOrDefault() is { } latest ? Describe(latest) : null,
            [.. notes[row.Id]],
            row.Notes,
            row.Position)));
    }

    /// <summary>Describes what several prospects sell, by prospect.</summary>
    private Task<ILookup<int, SavedCompetitorNote>> DescribeNotesAsync(
        string? repId, List<Prospect> prospects, CancellationToken cancellationToken) =>
        products.DescribeNotesByIdAsync(
            repId, [.. prospects.SelectMany(NotesOf, (prospect, note) => (prospect.Id, note))], cancellationToken);

    private static ProspectRating Describe(SusceptibilityRating rating) =>
        new(rating.Susceptibility, rating.Notes, BusinessCalendar.DayOf(rating.RatedAtUtc));

    private static LinkedNote[] NotesOf(Prospect prospect) =>
    [
        .. prospect.SellingNotes.OrderBy(note => note.Number).Select(note => new LinkedNote(
            note.Number, note.Text, note.Link, [.. note.Products.Select(product => product.ProductId)], note.CategoryId,
            note.RangeId))
    ];

    /// <summary>
    ///     Replaces the details that a rep adds after the visit. Any of them can still be missing. Saving what is there
    ///     already always works, so sending a change again is safe. Locations and other prospects that have a new address
    ///     already are saved as likely duplicates, for Head Office to decide.
    /// </summary>
    /// <param name="revision">The version that the rep changed, so that a page left open does not undo a later change.</param>
    public Task<CompleteProspectResult> CompleteAsync(
        string repId,
        int prospectId,
        int revision,
        ProspectDetails details,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.Prospects.Include(p => p.Town.County)
                    .SingleOrDefaultAsync(p => p.Id == prospectId && p.RepId == repId, cancellation) is not { } prospect)
                return new CompleteProspectResult(CompleteProspectStatus.NotFound);
            if (prospect.Outcome is not null)
                return new CompleteProspectResult(CompleteProspectStatus.Closed);

            var saved = new ProspectDetails(prospect.Address, prospect.MainContact, prospect.LocationTypeId);
            if (saved != details)
            {
                // What the customer's location has by now is Head Office's to change.
                bool isCustomer = prospect.ConvertedAtUtc is not null;
                if (isCustomer && ChangesWhatIsKnown(saved, details))
                    return new CompleteProspectResult(CompleteProspectStatus.Closed);
                if (prospect.Revision != revision)
                    return new CompleteProspectResult(CompleteProspectStatus.DetailsChanged);
                if (details.LocationTypeId is { } typeId && typeId != saved.LocationTypeId &&
                    !await db.LocationTypes.AnyAsync(type => type.Id == typeId && !type.IsArchived, cancellation))
                    return new CompleteProspectResult(CompleteProspectStatus.TypeNotAvailable);

                await ChangeDetailsAsync(prospect, details, cancellation);
                await db.SaveChangesAsync(cancellation);
            }

            return new CompleteProspectResult(
                CompleteProspectStatus.Saved,
                new ProspectProgress(Prospect.FindMissing(details.Address, details.MainContact, details.LocationTypeId)));
        }, cancellationToken);

    /// <summary>
    ///     Gives a prospect other details, and the location of one that became a customer those that it does not have. The
    ///     caller checked that they may change, and saves them in the same transaction.
    /// </summary>
    private async Task ChangeDetailsAsync(Prospect prospect, ProspectDetails details, CancellationToken cancellationToken)
    {
        bool isCustomer = prospect.ConvertedAtUtc is not null;
        string? known = prospect.Address;
        if (!isCustomer && details.Address is { } address && address != known)
            await AddSameAddressAsync(prospect, address, cancellationToken);
        (prospect.Address, prospect.MainContact, prospect.LocationTypeId) = details;
        prospect.Revision++;
        if (!isCustomer)
            return;

        Location location = await db.Locations.SingleAsync(l => l.Id == prospect.LocationId, cancellationToken);
        // Adding another detail later must not restore an address that Head Office cleared.
        if (known is null && location.Address is null)
        {
            location.Address = details.Address;
            await db.AddSameAddressAsync(location, timeProvider.GetUtcNow(), cancellationToken);
        }
        await db.CompleteLocationAsync(location, details, cancellationToken);
    }

    /// <summary>Whether the new details say something else than the saved ones, and don't only add what was missing.</summary>
    private static bool ChangesWhatIsKnown(ProspectDetails saved, ProspectDetails details) =>
        (saved.Address ?? details.Address) != details.Address ||
        (saved.MainContact ?? details.MainContact) != details.MainContact ||
        (saved.LocationTypeId ?? details.LocationTypeId) != details.LocationTypeId;

    /// <summary>
    ///     Records what the rep thinks of a prospect now, and keeps what they thought before. Nothing is added when it
    ///     is what they thought last, so sending it again is safe. Returns null when the rep has no such prospect, or when
    ///     Head Office closed it as a duplicate or it became a customer.
    /// </summary>
    public Task<ProspectRating?> RateAsync(
        string repId,
        int prospectId,
        Susceptibility susceptibility,
        string? notes,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.Prospects.Include(p => p.SusceptibilityRatings)
                    .SingleOrDefaultAsync(
                        p => p.Id == prospectId && p.RepId == repId && p.Outcome == null && p.ConvertedAtUtc == null,
                        cancellation) is not { } prospect)
                return null;

            SusceptibilityRating? latest = prospect.ListRatings().FirstOrDefault();
            if (latest is null || (latest.Susceptibility, latest.Notes) != (susceptibility, notes))
            {
                latest = new SusceptibilityRating
                {
                    Susceptibility = susceptibility, Notes = notes, RatedAtUtc = timeProvider.GetUtcNow()
                };
                prospect.SusceptibilityRatings.Add(latest);
                await db.SaveChangesAsync(cancellation);
            }

            return new ProspectRating(latest.Susceptibility, latest.Notes, BusinessCalendar.DayOf(latest.RatedAtUtc));
        }, cancellationToken);

    /// <summary>Lists the prospects that the rep can go on with, newest first, for a tablet.</summary>
    public async Task<IReadOnlyList<OpenProspect>> ReadOpenAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        List<Prospect> prospects = await ForTablet(repId)
            .Where(p => p.Outcome == null && p.ConvertedAtUtc == null)
            .OrderByDescending(p => p.CreatedAtUtc)
            .ThenByDescending(p => p.Id)
            .ToListAsync(cancellationToken);
        return await DescribeAsync(repId, prospects, cancellationToken);
    }

    /// <summary>Lists the rep's latest prospects that became customers or that Head Office closed as duplicates.</summary>
    public async Task<SettledProspects> ReadSettledAsync(string repId, CancellationToken cancellationToken = default)
    {
        List<Prospect> prospects = await ForTablet(repId)
            .Include(p => p.MergedInto)
            .Where(p => p.Outcome != null || p.ConvertedAtUtc != null)
            .OrderByDescending(p => p.ClosedAtUtc ?? p.ConvertedAtUtc)
            .ThenByDescending(p => p.Id)
            .Take(MaxSettled + 1)
            .ToListAsync(cancellationToken);
        bool hasEarlier = prospects.Count > MaxSettled;
        if (hasEarlier)
            prospects.RemoveAt(MaxSettled);

        int[] ids = [.. prospects.Select(p => p.Id)];
        Dictionary<int, ProspectOutcome> outcomes =
            await ReadOutcomesAsync(db.Prospects.Where(p => ids.Contains(p.Id)), cancellationToken);
        IReadOnlyList<OpenProspect> described = await DescribeAsync(repId, prospects, cancellationToken);
        return new SettledProspects([.. prospects.Zip(described, Settle)], hasEarlier);

        SettledProspect Settle(Prospect prospect, OpenProspect shown)
        {
            if (!outcomes.TryGetValue(prospect.Id, out ProspectOutcome? outcome))
                return new SettledProspect(shown, BusinessCalendar.DayOf(prospect.ConvertedAtUtc!.Value), null, null);

            Prospect? own = prospect.MergedInto is { } kept && kept.RepId == repId ? kept : null;
            return new SettledProspect(
                shown,
                outcome.DecidedOn,
                own is null ? outcome with { MergedInto = null } : outcome,
                own?.SubmissionId);
        }
    }

    private IQueryable<Prospect> ForTablet(string repId) => db.Prospects.AsNoTracking()
        .Include(p => p.Town.County.Region)
        .Include(p => p.SusceptibilityRatings)
        .Include(p => p.SellingNotes).ThenInclude(note => note.Products)
        .AsSplitQuery()
        .Where(p => p.RepId == repId);

    private async Task<IReadOnlyList<OpenProspect>> DescribeAsync(
        string repId, List<Prospect> prospects, CancellationToken cancellationToken)
    {
        if (prospects.Count == 0)
            return [];

        ILookup<int, SavedCompetitorNote> notes = await DescribeNotesAsync(repId, prospects, cancellationToken);
        int[] ids = [.. prospects.Select(p => p.Id)];
        ILookup<int, ProspectVisit> merged = (await ReadVisitsByProspectAsync(
                repId, db.Prospects.Where(p => p.MergedIntoId != null && ids.Contains(p.MergedIntoId.Value)), cancellationToken))
            .ToLookup(row => row.Prospect.MergedIntoId!.Value, row => row.Visit);
        return prospects.ConvertAll(p => new OpenProspect(
            p.SubmissionId,
            p.Name,
            new TownSummary(p.TownId, p.Town.Name, p.Town.County.Name, p.Town.County.Region.Name),
            BusinessCalendar.DayOf(p.CreatedAtUtc),
            new ProspectDetails(p.Address, p.MainContact, p.LocationTypeId),
            [.. p.ListRatings().Select(Describe)],
            [.. p.SellingNotes.OrderBy(note => note.Number).Select(note => note.Text)],
            p.Notes,
            p.Position)
        {
            HasLocation = p.LocationId is not null,
            SellingNotes = [.. notes[p.Id]],
            Merged = [.. merged[p.Id]]
        });
    }

    /// <summary>Lists the location types that the rep can choose, by name, and the archived ones that their prospects have.</summary>
    public async Task<IReadOnlyList<TypeChoice>> ReadLocationTypesAsync(
        string repId, CancellationToken cancellationToken = default) =>
        await db.LocationTypes.AsNoTracking()
            .Where(type => !type.IsArchived || db.Prospects.Any(p => p.RepId == repId && p.LocationTypeId == type.Id))
            .OrderBy(type => type.NormalizedName)
            .Select(type => new TypeChoice(type.Id, type.Name, type.IsArchived))
            .ToListAsync(cancellationToken);

    /// <summary>
    ///     Saves what the rep changed about a prospect with a tablet. Only what they changed there is saved, and only where
    ///     nobody changed the same since they saw it. What they thought of the prospect is saved for the moment when they
    ///     did. A location type that was archived since is taken. Sending the same again changes nothing more.
    /// </summary>
    public async Task<UpdateProspectResult> UpdateOfflineAsync(
        string repId, ProspectUpdate update, CancellationToken cancellationToken = default)
    {
        if (await db.FindCapturedAtAsync(
                repId, update.Captured, locationId: null, timeProvider.GetUtcNow(), cancellationToken) is not { } at)
            return new UpdateProspectResult(UpdateProspectStatus.NotInSnapshot);

        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.Prospects.Include(p => p.Town.County).Include(p => p.SusceptibilityRatings)
                    .SingleOrDefaultAsync(
                        p => p.RepId == repId && p.SubmissionId == update.ProspectSubmissionId, cancellation)
                is not { } prospect)
                return new UpdateProspectResult(UpdateProspectStatus.NotFound);
            if (prospect.Outcome is not null)
                return Saved(CaptureChange.ProspectClosed);

            bool isCustomer = prospect.ConvertedAtUtc is not null;
            var saved = new ProspectDetails(prospect.Address, prospect.MainContact, prospect.LocationTypeId);
            (ProspectDetails merged, bool hasKept) = Merge(saved, update, isCustomer);
            if (merged.LocationTypeId is { } typeId && typeId != saved.LocationTypeId &&
                !await db.LocationTypes.AnyAsync(type => type.Id == typeId, cancellation))
                return new UpdateProspectResult(UpdateProspectStatus.TypeNotFound);

            if (merged != saved)
                await ChangeDetailsAsync(prospect, merged, cancellation);
            (Susceptibility? Susceptibility, string? Notes) chosen = (update.Susceptibility, update.SusceptibilityNotes);
            if (chosen.Susceptibility is { } susceptibility && chosen != WhatTheyThought(rating => rating.RatedAtUtc <= at))
                prospect.SusceptibilityRatings.Add(new SusceptibilityRating
                {
                    Susceptibility = susceptibility, Notes = chosen.Notes, RatedAtUtc = at
                });
            await db.SaveChangesAsync(cancellation);

            List<CaptureChange> changes = [];
            if (hasKept)
                changes.Add(isCustomer ? CaptureChange.ProspectConverted : CaptureChange.DetailsKept);
            if (chosen.Susceptibility is not null && chosen != WhatTheyThought(_ => true))
                changes.Add(CaptureChange.RatedLater);
            return Saved([.. changes]);

            UpdateProspectResult Saved(params CaptureChange[] changes) =>
                new(UpdateProspectStatus.Saved, new SavedCapture(prospect.Id, changes));

            (Susceptibility?, string?) WhatTheyThought(Func<SusceptibilityRating, bool> isThen) =>
                prospect.ListRatings().FirstOrDefault(isThen) is { } rating
                    ? (rating.Susceptibility, rating.Notes)
                    : (null, null);
        }, cancellationToken);
    }

    /// <summary>
    ///     Puts what a rep changed on a tablet into the details that are there now. Of a customer, they can only add what is
    ///     missing. Says too whether anything that they changed stays as it is instead.
    /// </summary>
    private static (ProspectDetails Merged, bool HasKept) Merge(
        ProspectDetails saved, ProspectUpdate update, bool isCustomer)
    {
        bool hasKept = false;
        var merged = new ProspectDetails(
            Choose(saved.Address, update.Seen.Address, update.Chosen.Address),
            Choose(saved.MainContact, update.Seen.MainContact, update.Chosen.MainContact),
            Choose(saved.LocationTypeId, update.Seen.LocationTypeId, update.Chosen.LocationTypeId));
        return (merged, hasKept);

        T Choose<T>(T now, T seen, T chosen)
        {
            EqualityComparer<T> values = EqualityComparer<T>.Default;
            if (values.Equals(chosen, seen) || values.Equals(chosen, now))
                return now;
            if (isCustomer ? now is null : values.Equals(now, seen))
                return chosen;

            hasKept = true;
            return now;
        }
    }

    /// <summary>Returns null when the rep has no such lead.</summary>
    public async Task<ProspectStart?> StartAsync(
        string repId, int leadId, CancellationToken cancellationToken = default) =>
        await leads.FindAsync(repId, leadId, cancellationToken) is { } lead
            ? new ProspectStart(lead, await geography.FindTownsEndingAsync(lead.Description, cancellationToken))
            : null;

    /// <summary>
    ///     Saves a prospect for the rep and converts its lead if it has one, both or neither. What it is likely a
    ///     duplicate of is saved with it, for Head Office to decide, and never stops it. The rep is not told, because it
    ///     can be another rep's. Sending the same one again returns the first.
    /// </summary>
    public async Task<CreateProspectResult> CreateAsync(
        string repId, ProspectEntry entry, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset createdAt = now;
        bool isCaptured = entry.Captured is not null;
        if (entry.Captured is { } captured)
        {
            if (await db.FindCapturedAtAsync(repId, captured, locationId: null, now, cancellationToken) is not { } capturedAt)
                return new CreateProspectResult(CreateProspectStatus.NotInSnapshot);
            createdAt = capturedAt;
            entry = entry with
            {
                LeadId = await db.Leads.Where(lead => lead.RepId == repId && lead.SubmissionId == entry.LeadSubmissionId)
                    .Select(lead => (int?)lead.Id)
                    .SingleOrDefaultAsync(cancellationToken)
            };
        }

        if (await FindSubmittedAsync() is { } earlier)
            return earlier;
        if (!isCaptured && entry.LeadId is { } leadId && await leads.FindAsync(repId, leadId, cancellationToken) is null)
            return new CreateProspectResult(CreateProspectStatus.LeadNotFound);
        if (await db.Towns.Where(t => t.Id == entry.TownId && (isCaptured || !t.IsArchived)).Select(t => t.Name)
                .SingleOrDefaultAsync(cancellationToken) is not { } town)
            return new CreateProspectResult(CreateProspectStatus.TownNotFound);
        if (!await CanLinkAsync(repId, entry, cancellationToken))
            return new CreateProspectResult(CreateProspectStatus.ProductUnavailable);

        await db.InSerializableTransactionAsync(
            async cancellation =>
            {
                // Converting comes first, because it lets one request at a time have the lead.
                if (!isCaptured && entry.LeadId is { } id
                        ? !await leads.ConvertAsync(repId, id, now, cancellation)
                        : await db.Prospects.AnyAsync(
                            p => p.RepId == repId && p.SubmissionId == entry.SubmissionId, cancellation))
                    return false;

                // The rep was in the shop, whatever became of the lead since.
                int? convertedId = entry.LeadId;
                if (isCaptured && convertedId is { } visited &&
                    !await leads.ConvertVisitedAsync(repId, visited, createdAt, cancellation))
                    convertedId = null;

                Prospect prospect = Build(repId, entry, convertedId, createdAt);
                db.DuplicateMatches.AddRange(await FindDuplicatesAsync(prospect, town, now, cancellation));
                db.Prospects.Add(prospect);
                await db.SaveChangesAsync(cancellation);
                return true;
            },
            cancellationToken);

        // A copy of this request may have saved it first.
        return await FindSubmittedAsync() ?? new CreateProspectResult(CreateProspectStatus.Refused);

        async Task<CreateProspectResult?> FindSubmittedAsync()
        {
            Prospect? found = await db.Prospects.AsNoTracking()
                .Include(p => p.Town.County.Region)
                .Include(p => p.SellingNotes).ThenInclude(note => note.Products)
                .Include(p => p.SusceptibilityRatings)
                .AsSplitQuery()
                .SingleOrDefaultAsync(
                    p => p.RepId == repId && p.SubmissionId == entry.SubmissionId, cancellationToken);
            return found is null ? null
                : entry.IsSavedAs(found)
                    ? new CreateProspectResult(CreateProspectStatus.Created, new ProspectSummary(
                        found.Id,
                        found.Name,
                        new TownSummary(
                            found.TownId, found.Town.Name, found.Town.County.Name, found.Town.County.Region.Name)),
                        entry.LeadSubmissionId is not null && found.LeadId is null)
                    : new CreateProspectResult(CreateProspectStatus.Refused);
        }
    }

    /// <summary>
    ///     Whether the rep can link what they say is sold to these products, categories and ranges. What they saved without
    ///     a connection only has to exist, because they saw it when they chose it.
    /// </summary>
    private async Task<bool> CanLinkAsync(string repId, ProspectEntry entry, CancellationToken cancellationToken)
    {
        Guid[] productIds = [.. entry.Sells.SelectMany(note => note.ProductIds).Distinct()];
        if (entry.Captured is not null)
            return await products.ExistAsync(productIds, entry.Sells, cancellationToken);
        return await products.VisibleTo(repId).CountAsync(item => productIds.Contains(item.Id), cancellationToken) ==
            productIds.Length && await products.CanLinkNotesAsync(repId, entry.Sells, cancellationToken);
    }

    /// <param name="leadId">The lead that it converts, which can be none when that was settled in the meantime.</param>
    private static Prospect Build(string repId, ProspectEntry entry, int? leadId, DateTimeOffset createdAt) => new()
    {
        SubmissionId = entry.SubmissionId,
        RepId = repId,
        LeadId = leadId,
        Name = entry.Name,
        TownId = entry.TownId,
        Notes = entry.Notes,
        SellingNotes =
        [
            .. entry.Sells.Select((note, index) => new SellingNote
            {
                Number = index + 1,
                Text = note.Text,
                Link = note.Link,
                Products = [.. note.ProductIds.Select(product => new SellingNoteProduct { ProductId = product })],
                CategoryId = note.CategoryId,
                RangeId = note.RangeId
            })
        ],
        SusceptibilityRatings =
        [
            new SusceptibilityRating
            {
                Susceptibility = entry.Susceptibility, Notes = entry.SusceptibilityNotes, RatedAtUtc = createdAt
            }
        ],
        Position = entry.Position,
        CreatedAtUtc = createdAt
    };

    /// <summary>
    ///     Finds what a new prospect is likely to be already, by its name: the locations in its town, also the closed
    ///     ones, and the prospects that anyone saved there. One that Head Office closed as a duplicate stands for what they
    ///     decided that it is, and one that became a customer for its location. No address is compared, because the new one has none yet.
    /// </summary>
    private async Task<IEnumerable<DuplicateMatch>> FindDuplicatesAsync(
        Prospect prospect, string town, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var locations = await db.Locations.Where(l => l.TownId == prospect.TownId && !l.Customer.IsProspect)
            .OrderBy(l => l.Id)
            .Select(l => new { l.Id, l.Name, Customer = l.Customer.Name })
            .ToListAsync(cancellationToken);
        var earlier = await db.Prospects.Where(p => p.TownId == prospect.TownId)
            .Select(p => new
            {
                p.Id,
                p.Name,
                DuplicateOfId = p.DuplicateOfId ?? (p.ConvertedAtUtc == null ? null : p.LocationId),
                p.MergedIntoId
            })
            .ToListAsync(cancellationToken);
        var alike = earlier.Where(p => IsAlike(p.Name)).ToList();
        IEnumerable<int> locationIds = locations.Where(l => IsAlike(l.Name) || IsAlike(l.Customer)).Select(l => l.Id)
            .Concat(alike.Select(p => p.DuplicateOfId).OfType<int>());

        // What a prospect was merged into can have been closed as a location since.
        Dictionary<int, int?> closed = earlier.ToDictionary(p => p.Id, p => p.DuplicateOfId);
        int[] prospectIds = [.. alike.Where(p => p.DuplicateOfId is null).Select(p => p.MergedIntoId ?? p.Id).Distinct()];
        return locationIds.Concat(prospectIds.Select(id => closed[id]).OfType<int>()).Distinct()
            .Select(id => new DuplicateMatch { Prospect = prospect, LocationId = id, FoundAtUtc = now })
            .Concat(prospectIds.Where(id => closed[id] is null)
                .Select(id => new DuplicateMatch { Prospect = prospect, EarlierProspectId = id, FoundAtUtc = now }))
            .ToList();

        bool IsAlike(string name) => BusinessNames.AreAlike(prospect.Name, name, town);
    }

    /// <summary>
    ///     Adds the locations in the town that have the address, also the closed ones, and the other open prospects there
    ///     that have it, unless they were compared with this one before.
    /// </summary>
    private async Task AddSameAddressAsync(Prospect prospect, string address, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        var locations = await db.Locations
            .Where(l => l.TownId == prospect.TownId && !l.Customer.IsProspect && l.Address != null &&
                !db.DuplicateMatches.Any(match => match.ProspectId == prospect.Id && match.LocationId == l.Id))
            .Select(l => new { l.Id, Address = l.Address! })
            .ToListAsync(cancellationToken);
        db.DuplicateMatches.AddRange(locations
            .Where(location => IsAlike(location.Address))
            .Select(location => new DuplicateMatch { ProspectId = prospect.Id, LocationId = location.Id, FoundAtUtc = now }));

        var others = await db.Prospects
            .Where(p => p.TownId == prospect.TownId && p.Id != prospect.Id && p.Outcome == null &&
                p.ConvertedAtUtc == null && p.Address != null &&
                !db.DuplicateMatches.Any(match =>
                    (match.ProspectId == prospect.Id && match.EarlierProspectId == p.Id) ||
                    (match.ProspectId == p.Id && match.EarlierProspectId == prospect.Id)))
            .Select(p => new { p.Id, Address = p.Address! })
            .ToListAsync(cancellationToken);
        db.DuplicateMatches.AddRange(others
            .Where(other => IsAlike(other.Address))
            .Select(other => new DuplicateMatch { ProspectId = prospect.Id, EarlierProspectId = other.Id, FoundAtUtc = now }));

        bool IsAlike(string other) =>
            BusinessAddresses.AreAlike(address, other, prospect.Town.Name, prospect.Town.County.Name);
    }
}
