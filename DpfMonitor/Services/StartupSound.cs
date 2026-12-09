namespace DpfMonitor.Services;

/// <summary>Plays the engine-start sound (Resources/Raw/engine_start.wav) once when the app launches.
/// Honours the "Startup sound" switch on the Profile tab and, on iPhone, the silent switch.</summary>
public static partial class StartupSound
{
    private const string PrefKey = "sound.startup";
    private const string Asset = "engine_start.wav";

    public static bool Enabled
    {
        get => Preferences.Get(PrefKey, true);
        set => Preferences.Set(PrefKey, value);
    }

    public static async Task PlayAsync()
    {
        if (!Enabled) return;
        try
        {
            // Refreshed on every launch (under 1 MB, a few ms) so an updated sound never plays a stale cached copy.
            var path = Path.Combine(FileSystem.CacheDirectory, Asset);
            foreach (var old in Directory.GetFiles(FileSystem.CacheDirectory, "engine_start_*.wav"))
                File.Delete(old);                                   // copies left by earlier versions
            await using (var src = await FileSystem.OpenAppPackageFileAsync(Asset))
            await using (var dst = File.Create(path))
                await src.CopyToAsync(dst);
            PlatformPlay(path);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Startup sound failed: {ex.Message}");
        }
    }

    static partial void PlatformPlay(string path);
}
