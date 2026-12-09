using Android.Media;

namespace DpfMonitor.Services;

public static partial class StartupSound
{
    private static MediaPlayer? _player;

    static partial void PlatformPlay(string path)
    {
        var player = new MediaPlayer();
        player.SetAudioAttributes(new AudioAttributes.Builder()!
            .SetUsage(AudioUsageKind.AssistanceSonification)!
            .SetContentType(AudioContentType.Sonification)!
            .Build());
        player.SetDataSource(path);
        player.Completion += (_, _) => { player.Release(); if (_player == player) _player = null; };
        player.Prepare();
        player.Start();
        _player = player;
    }
}
