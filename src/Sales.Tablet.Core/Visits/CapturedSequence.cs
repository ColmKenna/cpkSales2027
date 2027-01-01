using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>A stop that the rep put in sequence.</summary>
/// <param name="OneOffId">The single one-off there, or null for the Location's other visits.</param>
/// <param name="Name">Such as "Murphy's Pharmacy (one-off visit)".</param>
public sealed record SequencedStop(int LocationId, int? OneOffId, string Name, string Town)
{
    [JsonIgnore] public VisitStopDto Stop => new(LocationId, OneOffId);
}

/// <summary>The sequence in which the rep makes the visits of a day, as they chose it with this tablet.</summary>
public sealed class CapturedSequence : CapturedWork
{
    /// <summary>The day, which was today when they chose it.</summary>
    public required DateOnly Day { get; init; }

    /// <summary>All stops of the day, those that were done included.</summary>
    public required SequencedStop[] Stops { get; init; }

    [JsonIgnore] public override string Title => $"Visit sequence for {VisitDueDto.Name(Day)}";
    [JsonIgnore] public override string About => $"{Stops.Length} visits";
    [JsonIgnore] public override string Kind => "Visit sequence";
    [JsonIgnore] public override string Page => $"sequences/{Id}";
    [JsonIgnore] internal override string WebsitePage => "rep/home";

    /// <summary>Of two, the server lets the one that arrives last count.</summary>
    [JsonIgnore] internal override object Queue => Kind;

    /// <summary>The rep moves a visit up or down again instead.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    /// <summary>
    ///     Whether the day has to show it over what the snapshot says: until it was sent, and then until there is a snapshot
    ///     that can have it.
    /// </summary>
    internal bool CountsOver(RepSnapshot snapshot) => State switch
    {
        WorkState.Ready => true,
        WorkState.Sent => SentDuring == snapshot.Id && Changes.Length == 0,
        _ => false
    };

    /// <summary>Finds where the rep put a stop, from 1. Null for one that the day did not have then.</summary>
    internal int? FindPlace(VisitStopDto stop) =>
        Array.FindIndex(Stops, placed => placed.Stop == stop) is >= 0 and var index ? index + 1 : null;

    internal override (string Path, JsonContent Content) ToRequest() => (
        "home/sequence",
        JsonContent.Create(
            new SequenceUpload(new Capture(SnapshotId, SavedAt!.Value), Day, [.. Stops.Select(stop => stop.Stop)]),
            TabletJson.Default.SequenceUpload));
}

/// <summary>A sequence as the server takes it.</summary>
internal sealed record SequenceUpload(Capture Captured, DateOnly Day, VisitStopDto[] Stops);
