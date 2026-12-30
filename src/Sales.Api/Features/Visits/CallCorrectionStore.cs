using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

/// <summary>What the text of a saved competitor note should be. What it is linked to stays as it is.</summary>
internal sealed record CompetitorNoteText(int Number, string Text);

/// <summary>
///     What a saved call should say, already checked by <see cref="CallEndpoints" />. Revision is the one that the
///     rep was looking at. A product that Stock leaves out is removed from the call.
/// </summary>
internal sealed record CallCorrection(
    int Revision, CallChannel Channel, string? PitchNotes, IReadOnlyList<StockEntry> Stock)
{
    /// <summary>The competitor notes that stay on the call. One that is left out is removed.</summary>
    public IReadOnlyList<CompetitorNoteText> CompetitorNotes { get; init; } = [];

    /// <summary>
    ///     The outcomes that the call should have. A campaign's can be another one than before. An outcome is removed when
    ///     there is none for its campaign.
    /// </summary>
    public IReadOnlyList<int> OutcomeIds { get; init; } = [];

    /// <summary>The ranges whose proposed change stays on the call. One that is left out is no longer proposed.</summary>
    public IReadOnlyList<int> RangeIds { get; init; } = [];
}

internal enum CorrectCallStatus
{
    Corrected,

    /// <summary>The rep recorded no such call at the location.</summary>
    NotFound,

    /// <summary>
    ///     The call has been corrected since the rep opened it, a count is not in the unit it was recorded in, or Head Office
    ///     has decided the range changes that the correction takes off.
    /// </summary>
    Changed,

    /// <summary>
    ///     The correction adds pitch notes, a competitor note, an outcome for another campaign, a range change, a product, or
    ///     a count or low mark for one that was not checked.
    /// </summary>
    AddsSomething,

    /// <summary>The correction would leave nothing that the rep did, which would amount to deleting the call.</summary>
    NothingLeft,

    /// <summary>The correction changes a product that the rep may not see now. They can only keep or remove it.</summary>
    ProductUnavailable
}

