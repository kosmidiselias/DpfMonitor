using DpfMonitor.Controls;
using DpfMonitor.Services;

namespace DpfMonitor.Views;

/// <summary>Plays the animated ignition intro, then swaps the window over to the main shell. Tap to skip.</summary>
public class IntroPage : ContentPage
{
    private readonly IntroView _intro = new();
    private bool _started;

    public IntroPage()
    {
        BackgroundColor = Color.FromArgb("#14181F");
        // Edge to edge, so the artwork centres on the full screen exactly like the native splash.
        SafeAreaEdges = SafeAreaEdges.None;
        Content = new Grid { SafeAreaEdges = SafeAreaEdges.None, Children = { _intro } };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => _intro.Skip();
        Content.GestureRecognizers.Add(tap);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_started) return;
        _started = true;

        await StartupSound.PlayAsync();   // start the animation clock with the sound so they stay in sync
        await _intro.PlayAsync();
        await _intro.FadeToAsync(0, 300, Easing.CubicIn);
        if (Window is { } window)
            window.Page = new AppShell();
    }
}
