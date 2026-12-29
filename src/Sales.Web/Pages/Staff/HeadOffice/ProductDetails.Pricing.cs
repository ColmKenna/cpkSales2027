using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

public sealed partial class ProductDetailsModel
{
    [BindProperty, Display(Name = "Base price")]
    public decimal? BasePrice { get; set; }

    /// <summary>The day the price starts, or null to change it now.</summary>
    [BindProperty, Display(Name = "Start date")] public DateOnly? StartsOn { get; set; }

    /// <summary>The price that the form showed as current.</summary>
    [BindProperty] public decimal? ReplacesPrice { get; set; }

    /// <summary>The quantity that a new quantity break starts at, as text with a decimal point.</summary>
    [BindProperty] public string? BreakFrom { get; set; }

    /// <summary>The price of a new quantity break.</summary>
    [BindProperty] public decimal? BreakPrice { get; set; }

    /// <summary>The unit that the form showed for a quantity break.</summary>
    [BindProperty] public string? BreakUnit { get; set; }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (ReplacesPrice is not { } replacesPrice)
            return BadRequest();
        ValidateBasePrice();
        if (HasErrorsIn(nameof(BasePrice)) || HasErrorsIn(nameof(StartsOn)))
            return await ShowPageAsync(cancellationToken);
        if (StartsOn is { } startsOn)
            return await ScheduleAsync(BasePrice!.Value, startsOn, cancellationToken);

        return await FinishPostAsync(
            Catalog.ChangeBasePriceAsync(ProductId, BasePrice!.Value, replacesPrice, cancellationToken),
            nameof(BasePrice),
            "Someone else changed this price while you had the page open, so yours was not saved. " +
            "The current price is now shown above. Change it again if yours is still right.",
            changed => $"The base price is now {changed.PriceText}.",
            _ => RedirectToPage(new { ProductId }),
            cancellationToken);
    }

    private void ValidateBasePrice()
    {
        if (HasErrorsIn(nameof(BasePrice)))
            return;
        if (BasePrice is null)
            ModelState.AddModelError(nameof(BasePrice), "Enter a base price.");
        else if (!CatalogLimits.IsPrice(BasePrice.Value))
            ModelState.AddModelError(nameof(BasePrice), new PriceAttribute().FormatErrorMessage("Base price"));
    }

    public async Task<IActionResult> OnPostCancelScheduledAsync(
        DateOnly? scheduledFor, CancellationToken cancellationToken)
    {
        if (scheduledFor is not { } startsOn)
            return BadRequest();

        ApiCallResult<CancelledPriceDto> result = await ReadAccessAsync(
            Catalog.CancelScheduledPriceAsync(ProductId, startsOn, cancellationToken));
        if (result.Value is not null)
            StatusMessage = $"The price from {FormatDay(startsOn)} is cancelled.";
        else if (result.StatusCode == HttpStatusCode.NotFound)
            ErrorMessage = $"The price from {FormatDay(startsOn)} has already started or been cancelled.";
        else
            return StaffAccessFilter.Failure(result.StatusCode);
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostAddBreakAsync(CancellationToken cancellationToken)
    {
        if (!Array.Exists(Units.All, option => option.Unit == BreakUnit))
            return BadRequest();
        if (!TryValidateQuantityBreak(out decimal from))
            return await ShowPageAsync(cancellationToken);

        ApiCallResult<QuantityBreakDto> result = await ReadAccessAsync(
            Catalog.AddQuantityBreakAsync(ProductId, from, BreakPrice!.Value, BreakUnit!, cancellationToken));
        if (DescribeBreakFailure(result.StatusCode, from, BreakUnit!) is { } problem)
        {
            ModelState.AddModelError(nameof(BreakFrom), problem);
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } added)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Saved the quantity break {added.Text}. {added.Warning ?? "It applies from now on."}";
        return RedirectToPage(new { ProductId });
    }

    private bool TryValidateQuantityBreak(out decimal from)
    {
        bool isEach = BreakUnit == Units.Each;
        decimal? entered = Units.Read(BreakFrom);
        from = entered ?? 0m;
        if (entered is null || !Quantities.IsBreak(from, isWhole: isEach))
            ModelState.AddModelError(nameof(BreakFrom), isEach
                ? $"Enter a whole number from 2 to {CallLimits.MaxOrderQuantity}."
                : $"Enter a number up to {CallLimits.MaxOrderQuantity}, such as 12.5.");
        if (!HasErrorsIn(nameof(BreakPrice)) && (BreakPrice is not { } price || !CatalogLimits.IsPrice(price)))
            ModelState.AddModelError(nameof(BreakPrice), new PriceAttribute().FormatErrorMessage(nameof(BreakPrice)));
        return !HasErrorsIn(nameof(BreakFrom)) && !HasErrorsIn(nameof(BreakPrice));
    }

    private static string? DescribeBreakFailure(HttpStatusCode? statusCode, decimal from, string unit) =>
        statusCode switch
        {
            HttpStatusCode.Conflict =>
                $"There is already a break at {Units.BreakQuantityText(from, unit)}, so yours was not saved. " +
                "Remove that one below first, or enter another quantity.",
            HttpStatusCode.PreconditionFailed =>
                "Someone else changed the unit of this product while you had the page open, so nothing was saved. " +
                "Enter the quantity and price for the unit shown now.",
            HttpStatusCode.BadRequest =>
                "Enter more than the least that can be ordered. To change the price of every quantity, change the base price.",
            _ => null
        };

    public async Task<IActionResult> OnPostRemoveBreakAsync(CancellationToken cancellationToken)
    {
        if (Units.Read(BreakFrom) is not { } from || !Array.Exists(Units.All, option => option.Unit == BreakUnit))
            return BadRequest();

        ApiCallResult<RemovedQuantityBreakDto> result = await ReadAccessAsync(
            Catalog.RemoveQuantityBreakAsync(ProductId, from, BreakUnit!, cancellationToken));

        // One that is gone already is what was asked for.
        if (result.Value is null && result.StatusCode != HttpStatusCode.NotFound)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The quantity break at {Units.BreakQuantityText(from, BreakUnit!)} is removed.";
        return RedirectToPage(new { ProductId });
    }

    private async Task<IActionResult> ScheduleAsync(
        decimal price, DateOnly startsOn, CancellationToken cancellationToken)
    {
        ApiCallResult<ScheduledPriceDto> result = await ReadAccessAsync(
            Catalog.SchedulePriceAsync(ProductId, price, startsOn, cancellationToken));
        switch (result.StatusCode)
        {
            case HttpStatusCode.Conflict:
                ModelState.AddModelError(nameof(StartsOn),
                    $"Another price already starts on {FormatDay(startsOn)}, so yours was not saved. " +
                    "Cancel that one below first, or choose another day.");
                return await ShowPageAsync(cancellationToken);
            case HttpStatusCode.BadRequest:
                ModelState.AddModelError(nameof(StartsOn),
                    "Choose a day after today, or leave this empty to change the price now.");
                return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } scheduled)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The base price changes to {scheduled.Price:C} on {FormatDay(scheduled.StartsOn)}.";
        return RedirectToPage(new { ProductId });
    }
}
