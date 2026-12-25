using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff;

/// <summary>
///     Reads the Visit Frequency and Visit Duration that someone typed. An empty box is null, and what can't be read
///     is an error, so that it is not taken for an empty box.
/// </summary>
internal static class VisitFields
{
    public static int? ReadEveryWeeks(this ModelStateDictionary errors, string? text, string field) =>
        ReadNumber(errors, text, field, LocationProfileRules.IsVisitEveryWeeks,
            $"Enter a whole number of weeks from 1 to {LocationProfileRules.MaxVisitEveryWeeks}, or leave this empty.");

    public static int? ReadMinutes(this ModelStateDictionary errors, string? text, string field) =>
        ReadNumber(errors, text, field, LocationProfileRules.IsVisitMinutes,
            $"Enter a whole number of minutes from {LocationProfileRules.MinVisitMinutes} to " +
            $"{LocationProfileRules.MaxVisitMinutes}, or leave this empty.");

    private static int? ReadNumber(
        ModelStateDictionary errors, string? text, string field, Func<int, bool> isAllowed, string problem)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (Units.Read(text) is { } number && decimal.IsInteger(number) && number is >= 0m and <= int.MaxValue &&
            isAllowed((int)number))
            return (int)number;

        errors.AddModelError(field, problem);
        return null;
    }
}
