using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the popover that links products to a competitor note shows.</summary>
/// <param name="Note">The index of the note on the form.</param>
/// <param name="OnCall">The products that the rep counted or marked low on this call.</param>
/// <param name="Found">What the search found, or null when nothing was searched for.</param>
/// <param name="Problem">Why the last product was not added, or null.</param>
public sealed record NoteProductPicker(
    int Note, RepProductDto[] OnCall, RepProductMatchesDto? Found, string? Problem);
