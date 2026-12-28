using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sales.Tablet.Core.Day;

/// <summary>A rep's day as it was when they last synced.</summary>
/// <param name="TakenAt">In the reps' local time.</param>
/// <param name="Upcoming">Their visits that are overdue or due soon, first deadline first.</param>
/// <param name="Covering">The visits that they cover for others, first deadline first.</param>
/// <param name="Left">The visits that they have to finish at locations that went to others, first deadline first.</param>
/// <param name="Locations">Every location where they can work, by name.</param>
public sealed record RepSnapshot(
    Guid Id,
    DateTimeOffset TakenAt,
    string RepId,
    string RepName,
    RepDayDto Today,
    UpcomingVisitDto[] Upcoming,
    CoveredVisitDto[] Covering,
    LeftVisitDto[] Left,
    SnapshotLocation[] Locations)
{
    /// <summary>
    ///     Finds the locations whose name, town and customer together contain every word of the search, as the website does.
    /// </summary>
    public IEnumerable<SnapshotLocation> Search(string? search)
    {
        string[] words = [.. SearchWords.Split(search)];
        return Locations.Where(location => words.All(location.SearchText.Contains));
    }
}

/// <param name="VisitsDue">The visits that it was waiting for, first deadline first.</param>
public sealed record SnapshotLocation(
    RepLocationMatchDto Match, TownDto Town, RepMainContactDto? MainContact, VisitDueDto[] VisitsDue)
{
    /// <summary>The line break keeps a word from matching the end of one name and the start of the next.</summary>
    internal string SearchText => field ??= $"{Match.Name}\n{Match.Town}\n{Match.Customer}".ToUpperInvariant();
}

/// <summary>Reads and writes JSON without reflection, which the published app does not have.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(RepSnapshot))]
[JsonSerializable(typeof(TabletSession))]
internal sealed partial class TabletJson : JsonSerializerContext;
