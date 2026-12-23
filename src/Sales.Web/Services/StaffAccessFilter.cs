using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Sales.Web.Services;

internal sealed record StaffArea(string Role, string Label, string Folder, string LandingPage)
{
    public string Page => Folder + LandingPage;
}

internal sealed record StaffNavigation(IReadOnlyList<StaffArea> Allowed, StaffArea? Current);

internal sealed class StaffAccessFilter(SalesAuthorizedApiClient api) : IAsyncResourceFilter
{
    private static readonly StaffArea[] Areas =
    [
        new(StaffRoles.Rep, "Rep", "/Staff/Rep/", "Home"),
        new(StaffRoles.Manager, "Manager", "/Staff/Manager/", "Visits"),
        new(StaffRoles.HeadOffice, "Head Office", "/Staff/HeadOffice/", "Worklist")
    ];

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        HttpContext http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        ApiCallResult<string[]> result = await api.GetStaffRolesAsync(http.RequestAborted);
        if (result.Value is null)
        {
            context.Result = Failure(result.StatusCode);
            return;
        }

        StaffArea[] allowed = Areas.Where(area => result.Value.Contains(area.Role, StringComparer.Ordinal)).ToArray();
        string page = ((PageActionDescriptor)context.ActionDescriptor).ViewEnginePath;
        if (page == "/Staff/Index")
        {
            // A signed-in customer with no staff assignments keeps the original catalogue.
            context.Result = new RedirectToPageResult(allowed.FirstOrDefault()?.Page ?? "/Index");
            return;
        }

        StaffArea? current = allowed.FirstOrDefault(area => page.StartsWith(area.Folder, StringComparison.Ordinal));
        http.Features.Set(new StaffNavigation(allowed, current));
        if (current is null)
        {
            context.Result = Failure(HttpStatusCode.Forbidden);
            return;
        }

        await next();
    }

    internal static IActionResult Failure(HttpStatusCode? status) => status switch
    {
        HttpStatusCode.Unauthorized => new ChallengeResult(),
        HttpStatusCode.Forbidden => new ViewResult
        {
            ViewName = "/Pages/Shared/StaffDenied.cshtml", StatusCode = StatusCodes.Status403Forbidden
        },
        HttpStatusCode.BadRequest => new BadRequestResult(),
        HttpStatusCode.NotFound => new NotFoundResult(),
        _ => new ViewResult
        {
            ViewName = "/Pages/Shared/StaffUnavailable.cshtml", StatusCode = StatusCodes.Status503ServiceUnavailable
        }
    };
}
