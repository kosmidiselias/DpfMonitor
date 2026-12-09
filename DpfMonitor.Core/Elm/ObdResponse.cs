namespace DpfMonitor.Core.Elm;

public enum ObdResponseStatus
{
    Ok,
    NoData,
    NegativeResponse,
    Error,
    Timeout,
}

public sealed record ObdResponse(ObdResponseStatus Status, byte[] Data, string Raw, byte? NegativeResponseCode = null, string? Error = null)
{
    public bool IsOk => Status == ObdResponseStatus.Ok;

    public static ObdResponse Fail(ObdResponseStatus status, string raw, string? error = null) =>
        new(status, Array.Empty<byte>(), raw, null, error);

    /// <summary>UDS negative response code description (ISO 14229-1).</summary>
    public string? NegativeResponseText => NegativeResponseCode switch
    {
        null => null,
        0x10 => "General reject",
        0x11 => "Service not supported",
        0x12 => "Sub-function not supported",
        0x13 => "Incorrect message length or format",
        0x22 => "Conditions not correct",
        0x24 => "Request sequence error",
        0x31 => "Request out of range",
        0x33 => "Security access denied",
        0x35 => "Invalid key",
        0x36 => "Exceeded number of attempts",
        0x37 => "Required time delay not expired",
        0x72 => "General programming failure",
        0x7E => "Sub-function not supported in active session",
        0x7F => "Service not supported in active session",
        var c => $"NRC 0x{c:X2}",
    };
}
