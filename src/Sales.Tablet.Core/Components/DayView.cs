using Microsoft.AspNetCore.Components;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Components;

/// <summary>
///     Something that shows part of the day, and draws itself again whenever the day changes. Blazor doesn't do that for
///     a component without parameters when only its parent is drawn again.
/// </summary>
public abstract class DayView : ComponentBase, IDisposable
{
    [Inject] protected TabletDay Day { get; set; } = null!;

    protected override void OnInitialized() => Day.Changed += Refresh;

    private void Refresh() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Day.Changed -= Refresh;
        GC.SuppressFinalize(this);
    }
}
