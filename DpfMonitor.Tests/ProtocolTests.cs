using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Elm;
using DpfMonitor.Core.Services;
using DpfMonitor.Core.Simulation;

namespace DpfMonitor.Tests;

public class ProtocolTests
{
    private static async Task<(SimulatedElmTransport sim, Elm327Client client)> ConnectAsync(
        ObdProtocol vehicle, ObdProtocol preferred = ObdProtocol.Auto, bool autoBroken = false)
    {
        var sim = new SimulatedElmTransport { ResponseDelay = TimeSpan.Zero, VehicleProtocol = vehicle, AutoSearchBroken = autoBroken };
        await sim.ConnectAsync();
        var client = new Elm327Client(sim) { PreferredProtocol = preferred };
        await client.InitializeAsync();
        return (sim, client);
    }

    [Theory]
    [InlineData(ObdProtocol.Can11Bit500k)]
    [InlineData(ObdProtocol.Can29Bit500k)]
    [InlineData(ObdProtocol.Can11Bit250k)]
    [InlineData(ObdProtocol.KwpFast)]
    [InlineData(ObdProtocol.Kwp5Baud)]
    [InlineData(ObdProtocol.Iso9141)]
    [InlineData(ObdProtocol.J1850Vpw)]
    [InlineData(ObdProtocol.J1850Pwm)]
    public async Task Auto_detects_every_protocol_and_reads_dpf_data(ObdProtocol vehicle)
    {
        var (_, client) = await ConnectAsync(vehicle);
        Assert.Equal(vehicle, client.Protocol);

        var monitor = new DpfMonitorService(client, BuiltInProfiles.Generic());
        await monitor.StartAsync();
        await monitor.StopAsync();
        Assert.Contains((byte)0x7C, monitor.SupportedPids);

        // Long (9-byte) PID 7C: ISO-TP multi-frame on CAN, one line on K-line/J1850 – both must decode.
        var temp = await client.QueryAsync("017C");
        Assert.True(temp.IsOk, temp.Error);
        Assert.Equal(9, temp.Data.Length);
    }

    [Fact]
    public async Task Falls_back_to_explicit_search_when_adapter_auto_search_fails()
    {
        var (_, client) = await ConnectAsync(ObdProtocol.KwpFast, autoBroken: true);
        Assert.Equal(ObdProtocol.KwpFast, client.Protocol);
    }

    [Fact]
    public async Task Explicit_wrong_protocol_gives_clear_error()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ConnectAsync(ObdProtocol.KwpFast, preferred: ObdProtocol.Can11Bit500k));
        Assert.Contains("ISO 15765-4 CAN 11-bit 500k", ex.Message);
        Assert.Contains("Automatic", ex.Message);
    }

    [Theory]
    [InlineData(ObdProtocol.Can11Bit500k, "7E0")]
    [InlineData(ObdProtocol.Can29Bit250k, "18DA10F1")]
    [InlineData(ObdProtocol.KwpFast, "8110F1")]
    [InlineData(ObdProtocol.Iso9141, null)]
    [InlineData(ObdProtocol.J1850Pwm, null)]
    public void Profile_header_is_chosen_per_protocol(ObdProtocol protocol, string? expected)
    {
        var profile = new ManufacturerProfile { Name = "x", EcuHeader = "7E0", SootLoadPercent = new DidReading { Request = "22F001" } };
        Assert.Equal(expected, profile.HeaderFor(protocol));
        Assert.Equal(expected is null, profile.ProtocolUnsupportedReason(protocol) is not null);
    }

    [Fact]
    public void Generic_profile_works_on_any_protocol()
    {
        foreach (var p in ObdProtocols.SearchOrder)
            Assert.Null(BuiltInProfiles.Generic().ProtocolUnsupportedReason(p));
    }

    [Theory]
    [InlineData("A6", ObdProtocol.Can11Bit500k)]
    [InlineData("5", ObdProtocol.KwpFast)]
    [InlineData("A9", ObdProtocol.Can29Bit250k)]
    [InlineData("?", null)]
    public void Parses_dpn(string text, ObdProtocol? expected) => Assert.Equal(expected, ObdProtocols.ParseDpn(text));

    [Fact]
    public void Validates_header_lengths_and_kwp_requests()
    {
        var p = new ManufacturerProfile { Name = "x", EcuHeader = "7E", EcuHeaderCan29 = "18DA10", EcuHeaderKline = "8110F1" };
        var errors = p.Validate();
        Assert.Contains(errors, e => e.StartsWith("ecuHeader must"));
        Assert.Contains(errors, e => e.StartsWith("ecuHeaderCan29"));
        Assert.DoesNotContain(errors, e => e.StartsWith("ecuHeaderKline"));

        var kwp = new DidReading { Request = "21F1" };
        Assert.Empty(kwp.Validate());
        Assert.Equal(1, kwp.EchoedBytes);
        Assert.Equal(2, new DidReading { Request = "22F001" }.EchoedBytes);
        Assert.Equal(1, ForcedRegenSequence.EchoedBytesFor("31B5"));
        Assert.Equal(3, ForcedRegenSequence.EchoedBytesFor("3101F0F0"));
    }

    [Theory]
    [InlineData(ObdProtocol.Can29Bit500k)]
    [InlineData(ObdProtocol.KwpFast)]
    public async Task Manufacturer_reads_and_forced_regen_work_on_29bit_can_and_kline(ObdProtocol vehicle)
    {
        var profile = BuiltInProfiles.SimulatorDemo();
        var (sim, client) = await ConnectAsync(vehicle);
        sim.RegenSpeed = 200;
        var monitor = new DpfMonitorService(client, profile) { PollInterval = TimeSpan.FromMilliseconds(20) };
        var forced = new ForcedRegenService(client, profile, monitor.Detector);
        Assert.Null(forced.UnavailableReason);

        var tcs = new TaskCompletionSource<MonitorUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Updated += u => { if (u.Snapshot.SootLoadPercent is not null && u.Snapshot.CoolantTempC is not null) tcs.TrySetResult(u); };
        await monitor.StartAsync();
        var u = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10)); // manufacturer DID read via the protocol's ECU header

        var result = await forced.StartAsync(u.Snapshot, u.Regen);
        await monitor.StopAsync();
        Assert.True(result.Success, result.Message);
        Assert.True(sim.Regenerating);
    }

    [Fact]
    public async Task Kwp_local_identifier_read_works()
    {
        var (_, client) = await ConnectAsync(ObdProtocol.KwpFast);
        await client.SetHeaderAsync("8110F1");
        var did = new DidReading { Request = "21F1" };
        var r = await client.QueryAsync(did.Request, did.EchoedBytes);
        Assert.True(r.IsOk, r.Error);
        Assert.InRange(did.Decode(r.Data)!.Value, 70, 90);
    }

    [Fact]
    public async Task Forced_regen_unavailable_on_protocol_without_address()
    {
        var profile = BuiltInProfiles.SimulatorDemo();
        var (_, client) = await ConnectAsync(ObdProtocol.Iso9141);
        var forced = new ForcedRegenService(client, profile, new RegenDetector());
        Assert.Contains("ISO 9141-2", forced.UnavailableReason);
    }
}
