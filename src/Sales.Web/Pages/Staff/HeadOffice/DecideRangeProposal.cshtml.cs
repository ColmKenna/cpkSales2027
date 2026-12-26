using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Where Head Office confirms or rejects each Range that a rep proposed to add to a chain or remove from it. Every
///     Range is decided in one go. Afterwards the page shows what was decided.
/// </summary>
public sealed class DecideRangeProposalModel(HeadOfficeRangeClient api) : StaffDataPageModel
{
    internal const string Confirm = "Confirm";
    internal const string Reject = "Reject";

    /// <summary>What the user chose for one Range.</summary>
    public sealed class Choice
    {
        public int RangeId { get; set; }

        /// <summary>Confirm or Reject, or null when neither is chosen yet.</summary>
        public string? Decision { get; set; }

        public string? Reason { get; set; }
    }

    [BindProperty(SupportsGet = true)] public int ProposalId { get; set; }

    /// <summary>In the same order as the changes of the proposal.</summary>
    [BindProperty] public List<Choice> Choices { get; set; } = [];

    /// <summary>Shown on the worklist.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }
    public RangeProposalDetailsDto Proposal { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || Choices.Count == 0 ||
            Choices.Exists(choice => choice.Decision is not (null or Confirm or Reject)))
            return BadRequest();

        for (int i = 0; i < Choices.Count; i++)
        {
            Choice choice = Choices[i];
            choice.Reason = choice.Reason?.Trim();
            if (choice.Decision is null)
                ModelState.AddModelError(DecisionField(i), "Choose Confirm or Reject");
            else if (choice.Decision == Reject && string.IsNullOrEmpty(choice.Reason))
                ModelState.AddModelError(ReasonField(i), "Enter a reason, which the rep will see");
            else if (choice.Decision == Reject && choice.Reason!.Length > CallLimits.MaxRejectionReasonLength)
                ModelState.AddModelError(
                    ReasonField(i), $"Enter up to {CallLimits.MaxRejectionReasonLength} characters");
        }

        if (!ModelState.IsValid)
        {
            ErrorMessage = "Nothing is decided yet. Correct what is marked below.";
            return await ShowAsync(cancellationToken);
        }

        ApiCallResult<RangeProposalDetailsDto> result = await ReadAccessAsync(api.DecideProposalAsync(
            ProposalId,
            [
                .. Choices.Select(choice => new RangeDecisionDto(
                    choice.RangeId, choice.Decision == Confirm, choice.Decision == Reject ? choice.Reason : null))
            ],
            cancellationToken));
        if (result.Value is { } decided)
        {
            StatusMessage =
                $"{decided.StatusText}: the Range Proposal for {decided.Customer.Name}, {decided.Location.FullName}. " +
                $"{decided.RepName} can see the outcome on the Call.";
            return RedirectToPage("./Worklist");
        }

        switch (result.StatusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                or HttpStatusCode.BadRequest:
                return StaffAccessFilter.Failure(result.StatusCode);
            case HttpStatusCode.Conflict:
                ErrorMessage = "Your decision was not saved, because this proposal changed after you opened it. " +
                    "Check what it says now.";
                break;
            default:
                ErrorMessage = "Saving did not finish. Try again. The proposal will be decided only once.";
                break;
        }

        return await ShowAsync(cancellationToken);
    }

    internal static string DecisionField(int index) => Field(index, nameof(Choice.Decision));
    internal static string ReasonField(int index) => Field(index, nameof(Choice.Reason));

    private static string Field(int index, string name) =>
        string.Create(CultureInfo.InvariantCulture, $"{nameof(Choices)}[{index}].{name}");

    /// <summary>Reads the proposal as it is now, and keeps what the user chose for the Ranges that are still on it.</summary>
    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RangeProposalDetailsDto> result = await ReadAccessAsync(
            api.GetProposalAsync(ProposalId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Proposal = result.Value;
        List<Choice> current =
        [
            .. Proposal.Changes.Select(change =>
                Choices.Find(choice => choice.RangeId == change.Range.Id) ?? new Choice { RangeId = change.Range.Id })
        ];
        // The messages belong to positions in the form, which are other Ranges once one is taken off.
        if (!current.Select(choice => choice.RangeId).SequenceEqual(Choices.Select(choice => choice.RangeId)))
            ModelState.Clear();
        Choices = current;
        for (int i = 0; i < Choices.Count; i++)
        {
            if (Choices[i].Decision == Confirm && !Proposal.Changes[i].CanConfirm)
                Choices[i].Decision = null;
        }

        return Page();
    }
}
