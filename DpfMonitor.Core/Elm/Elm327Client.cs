using System.Text;
using DpfMonitor.Core.Transport;

namespace DpfMonitor.Core.Elm;

/// <summary>
/// Command/response client for ELM327-compatible adapters. Serialises commands, waits for the '&gt;' prompt,
/// and parses OBD-II / UDS responses.
/// </summary>
public sealed class Elm327Client : IAsyncDisposable
{
    private readonly IObdTransport _transport;
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly StringBuilder _buffer = new();
    private readonly object _bufferLock = new();
    private TaskCompletionSource<string>? _pending;
    private string? _currentHeader;

    public Elm327Client(IObdTransport transport)
    {
        _transport = transport;
        _transport.DataReceived += OnData;
    }

    public IObdTransport Transport => _transport;
    public string? AdapterVersion { get; private set; }
    public string? ProtocolDescription { get; private set; }

    /// <summary>Protocol to use. Auto lets the adapter search, then falls back to trying each protocol in turn.</summary>
    public ObdProtocol PreferredProtocol { get; set; } = ObdProtocol.Auto;

    /// <summary>The protocol the vehicle actually answered on (valid after <see cref="InitializeAsync"/>).</summary>
    public ObdProtocol Protocol { get; private set; } = ObdProtocol.Auto;
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Optional diagnostics hook: (direction, text).</summary>
    public event Action<string, string>? Trace;

    private void OnData(byte[] data)
    {
        string? complete = null;
        TaskCompletionSource<string>? tcs;
        lock (_bufferLock)
        {
            _buffer.Append(Encoding.ASCII.GetString(data));
            var text = _buffer.ToString();
            var idx = text.IndexOf('>');
            if (idx >= 0)
            {
                complete = text[..idx];
                _buffer.Clear();
                if (idx + 1 < text.Length) _buffer.Append(text[(idx + 1)..]);
            }
            tcs = _pending;
        }
        if (complete is not null)
        {
            Trace?.Invoke("<", complete.Replace('\r', '|'));
            tcs?.TrySetResult(complete);
        }
    }

    /// <summary>Sends any command (AT or hex) and returns the raw text before the prompt.</summary>
    public async Task<string> SendRawAsync(string command, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        await _commandLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_bufferLock)
            {
                _buffer.Clear();
                _pending = tcs;
            }

