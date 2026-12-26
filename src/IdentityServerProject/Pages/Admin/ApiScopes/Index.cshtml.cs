using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using IdentityServerProject.Services.ApiScopes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin.ApiScopes;

public sealed class IndexModel(IApiScopeListService apiScopeListService, IOptions<AdminConsoleOptions> options)
    : PaginatedAdminIndexPageModel(options)
{
    private readonly IApiScopeListService _apiScopeListService = apiScopeListService;

    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }

    public ListResult<ApiScopeListItem> ApiScopes { get; private set; } = default!;

    [TempData] public string? DeleteErrorMessage { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Pagination pagination = ResolvePagination();

        ApiScopes = await _apiScopeListService.GetApiScopesAsync(new ListQuery(Filter, pagination), cancellationToken);
    }

    public async Task<IActionResult> OnPostDeleteAsync(string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
            return NotFound();

        ApiScopeDeleteResult result = await _apiScopeListService.DeleteApiScopeAsync(name, cancellationToken);

        switch (result)
        {
            case ApiScopeDeleteResult.NotFound:
                return NotFound();
            case ApiScopeDeleteResult.Blocked:
                DeleteErrorMessage = $"'{name}' is still assigned to one or more clients and cannot be deleted.";
                break;
        }

        return RedirectToPage(new { Filter, PageNumber });
    }
}