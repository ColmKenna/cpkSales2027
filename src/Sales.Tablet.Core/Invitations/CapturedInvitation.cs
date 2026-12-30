using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Invitations;

/// <summary>
///     That a rep approved another invitation to order online, for a customer whose last one expired. It goes by itself
///     whenever there is a connection, and also with a Sync.
/// </summary>
public sealed class CapturedInvitation : LocationWork
{
    public required int ContactId { get; init; }

    /// <summary>The contact's name.</summary>
    public required string Name { get; init; }

    [JsonIgnore] public override string Title => $"New invitation for {Name}";
    [JsonIgnore] public override string Kind => "Invitation";
    [JsonIgnore] public override string Page => $"invitations/{Id}";
    [JsonIgnore] internal override string WebsitePage => "rep/home";
    [JsonIgnore] public override bool GoesByItself => true;

    /// <summary>Each is for another contact, also at the same Location.</summary>
    [JsonIgnore] internal override object Queue => Id;

    /// <summary>There is nothing on it to change.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    internal override (string Path, JsonContent Content) ToRequest() => (
        $"online-ordering/{ContactId}/captured-invitations",
        JsonContent.Create(new InvitationUpload(Id), TabletJson.Default.InvitationUpload));
}

/// <summary>An approval as the server takes it. The server knows from the customer's request whether it is still needed.</summary>
internal sealed record InvitationUpload(Guid SubmissionId);
