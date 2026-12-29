using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

public sealed partial class ProductDetailsModel
{
    private readonly record struct AvailabilityInput(
        string MarkedAs, decimal? Quantity, string RunOutUnit, DateOnly? ExpectedBack, bool IsTemporary);

    /// <summary>Optional Head Office note when marking the product as Watched.</summary>
    [BindProperty] public string? WatchedNote { get; set; }

    /// <summary>Active, Discontinuing, RunOut or TemporarilyUnavailable.</summary>
    [BindProperty] public string? MarkedAs { get; set; }

    /// <summary>What there was to sell when run-out began, as text with a decimal point.</summary>
    [BindProperty] public string? RunOutQuantity { get; set; }

    /// <summary>The unit that the form asked for the Run-out Quantity in.</summary>
    [BindProperty] public string? RunOutUnit { get; set; }

    /// <summary>Around when a product that is Temporarily Unavailable should be back, or null when nobody knows.</summary>
    [BindProperty, Display(Name = "Expected Back")] public DateOnly? ExpectedBack { get; set; }

    /// <summary>Whether the form showed the product as retired, so that saving it brings the product back.</summary>
    [BindProperty] public bool BringBack { get; set; }

    public async Task<IActionResult> OnPostAvailabilityAsync(CancellationToken cancellationToken)
    {
        (AvailabilityInput? input, IActionResult? failure) = await ReadAvailabilityInputAsync(cancellationToken);
        if (failure is not null)
            return failure;

        AvailabilityInput valid = input!.Value;
        ApiCallResult<MarkedProductDto> result = await ReadAccessAsync(
            Catalog.MarkProductAsync(
                ProductId,
                valid.MarkedAs,
                valid.Quantity,
                valid.RunOutUnit,
                valid.ExpectedBack,
                BringBack,
                cancellationToken));
        return await HandleAvailabilityResultAsync(result, valid.IsTemporary, cancellationToken);
    }

    private async Task<(AvailabilityInput? Input, IActionResult? Failure)> ReadAvailabilityInputAsync(
        CancellationToken cancellationToken)
    {
        bool isRunOut = MarkedAs == AvailabilityNames.RunOut;
        bool isTemporary = MarkedAs == AvailabilityNames.TemporarilyUnavailable;
        if (!IsValidAvailabilityChoice(isRunOut, isTemporary))
            return (null, BadRequest());

        // A day that cannot be read must not pass for an unknown one.
        if (isTemporary && HasErrorsIn(nameof(ExpectedBack)))
        {
            ModelState.Remove(nameof(ExpectedBack));
            return (null, await RefuseExpectedBackAsync(cancellationToken));
        }

        decimal? quantity = null;
        if (isRunOut && !TryReadRunOutQuantity(out quantity))
            return (null, await ShowPageAsync(cancellationToken));

        return (new AvailabilityInput(
            MarkedAs!,
            quantity,
            RunOutUnit ?? Units.Each,
            isTemporary ? ExpectedBack : null,
            isTemporary), null);
    }

    private bool IsValidAvailabilityChoice(bool isRunOut, bool isTemporary) =>
        (MarkedAs is AvailabilityNames.Active or AvailabilityNames.Discontinuing || isRunOut || isTemporary) &&
        (!isRunOut || Array.Exists(Units.All, option => option.Unit == RunOutUnit));

    private bool TryReadRunOutQuantity(out decimal? quantity)
    {
        bool isEach = RunOutUnit == Units.Each;
        quantity = Units.Read(RunOutQuantity);
        if (quantity is { } entered && Quantities.IsRunOut(entered, isWhole: isEach))
            return true;

        ModelState.AddModelError(nameof(RunOutQuantity), isEach
            ? $"Enter a whole number from 1 to {Quantities.MaxRunOut}."
            : $"Enter a number above zero and up to {Quantities.MaxRunOut}, such as 12.5.");
        return false;
    }

    private async Task<IActionResult> HandleAvailabilityResultAsync(
        ApiCallResult<MarkedProductDto> result, bool isTemporary, CancellationToken cancellationToken)
    {
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "Someone else retired this product while you had the page open, so nothing was saved.";
            return RedirectToPage(new { ProductId });
        }

        if (result.StatusCode == HttpStatusCode.BadRequest && isTemporary)
            return await RefuseExpectedBackAsync(cancellationToken);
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
    }

    private Task<IActionResult> RefuseExpectedBackAsync(CancellationToken cancellationToken)
    {
        ModelState.AddModelError(nameof(ExpectedBack),
            "Choose a day after today and less than a year away, or leave this empty.");
        return ShowPageAsync(cancellationToken);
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
