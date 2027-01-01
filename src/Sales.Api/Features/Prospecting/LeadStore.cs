using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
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

/// <summary>A lead that a rep can still work, as their tablet shows it.</summary>
/// <param name="SubmissionId">See <see cref="Lead.SubmissionId" />. The tablet that captured it knows it by this.</param>
internal sealed record OpenLead(
    Guid SubmissionId,
    string Description,
    string Source,
    DateOnly? ActionableFrom,
    DateOnly CapturedOn,
    DateOnly? FollowedUpOn,
    int? WeeksQuiet);

/// <summary>A lead that is dead or converted, as the rep's tablet shows it.</summary>
/// <param name="SettledOn">The day in Ireland on which the rep closed it or saved the prospect.</param>
/// <param name="ClosedReason">Why the rep closed it. Null when it was converted.</param>
/// <param name="Prospect">What it became. Null when it is dead.</param>
internal sealed record SettledLead(OpenLead Lead, DateOnly SettledOn, string? ClosedReason, LeadProspect? Prospect);

/// <summary>The prospect that a lead became, by the id that tablets know it by.</summary>
internal sealed record LeadProspect(Guid SubmissionId, string Name, TownSummary Town);

/// <param name="Latest">Latest first.</param>
/// <param name="HasEarlier">Whether there are more than those.</param>
internal sealed record SettledLeads(IReadOnlyList<SettledLead> Latest, bool HasEarlier);

internal enum CaptureLeadStatus
{
    Saved,

    /// <summary>The snapshot that the lead names is not the rep's.</summary>
    NotInSnapshot,

    /// <summary>The submission id belongs to a lead of theirs that says something else.</summary>
    SavedDifferently
}

internal readonly record struct CaptureLeadResult(CaptureLeadStatus Status, int? LeadId = null);

/// <summary>That a rep followed up or closed a lead with a tablet, already checked by <see cref="LeadEndpoints" />.</summary>
/// <param name="LeadSubmissionId">See <see cref="Lead.SubmissionId" />. The tablet can have captured the lead itself.</param>
/// <param name="ClosedReason">Why they closed it, or null when they followed it up.</param>
internal sealed record LeadUpdate(Guid LeadSubmissionId, string? ClosedReason, OfflineCapture Captured);

internal enum UpdateLeadStatus
{
    Saved,

    /// <summary>The snapshot that the update names is not the rep's.</summary>
    NotInSnapshot,

    /// <summary>The rep has no such lead.</summary>
    NotFound
}

/// <param name="Saved">Has a value when it was saved.</param>
internal readonly record struct UpdateLeadResult(UpdateLeadStatus Status, SavedCapture? Saved = null);

/// <param name="Lead">The lead as it is now, or null when the rep has no such lead.</param>
/// <param name="IsSaved">False when the lead's state doesn't allow the change.</param>
internal sealed record LeadChange(LeadSummary? Lead, bool IsSaved);

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Leads">Newest first.</param>
internal sealed record RepLeads(DateOnly Today, IReadOnlyList<LeadSummary> Leads);

/// <summary>Keeps each rep's own leads. Nobody else's can be read or changed.</summary>
internal sealed class LeadStore(OrderingDbContext db, TimeProvider timeProvider, IOptions<LeadOptions> options)
{
    /// <summary>How many dead and converted leads a tablet gets.</summary>
    public const int MaxSettled = 50;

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

    /// <summary>Lists the rep's active, stale and scheduled leads, newest first.</summary>
    public async Task<IReadOnlyList<OpenLead>> ReadOpenAsync(string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        List<Lead> leads = await db.Leads.AsNoTracking()
            .Where(lead => lead.RepId == repId && lead.ClosedAtUtc == null && lead.ConvertedAtUtc == null)
            .OrderByDescending(lead => lead.CapturedAtUtc)
            .ThenByDescending(lead => lead.Id)
            .ToListAsync(cancellationToken);
        return leads.ConvertAll(lead => ForTablet(lead, Summarize(lead, today)));
    }

    /// <summary>Lists the rep's latest dead and converted leads.</summary>
    public async Task<SettledLeads> ReadSettledAsync(string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        List<Lead> leads = await WithProspects()
            .Where(lead => lead.RepId == repId && (lead.ClosedAtUtc != null || lead.ConvertedAtUtc != null))
            .OrderByDescending(lead => lead.ClosedAtUtc ?? lead.ConvertedAtUtc)
            .ThenByDescending(lead => lead.Id)
            .Take(MaxSettled + 1)
            .ToListAsync(cancellationToken);
        return new SettledLeads(
            [
                .. leads.Take(MaxSettled).Select(lead =>
                {
                    LeadSummary summary = Summarize(lead, today);
                    return new SettledLead(
                        ForTablet(lead, summary), (summary.ClosedOn ?? summary.ConvertedOn)!.Value, summary.ClosedReason,
                        lead.Prospect is { } prospect
                            ? new LeadProspect(prospect.SubmissionId, prospect.Name, summary.Prospect!.Town)
                            : null);
                })
            ],
            leads.Count > MaxSettled);
    }

