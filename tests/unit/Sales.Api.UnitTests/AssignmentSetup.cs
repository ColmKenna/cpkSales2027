using Sales.Api.Auth;

namespace Sales.Api.Features.Coverage;

/// <summary>Assign the exact moves previewed for this rep, as a manager confirming the preview would.</summary>
internal static class AssignmentSetup
{
    internal static async Task AssignFromPreviewAsync(this CoverageStore store, PlaceKey place, StaffMember rep)
    {
        AssignmentImpact? impact = await store.PreviewAsync(place, rep.Id);
        Assert.NotNull(impact);
        Assert.Equal(AssignStatus.Assigned, await store.AssignAsync(
            place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }
}
