using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Directory;

/// <summary>A profile with its visit defaults, and how many products and locations it says something about.</summary>
internal sealed record LocationProfileSummary(
    int Id, string Name, int? VisitEveryWeeks, int? VisitMinutes, int ThresholdCount, int LocationCount);

/// <summary>A product's threshold on a profile. Unit is the one it was set in. Both are null when there is none.</summary>
internal sealed record ProductThreshold(CatalogItemSummary Product, decimal? Threshold, UnitOfMeasure? Unit);

/// <summary>A profile with one page of its thresholds. Next is the SKU of the last product shown.</summary>
internal sealed record LocationProfileDetails(
    LocationProfileSummary Profile, IReadOnlyList<ProductThreshold> Thresholds, string? Next);

internal sealed record LocationProfileThresholdDetails(LocationProfileSummary Profile, ProductThreshold Threshold);

/// <summary>What changing a default does.</summary>
/// <param name="Locations">How many locations have the profile.</param>
/// <param name="Affected">
///     How many of those end up with another default. The others keep theirs, because another of their profiles is at
///     least as demanding or because their visits or this threshold are set for the location itself.
/// </param>
internal sealed record LocationProfileImpact(int Locations, int Affected);

internal enum ChangeLocationProfileStatus
{
    Saved,
    NotFound,
    DuplicateName,
    UnitChanged,
    ImpactChanged
}

/// <summary>
///     Lists, adds and renames Location Profiles, and changes their defaults. A name is unique, ignoring case. A default
///     is changed only when that affects the locations that the caller expects, so nobody is affected unseen.
/// </summary>
internal sealed class LocationProfileStore(OrderingDbContext db)
{
    // Read in full, not in pages: there are only as many as there are kinds of shop.
    public async Task<IReadOnlyList<LocationProfileSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        await Summaries(db.LocationProfiles.AsNoTracking().OrderBy(profile => profile.NormalizedName))
            .ToListAsync(cancellationToken);

    /// <summary>Returns null when another profile already has the name.</summary>
    public async Task<LocationProfileSummary?> AddAsync(string name, CancellationToken cancellationToken = default)
    {
        var profile = new LocationProfile { Name = name, NormalizedName = NameRules.Normalize(name) };
        bool added = await db.TryInsertAsync(
            profile,
            () => db.LocationProfiles.AnyAsync(p => p.NormalizedName == profile.NormalizedName, cancellationToken),
            cancellationToken);
        return added ? new LocationProfileSummary(profile.Id, name, null, null, 0, 0) : null;
    }

    public async Task<ChangeLocationProfileStatus> RenameAsync(
        int profileId, string name, CancellationToken cancellationToken = default)
    {
        if (await FindTrackedAsync(profileId, cancellationToken) is not { } profile)
            return ChangeLocationProfileStatus.NotFound;

        string normalizedName = NameRules.Normalize(name);
        profile.Name = name;
        profile.NormalizedName = normalizedName;
        bool renamed = await db.TrySaveAsync(
            () => db.LocationProfiles.AnyAsync(
                p => p.Id != profileId && p.NormalizedName == normalizedName, cancellationToken),
            cancellationToken);
        return renamed ? ChangeLocationProfileStatus.Saved : ChangeLocationProfileStatus.DuplicateName;
    }

    /// <summary>Returns null when there is no such profile.</summary>
    public async Task<LocationProfileDetails?> FindAsync(
        int profileId, string? afterSku, CancellationToken cancellationToken = default)
    {
        if (await SummarizeAsync(profileId, cancellationToken) is not { } profile)
            return null;

        IQueryable<LocationProfileThreshold> thresholds = db.LocationProfileThresholds.AsNoTracking()
            .Where(threshold => threshold.ProfileId == profileId);
        if (!string.IsNullOrEmpty(afterSku))
            thresholds = thresholds.Where(threshold => string.Compare(threshold.Product.Sku, afterSku) > 0);

        const int limit = CursorPagination.DefaultPageLimit;
        List<ProductThreshold> rows = await thresholds
            .OrderBy(threshold => threshold.Product.Sku)
            .Take(limit + 1)
            .Select(threshold => new ProductThreshold(
                new CatalogItemSummary(
                    threshold.ProductId,
                    threshold.Product.Sku,
                    threshold.Product.Name,
                    threshold.Product.UnitPrice,
                    new ProductMeasure(
                        threshold.Product.Unit, threshold.Product.MinimumQuantity, threshold.Product.QuantityStep)),
                threshold.Threshold,
                threshold.Unit))
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(rows, limit) ? rows[^1].Product.Sku : null;
        return new LocationProfileDetails(profile, rows, next);
    }

