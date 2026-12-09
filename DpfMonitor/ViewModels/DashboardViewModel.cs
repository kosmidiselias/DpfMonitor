using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Obd;
using DpfMonitor.Core.Services;
using DpfMonitor.Services;

namespace DpfMonitor.ViewModels;

public partial class ReadingTile(string label) : ObservableObject
{
    public string Label { get; } = label;
    [ObservableProperty] public partial string Value { get; set; } = "—";
}

public sealed record FindingItem(string Title, string Detail, Color Accent);

public sealed record CheckItem(string Name, string Detail, bool Passed)
{
    public string Icon => Passed ? "✓" : "✗";
    public Color Accent => Passed ? Palette.Good : Palette.Critical;
}

public static class Palette
{
    public static readonly Color Good = Color.FromArgb("#2ECC71");
    public static readonly Color Fair = Color.FromArgb("#F1C40F");
    public static readonly Color Poor = Color.FromArgb("#E67E22");
    public static readonly Color Critical = Color.FromArgb("#E74C3C");
    public static readonly Color Neutral = Color.FromArgb("#5D6D7E");
    public static readonly Color Regen = Color.FromArgb("#FF7A1A");
    public static readonly Color Info = Color.FromArgb("#3498DB");
}

public partial class DashboardViewModel : ObservableObject
{
    private readonly VehicleSession _session;
    private bool _confirmedOnce;

    public DashboardViewModel(VehicleSession session)
    {
        _session = session;
        _session.Updated += u => MainThread.BeginInvokeOnMainThread(() => Apply(u));
        _session.StateChanged += () => MainThread.BeginInvokeOnMainThread(OnStateChanged);
        _session.Notice += m => MainThread.BeginInvokeOnMainThread(() => ForcedRegenStatus = m);
        _session.RegenEnded += s => MainThread.BeginInvokeOnMainThread(async () =>
        {
            var duration = s.LastDuration is { } d ? $" after {d.TotalMinutes:F0} min" : "";
            await Shell.Current.DisplayAlertAsync("Regeneration finished", $"The DPF regeneration completed{duration}.", "OK");
        });
        OnStateChanged();
    }

    public ReadingTile Soot { get; } = new("Soot indicator");
    public ReadingTile DeltaP { get; } = new("DPF Δ pressure");
    public ReadingTile Resistance { get; } = new("Flow restriction");
    public ReadingTile InletTemp { get; } = new("DPF inlet temp");
    public ReadingTile OutletTemp { get; } = new("DPF outlet temp");
    public ReadingTile SootMass { get; } = new("Soot mass");
    public ReadingTile KmBetween { get; } = new("Avg km / regen");
    public ReadingTile MinBetween { get; } = new("Avg min / regen");
    public ReadingTile SinceRegen { get; } = new("Since last regen");
    public ReadingTile Rpm { get; } = new("Engine speed");
    public ReadingTile Speed { get; } = new("Vehicle speed");
    public ReadingTile Coolant { get; } = new("Coolant");
    public ReadingTile Maf { get; } = new("Air flow (MAF)");
    public ReadingTile Fuel { get; } = new("Fuel level");
    public ReadingTile Voltage { get; } = new("Battery");
    public ReadingTile Odometer { get; } = new("Km since DTC clear");

    /// <summary>Values that don't suit a dial, shown as compact stat chips.</summary>
    public IReadOnlyList<ReadingTile> StatTiles => [KmBetween, MinBetween, SinceRegen, SootMass, Resistance, Speed, Maf, Odometer];

    // Raw values for the gauges (null = not reported)
    [ObservableProperty] public partial double? HealthValue { get; set; }
    [ObservableProperty] public partial double? SootValue { get; set; }
    [ObservableProperty] public partial double? DeltaPValue { get; set; }
    [ObservableProperty] public partial double? InletValue { get; set; }
    [ObservableProperty] public partial double? OutletValue { get; set; }
    [ObservableProperty] public partial double? RpmValue { get; set; }
    [ObservableProperty] public partial double? CoolantValue { get; set; }
    [ObservableProperty] public partial double? VoltageValue { get; set; }
    [ObservableProperty] public partial double? FuelValue { get; set; }
    [ObservableProperty] public partial string SootCaption { get; set; } = "";

    public ObservableCollection<FindingItem> Findings { get; } = new();
    public ObservableCollection<CheckItem> Checks { get; } = new();

    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial string ConnectionText { get; set; } = "Not connected";
    [ObservableProperty] public partial string ProfileName { get; set; } = "";

    [ObservableProperty] public partial string HealthScore { get; set; } = "--";
    [ObservableProperty] public partial string HealthLevel { get; set; } = "No data";
    [ObservableProperty] public partial double HealthProgress { get; set; }
    [ObservableProperty] public partial Color HealthColor { get; set; } = Palette.Neutral;
    [ObservableProperty] public partial string SootSource { get; set; } = "";

