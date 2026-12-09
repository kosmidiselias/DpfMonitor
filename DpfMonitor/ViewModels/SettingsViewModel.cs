using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Elm;
using DpfMonitor.Services;

namespace DpfMonitor.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ProfileStore _store;
    private readonly VehicleSession _session;
    private bool _loading;

    public SettingsViewModel(ProfileStore store, VehicleSession session)
    {
        _store = store;
        _session = session;
        SelectedProtocol = ProtocolOptions.First(o => o.Protocol == store.PreferredProtocol);
        _session.StateChanged += () => MainThread.BeginInvokeOnMainThread(DescribeProtocol);
        Reload();
        DescribeProtocol();
    }

    public ObservableCollection<ManufacturerProfile> Profiles { get; } = new();

    public IReadOnlyList<ProtocolOption> ProtocolOptions { get; } =
        ObdProtocols.All.Select(p => new ProtocolOption(p, p.DisplayName())).ToList();

    [ObservableProperty] public partial ProtocolOption? SelectedProtocol { get; set; }
    [ObservableProperty] public partial string ProtocolStatus { get; set; } = "";

    [ObservableProperty] public partial bool StartupSoundEnabled { get; set; } = StartupSound.Enabled;
    partial void OnStartupSoundEnabledChanged(bool value) => StartupSound.Enabled = value;

    [ObservableProperty] public partial ManufacturerProfile? SelectedProfile { get; set; }
    [ObservableProperty] public partial string ProfileDetails { get; set; } = "";
    [ObservableProperty] public partial string CustomJson { get; set; } = "";
    [ObservableProperty] public partial string ValidationText { get; set; } = "";
    [ObservableProperty] public partial Color ValidationColor { get; set; } = Palette.Neutral;

    private void Reload(string? selectId = null)
    {
        _loading = true;
        Profiles.Clear();
        foreach (var p in _store.All) Profiles.Add(p);
        var id = selectId ?? _session.Profile.Id;
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == id) ?? Profiles[0];
        CustomJson = _store.CustomJson;
        _loading = false;
        Describe(SelectedProfile);
    }

    partial void OnSelectedProfileChanged(ManufacturerProfile? value)
    {
        if (_loading || value is null) return;
        Describe(value);
        _ = _session.ApplyProfileAsync(value);
        DescribeProtocol();
    }

    partial void OnSelectedProtocolChanged(ProtocolOption? value)
    {
        if (value is null) return;
        _store.PreferredProtocol = value.Protocol;
        DescribeProtocol();
    }

    private void DescribeProtocol()
    {
        var lines = new List<string>();
        if (_session.State == ConnectionState.Connected && _session.DetectedProtocol is { } detected)
        {
            lines.Add($"Connected on {detected.DisplayName()}.");
            if (SelectedProtocol is { Protocol: not ObdProtocol.Auto } chosen && chosen.Protocol != detected)
                lines.Add("The new choice takes effect next time you connect.");
            lines.Add(_session.Profile.ProtocolUnsupportedReason(detected) is { } reason
                ? $"Note: {reason} Soot load and forced regeneration are unavailable; standard DPF data still works."
                : _session.Profile.HasManufacturerFunctions
                    ? $"Manufacturer functions use ECU address {_session.Profile.HeaderFor(detected)}."
                    : "Standard OBD-II DPF data only (no manufacturer functions in this profile).");
        }
        else
        {
            lines.Add("Automatic tries the adapter's own search, then each protocol in turn. " +
                      "Pick one only if detection fails or is slow. Applies on the next connection.");
        }
        ProtocolStatus = string.Join("\n", lines);
    }

    private void Describe(ManufacturerProfile? p)
    {
        if (p is null) return;
        var features = new List<string>();
        if (p.SootLoadPercent is not null) features.Add("soot load");
        if (p.SootMassGrams is not null) features.Add("soot mass");
        if (p.RegenActive is not null) features.Add("regen status");
        if (p.DistanceSinceLastRegenKm is not null) features.Add("distance since regen");
        features.Add(p.SupportsForcedRegen ? "forced regeneration" : "no forced regeneration");
        var errors = p.Validate();
        ProfileDetails = $"{p.Notes}\n\nProvides: standard PIDs + {string.Join(", ", features)}." +
                         (errors.Count > 0 ? $"\n\nProblems:\n• {string.Join("\n• ", errors)}" : "");
    }

    [RelayCommand]
    private async Task SaveCustomAsync()
    {
        var (profile, errors) = _store.SaveCustom(CustomJson);
        if (profile is null)
        {
            ValidationText = errors[0];
            ValidationColor = Palette.Critical;
            return;
        }
        ValidationText = errors.Count == 0
            ? "Saved. Profile is valid."
            : "Saved with problems (those features stay disabled):\n• " + string.Join("\n• ", errors);
        ValidationColor = errors.Count == 0 ? Palette.Good : Palette.Fair;
        Reload("custom");
        await _session.ApplyProfileAsync(SelectedProfile!);
    }

    [RelayCommand]
    private void ResetCustom()
    {
        _store.ResetCustom();
        ValidationText = "Custom profile reset to the template.";
        ValidationColor = Palette.Neutral;
        Reload();
    }

    [RelayCommand]
    private void LoadDemoIntoEditor()
    {
        var demo = BuiltInProfiles.SimulatorDemo();
        demo.Id = "custom";
        demo.Name = "Custom (from demo)";
        CustomJson = demo.ToJson();
        ValidationText = "Demo profile copied into the editor as an example – adapt it, then Save.";
        ValidationColor = Palette.Info;
    }
}

public sealed record ProtocolOption(ObdProtocol Protocol, string Name);
