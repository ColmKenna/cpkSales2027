using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Attaches a rep to locations as a specialist: choose the rep, enter one or more groups of conditions, check what
///     they cover and confirm. Nothing changes before that.
/// </summary>
public sealed class AttachSpecialistModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>Conditions that a location must all match, as entered.</summary>
    public sealed class ScopeGroupInput
    {
        public string? Customer { get; set; }

        /// <summary>A region or a county, such as "County-5".</summary>
        public string? Area { get; set; }

        public string? Town { get; set; }
        public int? BrandId { get; set; }
        public List<int> ProfileIds { get; set; } = [];
    }

    [BindProperty] public string? RepId { get; set; }

    [BindProperty] public List<ScopeGroupInput> Groups { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public SpecialistFormDto Form { get; private set; } = null!;

    /// <summary>What to confirm, or null while there is nothing to.</summary>
    public ScopePreviewDto? Preview { get; private set; }

    /// <summary>Whether to say what is wrong. A page on which the manager is still entering the scope does not.</summary>
    public bool IsReviewed { get; private set; }

    public bool CanAdd => Groups.Count < SpecialistLimits.MaxGroups;

    public string? RepProblem => !IsReviewed || Form.Rep is not null ? null
        : string.IsNullOrEmpty(RepId) ? "Choose a rep."
        : "This person is no longer a rep. Choose someone else.";

    public string? FindProblem(int group, string field) => IsReviewed
        ? Array.Find(Form.Problems, problem => problem.Group == group && problem.Field == field)?.Message
        : null;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Groups = [new ScopeGroupInput()];
        return ShowAsync(cancellationToken);
    }

    public Task<IActionResult> OnPostAddAsync(CancellationToken cancellationToken)
    {
        if (CanAdd)
            Groups.Add(new ScopeGroupInput());
        return ShowAsync(cancellationToken);
    }

    /// <param name="index">The group's place in the list, from 0.</param>
    public Task<IActionResult> OnPostRemoveAsync(int index, CancellationToken cancellationToken)
    {
        if (Groups.Count > 1 && index >= 0 && index < Groups.Count)
            Groups.RemoveAt(index);
        return ShowAsync(cancellationToken);
    }

    /// <summary>Asks to confirm what was entered.</summary>
    public async Task<IActionResult> OnPostPreviewAsync(CancellationToken cancellationToken)
    {
        IsReviewed = true;
        IActionResult page = await ShowAsync(cancellationToken);
        Preview = Form?.Preview;
        return page;
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || string.IsNullOrEmpty(RepId) || ReadGroups() is not { Count: > 0 } groups)
            return BadRequest();

        ApiCallResult<SavedSpecialistDto> result = await ReadAccessAsync(
            api.AttachSpecialistAsync(RepId, groups, cancellationToken));

        // Something that was chosen is gone since the preview. Reviewing it again says what.
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await OnPostPreviewAsync(cancellationToken);
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The Specialist is attached. The Primary Reps have not changed.";
        return RedirectToPage("./SpecialistDetails", new { id = saved.Id });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || ReadGroups() is not { } groups)
            return BadRequest();

        ApiCallResult<SpecialistFormDto> result = await ReadAccessAsync(
            api.PreviewSpecialistAsync(RepId, groups, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Form = result.Value;
        return Page();
    }

    /// <summary>Returns null when the form could not have sent this.</summary>
    private List<EnteredGroupDto>? ReadGroups()
    {
        if (Groups.Count is 0 or > SpecialistLimits.MaxGroups)
            return null;

        List<EnteredGroupDto> groups = [];
        foreach (ScopeGroupInput group in Groups)
        {
            PlaceKeyDto? area = string.IsNullOrEmpty(group.Area) ? null : PlaceKeyDto.Parse(group.Area);
            if (!string.IsNullOrEmpty(group.Area) && area is not { Level: "Region" or "County" })
                return null;
            groups.Add(new EnteredGroupDto(group.Customer, area, group.Town, group.BrandId, group.ProfileIds));
        }

        return groups;
    }
}
