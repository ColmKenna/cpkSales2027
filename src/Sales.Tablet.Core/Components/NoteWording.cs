namespace Sales.Tablet.Core.Components;

/// <summary>What <see cref="CompetitorNotes" /> says on a page. It is what the website says there.</summary>
public sealed record NoteWording(string Title, string Hint, string Add, string Full)
{
    internal static readonly NoteWording OnCall = new(
        "Competitor Notes",
        "Write down which competitor products you saw. You can link a note to our products, to a Range or to a category.",
        "Add a competitor note",
        $"A Call can have up to {CallLimits.MaxCompetitorNotes} competitor notes.");

    internal static readonly NoteWording OnProspect = new(
        "What they sell",
        "Write down which products they sell now. You can link a note to our products, to a Range or to a category.",
        "Add what they sell",
        $"A Prospect can have up to {CallLimits.MaxCompetitorNotes} notes about what they sell.");
}
