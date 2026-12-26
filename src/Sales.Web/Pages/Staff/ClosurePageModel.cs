using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff;

/// <summary>A page about one location that shows a <see cref="ClosureCard" /> and answers its forms.</summary>
public abstract class ClosurePageModel : StaffDataPageModel
{
    /// <summary>What happened to the location's temporary closure.</summary>
    [TempData] public string? ClosureMessage { get; set; }

    /// <summary>Why a temporary closure was not saved.</summary>
    public string? ClosureProblem { get; private set; }

    /// <summary>The days that could not be saved, to correct.</summary>
    public ClosureForm? EnteredClosure { get; private set; }

    /// <summary>The closure as it is now. Null until the page is loaded, and for someone who may not see it.</summary>
    public abstract ClosureStateDto? Closure { get; }

    /// <summary>Whether the location is closed for good, so that the page doesn't show the card.</summary>
    private protected abstract bool IsClosedForGood { get; }

    /// <summary>What the page's address needs to open the same location.</summary>
    private protected abstract object LocationRoute { get; }

    /// <summary>Records a temporary closure, or changes the days of the one that the reader saw.</summary>
    public async Task<IActionResult> OnPostClosureAsync(ClosureForm form, CancellationToken cancellationToken)
    {
        // The form shows what was entered itself, and the page's other forms were not sent.
        ModelState.Clear();
        if (form is { StartsOn: { } first, EndsOn: { } last })
            return await SaveAsync(form, new ClosedDaysDto(first, last), cancellationToken);

        (ClosureProblem, EnteredClosure) = ("Enter the first and the last day closed.", form);
        return await LoadAsync(cancellationToken);
    }

    /// <summary>Ends the closure that the reader saw, or cancels it when it has not begun.</summary>
    public Task<IActionResult> OnPostReopenAsync(ClosureForm form, CancellationToken cancellationToken)
    {
        ModelState.Clear();
        return SaveAsync(form, days: null, cancellationToken);
    }

    /// <summary>Reads what the page shows.</summary>
    private protected abstract override Task<IActionResult> LoadAsync(CancellationToken cancellationToken);

    /// <param name="days">Null to end the closure.</param>
    /// <param name="replaces">The closure that the reader saw, or null for none.</param>
    private protected abstract Task<ApiCallResult<SavedClosureDto>> SetClosureAsync(
        ClosedDaysDto? days, ClosedDaysDto? replaces, CancellationToken cancellationToken);

    private async Task<IActionResult> SaveAsync(
        ClosureForm form, ClosedDaysDto? days, CancellationToken cancellationToken)
    {
        ApiCallResult<SavedClosureDto> result = await ReadAccessAsync(
            SetClosureAsync(days, form.Seen, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            ClosureProblem = page is PageResult && IsClosedForGood
                ? "This Location was closed for good while you had this page open, so nothing was saved."
                : "The closure was changed or ended while you had this page open, so nothing was saved. " +
                "This is what is recorded now.";
            return page;
        }

        if (result.StatusCode == HttpStatusCode.BadRequest && days is not null)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            EnteredClosure = form;
            ClosureProblem = (Closure is { } state
                ? ClosureRules.FindProblem(days.StartsOn, days.EndsOn, state.Today, state.Closure?.Days.StartsOn)
                : null) ?? "These days could not be saved. Check them and try again.";
            return page;
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ClosureMessage = days is null ? "The closure was ended." : "The closure was saved.";
        return RedirectToPage(null, null, LocationRoute, ClosureCard.Fragment);
    }
}
