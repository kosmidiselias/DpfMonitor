using System.Text;
using DpfMonitor.Core.Elm;
using DpfMonitor.Core.Transport;

namespace DpfMonitor.Core.Simulation;

/// <summary>
/// An in-process fake ELM327 + diesel engine ECU, so the app can be demonstrated and tested without a car.
/// Soot accumulates over time; a passive/active regen starts automatically at 100% or on a UDS routine request.
/// </summary>
public sealed class SimulatedElmTransport : IObdTransport
{
    private readonly object _gate = new();
    private readonly DateTime _t0 = DateTime.UtcNow;
    private DateTime _lastTick = DateTime.UtcNow;
    private bool _echo = true, _spaces = true, _headers;
    private string _session = "01";
    private ObdProtocol? _selected;
    private string? _header;
    private string? _priority;

    public string DisplayName => "Simulator";
    public bool IsConnected { get; private set; }
    public event Action<byte[]>? DataReceived;
    public event Action<Exception?>? Disconnected;

    // Vehicle state
    public double SootPercent { get; set; } = 78;
    public bool Regenerating { get; private set; }
    public bool RegenForced { get; private set; }
    public double KmSinceRegen { get; private set; } = 212;
    /// <summary>Time compression for soot burn-off (higher = faster demo).</summary>
    public double RegenSpeed { get; set; } = 1.0;

    // Emissions
    public bool MilOn { get; set; }
    public int DtcCount { get; set; }
    /// <summary>PID 01 byte D: incomplete engine monitors (bit6 = particulate filter, bit1 = NOx/SCR …).</summary>
    public byte IncompleteMonitors { get; set; }
    public double ScrEfficiency { get; set; } = 0.88;
    public double AdBlueLevel { get; set; } = 62;
    public TimeSpan ResponseDelay { get; set; } = TimeSpan.FromMilliseconds(15);

    /// <summary>The protocol the simulated vehicle speaks.</summary>
    public ObdProtocol VehicleProtocol { get; set; } = ObdProtocol.Can11Bit500k;

    /// <summary>Simulates a clone adapter whose AT SP 0 auto-search fails (explicit protocols still work).</summary>
    public bool AutoSearchBroken { get; set; }

    /// <summary>Header the ECU expects for physical (manufacturer) requests on the current protocol.</summary>
    private string EngineHeader => VehicleProtocol.Family() switch
    {
        ProtocolFamily.Can11 => "7E0",
        ProtocolFamily.Can29 => "18DA10F1",
        ProtocolFamily.Kwp2000 => "8110F1",
        _ => "-",
    };

    private string CurrentHeader => _priority is not null && _header is { Length: 6 } ? _priority + _header : _header ?? VehicleProtocol.FunctionalHeader();

