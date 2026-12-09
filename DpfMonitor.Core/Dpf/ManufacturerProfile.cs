using System.Text.Json;
using DpfMonitor.Core.Elm;
using System.Text.Json.Serialization;

namespace DpfMonitor.Core.Dpf;

/// <summary>
/// Soot load %, forced regeneration and similar functions are NOT part of the SAE J1979 standard: every manufacturer
/// (and often every engine/ECU) uses its own UDS identifiers. A profile describes them so the app stays generic.
/// Only fill in identifiers you have verified for your exact vehicle/ECU.
/// </summary>
public sealed class ManufacturerProfile
{
    public string Id { get; set; } = "custom";
    public string Name { get; set; } = "Custom";
    public string? Notes { get; set; }

    /// <summary>Engine ECU address on 11-bit CAN (e.g. "7E0"). Null = no manufacturer functions on 11-bit CAN.</summary>
    public string? EcuHeader { get; set; }

    /// <summary>Engine ECU address on 29-bit CAN (e.g. "18DA10F1"). If null and EcuHeader is 7E0, 18DA10F1 is used.</summary>
    public string? EcuHeaderCan29 { get; set; }

    /// <summary>Engine ECU header on K-line KWP2000 (e.g. "8110F1" = physical, ECU 10, tester F1). If null and EcuHeader is 7E0, 8110F1 is used.</summary>
    public string? EcuHeaderKline { get; set; }

    /// <summary>Command that returns the ECU to its default session after a forced regen ("1001" UDS, "1081" KWP2000).</summary>
    public string ExitSessionCommand { get; set; } = "1001";

    /// <summary>Mode 22 reading giving soot load in percent.</summary>
    public DidReading? SootLoadPercent { get; set; }

    /// <summary>Mode 22 reading giving soot mass in grams.</summary>
    public DidReading? SootMassGrams { get; set; }

    /// <summary>Mode 22 reading giving distance since last successful regen (km).</summary>
    public DidReading? DistanceSinceLastRegenKm { get; set; }

    /// <summary>Mode 22 reading whose value is non-zero (after applying BitMask) while a regen is running.</summary>
    public DidReading? RegenActive { get; set; }

    public ForcedRegenSequence? ForcedRegen { get; set; }

    public HealthThresholds Thresholds { get; set; } = new();

    public RegenPreconditions Preconditions { get; set; } = new();

    [JsonIgnore]
    public bool SupportsForcedRegen => ForcedRegen is not null && ForcedRegen.Validate().Count == 0;

    [JsonIgnore]
    public bool HasManufacturerFunctions =>
        SootLoadPercent is not null || SootMassGrams is not null || DistanceSinceLastRegenKm is not null || RegenActive is not null || ForcedRegen is not null;

    /// <summary>The engine ECU header for the protocol the vehicle uses, or null if this profile has none for it.</summary>
    public string? HeaderFor(ObdProtocol protocol) => protocol.Family() switch
    {
        ProtocolFamily.Can11 => EcuHeader,
        ProtocolFamily.Can29 => EcuHeaderCan29 ?? (EcuHeader == "7E0" ? "18DA10F1" : null),
        ProtocolFamily.Kwp2000 => EcuHeaderKline ?? (EcuHeader == "7E0" ? "8110F1" : null),
        _ => null, // J1850 / ISO 9141 cars pre-date diesel DPFs and have no standard diagnostic addressing for them
    };

