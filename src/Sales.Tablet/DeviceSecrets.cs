using Microsoft.Extensions.Logging;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet;

/// <summary>Keeps the rep's session encrypted with a key that stays in the device's key store.</summary>
internal sealed class DeviceSecrets(ILogger<DeviceSecrets> logger) : ITabletSecrets
{
    public async Task<string?> ReadAsync(string key)
    {
        try
        {
            return await SecureStorage.Default.GetAsync(key);
        }
        // The key can be lost, such as when the screen lock is removed. The rep then signs in again.
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The saved session can't be read.");
            SecureStorage.Default.Remove(key);
            return null;
        }
    }

    public Task WriteAsync(string key, string value) => SecureStorage.Default.SetAsync(key, value);

    public void Delete(string key) => SecureStorage.Default.Remove(key);
}