    private bool BusOk => _selected == ObdProtocol.Auto ? !AutoSearchBroken : _selected == VehicleProtocol;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        Disconnected?.Invoke(null);
        return Task.CompletedTask;
    }

    public async Task WriteAsync(byte[] data, CancellationToken ct = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Simulator not connected");
        var cmd = Encoding.ASCII.GetString(data).Trim().Replace(" ", "").ToUpperInvariant();
        string reply;
        lock (_gate)
        {
            Tick();
            reply = Handle(cmd);
        }
        await Task.Delay(ResponseDelay, ct);
        var text = (_echo ? cmd + "\r" : "") + reply + "\r\r>";
        DataReceived?.Invoke(Encoding.ASCII.GetBytes(text));
    }

    private double Seconds => (DateTime.UtcNow - _t0).TotalSeconds;
    private double Rpm => Regenerating && RegenForced ? 1050 + Wobble(15) : 790 + Wobble(25);
    private double Maf => Rpm / 790 * 11 + Wobble(0.6);
    private double DeltaP => (0.05 + 0.0012 * SootPercent) * Maf + Wobble(0.05);
    private double InletTemp => Regenerating ? 590 + Wobble(15) : 190 + Wobble(5);
    private double OutletTemp => Regenerating ? 640 + Wobble(20) : 175 + Wobble(5);
    private double Wobble(double amplitude) => Math.Sin(Seconds * 1.7) * amplitude;

    private void Tick()
    {
        var now = DateTime.UtcNow;
        var dt = (now - _lastTick).TotalSeconds;
        _lastTick = now;
        if (Regenerating)
        {
            SootPercent -= dt * 0.8 * RegenSpeed;
            if (SootPercent <= 5)
            {
                SootPercent = 5;
                Regenerating = RegenForced = false;
                KmSinceRegen = 0;
            }
        }
        else
        {
            SootPercent += dt * 0.02;
            if (SootPercent >= 100) Regenerating = true;
        }
    }

    private string Handle(string cmd)
    {
        if (cmd.Length == 0) return "";
        if (cmd.StartsWith("AT", StringComparison.Ordinal)) return HandleAt(cmd[2..]);
        if (!cmd.All(Uri.IsHexDigit) || cmd.Length % 2 != 0) return "?";
        if (!BusOk)
            return VehicleProtocol.IsCan() ? "UNABLE TO CONNECT" : "BUS INIT: ...ERROR";

        var req = Convert.FromHexString(cmd);
        // Manufacturer (physical) requests only reach the engine ECU when addressed to it.
        if (req[0] is 0x10 or 0x21 or 0x22 or 0x27 or 0x31 or 0x3E && CurrentHeader != EngineHeader)
            return "NO DATA";
        return req[0] switch
        {
            0x01 when req.Length >= 2 => Mode01(req[1]),
            0x22 when req.Length >= 3 => Mode22(req[1] << 8 | req[2]),
            // KWP2000 ReadDataByLocalIdentifier 21 F1 → soot load %
            0x21 when req.Length >= 2 && req[1] == 0xF1 => Format([0x61, 0xF1, (byte)Math.Clamp(SootPercent, 0, 255)]),
            0x10 when req.Length >= 2 => SetSession(req[1]),
            0x3E => Format([0x7E, 0x00]),
            0x31 when req.Length >= 4 => Routine(req),
            0x27 => Format([0x7F, 0x27, 0x11]),
            _ => Format([0x7F, req[0], 0x11]),
        };
    }

    private string HandleAt(string at)
    {
        switch (at)
        {
            case "Z":
                _echo = true; _spaces = true; _headers = false;
                _selected = null; _header = null; _priority = null;
                return "\rELM327 v1.5 (sim)";
            case "E0": _echo = false; return "OK";
            case "E1": _echo = true; return "OK";
            case "S0": _spaces = false; return "OK";
            case "S1": _spaces = true; return "OK";
            case "H0": _headers = false; return "OK";
            case "H1": _headers = true; return "OK";
            case "DP": return (_selected == ObdProtocol.Auto ? "AUTO, " : "") + VehicleProtocol.DisplayName();
            case "DPN": return (_selected == ObdProtocol.Auto ? "A" : "") + ((int)VehicleProtocol).ToString();
            case "RV": return $"{(Rpm > 400 ? 14.1 : 12.4):F1}V";
            default:
                if ((at.StartsWith("SP") || at.StartsWith("TP")) && at.Length == 3 && int.TryParse(at[2..], out var n))
                    _selected = (ObdProtocol)n;
                else if (at.StartsWith("SH")) _header = at[2..];
                else if (at.StartsWith("CP")) _priority = at[2..];
                return "OK";
        }
    }

    private string Mode01(byte pid)
    {
        byte[]? data = pid switch
        {
            0x00 or 0x20 or 0x40 or 0x60 or 0x80 => SupportedBitmap(pid),
            0x01 => [(byte)((MilOn ? 0x80 : 0) | DtcCount), 0x0F, 0xEB, IncompleteMonitors],
            0x1C => [6],
            0x24 => [.. Word((Regenerating ? 1.25 : 1.75) * 32768), .. Word(1000)],
            0x3C => Word(((Regenerating ? 520 : 240) + Wobble(6) + 40) * 10),
            0x69 => [0x07, (byte)(Regenerating ? 0 : 76), (byte)(Regenerating ? 3 : 71), 119],
            0x78 => [0x01, .. Word((InletTemp + 140 + 40) * 10), 0, 0, 0, 0, 0, 0],
            0x83 => [0x03, .. Word(NoxUpstream), .. Word(NoxUpstream * (1 - ScrEfficiency)), 0, 0, 0, 0],
            0x85 => [0x07, .. Word(0.35 / 0.005), .. Word(0.38 / 0.005), (byte)(AdBlueLevel * 2.55), 0, 0, 0],
            0x86 => [0x01, .. Word((Regenerating ? 3.5 : 0.9) / 0.0125), 0, 0, 0],
            0x04 => [(byte)(Regenerating ? 38 : 22)],
            0x05 => [(byte)(86 + 40)],
            0x0B => [102],
            0x0C => Word(Rpm * 4),
            0x0D => [0],
            0x0F => [(byte)(24 + 40)],
            0x10 => Word(Maf * 100),
            0x2F => [(byte)(0.55 * 255)],
            0x31 => Word(48210),
            0x33 => [101],
            0x42 => Word(14100),
            0x46 => [(byte)(14 + 40)],
            0x5C => [(byte)(92 + 40)],
            0x5E => Word((Regenerating ? 1.6 : 0.9) * 20),
            0x7A => [0x07, .. Word(DeltaP * 100), .. Word((101 + DeltaP) * 100), .. Word(101 * 100)],
            0x7C => [0x03, .. Word((InletTemp + 40) * 10), .. Word((OutletTemp + 40) * 10), 0, 0, 0, 0],
            0x8B => [0x1F, (byte)((Regenerating ? 1 : 0) | (RegenForced ? 2 : 0)), (byte)Math.Clamp(SootPercent * 2.55, 0, 255), .. Word(410), .. Word(305)],
            _ => null,
        };
        return data is null ? "NO DATA" : Format([0x41, pid, .. data]);
    }

    private static readonly byte[] SupportedPids =
        [0x01, 0x04, 0x05, 0x0B, 0x0C, 0x0D, 0x0F, 0x10, 0x1C, 0x24, 0x2F, 0x31, 0x33, 0x3C, 0x42, 0x46,
         0x5C, 0x5E, 0x69, 0x78, 0x7A, 0x7C, 0x83, 0x85, 0x86, 0x8B];

    /// <summary>Mode 01 PID 00/20/40… : bit for each supported PID in base+1..base+32 (bit 32 = "next range exists").</summary>
    private static byte[] SupportedBitmap(byte basePid)
    {
        uint bits = 0;
        foreach (var p in SupportedPids)
        {
            int offset = p - basePid;
            if (offset is >= 1 and <= 32) bits |= 1u << (32 - offset);
        }
        if (SupportedPids.Any(p => p > basePid + 0x20)) bits |= 1;
        return [(byte)(bits >> 24), (byte)(bits >> 16), (byte)(bits >> 8), (byte)bits];
    }

    private double NoxUpstream => (Regenerating ? 180 : 340) + Wobble(20);

    private string Mode22(int did)
    {
        byte[]? data = did switch
        {
            0xF001 => [(byte)Math.Clamp(SootPercent, 0, 255)],
            0xF002 => Word(SootPercent * 0.32 * 100),
            0xF003 => Word(KmSinceRegen),
            0xF004 => [(byte)(Regenerating ? 1 : 0)],
            _ => null,
        };
        return data is null ? Format([0x7F, 0x22, 0x31]) : Format([0x62, (byte)(did >> 8), (byte)did, .. data]);
    }

    private string SetSession(byte session)
    {
        _session = session.ToString("X2");
        return Format([0x50, session, 0x00, 0x32, 0x01, 0xF4]);
    }

    private string Routine(byte[] req)
    {
        var rid = req[2] << 8 | req[3];
        if (rid != 0xF0F0) return Format([0x7F, 0x31, 0x31]);
        if (_session != "03") return Format([0x7F, 0x31, 0x7F]);
        switch (req[1])
        {
            case 0x01:
                if (Regenerating) return Format([0x7F, 0x31, 0x22]);
                Regenerating = RegenForced = true;
                return Format([0x7F, 0x31, 0x78]) + "\r" + Format([0x71, 0x01, req[2], req[3], 0x00]);
            case 0x02:
                Regenerating = RegenForced = false;
                return Format([0x71, 0x02, req[2], req[3], 0x00]);
            default:
                return Format([0x7F, 0x31, 0x12]);
        }
    }

    private static byte[] Word(double value)
    {
        var v = (int)Math.Clamp(Math.Round(value), 0, 0xFFFF);
        return [(byte)(v >> 8), (byte)v];
    }

    /// <summary>Formats a response as an ELM327 would with headers off: single frame, or ISO-TP multi-frame if &gt; 7 bytes.</summary>
    private string Format(byte[] msg)
    {
        string Hex(IEnumerable<byte> b) => string.Join(_spaces ? " " : "", b.Select(x => x.ToString("X2")));
        if (!VehicleProtocol.IsCan()) return Hex(msg); // K-line / J1850: one line, no ISO-TP framing
        if (_headers) return (_spaces ? "7E8 " : "7E8") + Hex([(byte)msg.Length, .. msg]);
        if (msg.Length <= 7) return Hex(msg);

        var sb = new StringBuilder();
        sb.Append(msg.Length.ToString("X3")).Append('\r');
        sb.Append("0:").Append(_spaces ? " " : "").Append(Hex(msg.Take(6))).Append('\r');
        int idx = 6, frame = 1;
        while (idx < msg.Length)
        {
            var chunk = msg.Skip(idx).Take(7).ToArray();
            // A real ELM pads the last frame with 00/AA; include padding to exercise the parser's length trimming.
            if (chunk.Length < 7) chunk = [.. chunk, .. Enumerable.Repeat((byte)0xAA, 7 - chunk.Length)];
            sb.Append((frame % 16).ToString("X")).Append(':').Append(_spaces ? " " : "").Append(Hex(chunk)).Append('\r');
            idx += 7;
            frame++;
        }
        return sb.ToString().TrimEnd('\r');
    }

    public ValueTask DisposeAsync()
    {
        IsConnected = false;
        return ValueTask.CompletedTask;
    }
}
