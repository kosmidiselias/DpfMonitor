using System.Globalization;
using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Obd;

namespace DpfMonitor.Services;

public sealed record CarLine(string Title, string Value);

/// <summary>What the car head-unit screens show. Kept short: car screens allow few rows and must be glanceable.</summary>
public sealed record CarDisplayState(bool Connected, bool RegenActive, string RegenText, IReadOnlyList<CarLine> Lines);

/// <summary>Shared logic for CarPlay and Android Auto: formatting, and reconnecting to the last adapter.</summary>
public static class CarDisplay
{
    public static CarDisplayState Build(VehicleSession session)
    {
        if (session.State != ConnectionState.Connected)
        {
            var text = session.State == ConnectionState.Connecting ? "Connecting…" : "Not connected";
            return new CarDisplayState(false, false, text, [new("Adapter", text)]);
        }

        var u = session.Latest;
        if (u is null) return new CarDisplayState(true, false, "Waiting for data…", [new("Status", "Reading vehicle…")]);

        var s = u.Snapshot;
        var r = u.Regen;
        string regenText = r.IsActive
            ? $"Regenerating · {r.Duration?.TotalMinutes ?? 0:F0} min – keep driving / idling"
            : r.Confidence == RegenConfidence.None ? "Regen status unavailable" : "No regeneration";

        var lines = new List<CarLine>
        {
            new("Regeneration", regenText),
            new("DPF health", u.Health.Score is { } score ? $"{score}/100 · {u.Health.Level}" : "Insufficient data"),
            new("Soot", Fmt(u.Health.SootIndicatorPercent, "F0", "%")),
            new("Δ pressure", Fmt(s.DpfPressure?.DeltaPressureKpa, "F2", " kPa")),
            new("DPF temp in / out",
                $"{Fmt(s.DpfTemperature?.Bank1InletC, "F0", "")} / {Fmt(s.DpfTemperature?.Bank1OutletC, "F0", " °C")}"),
            new("Avg km per regen", Fmt(s.Aftertreatment?.AvgKmBetweenRegens, "F0", " km")),
        };

        var top = u.Health.Findings.FirstOrDefault(f => f.Severity >= FindingSeverity.Warning);
        if (top is not null) lines.Add(new("Attention", top.Title));

        return new CarDisplayState(true, r.IsActive, regenText, lines);
    }

    /// <summary>Connects to the last adapter used on the phone. Returns a user-facing message.</summary>
    public static async Task<string> ConnectLastAsync(IServiceProvider services)
    {
        var session = services.GetRequiredService<VehicleSession>();
        var scanner = services.GetRequiredService<ObdDeviceScanner>();
        if (session.State != ConnectionState.Disconnected) return "Already connected";

        var transport = scanner.CreateLastTransport();
        if (transport is null) return "Connect once from the phone app first";

        var granted = await MainThread.InvokeOnMainThreadAsync(() => Permissions.CheckStatusAsync<Permissions.Bluetooth>());
        if (granted != PermissionStatus.Granted) return "Allow Bluetooth in the phone app first";

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await session.ConnectAsync(transport, cts.Token);
            return $"Connected to {scanner.LastDeviceName}";
        }
        catch (Exception ex)
        {
            return $"Could not connect: {ex.Message}";
        }
    }

    private static string Fmt(double? v, string format, string unit) =>
        v is { } x ? x.ToString(format, CultureInfo.CurrentCulture) + unit : "—";
}
