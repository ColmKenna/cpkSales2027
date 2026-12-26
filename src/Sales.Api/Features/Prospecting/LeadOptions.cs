using System.ComponentModel.DataAnnotations;

namespace Sales.Api.Features.Prospecting;

/// <summary>When leads need attention, from the <c>Leads</c> section of the configuration.</summary>
internal sealed class LeadOptions
{
    public const string SectionName = "Leads";

    /// <summary>The Stale Period: how many weeks without activity make an active lead stale.</summary>
    [Range(1, 520)]
    public int StaleAfterWeeks { get; set; } = 8;
}
