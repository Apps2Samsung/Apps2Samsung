using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Apps2Samsung.Mobile.Services;

namespace Apps2Samsung.Mobile;

// apps2samsung:// install links (#1066): a browser or another app hands them to this activity.
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "apps2samsung")]
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        InstallLinkInbox.Deliver(Intent?.DataString);
    }

    // The native controls' colour roles point at the app's attributes (Resources/values/styles.xml):
    // fill them with the app's colours, or with "Use system theme" on the phone's Material You
    // colours (Android 12+) with a page-coloured status bar (values-v31/styles.xml). MAUI sets the
    // splash theme and then its Material 3 theme, so this runs for each. The application's theme
    // gets the same colours, for anything built on the application context.
    public override void SetTheme(int resid)
    {
        base.SetTheme(resid);
        var system = MobileSettings.UseSystemTheme;
        var colors = system ? Resource.Style.SystemColors : Resource.Style.AppColors;
        if (system && Google.Android.Material.Color.DynamicColors.IsDynamicColorAvailable)
            Theme?.ApplyStyle(Resource.Style.ThemeOverlay_Material3_DynamicColors_DayNight, true); // the roles the app doesn't set (text colours etc.)
        Theme?.ApplyStyle(colors, true);
        Application?.Theme?.ApplyStyle(colors, true);
        if (system && OperatingSystem.IsAndroidVersionAtLeast(31))
            Theme?.ApplyStyle(Resource.Style.StatusBarOverlay, true);
    }

    // SingleTop: a link while the app runs comes here instead of a new activity.
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        InstallLinkInbox.Deliver(intent?.DataString);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        LocalFilePicker.OnActivityResult(requestCode, resultCode, data);
    }
}
