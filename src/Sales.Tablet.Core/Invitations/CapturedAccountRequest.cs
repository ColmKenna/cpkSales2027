using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Invitations;

/// <summary>
///     That a rep asked for an account to order online for a contact of a Location. A Sales Manager approves it, and then the
///     contact gets an invitation.
/// </summary>
public sealed class CapturedAccountRequest : LocationWork
{
    public required int ContactId { get; init; }

    /// <summary>The contact's name.</summary>
    public required string Name { get; init; }

    public required string Email { get; init; }

    [JsonIgnore] public override string Title => $"Online ordering for {Name}";
    [JsonIgnore] public override string Kind => "Account request";
    [JsonIgnore] public override string Page => $"account-requests/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/locations/{LocationId}#contact-{ContactId}";

    /// <summary>Each is for another contact, also at the same Location.</summary>
    [JsonIgnore] internal override object Queue => Id;

    /// <summary>The rep deletes it and asks again with another address.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    internal override (string Path, JsonContent Content) ToRequest() => (
        ApiPathTo("captured-account-requests"),
        JsonContent.Create(
            new AccountRequestUpload(new Capture(SnapshotId, SavedAt!.Value), ContactId, Email),
            TabletJson.Default.AccountRequestUpload));
}

/// <summary>A request as the server takes it.</summary>
internal sealed record AccountRequestUpload(Capture Captured, int ContactId, string Email);
