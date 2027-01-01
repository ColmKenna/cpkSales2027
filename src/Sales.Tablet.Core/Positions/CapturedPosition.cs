using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Positions;

/// <summary>Where this tablet was when the rep said that they were at a Location.</summary>
public sealed class CapturedPosition : LocationWork
{
    public required ReadPositionDto Reading { get; init; }

    [JsonIgnore] public override string Title => "GPS position";
    [JsonIgnore] public override string Kind => "Position";
    [JsonIgnore] public override string Page => $"positions/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/locations/{LocationId}#position";

    /// <summary>There is nothing to correct. The rep takes another one instead.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    internal override (string Path, JsonContent Content) ToRequest() => (
        $"locations/{LocationId}/positions",
        JsonContent.Create(
            new PositionUpload(
                Id, Reading.Latitude, Reading.Longitude, Reading.AccuracyMetres, new Capture(SnapshotId, SavedAt!.Value)),
            TabletJson.Default.PositionUpload));

    /// <summary>The same as the server gives it. Its id is zero until the server has it.</summary>
    internal RepPositionDto ToPosition() => new(
        ServerId ?? 0, Reading.Latitude, Reading.Longitude, Reading.AccuracyMetres, null, SavedAt ?? StartedAt);
}

/// <summary>A position as the server takes it.</summary>
internal sealed record PositionUpload(
    Guid SubmissionId, double Latitude, double Longitude, double AccuracyMetres, Capture Captured);

/// <summary>The positions that the signed-in rep took with this tablet.</summary>
public sealed class PositionBook(WorkFiles<CapturedPosition> files, TimeProvider timeProvider)
    : WorkBook<CapturedPosition>("Position", files, timeProvider)
{
    /// <summary>Saves where a Location is. It takes the place of one there that can't have been sent yet.</summary>
    public async Task<bool> TakeAsync(RepSnapshot snapshot, SnapshotLocation location, ReadPositionDto reading)
    {
        CapturedPosition taken = Begin(new CapturedPosition
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = location.Match.Id,
            Location = location.Match.Name,
            Place = LocationWork.PlaceOf(location),
            StartedAt = Now,
            Reading = reading
        });
        if (!await FinishAsync(taken))
        {
            // There is nothing on the page to change and save again, so it must not look as if it were kept.
            await DiscardAsync(taken);
            return false;
        }

        foreach (CapturedPosition earlier in All.Where(item =>
                     item != taken && item.LocationId == taken.LocationId && item.CanDelete).ToArray())
            await DiscardAsync(earlier);
        return true;
    }

    protected override DateTimeOffset SavedAtOf(CapturedPosition item, DateTimeOffset now) => now;
}
