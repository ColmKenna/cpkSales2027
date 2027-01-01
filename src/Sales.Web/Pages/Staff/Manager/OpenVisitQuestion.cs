using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Asks what happens to the open visits at Locations that go from one rep to another.</summary>
/// <param name="From">Who has the Locations, or null when that is more than one rep.</param>
/// <param name="To">Who gets them, or null when that is more than one rep or nobody.</param>
/// <param name="CanLeave">Whether visits can stay with the first rep, who has to be a rep still.</param>
/// <param name="Choice">What was chosen so far, or null.</param>
/// <param name="LeaveAt">The Locations whose visits stay, when the manager chooses for each.</param>
public sealed record OpenVisitQuestion(
    string? From, string? To, MovingVisitsDto Visits, bool CanLeave, string? Choice, IReadOnlyCollection<int> LeaveAt)
{
    public const string Move = "Move";
    public const string Leave = "Leave";
    public const string Choose = "Choose";

    public string MoveText => To is null ? "Move all with their Locations" : $"Move all to {To}";

    public string MoveHint => To is null
        ? "Whoever gets a Location sees its visit as inherited, and chooses a new day."
        : $"{To} sees them as inherited, and chooses new days.";

    public string LeaveText => $"Leave all with {From ?? "the reps who have them now"}";

    public string LeaveHint => From is null
        ? "They keep the planned days, and can work at these Locations until the visits are made."
        : $"{From} keeps the planned days, and can work at these Locations until the visits are made.";

    public string TickText => $"Tick the visits to leave with {From ?? "the reps who have them now"}";

    /// <summary>Whether a form can have sent this. It sends null when it had no visits to ask about.</summary>
    public static bool IsAnswer(string? choice) => choice is null or Move or Leave or Choose;

    public static VisitChoiceDto? ToAnswer(string? choice, List<int> leaveAt) => choice switch
    {
        null => null,
        Leave => new VisitChoiceDto(true, []),
        Choose => new VisitChoiceDto(false, [.. leaveAt]),
        _ => new VisitChoiceDto(false, [])
    };
}
