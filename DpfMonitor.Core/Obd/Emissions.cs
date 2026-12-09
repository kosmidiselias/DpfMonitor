namespace DpfMonitor.Core.Obd;

public enum MonitorStatus { NotSupported, Ready, NotReady }

public sealed record ReadinessMonitor(string Name, MonitorStatus Status);

/// <summary>PID 01 01 – check-engine lamp (MIL), stored-code count and emission readiness monitors.</summary>
public sealed record ReadinessStatus(bool MilOn, int DtcCount, bool IsDiesel, IReadOnlyList<ReadinessMonitor> Monitors)
{
    public int ReadyCount => Monitors.Count(m => m.Status == MonitorStatus.Ready);
    public int NotReadyCount => Monitors.Count(m => m.Status == MonitorStatus.NotReady);
    public int SupportedCount => Monitors.Count(m => m.Status != MonitorStatus.NotSupported);
}

public sealed record NoxReading(double? Bank1Sensor1Ppm, double? Bank1Sensor2Ppm);

public sealed record ReagentStatus(double? AvgConsumptionLph, double? DemandedConsumptionLph, double? TankLevelPercent);

public sealed record EgrStatus(double? CommandedPercent, double? ActualPercent, double? ErrorPercent);

/// <summary>Decoders for emissions-related SAE J1979 PIDs (payload = bytes after "41 xx").</summary>
public static class EmissionsDecoder
{
    /// <summary>PID 01: A bit7 = MIL, A0-6 = DTC count; B bit3 = compression ignition; B0-2 supported / B4-6 incomplete
    /// (misfire, fuel, components); C = engine-specific monitors supported; D = incomplete.</summary>
    public static ReadinessStatus? Readiness(byte[] d)
    {
        if (d.Length < 4) return null;
        bool diesel = (d[1] & 0x08) != 0;
        var monitors = new List<ReadinessMonitor>();
        string[] common = ["Misfire", "Fuel system", "Components"];
        for (int i = 0; i < 3; i++)
            monitors.Add(new(common[i], Status((d[1] & (1 << i)) != 0, (d[1] & (1 << (i + 4))) != 0)));

        string?[] names = diesel
            ? ["NMHC catalyst", "NOx / SCR", null, "Boost pressure", null, "Exhaust gas sensor", "Particulate filter", "EGR / VVT"]
            : ["Catalyst", "Heated catalyst", "Evaporative system", "Secondary air", null, "Oxygen sensor", "Oxygen sensor heater", "EGR / VVT"];
        for (int i = 0; i < 8; i++)
            if (names[i] is { } name)
                monitors.Add(new(name, Status((d[2] & (1 << i)) != 0, (d[3] & (1 << i)) != 0)));

        return new ReadinessStatus((d[0] & 0x80) != 0, d[0] & 0x7F, diesel, monitors);

        static MonitorStatus Status(bool supported, bool incomplete) =>
            !supported ? MonitorStatus.NotSupported : incomplete ? MonitorStatus.NotReady : MonitorStatus.Ready;
    }

    /// <summary>PID 1C – OBD standard the vehicle conforms to.</summary>
    public static string? ObdStandard(byte[] d) => d.Length < 1 ? null : d[0] switch
    {
        1 => "OBD-II (CARB)",
        2 => "OBD (EPA)",
        3 => "OBD and OBD-II",
        4 => "OBD-I",
        5 => "Not OBD compliant",
        6 => "EOBD (Europe)",
        7 => "EOBD and OBD-II",
        8 => "EOBD and OBD",
        9 => "EOBD, OBD and OBD-II",
        10 => "JOBD (Japan)",
        11 => "JOBD and OBD-II",
        12 => "JOBD and EOBD",
        13 => "JOBD, EOBD and OBD-II",
        _ => $"Standard code {d[0]}",
    };

    /// <summary>PID 24 – O2 sensor 1 wide-band: A-B = equivalence ratio (λ) × 2/65536.</summary>
    public static double? Lambda(byte[] d) => d.Length >= 2 ? (d[0] * 256 + d[1]) * 2.0 / 65536 : null;

    /// <summary>PID 3C – catalyst temperature bank 1 sensor 1: (256A+B)/10 − 40 °C.</summary>
    public static double? CatalystTemp(byte[] d) => d.Length >= 2 ? (d[0] * 256 + d[1]) / 10.0 - 40 : null;

    /// <summary>PID 69 – commanded EGR and EGR error. A = support (bit0 commanded, bit1 actual, bit2 error);
    /// B commanded %, C actual %, D error % (×100/128 − 100).</summary>
    public static EgrStatus? Egr(byte[] d)
    {
        if (d.Length < 4) return null;
        return new EgrStatus(
            (d[0] & 0x01) != 0 ? d[1] * 100.0 / 255 : null,
            (d[0] & 0x02) != 0 ? d[2] * 100.0 / 255 : null,
            (d[0] & 0x04) != 0 ? d[3] * 100.0 / 128 - 100 : null);
    }

    /// <summary>PID 78 – exhaust gas temperature bank 1. A = support (bit0 sensor 1 …); each sensor (256B+C)/10 − 40 °C.
    /// Returns sensor 1 (or the first supported).</summary>
    public static double? ExhaustGasTemp(byte[] d)
    {
        if (d.Length < 3) return null;
        for (int i = 0; i < 4; i++)
            if ((d[0] & (1 << i)) != 0 && d.Length >= 3 + i * 2)
                return (d[1 + i * 2] * 256 + d[2 + i * 2]) / 10.0 - 40;
        return null;
    }

    /// <summary>PID 83 – NOx sensor. A = support (bit0 B1S1, bit1 B1S2 …); each value 256B+C ppm.</summary>
    public static NoxReading? Nox(byte[] d)
    {
        if (d.Length < 3) return null;
        double? Ppm(int bit, int offset) => (d[0] & (1 << bit)) != 0 && d.Length >= offset + 2 ? d[offset] * 256 + d[offset + 1] : null;
        return new NoxReading(Ppm(0, 1), Ppm(1, 3));
    }

    /// <summary>PID 85 – NOx reagent (AdBlue/DEF) system. A = support; B-C avg consumption, D-E demanded consumption
    /// (0.005 L/h per bit); F = tank level (%).</summary>
    public static ReagentStatus? Reagent(byte[] d)
    {
        if (d.Length < 6) return null;
        return new ReagentStatus(
            (d[0] & 0x01) != 0 ? (d[1] * 256 + d[2]) * 0.005 : null,
            (d[0] & 0x02) != 0 ? (d[3] * 256 + d[4]) * 0.005 : null,
            (d[0] & 0x04) != 0 ? d[5] * 100.0 / 255 : null);
    }

    /// <summary>PID 86 – particulate matter sensor. A = support (bit0 bank 1); B-C mass concentration × 0.0125 mg/m³.</summary>
    public static double? ParticulateMatter(byte[] d) =>
        d.Length >= 3 && (d[0] & 0x01) != 0 ? (d[1] * 256 + d[2]) * 0.0125 : null;
}
