using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the popover that links products to a competitor note shows.</summary>
/// <param name="Note">The index of the note on the form.</param>
/// <param name="Likely">The products that the page expects the note to be about, such as those counted on the call.</param>
/// <param name="Found">What the search found, or null when nothing was searched for.</param>
/// <param name="Problem">Why the last product was not added, or null.</param>
public sealed record NoteProductPicker(
    int Note, RepProductDto[] Likely, RepProductMatchesDto? Found, string? Problem);
