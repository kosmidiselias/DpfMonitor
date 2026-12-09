using DpfMonitor.Core.Elm;
using DpfMonitor.Core.Obd;

namespace DpfMonitor.Tests;

public class ElmParserTests
{
    [Theory]
    [InlineData("41 0C 1A F8\r\r", 1726.0)]
    [InlineData("410C1AF8\r", 1726.0)]
    [InlineData("SEARCHING...\r41 0C 1A F8\r", 1726.0)]
    [InlineData("010C\r41 0C 1A F8\r", 1726.0)] // echo on
    public void Parses_single_frame_rpm(string raw, double expected)
    {
        var r = ElmResponseParser.Parse(raw, [0x41, 0x0C], "010C");
        Assert.True(r.IsOk);
        Assert.Equal(expected, PidDecoder.Rpm(r.Data));
    }

    [Fact]
    public void Picks_matching_message_when_multiple_ecus_answer()
    {
        var r = ElmResponseParser.Parse("41 00 98 3B 80 11\r41 00 80 00 00 01\r", [0x41, 0x00]);
        Assert.True(r.IsOk);
        Assert.Equal(new byte[] { 0x98, 0x3B, 0x80, 0x11 }, r.Data);
    }

    [Fact]
    public void Reassembles_isotp_multiframe_and_trims_padding()
    {
        // 41 7C + 9 bytes = 11 bytes => 00B
        const string raw = "00B\r0: 41 7C 03 0A 32 09\r1: C4 00 00 00 00 AA AA\r";
        var r = ElmResponseParser.Parse(raw, [0x41, 0x7C]);
        Assert.True(r.IsOk);
        Assert.Equal(9, r.Data.Length);
        var t = PidDecoder.DpfTemperature(r.Data)!;
        Assert.Equal(221.0, t.Bank1InletC!.Value, 1);   // 0x0A32 = 2610 → 261.0 − 40
        Assert.Equal(210.0, t.Bank1OutletC!.Value, 1);  // 0x09C4 = 2500 → 250.0 − 40
        Assert.Null(t.Bank2InletC);
    }

    [Theory]
    [InlineData("NO DATA\r", ObdResponseStatus.NoData)]
    [InlineData("UNABLE TO CONNECT\r", ObdResponseStatus.Error)]
    [InlineData("?\r", ObdResponseStatus.Error)]
    public void Reports_adapter_errors(string raw, ObdResponseStatus status) =>
        Assert.Equal(status, ElmResponseParser.Parse(raw, [0x41, 0x7A]).Status);

    [Fact]
    public void Negative_response_with_pending_then_positive_returns_positive()
    {
        var r = ElmResponseParser.Parse("7F 31 78\r71 01 F0 F0 00\r", [0x71, 0x01, 0xF0, 0xF0]);
        Assert.True(r.IsOk);
        Assert.Equal(new byte[] { 0x00 }, r.Data);
    }

    [Fact]
    public void Negative_response_is_decoded()
    {
        var r = ElmResponseParser.Parse("7F 31 22\r", [0x71, 0x01, 0x12, 0x34]);
        Assert.Equal(ObdResponseStatus.NegativeResponse, r.Status);
        Assert.Equal((byte)0x22, r.NegativeResponseCode);
        Assert.Equal("Conditions not correct", r.NegativeResponseText);
    }

    [Fact]
    public void Expected_prefix_for_requests()
    {
        Assert.Equal(new byte[] { 0x41, 0x0C }, ElmResponseParser.ExpectedPrefixFor("010C", 1));
        Assert.Equal(new byte[] { 0x62, 0xF1, 0x90 }, ElmResponseParser.ExpectedPrefixFor("22F190", 2));
        Assert.Equal(new byte[] { 0x71, 0x01, 0x12, 0x34 }, ElmResponseParser.ExpectedPrefixFor("31011234", 3));
    }
}
