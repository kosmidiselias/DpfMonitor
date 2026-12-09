using DpfMonitor.Core.Dpf;
using DpfMonitor.Core.Elm;

namespace DpfMonitor.Services;

/// <summary>Built-in profiles plus one user-editable custom profile, persisted in Preferences.</summary>
public sealed class ProfileStore
{
    private const string SelectedKey = "profile.selected";
    private const string CustomKey = "profile.custom.json";

    public IReadOnlyList<ManufacturerProfile> All
    {
        get
        {
            var list = BuiltInProfiles.All().ToList();
            list.Add(Custom);
            return list;
        }
    }

    public ManufacturerProfile Custom
    {
        get
        {
            var json = Preferences.Default.Get<string?>(CustomKey, null);
            if (json is not null)
            {
                try { return ManufacturerProfile.FromJson(json); } catch { /* fall back to template */ }
            }
            return BuiltInProfiles.CustomTemplate();
        }
    }

    public string CustomJson => Preferences.Default.Get<string?>(CustomKey, null) ?? BuiltInProfiles.CustomTemplate().ToJson();

    public ManufacturerProfile Selected
    {
        get
        {
            var id = Preferences.Default.Get(SelectedKey, "generic");
            return All.FirstOrDefault(p => p.Id == id) ?? BuiltInProfiles.Generic();
        }
    }

    public void Select(string id) => Preferences.Default.Set(SelectedKey, id);

    /// <summary>Parses and stores the custom profile JSON. Returns parse/validation errors (warnings still save).</summary>
    public (ManufacturerProfile? Profile, IReadOnlyList<string> Errors) SaveCustom(string json)
    {
        ManufacturerProfile profile;
        try
        {
            profile = ManufacturerProfile.FromJson(json);
        }
        catch (Exception ex)
        {
            return (null, [$"Invalid JSON: {ex.Message}"]);
        }
        profile.Id = "custom";
        Preferences.Default.Set(CustomKey, profile.ToJson());
        return (profile, profile.Validate());
    }

    public void ResetCustom() => Preferences.Default.Remove(CustomKey);

    private const string ProtocolKey = "obd.protocol";

    /// <summary>OBD-II protocol to use when connecting (Auto = detect).</summary>
    public ObdProtocol PreferredProtocol
    {
        get => (ObdProtocol)Preferences.Default.Get(ProtocolKey, (int)ObdProtocol.Auto);
        set => Preferences.Default.Set(ProtocolKey, (int)value);
    }
}
