using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin.Users;

public sealed class IndexModel(IUserListService userListService, IOptions<AdminConsoleOptions> options)
    : PaginatedAdminIndexPageModel(options)
{
    private readonly IUserListService _userListService = userListService;

    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }

    public ListResult<UserListItem> Users { get; private set; } = default!;

    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Set by the details page when a deletion did not end all of the user's access.</summary>
    [TempData] public string? WarningMessage { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Pagination pagination = ResolvePagination();

        Users = await _userListService.GetUsersAsync(new ListQuery(Filter, pagination), cancellationToken);
    }

    public async Task<IActionResult> OnPostUnlockAsync(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
            return NotFound();

        UserUnlockResult result = await _userListService.UnlockUserAsync(UserId.Create(id), cancellationToken);
        if (result.Status == UserUnlockStatus.NotFound)
            return NotFound();

        StatusMessage = result.Status == UserUnlockStatus.Failed
            ? UserUnlockMessages.FormatFailure(result)
            : UserUnlockMessages.Success;
        return RedirectToPage(new { Filter, PageNumber });
    }
}