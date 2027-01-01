using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.NotSupplied;

/// <summary>
///     That the rep told a customer what was not supplied on an Order, or that they take that back, as they said with this
///     tablet.
/// </summary>
public sealed class CapturedAnswer : LocationWork
{
    /// <summary>The Order's id on the server.</summary>
    public required int OrderId { get; init; }

    /// <summary>Whether they told the customer. Otherwise they take that back.</summary>
    public required bool IsTold { get; init; }

    [JsonIgnore]
    public override string Title => IsTold
        ? $"Told them about Order {OrderId}"
        : $"Undo of Told them about Order {OrderId}";

    [JsonIgnore] public override string Kind => "Not supplied update";
    [JsonIgnore] public override string Page => $"not-supplied/{Id}";
    [JsonIgnore] internal override string WebsitePage => WebsitePathTo($"orders/{OrderId}/details");

    /// <summary>The rep presses the other button instead.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    /// <summary>
    ///     Whether the tablet has to show it over what the snapshot says: until it was sent, and then until there is a
    ///     snapshot that can have it. What the rep said on the website later counts instead.
    /// </summary>
    internal bool CountsOver(RepSnapshot snapshot) => IsAheadOf(snapshot) && !Changes.Contains("ToldLater");

    internal override (string Path, JsonContent Content) ToRequest() => (
        ApiPathTo($"orders/{OrderId}/captured-told"),
        JsonContent.Create(
            new AnswerUpload(new Capture(SnapshotId, SavedAt!.Value), IsTold), TabletJson.Default.AnswerUpload));
}

/// <summary>What the rep said about an Order, as the server takes it.</summary>
internal sealed record AnswerUpload(Capture Captured, bool IsTold);
