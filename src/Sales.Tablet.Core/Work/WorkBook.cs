namespace Sales.Tablet.Core.Work;

/// <summary>
///     The Calls, or the Orders, that the signed-in rep recorded on this tablet. What they type is saved as they type it, so
///     that closing the app loses nothing.
/// </summary>
public abstract class WorkBook<T>(WorkFiles<T> files, TimeProvider timeProvider) where T : CapturedWork
{
    /// <summary>For how long something that the server has stays on the tablet.</summary>
    public static readonly TimeSpan KeepSentFor = TimeSpan.FromDays(7);

    private readonly Dictionary<Guid, byte[]> _waiting = [];
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly List<T> _items = [];

    // One that the rep began and has said nothing on. It is only kept once they do.
    private T? _started;

    /// <summary>Something that a list shows has changed.</summary>
    public event Action? Changed;

    /// <summary>Latest first.</summary>
    public IEnumerable<T> All => _items.OrderByDescending(item => item.SavedAt ?? item.StartedAt);

    public IEnumerable<T> Unsent => All.Where(item => item.IsUnsent);

    /// <summary>What the next Sync sends, in the order in which the rep saved them.</summary>
    public IEnumerable<T> Ready =>
        _items.Where(item => item.State == WorkState.Ready).OrderBy(item => item.SavedAt);

    /// <summary>How many of them can't be read.</summary>
    public int Unreadable { get; private set; }

    /// <summary>Why the last change is not saved, or null.</summary>
    public string? Problem { get; private set; }

    protected DateTimeOffset Now => timeProvider.GetLocalNow();

    public async Task OpenAsync(string repId)
    {
        (List<T> items, int unreadable) = await files.ReadAsync(repId);
        Close();
        _items.AddRange(items);
        Unreadable = unreadable;
    }

    /// <summary>Counts what was not sent from this tablet, whoever recorded it.</summary>
    internal Task<int> CountUnsentHereAsync() => files.CountUnsentAsync();

    /// <summary>Hides what the rep recorded. It stays on the tablet.</summary>
    public void Close()
    {
        _items.Clear();
        (_started, Unreadable, Problem) = (null, 0, null);
    }

    public T? Find(Guid id) => _started?.Id == id ? _started : _items.Find(item => item.Id == id);

    /// <summary>Makes something that the rep began the one to keep once they enter anything.</summary>
    protected T Begin(T item) => _started = item;

    /// <summary>Saves what the rep has entered so far. Returns whether it is on the tablet.</summary>
    public async Task<bool> KeepAsync(T item)
    {
        bool isNew = _started == item;
        if (isNew)
        {
            _items.Add(item);
            _started = null;
        }

        string? before = Problem;
        _waiting[item.Id] = files.Serialize(item);

        // While one save runs, the rep types on. The next one then has everything since, so the others have nothing to do.
        await _writing.WaitAsync();
        try
        {
            if (_waiting.Remove(item.Id, out byte[]? content))
            {
                try
                {
                    await files.WriteAsync(item, content);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    _waiting.TryAdd(item.Id, content);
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

    /// <summary>Saves something finished, so that the next Sync sends it.</summary>
    public Task<bool> FinishAsync(T item) => MakeReadyAsync(item, SavedAtOf(item, Now));

    /// <summary>Lets the next Sync send something that the server refused again, exactly as it is.</summary>
    public async Task RequeueAsync(T item)
    {
        if (item.State == WorkState.Refused)
            await MakeReadyAsync(item, item.SavedAt);
    }

    /// <summary>Opens something that was not sent for changes. It is not sent until the rep saves it again.</summary>
    public async Task EditAsync(T item)
    {
        if (!item.CanEdit)
            return;

        item.State = WorkState.InProgress;
        await KeepAsync(item);
        Changed?.Invoke();
    }

    /// <summary>Deletes something that the rep is still writing, or that the server refused.</summary>
    public async Task DiscardAsync(T item)
    {
        if (!item.CanDelete)
            return;

        await RemoveAsync(item);
        Changed?.Invoke();
    }

    /// <summary>
    ///     Sends something, and saves what became of it. Before it leaves, the tablet notes that it may have arrived, in case
    ///     the app stops before there is an answer.
    /// </summary>
    internal async Task<UploadResult> SendAsync(T item, Func<Task<UploadResult>> send)
    {
        bool mayHaveArrived = item.MayHaveArrived;
        item.MayHaveArrived = true;
        if (!await KeepAsync(item))
        {
            item.MayHaveArrived = mayHaveArrived;
            return new UploadResult(UploadStatus.Failed, null);
        }

        UploadResult result = await send();
        item.MayHaveArrived = result.MayHaveArrived ?? mayHaveArrived;
        if (result is { Status: UploadStatus.Done, Sent: { } sent })
            item.Accept(sent);
        else if (result.Status == UploadStatus.Refused)
            (item.State, item.Refusal) = (WorkState.Refused, new Refusal(Now, result.RefusedWith!.Value));

        // If this can't be saved, the next Sync sends it again, and the server finds that it has it.
        await KeepAsync(item);
        Changed?.Invoke();
        return result;
    }

    /// <summary>Deletes what the server has had for a while.</summary>
    internal async Task ForgetSentAsync()
    {
        DateTimeOffset before = Now - KeepSentFor;
        foreach (T item in _items.Where(item => !item.IsUnsent && item.SavedAt < before).ToArray())
            await RemoveAsync(item);
    }

    private async Task<bool> MakeReadyAsync(T item, DateTimeOffset? savedAt)
    {
        var before = (item.State, item.SavedAt, item.Refusal);
        (item.State, item.SavedAt, item.Refusal) = (WorkState.Ready, savedAt, null);
        bool isSaved = await KeepAsync(item);
        if (!isSaved)
            (item.State, item.SavedAt, item.Refusal) = before;
        Changed?.Invoke();
        return isSaved;
    }

    private async Task RemoveAsync(T item)
    {
        await _writing.WaitAsync();
        try
        {
            _waiting.Remove(item.Id);
            _items.Remove(item);
            if (_started == item)
                _started = null;
            files.Delete(item);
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

    /// <summary>When something counts as saved, now that the rep saves it.</summary>
    protected abstract DateTimeOffset SavedAtOf(T item, DateTimeOffset now);
}
