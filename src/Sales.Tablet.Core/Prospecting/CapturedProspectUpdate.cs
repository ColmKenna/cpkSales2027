using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Prospecting;

/// <summary>What a rep added to a Prospect or changed about it with this tablet, after the visit.</summary>
public sealed class CapturedProspectUpdate : CapturedWork
{
    /// <summary>The <see cref="OpenProspect.SubmissionId" /> of the Prospect.</summary>
    public required Guid ProspectId { get; init; }

    public required string Name { get; init; }

    /// <summary>The name of its town.</summary>
    public required string Place { get; init; }

    /// <summary>The details that it had when the rep began.</summary>
    public required ProspectDetailsDto Seen { get; init; }

    public string? Address { get; set; }

    /// <summary>The name of the person to deal with.</summary>
    public string? MainContact { get; set; }

    public int? LocationTypeId { get; set; }

    /// <summary>What the rep thinks of it now: one of <see cref="CapturedProspect.Levels" />, or null when that did not change.</summary>
    public string? Susceptibility { get; set; }

    /// <summary>Why they think so.</summary>
    public string? SusceptibilityNotes { get; set; }

    [JsonIgnore] public override string Title => "Prospect update";
    [JsonIgnore] public override string Kind => "Prospect update";
    [JsonIgnore] public override string About => $"{Name}, {Place}";
    [JsonIgnore] public override string Page => $"prospect-updates/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/prospects/{ServerId}";
    [JsonIgnore] internal override object Queue => ProspectId;
    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    /// <summary>The details after this. What is blank is missing.</summary>
    [JsonIgnore]
    internal ProspectDetailsDto Chosen => new(CustomerDirectory.CleanAddress(Address), Clean(MainContact), LocationTypeId);

    /// <summary>What keeps it from being saved, by the field that it is about. The rules are the website's.</summary>
    /// <param name="types">The Location Types to choose from.</param>
    public Dictionary<string, string> FindProblems(TypeChoiceDto[] types)
    {
        Dictionary<string, string> problems = [];
        ProspectDetailsDto chosen = Chosen;
        CheckLength(nameof(Address), chosen.Address, ProspectRules.MaxAddressLength);
        CheckLength(nameof(MainContact), chosen.MainContact, CustomerDirectory.MaxNameLength);
        if (LocationTypeId is { } id && id != Seen.LocationTypeId && !Array.Exists(types, type => type.Id == id))
            problems[nameof(LocationTypeId)] = "Choose another Location Type.";
        string? why = Clean(SusceptibilityNotes);
        CheckLength(nameof(SusceptibilityNotes), why, ProspectRules.MaxSusceptibilityNotesLength);
        if (Susceptibility is null && why is not null)
            problems[nameof(Susceptibility)] = "Choose High, Medium or Low.";
        else if (Susceptibility is null && chosen == Seen)
            problems[nameof(Chosen)] = "You have not changed anything yet.";
        return problems;

        void CheckLength(string field, string? text, int maxLength)
        {
            if (text?.Length > maxLength)
                problems[field] = $"Use at most {maxLength} characters.";
        }
    }

    /// <summary>Shows a Prospect as it is after this. What the rep did not change stays as it is there.</summary>
    internal OpenProspect ApplyTo(OpenProspect prospect)
    {
        ProspectDetailsDto chosen = Chosen, now = prospect.Details;
        return prospect with
        {
            Details = new ProspectDetailsDto(
                chosen.Address == Seen.Address ? now.Address : chosen.Address,
                chosen.MainContact == Seen.MainContact ? now.MainContact : chosen.MainContact,
                chosen.LocationTypeId == Seen.LocationTypeId ? now.LocationTypeId : chosen.LocationTypeId),
            Ratings = Susceptibility is { } level
                ? [new ProspectRatingDto(level, Clean(SusceptibilityNotes), DateOnly.FromDateTime(SavedAt!.Value.DateTime)), .. prospect.Ratings]
                : prospect.Ratings
        };
    }

    internal override (string Path, JsonContent Content) ToRequest() => ("prospect-updates", JsonContent.Create(
        new ProspectUpdateUpload(
            ProspectId, Seen, Chosen, Susceptibility, Clean(SusceptibilityNotes), new Capture(SnapshotId, SavedAt!.Value)),
        TabletJson.Default.ProspectUpdateUpload));

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>What the rep changed about a Prospect, as the server takes it.</summary>
/// <param name="Seen">The details that the rep started from, so that the server can tell what somebody else changed since.</param>
/// <param name="Susceptibility">Null when the rep did not change it.</param>
internal sealed record ProspectUpdateUpload(
    Guid ProspectSubmissionId,
    ProspectDetailsDto Seen,
    ProspectDetailsDto Chosen,
    string? Susceptibility,
    string? SusceptibilityNotes,
    Capture Captured);

/// <summary>What the signed-in rep changed about Prospects on this tablet.</summary>
public sealed class ProspectUpdateBook(WorkFiles<CapturedProspectUpdate> files, TimeProvider timeProvider)
    : WorkBook<CapturedProspectUpdate>("Prospect update", files, timeProvider)
{
    /// <summary>
    ///     Opens what the rep can still change of what they saved for a Prospect, or begins an empty one. Two at the same
    ///     time would each start from what the other replaces.
    /// </summary>
    public async Task<CapturedProspectUpdate> OpenAsync(RepSnapshot snapshot, OpenProspect prospect)
    {
        if (Of(prospect.SubmissionId).FirstOrDefault(update => update.State == WorkState.InProgress || update.CanEdit)
            is { } unsent)
        {
            await EditAsync(unsent);
            return unsent;
        }

        return Begin(new CapturedProspectUpdate
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            StartedAt = Now,
            ProspectId = prospect.SubmissionId,
            Name = prospect.Name,
            Place = prospect.Town.Name,
            Seen = prospect.Details,
            Address = prospect.Details.Address,
            MainContact = prospect.Details.MainContact,
            LocationTypeId = prospect.Details.LocationTypeId
        });
    }

    /// <summary>Shows a Prospect as it is after what the rep changed here.</summary>
    internal OpenProspect Apply(OpenProspect prospect, RepSnapshot snapshot) =>
        Of(prospect.SubmissionId)
            .Where(update => update.IsAheadOf(snapshot) && update.Changes.Length == 0)
            .OrderBy(update => update.SavedAt)
            .Aggregate(prospect, (shown, update) => update.ApplyTo(shown));

    /// <summary>Shows a Prospect that became a customer as it is after what the rep added here. What it had stays as it is.</summary>
    internal OpenProspect ApplyMissing(OpenProspect customer, RepSnapshot snapshot)
    {
        OpenProspect shown = Apply(customer, snapshot);
        ProspectDetailsDto had = customer.Details, added = shown.Details;
        return shown with
        {
            Details = new ProspectDetailsDto(
                had.Address ?? added.Address, had.MainContact ?? added.MainContact, had.LocationTypeId ?? added.LocationTypeId)
        };
    }

    /// <summary>What the rep changed about one Prospect, latest first.</summary>
    internal IEnumerable<CapturedProspectUpdate> Of(Guid prospectId) => All.Where(update => update.ProspectId == prospectId);

    protected override DateTimeOffset SavedAtOf(CapturedProspectUpdate item, DateTimeOffset now) => now;
}
