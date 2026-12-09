using AVFoundation;
using Foundation;

namespace DpfMonitor.Services;

public static partial class StartupSound
{
    private static AVAudioPlayer? _player;

    static partial void PlatformPlay(string path)
    {
        // Ambient: obeys the silent switch and mixes with music that's already playing.
        AVAudioSession.SharedInstance().SetCategory(AVAudioSessionCategory.Ambient);
        _player = AVAudioPlayer.FromUrl(NSUrl.FromFilename(path), out var error);
        if (_player is null)
        {
            System.Diagnostics.Debug.WriteLine($"Startup sound: {error?.LocalizedDescription}");
            return;
        }
        // Release after the callback returns: disposing the player inside its own delegate callback crashes.
        _player.FinishedPlaying += (_, _) => CoreFoundation.DispatchQueue.MainQueue.DispatchAsync(() =>
        {
            _player?.Dispose();
            _player = null;
        });
        _player.Play();
    }
}
