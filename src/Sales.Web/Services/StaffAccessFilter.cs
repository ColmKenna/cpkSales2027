using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Sales.Web.Services;

/// <summary>
///     Opens a staff page only while the caller holds its area's role. Pages with no data ask Sales.Api
///     first; a <see cref="StaffDataPageModel" /> learns the same from the call that loads its data.
/// </summary>
internal sealed class StaffAccessFilter(SalesAuthorizedApiClient api) : IAsyncResourceFilter, IAsyncResultFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        HttpContext http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        var descriptor = (CompiledPageActionDescriptor)context.ActionDescriptor;
        if (descriptor.ModelTypeInfo?.IsSubclassOf(typeof(StaffDataPageModel)) == true)
        {
            await next();
            return;
        }

        ApiCallResult<string[]> result = await api.GetStaffRolesAsync(http.RequestAborted);
        if (result.Value is null)
        {
            context.Result = Failure(result.StatusCode);
            return;
        }

        StaffNavigation navigation = StaffNavigation.For(result.Value, descriptor.ViewEnginePath);
        if (descriptor.ViewEnginePath == "/Staff/Index")
        {
            // A signed-in customer with no staff assignments keeps the original catalogue.
            context.Result = new RedirectToPageResult(navigation.Allowed.FirstOrDefault()?.Page ?? "/Index");
            return;
        }

        http.Features.Set(navigation);
        if (navigation.Current is null)
        {
            context.Result = Failure(HttpStatusCode.Forbidden);
            return;
        }

        await next();
    }

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        // Refuse by default: a data page that never heard its role confirmed must not render.
        if (context.Result is PageResult && context.HttpContext.Features.Get<StaffNavigation>()?.Current is null)
            context.Result = Failure(HttpStatusCode.Forbidden);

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
