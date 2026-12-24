using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>A call as it was saved or last corrected. The rep who recorded it can open it, and so can the location's rep now.</summary>
public sealed class SavedCallModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }
    [BindProperty(SupportsGet = true)] public int CallId { get; set; }

    /// <summary>Set when the call has just been corrected.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public SavedCallRecordDto Call { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<SavedCallRecordDto> result = await ReadAccessAsync(
            api.GetSavedCallAsync(LocationId, CallId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Call = result.Value;
        return Page();
    }
}
