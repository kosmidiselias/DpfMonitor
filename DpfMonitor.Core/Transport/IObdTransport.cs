namespace DpfMonitor.Core.Transport;

/// <summary>
/// A raw byte pipe to an ELM327-compatible adapter (BLE, Bluetooth Classic SPP, Wi-Fi, or simulator).
/// The ELM protocol layer (prompt handling, parsing) lives in <see cref="Elm.Elm327Client"/>.
/// </summary>
public interface IObdTransport : IAsyncDisposable
{
    string DisplayName { get; }
    bool IsConnected { get; }

    /// <summary>Raised on any thread whenever bytes arrive from the adapter.</summary>
    event Action<byte[]>? DataReceived;

    /// <summary>Raised when the link drops unexpectedly.</summary>
    event Action<Exception?>? Disconnected;

    Task ConnectAsync(CancellationToken ct = default);
    Task WriteAsync(byte[] data, CancellationToken ct = default);
    Task DisconnectAsync();
}
