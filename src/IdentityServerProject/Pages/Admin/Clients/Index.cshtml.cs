using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Clients;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin.Clients;

public sealed class IndexModel(IClientListService clientListService, IOptions<AdminConsoleOptions> options)
    : PaginatedAdminIndexPageModel(options)
{
    private readonly IClientListService _clientListService = clientListService;

    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }

    public ListResult<ClientListItem> Clients { get; private set; } = default!;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Pagination pagination = ResolvePagination();

        Clients = await _clientListService.GetClientsAsync(new ListQuery(Filter, pagination), cancellationToken);
    }
}