            Trace?.Invoke(">", command);
            await _transport.WriteAsync(Encoding.ASCII.GetBytes(command + "\r"), ct).ConfigureAwait(false);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout ?? DefaultTimeout);
            await using var reg = cts.Token.Register(() => tcs.TrySetCanceled());
            try
            {
                return await tcs.Task.ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"No prompt from adapter after '{command}'");
            }
        }
        finally
        {
            lock (_bufferLock) _pending = null;
            _commandLock.Release();
        }
    }

    /// <summary>
    /// Resets and configures the adapter and connects to the vehicle. With <see cref="PreferredProtocol"/> = Auto the
    /// adapter's own search is used first; if that fails (some clones are unreliable at it, especially on K-line), every
    /// OBD-II protocol is tried explicitly.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        // Some clones need a moment and a bare CR to wake up / flush.
        try { await SendRawAsync("", TimeSpan.FromSeconds(1), ct); } catch (TimeoutException) { }

        var reset = await SendRawAsync("ATZ", TimeSpan.FromSeconds(5), ct);
        AdapterVersion = ElmResponseParser.CleanLines(reset, "ATZ").LastOrDefault();

        foreach (var cmd in new[] { "ATE0", "ATL0", "ATS0", "ATH0", "ATAT1" })
            await SendRawAsync(cmd, ct: ct);

        string? lastError;
        if (PreferredProtocol == ObdProtocol.Auto)
        {
            lastError = await TryProtocolAsync("ATSP0", ct);
            if (lastError is not null)
            {
                foreach (var p in ObdProtocols.SearchOrder)
                {
                    // AT TP = "try protocol": like SP but the adapter may keep searching if it fails.
                    lastError = await TryProtocolAsync($"ATTP{(int)p}", ct);
                    if (lastError is null) break;
                }
            }
        }
        else
        {
            lastError = await TryProtocolAsync($"ATSP{(int)PreferredProtocol}", ct);
        }

        if (lastError is not null)
        {
            var which = PreferredProtocol == ObdProtocol.Auto ? "any OBD-II protocol" : PreferredProtocol.DisplayName();
            throw new InvalidOperationException(
                $"Vehicle did not answer on {which} ({lastError}). Is the ignition on? " +
                (PreferredProtocol == ObdProtocol.Auto ? "" : "Try 'Automatic' in the Profile tab."));
        }

        var dpn = await SendRawAsync("ATDPN", ct: ct);
        Protocol = ObdProtocols.ParseDpn(ElmResponseParser.CleanLines(dpn, "ATDPN").FirstOrDefault())
                   ?? (PreferredProtocol != ObdProtocol.Auto ? PreferredProtocol : ObdProtocol.Auto);
        var dp = await SendRawAsync("ATDP", ct: ct);
        ProtocolDescription = ElmResponseParser.CleanLines(dp, "ATDP").FirstOrDefault() ?? Protocol.DisplayName();
        _currentHeader = Protocol.FunctionalHeader();
    }

    /// <summary>Selects a protocol and sends the 0100 probe. Returns null on success, else the reason.</summary>
    private async Task<string?> TryProtocolAsync(string selectCommand, CancellationToken ct)
    {
        await SendRawAsync(selectCommand, ct: ct);
        // The first request triggers bus init / search: K-line 5-baud init alone takes ~3 s, a full search ~15 s.
        string probe;
        try
        {
            probe = await SendRawAsync("0100", TimeSpan.FromSeconds(selectCommand == "ATSP0" ? 20 : 8), ct);
        }
        catch (TimeoutException)
        {
            return "no response";
        }
        var result = ElmResponseParser.Parse(probe, [0x41, 0x00], "0100");
        return result.IsOk ? null : result.Error ?? result.Status.ToString();
    }

    public async Task<double?> ReadBatteryVoltageAsync(CancellationToken ct = default)
    {
        var raw = await SendRawAsync("ATRV", ct: ct);
        var line = ElmResponseParser.CleanLines(raw, "ATRV").FirstOrDefault()?.TrimEnd('V');
        return double.TryParse(line, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>
    /// Sets the transmit header. Formats: 3 hex digits = 11-bit CAN ID (7E0), 6 = K-line / J1850 header bytes (8110F1),
    /// 8 = 29-bit CAN ID (18DA10F1, sent as AT CP + AT SH so it also works on v1.x adapters).
    /// Null restores the functional OBD header for the current protocol.
    /// </summary>
    public async Task SetHeaderAsync(string? header, CancellationToken ct = default)
    {
        header = string.IsNullOrWhiteSpace(header) ? Protocol.FunctionalHeader() : header.Replace(" ", "").ToUpperInvariant();
        if (header == _currentHeader) return;
        if (header.Length == 8)
        {
            await SendRawAsync("ATCP" + header[..2], ct: ct);
            await SendRawAsync("ATSH" + header[2..], ct: ct);
        }
        else
        {
            await SendRawAsync("ATSH" + header, ct: ct);
        }
        _currentHeader = header;
    }

    /// <summary>
    /// Sends a hex request (e.g. "010C", "22F190", "31010123") and returns the payload after the positive-response prefix.
    /// </summary>
    /// <param name="echoedBytes">How many request bytes after the service id the ECU echoes back (1 for mode 01 PIDs, 2 for DIDs, 3 for routine control).</param>
    public async Task<ObdResponse> QueryAsync(string request, int echoedBytes = 1, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        request = request.Replace(" ", "").ToUpperInvariant();
        string raw;
        try
        {
            raw = await SendRawAsync(request, timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            return ObdResponse.Fail(ObdResponseStatus.Timeout, "", ex.Message);
        }
        return ElmResponseParser.Parse(raw, ElmResponseParser.ExpectedPrefixFor(request, echoedBytes), request);
    }

    public async ValueTask DisposeAsync()
    {
        _transport.DataReceived -= OnData;
        await _transport.DisposeAsync();
        _commandLock.Dispose();
    }
}
