using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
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

    /// <summary>Whether a saved prospect says the same.</summary>
    public bool IsSavedAs(Prospect prospect) =>
        (LeadId, Name, TownId, Notes, Position) ==
        (prospect.LeadId, prospect.Name, prospect.TownId, prospect.Notes, prospect.Position) &&
        prospect.SusceptibilityRatings.MinBy(rating => rating.Id) is { } first &&
        (first.Susceptibility, first.Notes) == (Susceptibility, SusceptibilityNotes) &&
        prospect.SellingNotes.Count == Sells.Count &&
        prospect.SellingNotes.OrderBy(note => note.Number).Zip(Sells).All(pair => pair.Second.IsSavedAs(
            pair.First.Text, pair.First.Link, pair.First.Products.Select(product => product.ProductId), pair.First.CategoryId));
}

internal sealed record ProspectSummary(int Id, string Name, TownSummary Town);

/// <summary>A prospect in the rep's own list.</summary>
/// <param name="Susceptibility">What the rep thought last. Null when they were not asked.</param>
/// <param name="SavedOn">The day in Ireland on which the rep saved it.</param>
/// <param name="ToComplete">What the rep still has to add.</param>
internal sealed record RepProspect(
    int Id,
    string Name,
    TownSummary Town,
    Susceptibility? Susceptibility,
    DateOnly SavedOn,
    IReadOnlyList<ProspectDetail> ToComplete);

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
    IReadOnlyList<TypeChoice> LocationTypes);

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
    DetailsChanged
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

    /// <summary>
    ///     The lead is scheduled, dead or converted, or the submission id belongs to a prospect that says something else.
    /// </summary>
    Refused
}

internal readonly record struct CreateProspectResult(CreateProspectStatus Status, ProspectSummary? Prospect = null);

