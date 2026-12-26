using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>A lead as a rep entered it, already checked by <see cref="LeadEndpoints" />.</summary>
internal sealed record LeadEntry(Guid SubmissionId, string Description, string Source, DateOnly? ActionableFrom);

/// <param name="CapturedOn">The day in Ireland on which the rep saved it.</param>
/// <param name="FollowedUpOn">The day in Ireland on which the rep last followed it up, or null when they never did.</param>
/// <param name="WeeksQuiet">How many whole weeks nothing has happened for. Null unless it is stale.</param>
/// <param name="ClosedOn">The day in Ireland on which the rep closed it. Null unless it is dead.</param>
/// <param name="ClosedReason">Why the rep closed it. Null unless it is dead.</param>
/// <param name="ConvertedOn">The day in Ireland on which the rep saved the prospect. Null unless it is converted.</param>
/// <param name="Prospect">What it became. Null unless it is converted.</param>
internal sealed record LeadSummary(
    int Id,
    string Description,
    string Source,
    DateOnly? ActionableFrom,
    LeadState State,
    DateOnly CapturedOn,
    DateOnly? FollowedUpOn,
    int? WeeksQuiet,
    DateOnly? ClosedOn,
    string? ClosedReason,
    DateOnly? ConvertedOn,
    ProspectSummary? Prospect);

/// <param name="Lead">The lead as it is now, or null when the rep has no such lead.</param>
/// <param name="IsSaved">False when the lead's state doesn't allow the change.</param>
internal sealed record LeadChange(LeadSummary? Lead, bool IsSaved);

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Leads">Newest first.</param>
internal sealed record RepLeads(DateOnly Today, IReadOnlyList<LeadSummary> Leads);

/// <summary>Keeps each rep's own leads. Nobody else's can be read or changed.</summary>
internal sealed class LeadStore(OrderingDbContext db, TimeProvider timeProvider, IOptions<LeadOptions> options)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    public async Task<RepLeads> ListAsync(string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        List<Lead> leads = await WithProspects()
            .Where(lead => lead.RepId == repId)
            .OrderByDescending(lead => lead.Id)
            .ToListAsync(cancellationToken);
        return new RepLeads(today, [.. leads.Select(lead => Summarize(lead, today))]);
    }

    /// <summary>
    ///     Saves a lead for the rep. Sending the same one again returns the first. Returns null when the submission id
    ///     belongs to a lead of theirs that says something else.
    /// </summary>
    public async Task<LeadSummary?> CaptureAsync(
        string repId, LeadEntry entry, CancellationToken cancellationToken = default)
    {
        Lead? lead = await FindAsync();
        if (lead is null)
        {
            var captured = new Lead
            {
                SubmissionId = entry.SubmissionId,
                RepId = repId,
                Description = entry.Description,
                Source = entry.Source,
                ActionableFrom = entry.ActionableFrom,
                CapturedAtUtc = timeProvider.GetUtcNow()
            };
            bool isNew = await db.TryInsertAsync(
                captured, async () => (lead = await FindAsync()) is not null, cancellationToken);
            if (isNew)
                lead = captured;
        }

        return new LeadEntry(lead!.SubmissionId, lead.Description, lead.Source, lead.ActionableFrom) == entry
            ? Summarize(lead, _calendar.Today)
            : null;

        Task<Lead?> FindAsync() => WithProspects()
            .SingleOrDefaultAsync(l => l.RepId == repId && l.SubmissionId == entry.SubmissionId, cancellationToken);
    }

    /// <summary>Records that the rep followed up an active or stale lead today, which makes it active.</summary>
    public async Task<LeadChange> FollowUpAsync(string repId, int id, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        DateTimeOffset now = timeProvider.GetUtcNow();
        bool isSaved = await Actionable(repId, id, today)
            .ExecuteUpdateAsync(lead => lead.SetProperty(l => l.FollowedUpAtUtc, now), cancellationToken) > 0;
        return new LeadChange(await FindAsync(repId, id, cancellationToken), isSaved);
    }

    /// <summary>
    ///     Closes a lead that the rep won't follow up any more, which makes it dead. Closing it again with the same
    ///     reason changes nothing and succeeds.
    /// </summary>
    public async Task<LeadChange> CloseAsync(
        string repId, int id, string reason, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        await Open(repId, id).ExecuteUpdateAsync(
            lead => lead.SetProperty(l => l.ClosedAtUtc, now).SetProperty(l => l.ClosedReason, reason),
            cancellationToken);
        LeadSummary? closed = await FindAsync(repId, id, cancellationToken);
        return new LeadChange(closed, closed?.ClosedReason == reason);
    }

    /// <summary>
    ///     Marks an active or stale lead as converted. The caller saves its <see cref="Prospect" /> in the same
    ///     transaction. Returns false when the rep has no such lead.
    /// </summary>
    public async Task<bool> ConvertAsync(
        string repId, int id, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        await Actionable(repId, id, BusinessCalendar.DayOf(now))
            .ExecuteUpdateAsync(lead => lead.SetProperty(l => l.ConvertedAtUtc, now), cancellationToken) > 0;

    /// <summary>Returns null when the rep has no such lead.</summary>
    public async Task<LeadSummary?> FindAsync(string repId, int id, CancellationToken cancellationToken = default) =>
        await WithProspects().SingleOrDefaultAsync(l => l.RepId == repId && l.Id == id, cancellationToken)
            is { } lead
            ? Summarize(lead, _calendar.Today)
            : null;

    private IQueryable<Lead> Open(string repId, int id) =>
        db.Leads.Where(lead =>
            lead.RepId == repId && lead.Id == id && lead.ClosedAtUtc == null && lead.ConvertedAtUtc == null);

    /// <summary>The lead if it is active or stale.</summary>
    private IQueryable<Lead> Actionable(string repId, int id, DateOnly today) =>
        Open(repId, id).Where(lead => lead.ActionableFrom == null || lead.ActionableFrom <= today);

    private IQueryable<Lead> WithProspects() =>
        db.Leads.AsNoTracking().Include(lead => lead.Prospect!.Town.County.Region);

    private LeadSummary Summarize(Lead lead, DateOnly today)
    {
        LeadState state = lead.StateOn(today, options.Value.StaleAfterWeeks);
        return new LeadSummary(
            lead.Id,
            lead.Description,
            lead.Source,
            lead.ActionableFrom,
            state,
            BusinessCalendar.DayOf(lead.CapturedAtUtc),
            lead.FollowedUpAtUtc is { } followedUpAt ? BusinessCalendar.DayOf(followedUpAt) : null,
            state == LeadState.Stale ? lead.WeeksQuietOn(today) : null,
            lead.ClosedAtUtc is { } closedAt ? BusinessCalendar.DayOf(closedAt) : null,
            lead.ClosedReason,
            lead.ConvertedAtUtc is { } convertedAt ? BusinessCalendar.DayOf(convertedAt) : null,
            lead.Prospect is { Town: var town } prospect
                ? new ProspectSummary(
                    prospect.Id,
                    prospect.Name,
                    new TownSummary(town.Id, town.Name, town.County.Name, town.County.Region.Name))
                : null);
    }
}
