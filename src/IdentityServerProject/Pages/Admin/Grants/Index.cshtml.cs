using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Grants;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin.Grants;

public sealed class IndexModel(IGrantListService grantListService, IOptions<AdminConsoleOptions> options)
    : PaginatedAdminIndexPageModel(options)
{
    private readonly IGrantListService _grantListService = grantListService;

    [BindProperty(SupportsGet = true)] public string? SubjectId { get; set; }

    [BindProperty(SupportsGet = true)] public string? ClientId { get; set; }

    [BindProperty(SupportsGet = true)] public string? TypeFilter { get; set; }

    public ListResult<GrantListItem> Grants { get; private set; } = default!;

    [TempData] public string? SuccessMessage { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Pagination pagination = ResolvePagination();

        var filter = GrantFilter.Create(SubjectId, ClientId, TypeFilter);
        Grants = await _grantListService.GetGrantsAsync(
            filter,
            pagination,
            cancellationToken);
    }

    public Dictionary<string, string?> GetRouteValues() => new()
    {
        [nameof(SubjectId)] = SubjectId,
        [nameof(ClientId)] = ClientId,
        [nameof(TypeFilter)] = TypeFilter
    };

    public async Task<IActionResult> OnPostRevokeAsync(GrantKey key, CancellationToken cancellationToken)
    {
        if (key.IsEmpty)
            return NotFound();

        RevokeGrantResult result = await _grantListService.RevokeGrantAsync(key, cancellationToken);
        if (result == RevokeGrantResult.NotFound)
            return NotFound();

        SuccessMessage = "Grant revoked successfully.";
        return RedirectToPage(new
        {
            PageNumber,
            SubjectId,
            ClientId,
            TypeFilter
        });
    }
}