    /// <summary>Why manufacturer functions can't be used on this protocol, or null if they can.</summary>
    public string? ProtocolUnsupportedReason(ObdProtocol protocol) =>
        !HasManufacturerFunctions || HeaderFor(protocol) is not null ? null
        : $"The '{Name}' profile has no engine-ECU address for {protocol.DisplayName()}.";

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.ManufacturerProfile);

    public static ManufacturerProfile FromJson(string json) =>
        JsonSerializer.Deserialize(json, ProfileJsonContext.Default.ManufacturerProfile)
        ?? throw new JsonException("Profile JSON is empty");

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name)) errors.Add("Name is required.");
        CheckHeader(EcuHeader, 3, "ecuHeader", "11-bit CAN ID, e.g. 7E0");
        CheckHeader(EcuHeaderCan29, 8, "ecuHeaderCan29", "29-bit CAN ID, e.g. 18DA10F1");
        CheckHeader(EcuHeaderKline, 6, "ecuHeaderKline", "3 header bytes, e.g. 8110F1");
        var exit = ExitSessionCommand.Replace(" ", "");
        if (exit.Length < 4 || exit.Length % 2 != 0 || !exit.All(Uri.IsHexDigit) || !exit.StartsWith("10", StringComparison.Ordinal))
            errors.Add("exitSessionCommand must be a hex 10xx request, e.g. 1001 or 1081.");
        foreach (var (name, did) in new[] { ("sootLoadPercent", SootLoadPercent), ("sootMassGrams", SootMassGrams), ("distanceSinceLastRegenKm", DistanceSinceLastRegenKm), ("regenActive", RegenActive) })
            if (did is not null) errors.AddRange(did.Validate().Select(e => $"{name}: {e}"));
        if (ForcedRegen is not null) errors.AddRange(ForcedRegen.Validate().Select(e => $"forcedRegen: {e}"));
        return errors;

        void CheckHeader(string? h, int length, string field, string example)
        {
            if (h is not null && (h.Length != length || !h.All(Uri.IsHexDigit)))
                errors.Add($"{field} must be {length} hex digits ({example}).");
        }
    }
}

/// <summary>
/// A data read: UDS ReadDataByIdentifier (22 xx xx, CAN) or KWP2000 ReadDataByLocalIdentifier (21 xx, K-line).
/// value = raw * Scale + Offset.
/// </summary>
public sealed class DidReading
{
    /// <summary>Full request in hex, e.g. "22XXXX" (UDS) or "21XX" (KWP2000).</summary>
    public string Request { get; set; } = "";
    /// <summary>Offset of the first value byte after the echoed prefix ("62 DID DID" or "61 LID").</summary>
    public int ByteOffset { get; set; }
    /// <summary>1–4 bytes, big-endian.</summary>
    public int ByteCount { get; set; } = 1;
    public bool Signed { get; set; }
    public double Scale { get; set; } = 1;
    public double Offset { get; set; }
    /// <summary>Optional mask applied to the raw integer before scaling (useful for status bits).</summary>
    public long? BitMask { get; set; }

    public List<string> Validate()
    {
        var errors = new List<string>();
        var r = Request.Replace(" ", "");
        if (r.Length < 4 || r.Length % 2 != 0 || !r.All(Uri.IsHexDigit) ||
            !(r.StartsWith("22", StringComparison.Ordinal) || r.StartsWith("21", StringComparison.Ordinal)))
            errors.Add($"request '{Request}' must be hex: 22xxxx (UDS) or 21xx (KWP2000).");
        if (ByteCount is < 1 or > 4) errors.Add("byteCount must be 1-4.");
        if (ByteOffset < 0) errors.Add("byteOffset must be >= 0.");
        return errors;
    }

    /// <summary>Number of identifier bytes the ECU echoes after the service byte (2 for 22 xx xx, 1 for 21 xx).</summary>
    [JsonIgnore]
    public int EchoedBytes => Math.Max(1, Math.Min(2, Request.Replace(" ", "").Length / 2 - 1));

    public double? Decode(byte[] payload)
    {
        if (payload.Length < ByteOffset + ByteCount) return null;
        long raw = 0;
        for (int i = 0; i < ByteCount; i++) raw = raw << 8 | payload[ByteOffset + i];
        if (Signed)
        {
            var bits = ByteCount * 8;
            if ((raw & (1L << (bits - 1))) != 0) raw -= 1L << bits;
        }
        if (BitMask is { } mask) raw &= mask;
        return raw * Scale + Offset;
    }
}

/// <summary>
/// UDS commands that start a service/forced regeneration. Typical shape:
/// 10 03 (extended session) → optional 27 xx security access → 31 01 RID RID (start routine), with 3E 00 keep-alive.
/// </summary>
public sealed class ForcedRegenSequence
{
    /// <summary>Commands sent before the start command, e.g. ["1003"]. Each must get a positive response.</summary>
    public List<string> PreCommands { get; set; } = new();

    /// <summary>Requires a seed/key unlock (service 0x27) with a manufacturer algorithm registered in code.</summary>
    public bool RequiresSecurityAccess { get; set; }
    /// <summary>Security access level for requestSeed (odd number, e.g. 1 or 3).</summary>
    public int SecurityAccessLevel { get; set; } = 1;

