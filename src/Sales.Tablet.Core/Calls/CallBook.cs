using System.Globalization;
using System.Text.Json;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Calls;

/// <summary>
///     The Calls that the signed-in rep recorded on this tablet. What they type is saved as they type it, so that closing
///     the app loses nothing.
/// </summary>
public sealed class CallBook(CallFiles files, TimeProvider timeProvider)
{
    /// <summary>For how long a Call that the server has stays on the tablet.</summary>
    public static readonly TimeSpan KeepSentFor = TimeSpan.FromDays(7);

    private readonly Dictionary<Guid, byte[]> _waiting = [];
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly List<CapturedCall> _calls = [];

    // One that the rep began and has said nothing on. It is only kept once they do.
    private CapturedCall? _started;

    /// <summary>Something that a list of Calls shows has changed.</summary>
    public event Action? Changed;

    /// <summary>Latest first.</summary>
    public IEnumerable<CapturedCall> All => _calls.OrderByDescending(call => call.SavedAt ?? call.StartedAt);

    public IEnumerable<CapturedCall> Unsent => All.Where(call => call.IsUnsent);

    /// <summary>What the next Sync sends, in the order in which the rep saved them.</summary>
    public IEnumerable<CapturedCall> Ready =>
        _calls.Where(call => call.State == CallState.Ready).OrderBy(call => call.SavedAt);

    /// <summary>How many saved Calls can't be read.</summary>
    public int Unreadable { get; private set; }

    /// <summary>Why the last change is not saved, or null.</summary>
    public string? Problem { get; private set; }

    public async Task OpenAsync(string repId)
    {
        (List<CapturedCall> calls, int unreadable) = await files.ReadAsync(repId);
        Close();
        _calls.AddRange(calls);
        Unreadable = unreadable;
    }

    /// <summary>Hides the rep's Calls. They stay on the tablet.</summary>
    public void Close()
    {
        _calls.Clear();
        (_started, Unreadable, Problem) = (null, 0, null);
    }

    public CapturedCall? Find(Guid id) => _started?.Id == id ? _started : _calls.Find(call => call.Id == id);

    /// <summary>Begins a Call at a Location of the snapshot.</summary>
    public CapturedCall Start(RepSnapshot snapshot, SnapshotLocation location) => _started = new CapturedCall
    {
        Id = Guid.NewGuid(),
        RepId = snapshot.RepId,
        SnapshotId = snapshot.Id,
        LocationId = location.Match.Id,
        Location = location.Match.Name,
        Place = PlaceOf(location),
        StartedAt = timeProvider.GetLocalNow(),
        LastCheckedAt = location.LastCheckedAt,
        Campaigns = location.Campaigns,
        OneOffs = location.OneOffs,
        Stock =
        [
            .. location.Suggested.Select(suggested => (Product: snapshot.FindProduct(suggested.Id), suggested.SourceText))
                .Where(suggested => suggested.Product is not null)
                .Select(suggested => CountedProduct.Of(suggested.Product!, suggested.SourceText))
        ]
    };

