namespace DpfMonitor.Core.Dpf;

public static class BuiltInProfiles
{
    public static ManufacturerProfile Generic() => new()
    {
        Id = "generic",
        Name = "Generic OBD-II (SAE J1979)",
        Notes = "Uses only standard PIDs (7A/7B DPF pressure, 7C DPF temperature, 8B aftertreatment status). " +
                "Forced regeneration is not available without a manufacturer profile.",
    };

    /// <summary>Profile that matches the identifiers implemented by the built-in simulator.</summary>
    public static ManufacturerProfile SimulatorDemo() => new()
    {
        Id = "sim-demo",
        Name = "Demo (simulator only)",
        Notes = "Identifiers below only exist in the built-in simulator. Do not use on a real vehicle.",
        EcuHeader = "7E0",
        EcuHeaderCan29 = "18DA10F1",
        EcuHeaderKline = "8110F1",
        SootLoadPercent = new DidReading { Request = "22F001", ByteCount = 1, Scale = 1 },
        SootMassGrams = new DidReading { Request = "22F002", ByteCount = 2, Scale = 0.01 },
        DistanceSinceLastRegenKm = new DidReading { Request = "22F003", ByteCount = 2, Scale = 1 },
        RegenActive = new DidReading { Request = "22F004", ByteCount = 1, BitMask = 0x01 },
        ForcedRegen = new ForcedRegenSequence
        {
            PreCommands = ["1003"],
            StartCommand = "3101F0F0",
            StopCommand = "3102F0F0",
            TesterPresentCommand = "3E00",
            ExpectedDurationMinutes = 2,
        },
    };

    /// <summary>A starting point for users who know their ECU's identifiers. Placeholders fail validation until replaced.</summary>
    public static ManufacturerProfile CustomTemplate() => new()
    {
        Id = "custom",
        Name = "Custom (edit me)",
        Notes = "Replace every XX with the identifiers for YOUR engine ECU, from the manufacturer's service documentation. " +
                "Wrong routine identifiers can trigger unintended ECU functions. " +
                "CAN cars: ecuHeader (11-bit) or ecuHeaderCan29. K-line (KWP2000) cars: ecuHeaderKline, 21xx reads, 31xx routines, exitSessionCommand 1081.",
        EcuHeader = "7E0",
        SootLoadPercent = new DidReading { Request = "22XXXX", ByteCount = 2, Scale = 0.01 },
        ForcedRegen = new ForcedRegenSequence
        {
            PreCommands = ["1003"],
            StartCommand = "3101XXXX",
            StopCommand = "3102XXXX",
            TesterPresentCommand = "3E00",
        },
    };

    public static IReadOnlyList<ManufacturerProfile> All() => [Generic(), SimulatorDemo()];
}
