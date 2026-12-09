namespace DpfMonitor.Core.Elm;

/// <summary>OBD-II protocols, numbered as the ELM327 numbers them (AT SP n / AT DPN).</summary>
public enum ObdProtocol
{
    Auto = 0,
    J1850Pwm = 1,
    J1850Vpw = 2,
    Iso9141 = 3,
    Kwp5Baud = 4,
    KwpFast = 5,
    Can11Bit500k = 6,
    Can29Bit500k = 7,
    Can11Bit250k = 8,
    Can29Bit250k = 9,
}

public enum ProtocolFamily { Unknown, J1850, Iso9141, Kwp2000, Can11, Can29 }

public static class ObdProtocols
{
    /// <summary>Explicit protocols, in the order tried when the adapter's own auto-search fails (most common first).</summary>
    public static IReadOnlyList<ObdProtocol> SearchOrder { get; } =
    [
        ObdProtocol.Can11Bit500k, ObdProtocol.Can29Bit500k, ObdProtocol.Can11Bit250k, ObdProtocol.Can29Bit250k,
        ObdProtocol.KwpFast, ObdProtocol.Kwp5Baud, ObdProtocol.Iso9141, ObdProtocol.J1850Vpw, ObdProtocol.J1850Pwm,
    ];

    public static IReadOnlyList<ObdProtocol> All { get; } = [ObdProtocol.Auto, .. SearchOrder];

    public static ProtocolFamily Family(this ObdProtocol p) => p switch
    {
        ObdProtocol.J1850Pwm or ObdProtocol.J1850Vpw => ProtocolFamily.J1850,
        ObdProtocol.Iso9141 => ProtocolFamily.Iso9141,
        ObdProtocol.Kwp5Baud or ObdProtocol.KwpFast => ProtocolFamily.Kwp2000,
        ObdProtocol.Can11Bit500k or ObdProtocol.Can11Bit250k => ProtocolFamily.Can11,
        ObdProtocol.Can29Bit500k or ObdProtocol.Can29Bit250k => ProtocolFamily.Can29,
        _ => ProtocolFamily.Unknown,
    };

    public static bool IsCan(this ObdProtocol p) => p.Family() is ProtocolFamily.Can11 or ProtocolFamily.Can29;

    public static string DisplayName(this ObdProtocol p) => p switch
    {
        ObdProtocol.Auto => "Automatic (recommended)",
        ObdProtocol.J1850Pwm => "SAE J1850 PWM (41.6k) – older Ford",
        ObdProtocol.J1850Vpw => "SAE J1850 VPW (10.4k) – older GM",
        ObdProtocol.Iso9141 => "ISO 9141-2 (K-line)",
        ObdProtocol.Kwp5Baud => "ISO 14230-4 KWP2000 (5-baud init)",
        ObdProtocol.KwpFast => "ISO 14230-4 KWP2000 (fast init)",
        ObdProtocol.Can11Bit500k => "ISO 15765-4 CAN 11-bit 500k",
        ObdProtocol.Can29Bit500k => "ISO 15765-4 CAN 29-bit 500k",
        ObdProtocol.Can11Bit250k => "ISO 15765-4 CAN 11-bit 250k",
        ObdProtocol.Can29Bit250k => "ISO 15765-4 CAN 29-bit 250k",
        _ => p.ToString(),
    };

    /// <summary>Header for functional (broadcast) OBD requests – what generic mode 01 PIDs use.</summary>
    public static string FunctionalHeader(this ObdProtocol p) => p.Family() switch
    {
        ProtocolFamily.Can11 => "7DF",
        ProtocolFamily.Can29 => "18DB33F1",
        ProtocolFamily.Kwp2000 => "C133F1",
        ProtocolFamily.Iso9141 => "686AF1",
        ProtocolFamily.J1850 => p == ObdProtocol.J1850Pwm ? "616AF1" : "686AF1",
        _ => "7DF",
    };

    /// <summary>Parses AT DPN output: "6", or "A6" when found by auto-search.</summary>
    public static ObdProtocol? ParseDpn(string? text)
    {
        var t = text?.Trim().ToUpperInvariant().TrimStart('A');
        return t is { Length: 1 } && int.TryParse(t, out var n) && n is >= 1 and <= 9 ? (ObdProtocol)n : null;
    }
}
