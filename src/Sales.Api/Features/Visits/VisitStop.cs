namespace Sales.Api.Features.Visits;

/// <summary>
///     One visit that a rep plans and makes. The recurring visits of a location and those of its campaigns are one stop,
///     because one Call can complete them all. A one-off without a campaign is a stop of its own at the location, because
///     its Call completes nothing else.
/// </summary>
/// <param name="OneOffId">The one-off, or null for the location's usual stop.</param>
public readonly record struct VisitStop(int LocationId, int? OneOffId = null);
