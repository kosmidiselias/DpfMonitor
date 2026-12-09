using DpfMonitor.Core.Transport;
using Plugin.BLE;
using Plugin.BLE.Abstractions;
using Plugin.BLE.Abstractions.Contracts;
using Plugin.BLE.Abstractions.EventArgs;

namespace DpfMonitor.Transports;

/// <summary>
/// ELM327 over Bluetooth Low Energy (works on iOS and Android). Most BLE OBD dongles expose a UART-like service
/// (FFF0 / FFE0 / 18F0 or vendor-specific) with one notify and one write characteristic.
/// </summary>
public sealed class BleObdTransport : IObdTransport
{
    // Known UART-style services used by common ELM327 BLE adapters (Vgate, Veepeak, OBDLink CX, generic clones).
    private static readonly Guid[] PreferredServices =
    [
        Guid.Parse("0000fff0-0000-1000-8000-00805f9b34fb"),
        Guid.Parse("0000ffe0-0000-1000-8000-00805f9b34fb"),
        Guid.Parse("000018f0-0000-1000-8000-00805f9b34fb"),
        Guid.Parse("e7810a71-73ae-499d-8c15-faa9aef0c3f2"),
    ];

    // Standard GATT services that never carry the serial stream.
    private static readonly HashSet<Guid> IgnoredServices =
    [
        Guid.Parse("00001800-0000-1000-8000-00805f9b34fb"),
        Guid.Parse("00001801-0000-1000-8000-00805f9b34fb"),
        Guid.Parse("0000180a-0000-1000-8000-00805f9b34fb"),
        Guid.Parse("0000180f-0000-1000-8000-00805f9b34fb"),
    ];

    private readonly IAdapter _adapter = CrossBluetoothLE.Current.Adapter;
    private IDevice? _device;
    private readonly Guid _deviceId;
    private readonly string _name;
    private ICharacteristic? _write;
    private ICharacteristic? _notify;
    private int _chunkSize = 20;

    public BleObdTransport(IDevice device) : this(device.Id, device.Name) => _device = device;

    /// <summary>Reconnect to a previously used adapter by id (no scan needed, e.g. from CarPlay / Android Auto).</summary>
    public BleObdTransport(Guid deviceId, string? name)
    {
        _deviceId = deviceId;
        _name = string.IsNullOrWhiteSpace(name) ? "BLE adapter" : name;
        _adapter.DeviceConnectionLost += OnConnectionLost;
        _adapter.DeviceDisconnected += OnConnectionLost;
    }

    public string DisplayName => _name;
    public bool IsConnected { get; private set; }
    public event Action<byte[]>? DataReceived;
    public event Action<Exception?>? Disconnected;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        var parameters = new ConnectParameters(autoConnect: false, forceBleTransport: true);
        if (_device is null)
            _device = await _adapter.ConnectToKnownDeviceAsync(_deviceId, parameters, ct);
        else
            await _adapter.ConnectToDeviceAsync(_device, parameters, ct);
        var device = _device;

        if (DeviceInfo.Platform == DevicePlatform.Android)
        {
            try { _chunkSize = Math.Max(20, await device.RequestMtuAsync(185, ct) - 3); } catch { /* keep 20 */ }
        }

        var services = await device.GetServicesAsync(ct);
        var ordered = services
            .Where(s => !IgnoredServices.Contains(s.Id))
            .OrderBy(s => Array.IndexOf(PreferredServices, s.Id) is var i && i >= 0 ? i : int.MaxValue);

        foreach (var service in ordered)
        {
            var chars = await service.GetCharacteristicsAsync(ct);
            var notify = chars.FirstOrDefault(c => c.CanUpdate);
            var write = chars.FirstOrDefault(c => c.Properties.HasFlag(CharacteristicPropertyType.WriteWithoutResponse))
                        ?? chars.FirstOrDefault(c => c.CanWrite);
            if (notify is null || write is null) continue;

            _notify = notify;
            _write = write;
            if (write.Properties.HasFlag(CharacteristicPropertyType.WriteWithoutResponse))
                write.WriteType = CharacteristicWriteType.WithoutResponse;
            break;
        }

        if (_notify is null || _write is null)
        {
            await _adapter.DisconnectDeviceAsync(device);
            throw new InvalidOperationException("This Bluetooth device does not look like an OBD-II adapter (no serial characteristic found).");
        }

        _notify.ValueUpdated += OnValueUpdated;
        await _notify.StartUpdatesAsync(ct);
        IsConnected = true;
    }

    private void OnValueUpdated(object? sender, CharacteristicUpdatedEventArgs e)
    {
        var value = e.Characteristic.Value;
        if (value is { Length: > 0 }) DataReceived?.Invoke(value.ToArray());
    }

    public async Task WriteAsync(byte[] data, CancellationToken ct = default)
    {
        if (_write is null || !IsConnected) throw new InvalidOperationException("Not connected");
        for (int offset = 0; offset < data.Length; offset += _chunkSize)
        {
            var chunk = data.AsSpan(offset, Math.Min(_chunkSize, data.Length - offset)).ToArray();
            await _write.WriteAsync(chunk, ct);
        }
    }

    private void OnConnectionLost(object? sender, DeviceEventArgs e)
    {
        if (e.Device.Id != _deviceId || !IsConnected) return;
        IsConnected = false;
        Disconnected?.Invoke(e is DeviceErrorEventArgs err ? new IOException(err.ErrorMessage) : null);
    }

    public async Task DisconnectAsync()
    {
        IsConnected = false;
        try
        {
            if (_notify is not null)
            {
                _notify.ValueUpdated -= OnValueUpdated;
                await _notify.StopUpdatesAsync();
            }
        }
        catch { }
        try { if (_device is not null) await _adapter.DisconnectDeviceAsync(_device); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        _adapter.DeviceConnectionLost -= OnConnectionLost;
        _adapter.DeviceDisconnected -= OnConnectionLost;
        await DisconnectAsync();
    }
}
