using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin;

public abstract class PaginatedAdminIndexPageModel(IOptions<AdminConsoleOptions> options) : PageModel
{
    private readonly AdminConsoleOptions _options = options.Value;

    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    protected Pagination ResolvePagination()
    {
        Pagination pagination = Pagination.From(PageNumber, _options.DefaultPageSize);
        PageNumber = pagination.PageNumber;
        return pagination;
    }
}
