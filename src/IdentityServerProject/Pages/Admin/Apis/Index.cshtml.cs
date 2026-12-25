using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Apis;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin.Apis;

public sealed class IndexModel(IApiResourceListService apiResourceListService, IOptions<AdminConsoleOptions> options)
    : PaginatedAdminIndexPageModel(options)
{
    private readonly IApiResourceListService _apiResourceListService = apiResourceListService;

    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }

    public ListResult<ApiResourceListItem> ApiResources { get; private set; } = default!;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Pagination pagination = ResolvePagination();

        ApiResources =
            await _apiResourceListService.GetApiResourcesAsync(new ListQuery(Filter, pagination), cancellationToken);
    }
}