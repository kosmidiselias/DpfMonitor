using CarPlay;
using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Services;
using DpfMonitor.Services;
using Foundation;
using UIKit;

namespace DpfMonitor.Platforms.iOS.CarPlay;

/// <summary>
/// CarPlay "driving task" UI: a read-only DPF status screen plus a Connect button.
/// Forced regeneration is intentionally NOT offered on the car screen – it needs the phone's safety checklist.
/// </summary>
[Register("CarPlaySceneDelegate")]
public sealed class CarPlaySceneDelegate : CPTemplateApplicationSceneDelegate
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    private CPInterfaceController? _interface;
    private CPInformationTemplate? _template;
    private VehicleSession? _session;
    private DateTime _lastRefresh = DateTime.MinValue;
    private bool _connecting;

    public override void DidConnect(CPTemplateApplicationScene templateApplicationScene, CPInterfaceController interfaceController)
    {
        _interface = interfaceController;
        _session = IPlatformApplication.Current?.Services.GetService<VehicleSession>();

        var state = _session is null ? new CarDisplayState(false, false, "Starting…", []) : CarDisplay.Build(_session);
        _template = new CPInformationTemplate("DPF Monitor", CPInformationTemplateLayout.TwoColumn, Items(state), Actions(state));
        _interface.SetRootTemplate(_template, false, (_, _) => { });

        if (_session is not null)
        {
            _session.Updated += OnUpdated;
            _session.StateChanged += OnStateChanged;
            _session.RegenStarted += OnRegenStarted;
            _session.RegenEnded += OnRegenEnded;
        }
    }

    public override void DidDisconnect(CPTemplateApplicationScene templateApplicationScene, CPInterfaceController interfaceController)
    {
        if (_session is not null)
        {
            _session.Updated -= OnUpdated;
            _session.StateChanged -= OnStateChanged;
            _session.RegenStarted -= OnRegenStarted;
            _session.RegenEnded -= OnRegenEnded;
        }
        _interface = null;
        _template = null;
    }

    private void OnUpdated(MonitorUpdate _)
    {
        if (DateTime.UtcNow - _lastRefresh < RefreshInterval) return;
        _lastRefresh = DateTime.UtcNow;
        MainThread.BeginInvokeOnMainThread(Refresh);
    }

    private void OnStateChanged() => MainThread.BeginInvokeOnMainThread(Refresh);

    private void Refresh()
    {
        if (_template is null || _session is null) return;
        var state = CarDisplay.Build(_session);
        _template.Items = Items(state);
        _template.Actions = Actions(state);
    }

    private static CPInformationItem[] Items(CarDisplayState state) =>
        state.Lines.Take(10).Select(l => new CPInformationItem(l.Title, l.Value)).ToArray();

    private CPTextButton[] Actions(CarDisplayState state)
    {
        if (state.Connected || _session is null) return [];
        return
        [
            new CPTextButton(_connecting ? "Connecting…" : "Connect adapter", CPTextButtonStyle.Confirm, button => { _ = ConnectAsync(); }),
        ];
    }

    private async Task ConnectAsync()
    {
        if (_connecting || IPlatformApplication.Current?.Services is not { } services) return;
        _connecting = true;
        Refresh();
        var message = await CarDisplay.ConnectLastAsync(services);
        _connecting = false;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Refresh();
            if (_session?.State != ConnectionState.Connected) ShowAlert(message);
        });
    }

    private void OnRegenStarted(RegenState s) =>
        MainThread.BeginInvokeOnMainThread(() => ShowAlert("DPF regeneration started – avoid switching off the engine"));

    private void OnRegenEnded(RegenState s) =>
        MainThread.BeginInvokeOnMainThread(() => ShowAlert("DPF regeneration finished"));

    private void ShowAlert(string text)
    {
        if (_interface is null) return;
        var alert = new CPAlertTemplate([text], [new CPAlertAction("OK", CPAlertActionStyle.Default, _ => _interface?.DismissTemplate(true, (_, _) => { }))]);
        _interface.PresentTemplate(alert, true, (_, _) => { });
        // Auto-dismiss so the driver never has to touch it.
        _ = Task.Delay(TimeSpan.FromSeconds(6)).ContinueWith(_ =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_interface?.PresentedTemplate == alert) _interface.DismissTemplate(true, (_, _) => { });
            }));
    }
}
