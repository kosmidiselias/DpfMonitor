namespace DpfMonitor.Core.Obd;

/// <summary>One polling cycle's worth of live data. Null means "not supported or not read yet".</summary>
public sealed record ObdSnapshot
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;

    public double? EngineRpm { get; init; }
    public double? VehicleSpeedKmh { get; init; }
    public double? CoolantTempC { get; init; }
    public double? OilTempC { get; init; }
    public double? IntakeAirTempC { get; init; }
    public double? EngineLoadPercent { get; init; }
    public double? MafGramsPerSec { get; init; }
    public double? FuelLevelPercent { get; init; }
    public double? FuelRateLph { get; init; }
    public double? BatteryVoltage { get; init; }
    public double? DistanceSinceCodesClearedKm { get; init; }

    public DpfPressureReading? DpfPressure { get; init; }
    public DpfTemperatureReading? DpfTemperature { get; init; }
    public AftertreatmentStatus? Aftertreatment { get; init; }

    // Emissions ("smog") – standard PIDs
    public ReadinessStatus? Readiness { get; init; }
    public string? ObdStandard { get; init; }
    public NoxReading? Nox { get; init; }
    public double? ParticulateMgM3 { get; init; }
    public EgrStatus? Egr { get; init; }
    public double? ExhaustGasTempC { get; init; }
    public double? CatalystTempC { get; init; }
    public double? Lambda { get; init; }
    public ReagentStatus? Reagent { get; init; }

    // Manufacturer-specific (from the active profile, mode 22)
    public double? SootLoadPercent { get; init; }
    public double? SootMassGrams { get; init; }
    public double? DistanceSinceLastRegenKm { get; init; }
    public bool? ProfileRegenActive { get; init; }

    public bool EngineRunning => EngineRpm is > 400;
}
