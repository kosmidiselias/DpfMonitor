using Android.App;
using Android.Content;
using Android.Content.PM;
using AndroidX.Car.App;
using AndroidX.Car.App.Validation;

namespace DpfMonitor.Platforms.Android.AndroidAuto;

/// <summary>
/// Android Auto entry point (Car App Library). Android Auto only lists apps in supported categories;
/// for personal use enable "Unknown sources" in Android Auto's developer settings.
/// </summary>
[Service(Exported = true, Label = "DPF Monitor")]
[IntentFilter(["androidx.car.app.CarAppService"], Categories = ["androidx.car.app.category.IOT"])]
public sealed class DpfCarAppService : CarAppService
{
    public override HostValidator CreateHostValidator()
    {
        var debuggable = (ApplicationInfo!.Flags & ApplicationInfoFlags.Debuggable) != 0;
        return debuggable
            ? HostValidator.AllowAllHostsValidator!
            : new HostValidator.Builder(ApplicationContext!)
                .AddAllowedHosts(Resource.Array.hosts_allowlist_sample)! // Google's Android Auto / AAOS hosts, shipped with the library
                .Build()!;
    }

    public override Session OnCreateSession() => new DpfCarSession();
}

public sealed class DpfCarSession : Session
{
    public override Screen OnCreateScreen(Intent? intent) => new DpfCarScreen(CarContext!);
}