    /// <summary>
    ///     Saves a lead for the rep. Sending the same one again returns the first. Returns null when the submission id
    ///     belongs to a lead of theirs that says something else.
    /// </summary>
    public Task<LeadSummary?> CaptureAsync(
        string repId, LeadEntry entry, CancellationToken cancellationToken = default) =>
        SaveAsync(repId, entry, timeProvider.GetUtcNow(), cancellationToken);

    /// <summary>Saves a lead that the rep captured on a tablet, as <see cref="CaptureAsync" /> does, for the moment when they did.</summary>
    public async Task<CaptureLeadResult> CaptureOfflineAsync(
        string repId, LeadEntry entry, OfflineCapture captured, CancellationToken cancellationToken = default) =>
        await db.FindCapturedAtAsync(repId, captured, locationId: null, timeProvider.GetUtcNow(), cancellationToken)
            is not { } capturedAt ? new CaptureLeadResult(CaptureLeadStatus.NotInSnapshot)
        : await SaveAsync(repId, entry, capturedAt, cancellationToken) is { } saved
            ? new CaptureLeadResult(CaptureLeadStatus.Saved, saved.Id)
            : new CaptureLeadResult(CaptureLeadStatus.SavedDifferently);

    private async Task<LeadSummary?> SaveAsync(
        string repId, LeadEntry entry, DateTimeOffset capturedAt, CancellationToken cancellationToken)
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
                CapturedAtUtc = capturedAt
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
    ///     Saves that the rep followed up or closed a lead with a tablet, for the moment when they did. What they did last
    ///     counts, so a lead that they followed up on the website since then stays open. Sending the same again changes
    ///     nothing.
    /// </summary>
    public async Task<UpdateLeadResult> UpdateOfflineAsync(
        string repId, LeadUpdate update, CancellationToken cancellationToken = default)
    {
        if (await db.FindCapturedAtAsync(
                repId, update.Captured, locationId: null, timeProvider.GetUtcNow(), cancellationToken) is not { } at)
            return new UpdateLeadResult(UpdateLeadStatus.NotInSnapshot);

        IQueryable<Lead> lead = db.Leads.Where(l => l.RepId == repId && l.SubmissionId == update.LeadSubmissionId);
        IQueryable<Lead> changing = lead.Where(l =>
            l.ClosedAtUtc == null && l.ConvertedAtUtc == null && (l.FollowedUpAtUtc == null || l.FollowedUpAtUtc <= at));
        if (update.ClosedReason is { } reason)
            await changing.ExecuteUpdateAsync(
                l => l.SetProperty(x => x.ClosedAtUtc, at).SetProperty(x => x.ClosedReason, reason), cancellationToken);
        else
            await changing.ExecuteUpdateAsync(l => l.SetProperty(x => x.FollowedUpAtUtc, at), cancellationToken);

        if (await lead.AsNoTracking().SingleOrDefaultAsync(cancellationToken) is not { } now)
            return new UpdateLeadResult(UpdateLeadStatus.NotFound);

        bool isOpen = now is { ClosedAtUtc: null, ConvertedAtUtc: null };
        bool counts = update.ClosedReason is null ? now.FollowedUpAtUtc >= at : now.ClosedReason == update.ClosedReason;
        return new UpdateLeadResult(UpdateLeadStatus.Saved, new SavedCapture(
            now.Id, counts ? [] : [isOpen ? CaptureChange.LeadFollowedUp : CaptureChange.LeadSettled]));
    }

    /// <summary>
    ///     Marks an active or stale lead as converted. The caller saves its <see cref="Prospect" /> in the same
    ///     transaction. Returns false when the rep has no such lead.
    /// </summary>
    public async Task<bool> ConvertAsync(
        string repId, int id, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        await Actionable(repId, id, BusinessCalendar.DayOf(now))
            .ExecuteUpdateAsync(lead => lead.SetProperty(l => l.ConvertedAtUtc, now), cancellationToken) > 0;

    /// <summary>
    ///     Converts a lead as <see cref="ConvertAsync" /> does, for a rep who visited it before the server heard of that. It
    ///     may be scheduled.
    /// </summary>
    public async Task<bool> ConvertVisitedAsync(
        string repId, int id, DateTimeOffset visitedAt, CancellationToken cancellationToken = default) =>
        await Open(repId, id)
            .ExecuteUpdateAsync(lead => lead.SetProperty(l => l.ConvertedAtUtc, visitedAt), cancellationToken) > 0;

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

    private static OpenLead ForTablet(Lead lead, LeadSummary summary) => new(
        lead.SubmissionId, lead.Description, lead.Source, lead.ActionableFrom, summary.CapturedOn, summary.FollowedUpOn,
        summary.WeeksQuiet);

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
