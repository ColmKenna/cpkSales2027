using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Sales.Web.Services;

/// <summary>
///     A staff page whose handlers call Sales.Api endpoints that require its area's role. Each of those
///     calls checks the role and reports the caller's roles, so <see cref="StaffAccessFilter" /> does not
///     ask for them separately first.
/// </summary>
public abstract class StaffDataPageModel : PageModel
{
    [TempData] public string? StatusMessage { get; set; }

    public string? InvalidField(string field) =>
        ModelState.GetFieldValidationState(field) == ModelValidationState.Invalid ? "true" : null;

    /// <summary>
    ///     Reloads page state for GET requests or after a POST validation/conflict error.
    /// </summary>
    private protected virtual Task<IActionResult> LoadAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException($"{GetType().Name} must override {nameof(LoadAsync)}.");

    /// <summary>
    ///     Awaits a role-protected call and records the areas it reported. The page is refused unless one
    ///     of its calls confirms access.
    /// </summary>
    private protected async Task<ApiCallResult<T>> ReadAccessAsync<T>(Task<ApiCallResult<T>> call) =>
        RecordAccess(await call);

    /// <summary>
    ///     Records the areas reported by a completed role-protected call on the request thread. Use this after
    ///     <see cref="Task.WhenAll(Task[])" /> so <see cref="HttpContext.Features" /> is not mutated concurrently.
    /// </summary>
    private protected ApiCallResult<T> RecordAccess<T>(ApiCallResult<T> result)
    {
        if (result.StaffRoles is { } roles)
            HttpContext.Features.Set(StaffNavigation.For(roles, PageContext.ActionDescriptor.ViewEnginePath));

        return result;
    }

    private protected async Task<(T? Value, IActionResult? Failure)> ReadOrFailAsync<T>(Task<ApiCallResult<T>> call)
    {
        ApiCallResult<T> result = await ReadAccessAsync(call);
        return result.Value is { } value
            ? (value, null)
            : (default, StaffAccessFilter.Failure(result.StatusCode));
    }

    private protected async Task<IActionResult> LoadPageAsync<T>(Task<ApiCallResult<T>> call, Action<T> assign)
    {
        (T? value, IActionResult? failure) = await ReadOrFailAsync(call);
        if (failure is not null)
            return failure;

        assign(value!);
        return Page();
    }

    private protected async Task<IActionResult> FinishPostAsync<T>(
        Task<ApiCallResult<T>> call,
        Func<T, string> statusMessage,
        Func<T, IActionResult> redirect,
        Action? onConflict = null,
        CancellationToken cancellationToken = default)
    {
        ApiCallResult<T> result = await ReadAccessAsync(call);
        if (result.StatusCode == HttpStatusCode.Conflict && onConflict is not null)
        {
            onConflict();
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } value)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = statusMessage(value);
        return redirect(value);
    }

    private protected async Task<IActionResult> ReloadAndExplainAsync(
        Action explain, CancellationToken cancellationToken)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is PageResult)
            explain();
        return page;
    }

    private protected async Task<IActionResult> FinishPostAsync<T>(
        Task<ApiCallResult<T>> call,
        Func<T, Task<IActionResult>> onSuccess,
        Action? onConflictLoaded = null,
        Action? onBadRequestLoaded = null,
        CancellationToken cancellationToken = default)
    {
        ApiCallResult<T> result = await ReadAccessAsync(call);
        if (result.StatusCode == HttpStatusCode.Conflict && onConflictLoaded is not null)
            return await ReloadAndExplainAsync(onConflictLoaded, cancellationToken);

        if (result.StatusCode == HttpStatusCode.BadRequest && onBadRequestLoaded is not null)
            return await ReloadAndExplainAsync(onBadRequestLoaded, cancellationToken);

        return result.Value is { } value
            ? await onSuccess(value)
            : StaffAccessFilter.Failure(result.StatusCode);
    }

    private protected Task<IActionResult> FinishPostAsync<T>(
        Task<ApiCallResult<T>> call,
        Func<T, string> statusMessage,
        Func<T, IActionResult> redirect,
        Action? onConflictLoaded,
        Action? onBadRequestLoaded,
        CancellationToken cancellationToken = default) =>
        FinishPostAsync(
            call,
            value =>
            {
                StatusMessage = statusMessage(value);
                return Task.FromResult(redirect(value));
            },
            onConflictLoaded,
            onBadRequestLoaded,
            cancellationToken);

    private protected Task<IActionResult> FinishPostAsync<T>(
        Task<ApiCallResult<T>> call,
        string conflictField,
        string conflictMessage,
        Func<T, string> statusMessage,
        Func<T, IActionResult> redirect,
        CancellationToken cancellationToken = default) =>
        FinishPostAsync(
            call,
            statusMessage,
            redirect,
            () => ModelState.AddModelError(conflictField, conflictMessage),
            cancellationToken);
}