    /// <summary>Routine start, e.g. "3101XXXX" (UDS) or "31XX" (KWP2000 StartRoutineByLocalIdentifier).</summary>
    public string StartCommand { get; set; } = "";
    /// <summary>Routine stop, e.g. "3102XXXX". Optional.</summary>
    public string? StopCommand { get; set; }

    /// <summary>Tester present keep-alive while in a non-default session (e.g. "3E00"). Null = none.</summary>
    public string? TesterPresentCommand { get; set; } = "3E00";
    public int TesterPresentIntervalMs { get; set; } = 2000;

    /// <summary>Generous timeout: some ECUs answer 7F 31 78 (response pending) for a while.</summary>
    public int StartTimeoutMs { get; set; } = 10000;

    /// <summary>Expected regen duration, used for UI progress only.</summary>
    public int ExpectedDurationMinutes { get; set; } = 25;

    /// <summary>Identifier bytes echoed in the positive response: 3 for UDS 31 01 xx xx, 1 for KWP2000 31 xx.</summary>
    public static int EchoedBytesFor(string command) => Math.Max(1, Math.Min(3, command.Replace(" ", "").Length / 2 - 1));

    public List<string> Validate()
    {
        var errors = new List<string>();
        foreach (var c in PreCommands) Check(c, "preCommands");
        Check(StartCommand, "startCommand", mustStartWith: "31");
        if (StopCommand is not null) Check(StopCommand, "stopCommand", mustStartWith: "31");
        if (TesterPresentCommand is not null) Check(TesterPresentCommand, "testerPresentCommand");
        if (SecurityAccessLevel % 2 == 0) errors.Add("securityAccessLevel must be odd (requestSeed).");
        return errors;

        void Check(string cmd, string field, string? mustStartWith = null)
        {
            var c = cmd.Replace(" ", "");
            if (c.Length < 2 || c.Length % 2 != 0 || !c.All(Uri.IsHexDigit))
                errors.Add($"{field} '{cmd}' is not valid hex (replace any XX placeholders with real bytes).");
            else if (mustStartWith is not null && !c.StartsWith(mustStartWith, StringComparison.Ordinal))
                errors.Add($"{field} must start with {mustStartWith}.");
        }
    }
}

/// <summary>Heuristic thresholds for the health estimate. Tune them for your vehicle.</summary>
public sealed class HealthThresholds
{
    /// <summary>Flow resistance = ΔP (kPa) / MAF (g/s). Values above these are flagged.</summary>
    public double FlowResistanceWarn { get; set; } = 0.12;
    public double FlowResistanceHigh { get; set; } = 0.22;
    public double FlowResistanceCritical { get; set; } = 0.35;
    /// <summary>Below this ΔP at high flow the filter may be cracked/removed or the sensor faulty.</summary>
    public double LowDeltaPressureKpa { get; set; } = 0.3;
    public double HighFlowGps { get; set; } = 40;
    /// <summary>Minimum MAF for a meaningful resistance estimate.</summary>
    public double MinFlowForEstimateGps { get; set; } = 6;

    public double SootWarnPercent { get; set; } = 70;
    public double SootHighPercent { get; set; } = 90;
    public double SootCriticalPercent { get; set; } = 110;

    public double FrequentRegenKm { get; set; } = 150;
    public double VeryFrequentRegenKm { get; set; } = 80;

    /// <summary>Temperature heuristic for regen detection when PID 8B is unavailable.</summary>
    public double RegenInletTempC { get; set; } = 450;
    public double RegenOutletTempC { get; set; } = 520;
}

/// <summary>Conditions that must be met before a forced regen may be requested.</summary>
public sealed class RegenPreconditions
{
    public double MinRpm { get; set; } = 500;
    public double MaxSpeedKmh { get; set; } = 0;
    public double MinCoolantC { get; set; } = 70;
    public double MinFuelPercent { get; set; } = 25;
    public double MinBatteryVoltage { get; set; } = 12.5;
    /// <summary>Optional: only allow if soot / regen trigger is at least this high (0 = no minimum).</summary>
    public double MinSootPercent { get; set; } = 0;
}

/// <summary>Source-generated (trim/AOT-safe, required for iOS) JSON metadata.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(ManufacturerProfile))]
[JsonSerializable(typeof(List<ManufacturerProfile>))]
public sealed partial class ProfileJsonContext : JsonSerializerContext;
