using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>A lead as a rep entered it, already checked by <see cref="LeadEndpoints" />.</summary>
internal sealed record LeadEntry(Guid SubmissionId, string Description, string Source, DateOnly? ActionableFrom);

/// <param name="CapturedOn">The day in Ireland on which the rep saved it.</param>
internal sealed record LeadSummary(
    int Id, string Description, string Source, DateOnly? ActionableFrom, LeadState State, DateOnly CapturedOn);

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Leads">Newest first.</param>
internal sealed record RepLeads(DateOnly Today, IReadOnlyList<LeadSummary> Leads);

/// <summary>Keeps each rep's own leads. Nobody else's can be read or added to.</summary>
internal sealed class LeadStore(OrderingDbContext db, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    public async Task<RepLeads> ListAsync(string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        List<Lead> leads = await db.Leads.AsNoTracking()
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

        Task<Lead?> FindAsync() => db.Leads.AsNoTracking()
            .SingleOrDefaultAsync(l => l.RepId == repId && l.SubmissionId == entry.SubmissionId, cancellationToken);
    }

    private static LeadSummary Summarize(Lead lead, DateOnly today) => new(
        lead.Id,
        lead.Description,
        lead.Source,
        lead.ActionableFrom,
        lead.StateOn(today),
        DateOnly.FromDateTime(BusinessCalendar.ToLocal(lead.CapturedAtUtc).DateTime));
}
