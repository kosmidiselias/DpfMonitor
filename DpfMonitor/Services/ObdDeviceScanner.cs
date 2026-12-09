using DpfMonitor.Core.Simulation;
using DpfMonitor.Core.Transport;
using DpfMonitor.Transports;
using Plugin.BLE;
using Plugin.BLE.Abstractions.Contracts;

namespace DpfMonitor.Services;

public enum ObdDeviceKind { Simulator, Ble, Classic }

public sealed record ObdDeviceInfo(string Name, string Id, ObdDeviceKind Kind, int? Rssi, object? Native)
{
    public string KindLabel => Kind switch
    {
        ObdDeviceKind.Simulator => "Built-in demo – no vehicle needed",
        ObdDeviceKind.Ble => Rssi is { } r ? $"Bluetooth LE · {r} dBm" : "Bluetooth LE",
        _ => "Bluetooth Classic (paired)",
    };

    /// <summary>Names commonly used by ELM327 adapters, to float likely candidates to the top.</summary>
    public bool LooksLikeObd =>
        Kind != ObdDeviceKind.Ble ||
        new[] { "OBD", "ELM", "VLINK", "V-LINK", "VGATE", "ICAR", "VEEPEAK", "KONNWEI", "CX", "MX", "LX", "CARISTA", "IOS-VLINK", "ANDROID-VLINK" }
            .Any(k => Name.Contains(k, StringComparison.OrdinalIgnoreCase));
}

public sealed class ObdDeviceScanner
{
    public static ObdDeviceInfo Simulator { get; } = new("DPF Simulator", "sim", ObdDeviceKind.Simulator, null, null);

    public async Task<bool> EnsurePermissionsAsync()
    {
        var status = await Permissions.CheckStatusAsync<Permissions.Bluetooth>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<Permissions.Bluetooth>();
        return status == PermissionStatus.Granted;
    }

    public bool IsBluetoothOn => CrossBluetoothLE.Current.IsOn;

    private const string LastKindKey = "last.kind", LastIdKey = "last.id", LastNameKey = "last.name";

    /// <summary>Remembers the adapter that connected successfully, so car screens can reconnect without scanning.</summary>
    public void RememberLast(ObdDeviceInfo info)
    {
        Preferences.Default.Set(LastKindKey, info.Kind.ToString());
        Preferences.Default.Set(LastIdKey, info.Id);
        Preferences.Default.Set(LastNameKey, info.Name);
    }

    public string? LastDeviceName => Preferences.Default.Get<string?>(LastNameKey, null);

    /// <summary>Transport for the last adapter, or null if none was ever connected.</summary>
    public IObdTransport? CreateLastTransport()
    {
        var kindText = Preferences.Default.Get<string?>(LastKindKey, null);
        var id = Preferences.Default.Get<string?>(LastIdKey, null);
        var name = LastDeviceName;
        if (kindText is null || id is null || !Enum.TryParse<ObdDeviceKind>(kindText, out var kind)) return null;
        return kind switch
        {
            ObdDeviceKind.Simulator => CreateSimulator(),
            ObdDeviceKind.Ble when Guid.TryParse(id, out var guid) => new BleObdTransport(guid, name),
#if ANDROID
            ObdDeviceKind.Classic => GetClassicById(id),
#endif
            _ => null,
        };
    }

#if ANDROID
    private static IObdTransport? GetClassicById(string address)
    {
        var manager = (Android.Bluetooth.BluetoothManager?)Android.App.Application.Context
            .GetSystemService(Android.Content.Context.BluetoothService);
        var device = manager?.Adapter?.GetRemoteDevice(address);
        return device is null ? null : new ClassicSppTransport(device);
    }
#endif

    /// <summary>Lists paired Classic adapters (Android) then scans for BLE adapters, reporting each as found.</summary>
    public async Task ScanAsync(Action<ObdDeviceInfo> found, TimeSpan duration, CancellationToken ct)
    {
#if ANDROID
        foreach (var d in GetBondedClassicDevices()) found(d);
#endif
        var adapter = CrossBluetoothLE.Current.Adapter;
        var seen = new HashSet<Guid>();
        void OnDiscovered(object? s, Plugin.BLE.Abstractions.EventArgs.DeviceEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Device.Name) || !seen.Add(e.Device.Id)) return;
            found(new ObdDeviceInfo(e.Device.Name, e.Device.Id.ToString(), ObdDeviceKind.Ble, e.Device.Rssi, e.Device));
        }

        adapter.ScanTimeout = (int)duration.TotalMilliseconds;
        adapter.DeviceDiscovered += OnDiscovered;
        try
        {
            await adapter.StartScanningForDevicesAsync(cancellationToken: ct);
        }
        catch (OperationCanceledException) { }
        finally
        {
            adapter.DeviceDiscovered -= OnDiscovered;
            if (adapter.IsScanning) await adapter.StopScanningForDevicesAsync();
        }
    }

    public IObdTransport CreateTransport(ObdDeviceInfo info) => info.Kind switch
    {
        ObdDeviceKind.Simulator => CreateSimulator(),
        ObdDeviceKind.Ble => new BleObdTransport((IDevice)info.Native!),
#if ANDROID
        ObdDeviceKind.Classic => new ClassicSppTransport((Android.Bluetooth.BluetoothDevice)info.Native!),
#endif
        _ => throw new NotSupportedException($"{info.Kind} adapters are not supported on this platform."),
    };

    private static SimulatedElmTransport CreateSimulator()
    {
        var sim = new SimulatedElmTransport { RegenSpeed = 6 };
#if DEBUG
        // Dev/test hook: DPF_SIM_SOOT=99 starts the simulator close to an automatic regeneration.
        if (double.TryParse(Environment.GetEnvironmentVariable("DPF_SIM_SOOT"), System.Globalization.CultureInfo.InvariantCulture, out var soot))
            sim.SootPercent = soot;
#endif
        return sim;
    }

#if ANDROID
    private static IEnumerable<ObdDeviceInfo> GetBondedClassicDevices()
    {
        var manager = (Android.Bluetooth.BluetoothManager?)Android.App.Application.Context
            .GetSystemService(Android.Content.Context.BluetoothService);
        var bonded = manager?.Adapter?.BondedDevices;
        if (bonded is null) yield break;
        foreach (var d in bonded)
        {
            // Skip BLE-only devices: they are found by the BLE scan.
            if (d.Type == Android.Bluetooth.BluetoothDeviceType.Le) continue;
            yield return new ObdDeviceInfo(d.Name ?? d.Address ?? "Unknown", d.Address ?? "", ObdDeviceKind.Classic, null, d);
        }
    }
#endif
}
