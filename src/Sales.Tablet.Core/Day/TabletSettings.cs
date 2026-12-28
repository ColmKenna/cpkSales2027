namespace Sales.Tablet.Core.Day;

/// <param name="IdentityServer">Where reps sign in.</param>
/// <param name="SalesApi">Where their day is downloaded from.</param>
/// <param name="Folder">A folder that only the app can read, and that stays when the app is updated.</param>
public sealed record TabletSettings(Uri IdentityServer, Uri SalesApi, string Folder)
{
    /// <summary>The identity server knows the app by this id, and opens it with this address after a sign-in.</summary>
    public const string ClientId = "sales-tablet";

    public const string RedirectScheme = "com.cpksales.tablet";
    public const string RedirectUri = RedirectScheme + ":/signin";
}

/// <summary>Keeps a text encrypted on the device.</summary>
public interface ITabletSecrets
{
    /// <summary>Returns null when it is not there or can't be read any more.</summary>
    Task<string?> ReadAsync(string key);

    Task WriteAsync(string key, string value);
}
