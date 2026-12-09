using AndroidX.Car.App;
using AndroidX.Car.App.Model;
using AndroidX.Lifecycle;
using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Services;
using DpfMonitor.Services;
using CarAction = AndroidX.Car.App.Model.Action;

// ListTemplate title/header-action/action-strip setters are deprecated in favour of Header (Car API 7+),
// but they work on every Android Auto host, so they are kept for compatibility.
#pragma warning disable CS0618
#nullable disable warnings

namespace DpfMonitor.Platforms.Android.AndroidAuto;

/// <summary>
/// Read-only DPF status list on the car display, with a Connect action.
/// Forced regeneration is intentionally NOT offered here – it needs the phone's safety checklist.
/// </summary>
public sealed class DpfCarScreen : Screen, ILifecycleEventObserver
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);
    private readonly VehicleSession? _session;
    private DateTime _lastRefresh = DateTime.MinValue;
    private bool _connecting;

    public DpfCarScreen(CarContext carContext) : base(carContext)
    {
        _session = IPlatformApplication.Current?.Services.GetService<VehicleSession>();
        if (_session is not null)
        {
            _session.Updated += OnUpdated;
            _session.StateChanged += OnStateChanged;
            _session.RegenStarted += OnRegenStarted;
            _session.RegenEnded += OnRegenEnded;
        }
        Lifecycle.AddObserver(this);
    }

    public override ITemplate OnGetTemplate()
    {
        var state = _session is null ? new CarDisplayState(false, false, "Starting…", [new("Status", "Starting…")]) : CarDisplay.Build(_session);

        var list = new ItemList.Builder();
        foreach (var line in state.Lines.Take(6)) // hosts typically show at most 6 rows
            list.AddItem(new Row.Builder().SetTitle(line.Title).AddText(line.Value).Build());

        var builder = new ListTemplate.Builder()
            .SetSingleList(list.Build())
            .SetTitle(state.RegenActive ? "DPF · regenerating" : "DPF Monitor")
            .SetHeaderAction(CarAction.AppIcon);

        if (!state.Connected && _session is not null)
        {
            var connect = new CarAction.Builder()
                .SetTitle(_connecting ? "Connecting…" : "Connect")
                .SetOnClickListener(new ClickListener(() => _ = ConnectAsync()))
                .Build();
            builder.SetActionStrip(new ActionStrip.Builder().AddAction(connect).Build());
        }

        return builder.Build();
    }

    private async Task ConnectAsync()
    {
        if (_connecting || IPlatformApplication.Current?.Services is not { } services) return;
        _connecting = true;
        Invalidate();
        var message = await CarDisplay.ConnectLastAsync(services);
        _connecting = false;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Toast(message);
            Invalidate();
        });
    }

    private void OnUpdated(MonitorUpdate _)
    {
        // Car hosts throttle template updates; refreshing every couple of seconds is plenty for a glance view.
        if (DateTime.UtcNow - _lastRefresh < RefreshInterval) return;
        _lastRefresh = DateTime.UtcNow;
        MainThread.BeginInvokeOnMainThread(Invalidate);
    }

    private void OnStateChanged() => MainThread.BeginInvokeOnMainThread(Invalidate);

    private void OnRegenStarted(RegenState s) =>
        MainThread.BeginInvokeOnMainThread(() => Toast("DPF regeneration started – avoid switching off the engine"));

    private void OnRegenEnded(RegenState s) =>
        MainThread.BeginInvokeOnMainThread(() => Toast("DPF regeneration finished"));

    private void Toast(string text) => CarToast.MakeText(CarContext, text, CarToast.LengthLong).Show();

    public void OnStateChanged(ILifecycleOwner source, Lifecycle.Event e)
    {
        if (e != Lifecycle.Event.OnDestroy || _session is null) return;
        _session.Updated -= OnUpdated;
        _session.StateChanged -= OnStateChanged;
        _session.RegenStarted -= OnRegenStarted;
        _session.RegenEnded -= OnRegenEnded;
    }

    private sealed class ClickListener(System.Action onClick) : Java.Lang.Object, IOnClickListener
    {
        public void OnClick() => onClick();
    }
}
