using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Obd;
using DpfMonitor.Core.Services;
using DpfMonitor.Services;

namespace DpfMonitor.ViewModels;

public sealed record MonitorChip(string Name, string State, Color Accent);

public partial class EmissionsViewModel : ObservableObject
{
    private readonly VehicleSession _session;
    private string _monitorKey = "";

    public EmissionsViewModel(VehicleSession session)
    {
        _session = session;
        _session.Updated += u => MainThread.BeginInvokeOnMainThread(() => Apply(u));
        _session.StateChanged += () => MainThread.BeginInvokeOnMainThread(OnStateChanged);
        OnStateChanged();
    }

    [ObservableProperty] public partial string ConnectionText { get; set; } = "Not connected";

    // Smog-check lamp
    [ObservableProperty] public partial string SmogTitle { get; set; } = "No data";
    [ObservableProperty] public partial string SmogDetail { get; set; } = "Connect to read the emission readiness monitors.";
    [ObservableProperty] public partial Color SmogColor { get; set; } = Palette.Neutral;
    [ObservableProperty] public partial string MilText { get; set; } = "MIL --";
    [ObservableProperty] public partial Color MilColor { get; set; } = Palette.Neutral;
    [ObservableProperty] public partial string ReadyText { get; set; } = "--";
    [ObservableProperty] public partial string ObdStandard { get; set; } = "";
    public ObservableCollection<MonitorChip> Monitors { get; } = [];

    // Gauges (null = not reported by this vehicle)
    [ObservableProperty] public partial double? NoxInValue { get; set; }
    [ObservableProperty] public partial double? NoxOutValue { get; set; }
    [ObservableProperty] public partial double? ScrValue { get; set; }
    [ObservableProperty] public partial double? PmValue { get; set; }
    [ObservableProperty] public partial double? EgrCommandedValue { get; set; }
    [ObservableProperty] public partial double? EgrActualValue { get; set; }
    [ObservableProperty] public partial double? EgtValue { get; set; }
    [ObservableProperty] public partial double? CatalystValue { get; set; }
    [ObservableProperty] public partial double? LambdaValue { get; set; }

    // AdBlue / DEF
    [ObservableProperty] public partial double? AdBlueValue { get; set; }
    [ObservableProperty] public partial string AdBlueText { get; set; } = "--";
    [ObservableProperty] public partial string AdBlueCaption { get; set; } = "Not reported";

    [ObservableProperty] public partial string ScrCaption { get; set; } = "";
    [ObservableProperty] public partial string NotReported { get; set; } = "";

    private void OnStateChanged()
    {
        ConnectionText = _session.State switch
        {
            ConnectionState.Connected => $"{_session.AdapterName} · {_session.Protocol}",
            ConnectionState.Connecting => "Connecting…",
            _ => "Not connected – go to the Connect tab",
        };
    }

    private void Apply(MonitorUpdate u)
    {
        var s = u.Snapshot;
        var smog = u.Emissions.Smog;
        SmogTitle = smog.Title;
        SmogDetail = smog.Detail;
        SmogColor = smog.Level switch
        {
            SmogLevel.Ready => Palette.Good,
            SmogLevel.LikelyPass => Palette.Fair,
            SmogLevel.NotReady => Palette.Poor,
            SmogLevel.Fail => Palette.Critical,
            _ => Palette.Neutral,
        };

        if (s.Readiness is { } r)
        {
            MilText = r.MilOn ? $"CHECK ENGINE ON · {r.DtcCount} code(s)" : "Check engine off";
            MilColor = r.MilOn ? Palette.Critical : Palette.Good;
            ReadyText = $"{r.ReadyCount} / {r.SupportedCount}";
            var key = string.Join(",", r.Monitors.Select(m => m.Status));
            if (key != _monitorKey)
            {
                _monitorKey = key;
                Monitors.Clear();
                foreach (var m in r.Monitors.Where(m => m.Status != MonitorStatus.NotSupported))
                    Monitors.Add(new MonitorChip(m.Name, m.Status == MonitorStatus.Ready ? "Ready" : "Not ready",
                        m.Status == MonitorStatus.Ready ? Palette.Good : Palette.Poor));
            }
        }
        ObdStandard = s.ObdStandard is { } std ? $"Standard: {std}" : "";

        NoxInValue = s.Nox?.Bank1Sensor1Ppm;
        NoxOutValue = s.Nox?.Bank1Sensor2Ppm;
        ScrValue = u.Emissions.ScrEfficiencyPercent;
        ScrCaption = ScrValue switch
        {
            null => "",
            >= 80 => "SCR converting well",
            >= 60 => "SCR below par",
            _ => "SCR efficiency low",
        };
        PmValue = s.ParticulateMgM3;
        EgrCommandedValue = s.Egr?.CommandedPercent;
        EgrActualValue = s.Egr?.ActualPercent;
        EgtValue = s.ExhaustGasTempC;
        CatalystValue = s.CatalystTempC;
        LambdaValue = s.Lambda;

        AdBlueValue = s.Reagent?.TankLevelPercent;
        AdBlueText = AdBlueValue is { } lvl ? $"{lvl:F0} %" : "--";
        AdBlueCaption = AdBlueValue switch
        {
            null => "AdBlue / DEF level not reported",
            < 10 => "Very low – refill now, the engine may be limited",
            < 25 => "Low – refill soon",
            _ => s.Reagent?.AvgConsumptionLph is { } c ? $"Dosing {c:F2} L/h" : "OK",
        };

        var missing = new List<string>();
        if (s.Nox is null) missing.Add("NOx");
        if (s.ParticulateMgM3 is null) missing.Add("PM");
        if (s.Egr is null) missing.Add("EGR");
        if (s.ExhaustGasTempC is null) missing.Add("exhaust temp");
        if (s.CatalystTempC is null) missing.Add("catalyst temp");
        if (s.Lambda is null) missing.Add("lambda");
        if (s.Reagent is null) missing.Add("AdBlue");
        NotReported = missing.Count == 0 ? "" : $"Not reported by this vehicle (yet): {string.Join(", ", missing)}. Greyed dials show no needle.";
    }
}
