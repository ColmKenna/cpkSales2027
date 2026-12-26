using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>Lists the signed-in rep's prospects, with what each still misses.</summary>
public sealed class ProspectsModel(RepClient api) : StaffDataPageModel
{
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Those that still miss something, newest first.</summary>
    public RepProspectDto[] ToFinish { get; private set; } = [];

    /// <summary>Newest first.</summary>
    public RepProspectDto[] Complete { get; private set; } = [];

    /// <summary>Those that Head Office closed as duplicates, newest first.</summary>
    public RepProspectDto[] Decided { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepProspectDto[]> result = await ReadAccessAsync(api.GetProspectsAsync(cancellationToken));
        if (result.Value is not { } mine)
            return StaffAccessFilter.Failure(result.StatusCode);

        ToFinish = [.. mine.Where(prospect => prospect.Outcome is null && prospect.ToComplete.Length > 0)];
        Complete = [.. mine.Where(prospect => prospect.Outcome is null && prospect.ToComplete.Length == 0)];
        Decided = [.. mine.Where(prospect => prospect.Outcome is not null)];
        return Page();
    }
}
