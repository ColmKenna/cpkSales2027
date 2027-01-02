using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

public sealed class SnapshotFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("tablet").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Should_SaveADay_When_TheScreensThreadIsBusy()
    {
        var files = new SnapshotFiles(new TabletSettings(
            new Uri("https://identity.test/"), new Uri("https://api.test/"), new Uri("https://website.test/"), _folder));
        byte[] content = new byte[4 * 1024 * 1024];
        content[^1] = 1;
        var screen = new BusyScreen();
        SynchronizationContext? before = SynchronizationContext.Current;
        Task saving;
        SynchronizationContext.SetSynchronizationContext(screen);
        try
        {
            saving = files.SaveAsync("rep", content, TestContext.Current.CancellationToken);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        string path = await FindSavedAsync();
        screen.Release();
        await saving;

        Assert.Equal(content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    /// <summary>Waits for the file that replaces the earlier day, which is there only once all of it is on the disk.</summary>
    private async Task<string> FindSavedAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            if (Directory.GetFiles(_folder, "*.json", SearchOption.AllDirectories) is [string path])
                return path;
            await Task.Delay(10, timeout.Token);
        }
    }

    /// <summary>The thread that draws the app's screen, which does nothing else until it is released.</summary>
    private sealed class BusyScreen : SynchronizationContext
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.SetResult();

        public override void Post(SendOrPostCallback d, object? state) => _ = RunAsync(d, state);

        private async Task RunAsync(SendOrPostCallback d, object? state)
        {
            await _released.Task.ConfigureAwait(false);
            d(state);
        }
    }
}
