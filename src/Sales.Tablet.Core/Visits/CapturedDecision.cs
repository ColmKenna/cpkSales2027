using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>What the rep decided with this tablet about a visit that nobody made in time.</summary>
public sealed class CapturedDecision : LocationWork
{
    /// <summary>The visit's id on the server.</summary>
    public required int VisitId { get; init; }

    /// <summary>Its last day.</summary>
    public required DateOnly EndsOn { get; init; }

    /// <summary>The campaign that the visit is for, or null.</summary>
    public required int? CampaignId { get; init; }

    /// <summary>The single one-off that the visit is, or null.</summary>
    public required int? OneOffId { get; init; }

    /// <summary>Whether nobody will make the visit. Otherwise it stays overdue.</summary>
    public required bool IsMissed { get; init; }

    /// <summary>Why it was missed, or null.</summary>
    public required string? Reason { get; init; }

    [JsonIgnore]
    public override string Title =>
        $"{(IsMissed ? "Missed" : "Kept overdue")}: visit due by {VisitDueDto.Format(EndsOn)}";

    [JsonIgnore] public override string About => new VisitStopDto(LocationId, OneOffId).Describe(Location);
    [JsonIgnore] public override string Kind => "Visit decision";
    [JsonIgnore] public override string Page => $"visit-decisions/{Id}";
    [JsonIgnore] internal override string WebsitePage => "rep/cycle-end";
    [JsonIgnore] internal override object Queue => CapturedClosure.PlanQueueOf(LocationId);

    /// <summary>The rep decides otherwise in the digest instead.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    /// <summary>The decision as the server and the digest name it.</summary>
    [JsonIgnore] internal string Decision => IsMissed ? "Missed" : "KeepOverdue";

    /// <summary>
    ///     Whether the tablet has to show it over what the snapshot says: until it was sent, and then until there is a
    ///     snapshot that can have it. What the server did not take over never counts again.
    /// </summary>
    internal bool CountsOver(RepSnapshot snapshot) => State switch
    {
        WorkState.Ready => true,
        WorkState.Sent => SentDuring == snapshot.Id && Changes.Length == 0,
        _ => false
    };

    internal override (string Path, JsonContent Content) ToRequest() => (
        $"cycle-end/visits/{VisitId}/captured-decisions",
        JsonContent.Create(
            new DecisionUpload(new Capture(SnapshotId, SavedAt!.Value), Decision, Reason),
            TabletJson.Default.DecisionUpload));
}

/// <summary>A decision as the server takes it.</summary>
internal sealed record DecisionUpload(Capture Captured, string Decision, string? Reason);
