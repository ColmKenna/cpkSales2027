namespace Sales.Api.Features.Visits;

/// <summary>A new note as a rep sends it, on a call or about what a prospect sells.</summary>
internal sealed record CompetitorNoteRequest(
    string? Text, CompetitorNoteLink Link, Guid[]? ProductIds, int? CategoryId, int? RangeId)
{
    /// <summary>Tidies the notes. Returns what is wrong with them instead of null when they can't be saved.</summary>
    public static string? Read(CompetitorNoteRequest?[]? requests, out CompetitorNoteEntry[] notes)
    {
        notes = [];
        if (requests is null)
            return null;
        if (requests.Any(note => note is null))
            return "Leave out empty notes.";
        if (requests.Length > CallLimits.MaxCompetitorNotes)
            return $"Enter up to {CallLimits.MaxCompetitorNotes} competitor notes.";

        notes =
        [
            .. requests.Select(note => new CompetitorNoteEntry(
                CleanText(note!.Text) ?? "", note.Link, note.ProductIds ?? [], note.CategoryId, note.RangeId))
        ];
        return notes.Select(FindProblem).FirstOrDefault(problem => problem is not null);
    }

    // Forms send two characters for a line break, which would count twice towards the limit.
    public static string? CleanText(string? text) =>
        text?.ReplaceLineEndings("\n").Trim() is { Length: > 0 } cleaned ? cleaned : null;

    public static string? FindTextProblem(string text) =>
        text.Length is 0 or > CallLimits.MaxCompetitorNoteLength
            ? $"Enter each competitor note in up to {CallLimits.MaxCompetitorNoteLength} characters."
            : null;

    private static string? FindProblem(CompetitorNoteEntry note)
    {
        if (FindTextProblem(note.Text) is { } problem)
            return problem;
        if (!Enum.IsDefined(note.Link))
            return "Choose None, Products, Range or Category.";
        if (note.Link == CompetitorNoteLink.Products
                ? note.ProductIds.Count is 0 or > CallLimits.MaxCompetitorNoteProducts
                : note.ProductIds.Count > 0)
            return $"Give 1 to {CallLimits.MaxCompetitorNoteProducts} products for a note about products, and none for another.";
        if (note.ProductIds.Distinct().Count() != note.ProductIds.Count)
            return "Enter each product once in a note.";
        if (note.Link == CompetitorNoteLink.Category == note.CategoryId is null)
            return "Give a category for a note about a category, and none for another.";
        return note.Link == CompetitorNoteLink.Range == note.RangeId is null
            ? "Give a range for a note about a range, and none for another."
            : null;
    }
}
