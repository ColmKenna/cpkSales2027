using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Prospecting;

/// <summary>A prospect as a rep entered it, already checked by <see cref="ProspectEndpoints" />.</summary>
/// <param name="LeadId">The lead that they visited.</param>
internal sealed record ProspectEntry(Guid SubmissionId, int LeadId, string Name, int TownId, string? Notes);

internal sealed record ProspectSummary(int Id, string Name, TownSummary Town);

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

    /// <summary>
    ///     The lead is scheduled, dead or converted, or the submission id belongs to a prospect that says something else.
    /// </summary>
    Refused
}

internal readonly record struct CreateProspectResult(CreateProspectStatus Status, ProspectSummary? Prospect = null);

/// <summary>Turns each rep's own leads into prospects.</summary>
internal sealed class ProspectStore(
    OrderingDbContext db, TimeProvider timeProvider, LeadStore leads, GeographyStore geography)
{
    /// <summary>Returns null when the rep has no such lead.</summary>
    public async Task<ProspectStart?> StartAsync(
        string repId, int leadId, CancellationToken cancellationToken = default) =>
        await leads.FindAsync(repId, leadId, cancellationToken) is { } lead
            ? new ProspectStart(lead, await geography.FindTownsEndingAsync(lead.Description, cancellationToken))
            : null;

    /// <summary>
    ///     Saves a prospect for the rep and converts its lead, both or neither. Sending the same one again returns the
    ///     first.
    /// </summary>
    public async Task<CreateProspectResult> CreateAsync(
        string repId, ProspectEntry entry, CancellationToken cancellationToken = default)
    {
        if (await FindSubmittedAsync() is { } earlier)
            return earlier;
        if (await leads.FindAsync(repId, entry.LeadId, cancellationToken) is null)
            return new CreateProspectResult(CreateProspectStatus.LeadNotFound);
        if (!await db.Towns.AnyAsync(t => t.Id == entry.TownId && !t.IsArchived, cancellationToken))
            return new CreateProspectResult(CreateProspectStatus.TownNotFound);

        DateTimeOffset now = timeProvider.GetUtcNow();
        await db.InSerializableTransactionAsync(
            async cancellation =>
            {
                // Converting comes first, because it lets one request at a time have the lead.
                if (!await leads.ConvertAsync(repId, entry.LeadId, now, cancellation))
                    return false;

                db.Prospects.Add(new Prospect
                {
                    SubmissionId = entry.SubmissionId,
                    RepId = repId,
                    LeadId = entry.LeadId,
                    Name = entry.Name,
                    TownId = entry.TownId,
                    Notes = entry.Notes,
                    CreatedAtUtc = now
                });
                await db.SaveChangesAsync(cancellation);
                return true;
            },
            cancellationToken);

        // A copy of this request may have saved it first.
        return await FindSubmittedAsync() ?? new CreateProspectResult(CreateProspectStatus.Refused);

        async Task<CreateProspectResult?> FindSubmittedAsync()
        {
            var found = await db.Prospects.AsNoTracking()
                .Where(p => p.RepId == repId && p.SubmissionId == entry.SubmissionId)
                .Select(p => new
                {
                    Entry = new ProspectEntry(p.SubmissionId, p.LeadId, p.Name, p.TownId, p.Notes),
                    Summary = new ProspectSummary(
                        p.Id,
                        p.Name,
                        new TownSummary(p.TownId, p.Town.Name, p.Town.County.Name, p.Town.County.Region.Name))
                })
                .SingleOrDefaultAsync(cancellationToken);
            return found is null ? null
                : found.Entry == entry ? new CreateProspectResult(CreateProspectStatus.Created, found.Summary)
                : new CreateProspectResult(CreateProspectStatus.Refused);
        }
    }
}