    /// <summary>Returns null when there is no such profile or product.</summary>
    public async Task<LocationProfileThresholdDetails?> FindThresholdAsync(
        int profileId, Guid productId, CancellationToken cancellationToken = default)
    {
        if (await SummarizeAsync(profileId, cancellationToken) is not { } profile)
            return null;

        CatalogItemSummary? product = await db.CatalogItems.AsNoTracking()
            .Where(item => item.Id == productId)
            .Select(item => new CatalogItemSummary(
                item.Id, item.Sku, item.Name, item.UnitPrice,
                new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .SingleOrDefaultAsync(cancellationToken);
        if (product is null)
            return null;

        LocationProfileThreshold? saved = await db.LocationProfileThresholds.AsNoTracking()
            .SingleOrDefaultAsync(t => t.ProfileId == profileId && t.ProductId == productId, cancellationToken);
        return new LocationProfileThresholdDetails(
            profile, new ProductThreshold(product, saved?.Threshold, saved?.Unit));
    }

    /// <summary>Returns null when there is no such profile.</summary>
    public async Task<LocationProfileImpact?> PreviewVisitsAsync(
        int profileId, int? everyWeeks, int? minutes, CancellationToken cancellationToken = default) =>
        await FindTrackedAsync(profileId, cancellationToken) is { } profile
            ? await MeasureVisitsAsync(profile, everyWeeks, minutes, cancellationToken)
            : null;

    /// <summary>Changes both visit defaults. A null takes the default away. Saving what is there already always works.</summary>
    public Task<ChangeLocationProfileStatus> SetVisitsAsync(
        int profileId,
        int? everyWeeks,
        int? minutes,
        LocationProfileImpact expected,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await FindTrackedAsync(profileId, cancellation) is not { } profile)
                return ChangeLocationProfileStatus.NotFound;
            if (profile.VisitEveryWeeks == everyWeeks && profile.VisitMinutes == minutes)
                return ChangeLocationProfileStatus.Saved;
            if (await MeasureVisitsAsync(profile, everyWeeks, minutes, cancellation) != expected)
                return ChangeLocationProfileStatus.ImpactChanged;

            profile.VisitEveryWeeks = everyWeeks;
            profile.VisitMinutes = minutes;
            await db.SaveChangesAsync(cancellation);
            return ChangeLocationProfileStatus.Saved;
        }, cancellationToken);

    /// <summary>Returns null when there is no such profile or product.</summary>
    /// <param name="threshold">In the unit that the product has now, or null to take the threshold away.</param>
    public async Task<LocationProfileImpact?> PreviewThresholdAsync(
        int profileId, Guid productId, decimal? threshold, CancellationToken cancellationToken = default)
    {
        if (await FindTrackedAsync(profileId, cancellationToken) is null ||
            await FindUnitAsync(productId, cancellationToken) is not { } unit)
            return null;

        LocationProfileThreshold? saved = await FindTrackedThresholdAsync(profileId, productId, cancellationToken);
        return await MeasureThresholdAsync(profileId, productId, unit, saved, threshold, cancellationToken);
    }

    /// <summary>
    ///     Sets a product's threshold, or takes it away when it is null. Saving what is there already always works.
    /// </summary>
    /// <param name="unit">The unit that the threshold is in, which must be the one that the product has.</param>
    public Task<ChangeLocationProfileStatus> SetThresholdAsync(
        int profileId,
        Guid productId,
        decimal? threshold,
        UnitOfMeasure unit,
        LocationProfileImpact expected,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await FindTrackedAsync(profileId, cancellation) is null ||
                await FindUnitAsync(productId, cancellation) is not { } currentUnit)
                return ChangeLocationProfileStatus.NotFound;
            if (threshold is not null && unit != currentUnit)
                return ChangeLocationProfileStatus.UnitChanged;

            LocationProfileThreshold? saved = await FindTrackedThresholdAsync(profileId, productId, cancellation);
            if (saved?.Threshold == threshold && (saved is null || saved.Unit == currentUnit))
                return ChangeLocationProfileStatus.Saved;
            if (await MeasureThresholdAsync(profileId, productId, currentUnit, saved, threshold, cancellation) != expected)
                return ChangeLocationProfileStatus.ImpactChanged;

            if (threshold is not { } level)
            {
                db.LocationProfileThresholds.Remove(saved!);
            }
            else
            {
                if (saved is null)
                {
                    saved = new LocationProfileThreshold { ProfileId = profileId, ProductId = productId };
                    db.LocationProfileThresholds.Add(saved);
                }

                saved.Threshold = level;
                saved.Unit = currentUnit;
            }

