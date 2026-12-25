namespace Sales.Api.Features.Directory;

/// <summary>A point on the map, in degrees.</summary>
internal readonly record struct GeoPosition(double Latitude, double Longitude)
{
    private const double EarthRadiusKm = 6371;

    /// <summary>The distance as the crow flies.</summary>
    public double DistanceKmTo(GeoPosition other)
    {
        double latitude = double.DegreesToRadians(Latitude);
        double otherLatitude = double.DegreesToRadians(other.Latitude);
        double northSouth = Math.Sin((otherLatitude - latitude) / 2);
        double eastWest = Math.Sin(double.DegreesToRadians(other.Longitude - Longitude) / 2);
        double haversine = (northSouth * northSouth) +
            (Math.Cos(latitude) * Math.Cos(otherLatitude) * eastWest * eastWest);

        // Rounding can take it just above 1 for opposite sides of the earth.
        return 2 * EarthRadiusKm * Math.Asin(Math.Sqrt(Math.Min(1, haversine)));
    }
}
