using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin.Roles;

public sealed class IndexModel(IRoleService roleService, IOptions<AdminConsoleOptions> options)
    : PaginatedAdminIndexPageModel(options)
{
    private readonly IRoleService _roleService = roleService;

    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }

    public ListResult<RoleListItem> Roles { get; private set; } = default!;

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public string? ErrorMessage { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Pagination pagination = ResolvePagination();

        Roles = await _roleService.GetRolesAsync(new ListQuery(Filter, pagination), cancellationToken);
    }

    public async Task<IActionResult> OnPostDeleteAsync(string id, CancellationToken cancellationToken)
    {
        AdminMutationResult result = await _roleService.DeleteRoleAsync(RoleId.Create(id), cancellationToken);
        if (!result.Succeeded)
        {
            ErrorMessage = result.ErrorMessage;
            return RedirectToPage(new { Filter, PageNumber });
        }

        StatusMessage = "Role successfully deleted.";
        return RedirectToPage(new { Filter, PageNumber });
    }
}