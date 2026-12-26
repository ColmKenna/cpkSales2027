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

    /// <summary>Those that became customers, newest first. Some can still miss something.</summary>
    public RepProspectDto[] Customers { get; private set; } = [];

    /// <summary>Those that Head Office closed as duplicates, newest first.</summary>
    public RepProspectDto[] Decided { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepProspectDto[]> result = await ReadAccessAsync(api.GetProspectsAsync(cancellationToken));
        if (result.Value is not { } mine)
            return StaffAccessFilter.Failure(result.StatusCode);

        RepProspectDto[] open = [.. mine.Where(prospect => prospect is { Outcome: null, CustomerSince: null })];
        ToFinish = [.. open.Where(prospect => prospect.ToComplete.Length > 0)];
        Complete = [.. open.Where(prospect => prospect.ToComplete.Length == 0)];
        Customers = [.. mine.Where(prospect => prospect.CustomerSince is not null)];
        Decided = [.. mine.Where(prospect => prospect.Outcome is not null)];
        return Page();
    }
}
