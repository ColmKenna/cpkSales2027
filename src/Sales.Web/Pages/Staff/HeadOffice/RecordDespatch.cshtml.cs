using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Copies what the warehouse reports that it sent of an accepted order. The form starts with everything that is
///     outstanding, sent today.
/// </summary>
public sealed class RecordDespatchModel(HeadOfficeOrdersClient api) : StaffDataPageModel
{
    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>A quantity as it was typed.</summary>
    public sealed class EnteredLine
    {
        public Guid ProductId { get; set; }
        public string? Quantity { get; set; }
    }

    [BindProperty(SupportsGet = true)] public int OrderId { get; set; }

    /// <summary>Sent with the despatch, so that sending it twice records it once.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    /// <summary>The order's revision when the form was opened.</summary>
    [BindProperty] public int Revision { get; set; }

    /// <summary>A day as a date box sends it, such as 2026-12-24.</summary>
    [BindProperty] public string? DespatchedOn { get; set; }

    [BindProperty] public List<EnteredLine> Lines { get; set; } = [];

    /// <summary>Shown on the order's own page.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Shown on the order's own page.</summary>
    [TempData] public string? ProblemMessage { get; set; }

    public string? ErrorMessage { get; private set; }
    public HeadOfficeOrderDetailsDto Order { get; private set; } = null!;

    /// <summary>How many products on the order have been sent in full.</summary>
    public int Finished { get; private set; }

    /// <summary>The products that still have something to send, in the same order as <see cref="Lines" />.</summary>
    public SavedOrderLineDto[] Outstanding { get; private set; } = [];

    public DespatchWindowDto Window => Order.DespatchWindow!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } elsewhere)
            return elsewhere;

        SubmissionId = Guid.CreateVersion7();
        Revision = Order.Revision;
        DespatchedOn = FormatDate(Window.Last);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // Text that is typed wrong is kept as text, so anything else that cannot be read was not typed.
        if (!ModelState.IsValid || SubmissionId == Guid.Empty)
            return BadRequest();

        DateOnly? despatchedOn = ReadDate();
        List<DespatchEntryDto> sent = [];
        foreach (EnteredLine line in Lines)
        {
            if (Units.Read(line.Quantity) is not (>= 0 and <= CallLimits.MaxOrderQuantity and var quantity))
                return await ShowAsync(null, cancellationToken);
            if (quantity > 0)
                sent.Add(new DespatchEntryDto(line.ProductId, quantity));
        }

        if (despatchedOn is null)
            return await ShowAsync(null, cancellationToken);
        if (sent.Count == 0)
            return await ShowAsync("Enter how much was despatched of at least one product.", cancellationToken);

        ApiCallResult<RecordedDespatchDto> result = await ReadAccessAsync(api.RecordDespatchAsync(
            OrderId, SubmissionId, Revision, despatchedOn.Value, sent, cancellationToken));
        if (result.Value is { } recorded)
        {
            StatusMessage = recorded.Despatched == DespatchProgressNames.All
                ? $"Despatch recorded. Everything on Order {OrderId} has been despatched."
                : $"Despatch recorded. Some of Order {OrderId} is still outstanding.";
            return RedirectToPage("./OrderDetails", new { OrderId });
        }

        switch (result.StatusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound:
                return StaffAccessFilter.Failure(result.StatusCode);
            case HttpStatusCode.Conflict:
                return ShowOrderInstead();
            case HttpStatusCode.BadRequest:
                return await ShowAsync(null, cancellationToken);
            default:
                return await ShowAsync(
                    "Recording did not finish. Try again. The Despatch will be recorded only once.", cancellationToken);
        }
    }

    internal static string FormatDate(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    internal static string QuantityField(int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{nameof(Lines)}[{index}].{nameof(EnteredLine.Quantity)}");

    private DateOnly? ReadDate() =>
        DateOnly.TryParseExact(DespatchedOn, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date
            : null;

    /// <summary>Shows the form as it was filled in, with what is wrong beside each box.</summary>
    private async Task<IActionResult> ShowAsync(string? error, CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } elsewhere)
            return elsewhere;
        if (Order.Revision != Revision)
            return ShowOrderInstead();

        if (ReadDate() is not { } date)
            ModelState.AddModelError(nameof(DespatchedOn), "Enter the date of the Despatch");
        else if (date > Window.Last)
            ModelState.AddModelError(nameof(DespatchedOn), "Enter today or an earlier date");
        else if (date < Window.First)
            ModelState.AddModelError(nameof(DespatchedOn),
                $"The Order was accepted on {Window.First.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. Enter that date or a later one");
        for (int i = 0; i < Outstanding.Length; i++)
        {
            (decimal outstanding, string unit) = (Outstanding[i].Outstanding, Outstanding[i].Unit);
            decimal? quantity = Units.ReadCount(Lines[i].Quantity, unit);
            if (quantity is null)
                ModelState.AddModelError(QuantityField(i), unit == Units.Each
                    ? "Enter a whole number, or 0 if none went"
                    : "Enter a number, such as 2.5, or 0 if none went");
            else if (quantity > outstanding)
                ModelState.AddModelError(
                    QuantityField(i), $"Only {Units.Describe(outstanding, unit)} outstanding");
        }

        ErrorMessage = error ?? "Nothing was recorded. Correct what is marked below.";
        return Page();
    }

    // Filling in the form again could record the same report twice, so what is already recorded comes first.
    private RedirectToPageResult ShowOrderInstead()
    {
        ProblemMessage = "This Order changed after the form opened. " +
            "Check what has been despatched below before you record anything else.";
        return RedirectToPage("./OrderDetails", new { OrderId });
    }

    /// <summary>
    ///     Reads the order and lines the boxes up with what is outstanding. Returns where to go instead when there is
    ///     nothing to despatch.
    /// </summary>
    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<HeadOfficeOrderDetailsDto> result = await ReadAccessAsync(
            api.GetHeadOfficeOrderAsync(OrderId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Order = result.Value;
        if (Order.DespatchWindow is null)
        {
            ProblemMessage = "There is nothing to despatch on this Order now.";
            return RedirectToPage("./OrderDetails", new { OrderId });
        }

        // The warehouse reports each product as a whole, also when some of it is free of charge.
        SavedOrderLineDto[] products = [.. Order.Lines.GroupBy(line => line.ProductId).Select(Combine)];
        Outstanding = [.. products.Where(line => line.Outstanding > 0)];
        Finished = products.Length - Outstanding.Length;
        Dictionary<Guid, string?> entered = Lines
            .DistinctBy(line => line.ProductId)
            .ToDictionary(line => line.ProductId, line => line.Quantity);
        Lines =
        [
            .. Outstanding.Select(line => new EnteredLine
            {
                ProductId = line.ProductId,
                Quantity = entered.TryGetValue(line.ProductId, out string? typed)
                    ? typed
                    : Units.Format(line.Outstanding)
            })
        ];
        return null;

        static SavedOrderLineDto Combine(IEnumerable<SavedOrderLineDto> lines) => lines.Aggregate((one, other) => one with
        {
            Quantity = one.Quantity + other.Quantity,
            Despatches =
            [
                .. one.Despatches.Concat(other.Despatches)
                    .GroupBy(despatch => despatch.On, despatch => despatch.Quantity)
                    .OrderBy(day => day.Key)
                    .Select(day => new LineDespatchDto(day.Key, day.Sum()))
            ]
        });
    }
}
