using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Obd;

namespace DpfMonitor.Tests;

public class HealthAnalyzerTests
{
    [Fact]
    public void Clean_filter_scores_good()
    {
        var a = new DpfHealthAnalyzer();
        DpfHealthReport r = DpfHealthReport.Empty;
        for (int i = 0; i < 5; i++)
            r = a.Analyze(new ObdSnapshot { EngineRpm = 800, MafGramsPerSec = 12, DpfPressure = new(0.8, null, null), Aftertreatment = new(false, RegenType.Passive, 30, 400, 350) }, false);
        Assert.Equal(HealthLevel.Good, r.Level);
    }

    [Fact]
    public void Blocked_filter_scores_critical()
    {
        var a = new DpfHealthAnalyzer();
        DpfHealthReport r = DpfHealthReport.Empty;
        for (int i = 0; i < 5; i++)
            r = a.Analyze(new ObdSnapshot { EngineRpm = 800, MafGramsPerSec = 12, DpfPressure = new(5.5, null, null), SootLoadPercent = 115 }, false);
        Assert.Equal(HealthLevel.Critical, r.Level);
        Assert.Equal(FindingSeverity.Critical, r.Findings[0].Severity);
    }

    [Fact]
    public void Low_backpressure_at_high_flow_is_flagged()
    {
        var r = new DpfHealthAnalyzer().Analyze(new ObdSnapshot { EngineRpm = 3000, MafGramsPerSec = 60, DpfPressure = new(0.1, null, null) }, false);
        Assert.Contains(r.Findings, f => f.Title.Contains("low", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Temperature_heuristic_detects_regen_after_hold()
    {
        var d = new RegenDetector();
        var t0 = DateTimeOffset.Now;
        ObdSnapshot Hot(int s) => new() { Timestamp = t0.AddSeconds(s), DpfTemperature = new(600, 650, null, null) };
        Assert.False(d.Update(Hot(0)).IsActive);
        Assert.False(d.Update(Hot(10)).IsActive);
        var st = d.Update(Hot(25));
        Assert.True(st.IsActive);
        Assert.Equal(RegenConfidence.Heuristic, st.Confidence);
        var end = d.Update(new ObdSnapshot { Timestamp = t0.AddSeconds(600), DpfTemperature = new(200, 190, null, null) });
        Assert.False(end.IsActive);
        Assert.NotNull(end.LastDuration);
    }
}
