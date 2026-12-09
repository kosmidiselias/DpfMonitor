using DpfMonitor.Core.Obd;

namespace DpfMonitor.Core.Dpf;

public enum SmogLevel { Unknown, Ready, LikelyPass, NotReady, Fail }

/// <summary>Estimate of whether the car would pass an OBD-based emissions ("smog") inspection right now.</summary>
public sealed record SmogCheckStatus(SmogLevel Level, string Title, string Detail);

public sealed record EmissionsReport(SmogCheckStatus Smog, double? ScrEfficiencyPercent);

/// <summary>
/// OBD-based inspections (US smog check, EU periodic inspection OBD test) fail with the check-engine lamp on, and
/// reject cars with too many incomplete readiness monitors (US: at most 1 for 2001+ petrol; rules vary by region).
/// </summary>
public static class EmissionsAnalyzer
{
    public static EmissionsReport Analyze(ObdSnapshot s)
    {
        return new EmissionsReport(Smog(s.Readiness), ScrEfficiency(s.Nox));
    }

    public static SmogCheckStatus Smog(ReadinessStatus? r)
    {
        if (r is null)
            return new(SmogLevel.Unknown, "Readiness not read yet", "Waiting for the vehicle's monitor status (PID 01).");
        if (r.MilOn)
            return new(SmogLevel.Fail, "Would fail – check-engine light on",
                $"{r.DtcCount} stored trouble code(s). The fault must be repaired before an inspection.");
        return r.NotReadyCount switch
        {
            0 => new(SmogLevel.Ready, "Ready for inspection", $"All {r.SupportedCount} supported monitors complete, no warning lamp."),
            1 => new(SmogLevel.LikelyPass, "Likely to pass", "1 monitor not ready – usually allowed, but drive more to be sure."),
            var n => new(SmogLevel.NotReady, "Not ready yet",
                $"{n} monitors incomplete (e.g. after clearing codes or a battery disconnect). Drive a few varied trips and check again."),
        };
    }

    /// <summary>SCR NOx conversion = 1 − downstream / upstream, when both NOx sensors are reported and upstream is meaningful.</summary>
    public static double? ScrEfficiency(NoxReading? nox)
    {
        if (nox?.Bank1Sensor1Ppm is not { } up || nox.Bank1Sensor2Ppm is not { } down || up < 30) return null;
        return Math.Clamp((1 - down / up) * 100, 0, 100);
    }
}
