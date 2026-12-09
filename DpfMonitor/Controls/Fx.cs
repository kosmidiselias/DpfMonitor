namespace DpfMonitor.Controls;

/// <summary>Small "game feel" effects, usable from XAML as attached properties.</summary>
public static class Fx
{
    // ---------- Button press: squash + spring back + haptic tick ----------
    public static readonly BindableProperty PressBounceProperty = BindableProperty.CreateAttached(
        "PressBounce", typeof(bool), typeof(Fx), false, propertyChanged: OnPressBounceChanged);
    public static bool GetPressBounce(BindableObject b) => (bool)b.GetValue(PressBounceProperty);
    public static void SetPressBounce(BindableObject b, bool v) => b.SetValue(PressBounceProperty, v);

    private static void OnPressBounceChanged(BindableObject b, object o, object n)
    {
        if (b is not Button button) return;
        button.Pressed -= OnPressed;
        button.Released -= OnReleased;
        if ((bool)n)
        {
            button.Pressed += OnPressed;
            button.Released += OnReleased;
        }
    }

    private static void OnPressed(object? sender, EventArgs e)
    {
        if (sender is not VisualElement v) return;
        v.AbortAnimation("ScaleTo");
        _ = v.ScaleToAsync(0.93, 70, Easing.CubicOut);
        Haptic(HapticFeedbackType.Click);
    }

    private static void OnReleased(object? sender, EventArgs e)
    {
        if (sender is VisualElement v) _ = v.ScaleToAsync(1, 380, Easing.SpringOut);
    }

    public static void Haptic(HapticFeedbackType type)
    {
        try { HapticFeedback.Default.Perform(type); } catch { /* not supported */ }
    }

    // ---------- Breathe: slow glowing pulse while true ----------
    public static readonly BindableProperty BreatheProperty = BindableProperty.CreateAttached(
        "Breathe", typeof(bool), typeof(Fx), false, propertyChanged: (b, o, n) => WhenLoaded((VisualElement)b, UpdateBreathe));
    public static bool GetBreathe(BindableObject b) => (bool)b.GetValue(BreatheProperty);
    public static void SetBreathe(BindableObject b, bool v) => b.SetValue(BreatheProperty, v);

    private static void UpdateBreathe(VisualElement v)
    {
        v.AbortAnimation("breathe");
        if (!GetBreathe(v)) { v.Scale = 1; v.Opacity = 1; return; }
        new Animation(x =>
        {
            var w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * x);
            v.Scale = 1 + 0.14 * w;
            v.Opacity = 0.55 + 0.45 * w;
        }).Commit(v, "breathe", length: 1700, repeat: () => GetBreathe(v));
    }

    // ---------- PopIn: spring in when first loaded (list items, chips) ----------
    public static readonly BindableProperty PopInProperty = BindableProperty.CreateAttached(
        "PopIn", typeof(bool), typeof(Fx), false, propertyChanged: (b, o, n) =>
        {
            if ((bool)n && b is VisualElement v)
            {
                v.Opacity = 0;
                v.Scale = 0.85;
                WhenLoaded(v, async el =>
                {
                    await Task.WhenAll(el.FadeToAsync(1, 220), el.ScaleToAsync(1, 450, Easing.SpringOut));
                });
            }
        });
    public static bool GetPopIn(BindableObject b) => (bool)b.GetValue(PopInProperty);
    public static void SetPopIn(BindableObject b, bool v) => b.SetValue(PopInProperty, v);

    // ---------- Pop: quick scale kick, e.g. when a status changes ----------
    public static async Task PopAsync(VisualElement v, double to = 1.12)
    {
        await v.ScaleToAsync(to, 110, Easing.CubicOut);
        await v.ScaleToAsync(1, 420, Easing.SpringOut);
    }

    // ---------- Staggered entrance for a page's cards ----------
    public static void StaggerIn(Layout layout, int stepMs = 55)
    {
        var items = layout.Children.OfType<VisualElement>().ToList();
        foreach (var v in items) { v.Opacity = 0; v.TranslationY = 36; }
        for (int i = 0; i < items.Count; i++)
            _ = EnterAsync(items[i], Math.Min(i, 10) * stepMs);
    }

    private static async Task EnterAsync(VisualElement v, int delay)
    {
        await Task.Delay(delay);
        await Task.WhenAll(v.FadeToAsync(1, 300, Easing.CubicOut), v.TranslateToAsync(0, 0, 520, Easing.SpringOut));
    }

    private static void WhenLoaded(VisualElement v, Action<VisualElement> action)
    {
        if (v.IsLoaded) { action(v); return; }
        void Handler(object? s, EventArgs e) { v.Loaded -= Handler; action(v); }
        v.Loaded += Handler;
    }
}
