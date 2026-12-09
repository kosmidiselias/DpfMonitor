using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Elm;
using DpfMonitor.Core.Obd;

namespace DpfMonitor.Core.Services;

public sealed record MonitorUpdate(ObdSnapshot Snapshot, DpfHealthReport Health, RegenState Regen, EmissionsReport Emissions);

/// <summary>Polls the vehicle and produces snapshots, health reports and regen state.</summary>
public sealed class DpfMonitorService : IAsyncDisposable
{
    private readonly Elm327Client _client;
    private readonly HashSet<byte> _supported = new();
    private readonly HashSet<string> _failedDids = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private ObdSnapshot _last = new();

    public DpfMonitorService(Elm327Client client, ManufacturerProfile profile)
    {
        _client = client;
        Profile = profile;
        Analyzer = new DpfHealthAnalyzer { Thresholds = profile.Thresholds };
        Detector = new RegenDetector { Thresholds = profile.Thresholds };
    }

    public ManufacturerProfile Profile { get; private set; }
    public DpfHealthAnalyzer Analyzer { get; }
    public RegenDetector Detector { get; }
    public IReadOnlyCollection<byte> SupportedPids => _supported;
    public MonitorUpdate? Latest { get; private set; }
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(1000);
    public bool IsRunning => _loop is { IsCompleted: false };

    public event Action<MonitorUpdate>? Updated;
    public event Action<Exception>? Faulted;

    public void SetProfile(ManufacturerProfile profile)
    {
        Profile = profile;
        Analyzer.Thresholds = profile.Thresholds;
        Detector.Thresholds = profile.Thresholds;
        Analyzer.Reset();
        _failedDids.Clear();
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        await DiscoverSupportedPidsAsync(ct);
        await _client.SetHeaderAsync(Profile.HeaderFor(_client.Protocol), ct);
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync();
        try { if (_loop is not null) await _loop; } catch (OperationCanceledException) { }
        _cts.Dispose();
        _cts = null;
    }

    private async Task DiscoverSupportedPidsAsync(CancellationToken ct)
    {
        _supported.Clear();
        for (byte basePid = 0x00; basePid <= 0xA0; basePid += 0x20)
        {
            if (basePid != 0 && !_supported.Contains(basePid)) break;
            var r = await _client.QueryAsync($"01{basePid:X2}", ct: ct);
            if (!r.IsOk) break;
            foreach (var pid in ObdPids.DecodeSupportedBitmap(basePid, r.Data)) _supported.Add(pid);
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        int cycle = 0, consecutiveFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try
            {
                var snap = await PollAsync(cycle, ct);
                consecutiveFailures = 0;
                _last = snap;
                var regen = Detector.Update(snap);
                var health = Analyzer.Analyze(snap, regen.IsActive);
                Latest = new MonitorUpdate(snap, health, regen, EmissionsAnalyzer.Analyze(snap));
                Updated?.Invoke(Latest);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (++consecutiveFailures >= 5 || !_client.Transport.IsConnected)
                {
                    Faulted?.Invoke(ex);
                    break;
                }
            }

            cycle++;
            var wait = PollInterval - (DateTime.UtcNow - started);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ContinueWith(_ => { });
        }
    }

