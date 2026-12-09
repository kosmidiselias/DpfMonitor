namespace DpfMonitor.Controls;

/// <summary>Small animated flame icon (drawn, so it doesn't depend on emoji fonts). Flickers while IsBurning.</summary>
public class FlameView : GraphicsView
{
    public static readonly BindableProperty IsBurningProperty = BindableProperty.Create(
        nameof(IsBurning), typeof(bool), typeof(FlameView), false, propertyChanged: (b, o, n) => ((FlameView)b).OnBurningChanged((bool)n));

    public bool IsBurning { get => (bool)GetValue(IsBurningProperty); set => SetValue(IsBurningProperty, value); }

    internal double Phase { get; private set; }

    public FlameView()
    {
        Drawable = new FlameDrawable(this);
        BackgroundColor = Colors.Transparent;
    }

    private void OnBurningChanged(bool on)
    {
        this.AbortAnimation("flicker");
        if (on)
            new Animation(x => { Phase = x; Invalidate(); }, 0, 1).Commit(this, "flicker", length: 900, repeat: () => IsBurning);
    }
}

internal sealed class FlameDrawable(FlameView v) : IDrawable
{
    public void Draw(ICanvas canvas, RectF rect)
    {
        var t = v.Phase * Math.PI * 2;
        var sway = (float)Math.Sin(t) * rect.Width * 0.06f;
        var stretch = 1f + (float)Math.Sin(t * 2) * 0.06f;

        void Flame(float scale, Color top, Color bottom)
        {
            var w = rect.Width * scale;
            var h = rect.Height * scale * stretch;
            var cx = rect.Center.X;
            var bottomY = rect.Bottom - rect.Height * 0.05f;
            var path = new PathF();
            path.MoveTo(cx + sway, bottomY - h);                                       // tip
            path.CurveTo(cx + w * 0.55f, bottomY - h * 0.55f, cx + w * 0.5f, bottomY, cx, bottomY);
            path.CurveTo(cx - w * 0.5f, bottomY, cx - w * 0.55f, bottomY - h * 0.55f, cx + sway, bottomY - h);
            path.Close();
            canvas.SetFillPaint(new LinearGradientPaint
            {
                StartColor = top,
                EndColor = bottom,
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
            }, new RectF(cx - w / 2, bottomY - h, w, h));
            canvas.FillPath(path);
        }

        canvas.SetShadow(SizeF.Zero, rect.Width * 0.3f, Color.FromArgb("#FFD54F"));
        Flame(0.95f, Color.FromArgb("#FFEB3B"), Color.FromArgb("#D32F2F"));
        canvas.SetShadow(SizeF.Zero, 0, null);
        Flame(0.5f, Color.FromArgb("#FFFFFF"), Color.FromArgb("#FFC107"));
    }
}
