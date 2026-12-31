using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Calls;

/// <summary>A Call as the server takes it. The names are those of the website's request.</summary>
internal sealed record CallUpload(
    Guid SubmissionId,
    string Channel,
    string? PitchNotes,
    StockEntryDto[] Stock,
    NoteUpload[] CompetitorNotes,
    int? FollowUpOf,
    int[] OutcomeIds,
    int? OneOffVisitId,
    RangeChangeUpload[] RangeChanges,
    Capture Captured)
{
    public static CallUpload Of(CapturedCall call) => new(
        call.Id,
        call.Channel!,
        call.PitchNotes,
        [.. call.Recorded.Select(line => new StockEntryDto(line.ProductId, line.Amount, line.IsLow, line.Unit))],
        [.. call.CompetitorNotes.Select(NoteUpload.Of)],
        call.FollowUpOf,
        [.. call.Outcomes.Values],
        call.OneOff?.OneOff.Id,
        [.. call.ProposedRanges.Select(range => new RangeChangeUpload(range.Id, range.IsAgreed ? "Remove" : "Assign"))],
        new Capture(call.SnapshotId, call.SavedAt!.Value));
}

internal sealed record RangeChangeUpload(int RangeId, string Kind);

/// <summary>A note on a Call or about what a Prospect sells, as the server takes it.</summary>
internal sealed record NoteUpload(string Text, NoteLink Link, Guid[] ProductIds, int? CategoryId, int? RangeId)
{
    public static NoteUpload Of(CapturedNote note) =>
        new(note.Text!, note.Link, [.. note.Products.Select(product => product.Id)], note.CategoryId, note.RangeId);
}
