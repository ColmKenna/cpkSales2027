using Sales.Web.Services;

namespace Sales.Web.Pages.Staff;

/// <summary>
///     What the form for a temporary closure sends. The days are null when they are missing or can't be read. The seen
///     ones are those of the closure that the page showed, and null when there was none.
/// </summary>
public sealed record ClosureForm(DateOnly? StartsOn, DateOnly? EndsOn, DateOnly? SeenStartsOn, DateOnly? SeenEndsOn)
{
    public ClosedDaysDto? Seen =>
        SeenStartsOn is { } first && SeenEndsOn is { } last ? new ClosedDaysDto(first, last) : null;
}

/// <summary>
///     A location's temporary closure with the form to record, change or end it, on the Location Hub and on Head
///     Office's page of the location. The page has the handlers "Closure" and "Reopen".
/// </summary>
/// <param name="UnnamedRep">What to call a rep who changed it and whose name is not given.</param>
/// <param name="Message">What was saved, or null.</param>
/// <param name="Problem">Why nothing was saved, or null.</param>
/// <param name="Entered">What the reader entered when it could not be saved, to correct. Null otherwise.</param>
public sealed record ClosureCard(
    ClosureStateDto State, string UnnamedRep, string? Message, string? Problem, ClosureForm? Entered)
{
    public const string Fragment = "closure";

    public DateOnly? StartsOn => Entered is null ? State.Closure?.Days.StartsOn ?? State.Today : Entered.StartsOn;

    public DateOnly? EndsOn => Entered is null ? State.Closure?.Days.EndsOn : Entered.EndsOn;
}
