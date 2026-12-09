using System.Globalization;
using System.Text.RegularExpressions;

namespace DpfMonitor.Core.Elm;

/// <summary>
/// Parses the text an ELM327 returns (between the command and the '&gt;' prompt), with headers off (ATH0).
/// Handles spaces on/off, echo, single-frame lines from multiple ECUs, CAN ISO-TP multi-frame output
/// ("00A" length line followed by "0:", "1:" ... frames), and UDS negative responses (7F xx nn).
/// </summary>
public static partial class ElmResponseParser
{
    private static readonly string[] NoDataMarkers = ["NO DATA"];
    private static readonly string[] ErrorMarkers =
    [
        "?", "UNABLE TO CONNECT", "CAN ERROR", "BUS ERROR", "BUS BUSY", "FB ERROR", "DATA ERROR",
        "STOPPED", "BUFFER FULL", "ERR", "LV RESET", "ACT ALERT",
    ];

    [GeneratedRegex(@"^([0-9A-F]):(.*)$")]
    private static partial Regex FrameLineRegex();

    [GeneratedRegex(@"^[0-9A-F]{3}$")]
    private static partial Regex LengthLineRegex();

    /// <summary>Splits raw ELM output into trimmed, non-empty, upper-case lines, dropping echo and status noise.</summary>
    public static List<string> CleanLines(string raw, string? sentCommand = null)
    {
        var echo = sentCommand?.Replace(" ", "").ToUpperInvariant();
        var lines = new List<string>();
        foreach (var part in raw.Replace("\n", "\r").Split('\r'))
        {
            var line = part.Trim().TrimEnd('>').Trim().ToUpperInvariant();
            if (line.Length == 0) continue;
            if (line.StartsWith("SEARCHING", StringComparison.Ordinal)) continue;
            if (line.StartsWith("BUS INIT", StringComparison.Ordinal) && line.EndsWith("OK", StringComparison.Ordinal)) continue;
            if (echo is not null && line.Replace(" ", "") == echo) continue;
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>
    /// Parses a response and returns the payload that follows <paramref name="expectedPrefix"/>
    /// (e.g. 41 0C for request 01 0C, or 62 F1 90 for request 22 F1 90).
    /// </summary>
    public static ObdResponse Parse(string raw, byte[] expectedPrefix, string? sentCommand = null)
    {
        var lines = CleanLines(raw, sentCommand);
        if (lines.Count == 0) return ObdResponse.Fail(ObdResponseStatus.NoData, raw, "Empty response");

        if (lines.Any(l => NoDataMarkers.Any(m => l.Contains(m, StringComparison.Ordinal))) && !lines.Any(IsHexLine))
            return ObdResponse.Fail(ObdResponseStatus.NoData, raw);

        var error = lines.FirstOrDefault(l => !IsHexLine(l) && !FrameLineRegex().IsMatch(l) &&
                                              ErrorMarkers.Any(m => l == m || l.StartsWith(m, StringComparison.Ordinal)));
        if (error is not null && !lines.Any(IsHexLine))
            return ObdResponse.Fail(ObdResponseStatus.Error, raw, error);

        var messages = SplitMessages(lines);
        var serviceId = expectedPrefix.Length > 0 ? (byte)(expectedPrefix[0] - 0x40) : (byte)0;

        ObdResponse? negative = null;
        foreach (var msg in messages)
        {
            if (StartsWith(msg, expectedPrefix))
                return new ObdResponse(ObdResponseStatus.Ok, msg[expectedPrefix.Length..], raw);

            // 7F <service> <NRC>. NRC 0x78 = "response pending": keep looking for the real answer.
            if (msg.Length >= 3 && msg[0] == 0x7F && (expectedPrefix.Length == 0 || msg[1] == serviceId) && msg[2] != 0x78)
                negative ??= new ObdResponse(ObdResponseStatus.NegativeResponse, Array.Empty<byte>(), raw, msg[2]);
        }

        if (negative is not null) return negative;
        if (messages.Any(m => m.Length >= 3 && m[0] == 0x7F && m[2] == 0x78))
            return ObdResponse.Fail(ObdResponseStatus.Timeout, raw, "ECU response pending (0x78) without final answer");
        return ObdResponse.Fail(ObdResponseStatus.NoData, raw, "No message matched the expected response");
    }

    /// <summary>Groups lines into complete messages (re-assembling ISO-TP multi-frame output).</summary>
    public static List<byte[]> SplitMessages(IReadOnlyList<string> lines)
    {
        var messages = new List<byte[]>();
        List<byte>? multi = null;
        int expectedLength = -1;

        foreach (var line in lines)
        {
            var compact = line.Replace(" ", "");
            if (LengthLineRegex().IsMatch(compact) && !compact.Contains(':'))
            {
                Flush();
                expectedLength = int.Parse(compact, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                multi = new List<byte>();
                continue;
            }

            var frame = FrameLineRegex().Match(compact);
            if (frame.Success)
            {
                if (frame.Groups[1].Value == "0" && multi is { Count: > 0 }) Flush();
                multi ??= new List<byte>();
                multi.AddRange(HexToBytes(frame.Groups[2].Value));
                continue;
            }

            if (IsHexLine(line))
            {
                Flush();
                messages.Add(HexToBytes(compact));
            }
        }
        Flush();
        return messages;

        void Flush()
        {
            if (multi is { Count: > 0 })
            {
                var bytes = expectedLength > 0 && multi.Count > expectedLength ? multi.Take(expectedLength) : multi;
                messages.Add(bytes.ToArray());
            }
            multi = null;
            expectedLength = -1;
        }
    }

    public static bool IsHexLine(string line)
    {
        var compact = line.Replace(" ", "");
        return compact.Length >= 2 && compact.Length % 2 == 0 && compact.All(Uri.IsHexDigit);
    }

    public static byte[] HexToBytes(string hex)
    {
        hex = hex.Replace(" ", "");
        if (hex.Length % 2 == 1) hex = hex[..^1];
        var result = new byte[hex.Length / 2];
        for (int i = 0; i < result.Length; i++)
            result[i] = byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return result;
    }

    /// <summary>The positive-response prefix for a hex request: service + 0x40, followed by the PID/DID/routine bytes.</summary>
    public static byte[] ExpectedPrefixFor(string request, int echoedBytes)
    {
        var req = HexToBytes(request);
        if (req.Length == 0) return Array.Empty<byte>();
        var prefix = new byte[Math.Min(req.Length, 1 + echoedBytes)];
        prefix[0] = (byte)(req[0] + 0x40);
        Array.Copy(req, 1, prefix, 1, prefix.Length - 1);
        return prefix;
    }

    private static bool StartsWith(byte[] data, byte[] prefix)
    {
        if (data.Length < prefix.Length) return false;
        for (int i = 0; i < prefix.Length; i++)
            if (data[i] != prefix[i]) return false;
        return true;
    }
}
