using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Sales.Web.Services;

/// <summary>
///     A staff page whose handlers call Sales.Api endpoints that require its area's role. Each of those
///     calls checks the role and reports the caller's roles, so <see cref="StaffAccessFilter" /> does not
///     ask for them separately first.
/// </summary>
public abstract class StaffDataPageModel : PageModel
{
    /// <summary>
    ///     Awaits a role-protected call and records the areas it reported. The page is refused unless one
    ///     of its calls confirms access.
    /// </summary>
    private protected async Task<ApiCallResult<T>> ReadAccessAsync<T>(Task<ApiCallResult<T>> call)
    {
        ApiCallResult<T> result = await call;
        if (result.StaffRoles is { } roles)
            HttpContext.Features.Set(StaffNavigation.For(roles, PageContext.ActionDescriptor.ViewEnginePath));

        return result;
    }
}
