using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Corrects a call that the signed-in rep recorded. The rep can change or remove what is there, but not add to
///     it. Nothing is stored until they save.
/// </summary>
public sealed class EditCallModel(RepClient api) : StaffDataPageModel
{
    /// <summary>A product on the call. Only its id and Remove are sent for one whose values cannot be changed.</summary>
    public sealed class StockLine
    {
        public Guid ProductId { get; set; }
        public bool IsLow { get; set; }

        /// <summary>The text as typed, so that a mistake can be shown again.</summary>
        public string? Count { get; set; }

        public bool Remove { get; set; }
    }

    /// <summary>A competitor note on the call. What it is linked to cannot be changed.</summary>
    public sealed class CompetitorNote
    {
        public int Number { get; set; }

        // The browser counts a line break as one character but sends two.
        public string? Text { get; set => field = CallFormHelpers.NormalizeLineEndings(value); }

        public bool Remove { get; set; }
    }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }
    [BindProperty(SupportsGet = true)] public int CallId { get; set; }

    /// <summary>The revision that the form was made from.</summary>
    [BindProperty] public int Revision { get; set; }

    [BindProperty] public string? Channel { get; set; }

    // The browser counts a line break as one character but sends two.
    [BindProperty] public string? PitchNotes { get; set => field = CallFormHelpers.NormalizeLineEndings(value); }

    [BindProperty] public List<StockLine> Stock { get; set; } = [];

    [BindProperty] public List<CompetitorNote> CompetitorNotes { get; set; } = [];

    /// <summary>The outcome that each campaign on the call should have, by the campaign's id. Null removes it.</summary>
    // Without a name, a form that has no campaigns would not bind.
    [BindProperty(Name = nameof(Outcomes))] public Dictionary<int, int?> Outcomes { get; set; } = [];

    /// <summary>The Ranges whose proposed change the rep takes off the call.</summary>
    [BindProperty] public List<int> TakenOffRanges { get; set; } = [];

    public string? ErrorMessage { get; private set; }

    /// <summary>The call as it is saved now.</summary>
    public SavedCallRecordDto Call { get; private set; } = null!;

    /// <summary>The low-stock levels that apply at the location now to the products on the call.</summary>
    public Dictionary<Guid, LowStockLevelDto> LowStockLevels { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadCallAsync(cancellationToken) is { } elsewhere)
            return elsewhere;

        StartAgain();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // Every field that the rep fills in is text that Validate checks, so only a form that this page did not
        // make fails to bind.
        if (!ModelState.IsValid)
            return BadRequest();
        if (await LoadCallAsync(cancellationToken) is { } elsewhere)
            return elsewhere;

        Validate();
        if (!ModelState.IsValid || ErrorMessage is not null)
        {
            // What the rep typed belongs to the call as it was, so checking it against this one means nothing.
            if (Revision != Call.Revision)
                return ShowChanged();
            ErrorMessage ??= "Nothing is saved yet. Correct what is marked below.";
            return Page();
        }

        ApiCallResult<SavedCallDto> result = await ReadAccessAsync(
            api.CorrectCallAsync(LocationId, CallId, BuildCorrectCallDto(), cancellationToken));
        if (result.Value is not null)
        {
            StatusMessage = "Your changes to this Call are saved.";
            return RedirectToPage("./SavedCall", new { LocationId, CallId });
        }

        return await HandleSaveFailureAsync(result.StatusCode, cancellationToken);
    }

    private CorrectCallDto BuildCorrectCallDto() => new(
        Revision,
        Channel!,
        PitchNotes,
        [.. Kept.Select(ToEntry)],
        [.. KeptNotes.Select(note => new CompetitorNoteTextDto(note.Number, note.Text))],
        [.. Outcomes.Values.OfType<int>()],
        [.. KeptRanges]);

    private async Task<IActionResult> HandleSaveFailureAsync(
        HttpStatusCode? statusCode, CancellationToken cancellationToken)
    {
        // The form can only show lines that are still on the call.
        if (Revision != Call.Revision && statusCode is null or >= HttpStatusCode.InternalServerError)
            return ShowChanged();

        switch (statusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                or HttpStatusCode.BadRequest:
                return StaffAccessFilter.Failure(statusCode);
            case HttpStatusCode.Conflict:
                return await LoadCallAsync(cancellationToken) ?? ShowChanged();
            case HttpStatusCode.UnprocessableEntity:
                // The product shows as unavailable now, with the values that were saved.
                if (await LoadCallAsync(cancellationToken) is { } failure)
                    return failure;
                if (Revision != Call.Revision)
                    return ShowChanged();
                ErrorMessage = "Nothing was saved, because a product that you changed is no longer available to you. " +
                    "You can keep it as it is or remove it.";
                return Page();
            default:
                ErrorMessage = "Saving did not finish. Choose Save changes to try again. Doing it twice is safe.";
                return Page();
        }
    }

    internal static string CountField(int index) => CallFormHelpers.CountField(index);

    internal static string NoteField(int index) => CallFormHelpers.NoteTextField(index);

    /// <summary>The note as it is saved now, or null when it was removed after the form was made.</summary>
    internal SavedCompetitorNoteDto? FindSaved(CompetitorNote note) =>
        Array.Find(Call.CompetitorNotes, saved => saved.Number == note.Number);

    /// <summary>The product as it is saved now, or null when it was removed after the form was made.</summary>
    internal SavedStockLineDto? FindSaved(StockLine line) =>
        Array.Find(Call.Stock, saved => saved.ProductId == line.ProductId);

    /// <summary>
    ///     Whether the values can be changed. Checking a product that was not checked adds something, and a product
    ///     that the rep may not see cannot be judged.
    /// </summary>
    internal static bool CanChange(SavedStockLineDto saved) => saved is { IsNotChecked: false, Product: not null };

    /// <summary>
    ///     The lines that saving would keep. A phone call has no products that were not checked. One that is gone
    ///     already, because this form was saved before, counts as not checked when nothing was sent about it.
    /// </summary>
    private bool IsKept(StockLine line) => !line.Remove &&
        !(Channel == RecordCallModel.Phone &&
            (FindSaved(line)?.IsNotChecked ?? (!line.IsLow && string.IsNullOrWhiteSpace(line.Count))));

    private IEnumerable<StockLine> Kept => Stock.Where(IsKept);

    private IEnumerable<CompetitorNote> KeptNotes => CompetitorNotes.Where(note => !note.Remove);

    private IEnumerable<int> KeptRanges =>
        (Call.RangeReview?.Changes ?? []).Select(change => change.RangeId).Except(TakenOffRanges);

    private StockEntryDto ToEntry(StockLine line)
    {
        SavedStockLineDto? saved = FindSaved(line);
        string unit = saved?.Unit ?? Units.Each;
        return saved is not null && !CanChange(saved)
            ? new StockEntryDto(line.ProductId, saved.Count, saved.IsLow, unit)
            : new StockEntryDto(line.ProductId, Units.ReadCount(line.Count, unit), line.IsLow, unit);
    }

    private void Validate()
    {
        CallValidation.CheckDetails(ModelState, Channel, PitchNotes);
        for (int i = 0; i < Stock.Count; i++)
        {
            StockLine line = Stock[i];
            if (IsKept(line) && FindSaved(line) is { } saved && CanChange(saved) &&
                FindCountProblem(line, saved.Unit) is { } problem)
                ModelState.AddModelError(CountField(i), problem);
        }

        for (int i = 0; i < CompetitorNotes.Count; i++)
        {
            CompetitorNote note = CompetitorNotes[i];
            if (!note.Remove && CallValidation.NoteProblem(note.Text, "Enter the note or tick Remove.") is { } problem)
                ModelState.AddModelError(NoteField(i), problem);
        }

        if (ModelState.IsValid && HasOriginalContent() && !HasKeptContent())
            ErrorMessage = "Nothing is saved yet. A saved Call cannot be deleted, so keep at least one thing that " +
                "you recorded: pitch notes, a competitor note, a campaign outcome, a Range change, a count or a Low mark.";
    }

    // Calls from before their contents were recorded have nothing to lose.
    private bool HasOriginalContent() =>
        Call.PitchNotes is not null || Call.CompetitorNotes.Length > 0 ||
        Call.Outcomes.Length > 0 || Call.RangeReview is not null || Call.Stock.Any(line => !line.IsNotChecked);

    private bool HasKeptContent() =>
        !string.IsNullOrWhiteSpace(PitchNotes) || KeptNotes.Any() ||
        Outcomes.Values.OfType<int>().Any() || KeptRanges.Any() ||
        Kept.Select(ToEntry).Any(entry => entry is not { Count: null, IsLow: false });

    private string? FindCountProblem(StockLine line, string unit) =>
        CallValidation.CountProblem(line.Count, unit,
            Channel == RecordCallModel.Phone && !line.IsLow ? "Enter a count, tick Low or tick Remove." : null);

    /// <summary>Reads the call. Returns where to go instead when the rep cannot correct it.</summary>
    private async Task<IActionResult?> LoadCallAsync(CancellationToken cancellationToken)
    {
        (SavedCallRecordDto? call, IActionResult? failure) = await ReadOrFailAsync(
            api.GetSavedCallAsync(LocationId, CallId, cancellationToken));
        if (failure is not null)
            return failure;

        Call = call!;
        if (!Call.CanEdit)
            return RedirectToPage("./SavedCall", new { LocationId, CallId });

        LowStockLevels = await CallFormHelpers.LoadLowStockLevelsAsync(
            api, LocationId, Call.Stock.Where(CanChange).Select(line => line.ProductId), cancellationToken);
        return null;
    }

    /// <summary>Fills the form with the call as it is saved now.</summary>
    private void StartAgain()
    {
        // Otherwise the fields would show what was sent.
        ModelState.Clear();
        Revision = Call.Revision;
        Channel = Call.Channel;
        PitchNotes = Call.PitchNotes;
        Stock =
        [
            .. Call.Stock.Select(line => new StockLine
            {
                ProductId = line.ProductId,
                IsLow = line.IsLow,
                Count = line.Count is { } count ? Units.Format(count) : null
            })
        ];
        CompetitorNotes =
        [
            .. Call.CompetitorNotes.Select(note => new CompetitorNote { Number = note.Number, Text = note.Text })
        ];
        Outcomes = Call.Outcomes.ToDictionary(saved => saved.Campaign.Id, saved => (int?)saved.OutcomeId);
        TakenOffRanges = [];
    }

    private PageResult ShowChanged()
    {
        StartAgain();
        ErrorMessage = "Nothing was saved, because this Call was corrected after the page opened. " +
            "It is shown as it is now. Make your changes again if they are still needed.";
        return Page();
    }
}
