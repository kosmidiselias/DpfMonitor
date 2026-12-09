using Android.Bluetooth;
using DpfMonitor.Core.Transport;
using Java.Util;

namespace DpfMonitor.Transports;

/// <summary>
/// ELM327 over Bluetooth Classic (SPP/RFCOMM) – the most common cheap adapters. Android only:
/// iOS does not allow third-party apps to use SPP. The adapter must be paired in Android settings first (PIN usually 1234 or 0000).
/// </summary>
public sealed class ClassicSppTransport : IObdTransport
{
    private static readonly UUID SppUuid = UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;
    private readonly BluetoothDevice _device;
    private BluetoothSocket? _socket;
    private CancellationTokenSource? _readCts;

    public ClassicSppTransport(BluetoothDevice device) => _device = device;

    public string DisplayName => _device.Name ?? _device.Address ?? "Bluetooth adapter";
    public bool IsConnected => _socket?.IsConnected == true;
    public event Action<byte[]>? DataReceived;
    public event Action<Exception?>? Disconnected;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        var manager = (BluetoothManager?)Android.App.Application.Context.GetSystemService(Android.Content.Context.BluetoothService);
        manager?.Adapter?.CancelDiscovery();

        _socket = _device.CreateRfcommSocketToServiceRecord(SppUuid)
                  ?? throw new InvalidOperationException("Could not create RFCOMM socket");
        try
        {
            await _socket.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(12), ct);
        }
        catch
        {
            // Fallback used by many clones that do not publish an SDP record.
            _socket.Close();
            var method = _device.Class.GetMethod("createRfcommSocket", Java.Lang.Integer.Type!);
            _socket = (BluetoothSocket?)method?.Invoke(_device, 1)
                      ?? throw new InvalidOperationException("Could not connect to the adapter");
            await _socket.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(12), ct);
        }

        _readCts = new CancellationTokenSource();
        _ = Task.Run(() => ReadLoop(_readCts.Token));
    }

    private async Task ReadLoop(CancellationToken ct)
    {
        var buffer = new byte[512];
        try
        {
            var stream = _socket!.InputStream!;
            while (!ct.IsCancellationRequested)
            {
                var n = await stream.ReadAsync(buffer, ct);
                if (n <= 0) break;
                DataReceived?.Invoke(buffer.AsSpan(0, n).ToArray());
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Disconnected?.Invoke(ex);
            return;
        }
        catch { return; }
        if (!ct.IsCancellationRequested) Disconnected?.Invoke(null);
    }

    public async Task WriteAsync(byte[] data, CancellationToken ct = default)
    {
        var stream = _socket?.OutputStream ?? throw new InvalidOperationException("Not connected");
        await stream.WriteAsync(data, ct);
        await stream.FlushAsync(ct);
    }

    public Task DisconnectAsync()
    {
        _readCts?.Cancel();
        try { _socket?.Close(); } catch { }
        _socket = null;
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();
}
