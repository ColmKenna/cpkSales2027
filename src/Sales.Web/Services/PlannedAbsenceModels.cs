namespace Sales.Web.Services;

/// <summary>The first and the last day on which a rep is off.</summary>
/// <param name="MinutesOff">How much of that one day the rep is off, or null for whole days.</param>
public sealed record AbsentDaysDto(DateOnly StartsOn, DateOnly EndsOn, int? MinutesOff)
{
    /// <summary>Such as "Mon 12 Oct 2026 to Wed 14 Oct 2026", "Mon 12 Oct 2026" or "4h on Mon 12 Oct 2026".</summary>
    public string Text =>
        MinutesOff is { } minutes ? $"{DayLoad.Format(minutes)} on {VisitDueDto.Format(StartsOn)}"
        : StartsOn == EndsOn ? VisitDueDto.Format(StartsOn)
        : $"{VisitDueDto.Format(StartsOn)} to {VisitDueDto.Format(EndsOn)}";
}

/// <param name="WorkingDayMinutes">How long the rep works on a day.</param>
public sealed record AbsenceRepDto(string Id, string Name, string? Email, int WorkingDayMinutes);

public sealed record RepAbsenceDto(int Id, string RepName, AbsentDaysDto Days)
{
    /// <summary>Whether the rep was off before today, so that ending it keeps those days.</summary>
    public bool HasBegun(DateOnly today) => Days.StartsOn < today;
}

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Absences">Those that have not ended, first day first.</param>
public sealed record AbsencePageDto(DateOnly Today, AbsenceRepDto[] Reps, RepAbsenceDto[] Absences);

/// <summary>What became of an absence that a manager recorded.</summary>
/// <param name="Days">What is recorded now, or null when nothing was saved because an absence overlaps.</param>
/// <param name="VisitsOffTheirDay">How many visits lost their day and need another.</param>
/// <param name="Existing">The absences that overlap.</param>
/// <param name="Extended">What they would become together, or null when they have all of the days already.</param>
public sealed record RecordedAbsenceDto(
    string RepName,
    AbsentDaysDto? Days,
    int VisitsOffTheirDay,
    AbsentDaysDto[] Existing,
    AbsentDaysDto? Extended);

public sealed record EndedAbsenceDto(int Id);
