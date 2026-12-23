using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

internal static class GeographyEndpoints
{
    private sealed record Place(int Id, string Name);
    private sealed record CreatePlace(string? Name, int? RegionId, int? CountyId);

    public static void MapGeographyEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder geography = headOffice.MapGroup("/geography");
        geography.MapGet("/", ListAsync);
        geography.MapPost("/{level}", CreateAsync);
    }

    private static async Task<IResult> ListAsync(
        int? regionId, int? countyId, string? after, OrderingDbContext db, CancellationToken cancellationToken)
    {
        if (after?.Length > IPlace.MaxNameLength || (countyId.HasValue && !regionId.HasValue))
            return Results.BadRequest();

        Place? region = null;
        Place? county = null;
        if (countyId.HasValue)
        {
            var path = await db.Counties.AsNoTracking()
                .Where(c => c.RegionId == regionId && c.Id == countyId)
                .Select(c => new { Region = new Place(c.RegionId, c.Region.Name), County = new Place(c.Id, c.Name) })
                .SingleOrDefaultAsync(cancellationToken);
            if (path is null)
                return Results.NotFound();

            region = path.Region;
            county = path.County;
        }
        else if (regionId.HasValue)
        {
            region = await db.Regions.AsNoTracking()
                .Where(r => r.Id == regionId)
                .Select(r => new Place(r.Id, r.Name))
                .SingleOrDefaultAsync(cancellationToken);
            if (region is null)
                return Results.NotFound();
        }

        // The normalised name is unique within each parent, so it is also a stable paging key.
        var children = countyId.HasValue
            ? db.Towns.AsNoTracking().Where(t => t.CountyId == countyId).Select(t => new { t.Id, t.Name, t.NormalizedName })
            : regionId.HasValue
                ? db.Counties.AsNoTracking().Where(c => c.RegionId == regionId).Select(c => new { c.Id, c.Name, c.NormalizedName })
                : db.Regions.AsNoTracking().Select(r => new { r.Id, r.Name, r.NormalizedName });
        if (!string.IsNullOrEmpty(after))
            children = children.Where(child => string.Compare(child.NormalizedName, after) > 0);

        const int limit = CursorPagination.DefaultPageLimit;
        var rows = await children.OrderBy(child => child.NormalizedName).Take(limit + 1).ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(rows, limit) ? rows[^1].NormalizedName : null;
        return Results.Ok(new { region, county, items = rows.Select(row => new Place(row.Id, row.Name)), next });
    }

    private static async Task<IResult> CreateAsync(
        string level, CreatePlace request, OrderingDbContext db, CancellationToken cancellationToken)
    {
        string name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > IPlace.MaxNameLength)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["Name"] = [$"Enter a name of up to {IPlace.MaxNameLength} characters."]
            });

        string key = name.ToUpperInvariant();
        IPlace place;
        IQueryable<string> siblings;
        switch (level, request.RegionId, request.CountyId)
        {
            case ("regions", null, null):
                place = new Region { Name = name, NormalizedName = key };
                siblings = db.Regions.Select(r => r.NormalizedName);
                break;
            case ("counties", int regionId, null):
                if (!await db.Regions.AnyAsync(r => r.Id == regionId, cancellationToken))
                    return Results.NotFound();
                place = new County { RegionId = regionId, Name = name, NormalizedName = key };
                siblings = db.Counties.Where(c => c.RegionId == regionId).Select(c => c.NormalizedName);
                break;
            case ("towns", int regionId, int countyId):
                if (!await db.Counties.AnyAsync(c => c.Id == countyId && c.RegionId == regionId, cancellationToken))
                    return Results.NotFound();
                place = new Town { CountyId = countyId, Name = name, NormalizedName = key };
                siblings = db.Towns.Where(t => t.CountyId == countyId).Select(t => t.NormalizedName);
                break;
            default:
                return Results.BadRequest();
        }

        if (await siblings.ContainsAsync(key, cancellationToken))
            return Results.Conflict();

        db.Add(place);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Concurrent inserts are arbitrated by the same per-parent unique indexes.
            if (await siblings.ContainsAsync(key, cancellationToken))
                return Results.Conflict();
            throw;
        }

        return Results.Created((string?)null, new Place(place.Id, place.Name));
    }
}
