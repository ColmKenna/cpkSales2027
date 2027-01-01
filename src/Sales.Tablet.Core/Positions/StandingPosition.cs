using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Positions;

/// <summary>Where a Location is, with what the rep took and took back here since the last Sync.</summary>
/// <param name="Current">Null while nobody has said, or when the rep took back the only one.</param>
/// <param name="Earlier">The one that the rep can go back to. Null when the tablet knows none.</param>
/// <param name="MayHaveEarlier">Whether the server can have an earlier one that the tablet doesn't know.</param>
/// <param name="Taken">What the rep took here that Current is, while the last Sync can't have it. Null otherwise.</param>
/// <param name="Correction">What the rep took back last, while the last Sync can't have that and they took no other since.</param>
public sealed record StandingPosition(
    RepPositionDto? Current,
    RepPositionDto? Earlier,
    bool MayHaveEarlier,
    CapturedPosition? Taken,
    CapturedPositionCorrection? Correction)
{
    internal static StandingPosition Of(
        RepSnapshot snapshot, SnapshotLocation location, PositionBook positions, PositionCorrectionBook corrections)
    {
        CapturedPositionCorrection[] takenBack =
        [
            .. corrections.All.Where(item => item.LocationId == location.Match.Id && item.IsAheadOf(snapshot))
        ];
        CapturedPosition? taken = positions.All.FirstOrDefault(item =>
            item.LocationId == location.Match.Id && item.IsAheadOf(snapshot) && !IsTakenBack(item.ServerId));
        RepPositionDto?[] all = [taken?.ToPosition(), location.Position, .. location.EarlierPositions ?? []];
        RepPositionDto[] known = [.. all.OfType<RepPositionDto>().Where(position => !IsTakenBack(position.Id))];
        return new StandingPosition(
            known.FirstOrDefault(),
            known.ElementAtOrDefault(1),
            known.Length == 1 && location is { Position: not null, EarlierPositions: not { Length: 0 } },
            taken,
            takenBack.FirstOrDefault(item => !(taken?.SavedAt > item.SavedAt)));

        bool IsTakenBack(int? id) => Array.Exists(takenBack, item => item.TakenBack.Id == id);
    }
}
