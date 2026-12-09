using DpfMonitor.Core.Elm;
using DpfMonitor.Core.Obd;

namespace DpfMonitor.Core.Dpf;

/// <summary>Computes the UDS security-access key for a seed. Manufacturer specific; register one if your profile needs it.</summary>
public interface ISecurityKeyAlgorithm
{
    byte[] ComputeKey(int level, byte[] seed);
}

public sealed record PreconditionCheck(string Name, bool Passed, string Detail);

public sealed record ForcedRegenResult(bool Success, string Message);

/// <summary>
/// Requests a stationary (service) DPF regeneration via the active manufacturer profile, after checking safety
/// preconditions. While running it keeps the diagnostic session alive and returns to the default session when the
/// regen ends or is stopped.
/// </summary>
public sealed class ForcedRegenService
{
    private readonly Elm327Client _client;
    private readonly RegenDetector _detector;
    private readonly ISecurityKeyAlgorithm? _keyAlgorithm;
    private CancellationTokenSource? _keepAliveCts;
    private Task? _keepAliveTask;

    public ForcedRegenService(Elm327Client client, ManufacturerProfile profile, RegenDetector detector, ISecurityKeyAlgorithm? keyAlgorithm = null)
    {
        _client = client;
        Profile = profile;
        _detector = detector;
        _keyAlgorithm = keyAlgorithm;
        _detector.RegenEnded += state => { _ = EndSessionAsync(); };
    }

    public ManufacturerProfile Profile { get; set; }
    public bool IsRunning { get; private set; }
    public DateTimeOffset? RequestedAt { get; private set; }

    public event Action<string>? StatusChanged;

    public string? UnavailableReason
    {
        get
        {
            if (Profile.ForcedRegen is null) return $"The '{Profile.Name}' profile does not define a forced-regeneration routine.";
            var errors = Profile.ForcedRegen.Validate();
            if (errors.Count > 0) return "Profile is incomplete: " + string.Join(" ", errors);
            if (Profile.ProtocolUnsupportedReason(_client.Protocol) is { } protocolReason) return protocolReason;
            if (Profile.ForcedRegen.RequiresSecurityAccess && _keyAlgorithm is null)
                return "This profile needs a security-access key algorithm, which is not installed.";
            return null;
        }
    }

    public IReadOnlyList<PreconditionCheck> Evaluate(ObdSnapshot? s, RegenState regen)
    {
        var p = Profile.Preconditions;
        var checks = new List<PreconditionCheck>();
        if (s is null)
        {
            checks.Add(new("Live data", false, "Not connected"));
            return checks;
        }

        checks.Add(s.EngineRpm is { } rpm
            ? new("Engine running", rpm >= p.MinRpm, $"{rpm:F0} rpm (min {p.MinRpm:F0})")
            : new("Engine running", false, "RPM not reported"));

        checks.Add(s.VehicleSpeedKmh is { } v
            ? new("Vehicle stationary", v <= p.MaxSpeedKmh, $"{v:F0} km/h")
            : new("Vehicle stationary", false, "Speed not reported"));

        checks.Add(s.CoolantTempC is { } c
            ? new("Engine warm", c >= p.MinCoolantC, $"Coolant {c:F0} °C (min {p.MinCoolantC:F0})")
            : new("Engine warm", false, "Coolant temperature not reported"));

        checks.Add(s.FuelLevelPercent is { } f
            ? new("Fuel level", f >= p.MinFuelPercent, $"{f:F0}% (min {p.MinFuelPercent:F0}%)")
            : new("Fuel level", true, "Not reported – check the gauge yourself (≥ 1/4 tank)"));

        checks.Add(s.BatteryVoltage is { } bv
            ? new("Electrical system", bv >= p.MinBatteryVoltage, $"{bv:F1} V (min {p.MinBatteryVoltage:F1})")
            : new("Electrical system", true, "Voltage not reported"));

        checks.Add(new("No regen in progress", !regen.IsActive && !IsRunning,
            regen.IsActive ? "A regeneration is already running" : IsRunning ? "Already requested" : "Idle"));

        if (p.MinSootPercent > 0)
        {
            var soot = s.SootLoadPercent ?? s.Aftertreatment?.RegenTriggerPercent;
            checks.Add(soot is { } sp
                ? new("Soot load justifies regen", sp >= p.MinSootPercent, $"{sp:F0}% (min {p.MinSootPercent:F0}%)")
                : new("Soot load justifies regen", false, "Soot load not reported"));
        }

        return checks;
    }

