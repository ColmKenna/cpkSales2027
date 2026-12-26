namespace Sales.Web.Services;

/// <param name="CoverEndsOn">The last day on which the covering rep can work at the location.</param>
public sealed record TeamCoverVisitDto(int LocationId, string Location, string Town, string County, DateOnly CoverEndsOn);

/// <summary>The visits that one of the manager's reps covers for a rep of another team because of one absence.</summary>
/// <param name="Visits">Those that are still to be made, first end first.</param>
public sealed record TeamCoverDto(int AbsenceId, string RepName, string AbsentRepName, TeamCoverVisitDto[] Visits);

/// <param name="NeedsArea">
///     Whether other managers have decided covers, but the manager has to choose an area before their own reps are known.
/// </param>
public sealed record TeamCoversDto(bool NeedsArea, TeamCoverDto[] Covers);
