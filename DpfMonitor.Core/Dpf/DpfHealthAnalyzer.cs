using DpfMonitor.Core.Obd;

namespace DpfMonitor.Core.Dpf;

public enum HealthLevel { Unknown, Good, Fair, Poor, Critical }
public enum FindingSeverity { Info, Warning, High, Critical }

public sealed record HealthFinding(FindingSeverity Severity, string Title, string Detail);

public sealed record DpfHealthReport(
    int? Score,
    HealthLevel Level,
    double? FlowResistance,
    double? SootIndicatorPercent,
    string SootIndicatorSource,
    IReadOnlyList<HealthFinding> Findings)
{
    public static DpfHealthReport Empty { get; } =
        new(null, HealthLevel.Unknown, null, null, "n/a", Array.Empty<HealthFinding>());
}

/// <summary>
/// Rule-based DPF health estimate. It combines (in order of preference) manufacturer soot load, the standard
/// "normalised regen trigger" (PID 8B), back-pressure normalised by exhaust flow, and regen frequency.
/// This is an estimate to guide maintenance, not a diagnosis.
/// </summary>
public sealed class DpfHealthAnalyzer
{
    private readonly Queue<double> _resistanceWindow = new();
    private const int WindowSize = 15;

    public HealthThresholds Thresholds { get; set; } = new();

    public void Reset() => _resistanceWindow.Clear();

    public DpfHealthReport Analyze(ObdSnapshot s, bool regenActive)
    {
        var t = Thresholds;
        var findings = new List<HealthFinding>();
        double score = 100;
        bool anyData = false;

        // 1. Soot indicator
        double? soot = s.SootLoadPercent;
        string sootSource = "manufacturer soot load";
        if (soot is null && s.Aftertreatment?.RegenTriggerPercent is { } trig)
        {
            soot = trig;
            sootSource = "regen trigger (PID 8B)";
        }
        if (soot is null) sootSource = "not available";

        if (soot is { } sp)
        {
            anyData = true;
            if (sp >= t.SootCriticalPercent)
            {
                score -= 55;
                findings.Add(new(FindingSeverity.Critical, "Soot load critical",
                    $"Soot indicator {sp:F0}% (via {sootSource}). Risk of limp mode; a workshop regen or cleaning may be needed."));
            }
            else if (sp >= t.SootHighPercent)
            {
                score -= 35;
                findings.Add(new(FindingSeverity.High, "Soot load high",
                    $"Soot indicator {sp:F0}%. A regeneration should run soon – a 20+ min drive above ~60 km/h usually helps."));
            }
            else if (sp >= t.SootWarnPercent)
            {
                score -= 15;
                findings.Add(new(FindingSeverity.Warning, "Soot load elevated", $"Soot indicator {sp:F0}%."));
            }
        }

        // 2. Back-pressure normalised by flow (ignore during regen: temperature changes the picture)
        double? resistance = null;
        var dp = s.DpfPressure?.DeltaPressureKpa;
        if (dp is { } d && s.MafGramsPerSec is { } maf && !regenActive)
        {
            anyData = true;
            if (maf >= t.MinFlowForEstimateGps)
            {
                _resistanceWindow.Enqueue(d / maf);
                while (_resistanceWindow.Count > WindowSize) _resistanceWindow.Dequeue();
            }

            if (maf >= t.HighFlowGps && d < t.LowDeltaPressureKpa)
            {
                score -= 30;
                findings.Add(new(FindingSeverity.High, "Back-pressure unusually low",
                    $"Only {d:F2} kPa across the DPF at {maf:F0} g/s. Possible cracked/removed filter, leaking sensor hose, or faulty sensor."));
            }
        }

        if (_resistanceWindow.Count >= 3)
        {
            resistance = Median(_resistanceWindow);
            if (resistance >= t.FlowResistanceCritical)
            {
                score -= 45;
                findings.Add(new(FindingSeverity.Critical, "Severe flow restriction",
                    $"Back-pressure per unit flow {resistance:F3} kPa/(g/s). Filter may be blocked with soot or ash."));
            }
            else if (resistance >= t.FlowResistanceHigh)
            {
                score -= 25;
                findings.Add(new(FindingSeverity.High, "High flow restriction",
                    $"Back-pressure per unit flow {resistance:F3} kPa/(g/s). If it stays high right after a regen, ash loading is likely."));
            }
            else if (resistance >= t.FlowResistanceWarn)
            {
                score -= 10;
                findings.Add(new(FindingSeverity.Warning, "Moderate flow restriction", $"{resistance:F3} kPa/(g/s)."));
            }
        }

        // 3. Regen frequency
        var km = s.Aftertreatment?.AvgKmBetweenRegens;
        if (km is > 0)
        {
            anyData = true;
            if (km < t.VeryFrequentRegenKm)
            {
                score -= 25;
                findings.Add(new(FindingSeverity.High, "Very frequent regenerations",
                    $"Average {km:F0} km between regens. Check for short-trip usage, EGR/injector issues, or ash loading."));
            }
            else if (km < t.FrequentRegenKm)
            {
                score -= 10;
                findings.Add(new(FindingSeverity.Warning, "Frequent regenerations", $"Average {km:F0} km between regens."));
            }
        }

        // 4. Informational
        if (regenActive)
            findings.Add(new(FindingSeverity.Info, "Regeneration in progress",
                "Keep the engine running and, if driving, maintain steady speed until it completes."));

        var temp = s.DpfTemperature;
        if (temp?.Bank1InletC is { } tin && temp.Bank1OutletC is { } tout && !regenActive && s.EngineRunning && tout - tin > 120)
            findings.Add(new(FindingSeverity.Info, "Outlet hotter than inlet",
                $"Outlet {tout:F0} °C vs inlet {tin:F0} °C – soot is burning (passive regeneration)."));

        if (!anyData)
            return DpfHealthReport.Empty with
            {
                Findings = [new(FindingSeverity.Info, "No DPF data yet",
                    "The vehicle has not reported DPF PIDs (7A/7C/8B). Many vehicles only expose these through a manufacturer profile.")],
            };

        var finalScore = (int)Math.Clamp(Math.Round(score), 0, 100);
        var level = finalScore switch
        {
            >= 80 => HealthLevel.Good,
            >= 60 => HealthLevel.Fair,
            >= 35 => HealthLevel.Poor,
            _ => HealthLevel.Critical,
        };
        if (findings.Count == 0)
            findings.Add(new(FindingSeverity.Info, "No issues detected", "All available DPF indicators are within normal ranges."));

        return new DpfHealthReport(finalScore, level, resistance, soot, sootSource,
            findings.OrderByDescending(f => f.Severity).ToList());
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2 : sorted[mid];
    }
}
