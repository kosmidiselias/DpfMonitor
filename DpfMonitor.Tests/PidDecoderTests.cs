using DpfMonitor.Core.Obd;

namespace DpfMonitor.Tests;

public class PidDecoderTests
{
    [Fact]
    public void Dpf_pressure_decodes_signed_delta()
    {
        // support=0x07, delta=-0.50 kPa (0xFFCE), inlet=101.50, outlet=101.00
        var p = PidDecoder.DpfPressure([0x07, 0xFF, 0xCE, 0x27, 0xA6, 0x27, 0x74])!;
        Assert.Equal(-0.50, p.DeltaPressureKpa!.Value, 2);
        Assert.Equal(101.50, p.InletPressureKpa!.Value, 2);
        Assert.Equal(101.00, p.OutletPressureKpa!.Value, 2);
    }

    [Fact]
    public void Dpf_pressure_respects_support_bits()
    {
        var p = PidDecoder.DpfPressure([0x01, 0x01, 0x2C, 0, 0, 0, 0])!;
        Assert.Equal(3.00, p.DeltaPressureKpa!.Value, 2);
        Assert.Null(p.InletPressureKpa);
        Assert.Null(p.OutletPressureKpa);
    }

    [Fact]
    public void Aftertreatment_decodes_regen_flags()
    {
        var a = PidDecoder.Aftertreatment([0x1F, 0x03, 0xFF, 0x01, 0x9A, 0x01, 0x31])!;
        Assert.True(a.RegenActive);
        Assert.Equal(RegenType.Active, a.RegenType);
        Assert.Equal(100, a.RegenTriggerPercent!.Value, 1);
        Assert.Equal(410, a.AvgMinutesBetweenRegens);
        Assert.Equal(305, a.AvgKmBetweenRegens);
    }

    [Fact]
    public void Aftertreatment_unsupported_regen_bit_is_null()
    {
        var a = PidDecoder.Aftertreatment([0x04, 0x01, 0x80, 0, 0, 0, 0])!;
        Assert.Null(a.RegenActive);
        Assert.Equal(RegenType.Unknown, a.RegenType);
    }

    [Fact]
    public void Supported_bitmap()
    {
        var pids = ObdPids.DecodeSupportedBitmap(0x80, [0x00, 0x20, 0x00, 0x00]).ToList();
        Assert.Equal([ObdPids.DieselAftertreatment], pids);
    }
}