/// <summary>
///     Corrects a saved call in place. Anything that the rep forgot belongs on another call, so a correction only
///     changes or removes what is there. The time of the call and its orders stay as they are, and so does every visit
///     that it completed. What the call was for can't be corrected.
/// </summary>
internal sealed class CallCorrectionStore(OrderingDbContext db, RepProductStore products)
{
    /// <summary>
    ///     Corrects a call that the rep recorded, even when the location is someone else's now, because nobody else
    ///     can. Sending the same correction again succeeds without changing anything.
    /// </summary>
    public async Task<CorrectCallStatus> CorrectAsync(
        int locationId,
        string repId,
        int callId,
        CallCorrection correction,
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            db.ChangeTracker.Clear();
            // One query, so that the lines, notes, outcomes and range changes are the ones that the revision has.
            Call? call = await db.Calls.Include(c => c.StockLines).Include(c => c.CompetitorNotes)
                .Include(c => c.Outcomes).ThenInclude(outcome => outcome.Outcome)
                .Include(c => c.RangeProposal).ThenInclude(proposal => proposal!.Changes).AsSingleQuery()
                .SingleOrDefaultAsync(
                    c => c.Id == callId && c.LocationId == locationId && c.RepId == repId, cancellationToken);
            if (call is null)
                return CorrectCallStatus.NotFound;
            if (IsAlreadyMade(correction, call))
                return CorrectCallStatus.Corrected;
            if (call.Revision != correction.Revision)
                return CorrectCallStatus.Changed;
            List<CampaignOutcome> outcomes = correction.OutcomeIds.Count == 0
                ? []
                : await db.CampaignOutcomes.Where(outcome => correction.OutcomeIds.Contains(outcome.Id))
                    .ToListAsync(cancellationToken);
            if (await FindRefusalAsync(correction, call, outcomes, repId, cancellationToken) is { } refusal)
                return refusal;

            bool wasVisit = call.Channel == CallChannel.InPerson;
            Apply(correction, call, outcomes);
            if (call.Channel == CallChannel.InPerson)
                await CompleteVisitsAsync(call, wasVisit, outcomes, cancellationToken);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return CorrectCallStatus.Corrected;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another correction was saved first, or a visit due is gone. The next look finds that it is the same
                // correction, refuses, or tries again.
            }
        }
    }

    /// <summary>
    ///     Completes the visits due that a call made after all: all of that day when it was no visit before, and those of the
    ///     campaigns whose outcome completes one. The other way round, a visit due that it completed stays done.
    /// </summary>
    /// <param name="wasVisit">Whether the call was a visit before the correction too.</param>
    private async Task CompleteVisitsAsync(
        Call call, bool wasVisit, List<CampaignOutcome> outcomes, CancellationToken cancellationToken)
    {
        DateOnly day = BusinessCalendar.DayOf(call.CapturedAtUtc);
        int[] completing = [.. outcomes.Where(outcome => outcome.CompletesVisit).Select(outcome => outcome.CampaignId)];
        List<VisitDue> made = completing.Length == 0
            ? []
            : await db.CampaignVisitsOn(call.LocationId, day)
                .Where(due => completing.Contains(due.CampaignId!.Value))
                .ToListAsync(cancellationToken);
        if (!wasVisit)
            made.AddRange(await db.VisitsMadeOn(call.LocationId, day, call.OneOffVisitId).ToListAsync(cancellationToken));
        foreach (VisitDue due in made)
            (due.State, due.CallId, due.MissedReason) = (VisitDueState.Done, call.Id, null);
    }

    private static bool IsAlreadyMade(CallCorrection correction, Call call) =>
        call.Channel == correction.Channel &&
        call.PitchNotes == correction.PitchNotes &&
        call.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
            .ToHashSet().SetEquals(correction.Stock) &&
        call.CompetitorNotes.Select(note => new CompetitorNoteText(note.Number, note.Text))
            .ToHashSet().SetEquals(correction.CompetitorNotes) &&
        call.Outcomes.Select(outcome => outcome.OutcomeId).ToHashSet().SetEquals(correction.OutcomeIds) &&
        ProposedRanges(call).SetEquals(correction.RangeIds);

    private static HashSet<int> ProposedRanges(Call call) =>
        [.. (call.RangeProposal?.Changes ?? []).Select(change => change.RangeId)];

    private async Task<CorrectCallStatus?> FindRefusalAsync(
        CallCorrection correction,
        Call call,
        List<CampaignOutcome> outcomes,
        string repId,
        CancellationToken cancellationToken)
    {
        if (call.PitchNotes is null && correction.PitchNotes is not null)
            return CorrectCallStatus.AddsSomething;
        if (correction.CompetitorNotes.ExceptBy(call.CompetitorNotes.Select(note => note.Number), note => note.Number).Any())
            return CorrectCallStatus.AddsSomething;

        // Each campaign on the call can have one outcome, so another one than that would be added.
        HashSet<int> campaigns = [.. call.Outcomes.Select(outcome => outcome.Outcome.CampaignId)];
        if (outcomes.Count != correction.OutcomeIds.Count || !outcomes.TrueForAll(outcome => campaigns.Remove(outcome.CampaignId)))
            return CorrectCallStatus.AddsSomething;

        HashSet<int> proposed = ProposedRanges(call);
        if (!proposed.IsSupersetOf(correction.RangeIds))
            return CorrectCallStatus.AddsSomething;
        if (call.RangeProposal?.DecidedAtUtc is not null && !proposed.SetEquals(correction.RangeIds))
            return CorrectCallStatus.Changed;

        Dictionary<Guid, CallStockLine> saved = call.StockLines.ToDictionary(line => line.ProductId);
        List<Guid> changed = [];
        foreach (StockEntry entry in correction.Stock)
        {
            if (!saved.TryGetValue(entry.ProductId, out CallStockLine? line))
                return CorrectCallStatus.AddsSomething;
            if (line.Unit != entry.Unit)
                return CorrectCallStatus.Changed;
            if ((line.Count, line.IsLow) == (entry.Count, entry.IsLow))
                continue;
            if (line is { Count: null, IsLow: false })
                return CorrectCallStatus.AddsSomething;
            changed.Add(entry.ProductId);
        }

        // Calls from before their contents were recorded have nothing to lose.
        bool hadSomething = call.PitchNotes is not null || call.CompetitorNotes.Count > 0 || call.Outcomes.Count > 0 ||
            proposed.Count > 0 ||
            call.StockLines.Any(line => line is not { Count: null, IsLow: false });
        if (hadSomething && correction.PitchNotes is null && correction.CompetitorNotes.Count == 0 &&
            outcomes.Count == 0 && correction.RangeIds.Count == 0 && correction.Stock.All(entry => entry is { Count: null, IsLow: false }))
            return CorrectCallStatus.NothingLeft;

        return (await products.ReadAsync(repId, changed, cancellationToken)).Count == changed.Count
            ? null
            : CorrectCallStatus.ProductUnavailable;
    }

    private void Apply(CallCorrection correction, Call call, List<CampaignOutcome> outcomes)
    {
        call.Channel = correction.Channel;
        call.PitchNotes = correction.PitchNotes;
        Dictionary<Guid, StockEntry> kept = correction.Stock.ToDictionary(entry => entry.ProductId);
        foreach (CallStockLine line in call.StockLines.ToArray())
        {
            if (kept.TryGetValue(line.ProductId, out StockEntry? entry))
                (line.Count, line.IsLow) = (entry.Count, entry.IsLow);
            else
                call.StockLines.Remove(line);
        }

        Dictionary<int, string> notes = correction.CompetitorNotes.ToDictionary(note => note.Number, note => note.Text);
        foreach (CompetitorNote note in call.CompetitorNotes.ToArray())
        {
            if (notes.TryGetValue(note.Number, out string? text))
                note.Text = text;
            else
                call.CompetitorNotes.Remove(note);
        }

        foreach (CallOutcome saved in call.Outcomes.ToArray())
        {
            if (outcomes.Find(outcome => outcome.CampaignId == saved.Outcome.CampaignId) is { } outcome)
                saved.OutcomeId = outcome.Id;
            else
                call.Outcomes.Remove(saved);
        }

        if (call.RangeProposal is { } proposal)
        {
            // Head Office has nothing to decide once every change is taken off.
            if (correction.RangeIds.Count == 0)
                db.RangeProposals.Remove(proposal);
            else
                foreach (ProposedRangeChange change in proposal.Changes.ToArray())
                {
                    if (!correction.RangeIds.Contains(change.RangeId))
                        proposal.Changes.Remove(change);
                }
        }

        call.Revision++;
    }
}
