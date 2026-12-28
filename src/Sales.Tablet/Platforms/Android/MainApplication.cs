using Android.App;
using Android.Runtime;

namespace Sales.Tablet;

// A backup would put the customers' details in the user's Google account.
[Application(AllowBackup = false)]
public sealed class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
