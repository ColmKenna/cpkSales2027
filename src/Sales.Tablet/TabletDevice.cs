using Sales.Tablet.Core.Day;

namespace Sales.Tablet;

/// <summary>Tells whether the tablet has a network, and opens pages in its browser.</summary>
internal sealed class TabletDevice : ITabletDevice
{
    public TabletDevice() =>
        Connectivity.Current.ConnectivityChanged += (_, _) => ConnectionChanged?.Invoke();

    public event Action? ConnectionChanged;

    public bool HasConnection => Connectivity.Current.NetworkAccess != NetworkAccess.None;

    public Task OpenAsync(Uri address) => MainThread.InvokeOnMainThreadAsync(
        () => Browser.Default.OpenAsync(address, BrowserLaunchMode.External));
}
