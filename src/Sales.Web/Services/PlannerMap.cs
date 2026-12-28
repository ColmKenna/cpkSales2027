using System.Globalization;

namespace Sales.Web.Services;

/// <summary>
///     Places positions on a plain map without streets, which nothing outside the application has to draw. The map is as
///     large as its positions need, and 4 wide to 3 high, as its style is.
/// </summary>
public sealed class PlannerMap
{
    private const double Ratio = 4.0 / 3;
    private const double KmPerDegree = 111.2;

    /// <summary>The least that the map shows, so that one shop is not blown up to fill it.</summary>
    private const double MinWidthKm = 2;

    /// <summary>Keeps the outermost pins away from the edge.</summary>
    private const double Margin = 1.25;

    private readonly double _kmPerDegreeEast;
    private readonly double _centreX;
    private readonly double _centreY;
    private readonly double _widthKm;

    /// <param name="positions">At least one.</param>
    public PlannerMap(IReadOnlyCollection<PositionDto> positions)
    {
        double latitude = (positions.Min(p => p.Latitude) + positions.Max(p => p.Latitude)) / 2;
        _kmPerDegreeEast = KmPerDegree * Math.Cos(latitude * Math.PI / 180);
        double west = positions.Min(p => p.Longitude) * _kmPerDegreeEast;
        double east = positions.Max(p => p.Longitude) * _kmPerDegreeEast;
        double height = (positions.Max(p => p.Latitude) - positions.Min(p => p.Latitude)) * KmPerDegree;
        _centreX = (west + east) / 2;
        _centreY = latitude * KmPerDegree;
        _widthKm = Math.Max(Math.Max(east - west, height * Ratio), MinWidthKm) * Margin;

        // The longest of 0.5, 1, 2, 5, 10 and so on that takes up to a quarter of the width.
        double unit = Math.Pow(10, Math.Floor(Math.Log10(_widthKm / 4)));
        ScaleKm = new[] { 5, 2, 1 }.Select(step => step * unit).First(km => km <= _widthKm / 4);
    }

    /// <summary>How long the scale bar is on the ground.</summary>
    public double ScaleKm { get; }

    public string ScaleText => ScaleKm < 1
        ? string.Create(CultureInfo.InvariantCulture, $"{ScaleKm * 1000:0} m")
        : string.Create(CultureInfo.InvariantCulture, $"{ScaleKm:0} km");

    public string ScaleStyle => $"width: {Percent(ScaleKm / _widthKm)}";

    /// <summary>Where a position goes, such as "left: 50.00%; top: 12.50%".</summary>
    public string Place(PositionDto position) =>
        $"left: {Percent(0.5 + (position.Longitude * _kmPerDegreeEast - _centreX) / _widthKm)}; " +
        $"top: {Percent(0.5 - (position.Latitude * KmPerDegree - _centreY) / (_widthKm / Ratio))}";

    private static string Percent(double share) =>
        string.Create(CultureInfo.InvariantCulture, $"{share * 100:F2}%");
}
