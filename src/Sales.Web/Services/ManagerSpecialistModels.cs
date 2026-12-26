namespace Sales.Web.Services;

/// <param name="Within">What a county or town is in. Null for a region.</param>
public sealed record ScopeAreaDto(string Level, int Id, string Name, string? Within)
{
    public string FullName => Within is null ? Name : $"{Name}, {Within}";
}

/// <summary>Conditions that a location must all match. Any of them can be missing, but not all.</summary>
public sealed record ScopeGroupDto(
    CustomerDto? Customer, ScopeAreaDto? Area, FilterChoiceDto? Brand, FilterChoiceDto[] Profiles)
{
    /// <summary>Such as "Profile: Large pharmacy AND Area: Wicklow (County)".</summary>
    public string Text => string.Join(" AND ", Conditions);

    internal string[] Conditions =>
    [
        .. Brand is null ? Array.Empty<string>() : [$"Brand: {Brand.Name}"],
        .. Customer is null ? Array.Empty<string>() : [$"Customer: {Customer.Name}"],
        .. Profiles.Select(profile => $"Profile: {profile.Name}"),
        .. Area is null ? Array.Empty<string>() : [$"Area: {Area.Name} ({Area.Level})"]
    ];

    /// <summary>Describes a whole scope, of which a location has to match one group.</summary>
    public static string Describe(IReadOnlyList<ScopeGroupDto> groups) => groups.Count == 1
        ? groups[0].Text
        : string.Join(" OR ", groups.Select(group => group.Conditions.Length == 1 ? group.Text : $"({group.Text})"));
}

/// <summary>A group as the manager entered it. Area is a region or a county.</summary>
public sealed record EnteredGroupDto(
    string? Customer, PlaceKeyDto? Area, string? Town, int? BrandId, IReadOnlyList<int> ProfileIds);

/// <param name="Areas">The regions, each followed by its counties.</param>
public sealed record ScopeChoicesDto(ScopeAreaDto[] Areas, FilterChoiceDto[] Brands, FilterChoiceDto[] Profiles);

/// <param name="Field">The property of <see cref="EnteredGroupDto" /> that is wrong.</param>
public sealed record ScopeProblemDto(int Group, string Field, string Message);

/// <param name="Locations">How many locations match now.</param>
/// <param name="Products">How many products the brands have that the rep may see now.</param>
public sealed record ScopePreviewDto(ScopeGroupDto[] Groups, int Locations, int Products);

/// <param name="Rep">Null until a current rep is chosen.</param>
/// <param name="Preview">Null until there is a rep and the groups have no problems.</param>
public sealed record SpecialistFormDto(
    RepDto[] Reps, ScopeChoicesDto Choices, RepDto? Rep, ScopeProblemDto[] Problems, ScopePreviewDto? Preview);
public sealed record SavedSpecialistDto(int Id);

/// <param name="At">When the rep was attached, in Irish time.</param>
/// <param name="EndedAt">When that ended, or null while it is current.</param>
public sealed record SpecialistSummaryDto(
    int Id, string RepName, ScopeGroupDto[] Groups, DateTimeOffset At, DateTimeOffset? EndedAt)
{
    public string ScopeText => ScopeGroupDto.Describe(Groups);
}

/// <param name="Matching">How many locations it matches now.</param>
/// <param name="Locations">The first of them.</param>
public sealed record SpecialistDetailsDto(SpecialistSummaryDto Assignment, int Matching, BatchLocationDto[] Locations);