            await db.SaveChangesAsync(cancellation);
            return ChangeLocationProfileStatus.Saved;
        }, cancellationToken);

    private async Task<LocationProfileImpact> MeasureVisitsAsync(
        LocationProfile profile, int? everyWeeks, int? minutes, CancellationToken cancellationToken)
    {
        // One row for each location that has the profile, with the most that its other profiles ask for and whether it
        // has a frequency or duration of its own, which no profile changes.
        var others = await db.LocationProfileLinks
            .Where(link => link.ProfileId == profile.Id)
            .Select(link => new
            {
                EveryWeeks = db.LocationProfileLinks
                    .Where(other => other.LocationId == link.LocationId && other.ProfileId != link.ProfileId)
                    .Min(other => other.Profile.VisitEveryWeeks),
                Minutes = db.LocationProfileLinks
                    .Where(other => other.LocationId == link.LocationId && other.ProfileId != link.ProfileId)
                    .Max(other => other.Profile.VisitMinutes),
                HasOwnFrequency = db.LocationVisitPlans.Any(
                    plan => plan.LocationId == link.LocationId && plan.EveryWeeks != null),
                HasOwnDuration = db.LocationVisitPlans.Any(
                    plan => plan.LocationId == link.LocationId && plan.Minutes != null)
            })
            .ToListAsync(cancellationToken);

        return new LocationProfileImpact(others.Count, others.Count(other =>
            !other.HasOwnFrequency &&
            MostDemanding.VisitEveryWeeks(profile.VisitEveryWeeks, other.EveryWeeks) !=
            MostDemanding.VisitEveryWeeks(everyWeeks, other.EveryWeeks) ||
            !other.HasOwnDuration &&
            MostDemanding.VisitMinutes(profile.VisitMinutes, other.Minutes) !=
            MostDemanding.VisitMinutes(minutes, other.Minutes)));
    }

    private async Task<LocationProfileImpact> MeasureThresholdAsync(
        int profileId,
        Guid productId,
        UnitOfMeasure unit,
        LocationProfileThreshold? saved,
        decimal? threshold,
        CancellationToken cancellationToken)
    {
        // One row for each location that has the profile, with the most that its other profiles ask for and whether it
        // has a threshold of its own, which no profile changes.
        var others = await db.LocationProfileLinks
            .Where(link => link.ProfileId == profileId)
            .Select(link => new
            {
                Threshold = db.LocationProfileThresholds
                    .Where(other => other.ProductId == productId && other.Unit == unit && other.ProfileId != profileId)
                    .Where(other => db.LocationProfileLinks.Any(
                        l => l.LocationId == link.LocationId && l.ProfileId == other.ProfileId))
                    .Max(other => (decimal?)other.Threshold),
                HasOwn = db.LocationThresholds.Any(
                    own => own.LocationId == link.LocationId && own.ProductId == productId && own.Unit == unit)
            })
            .ToListAsync(cancellationToken);

        decimal? applied = saved?.Unit == unit ? saved.Threshold : null;
        return new LocationProfileImpact(others.Count, others.Count(other =>
            !other.HasOwn &&
            MostDemanding.Threshold(applied, other.Threshold) != MostDemanding.Threshold(threshold, other.Threshold)));
    }

    private Task<LocationProfile?> FindTrackedAsync(int profileId, CancellationToken cancellationToken) =>
        db.LocationProfiles.SingleOrDefaultAsync(profile => profile.Id == profileId, cancellationToken);

    private Task<LocationProfileThreshold?> FindTrackedThresholdAsync(
        int profileId, Guid productId, CancellationToken cancellationToken) =>
        db.LocationProfileThresholds.SingleOrDefaultAsync(
            threshold => threshold.ProfileId == profileId && threshold.ProductId == productId, cancellationToken);

    private Task<UnitOfMeasure?> FindUnitAsync(Guid productId, CancellationToken cancellationToken) =>
        db.CatalogItems
            .Where(item => item.Id == productId)
            .Select(item => (UnitOfMeasure?)item.Unit)
            .SingleOrDefaultAsync(cancellationToken);

    private Task<LocationProfileSummary?> SummarizeAsync(int profileId, CancellationToken cancellationToken) =>
        Summaries(db.LocationProfiles.AsNoTracking().Where(profile => profile.Id == profileId))
            .SingleOrDefaultAsync(cancellationToken);

    private IQueryable<LocationProfileSummary> Summaries(IQueryable<LocationProfile> profiles) =>
        profiles.Select(profile => new LocationProfileSummary(
            profile.Id,
            profile.Name,
            profile.VisitEveryWeeks,
            profile.VisitMinutes,
            db.LocationProfileThresholds.Count(threshold => threshold.ProfileId == profile.Id),
            db.LocationProfileLinks.Count(link => link.ProfileId == profile.Id)));
}
