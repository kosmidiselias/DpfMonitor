using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Elm;
using DpfMonitor.Core.Obd;
using DpfMonitor.Core.Services;
using DpfMonitor.Core.Simulation;

namespace DpfMonitor.Tests;

public class EmissionsTests
{
    [Fact]
    public void Readiness_decodes_diesel_monitors()
    {
        // MIL off, 0 codes; diesel with misfire/fuel/components supported; NMHC, NOx, boost, EGS, PF, EGR supported; PF incomplete
        var r = EmissionsDecoder.Readiness([0x00, 0x0F, 0xEB, 0x40])!;
        Assert.False(r.MilOn);
        Assert.True(r.IsDiesel);
        Assert.Equal(9, r.SupportedCount);
        Assert.Equal(1, r.NotReadyCount);
        Assert.Equal(MonitorStatus.NotReady, r.Monitors.Single(m => m.Name == "Particulate filter").Status);
        Assert.Equal(MonitorStatus.Ready, r.Monitors.Single(m => m.Name == "NOx / SCR").Status);
    }

    [Fact]
    public void Readiness_decodes_mil_and_petrol_monitors()
    {
        var r = EmissionsDecoder.Readiness([0x83, 0x07, 0x21, 0x01])!;
        Assert.True(r.MilOn);
        Assert.Equal(3, r.DtcCount);
        Assert.False(r.IsDiesel);
        Assert.Equal(MonitorStatus.NotReady, r.Monitors.Single(m => m.Name == "Catalyst").Status);
        Assert.Equal(MonitorStatus.Ready, r.Monitors.Single(m => m.Name == "Oxygen sensor").Status);
        Assert.Equal(MonitorStatus.NotSupported, r.Monitors.Single(m => m.Name == "Evaporative system").Status);
    }

    [Fact]
    public void Decoders_scale_values()
    {
        Assert.Equal(1.0, EmissionsDecoder.Lambda([0x80, 0x00])!.Value, 3);
        Assert.Equal(280, EmissionsDecoder.CatalystTemp([0x0C, 0x80])!.Value, 1); // 3200/10 - 40
        var nox = EmissionsDecoder.Nox([0x03, 0x01, 0x5E, 0x00, 0x28])!;
        Assert.Equal(350, nox.Bank1Sensor1Ppm);
        Assert.Equal(40, nox.Bank1Sensor2Ppm);
        Assert.Equal(1.0, EmissionsDecoder.ParticulateMatter([0x01, 0x00, 0x50])!.Value, 3);
        var reagent = EmissionsDecoder.Reagent([0x04, 0, 0, 0, 0, 0xFF])!;
        Assert.Null(reagent.AvgConsumptionLph);
        Assert.Equal(100, reagent.TankLevelPercent!.Value, 1);
        var egr = EmissionsDecoder.Egr([0x05, 0xFF, 0x80, 0x80])!;
        Assert.Equal(100, egr.CommandedPercent!.Value, 1);
        Assert.Null(egr.ActualPercent);
        Assert.Equal(0, egr.ErrorPercent!.Value, 1);
        Assert.Equal(300, EmissionsDecoder.ExhaustGasTemp([0x02, 0, 0, 0x0D, 0x48])!.Value, 1);
        Assert.Equal("EOBD (Europe)", EmissionsDecoder.ObdStandard([6]));
    }

    [Theory]
    [InlineData(false, 0, SmogLevel.Ready)]
    [InlineData(false, 0x40, SmogLevel.LikelyPass)]
    [InlineData(false, 0x42, SmogLevel.NotReady)]
    [InlineData(true, 0, SmogLevel.Fail)]
    public void Smog_level_follows_mil_and_readiness(bool mil, byte incomplete, SmogLevel expected)
    {
        var r = EmissionsDecoder.Readiness([(byte)(mil ? 0x81 : 0), 0x0F, 0xEB, incomplete]);
        Assert.Equal(expected, EmissionsAnalyzer.Smog(r).Level);
        Assert.Equal(SmogLevel.Unknown, EmissionsAnalyzer.Smog(null).Level);
    }

    [Fact]
    public void Scr_efficiency_needs_meaningful_upstream()
    {
        Assert.Equal(88.0, EmissionsAnalyzer.ScrEfficiency(new NoxReading(400, 48))!.Value, 1);
        Assert.Null(EmissionsAnalyzer.ScrEfficiency(new NoxReading(10, 5)));
        Assert.Null(EmissionsAnalyzer.ScrEfficiency(new NoxReading(400, null)));
    }

    [Fact]
    public async Task Simulator_reports_emissions_end_to_end()
    {
        var sim = new SimulatedElmTransport { ResponseDelay = TimeSpan.Zero, IncompleteMonitors = 0x40 };
        await sim.ConnectAsync();
        var client = new Elm327Client(sim);
        await client.InitializeAsync();
        var monitor = new DpfMonitorService(client, BuiltInProfiles.Generic()) { PollInterval = TimeSpan.FromMilliseconds(10) };

        var tcs = new TaskCompletionSource<MonitorUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Updated += u => { if (u.Snapshot.Readiness is not null && u.Snapshot.Nox is not null) tcs.TrySetResult(u); };
        await monitor.StartAsync();
        var x = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await monitor.StopAsync();

        var s = x.Snapshot;
        Assert.Equal(SmogLevel.LikelyPass, x.Emissions.Smog.Level);
        Assert.Equal("EOBD (Europe)", s.ObdStandard);
        Assert.InRange(s.Nox!.Bank1Sensor1Ppm!.Value, 300, 380);
        Assert.InRange(x.Emissions.ScrEfficiencyPercent!.Value, 85, 91);
        Assert.InRange(s.ParticulateMgM3!.Value, 0.5, 1.5);
        Assert.InRange(s.Reagent!.TankLevelPercent!.Value, 60, 64);
        Assert.InRange(s.Lambda!.Value, 1.6, 1.9);
        Assert.NotNull(s.Egr?.CommandedPercent);
        Assert.NotNull(s.ExhaustGasTempC);
        Assert.NotNull(s.CatalystTempC);
    }
}
