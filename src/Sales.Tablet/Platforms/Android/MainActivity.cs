using Android.App;
using Android.Content;
using Android.Content.PM;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
        ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public sealed class MainActivity : MauiAppCompatActivity;

/// <summary>Receives the rep back from the sign-in page.</summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = TabletSettings.RedirectScheme)]
public sealed class SignInCallbackActivity : WebAuthenticatorCallbackActivity;
