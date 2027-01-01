using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Prospecting;

/// <summary>That a rep followed up a Lead or archived it with this tablet.</summary>
public sealed class CapturedLeadUpdate : CapturedWork
{
    /// <summary>The <see cref="OpenLead.SubmissionId" /> of the Lead.</summary>
    public required Guid LeadId { get; init; }

    /// <summary>What the Lead says that it is and where.</summary>
    public required string Description { get; init; }

    /// <summary>Why the rep archived it, or null when they followed it up.</summary>
    public string? ClosedReason { get; init; }

    [JsonIgnore] public bool IsArchived => ClosedReason is not null;
    [JsonIgnore] public override string Title => IsArchived ? "Lead archived" : "Lead followed up";
    [JsonIgnore] public override string Kind => "Lead update";
    [JsonIgnore] public override string About => Description;
    [JsonIgnore] public override string Page => $"lead-updates/{Id}";
    [JsonIgnore] internal override string WebsitePage => IsArchived ? "rep/leads?show=dead" : "rep/leads";

    /// <summary>Following up goes before archiving, and both before the Prospect that the Lead became.</summary>
    [JsonIgnore] internal override object Queue => LeadId;

    /// <summary>The rep does it again or deletes it instead.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    internal override (string Path, JsonContent Content) ToRequest() => ("lead-updates", JsonContent.Create(
        new LeadUpdateUpload(LeadId, ClosedReason, new Capture(SnapshotId, SavedAt!.Value)),
        TabletJson.Default.LeadUpdateUpload));
}

/// <summary>What the rep did with a Lead, as the server takes it.</summary>
internal sealed record LeadUpdateUpload(Guid LeadSubmissionId, string? ClosedReason, Capture Captured);

/// <summary>What the signed-in rep did with their Leads on this tablet.</summary>
public sealed class LeadUpdateBook(WorkFiles<CapturedLeadUpdate> files, TimeProvider timeProvider)
    : WorkBook<CapturedLeadUpdate>("Lead update", files, timeProvider)
{
    /// <summary>
    ///     Saves that the rep followed up a Lead today, or archived it. It takes the place of an earlier one of its kind that
    ///     can't have been sent yet. Returns whether it is on the tablet.
    /// </summary>
    /// <param name="closedReason">Why they archive it, or null when they followed it up.</param>
    public async Task<bool> SaveAsync(RepSnapshot snapshot, OpenLead lead, string? closedReason = null)
    {
        CapturedLeadUpdate update = Begin(new CapturedLeadUpdate
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            StartedAt = Now,
            LeadId = lead.SubmissionId,
            Description = lead.Description,
            ClosedReason = closedReason
        });
        CapturedLeadUpdate[] replaced =
            [.. Of(lead.SubmissionId).Where(earlier => earlier.CanDelete && earlier.IsArchived == update.IsArchived)];
        if (!await FinishAsync(update))
        {
            // The list goes back to how it was, so this one must not look as if it were kept.
            await DiscardAsync(update);
            return false;
        }

        foreach (CapturedLeadUpdate earlier in replaced)
            await DiscardAsync(earlier);
        return true;
    }

    /// <summary>Shows Leads as they are after what the rep did here. Those that they archived are left out.</summary>
    internal IEnumerable<OpenLead> Apply(IEnumerable<OpenLead> leads, RepSnapshot snapshot)
    {
        ILookup<Guid, CapturedLeadUpdate> updates = Since(snapshot).ToLookup(update => update.LeadId);
        foreach (OpenLead lead in leads)
        {
            CapturedLeadUpdate[] own = [.. updates[lead.SubmissionId]];
            if (Array.Exists(own, update => update.IsArchived))
                continue;
            yield return own is [{ SavedAt: { } at }, ..]
                ? lead with { FollowedUpOn = DateOnly.FromDateTime(at.DateTime), WeeksQuiet = null }
                : lead;
        }
    }

    /// <summary>The Leads that the rep archived here since the snapshot, latest first.</summary>
    /// <param name="leads">Those that were open.</param>
    internal IEnumerable<SettledLead> FindArchived(IEnumerable<OpenLead> leads, RepSnapshot snapshot) =>
        Since(snapshot).Where(update => update.IsArchived).OrderByDescending(update => update.SavedAt)
            .Join(leads, update => update.LeadId, lead => lead.SubmissionId, (update, lead) =>
                new SettledLead(lead, DateOnly.FromDateTime(update.SavedAt!.Value.DateTime), update.ClosedReason, null));

    /// <summary>What the rep did since the snapshot, without what the server did not take.</summary>
    private IEnumerable<CapturedLeadUpdate> Since(RepSnapshot snapshot) =>
        All.Where(update => update.IsAheadOf(snapshot) && update.Changes.Length == 0);

    /// <summary>What the rep did with one Lead, latest first.</summary>
    internal IEnumerable<CapturedLeadUpdate> Of(Guid leadId) => All.Where(update => update.LeadId == leadId);

    protected override DateTimeOffset SavedAtOf(CapturedLeadUpdate item, DateTimeOffset now) => now;
}
