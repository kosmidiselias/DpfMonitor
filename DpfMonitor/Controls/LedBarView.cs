using System.Globalization;

namespace DpfMonitor.Controls;

/// <summary>Segmented "LED" bar (like a rev-limiter / health bar): segments light up green → yellow → red.</summary>
public class LedBarView : GraphicsView
{
    public static readonly BindableProperty ValueProperty = BindableProperty.Create(
        nameof(Value), typeof(double?), typeof(LedBarView), null, propertyChanged: (b, o, n) => ((LedBarView)b).AnimateTo((double?)n));
    public static readonly BindableProperty MaximumProperty = BindableProperty.Create(
        nameof(Maximum), typeof(double), typeof(LedBarView), 100d, propertyChanged: (b, o, n) => ((LedBarView)b).Invalidate());
    public static readonly BindableProperty SegmentsProperty = BindableProperty.Create(
        nameof(Segments), typeof(int), typeof(LedBarView), 24, propertyChanged: (b, o, n) => ((LedBarView)b).Invalidate());
    /// <summary>Fractions (0–1) where the colour turns yellow and red.</summary>
    public static readonly BindableProperty WarnAtProperty = BindableProperty.Create(
        nameof(WarnAt), typeof(double), typeof(LedBarView), 0.6, propertyChanged: (b, o, n) => ((LedBarView)b).Invalidate());
    public static readonly BindableProperty DangerAtProperty = BindableProperty.Create(
        nameof(DangerAt), typeof(double), typeof(LedBarView), 0.8, propertyChanged: (b, o, n) => ((LedBarView)b).Invalidate());
    public static readonly BindableProperty PulseProperty = BindableProperty.Create(
        nameof(Pulse), typeof(bool), typeof(LedBarView), false, propertyChanged: (b, o, n) => ((LedBarView)b).OnPulseChanged((bool)n));

    /// <summary>Optional single colour for all lit segments (overrides the green/yellow/red ramp).</summary>
    public static readonly BindableProperty OnColorProperty = BindableProperty.Create(
        nameof(OnColor), typeof(Color), typeof(LedBarView), null, propertyChanged: (b, o, n) => ((LedBarView)b).Invalidate());

    public Color? OnColor { get => (Color?)GetValue(OnColorProperty); set => SetValue(OnColorProperty, value); }
    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public int Segments { get => (int)GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }
    public double WarnAt { get => (double)GetValue(WarnAtProperty); set => SetValue(WarnAtProperty, value); }
    public double DangerAt { get => (double)GetValue(DangerAtProperty); set => SetValue(DangerAtProperty, value); }
    /// <summary>Animate the lit segments (e.g. while soot is burning during a regen).</summary>
    public bool Pulse { get => (bool)GetValue(PulseProperty); set => SetValue(PulseProperty, value); }

    internal double Display { get; private set; }
    internal double PulsePhase { get; private set; }

    private bool _sweeping, _swept;

    public LedBarView()
    {
        Drawable = new LedBarDrawable(this);
        BackgroundColor = Colors.Transparent;
        Loaded += (_, _) => SelfTestSweep();
    }

    /// <summary>Light every segment and drop back the first time the bar appears (rev-light style self-test).</summary>
    private void SelfTestSweep()
    {
        if (_swept) return;
        _swept = _sweeping = true;
        void Set(double x) { Display = x; Invalidate(); }
        new Animation
        {
            { 0, 0.5, new Animation(Set, 0, Maximum, Easing.CubicIn) },
            { 0.5, 1, new Animation(Set, Maximum, 0, Easing.CubicOut) },
        }.Commit(this, "led", length: 1100, finished: (_, _) => { _sweeping = false; AnimateTo(Value); });
    }

    private void AnimateTo(double? v)
    {
        if (_sweeping) return;
        var end = Math.Clamp(v ?? 0, 0, Maximum);
        var start = Display;
        this.AbortAnimation("led");
        new Animation(x => { Display = x; Invalidate(); }, start, end, Easing.CubicOut).Commit(this, "led", length: 600);
    }

    private void OnPulseChanged(bool on)
    {
        this.AbortAnimation("pulse");
        if (on)
            new Animation(x => { PulsePhase = x; Invalidate(); }, 0, 1).Commit(this, "pulse", length: 1200, repeat: () => Pulse);
        else
        {
            PulsePhase = 0;
            Invalidate();
        }
    }

    internal string Label => Value is { } v ? v.ToString("F0", CultureInfo.CurrentCulture) + "%" : "—";
}

internal sealed class LedBarDrawable(LedBarView v) : IDrawable
{
    private static readonly Color Off = Color.FromArgb("#252C38");
    private static readonly Color Green = Color.FromArgb("#2ECC71");
    private static readonly Color Yellow = Color.FromArgb("#F1C40F");
    private static readonly Color Red = Color.FromArgb("#E74C3C");

    public void Draw(ICanvas canvas, RectF rect)
    {
        var n = Math.Max(1, v.Segments);
        var gap = 3f;
        var w = (rect.Width - gap * (n - 1)) / n;
        var lit = v.Maximum <= 0 ? 0 : v.Display / v.Maximum * n;

        for (int i = 0; i < n; i++)
        {
            var frac = (i + 0.5) / n;
            var color = v.OnColor ?? (frac >= v.DangerAt ? Red : frac >= v.WarnAt ? Yellow : Green);
            var x = rect.Left + i * (w + gap);
            // Segments rise slightly towards the red end, like a rev bar.
            var h = rect.Height * (0.6f + 0.4f * i / Math.Max(1, n - 1));
            var y = rect.Bottom - h;

            float on = (float)Math.Clamp(lit - i, 0, 1);
            if (on > 0 && v.Pulse)
            {
                // Travelling shimmer across lit segments
                var wave = 0.5 + 0.5 * Math.Sin((v.PulsePhase * 2 * Math.PI) - i * 0.5);
                on *= (float)(0.45 + 0.55 * wave);
            }

            if (on > 0.05f)
            {
                canvas.SetShadow(SizeF.Zero, 8 * on, color);
                canvas.FillColor = color.WithAlpha(0.25f + 0.75f * on);
            }
            else
            {
                canvas.SetShadow(SizeF.Zero, 0, null);
                canvas.FillColor = Off;
            }
            canvas.FillRoundedRectangle(x, y, w, h, Math.Min(3, w / 3));
        }
        canvas.SetShadow(SizeF.Zero, 0, null);
    }
}
