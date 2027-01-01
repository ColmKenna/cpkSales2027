using System.Globalization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Calls;

/// <summary>The Calls that the signed-in rep recorded on this tablet.</summary>
public sealed class CallBook(WorkFiles<CapturedCall> files, TimeProvider timeProvider)
    : WorkBook<CapturedCall>("Call", files, timeProvider)
{
    /// <summary>The visits that the rep made and that a snapshot can't know about yet, earliest first.</summary>
    internal IEnumerable<CapturedCall> FindVisits(RepSnapshot snapshot) =>
        All.Where(call => call.IsVisit && call.IsAheadOf(snapshot)).Reverse();

    /// <summary>Begins a Call at a Location of the snapshot.</summary>
    /// <param name="oneOffId">The one-off visit that it is for, or null while the rep has not said.</param>
    public CapturedCall Start(RepSnapshot snapshot, SnapshotLocation location, int? oneOffId = null) => Begin(new CapturedCall
    {
        Id = Guid.NewGuid(),
        RepId = snapshot.RepId,
        SnapshotId = snapshot.Id,
        LocationId = location.Match.Id,
        ProspectId = LocationWork.ProspectOf(location),
        Location = location.Match.Name,
        Place = LocationWork.PlaceOf(location),
        StartedAt = Now,
        LastCheckedAt = location.LastCheckedAt,
        Campaigns = FindCampaigns(snapshot, location),
        OneOffs = FindOneOffs(snapshot, location),
        VisitFor = oneOffId?.ToString(CultureInfo.InvariantCulture),
        ReviewedRanges = location.Chain?.ReviewedRanges ?? [],
        Stock =
        [
            .. location.Suggested.Select(suggested => (Product: snapshot.FindProduct(suggested.Id), suggested.SourceText))
                .Where(suggested => suggested.Product is not null)
                .Select(suggested => CountedProduct.Of(suggested.Product!, suggested.SourceText))
        ]
    });

    /// <summary>
    ///     Begins a Call that adds to one that was sent. It starts with what nobody checked on that Call or on what this
    ///     tablet has added to it.
    /// </summary>
    public CapturedCall StartFollowUp(RepSnapshot snapshot, SnapshotLocation location, CapturedCall sent)
    {
        // Following up a follow-up adds to the first Call, as on the server.
        int original = sent.FollowUpOf ?? sent.ServerId!.Value;
        if (Array.Find(location.RecentCalls, call => call.FollowUp?.Original.Id == original) is { } recent)
            return StartFollowUp(snapshot, location, recent);

        IEnumerable<IGrouping<Guid, CountedProduct>> products = All
            .Where(call => call.SavedAt is not null && (call.ServerId == original || call.FollowUpOf == original))
            .SelectMany(call => call.Recorded)
            .GroupBy(line => line.ProductId);
        return BeginFollowUp(
            snapshot, location, original, sent.FollowUpText ?? $"{sent.Title} on {WorkText.Format(sent.SavedAt!.Value)}",
            products.Where(lines => lines.All(line => line.IsBlank)).Select(lines => lines.Key));
    }

    /// <summary>
    ///     Begins a Call that adds to one that the server had at the last Sync, whoever recorded it. It starts with what nobody
    ///     had checked by then, without what this tablet has counted since.
    /// </summary>
    /// <param name="call">One that says what a follow-up starts from.</param>
    public CapturedCall StartFollowUp(RepSnapshot snapshot, SnapshotLocation location, SnapshotCall call)
    {
        (LinkedCallDto original, Guid[] notChecked) = call.FollowUp!;
        IEnumerable<Guid> counted = All.Where(own => own.SavedAt is not null && own.FollowUpOf == original.Id)
            .SelectMany(own => own.Recorded)
            .Where(line => !line.IsBlank)
            .Select(line => line.ProductId);
        return BeginFollowUp(snapshot, location, original.Id, WorkText.Describe(original), notChecked.Except(counted));
    }

    /// <param name="original">The Call on the server that it adds to.</param>
    private CapturedCall BeginFollowUp(
        RepSnapshot snapshot, SnapshotLocation location, int original, string text, IEnumerable<Guid> notChecked) =>
        Begin(new CapturedCall
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = location.Match.Id,
            ProspectId = LocationWork.ProspectOf(location),
            Location = location.Match.Name,
            Place = LocationWork.PlaceOf(location),
            StartedAt = Now,
            FollowUpOf = original,
            FollowUpText = text,
            LastCheckedAt = location.LastCheckedAt,
            Campaigns = FindCampaigns(snapshot, location),
            OneOffs = FindOneOffs(snapshot, location),
            ReviewedRanges = location.Chain?.ReviewedRanges ?? [],
            Stock =
            [
                .. notChecked.Select(snapshot.FindProduct)
                    .OfType<SnapshotProduct>()
                    .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(CallLimits.MaxProducts)
                    .Select(product => CountedProduct.Of(product, "Not checked"))
            ]
        });

    /// <summary>The campaigns that a new Call can have an outcome for: those whose visit the rep has not made here.</summary>
    private CallCampaignDto[] FindCampaigns(RepSnapshot snapshot, SnapshotLocation location) =>
    [
        .. location.Campaigns.Where(item => !FindVisits(snapshot)
            .Any(call => call.Completes(location.Match.Id, null, item.Campaign, null)))
    ];

    /// <summary>The single one-off visits that a new Call can be for: those that the rep has not made here.</summary>
    private CallOneOffDto[] FindOneOffs(RepSnapshot snapshot, SnapshotLocation location) =>
    [
        .. location.OneOffs.Where(item => !FindVisits(snapshot)
            .Any(call => call.Completes(location.Match.Id, null, null, item.OneOff)))
    ];

    /// <summary>A Call was when the rep first saved it. Correcting it doesn't change that.</summary>
    protected override DateTimeOffset SavedAtOf(CapturedCall item, DateTimeOffset now) => item.SavedAt ?? now;
}
