using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Elm;
using DpfMonitor.Core.Services;
using DpfMonitor.Core.Transport;

namespace DpfMonitor.Services;

public enum ConnectionState { Disconnected, Connecting, Connected }

/// <summary>App-wide owner of the adapter connection, monitor loop and forced-regen service.</summary>
public sealed class VehicleSession
{
    private readonly ProfileStore _profiles;
    private IObdTransport? _transport;

    public VehicleSession(ProfileStore profiles)
    {
        _profiles = profiles;
        Profile = profiles.Selected;
    }

    public ConnectionState State { get; private set; }
    public string? AdapterName { get; private set; }
    public string? AdapterVersion => Client?.AdapterVersion;
    public string? Protocol => Client?.ProtocolDescription;
    public ObdProtocol? DetectedProtocol => Client?.Protocol;
    public Elm327Client? Client { get; private set; }
    public DpfMonitorService? Monitor { get; private set; }
    public ForcedRegenService? ForcedRegen { get; private set; }
    public ManufacturerProfile Profile { get; private set; }
    public MonitorUpdate? Latest => Monitor?.Latest;

    public event Action? StateChanged;
    public event Action<MonitorUpdate>? Updated;
    public event Action<string>? Notice;
    public event Action<RegenState>? RegenStarted;
    public event Action<RegenState>? RegenEnded;

    public async Task ConnectAsync(IObdTransport transport, CancellationToken ct = default)
    {
        await DisconnectAsync();
        SetState(ConnectionState.Connecting);
        try
        {
            _transport = transport;
            AdapterName = transport.DisplayName;
            await transport.ConnectAsync(ct);
            transport.Disconnected += OnTransportDisconnected;

            Client = new Elm327Client(transport) { PreferredProtocol = _profiles.PreferredProtocol };
            await Client.InitializeAsync(ct);

            Monitor = new DpfMonitorService(Client, Profile);
            Monitor.Updated += u => Updated?.Invoke(u);
            Monitor.Faulted += ex => _ = HandleLostAsync($"Lost communication with the vehicle: {ex.Message}");
            Monitor.Detector.RegenStarted += s => RegenStarted?.Invoke(s);
            Monitor.Detector.RegenEnded += s => RegenEnded?.Invoke(s);

            ForcedRegen = new ForcedRegenService(Client, Profile, Monitor.Detector);
            ForcedRegen.StatusChanged += m => Notice?.Invoke(m);

            await Monitor.StartAsync(ct);
            SetState(ConnectionState.Connected);
        }
        catch
        {
            await DisconnectAsync();
            throw;
        }
    }

    public async Task DisconnectAsync()
    {
        if (ForcedRegen?.IsRunning == true)
        {
            try { await ForcedRegen.StopAsync(); } catch { }
        }
        if (Monitor is not null) await Monitor.StopAsync();
        if (_transport is not null) _transport.Disconnected -= OnTransportDisconnected;
        if (Client is not null) await Client.DisposeAsync();
        else if (_transport is not null) await _transport.DisposeAsync();
        Client = null;
        Monitor = null;
        ForcedRegen = null;
        _transport = null;
        SetState(ConnectionState.Disconnected);
    }

    public async Task ApplyProfileAsync(ManufacturerProfile profile)
    {
        Profile = profile;
        _profiles.Select(profile.Id);
        if (Monitor is not null && Client is not null)
        {
            Monitor.SetProfile(profile);
            ForcedRegen!.Profile = profile;
            await Client.SetHeaderAsync(profile.HeaderFor(Client.Protocol));
        }
        StateChanged?.Invoke();
    }

    private void OnTransportDisconnected(Exception? ex) =>
        _ = HandleLostAsync("Adapter disconnected" + (ex is null ? "." : $": {ex.Message}"));

    private async Task HandleLostAsync(string message)
    {
        if (State == ConnectionState.Disconnected) return;
        Notice?.Invoke(message);
        await DisconnectAsync();
    }

    private void SetState(ConnectionState state)
    {
        State = state;
        StateChanged?.Invoke();
    }
}
