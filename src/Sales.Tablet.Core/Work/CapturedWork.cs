using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Work;

[JsonConverter(typeof(JsonStringEnumConverter<WorkState>))]
public enum WorkState
{
    /// <summary>The rep is still writing it. A Sync leaves it alone.</summary>
    InProgress,

    /// <summary>The rep saved it, and the next Sync sends it.</summary>
    Ready,

    /// <summary>The server has it. It can't change here any more.</summary>
    Sent,

    /// <summary>The server refused it, which only happens when something went wrong.</summary>
    Refused
}

/// <summary>That the server did not accept something, which says more to who has to find the fault than to the rep.</summary>
/// <param name="Status">The HTTP status that it answered.</param>
public sealed record Refusal(DateTimeOffset At, int Status);

/// <summary>
///     Something that a rep recorded on this tablet at a Location: a Call or an Order. It has everything that its page shows,
///     names included, because a later snapshot can lack the Location or a product.
/// </summary>
public abstract class CapturedWork
{
    /// <summary>Sent with it, so that the server saves it once however often it arrives.</summary>
    public required Guid Id { get; init; }

    public required string RepId { get; init; }

    /// <summary>The snapshot that the server checks it against.</summary>
    public required Guid SnapshotId { get; set; }

    public required int LocationId { get; init; }
    public required string Location { get; init; }

    /// <summary>The town and the customer.</summary>
    public required string Place { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When the rep saved it, or null while they never did.</summary>
    public DateTimeOffset? SavedAt { get; set; }

    public WorkState State { get; set; }

    /// <summary>
    ///     Whether it was sent and no answer came. The server may have it, so it can't change until a Sync has found out.
    /// </summary>
    public bool MayHaveArrived { get; set; }

    /// <summary>When and how the server last refused it, or null while it waits to be sent or was sent.</summary>
    public Refusal? Refusal { get; set; }

    /// <summary>Its id on the server, or null until it was sent.</summary>
    public int? ServerId { get; set; }

    /// <summary>What the server said had changed by the time that it was sent. See <see cref="SentWork" />.</summary>
    public string[] Changes { get; set; } = [];

    [JsonIgnore] public bool IsUnsent => State != WorkState.Sent;
    [JsonIgnore] public bool CanEdit => State is WorkState.Ready or WorkState.Refused && !MayHaveArrived;

    /// <summary>Whether nobody else can have it, so that deleting it here is all there is to do.</summary>
    [JsonIgnore]
    public bool CanDelete => State is WorkState.InProgress or WorkState.Refused && !MayHaveArrived;

    /// <summary>What a list calls it.</summary>
    [JsonIgnore] public abstract string Title { get; }

    /// <summary>What it is: Call or Order.</summary>
    [JsonIgnore] public abstract string Kind { get; }

    /// <summary>Its page in the app.</summary>
    [JsonIgnore] public abstract string Page { get; }

    /// <summary>Its page on the website, once it was sent.</summary>
    [JsonIgnore] internal abstract string WebsitePage { get; }

    [JsonIgnore]
    public string StateText => State switch
    {
        WorkState.InProgress => "In progress",
        WorkState.Sent => "Sent",
        WorkState.Refused => "Needs attention",
        _ => MayHaveArrived ? "Ready to send. The last try was interrupted" : "Ready to send"
    };

    /// <summary>What the server is asked to save, and where beneath the Location.</summary>
    internal abstract (string Path, JsonContent Content) ToRequest();

    /// <summary>Takes over what the server said about it.</summary>
    internal virtual void Accept(SentWork sent) =>
        (State, ServerId, Changes, Refusal) = (WorkState.Sent, sent.Id, sent.Changes, null);

    internal static string PlaceOf(SnapshotLocation location) => location.Match.IsProspect
        ? $"{location.Town.Name}, Prospect"
        : $"{location.Town.Name}, {location.Match.Customer}";

    /// <summary>Counts what a list has, such as "1 Call and 2 Orders".</summary>
    internal static string Count(IReadOnlyCollection<CapturedWork> work) =>
        Count(work.Count(item => item.Kind == "Call"), work.Count(item => item.Kind == "Order"));

    internal static string Count(int calls, int orders, string? before = null) => string.Join(" and ", new[]
    {
        calls == 0 ? null : $"{calls} {before}{(calls == 1 ? "Call" : "Calls")}",
        orders == 0 ? null : $"{orders} {before}{(orders == 1 ? "Order" : "Orders")}"
    }.OfType<string>());
}
