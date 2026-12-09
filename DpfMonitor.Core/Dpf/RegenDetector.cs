using DpfMonitor.Core.Obd;

namespace DpfMonitor.Core.Dpf;

public enum RegenConfidence { None, Heuristic, Reported }

public sealed record RegenState(
    bool IsActive,
    RegenType Type,
    RegenConfidence Confidence,
    string Source,
    DateTimeOffset? StartedAt,
    TimeSpan? Duration,
    DateTimeOffset? LastCompletedAt,
    TimeSpan? LastDuration)
{
    public static RegenState Unknown { get; } =
        new(false, RegenType.Unknown, RegenConfidence.None, "No data", null, null, null, null);
}

/// <summary>
/// Decides whether a DPF regeneration is in progress. Priority: manufacturer status DID → PID 8B status bit →
/// DPF temperature heuristic (sustained high inlet/outlet temperature).
/// </summary>
public sealed class RegenDetector
{
    private static readonly TimeSpan HeuristicHold = TimeSpan.FromSeconds(20);

    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _hotSince;
    private DateTimeOffset? _lastCompleted;
    private TimeSpan? _lastDuration;
    private bool _active;

    public HealthThresholds Thresholds { get; set; } = new();

    /// <summary>Set by the forced-regen service so a just-requested regen shows immediately.</summary>
    public bool ForcedRegenRequested { get; set; }

    public event Action<RegenState>? RegenStarted;
    public event Action<RegenState>? RegenEnded;

    public void Reset()
    {
        _startedAt = _hotSince = null;
        _active = false;
        ForcedRegenRequested = false;
    }

    public RegenState Update(ObdSnapshot s)
    {
        bool? active = null;
        var type = RegenType.Unknown;
        var confidence = RegenConfidence.None;
        string source = "No regen indicators available";

        if (s.ProfileRegenActive is { } p)
        {
            active = p;
            confidence = RegenConfidence.Reported;
            source = "Manufacturer status";
        }
        else if (s.Aftertreatment?.RegenActive is { } a)
        {
            active = a;
            type = s.Aftertreatment.RegenType;
            confidence = RegenConfidence.Reported;
            source = "OBD-II PID 8B";
        }
        else if (s.DpfTemperature is { } temp && (temp.Bank1InletC is not null || temp.Bank1OutletC is not null))
        {
            var hot = temp.Bank1InletC >= Thresholds.RegenInletTempC || temp.Bank1OutletC >= Thresholds.RegenOutletTempC;
            if (hot) _hotSince ??= s.Timestamp; else _hotSince = null;
            active = _hotSince is { } since && s.Timestamp - since >= HeuristicHold;
            confidence = RegenConfidence.Heuristic;
            source = "DPF temperature heuristic";
        }

        if (s.ProfileRegenActive is not null && s.Aftertreatment?.RegenType is { } t2 && t2 != RegenType.Unknown)
            type = t2;
        if (ForcedRegenRequested && active == true) type = RegenType.Active;

        var isActive = active == true;
        if (isActive && !_active)
        {
            _active = true;
            _startedAt = s.Timestamp;
            RegenStarted?.Invoke(Build());
        }
        else if (!isActive && _active)
        {
            _active = false;
            _lastCompleted = s.Timestamp;
            _lastDuration = _startedAt is { } st ? s.Timestamp - st : null;
            _startedAt = null;
            ForcedRegenRequested = false;
            RegenEnded?.Invoke(Build());
        }

        return Build();

        RegenState Build() => new(
            _active, type, confidence, source, _startedAt,
            _startedAt is { } start ? s.Timestamp - start : null,
            _lastCompleted, _lastDuration);
    }
}