    private async Task<ObdSnapshot> PollAsync(int cycle, CancellationToken ct)
    {
        bool slow = cycle % 10 == 0;
        bool medium = cycle % 3 == 0;
        var prev = _last;

        var snap = prev with
        {
            Timestamp = DateTimeOffset.Now,
            EngineRpm = await Pid(ObdPids.EngineRpm, PidDecoder.Rpm, ct) ?? prev.EngineRpm,
            VehicleSpeedKmh = await Pid(ObdPids.VehicleSpeed, PidDecoder.SingleByte, ct) ?? prev.VehicleSpeedKmh,
            MafGramsPerSec = await Pid(ObdPids.MafAirFlow, PidDecoder.Maf, ct) ?? prev.MafGramsPerSec,
            DpfPressure = await PidObj(ObdPids.DpfBank1, PidDecoder.DpfPressure, ct) ?? prev.DpfPressure,
            DpfTemperature = await PidObj(ObdPids.DpfTemperature, PidDecoder.DpfTemperature, ct) ?? prev.DpfTemperature,
            Aftertreatment = await PidObj(ObdPids.DieselAftertreatment, PidDecoder.Aftertreatment, ct) ?? prev.Aftertreatment,
        };

        if (medium)
        {
            snap = snap with
            {
                Nox = await PidObj(ObdPids.NoxSensor, EmissionsDecoder.Nox, ct) ?? prev.Nox,
                ParticulateMgM3 = await Pid(ObdPids.ParticulateMatterSensor, EmissionsDecoder.ParticulateMatter, ct) ?? prev.ParticulateMgM3,
                Egr = await PidObj(ObdPids.EgrStatus, EmissionsDecoder.Egr, ct) ?? await LegacyEgrAsync(ct) ?? prev.Egr,
                ExhaustGasTempC = await Pid(ObdPids.ExhaustGasTempBank1, EmissionsDecoder.ExhaustGasTemp, ct) ?? prev.ExhaustGasTempC,
                CatalystTempC = await Pid(ObdPids.CatalystTempB1S1, EmissionsDecoder.CatalystTemp, ct) ?? prev.CatalystTempC,
                Lambda = await Pid(ObdPids.O2Sensor1Wideband, EmissionsDecoder.Lambda, ct) ?? prev.Lambda,
                CoolantTempC = await Pid(ObdPids.CoolantTemp, PidDecoder.TempOffset40, ct) ?? prev.CoolantTempC,
                EngineLoadPercent = await Pid(ObdPids.EngineLoad, PidDecoder.Percent, ct) ?? prev.EngineLoadPercent,
                ProfileRegenActive = await Did(Profile.RegenActive, ct) is { } ra ? ra != 0 : prev.ProfileRegenActive,
                SootLoadPercent = await Did(Profile.SootLoadPercent, ct) ?? prev.SootLoadPercent,
                SootMassGrams = await Did(Profile.SootMassGrams, ct) ?? prev.SootMassGrams,
            };
        }

        if (slow)
        {
            var voltage = await Pid(ObdPids.ControlModuleVoltage, PidDecoder.Voltage, ct);
            voltage ??= await SafeVoltageAsync(ct);
            snap = snap with
            {
                Readiness = await PidObj(ObdPids.MonitorStatus, EmissionsDecoder.Readiness, ct) ?? prev.Readiness,
                ObdStandard = prev.ObdStandard ?? await PidObj(ObdPids.ObdStandard, EmissionsDecoder.ObdStandard, ct),
                Reagent = await PidObj(ObdPids.NoxReagent, EmissionsDecoder.Reagent, ct) ?? prev.Reagent,
                OilTempC = await Pid(ObdPids.OilTemp, PidDecoder.TempOffset40, ct) ?? prev.OilTempC,
                IntakeAirTempC = await Pid(ObdPids.IntakeAirTemp, PidDecoder.TempOffset40, ct) ?? prev.IntakeAirTempC,
                FuelLevelPercent = await Pid(ObdPids.FuelLevel, PidDecoder.Percent, ct) ?? prev.FuelLevelPercent,
                FuelRateLph = await Pid(ObdPids.FuelRate, PidDecoder.FuelRate, ct) ?? prev.FuelRateLph,
                DistanceSinceCodesClearedKm = await Pid(ObdPids.DistanceSinceCodesCleared, PidDecoder.Word, ct) ?? prev.DistanceSinceCodesClearedKm,
                DistanceSinceLastRegenKm = await Did(Profile.DistanceSinceLastRegenKm, ct) ?? prev.DistanceSinceLastRegenKm,
                BatteryVoltage = voltage ?? prev.BatteryVoltage,
            };
        }

        return snap;
    }

    /// <summary>Older vehicles report commanded EGR / EGR error as separate PIDs 2C / 2D instead of PID 69.</summary>
    private async Task<EgrStatus?> LegacyEgrAsync(CancellationToken ct)
    {
        if (!_supported.Contains(ObdPids.CommandedEgr)) return null;
        var commanded = await Pid(ObdPids.CommandedEgr, PidDecoder.Percent, ct);
        var error = await Pid(ObdPids.EgrError, d => d.Length >= 1 ? d[0] * 100.0 / 128 - 100 : null, ct);
        return new EgrStatus(commanded, null, error);
    }

    private async Task<double?> SafeVoltageAsync(CancellationToken ct)
    {
        try { return await _client.ReadBatteryVoltageAsync(ct); }
        catch (TimeoutException) { return null; }
    }

    private async Task<double?> Pid(byte pid, Func<byte[], double?> decode, CancellationToken ct)
    {
        if (!_supported.Contains(pid)) return null;
        var r = await _client.QueryAsync($"01{pid:X2}", ct: ct);
        return r.IsOk ? decode(r.Data) : null;
    }

    private async Task<T?> PidObj<T>(byte pid, Func<byte[], T?> decode, CancellationToken ct) where T : class
    {
        if (!_supported.Contains(pid)) return null;
        var r = await _client.QueryAsync($"01{pid:X2}", ct: ct);
        return r.IsOk ? decode(r.Data) : null;
    }

    private async Task<double?> Did(DidReading? did, CancellationToken ct)
    {
        if (did is null || did.Validate().Count > 0 || _failedDids.Contains(did.Request)) return null;
        if (Profile.HeaderFor(_client.Protocol) is null) return null; // no engine-ECU address on this protocol
        var r = await _client.QueryAsync(did.Request, echoedBytes: did.EchoedBytes, ct: ct);
        if (r.Status is ObdResponseStatus.NegativeResponse) _failedDids.Add(did.Request); // don't keep hammering unsupported DIDs
        return r.IsOk ? did.Decode(r.Data) : null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
