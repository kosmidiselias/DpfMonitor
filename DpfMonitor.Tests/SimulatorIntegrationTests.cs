using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Elm;
using DpfMonitor.Core.Obd;
using DpfMonitor.Core.Services;
using DpfMonitor.Core.Simulation;

namespace DpfMonitor.Tests;

public class SimulatorIntegrationTests
{
    private static async Task<(SimulatedElmTransport sim, Elm327Client client, DpfMonitorService monitor)> ConnectAsync(ManufacturerProfile profile)
    {
        var sim = new SimulatedElmTransport { ResponseDelay = TimeSpan.Zero };
        await sim.ConnectAsync();
        var client = new Elm327Client(sim);
        await client.InitializeAsync();
        var monitor = new DpfMonitorService(client, profile) { PollInterval = TimeSpan.FromMilliseconds(20) };
        return (sim, client, monitor);
    }

    private static async Task<MonitorUpdate> NextUpdateAsync(DpfMonitorService monitor, Func<MonitorUpdate, bool>? predicate = null)
    {
        var tcs = new TaskCompletionSource<MonitorUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(MonitorUpdate u) { if (predicate?.Invoke(u) ?? true) tcs.TrySetResult(u); }
        monitor.Updated += Handler;
        try { return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { monitor.Updated -= Handler; }
    }

    [Fact]
    public async Task Generic_profile_reads_standard_dpf_pids()
    {
        var (_, client, monitor) = await ConnectAsync(BuiltInProfiles.Generic());
        Assert.Contains("15765", client.ProtocolDescription);
        await monitor.StartAsync();
        var u = await NextUpdateAsync(monitor, x => x.Snapshot.CoolantTempC is not null);
        await monitor.StopAsync();

        Assert.Contains((byte)0x8B, monitor.SupportedPids);
        Assert.NotNull(u.Snapshot.DpfPressure?.DeltaPressureKpa);
        Assert.InRange(u.Snapshot.DpfTemperature!.Bank1InletC!.Value, 150, 250);
        Assert.False(u.Regen.IsActive);
        Assert.Equal(RegenConfidence.Reported, u.Regen.Confidence);
        Assert.Equal("regen trigger (PID 8B)", u.Health.SootIndicatorSource);
        Assert.NotNull(u.Health.Score);
    }

    [Fact]
    public async Task Forced_regen_runs_end_to_end_with_demo_profile()
    {
        var profile = BuiltInProfiles.SimulatorDemo();
        Assert.Empty(profile.Validate());
        var (sim, client, monitor) = await ConnectAsync(profile);
        sim.RegenSpeed = 200; // burn soot quickly
        var forced = new ForcedRegenService(client, profile, monitor.Detector);
        Assert.Null(forced.UnavailableReason);

        await monitor.StartAsync();
        var before = await NextUpdateAsync(monitor, x => x.Snapshot.CoolantTempC is not null && x.Snapshot.SootLoadPercent is not null);
        Assert.All(forced.Evaluate(before.Snapshot, before.Regen), c => Assert.True(c.Passed, c.Name + ": " + c.Detail));

        var result = await forced.StartAsync(before.Snapshot, before.Regen);
        Assert.True(result.Success, result.Message);

        var during = await NextUpdateAsync(monitor, x => x.Regen.IsActive);
        Assert.Equal(RegenType.Active, during.Regen.Type);

        var after = await NextUpdateAsync(monitor, x => !x.Regen.IsActive && x.Regen.LastCompletedAt is not null);
        await monitor.StopAsync();
        Assert.False(forced.IsRunning);
        Assert.True(sim.SootPercent < 10);
    }

    [Fact]
    public async Task Forced_regen_is_blocked_when_preconditions_fail()
    {
        var profile = BuiltInProfiles.SimulatorDemo();
        profile.Preconditions.MinCoolantC = 120; // sim coolant is 86 °C
        var (_, client, monitor) = await ConnectAsync(profile);
        var forced = new ForcedRegenService(client, profile, monitor.Detector);
        await monitor.StartAsync();
        var u = await NextUpdateAsync(monitor, x => x.Snapshot.CoolantTempC is not null);
        var result = await forced.StartAsync(u.Snapshot, u.Regen);
        await monitor.StopAsync();
        Assert.False(result.Success);
        Assert.Contains("Engine warm", result.Message);
    }

    [Fact]
    public void Generic_and_template_profiles_cannot_force_regen()
    {
        Assert.False(BuiltInProfiles.Generic().SupportsForcedRegen);
        var template = BuiltInProfiles.CustomTemplate();
        Assert.False(template.SupportsForcedRegen);
        Assert.Contains(template.Validate(), e => e.Contains("XX"));
    }

    [Fact]
    public void Profile_json_round_trips()
    {
        var json = BuiltInProfiles.SimulatorDemo().ToJson();
        var back = ManufacturerProfile.FromJson(json);
        Assert.Equal("3101F0F0", back.ForcedRegen!.StartCommand);
        Assert.Equal(0.01, back.SootMassGrams!.Scale);
    }
}
