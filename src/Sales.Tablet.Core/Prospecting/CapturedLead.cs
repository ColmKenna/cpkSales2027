using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Prospecting;

/// <summary>A Lead that a rep captured on this tablet.</summary>
public sealed class CapturedLead : CapturedWork
{
    /// <summary>What it is and where.</summary>
    public string? Description { get; set; }

    /// <summary>Who or what the tip came from.</summary>
    public string? Source { get; set; }

    /// <summary>The first day on which the rep can follow it up, or null when that is at once.</summary>
    public DateOnly? ActionableFrom { get; set; }

    [JsonIgnore] public override string Title => "Lead";
    [JsonIgnore] public override string Kind => "Lead";
    [JsonIgnore] public override string About => string.IsNullOrWhiteSpace(Description) ? "No description yet" : Description.Trim();
    [JsonIgnore] public override string Page => $"leads/{Id}";
    [JsonIgnore] internal override string WebsitePage => "rep/leads";

    /// <summary>The Lead as the lists show it, once the rep has saved it.</summary>
    internal OpenLead ToOpen() => new(
        Id, Description!.Trim(), Source!.Trim(), ActionableFrom, DateOnly.FromDateTime(SavedAt!.Value.DateTime), null, null);

    /// <summary>What keeps it from being saved, by the field that it is about. The rules are the website's.</summary>
    /// <param name="day">The day on which the rep first saved it, which is today when they never did.</param>
    public Dictionary<string, string> FindProblems(DateOnly day)
    {
        Dictionary<string, string> problems = [];
        if (string.IsNullOrWhiteSpace(Description))
            problems[nameof(Description)] = "Say what it is and where.";
        else if (Description.Trim().Length > LeadRules.MaxTextLength)
            problems[nameof(Description)] = $"Use at most {LeadRules.MaxTextLength} characters.";
        if (string.IsNullOrWhiteSpace(Source))
            problems[nameof(Source)] = "Say where the Lead came from.";
        else if (Source.Trim().Length > LeadRules.MaxTextLength)
            problems[nameof(Source)] = $"Use at most {LeadRules.MaxTextLength} characters.";
        if (ActionableFrom is { } from && LeadRules.FindActionableFromProblem(from, day) is { } problem)
            problems[nameof(ActionableFrom)] = problem;
        return problems;
    }

    internal override (string Path, JsonContent Content) ToRequest() => ("leads", JsonContent.Create(
        new LeadUpload(Id, Description!, Source!, ActionableFrom, new Capture(SnapshotId, SavedAt!.Value)),
        TabletJson.Default.LeadUpload));
}

/// <summary>A Lead as the server takes it.</summary>
internal sealed record LeadUpload(
    Guid SubmissionId, string Description, string Source, DateOnly? ActionableFrom, Capture Captured);

/// <summary>The Leads that the signed-in rep captured on this tablet.</summary>
public sealed class LeadBook(WorkFiles<CapturedLead> files, TimeProvider timeProvider)
    : WorkBook<CapturedLead>("Lead", files, timeProvider)
{
    /// <summary>
    ///     The Leads that the rep can work, newest first: those in the snapshot, and those that they saved here since. One
    ///     that they are changing is not there until they save it again.
    /// </summary>
    public IEnumerable<OpenLead> FindOpen(RepSnapshot snapshot)
    {
        CapturedLead[] added =
        [
            .. All.Where(lead => lead.State is WorkState.Ready or WorkState.Refused || lead.SentDuring == snapshot.Id &&
                lead.State == WorkState.Sent)
        ];
        return added.Select(lead => lead.ToOpen())
            .Concat(snapshot.Leads.Where(lead => !Array.Exists(added, own => own.Id == lead.SubmissionId)));
    }

    public CapturedLead Start(RepSnapshot snapshot) => Begin(new CapturedLead
    {
        Id = Guid.NewGuid(), RepId = snapshot.RepId, SnapshotId = snapshot.Id, StartedAt = Now
    });

    /// <summary>The day that a Lead counts from: the one on which the rep first saved it, or today.</summary>
    public DateOnly DayOf(CapturedLead lead) => DateOnly.FromDateTime((lead.SavedAt ?? Now).DateTime);

    /// <summary>A Lead was captured when the rep first saved it. Correcting it doesn't change that.</summary>
    protected override DateTimeOffset SavedAtOf(CapturedLead item, DateTimeOffset now) => item.SavedAt ?? now;
}