/// <summary>Keeps each rep's own prospects, with or without a lead that they came from.</summary>
internal sealed class ProspectStore(
    OrderingDbContext db, TimeProvider timeProvider, LeadStore leads, GeographyStore geography, RepProductStore products)
{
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
                Susceptibility = p.SusceptibilityRatings.OrderByDescending(rating => rating.Id)
                    .Select(rating => (Susceptibility?)rating.Susceptibility)
                    .FirstOrDefault(),
                p.CreatedAtUtc,
                p.Address,
                p.MainContact,
                p.LocationTypeId
            })
            .ToListAsync(cancellationToken);
        return prospects.ConvertAll(p => new RepProspect(
            p.Id, p.Name, p.Town, p.Susceptibility, BusinessCalendar.DayOf(p.CreatedAtUtc),
            Prospect.FindMissing(p.Address, p.MainContact, p.LocationTypeId)));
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
        LinkedNote[] sells =
        [
            .. prospect.SellingNotes.OrderBy(note => note.Number).Select(note => new LinkedNote(
                note.Number, note.Text, note.Link, [.. note.Products.Select(product => product.ProductId)], note.CategoryId))
        ];
        return new ProspectRecord(
            prospect.Id,
            prospect.Revision,
            prospect.Name,
            new TownSummary(
                prospect.TownId, prospect.Town.Name, prospect.Town.County.Name, prospect.Town.County.Region.Name),
            BusinessCalendar.DayOf(prospect.CreatedAtUtc),
            new ProspectDetails(prospect.Address, prospect.MainContact, prospect.LocationTypeId),
            [
                .. prospect.SusceptibilityRatings.OrderByDescending(rating => rating.Id).Select(rating =>
                    new ProspectRating(rating.Susceptibility, rating.Notes, BusinessCalendar.DayOf(rating.RatedAtUtc)))
            ],
            await products.DescribeNotesAsync(repId, sells, cancellationToken),
            prospect.Notes,
            prospect.Position,
            Prospect.FindMissing(prospect.Address, prospect.MainContact, prospect.LocationTypeId),
            types);
    }

    /// <summary>
    ///     Replaces the details that a rep adds after the visit. Any of them can still be missing. Saving what is there
    ///     already always works, so sending a change again is safe.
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
            if (await db.Prospects.SingleOrDefaultAsync(p => p.Id == prospectId && p.RepId == repId, cancellation)
                is not { } prospect)
                return new CompleteProspectResult(CompleteProspectStatus.NotFound);

            var saved = new ProspectDetails(prospect.Address, prospect.MainContact, prospect.LocationTypeId);
            if (saved != details)
            {
                if (prospect.Revision != revision)
                    return new CompleteProspectResult(CompleteProspectStatus.DetailsChanged);
                if (details.LocationTypeId is { } typeId && typeId != saved.LocationTypeId &&
                    !await db.LocationTypes.AnyAsync(type => type.Id == typeId && !type.IsArchived, cancellation))
                    return new CompleteProspectResult(CompleteProspectStatus.TypeNotAvailable);

                (prospect.Address, prospect.MainContact, prospect.LocationTypeId) = details;
                prospect.Revision++;
                await db.SaveChangesAsync(cancellation);
            }

            return new CompleteProspectResult(
                CompleteProspectStatus.Saved,
                new ProspectProgress(Prospect.FindMissing(details.Address, details.MainContact, details.LocationTypeId)));
        }, cancellationToken);

    /// <summary>
    ///     Records what the rep thinks of a prospect now, and keeps what they thought before. Nothing is added when it
    ///     is what they thought last, so sending it again is safe. Returns null when the rep has no such prospect.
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
                    .SingleOrDefaultAsync(p => p.Id == prospectId && p.RepId == repId, cancellation) is not { } prospect)
                return null;

            SusceptibilityRating? latest = prospect.SusceptibilityRatings.MaxBy(rating => rating.Id);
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
        if (await FindSubmittedAsync() is { } earlier)
            return earlier;
        if (entry.LeadId is { } leadId && await leads.FindAsync(repId, leadId, cancellationToken) is null)
            return new CreateProspectResult(CreateProspectStatus.LeadNotFound);
        if (await db.Towns.Where(t => t.Id == entry.TownId && !t.IsArchived).Select(t => t.Name)
                .SingleOrDefaultAsync(cancellationToken) is not { } town)
            return new CreateProspectResult(CreateProspectStatus.TownNotFound);
        Guid[] productIds = [.. entry.Sells.SelectMany(note => note.ProductIds).Distinct()];
        if (await products.VisibleTo(repId).CountAsync(item => productIds.Contains(item.Id), cancellationToken) !=
            productIds.Length || !await products.CanSeeCategoriesAsync(repId, entry.Sells, cancellationToken))
            return new CreateProspectResult(CreateProspectStatus.ProductUnavailable);

        DateTimeOffset now = timeProvider.GetUtcNow();
        await db.InSerializableTransactionAsync(
            async cancellation =>
            {
                // Converting comes first, because it lets one request at a time have the lead.
                if (entry.LeadId is { } id
                        ? !await leads.ConvertAsync(repId, id, now, cancellation)
                        : await db.Prospects.AnyAsync(
                            p => p.RepId == repId && p.SubmissionId == entry.SubmissionId, cancellation))
                    return false;

                var prospect = new Prospect
                {
                    SubmissionId = entry.SubmissionId,
                    RepId = repId,
                    LeadId = entry.LeadId,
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
                            CategoryId = note.CategoryId
                        })
                    ],
                    SusceptibilityRatings =
                    [
                        new SusceptibilityRating
                        {
                            Susceptibility = entry.Susceptibility, Notes = entry.SusceptibilityNotes, RatedAtUtc = now
                        }
                    ],
                    Position = entry.Position,
                    CreatedAtUtc = now
                };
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
                            found.TownId, found.Town.Name, found.Town.County.Name, found.Town.County.Region.Name)))
                    : new CreateProspectResult(CreateProspectStatus.Refused);
        }
    }

    /// <summary>
    ///     Finds what a new prospect is likely to be already, by its name: the locations in its town, also the closed
    ///     ones, and the prospects that anyone saved there. No address is compared, because the new one has none yet.
    /// </summary>
    private async Task<IEnumerable<DuplicateMatch>> FindDuplicatesAsync(
        Prospect prospect, string town, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var locations = await db.Locations.Where(l => l.TownId == prospect.TownId)
            .Select(l => new { l.Id, l.Name, Customer = l.Customer.Name })
            .ToListAsync(cancellationToken);
        var earlier = await db.Prospects.Where(p => p.TownId == prospect.TownId)
            .Select(p => new { p.Id, p.Name })
            .ToListAsync(cancellationToken);
        return locations.Where(l => IsAlike(l.Name) || IsAlike(l.Customer))
            .Select(l => new DuplicateMatch { Prospect = prospect, LocationId = l.Id, FoundAtUtc = now })
            .Concat(earlier.Where(p => IsAlike(p.Name))
                .Select(p => new DuplicateMatch { Prospect = prospect, EarlierProspectId = p.Id, FoundAtUtc = now }))
            .ToList();

        bool IsAlike(string name) => BusinessNames.AreAlike(prospect.Name, name, town);
    }
}
