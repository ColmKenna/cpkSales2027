using System.Text.Json.Serialization;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Prospecting;

/// <summary>A business that a rep visited and saved on this tablet, and that is not a customer.</summary>
public sealed class CapturedProspect : CapturedWork
{
    internal static readonly string[] Levels = ["High", "Medium", "Low"];

    /// <summary>The <see cref="OpenLead.SubmissionId" /> of the Lead that the rep visited, or null when there was none.</summary>
    public Guid? LeadId { get; init; }

    /// <summary>What that Lead said that it is and where.</summary>
    public string? LeadDescription { get; init; }

    public string? LeadSource { get; init; }

    /// <summary>Such as "New chemist, Main Street Arklow. Mentioned by Murphy's Rathdrum". Null when there was no Lead.</summary>
    [JsonIgnore] public string? LeadText => LeadId is null ? null : $"{LeadDescription}. {LeadSource}";

    public string? Name { get; set; }

    /// <summary>Null until the rep has chosen one.</summary>
    public TownDto? Town { get; set; }

    /// <summary>One of <see cref="Levels" />, or null until the rep has chosen.</summary>
    public string? Susceptibility { get; set; }

    /// <summary>Why they chose it.</summary>
    public string? SusceptibilityNotes { get; set; }

    /// <summary>What it sells.</summary>
    public List<CapturedNote> Sells { get; init; } = [];

    public string? Notes { get; set; }

    /// <summary>Where the tablet was in the shop, or null.</summary>
    public ReadPositionDto? Position { get; set; }

    [JsonIgnore] public override string Title => "Prospect";
    [JsonIgnore] public override string Kind => "Prospect";

    [JsonIgnore]
    public override string About => string.Join(
        ", ", string.IsNullOrWhiteSpace(Name) ? "No name yet" : Name.Trim(), Town?.Name ?? "no town yet");

    [JsonIgnore] public override string Page => $"prospects/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/prospects/{ServerId}";

    /// <summary>It goes after what the rep did with its Lead before they visited it.</summary>
    [JsonIgnore] internal override object Queue => LeadId ?? Id;

    /// <summary>The Prospect as the lists show it, once the rep has saved it.</summary>
    internal OpenProspect ToOpen() => new(
        Id, Name!.Trim(), Town!, DateOnly.FromDateTime(SavedAt!.Value.DateTime), new ProspectDetailsDto(null, null, null),
        [
            new ProspectRatingDto(
                Susceptibility!, string.IsNullOrWhiteSpace(SusceptibilityNotes) ? null : SusceptibilityNotes.Trim(),
                DateOnly.FromDateTime(SavedAt.Value.DateTime))
        ],
        [.. Sells.Select(note => note.Text!.Trim())], string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
        Position is { } read
            ? new ProspectPositionDto(new PositionDto(read.Latitude, read.Longitude), read.AccuracyMetres)
            : null);

    /// <summary>What keeps it from being saved, by the field that it is about. The rules are the website's.</summary>
    public Dictionary<string, string> FindProblems()
    {
        Dictionary<string, string> problems = [];
        if (string.IsNullOrWhiteSpace(Name))
            problems[nameof(Name)] = "Enter a name.";
        CheckLength(nameof(Name), Name, CustomerDirectory.MaxNameLength);
        if (Town is null)
            problems[nameof(Town)] = "Choose a town.";
        if (!Levels.Contains(Susceptibility))
            problems[nameof(Susceptibility)] = "Choose High, Medium or Low.";
        CheckLength(nameof(SusceptibilityNotes), SusceptibilityNotes, ProspectRules.MaxSusceptibilityNotesLength);
        CheckLength(nameof(Notes), Notes, ProspectRules.MaxNotesLength);
        CapturedNote.FindProblems(Sells, problems);
        return problems;

        void CheckLength(string field, string? text, int maxLength)
        {
            if (text?.Trim().Length > maxLength)
                problems[field] = $"Use at most {maxLength} characters.";
        }
    }

    internal override (string Path, JsonContent Content) ToRequest() => ("prospects", JsonContent.Create(
        new ProspectUpload(
            Id, LeadId, Name!, Town!.Id, Susceptibility!, SusceptibilityNotes, [.. Sells.Select(NoteUpload.Of)], Notes,
            Position, new Capture(SnapshotId, SavedAt!.Value)),
        TabletJson.Default.ProspectUpload));
}

/// <summary>A Prospect as the server takes it.</summary>
internal sealed record ProspectUpload(
    Guid SubmissionId,
    Guid? LeadSubmissionId,
    string Name,
    int TownId,
    string Susceptibility,
    string? SusceptibilityNotes,
    NoteUpload[] Sells,
    string? Notes,
    ReadPositionDto? Position,
    Capture Captured);

/// <summary>The Prospects that the signed-in rep saved on this tablet.</summary>
public sealed class ProspectBook(WorkFiles<CapturedProspect> files, TimeProvider timeProvider)
    : WorkBook<CapturedProspect>("Prospect", files, timeProvider)
{
    /// <summary>Begins a Prospect, from a Lead that the rep visits or empty.</summary>
    public CapturedProspect Start(RepSnapshot snapshot, OpenLead? lead = null)
    {
        TownDto[] towns = lead is null ? [] : [.. snapshot.FindTownsEnding(lead.Description).Take(2)];
        return Begin(new CapturedProspect
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            StartedAt = Now,
            LeadId = lead?.SubmissionId,
            LeadDescription = lead?.Description,
            LeadSource = lead?.Source,

            // The notes keep all that the Lead says, because the rep replaces the name with the real one.
            Name = lead?.Description is { Length: > CustomerDirectory.MaxNameLength } description
                ? description[..CustomerDirectory.MaxNameLength].TrimEnd()
                : lead?.Description,
            Notes = lead is null ? null : $"{lead.Description}\n{lead.Source}",
            Town = towns.Length == 1 ? towns[0] : null
        });
    }

    /// <summary>
    ///     The Prospects that the rep can go on with, newest first: those in the snapshot, and those that they saved here
    ///     since.
    /// </summary>
    internal IEnumerable<OpenProspect> FindOpen(RepSnapshot snapshot)
    {
        CapturedProspect[] added = [.. All.Where(prospect => prospect.IsAheadOf(snapshot))];
        return added.Select(prospect => prospect.ToOpen())
            .Concat(snapshot.Prospects.Where(prospect => !Array.Exists(added, own => own.Id == prospect.SubmissionId)));
    }

    /// <summary>The Prospect that a Lead became on this tablet, finished or not, or null.</summary>
    public CapturedProspect? FindFrom(Guid leadId) => All.FirstOrDefault(prospect => prospect.LeadId == leadId);

    /// <summary>The rep was in the shop when they first saved it. Correcting it doesn't change that.</summary>
    protected override DateTimeOffset SavedAtOf(CapturedProspect item, DateTimeOffset now) => item.SavedAt ?? now;
}
