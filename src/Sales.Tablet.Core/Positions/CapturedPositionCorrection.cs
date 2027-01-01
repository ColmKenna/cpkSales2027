using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Positions;

/// <summary>That the position of a Location was wrong, so that the one before it counts again.</summary>
public sealed class CapturedPositionCorrection : LocationWork
{
    /// <summary>The wrong one, which the server has.</summary>
    public required RepPositionDto TakenBack { get; init; }

    /// <summary>The one that counts again, or null when there was none.</summary>
    public RepPositionDto? Earlier { get; init; }

    [JsonIgnore] public override string Title => "Position taken back";
    [JsonIgnore] public override string Kind => "Position correction";
    [JsonIgnore] public override string Page => $"position-corrections/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/locations/{LocationId}#position";

    /// <summary>There is nothing to correct. The rep deletes it to keep the position.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    internal override (string Path, JsonContent Content) ToRequest() => (
        $"locations/{LocationId}/positions/{TakenBack.Id}/captured-reverts",
        JsonContent.Create(
            new PositionCorrectionUpload(new Capture(SnapshotId, SavedAt!.Value)),
            TabletJson.Default.PositionCorrectionUpload));
}

/// <summary>A position that was taken back, as the server takes it.</summary>
internal sealed record PositionCorrectionUpload(Capture Captured);

/// <summary>The positions that the signed-in rep took back on this tablet.</summary>
public sealed class PositionCorrectionBook(WorkFiles<CapturedPositionCorrection> files, TimeProvider timeProvider)
    : WorkBook<CapturedPositionCorrection>("Position correction", files, timeProvider)
{
    /// <summary>Takes a position back that the server has. Doing it again changes nothing. Returns whether it is saved.</summary>
    public async Task<bool> SaveAsync(
        RepSnapshot snapshot, SnapshotLocation location, RepPositionDto takenBack, RepPositionDto? earlier)
    {
        if (All.Any(item => item.TakenBack.Id == takenBack.Id))
            return true;

        CapturedPositionCorrection correction = Begin(new CapturedPositionCorrection
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = location.Match.Id,
            Location = location.Match.Name,
            Place = LocationWork.PlaceOf(location),
            StartedAt = Now,
            TakenBack = takenBack,
            Earlier = earlier
        });
        if (await FinishAsync(correction))
            return true;

        // The card still shows the position, so this must not look as if it were kept.
        await DiscardAsync(correction);
        return false;
    }

    protected override DateTimeOffset SavedAtOf(CapturedPositionCorrection item, DateTimeOffset now) => now;
}
