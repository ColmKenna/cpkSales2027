using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

internal static class CallValidation
{
    internal static void CheckDetails(ModelStateDictionary state, string? channel, string? pitchNotes)
    {
        if (channel is not (RecordCallModel.InPerson or RecordCallModel.Phone))
            state.AddModelError(nameof(RecordCallModel.Channel), "Choose In person or Phone.");
        if (pitchNotes?.Trim().Length > CallLimits.MaxPitchNotesLength)
            state.AddModelError(nameof(RecordCallModel.PitchNotes), $"Enter up to {CallLimits.MaxPitchNotesLength} characters.");
    }

    internal static string? CountProblem(string? count, string unit, string? whenBlank)
    {
        if (string.IsNullOrWhiteSpace(count))
            return whenBlank;
        return Units.ReadCount(count, unit) is null ? Units.DescribeCountProblem(count, unit) : null;
    }

    internal static string? NoteProblem(string? text, string whenBlank) =>
        string.IsNullOrWhiteSpace(text) ? whenBlank
        : text.Trim().Length > CallLimits.MaxCompetitorNoteLength
            ? $"Enter up to {CallLimits.MaxCompetitorNoteLength} characters."
            : null;
}
