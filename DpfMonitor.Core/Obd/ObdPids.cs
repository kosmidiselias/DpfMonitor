namespace DpfMonitor.Core.Obd;

/// <summary>SAE J1979 (ISO 15031-5) mode 01 PIDs used by the app.</summary>
public static class ObdPids
{
    public const byte EngineLoad = 0x04;
    public const byte CoolantTemp = 0x05;
    public const byte IntakeManifoldPressure = 0x0B;
    public const byte EngineRpm = 0x0C;
    public const byte VehicleSpeed = 0x0D;
    public const byte IntakeAirTemp = 0x0F;
    public const byte MafAirFlow = 0x10;
    public const byte FuelLevel = 0x2F;
    public const byte DistanceSinceCodesCleared = 0x31;
    public const byte BarometricPressure = 0x33;
    public const byte ControlModuleVoltage = 0x42;
    public const byte AmbientAirTemp = 0x46;
    public const byte OilTemp = 0x5C;
    public const byte FuelRate = 0x5E;
    public const byte DpfBank1 = 0x7A;
    public const byte DpfBank2 = 0x7B;
    public const byte DpfTemperature = 0x7C;
    public const byte DieselAftertreatment = 0x8B;

    // Emissions
    public const byte MonitorStatus = 0x01;
    public const byte ObdStandard = 0x1C;
    public const byte O2Sensor1Wideband = 0x24;
    public const byte CommandedEgr = 0x2C;
    public const byte EgrError = 0x2D;
    public const byte CatalystTempB1S1 = 0x3C;
    public const byte EgrStatus = 0x69;
    public const byte ExhaustGasTempBank1 = 0x78;
    public const byte NoxSensor = 0x83;
    public const byte NoxReagent = 0x85;
    public const byte ParticulateMatterSensor = 0x86;

    /// <summary>Decodes a 4-byte "PIDs supported" bitmap returned for PID 0x00, 0x20, 0x40 ...</summary>
    public static IEnumerable<byte> DecodeSupportedBitmap(byte basePid, ReadOnlySpan<byte> data)
    {
        var result = new List<byte>();
        for (int i = 0; i < Math.Min(4, data.Length) * 8; i++)
        {
            if ((data[i / 8] & (0x80 >> (i % 8))) != 0)
                result.Add((byte)(basePid + i + 1));
        }
        return result;
    }
}

public sealed record DpfPressureReading(double? DeltaPressureKpa, double? InletPressureKpa, double? OutletPressureKpa);

public sealed record DpfTemperatureReading(double? Bank1InletC, double? Bank1OutletC, double? Bank2InletC, double? Bank2OutletC);

public enum RegenType { Unknown, Passive, Active }

public sealed record AftertreatmentStatus(
    bool? RegenActive,
    RegenType RegenType,
    double? RegenTriggerPercent,
    double? AvgMinutesBetweenRegens,
    double? AvgKmBetweenRegens);

/// <summary>Decoders take the PID payload (bytes A, B, C ... after "41 xx").</summary>
public static class PidDecoder
{
    public static double? Percent(byte[] d) => d.Length >= 1 ? d[0] * 100.0 / 255.0 : null;
    public static double? TempOffset40(byte[] d) => d.Length >= 1 ? d[0] - 40 : null;
    public static double? SingleByte(byte[] d) => d.Length >= 1 ? d[0] : null;
    public static double? Rpm(byte[] d) => d.Length >= 2 ? (d[0] * 256 + d[1]) / 4.0 : null;
    public static double? Maf(byte[] d) => d.Length >= 2 ? (d[0] * 256 + d[1]) / 100.0 : null;
    public static double? Word(byte[] d) => d.Length >= 2 ? d[0] * 256 + d[1] : null;
    public static double? Voltage(byte[] d) => d.Length >= 2 ? (d[0] * 256 + d[1]) / 1000.0 : null;
    public static double? FuelRate(byte[] d) => d.Length >= 2 ? (d[0] * 256 + d[1]) / 20.0 : null;

    /// <summary>
    /// PID 7A/7B – DPF pressure. A = support bits (bit0 delta, bit1 inlet, bit2 outlet);
    /// B-C delta pressure (signed, 0.01 kPa), D-E inlet, F-G outlet (unsigned, 0.01 kPa).
    /// </summary>
    public static DpfPressureReading? DpfPressure(byte[] d)
    {
        if (d.Length < 3) return null;
        var support = d[0];
        double? delta = (support & 0x01) != 0 ? (short)(d[1] << 8 | d[2]) * 0.01 : null;
        double? inlet = (support & 0x02) != 0 && d.Length >= 5 ? (d[3] << 8 | d[4]) * 0.01 : null;
        double? outlet = (support & 0x04) != 0 && d.Length >= 7 ? (d[5] << 8 | d[6]) * 0.01 : null;
        return new DpfPressureReading(delta, inlet, outlet);
    }

    /// <summary>
    /// PID 7C – DPF temperature. A = support bits (bit0 B1 inlet, bit1 B1 outlet, bit2 B2 inlet, bit3 B2 outlet);
    /// each value is a 16-bit word, °C = word / 10 − 40.
    /// </summary>
    public static DpfTemperatureReading? DpfTemperature(byte[] d)
    {
        if (d.Length < 3) return null;
        var support = d[0];
        double? Temp(int bit, int offset) =>
            (support & (1 << bit)) != 0 && d.Length >= offset + 2 ? (d[offset] << 8 | d[offset + 1]) / 10.0 - 40.0 : null;
        return new DpfTemperatureReading(Temp(0, 1), Temp(1, 3), Temp(2, 5), Temp(3, 7));
    }

    /// <summary>
    /// PID 8B – Diesel aftertreatment status. A = support bits; B bit0 = DPF regen in progress, bit1 = regen type (1 active / 0 passive);
    /// C = normalised trigger for DPF regen (%); D-E = average minutes between regens; F-G = average km between regens.
    /// </summary>
    public static AftertreatmentStatus? Aftertreatment(byte[] d)
    {
        if (d.Length < 2) return null;
        var support = d[0];
        bool? active = (support & 0x01) != 0 ? (d[1] & 0x01) != 0 : null;
        var type = (support & 0x02) != 0 ? ((d[1] & 0x02) != 0 ? RegenType.Active : RegenType.Passive) : RegenType.Unknown;
        double? trigger = (support & 0x04) != 0 && d.Length >= 3 ? d[2] * 100.0 / 255.0 : null;
        double? minutes = (support & 0x08) != 0 && d.Length >= 5 ? d[3] << 8 | d[4] : null;
        double? km = (support & 0x10) != 0 && d.Length >= 7 ? d[5] << 8 | d[6] : null;
        return new AftertreatmentStatus(active, type, trigger, minutes, km);
    }
}
