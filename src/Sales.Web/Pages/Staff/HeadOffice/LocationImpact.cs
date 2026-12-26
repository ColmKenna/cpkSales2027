using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>What the partial that asks before a default changes says about the Locations.</summary>
/// <param name="HasChanged">Whether the reader confirmed other numbers, which somebody else's change made wrong.</param>
public sealed record LocationImpact(string ProfileName, LocationProfileImpactDto Impact, bool HasChanged)
{
    /// <summary>Why the Locations that are not affected keep their default.</summary>
    public string WhyKept { get; init; } = "because another Location Profile asks for at least as much";

    public string HeadingText => Impact.Affected == 0
        ? "No Location is affected"
        : $"{LocationProfileDto.DescribeLocations(Impact.Affected)} {(Impact.Affected == 1 ? "is" : "are")} affected";

    public string DetailText
    {
        get
        {
            if (Impact.Locations == 0)
                return $"No Location has {ProfileName}.";

            int kept = Impact.Locations - Impact.Affected;
            string holders = $"{LocationProfileDto.DescribeLocations(Impact.Locations)} " +
                $"{(Impact.Locations == 1 ? "has" : "have")} {ProfileName}. ";
            if (kept == 0)
                return holders + "The change applies as soon as you save.";

            string keeps = kept == 1 ? "keeps its current default" : "keep their current defaults";
            string who = Impact.Affected > 0 ? $"The other {kept}" : kept == 1 ? "It" : "They";
            return holders + $"{who} {keeps}, {WhyKept}.";
        }
    }
}
