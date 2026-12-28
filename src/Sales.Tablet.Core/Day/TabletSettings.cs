namespace Sales.Tablet.Core.Day;

/// <param name="IdentityServer">Where reps sign in.</param>
/// <param name="SalesApi">Where their day is downloaded from.</param>
/// <param name="Website">Where they work with a browser.</param>
/// <param name="Folder">A folder that only the app can read, and that stays when the app is updated.</param>
public sealed record TabletSettings(Uri IdentityServer, Uri SalesApi, Uri Website, string Folder)
{
    /// <summary>The identity server knows the app by this id, and opens it with this address after a sign-in.</summary>
    public const string ClientId = "sales-tablet";

    public const string RedirectScheme = "com.cpk.tablet";
    public const string RedirectUri = RedirectScheme + ":/signin";
}

/// <summary>What the app asks of the device besides its browser for signing in.</summary>
public interface ITabletDevice
{
    /// <summary>Whether the device has a network. The servers can still be out of reach.</summary>
    bool HasConnection { get; }

    /// <summary>Can come from any thread.</summary>
    event Action? ConnectionChanged;

    /// <summary>Opens a page in the device's browser.</summary>
    Task OpenAsync(Uri address);

    /// <summary>
    ///     Asks the device where it is, which needs no connection. It asks the rep for permission the first time. Without a
    ///     connection it can take a minute.
    /// </summary>
    Task<PositionResult> ReadPositionAsync();
}

public enum PositionStatus
{
    Found,

    /// <summary>The rep or the device's settings don't let the app use the position.</summary>
    NotAllowed,

    /// <summary>The device's location is switched off.</summary>
    SwitchedOff,
    NotFound
}

/// <param name="Reading">Null unless it was found. It can be too rough to use.</param>
public sealed record PositionResult(PositionStatus Status, ReadPositionDto? Reading = null);

/// <summary>Keeps a text encrypted on the device.</summary>
public interface ITabletSecrets
{
    /// <summary>Returns null when it is not there or can't be read any more.</summary>
    Task<string?> ReadAsync(string key);

    Task WriteAsync(string key, string value);

    /// <summary>Does nothing when it is not there.</summary>
    void Delete(string key);
}