    /// <summary>
    ///     Begins a Call that adds to one that was sent. It starts with what nobody checked on that Call or on what this
    ///     tablet has added to it.
    /// </summary>
    public CapturedCall StartFollowUp(RepSnapshot snapshot, SnapshotLocation location, CapturedCall sent)
    {
        // Following up a follow-up adds to the first Call, as on the server.
        int original = sent.FollowUpOf ?? sent.ServerId!.Value;
        IEnumerable<IGrouping<Guid, CountedProduct>> products = _calls
            .Where(call => call.SavedAt is not null && (call.ServerId == original || call.FollowUpOf == original))
            .SelectMany(call => call.Recorded)
            .GroupBy(line => line.ProductId);
        return _started = new CapturedCall
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = location.Match.Id,
            Location = location.Match.Name,
            Place = PlaceOf(location),
            StartedAt = timeProvider.GetLocalNow(),
            FollowUpOf = original,
            FollowUpText = sent.FollowUpText ?? $"{sent.Title} on {Format(sent.SavedAt!.Value)}",
            LastCheckedAt = location.LastCheckedAt,
            Campaigns = location.Campaigns,
            OneOffs = location.OneOffs,
            Stock =
            [
                .. products.Where(lines => lines.All(line => line.IsBlank))
                    .Select(lines => snapshot.FindProduct(lines.Key))
                    .OfType<SnapshotProduct>()
                    .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(product => CountedProduct.Of(product, "Not checked"))
            ]
        };
    }

    /// <summary>Saves what the rep has entered so far. Returns whether it is on the tablet.</summary>
    public async Task<bool> KeepAsync(CapturedCall call)
    {
        bool isNew = _started == call;
        if (isNew)
        {
            _calls.Add(call);
            _started = null;
        }

        string? before = Problem;
        _waiting[call.Id] = JsonSerializer.SerializeToUtf8Bytes(call, TabletJson.Default.CapturedCall);

        // While one save runs, the rep types on. The next one then has everything since, so the others have nothing to do.
        await _writing.WaitAsync();
        try
        {
            if (_waiting.Remove(call.Id, out byte[]? content))
            {
                try
                {
                    await files.WriteAsync(call, content);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    _waiting.TryAdd(call.Id, content);
                    Problem = "Your last change could not be saved on this tablet. It may be full.";
                    return false;
                }
            }

            Problem = null;
            return true;
        }
        finally
        {
            _writing.Release();
            if (isNew || Problem != before)
                Changed?.Invoke();
        }
    }

    /// <summary>Saves a finished Call, so that the next Sync sends it.</summary>
    public async Task<bool> FinishAsync(CapturedCall call)
    {
        (CallState state, DateTimeOffset? savedAt) = (call.State, call.SavedAt);
        (call.State, call.SavedAt) = (CallState.Ready, savedAt ?? timeProvider.GetLocalNow());
        bool isSaved = await KeepAsync(call);
        if (!isSaved)
            (call.State, call.SavedAt) = (state, savedAt);
        Changed?.Invoke();
        return isSaved;
    }

    /// <summary>Opens a Call that was not sent for changes. It is not sent until the rep saves it again.</summary>
    public async Task EditAsync(CapturedCall call)
    {
        if (!call.CanEdit)
            return;

        call.State = CallState.InProgress;
        await KeepAsync(call);
        Changed?.Invoke();
    }

    /// <summary>Deletes a Call that the rep is still writing.</summary>
    public async Task DiscardAsync(CapturedCall call)
    {
        if (call.State != CallState.InProgress)
            return;

        await RemoveAsync(call);
        Changed?.Invoke();
    }

    /// <summary>
    ///     Sends a Call, and saves what became of it. Before it leaves, the tablet notes that it may have arrived, in case
    ///     the app stops before there is an answer.
    /// </summary>
    internal async Task<UploadResult> SendAsync(CapturedCall call, Func<Task<UploadResult>> send)
    {
        bool mayHaveArrived = call.MayHaveArrived;
        call.MayHaveArrived = true;
        if (!await KeepAsync(call))
        {
            call.MayHaveArrived = mayHaveArrived;
            return new UploadResult(UploadStatus.Failed, null);
        }

        UploadResult result = await send();
        call.MayHaveArrived = result.MayHaveArrived ?? mayHaveArrived;
        if (result is { Status: UploadStatus.Done, Sent: { } sent })
            (call.State, call.ServerId, call.Changes) = (CallState.Sent, sent.Id, sent.Changes);
        else if (result.Status == UploadStatus.Refused)
            call.State = CallState.Refused;

        // If this can't be saved, the next Sync sends the Call again, and the server finds that it has it.
        await KeepAsync(call);
        Changed?.Invoke();
        return result;
    }

    /// <summary>Deletes the Calls that the server has had for a while.</summary>
    internal async Task ForgetSentAsync()
    {
        DateTimeOffset before = timeProvider.GetLocalNow() - KeepSentFor;
        foreach (CapturedCall call in _calls.Where(call => !call.IsUnsent && call.SavedAt < before).ToArray())
            await RemoveAsync(call);
    }

    private async Task RemoveAsync(CapturedCall call)
    {
        await _writing.WaitAsync();
        try
        {
            _waiting.Remove(call.Id);
            _calls.Remove(call);
            if (_started == call)
                _started = null;
            files.Delete(call);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // It is in the way of nothing, and is there again when the app starts.
        }
        finally
        {
            _writing.Release();
        }
    }

    internal static string Format(DateTimeOffset at) => at.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    private static string PlaceOf(SnapshotLocation location) => location.Match.IsProspect
        ? $"{location.Town.Name}, Prospect"
        : $"{location.Town.Name}, {location.Match.Customer}";
}