    [ObservableProperty] public partial bool RegenActive { get; set; }
    [ObservableProperty] public partial string RegenTitle { get; set; } = "No regeneration";
    [ObservableProperty] public partial string RegenDetail { get; set; } = "";
    [ObservableProperty] public partial Color RegenColor { get; set; } = Palette.Neutral;

    [ObservableProperty] public partial bool ForcedRegenAvailable { get; set; }
    [ObservableProperty] public partial string ForcedRegenUnavailableReason { get; set; } = "";
    [ObservableProperty] public partial bool ForcedRegenRunning { get; set; }
    [ObservableProperty] public partial string ForcedRegenStatus { get; set; } = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartForcedRegenCommand))]
    public partial bool PreconditionsMet { get; set; }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartForcedRegenCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopForcedRegenCommand))]
    public partial bool IsSending { get; set; }

    private void OnStateChanged()
    {
        IsConnected = _session.State == ConnectionState.Connected;
        ConnectionText = _session.State switch
        {
            ConnectionState.Connected => $"{_session.AdapterName} · {_session.Protocol}",
            ConnectionState.Connecting => "Connecting…",
            _ => "Not connected – go to the Connect tab",
        };
        ProfileName = _session.Profile.Name;
        DeviceDisplay.Current.KeepScreenOn = IsConnected;
        if (!IsConnected)
        {
            Checks.Clear();
            PreconditionsMet = false;
            ForcedRegenRunning = false;
        }
        UpdateForcedRegenAvailability();
    }

    private void UpdateForcedRegenAvailability()
    {
        var reason = _session.ForcedRegen?.UnavailableReason
                     ?? (_session.ForcedRegen is null ? "Connect to a vehicle first." : null);
        ForcedRegenAvailable = reason is null;
        ForcedRegenUnavailableReason = reason ?? "";
    }

    private void Apply(MonitorUpdate u)
    {
        var s = u.Snapshot;
        var h = u.Health;

        // Health
        HealthScore = h.Score?.ToString(CultureInfo.CurrentCulture) ?? "--";
        HealthLevel = h.Level switch
        {
            Core.Dpf.HealthLevel.Good => "Good",
            Core.Dpf.HealthLevel.Fair => "Fair",
            Core.Dpf.HealthLevel.Poor => "Poor",
            Core.Dpf.HealthLevel.Critical => "Critical",
            _ => "Insufficient data",
        };
        HealthColor = h.Level switch
        {
            Core.Dpf.HealthLevel.Good => Palette.Good,
            Core.Dpf.HealthLevel.Fair => Palette.Fair,
            Core.Dpf.HealthLevel.Poor => Palette.Poor,
            Core.Dpf.HealthLevel.Critical => Palette.Critical,
            _ => Palette.Neutral,
        };
        HealthProgress = (h.Score ?? 0) / 100.0;
        SootSource = $"Soot source: {h.SootIndicatorSource}";

        Sync(Findings, h.Findings.Select(f => new FindingItem(f.Title, f.Detail, f.Severity switch
        {
            FindingSeverity.Critical => Palette.Critical,
            FindingSeverity.High => Palette.Poor,
            FindingSeverity.Warning => Palette.Fair,
            _ => Palette.Info,
        })).ToList());

        // DPF tiles
        Soot.Value = Fmt(h.SootIndicatorPercent, "F0", "%");
        DeltaP.Value = Fmt(s.DpfPressure?.DeltaPressureKpa, "F2", " kPa");
        Resistance.Value = Fmt(h.FlowResistance, "F3", " kPa·s/g");
        InletTemp.Value = Fmt(s.DpfTemperature?.Bank1InletC, "F0", " °C");
        OutletTemp.Value = Fmt(s.DpfTemperature?.Bank1OutletC, "F0", " °C");
        SootMass.Value = Fmt(s.SootMassGrams, "F1", " g");
        KmBetween.Value = Fmt(s.Aftertreatment?.AvgKmBetweenRegens, "F0", " km");
        MinBetween.Value = Fmt(s.Aftertreatment?.AvgMinutesBetweenRegens, "F0", " min");
        SinceRegen.Value = Fmt(s.DistanceSinceLastRegenKm, "F0", " km");

        // Gauges
        HealthValue = h.Score;
        SootValue = h.SootIndicatorPercent;
        DeltaPValue = s.DpfPressure?.DeltaPressureKpa;
        InletValue = s.DpfTemperature?.Bank1InletC;
        OutletValue = s.DpfTemperature?.Bank1OutletC;
        RpmValue = s.EngineRpm;
        CoolantValue = s.CoolantTempC;
        VoltageValue = s.BatteryVoltage;
        FuelValue = s.FuelLevelPercent;
        SootCaption = h.SootIndicatorPercent switch
        {
            null => "Soot level not reported",
            >= 100 => "FULL – regeneration needed",
            >= 80 => "Filling up – regen soon",
            >= 50 => "Normal build-up",
            _ => "Clean",
        };

        // Engine tiles
        Rpm.Value = Fmt(s.EngineRpm, "F0", " rpm");
        Speed.Value = Fmt(s.VehicleSpeedKmh, "F0", " km/h");
        Coolant.Value = Fmt(s.CoolantTempC, "F0", " °C");
        Maf.Value = Fmt(s.MafGramsPerSec, "F1", " g/s");
        Fuel.Value = Fmt(s.FuelLevelPercent, "F0", "%");
        Voltage.Value = Fmt(s.BatteryVoltage, "F1", " V");
        Odometer.Value = Fmt(s.DistanceSinceCodesClearedKm, "N0", " km");

        // Regen state
        var r = u.Regen;
        RegenActive = r.IsActive;
        if (r.IsActive)
        {
            var kind = r.Type switch { RegenType.Active => "Active", RegenType.Passive => "Passive", _ => "" };
            RegenTitle = $"{kind} regeneration in progress".Trim();
            var mins = r.Duration?.TotalMinutes ?? 0;
            RegenDetail = $"Running for {mins:F0} min · {r.Source}" +
                          (r.Confidence == RegenConfidence.Heuristic ? " (estimated from temperatures)" : "") +
                          "\nDon't switch the engine off until it finishes.";
            RegenColor = Palette.Regen;
        }
        else
        {
            RegenTitle = "No regeneration running";
            RegenDetail = r.Confidence == RegenConfidence.None
                ? "This vehicle doesn't report regen status; select a manufacturer profile for better detection."
                : $"Detected via {r.Source}" + (r.LastCompletedAt is { } last ? $" · last finished {last.LocalDateTime:t}" : "");
            RegenColor = r.Confidence == RegenConfidence.None ? Palette.Neutral : Palette.Good;
        }

        // Forced regen
        var forced = _session.ForcedRegen;
        ForcedRegenRunning = forced?.IsRunning == true;
        UpdateForcedRegenAvailability();
        if (forced is not null)
        {
            var checks = forced.Evaluate(s, r);
            Sync(Checks, checks.Select(c => new CheckItem(c.Name, c.Detail, c.Passed)).ToList());
            PreconditionsMet = ForcedRegenAvailable && checks.All(c => c.Passed);
        }
    }

    private bool CanStart() => PreconditionsMet && !IsSending;
    private bool CanStop() => !IsSending;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartForcedRegenAsync()
    {
        var forced = _session.ForcedRegen;
        var latest = _session.Latest;
        if (forced is null || latest is null) return;

        var minutes = _session.Profile.ForcedRegen?.ExpectedDurationMinutes ?? 25;
        var ok = await Shell.Current.DisplayAlertAsync(
            "Start forced DPF regeneration?",
            "The exhaust will reach 600 °C or more and engine idle will rise.\n\n" +
            "• Park OUTDOORS on a non-flammable surface (no grass, leaves or paper)\n" +
            "• Keep people, pets and objects away from the exhaust\n" +
            "• Stay with the vehicle, engine idling, parking brake on\n" +
            "• Do not switch off or drive away until it finishes\n" +
            $"• Expected duration: about {minutes} minutes\n\n" +
            "Only use this with a profile verified for your exact vehicle. You perform this at your own risk.",
            "Start", "Cancel");
        if (!ok) return;

        if (!_confirmedOnce)
        {
            var sure = await Shell.Current.DisplayAlertAsync("Confirm",
                $"Send the regeneration routine from profile \"{_session.Profile.Name}\" to the engine ECU?", "Yes, start", "Cancel");
            if (!sure) return;
            _confirmedOnce = true;
        }

        IsSending = true;
        try
        {
            var result = await forced.StartAsync(latest.Snapshot, latest.Regen);
            ForcedRegenStatus = result.Message;
            ForcedRegenRunning = forced.IsRunning;
            if (!result.Success)
                await Shell.Current.DisplayAlertAsync("Regeneration not started", result.Message, "OK");
        }
        finally
        {
            IsSending = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopForcedRegenAsync()
    {
        var forced = _session.ForcedRegen;
        if (forced is null) return;
        IsSending = true;
        try
        {
            var result = await forced.StopAsync();
            ForcedRegenStatus = result.Message + " Interrupted regenerations leave soot behind – let one complete soon.";
            ForcedRegenRunning = forced.IsRunning;
        }
        finally
        {
            IsSending = false;
        }
    }

    private static string Fmt(double? v, string format, string unit) =>
        v is { } x ? x.ToString(format, CultureInfo.CurrentCulture) + unit : "—";

    /// <summary>Replace contents only when they changed, to avoid re-rendering lists every second.</summary>
    private static void Sync<T>(ObservableCollection<T> target, IList<T> source)
    {
        if (target.SequenceEqual(source)) return;
        target.Clear();
        foreach (var item in source) target.Add(item);
    }
}
