namespace DpfMonitor.Controls;

/// <summary>Spinning radar sweep with blips, shown while scanning for adapters.</summary>
public class RadarView : GraphicsView
{
    public static readonly BindableProperty IsActiveProperty = BindableProperty.Create(
        nameof(IsActive), typeof(bool), typeof(RadarView), false, propertyChanged: (b, o, n) => ((RadarView)b).Update());
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    internal float Angle;

    public RadarView()
    {
        Drawable = new RadarDrawable(this);
        BackgroundColor = Colors.Transparent;
        Loaded += (_, _) => Update();
    }

    private void Update()
    {
        this.AbortAnimation("radar");
        if (IsActive && IsLoaded)
            new Animation(x => { Angle = (float)x; Invalidate(); }, 0, 360)
                .Commit(this, "radar", length: 1400, easing: Easing.Linear, repeat: () => IsActive);
    }
}

internal sealed class RadarDrawable(RadarView v) : IDrawable
{
    private static readonly Color Green = Color.FromArgb("#2ECC71");
    private static readonly (float Deg, float R)[] Blips = [(40, 0.55f), (160, 0.8f), (250, 0.35f), (310, 0.7f)];

    public void Draw(ICanvas c, RectF r)
    {
        var cx = r.Center.X; var cy = r.Center.Y;
        var rad = Math.Min(r.Width, r.Height) / 2 - 1;
        c.StrokeColor = Green.WithAlpha(0.35f);
        c.StrokeSize = 1;
        c.DrawCircle(cx, cy, rad);
        c.DrawCircle(cx, cy, rad * 0.55f);
        // Sweep: fading trail of lines behind the beam
        for (int i = 0; i < 24; i++)
        {
            var deg = v.Angle - i * 3;
            var a = deg * MathF.PI / 180;
            c.StrokeColor = Green.WithAlpha(0.9f * (1 - i / 24f));
            c.StrokeSize = i == 0 ? 2 : 1.5f;
            c.DrawLine(cx, cy, cx + rad * MathF.Cos(a), cy + rad * MathF.Sin(a));
        }
        // Blips light up as the beam passes and fade after
        foreach (var (deg, rr) in Blips)
        {
            var since = ((v.Angle - deg) % 360 + 360) % 360;
            var glow = Math.Max(0, 1 - since / 200f);
            if (glow <= 0) continue;
            var a = deg * MathF.PI / 180;
            c.FillColor = Green.WithAlpha(glow);
            c.FillCircle(cx + rad * rr * MathF.Cos(a), cy + rad * rr * MathF.Sin(a), 2.2f);
        }
    }
}
