using System.Text.Json;

namespace Sales.Tablet.Core.Day;

/// <summary>The rep who signed in on this tablet, and what lets the app act for them.</summary>
/// <param name="SignedInAt">When they last signed in themselves. Getting another access token doesn't change it.</param>
public sealed record TabletSession(
    string RepId,
    string RepName,
    DateTimeOffset SignedInAt,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken)
{
    /// <summary>For how long after signing in a rep can open their day. The identity server's refresh token lasts as long.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>Whether the rep can still open their day. A clock that was set back to before the sign-in can't be trusted.</summary>
    public bool IsOpen(DateTimeOffset now) => now >= SignedInAt && now < SignedInAt + Window;
}

/// <summary>Keeps the session on the device.</summary>
public sealed class SessionStore(ITabletSecrets secrets)
{
    private const string Key = "session";

    public async Task<TabletSession?> ReadAsync()
    {
        if (await secrets.ReadAsync(Key) is not { } text)
            return null;
        try
        {
            return JsonSerializer.Deserialize(text, TabletJson.Default.TabletSession);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task SaveAsync(TabletSession session) =>
        secrets.WriteAsync(Key, JsonSerializer.Serialize(session, TabletJson.Default.TabletSession));

    public void Clear() => secrets.Delete(Key);
}
