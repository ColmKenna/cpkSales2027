using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using IdentityServerProject.Services.IdentityResources;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin.IdentityResources;

public sealed class IndexModel(
    IIdentityResourceListService identityResourceListService,
    IOptions<AdminConsoleOptions> options)
    : PaginatedAdminIndexPageModel(options)
{
    private readonly IIdentityResourceListService _identityResourceListService = identityResourceListService;

    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }

    public ListResult<IdentityResourceListItem> IdentityResources { get; private set; } = default!;

    [TempData] public string? DeleteErrorMessage { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Pagination pagination = ResolvePagination();

        IdentityResources =
            await _identityResourceListService.GetIdentityResourcesAsync(new ListQuery(Filter, pagination),
                cancellationToken);
    }

    public async Task<IActionResult> OnPostDeleteAsync(string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
            return NotFound();

        IdentityResourceDeleteResult result =
            await _identityResourceListService.DeleteIdentityResourceAsync(name, cancellationToken);

        switch (result)
        {
            case IdentityResourceDeleteResult.NotFound:
                return NotFound();
            case IdentityResourceDeleteResult.Blocked:
                DeleteErrorMessage = $"Identity resource '{name}' is in use or non-editable and cannot be deleted.";
                break;
        }

        return RedirectToPage(new { Filter, PageNumber });
    }
}