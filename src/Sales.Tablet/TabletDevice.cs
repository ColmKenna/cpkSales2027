using Sales.Tablet.Core.Day;

namespace Sales.Tablet;

/// <summary>Tells whether the tablet has a network and where it is, and opens pages in its browser.</summary>
internal sealed class TabletDevice : ITabletDevice
{
    public TabletDevice() =>
        Connectivity.Current.ConnectivityChanged += (_, _) => ConnectionChanged?.Invoke();

    public event Action? ConnectionChanged;

    public bool HasConnection => Connectivity.Current.NetworkAccess != NetworkAccess.None;

    public Task OpenAsync(Uri address) => MainThread.InvokeOnMainThreadAsync(
        () => Browser.Default.OpenAsync(address, BrowserLaunchMode.External));

    public async Task<PositionResult> ReadPositionAsync()
    {
        try
        {
            // Restricted is the approximate position only. The screens say so when that is too rough.
            PermissionStatus allowed =
                await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.LocationWhenInUse>);
            if (allowed is not (PermissionStatus.Granted or PermissionStatus.Restricted))
                return new PositionResult(PositionStatus.NotAllowed);

            // Without a network the GPS alone has to find its satellites, which takes longer than on the website.
            Location? found = await Geolocation.Default.GetLocationAsync(
                new GeolocationRequest(GeolocationAccuracy.Best, TimeSpan.FromMinutes(1)));
            return found is { Accuracy: { } metres }
                ? new PositionResult(
                    PositionStatus.Found, new ReadPositionDto(found.Latitude, found.Longitude, metres))
                : new PositionResult(PositionStatus.NotFound);
        }
        catch (PermissionException)
        {
            return new PositionResult(PositionStatus.NotAllowed);
        }
        catch (FeatureNotEnabledException)
        {
            return new PositionResult(PositionStatus.SwitchedOff);
        }
        catch (FeatureNotSupportedException)
        {
            return new PositionResult(PositionStatus.NotFound);
        }
    }
}
