using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Shows a Prospect beside the customers and the other Prospects that it is likely to be, for Head Office to decide
///     whether it is one of them. Everything about the Prospect is decided in one go.
/// </summary>
public sealed class DecideDuplicateModel(HeadOfficeDuplicateClient api) : StaffDataPageModel
{
    internal const string IsNew = "new";

    [BindProperty(SupportsGet = true)] public int ProspectId { get; set; }

    /// <summary>One of the values that <see cref="Keep" />, <see cref="HandOver" />, <see cref="Merge" /> and IsNew give.</summary>
    [BindProperty] public string? Decision { get; set; }

    /// <summary>All the matches that the page showed.</summary>
    [BindProperty] public int[] Matches { get; set; } = [];

    /// <summary>Who had each Location then, as <see cref="Own" /> gives it. Nothing is handed over when it is somebody else's by now.</summary>
    [BindProperty] public string[] Owners { get; set; } = [];

    /// <summary>Shown on the worklist.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }
    public DuplicateReviewDto Review { get; private set; } = null!;

    internal static string Keep(int matchId) => string.Create(CultureInfo.InvariantCulture, $"keep-{matchId}");
    internal static string HandOver(int matchId) => string.Create(CultureInfo.InvariantCulture, $"handover-{matchId}");

    internal static string Own(int matchId, string? ownerId) =>
        string.Create(CultureInfo.InvariantCulture, $"{matchId}:{ownerId}");

    internal static string Merge(int matchId, int keptProspectId) =>
        string.Create(CultureInfo.InvariantCulture, $"merge-{matchId}-{keptProspectId}");

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || Matches.Length == 0)
            return BadRequest();
        if (string.IsNullOrEmpty(Decision))
        {
            ModelState.AddModelError(nameof(Decision), "Choose what this Prospect is.");
            ErrorMessage = "Nothing is decided yet. Choose what this Prospect is.";
            return await ShowAsync(cancellationToken);
        }

        if (ReadDecision() is not { } decision)
            return BadRequest();

        ApiCallResult<DuplicateReviewDto> result = await ReadAccessAsync(
            api.DecideAsync(ProspectId, decision, cancellationToken));
        if (result.Value is { } decided)
        {
            StatusMessage = Describe(decided, decision);
            return RedirectToPage("./Worklist");
        }

        switch (result.StatusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                or HttpStatusCode.BadRequest:
                return StaffAccessFilter.Failure(result.StatusCode);
            case HttpStatusCode.Conflict:
                // What they chose may mean something else beside what is there now.
                Decision = null;
                ModelState.Clear();
                ErrorMessage = "Your decision was not saved, because something here changed after you opened it. " +
                    "Check what it says now.";
                break;
            default:
                ErrorMessage = "Saving did not finish. Try again. The Prospect will be decided only once.";
                break;
        }

        return await ShowAsync(cancellationToken);
    }

    /// <summary>Returns null when it is not a value that the page offers.</summary>
    private DuplicateDecisionDto? ReadDecision()
    {
        if (Decision == IsNew)
            return new DuplicateDecisionDto(DuplicateOutcomes.New, Matches);

        string[] parts = Decision!.Split('-');
        int[] ids = [.. parts.Skip(1).Select(part =>
            int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0)];
        return (parts[0], ids) switch
        {
            ("keep", [> 0]) => ForLocation(DuplicateOutcomes.KeptWithRep, ids[0]),
            ("handover", [> 0]) => ForLocation(DuplicateOutcomes.HandedOver, ids[0]),
            ("merge", [> 0, > 0]) =>
                new DuplicateDecisionDto(DuplicateOutcomes.Merged, Matches, ids[0], KeptProspectId: ids[1]),
            _ => null
        };

        DuplicateDecisionDto ForLocation(string outcome, int matchId)
        {
            string start = Own(matchId, null);
            string? owner = Array.Find(Owners, owner => owner.StartsWith(start, StringComparison.Ordinal))?[start.Length..];
            return new DuplicateDecisionDto(outcome, Matches, matchId, string.IsNullOrEmpty(owner) ? null : owner);
        }
    }

    private static string Describe(DuplicateReviewDto decided, DuplicateDecisionDto decision)
    {
        string prospect = $"{decided.Prospect.Name} in {decided.Prospect.Town.Name}";
        return decision.Outcome switch
        {
            DuplicateOutcomes.New when decided.CustomerSince is not null => $"{prospect} stays a customer of its own.",
            DuplicateOutcomes.New => $"{prospect} is new. {decided.RepName} goes on with the Prospect.",
            DuplicateOutcomes.Merged => $"{prospect}: two Prospects are merged into one, with the notes of both.",
            DuplicateOutcomes.HandedOver =>
                $"{prospect} is a customer already, and is now assigned to {decided.RepName}. The Prospect is closed.",
            _ => $"{prospect} is a customer already, and stays as it is. The Prospect is closed."
        };
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<DuplicateReviewDto> result = await ReadAccessAsync(api.GetAsync(ProspectId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Review = result.Value;
        return Page();
    }
}
