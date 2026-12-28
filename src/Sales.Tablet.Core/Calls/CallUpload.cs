using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Calls;

/// <summary>A Call as the server takes it. The names are those of the website's request.</summary>
internal sealed record CallUpload(
    Guid SubmissionId,
    string Channel,
    string? PitchNotes,
    StockEntryDto[] Stock,
    CallUpload.Note[] CompetitorNotes,
    int? FollowUpOf,
    int[] OutcomeIds,
    int? OneOffVisitId,
    Capture Captured)
{
    internal sealed record Note(string Text, NoteLink Link, Guid[] ProductIds, int? CategoryId);

    public static CallUpload Of(CapturedCall call) => new(
        call.Id,
        call.Channel!,
        call.PitchNotes,
        [.. call.Recorded.Select(line => new StockEntryDto(line.ProductId, line.Amount, line.IsLow, line.Unit))],
        [
            .. call.CompetitorNotes.Select(note => new Note(
                note.Text!, note.Link, [.. note.Products.Select(product => product.Id)], note.CategoryId))
        ],
        call.FollowUpOf,
        [.. call.Outcomes.Values],
        call.OneOff?.OneOff.Id,
        new Capture(call.SnapshotId, call.SavedAt!.Value));
}
