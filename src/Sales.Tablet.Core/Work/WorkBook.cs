using System.Collections.Concurrent;

namespace Sales.Tablet.Core.Work;

/// <summary>What the signed-in rep recorded on this tablet of one kind, whatever that is.</summary>
public abstract class WorkBook
{
    /// <summary>What it has: see <see cref="CapturedWork.Kind" />.</summary>
    internal abstract string Kind { get; }

    /// <summary>Something that a list shows has changed.</summary>
    public event Action? Changed;

    /// <summary>The rep saved something for the first time, so that it is ready to send.</summary>
    internal event Action<CapturedWork>? Captured;

    /// <summary>Everything in it, latest first.</summary>
    internal abstract IEnumerable<CapturedWork> Work { get; }

    /// <summary>What the next Sync sends, in the order in which the rep saved it.</summary>
    internal IEnumerable<CapturedWork> WorkToSend =>
        Work.Where(item => item.State == WorkState.Ready).OrderBy(item => item.SavedAt);

    /// <summary>How many of them can't be read.</summary>
    public int Unreadable { get; protected set; }

    /// <summary>Why the last change is not saved, or null.</summary>
    public string? Problem { get; protected set; }

    /// <summary>Whether something is of the kind that this has.</summary>
    internal abstract bool Has(CapturedWork work);

    public abstract Task OpenAsync(string repId);

    /// <summary>Hides what the rep recorded. It stays on the tablet.</summary>
    public abstract void Close();

    /// <summary>Counts what was not sent from this tablet, whoever recorded it.</summary>
    internal abstract Task<int> CountUnsentHereAsync();

    /// <summary>Lets the next Sync send something that the server refused again, exactly as it is.</summary>
    public abstract Task RequeueAsync(CapturedWork work);

    /// <summary>Opens something that was not sent for changes. It is not sent until the rep saves it again.</summary>
    public abstract Task EditAsync(CapturedWork work);

    /// <summary>Deletes something that nobody else can have.</summary>
    public abstract Task DiscardAsync(CapturedWork work);

    /// <summary>
    ///     Sends something, and saves what became of it. Before it leaves, the tablet notes that it may have arrived, in case
    ///     the app stops before there is an answer. Several can be sent at once, so the caller raises <see cref="Changed" />
    ///     for all of them with <see cref="RaiseChanged" />.
    /// </summary>
    internal abstract Task<UploadResult> SendAsync(CapturedWork work, Func<Task<UploadResult>> send);

    /// <summary>Deletes what the server has had for a while.</summary>
    internal abstract Task ForgetSentAsync();

    protected internal void RaiseChanged() => Changed?.Invoke();
    protected void RaiseCaptured(CapturedWork work) => Captured?.Invoke(work);
}

/// <summary>
///     The Calls, or anything else of one kind, that the signed-in rep recorded on this tablet. What they type is saved as
///     they type it, so that closing the app loses nothing.
/// </summary>
public abstract class WorkBook<T>(string kind, WorkFiles<T> files, TimeProvider timeProvider) : WorkBook
    where T : CapturedWork
{
    /// <summary>For how long something that the server has stays on the tablet.</summary>
    public static readonly TimeSpan KeepSentFor = TimeSpan.FromDays(7);

    // Several items can be saved at once, but each only by one save at a time: see CapturedWork.Writing.
    private readonly ConcurrentDictionary<Guid, byte[]> _waiting = [];
    private readonly List<T> _items = [];
    private long _version;

    // One that the rep began and has said nothing on. It is only kept once they do.
    private T? _started;

    // Unlike Changed, this also covers edits to existing drafts and changes made during a sync.
    internal long Version => Interlocked.Read(ref _version);

    internal override string Kind => kind;
    internal override IEnumerable<CapturedWork> Work => All;

    /// <summary>Latest first.</summary>
    public IEnumerable<T> All => _items.OrderByDescending(item => item.SavedAt ?? item.StartedAt);

    public IEnumerable<T> Unsent => All.Where(item => item.IsUnsent);

    /// <summary>What the next Sync sends, in the order in which the rep saved them.</summary>
    public IEnumerable<T> Ready => WorkToSend.Cast<T>();

    protected DateTimeOffset Now => timeProvider.GetLocalNow();

    internal override bool Has(CapturedWork work) => work is T;

    public override async Task OpenAsync(string repId)
    {
        (List<T> items, int unreadable) = await files.ReadAsync(repId);
        Close();
        _items.AddRange(items);
        Interlocked.Increment(ref _version);
        Unreadable = unreadable;
    }

    internal override Task<int> CountUnsentHereAsync() => files.CountUnsentAsync();

    public override void Close()
    {
        _items.Clear();
        Interlocked.Increment(ref _version);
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

        // A render can see the new in-memory values while the file is still being written.
        Interlocked.Increment(ref _version);
        string? before = Problem;
        _waiting[item.Id] = files.Serialize(item);

        // While one save runs, the rep types on. The next one then has everything since, so the others have nothing to do.
        await item.Writing.WaitAsync();
        try
        {
            if (_waiting.TryRemove(item.Id, out byte[]? content))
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
            item.Writing.Release();
            if (isNew || Problem != before)
                RaiseChanged();
        }
    }

    /// <summary>Saves something finished, so that the next Sync sends it.</summary>
    public async Task<bool> FinishAsync(T item)
    {
        bool isNew = item.SavedAt is null;
        bool isSaved = await MakeReadyAsync(item, SavedAtOf(item, Now));
        if (isNew && isSaved)
            RaiseCaptured(item);
        return isSaved;
    }

    public override async Task RequeueAsync(CapturedWork work)
    {
        if (work.State == WorkState.Refused)
            await MakeReadyAsync((T)work, work.SavedAt);
    }

    public override async Task EditAsync(CapturedWork work)
    {
        if (!work.CanEdit)
            return;

        work.State = WorkState.InProgress;
        await KeepAsync((T)work);
        RaiseChanged();
    }

    public override async Task DiscardAsync(CapturedWork work)
    {
        if (!work.CanDelete)
            return;

        await RemoveAsync((T)work);
        RaiseChanged();
    }

    internal override async Task<UploadResult> SendAsync(CapturedWork work, Func<Task<UploadResult>> send)
    {
        var item = (T)work;
        bool mayHaveArrived = item.MayHaveArrived;
        item.MayHaveArrived = true;
        if (!await KeepAsync(item))
        {
            item.MayHaveArrived = mayHaveArrived;
            Interlocked.Increment(ref _version);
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
        return result;
    }

    internal override async Task ForgetSentAsync()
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
        {
            (item.State, item.SavedAt, item.Refusal) = before;
            Interlocked.Increment(ref _version);
        }
        RaiseChanged();
        return isSaved;
    }

    private async Task RemoveAsync(T item)
    {
        await item.Writing.WaitAsync();
        try
        {
            _waiting.TryRemove(item.Id, out _);
            _items.Remove(item);
            Interlocked.Increment(ref _version);
            if (_started == item)
                _started = null;
            if (_waiting.IsEmpty)
                Problem = null;
            files.Delete(item);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // It is in the way of nothing, and is there again when the app starts.
        }
        finally
        {
            item.Writing.Release();
        }
    }

    /// <summary>When something counts as saved, now that the rep saves it.</summary>
    protected abstract DateTimeOffset SavedAtOf(T item, DateTimeOffset now);
}
