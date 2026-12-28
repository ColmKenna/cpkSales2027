namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the days on which a rep is off.</summary>
internal static class AbsenceRules
{
    /// <summary>
    ///     Says what is wrong with an absence, or null when it can be saved. Days more than a year away are most likely
    ///     mistyped.
    /// </summary>
    /// <param name="minutesOff">How much of one day the rep is off, or null for whole days.</param>
    /// <param name="workingDayMinutes">How long the rep works on a day.</param>
    public static string? FindProblem(
        DateOnly startsOn, DateOnly endsOn, int? minutesOff, DateOnly today, int workingDayMinutes) =>
        Validate(startsOn, endsOn, minutesOff, today, workingDayMinutes).Message;

    public enum Field { Start, End, Hours }

    public static (Field? Field, string? Message) Validate(
        DateOnly startsOn, DateOnly endsOn, int? minutesOff, DateOnly today, int workingDayMinutes)
    {
        if (endsOn < startsOn)
            return (Field.End, "The last day off can't be before the first.");
        if (endsOn < today)
            return (Field.End, "The last day off must be today or later.");
        if (endsOn > today.AddYears(1))
            return (Field.End, "The last day off must be within a year from today. You can extend the absence later.");
        if (startsOn < today.AddYears(-1))
            return (Field.Start, "The first day off can't be more than a year ago.");
        if (minutesOff is not { } minutes)
            return default;

        string? error = startsOn != endsOn ? "Hours off are for part of one day. Leave them empty for several whole days."
            : minutes <= 0 || minutes % 15 != 0 ? "Enter the hours off in quarters of an hour, such as 3.75 or 4."
            : minutes >= workingDayMinutes ? "That is the rep's whole Working Day. Leave the hours empty for a day off."
            : null;
        return error is null ? default : (Field.Hours, error);
    }

    /// <summary>
    ///     The last deadline that a rep who is off for whole days can't meet after their absence. Reps rarely work at the
    ///     weekend, so one that falls on the weekend right after it counts too.
    /// </summary>
    public static DateOnly LastDeadline(DateOnly endsOn)
    {
        while (endsOn.AddDays(1).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            endsOn = endsOn.AddDays(1);
        return endsOn;
    }

    /// <summary>
    ///     Suggests a deadline that is as many days later as the rep is off. When that has passed, or comes before they
    ///     are back, it is a week later than that.
    /// </summary>
    /// <param name="deadline">The deadline that the visit has now.</param>
    public static DateOnly SuggestExtension(DateOnly deadline, DateOnly startsOn, DateOnly endsOn, DateOnly today)
    {
        DateOnly later = deadline.AddDays(endsOn.DayNumber - startsOn.DayNumber + 1);
        DateOnly tooEarly = endsOn > today ? endsOn : today;
        return later > tooEarly ? later : tooEarly.AddDays(7);
    }

    /// <summary>Says what is wrong with a later deadline, or null when a visit can get it.</summary>
    /// <param name="deadline">The deadline that the visit has now.</param>
    /// <param name="absentUntil">The last day off.</param>
    public static string? FindExtensionProblem(
        DateOnly extendTo, DateOnly deadline, DateOnly absentUntil, DateOnly today) =>
        extendTo < today ? "The new due date can't be in the past."
        : extendTo <= absentUntil ? "The new due date must be after the absence."
        : extendTo <= deadline ? "The new due date must be later than the one that the visit has."
        : extendTo > (absentUntil > today ? absentUntil : today).AddYears(1)
            ? "The new due date must be within a year after the absence."
        : null;

    /// <summary>
    ///     The last day on which another rep can cover a visit: its deadline, or the last day off when that is later.
    /// </summary>
    public static DateOnly LastCoverDay(DateOnly deadline, DateOnly absentUntil) =>
        deadline > absentUntil ? deadline : absentUntil;

    /// <summary>Says why a rep can't cover a visit, or null when they can.</summary>
    /// <param name="startsOn">The day on which the visit is first due.</param>
    /// <param name="deadline">The deadline of the visit.</param>
    /// <param name="absentUntil">The last day on which its own rep is off.</param>
    /// <param name="daysOff">When the covering rep is off for whole days themselves.</param>
    public static string? FindCoverProblem(
        DateOnly startsOn,
        DateOnly deadline,
        DateOnly absentUntil,
        DateOnly today,
        IEnumerable<(DateOnly StartsOn, DateOnly EndsOn)> daysOff)
    {
        DateOnly last = LastCoverDay(deadline, absentUntil);
        if (last < today)
            return "It is too late to cover this visit. Extend its due date instead.";

        DateOnly firstFree = startsOn > today ? startsOn : today;
        foreach ((DateOnly offFrom, DateOnly offUntil) in daysOff.OrderBy(days => days.StartsOn))
            if (offFrom <= firstFree && LastDeadline(offUntil) >= firstFree)
                firstFree = LastDeadline(offUntil).AddDays(1);
        return firstFree > last ? "The covering rep is off themselves until it is due. Choose another rep." : null;
    }
}