    public async Task<ForcedRegenResult> StartAsync(ObdSnapshot? snapshot, RegenState regen, CancellationToken ct = default)
    {
        if (UnavailableReason is { } reason) return new(false, reason);
        var failed = Evaluate(snapshot, regen).Where(c => !c.Passed).ToList();
        if (failed.Count > 0)
            return new(false, "Preconditions not met: " + string.Join(", ", failed.Select(f => f.Name)));

        var seq = Profile.ForcedRegen!;
        try
        {
            await _client.SetHeaderAsync(Profile.HeaderFor(_client.Protocol), ct);

            foreach (var cmd in seq.PreCommands)
            {
                Report($"Sending {cmd}…");
                var r = await _client.QueryAsync(cmd, echoedBytes: 1, ct: ct);
                if (!r.IsOk) return await FailAsync($"ECU rejected {cmd}: {Describe(r)}");
            }

            if (seq.RequiresSecurityAccess)
            {
                Report("Security access…");
                var unlock = await UnlockAsync(seq.SecurityAccessLevel, ct);
                if (unlock is not null) return await FailAsync(unlock);
            }

            Report("Starting regeneration routine…");
            var start = await _client.QueryAsync(seq.StartCommand, ForcedRegenSequence.EchoedBytesFor(seq.StartCommand),
                TimeSpan.FromMilliseconds(seq.StartTimeoutMs), ct);
            if (!start.IsOk) return await FailAsync($"ECU refused to start regeneration: {Describe(start)}");

            IsRunning = true;
            RequestedAt = DateTimeOffset.Now;
            _detector.ForcedRegenRequested = true;
            StartKeepAlive(seq);
            Report("Regeneration requested – the ECU is now controlling it.");
            return new(true, "Regeneration started. Keep the engine idling and stay with the vehicle.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return await FailAsync($"Communication error: {ex.Message}");
        }
    }

    public async Task<ForcedRegenResult> StopAsync(CancellationToken ct = default)
    {
        var seq = Profile.ForcedRegen;
        string message = "Regeneration stop requested.";
        if (seq?.StopCommand is { } stop)
        {
            var r = await _client.QueryAsync(stop, ForcedRegenSequence.EchoedBytesFor(stop), ct: ct);
            message = r.IsOk ? "ECU acknowledged the stop request." : $"ECU did not acknowledge stop: {Describe(r)}";
        }
        await EndSessionAsync();
        return new(true, message);
    }

    private async Task<string?> UnlockAsync(int level, CancellationToken ct)
    {
        var seedResp = await _client.QueryAsync($"27{level:X2}", echoedBytes: 1, ct: ct);
        if (!seedResp.IsOk) return $"Seed request rejected: {Describe(seedResp)}";
        if (seedResp.Data.All(b => b == 0)) return null; // already unlocked
        var key = _keyAlgorithm!.ComputeKey(level, seedResp.Data);
        var keyResp = await _client.QueryAsync($"27{level + 1:X2}{Convert.ToHexString(key)}", echoedBytes: 1, ct: ct);
        return keyResp.IsOk ? null : $"Key rejected: {Describe(keyResp)}";
    }

    private void StartKeepAlive(ForcedRegenSequence seq)
    {
        if (seq.TesterPresentCommand is not { } tp) return;
        _keepAliveCts = new CancellationTokenSource();
        var token = _keepAliveCts.Token;
        _keepAliveTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(seq.TesterPresentIntervalMs, token);
                    await _client.QueryAsync(tp, echoedBytes: 1, ct: token);
                }
                catch (OperationCanceledException) { break; }
                catch { /* transient; next tick retries */ }
            }
        }, token);
    }

    private async Task EndSessionAsync()
    {
        var wasRunning = IsRunning;
        IsRunning = false;
        _detector.ForcedRegenRequested = false;
        if (_keepAliveCts is { } cts)
        {
            await cts.CancelAsync();
            try { if (_keepAliveTask is not null) await _keepAliveTask; } catch { }
            cts.Dispose();
            _keepAliveCts = null;
        }
        if (wasRunning && Profile.ForcedRegen?.PreCommands.Count > 0)
        {
            try { await _client.QueryAsync(Profile.ExitSessionCommand, echoedBytes: 1); } catch { }
        }
        if (wasRunning) Report("Diagnostic session closed.");
    }

    private async Task<ForcedRegenResult> FailAsync(string message)
    {
        IsRunning = true; // ensure EndSession returns ECU to default session
        await EndSessionAsync();
        Report(message);
        return new(false, message);
    }

    private void Report(string message) => StatusChanged?.Invoke(message);

    private static string Describe(ObdResponse r) =>
        r.NegativeResponseText ?? r.Error ?? r.Status.ToString();
}
