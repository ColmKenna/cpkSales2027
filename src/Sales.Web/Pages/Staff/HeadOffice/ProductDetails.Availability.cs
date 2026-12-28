using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

public sealed partial class ProductDetailsModel
{
    public async Task<IActionResult> OnPostAvailabilityAsync(CancellationToken cancellationToken)
    {
        bool isRunOut = MarkedAs == AvailabilityNames.RunOut;
        bool isTemporary = MarkedAs == AvailabilityNames.TemporarilyUnavailable;
        if ((MarkedAs is not (AvailabilityNames.Active or AvailabilityNames.Discontinuing) && !isRunOut && !isTemporary) ||
            (isRunOut && !Array.Exists(Units.All, option => option.Unit == RunOutUnit)))
            return BadRequest();

        // A day that cannot be read must not pass for an unknown one.
        if (isTemporary && HasErrorsIn(nameof(ExpectedBack)))
        {
            ModelState.Remove(nameof(ExpectedBack));
            return await RefuseDayAsync();
        }

        bool isEach = RunOutUnit == Units.Each;
        decimal? quantity = isRunOut ? Units.Read(RunOutQuantity) : null;
        if (isRunOut && (quantity is not { } entered || !Quantities.IsRunOut(entered, isWhole: isEach)))
        {
            ModelState.AddModelError(nameof(RunOutQuantity), isEach
                ? $"Enter a whole number from 1 to {Quantities.MaxRunOut}."
                : $"Enter a number above zero and up to {Quantities.MaxRunOut}, such as 12.5.");
            return await ShowPageAsync(cancellationToken);
        }

        ApiCallResult<MarkedProductDto> result = await ReadAccessAsync(
            Catalog.MarkProductAsync(
                ProductId,
                MarkedAs!,
                quantity,
                RunOutUnit ?? Units.Each,
                isTemporary ? ExpectedBack : null,
                BringBack,
                cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "Someone else retired this product while you had the page open, so nothing was saved.";
            return RedirectToPage(new { ProductId });
        }

        if (result.StatusCode == HttpStatusCode.BadRequest && isTemporary)
            return await RefuseDayAsync();
        if (result.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            ModelState.AddModelError(nameof(RunOutQuantity),
                "Someone else changed the unit of this product while you had the page open, so nothing was saved. " +
                "Enter the quantity in the unit shown now.");
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = BringBack
            ? $"The product is no longer retired, and is marked as {AvailabilityNames.Text(saved.MarkedAs)}."
            : $"The product is marked as {AvailabilityNames.Text(saved.MarkedAs)}.";
        return RedirectToPage(new { ProductId });

        Task<IActionResult> RefuseDayAsync()
        {
            ModelState.AddModelError(nameof(ExpectedBack),
                "Choose a day after today and less than a year away, or leave this empty.");
            return ShowPageAsync(cancellationToken);
        }
    }

    public async Task<IActionResult> OnPostWatchAsync(CancellationToken cancellationToken)
    {
        string? note = string.IsNullOrWhiteSpace(WatchedNote) ? null : WatchedNote.Trim();
        if (note?.Length > CatalogLimits.MaxWatchedNoteLength)
        {
            ModelState.AddModelError(nameof(WatchedNote),
                $"Enter a note of up to {CatalogLimits.MaxWatchedNoteLength} characters.");
            return await ShowPageAsync(cancellationToken);
        }

        ApiCallResult<WatchedProductDto> result = await ReadAccessAsync(
            Catalog.SetWatchedAsync(ProductId, isWatched: true, note, cancellationToken));
        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(WatchedNote),
                $"Enter a note of up to {CatalogLimits.MaxWatchedNoteLength} characters.");
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = note is null
            ? "The product is marked as Watched."
            : "The product is marked as Watched, with your note.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostUnwatchAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<WatchedProductDto> result = await ReadAccessAsync(
            Catalog.SetWatchedAsync(ProductId, isWatched: false, note: null, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The product is no longer Watched.";
        return RedirectToPage(new { ProductId });
    }
}
