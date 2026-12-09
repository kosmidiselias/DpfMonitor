using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DpfMonitor.Services;

namespace DpfMonitor.ViewModels;

public partial class ConnectViewModel : ObservableObject
{
    private readonly ObdDeviceScanner _scanner;
    private readonly VehicleSession _session;
    private CancellationTokenSource? _scanCts;

    public ConnectViewModel(ObdDeviceScanner scanner, VehicleSession session)
    {
        _scanner = scanner;
        _session = session;
        Devices.Add(ObdDeviceScanner.Simulator);
        _session.StateChanged += () => MainThread.BeginInvokeOnMainThread(RefreshState);
        RefreshState();
#if DEBUG
        // Dev/test hook: launch with env DPF_AUTOCONNECT=sim to connect to the simulator on start.
        if (Environment.GetEnvironmentVariable("DPF_AUTOCONNECT") == "sim")
            MainThread.BeginInvokeOnMainThread(async () => { await Task.Delay(500); await ConnectAsync(ObdDeviceScanner.Simulator); });
#endif
    }

    public ObservableCollection<ObdDeviceInfo> Devices { get; } = new();

    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; } = "Plug the adapter into the OBD-II port, switch the ignition on, then scan.";
    [ObservableProperty] public partial string ConnectedText { get; set; } = "";

    private void RefreshState()
    {
        IsConnected = _session.State == ConnectionState.Connected;
        ConnectedText = IsConnected
            ? $"Connected to {_session.AdapterName}\n{_session.AdapterVersion} · {_session.Protocol}"
            : "";
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsScanning)
        {
            _scanCts?.Cancel();
            return;
        }

        if (!await _scanner.EnsurePermissionsAsync())
        {
            StatusText = "Bluetooth permission is required to find the adapter. Enable it in system settings.";
            return;
        }
        if (!_scanner.IsBluetoothOn)
        {
            StatusText = "Bluetooth is off. Turn it on and scan again.";
            return;
        }

        for (int i = Devices.Count - 1; i >= 0; i--)
            if (Devices[i].Kind != ObdDeviceKind.Simulator) Devices.RemoveAt(i);

        IsScanning = true;
        StatusText = "Scanning for adapters…";
        _scanCts = new CancellationTokenSource();
        try
        {
            await _scanner.ScanAsync(d => MainThread.BeginInvokeOnMainThread(() => AddDevice(d)), TimeSpan.FromSeconds(12), _scanCts.Token);
            StatusText = Devices.Count > 1
                ? "Tap your adapter to connect. Likely OBD adapters are listed first."
                : "No adapters found. Classic (non-BLE) adapters must be paired in system Bluetooth settings first; iPhone needs a BLE adapter.";
        }
        catch (Exception ex)
        {
            StatusText = $"Scan failed: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void AddDevice(ObdDeviceInfo d)
    {
        if (Devices.Any(x => x.Id == d.Id && x.Kind == d.Kind)) return;
        // Simulator stays first; then likely-OBD devices; then others.
        var index = d.LooksLikeObd ? Devices.TakeWhile(x => x.LooksLikeObd).Count() : Devices.Count;
        Devices.Insert(Math.Max(1, index), d);
    }

    [RelayCommand]
    private async Task ConnectAsync(ObdDeviceInfo? device)
    {
        if (device is null || IsBusy) return;
        _scanCts?.Cancel();
        IsBusy = true;
        StatusText = $"Connecting to {device.Name}… (protocol detection can take up to a minute on older K-line cars)";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); // full protocol fallback search
            await _session.ConnectAsync(_scanner.CreateTransport(device), cts.Token);
            _scanner.RememberLast(device);
            StatusText = "Connected.";
            var route = "//dashboard";
#if DEBUG
            // Dev/test hook: DPF_START_TAB=emissions opens another tab after connecting.
            if (Environment.GetEnvironmentVariable("DPF_START_TAB") is { Length: > 0 } tab) route = "//" + tab;
#endif
            await Shell.Current.GoToAsync(route);
        }
        catch (Exception ex)
        {
            StatusText = $"Could not connect: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        await _session.DisconnectAsync();
        StatusText = "Disconnected.";
    }
}
