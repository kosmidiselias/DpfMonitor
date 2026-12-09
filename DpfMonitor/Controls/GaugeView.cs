using System.Globalization;

namespace DpfMonitor.Controls;

/// <summary>A colour zone on a gauge: values in [From, To) are drawn in Color.</summary>
public readonly record struct GaugeZone(double From, double To, Color Color);

/// <summary>
/// Car-dashboard style dial: 270° sweep, coloured zones, ticks with labels, glowing value arc,
/// animated needle and a digital read-out in the hub. Null value = "no data" (needle parked, greyed).
/// </summary>
public class GaugeView : GraphicsView
{
    public static readonly BindableProperty ValueProperty = BindableProperty.Create(
        nameof(Value), typeof(double?), typeof(GaugeView), null, propertyChanged: (b, o, n) => ((GaugeView)b).AnimateTo((double?)n));
    public static readonly BindableProperty MinimumProperty = BindableProperty.Create(
        nameof(Minimum), typeof(double), typeof(GaugeView), 0d, propertyChanged: Redraw);
    public static readonly BindableProperty MaximumProperty = BindableProperty.Create(
        nameof(Maximum), typeof(double), typeof(GaugeView), 100d, propertyChanged: Redraw);
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(
        nameof(Title), typeof(string), typeof(GaugeView), "", propertyChanged: Redraw);
    public static readonly BindableProperty UnitProperty = BindableProperty.Create(
        nameof(Unit), typeof(string), typeof(GaugeView), "", propertyChanged: Redraw);
    public static readonly BindableProperty DecimalsProperty = BindableProperty.Create(
        nameof(Decimals), typeof(int), typeof(GaugeView), 0, propertyChanged: Redraw);
    public static readonly BindableProperty MajorTicksProperty = BindableProperty.Create(
        nameof(MajorTicks), typeof(int), typeof(GaugeView), 5, propertyChanged: Redraw);
    public static readonly BindableProperty TickLabelScaleProperty = BindableProperty.Create(
        nameof(TickLabelScale), typeof(double), typeof(GaugeView), 1d, propertyChanged: Redraw);
    /// <summary>Zones as "from:to:#RRGGBB;from:to:#RRGGBB" (XAML friendly).</summary>
    public static readonly BindableProperty ZonesProperty = BindableProperty.Create(
        nameof(Zones), typeof(string), typeof(GaugeView), "", propertyChanged: (b, o, n) => ((GaugeView)b).ParseZones((string)n));
    /// <summary>Optional text under the read-out (e.g. "Good", "Regen zone").</summary>
    public static readonly BindableProperty CaptionProperty = BindableProperty.Create(
        nameof(Caption), typeof(string), typeof(GaugeView), "", propertyChanged: Redraw);

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }
    public int MajorTicks { get => (int)GetValue(MajorTicksProperty); set => SetValue(MajorTicksProperty, value); }
    /// <summary>Divide tick labels by this (e.g. 1000 for RPM to show "1 2 3 …").</summary>
    public double TickLabelScale { get => (double)GetValue(TickLabelScaleProperty); set => SetValue(TickLabelScaleProperty, value); }
    public string Zones { get => (string)GetValue(ZonesProperty); set => SetValue(ZonesProperty, value); }
    public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }

    internal IReadOnlyList<GaugeZone> ParsedZones { get; private set; } = Array.Empty<GaugeZone>();
    internal double DisplayValue { get; private set; }
    internal bool HasValue { get; private set; }

    /// <summary>Sweep the needle to full scale and back the first time the dial appears, like a car's cluster self-test.</summary>
    public bool SweepOnLoad { get; set; } = true;

    private bool _animating, _sweeping, _swept;

    public GaugeView()
    {
        Drawable = new GaugeDrawable(this);
        BackgroundColor = Colors.Transparent;
        DisplayValue = Minimum;
        Loaded += (_, _) => SelfTestSweep();
    }

    private void SelfTestSweep()
    {
        if (_swept || !SweepOnLoad) return;
        _swept = _sweeping = _animating = true;
        HasValue = true;
        void Set(double v) { DisplayValue = v; Invalidate(); }
        this.AbortAnimation("needle");
        new Animation
        {
            { 0, 0.45, new Animation(Set, Minimum, Maximum, Easing.CubicInOut) },
            { 0.45, 1, new Animation(Set, Maximum, Minimum, Easing.CubicInOut) },
        }.Commit(this, "needle", length: 1300, finished: (_, _) =>
        {
            _sweeping = false;
            DisplayValue = Minimum;
            AnimateTo(Value);
        });
    }

    private static void Redraw(BindableObject b, object o, object n) => ((GaugeView)b).Invalidate();

    private void ParseZones(string spec)
    {
        var zones = new List<GaugeZone>();
        foreach (var part in (spec ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = part.Split(':');
            if (p.Length == 3 &&
                double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var from) &&
                double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var to))
                zones.Add(new GaugeZone(from, to, Color.FromArgb(p[2])));
        }
        ParsedZones = zones;
        Invalidate();
    }

    private void AnimateTo(double? target)
    {
        if (_sweeping) return;                      // picked up when the self-test sweep finishes
        HasValue = target is not null;
        var end = Math.Clamp(target ?? Minimum, Minimum, Maximum);
        var start = DisplayValue;
        this.AbortAnimation("needle");
        if (Math.Abs(end - start) < 1e-9) { _animating = false; Invalidate(); return; }
        _animating = true;
        // Spring easing: the needle overshoots slightly and settles, like a real mechanical gauge.
        new Animation(v => { DisplayValue = v; Invalidate(); }, start, end, Easing.SpringOut)
            .Commit(this, "needle", length: 850, finished: (_, _) => { _animating = false; Invalidate(); });
    }

    internal Color ColorFor(double value)
    {
        foreach (var z in ParsedZones)
            if (value >= z.From && value < z.To) return z.Color;
        return ParsedZones.Count > 0 && value >= ParsedZones[^1].To ? ParsedZones[^1].Color : Color.FromArgb("#2F80ED");
    }

    internal string FormatValue()
    {
        if (!HasValue) return "—";
        // Digits roll with the needle while it moves (count-up), then show the exact value.
        var actual = _animating ? Math.Clamp(DisplayValue, Minimum, Maximum) : Value ?? DisplayValue;
        return actual.ToString("F" + Decimals, CultureInfo.CurrentCulture);
    }
}

internal sealed class GaugeDrawable(GaugeView g) : IDrawable
{
    private const float StartDeg = 135f;   // 7:30 o'clock
    private const float SweepDeg = 270f;   // to 4:30 o'clock

    private static readonly Color Face = Color.FromArgb("#1A1F28");
    private static readonly Color FaceEdge = Color.FromArgb("#2C3442");
    private static readonly Color Track = Color.FromArgb("#2A313D");
    private static readonly Color TickColor = Color.FromArgb("#C9D1D9");
    private static readonly Color Dim = Color.FromArgb("#5D6D7E");
    private static readonly Color NeedleColor = Color.FromArgb("#FF3B30");

    public void Draw(ICanvas canvas, RectF rect)
    {
        var size = Math.Min(rect.Width, rect.Height);
        if (size < 20) return;
        var cx = rect.Center.X;
        var cy = rect.Top + size / 2f + 2;
        var r = size / 2f - 4;
        var span = g.Maximum - g.Minimum;
        if (span <= 0) return;

        float Angle(double v) => StartDeg + (float)((Math.Clamp(v, g.Minimum, g.Maximum) - g.Minimum) / span) * SweepDeg;
        PointF Pt(float deg, float radius) =>
            new(cx + radius * MathF.Cos(deg * MathF.PI / 180f), cy + radius * MathF.Sin(deg * MathF.PI / 180f));

        // Bezel + face
        canvas.SetShadow(new SizeF(0, 3), 10, Color.FromArgb("#80000000"));
        canvas.FillColor = FaceEdge;
        canvas.FillCircle(cx, cy, r);
        canvas.SetShadow(SizeF.Zero, 0, null);
        canvas.SetFillPaint(new RadialGradientPaint
        {
            StartColor = Color.FromArgb("#262D39"),
            EndColor = Face,
            Center = new Point(0.5, 0.35),
            Radius = 0.7,
        }, new RectF(cx - r, cy - r, r * 2, r * 2));
        canvas.FillCircle(cx, cy, r - size * 0.025f);

        var arcR = r * 0.80f;
        var arcW = Math.Max(4f, size * 0.055f);

        // Track and zones
        StrokeArc(canvas, cx, cy, arcR, StartDeg, StartDeg + SweepDeg, Track, arcW);
        foreach (var z in g.ParsedZones)
            StrokeArc(canvas, cx, cy, arcR, Angle(z.From), Angle(z.To), z.Color.WithAlpha(g.HasValue ? 0.35f : 0.15f), arcW);

        // Glowing value arc
        var valueColor = g.HasValue ? g.ColorFor(g.DisplayValue) : Dim;
        if (g.HasValue && g.DisplayValue > g.Minimum)
        {
            canvas.SetShadow(SizeF.Zero, size * 0.06f, valueColor);
            StrokeArc(canvas, cx, cy, arcR, StartDeg, Angle(g.DisplayValue), valueColor, arcW);
            canvas.SetShadow(SizeF.Zero, 0, null);
        }

        // Ticks + labels
        var majors = Math.Max(1, g.MajorTicks);
        var labelSize = Math.Max(8f, size * 0.075f);
        canvas.Font = Microsoft.Maui.Graphics.Font.DefaultBold;
        for (int i = 0; i <= majors * 5; i++)
        {
            var deg = StartDeg + SweepDeg * i / (majors * 5);
            var major = i % 5 == 0;
            var outer = arcR - arcW / 2f - size * 0.02f;
            var inner = outer - (major ? size * 0.07f : size * 0.035f);
            canvas.StrokeColor = major ? TickColor : Dim;
            canvas.StrokeSize = major ? Math.Max(1.5f, size * 0.012f) : 1f;
            canvas.StrokeLineCap = LineCap.Round;
            var p1 = Pt(deg, inner);
            var p2 = Pt(deg, outer);
            canvas.DrawLine(p1, p2);

            if (major && size >= 130)
            {
                var v = g.Minimum + span * i / (majors * 5);
                var text = (v / g.TickLabelScale).ToString(span / g.TickLabelScale >= 10 ? "F0" : "0.#", CultureInfo.CurrentCulture);
                var lp = Pt(deg, inner - labelSize * 1.1f);
                canvas.FontColor = Dim;
                canvas.FontSize = labelSize;
                canvas.Font = Microsoft.Maui.Graphics.Font.Default;
                DrawCentered(canvas, text, lp.X, lp.Y, labelSize * 4, labelSize);
            }
        }

        // Read-out: value under the hub, then caption/unit, then title in the gap at the bottom of the dial.
        // Text boxes are generous (1.8× font) – iOS drops text whose line height exceeds its box.
        var valueSize = size * 0.15f;
        canvas.Font = Microsoft.Maui.Graphics.Font.DefaultBold;
        canvas.FontColor = g.HasValue ? Colors.White : Dim;
        canvas.FontSize = valueSize;
        DrawCentered(canvas, g.FormatValue(), cx, cy + size * 0.24f, r * 2, valueSize);

        var smallSize = Math.Max(8f, size * 0.065f);
        var hasCaption = !string.IsNullOrEmpty(g.Caption);
        canvas.Font = hasCaption ? Microsoft.Maui.Graphics.Font.DefaultBold : Microsoft.Maui.Graphics.Font.Default;
        canvas.FontColor = hasCaption ? valueColor : Dim;
        canvas.FontSize = smallSize;
        DrawCentered(canvas, hasCaption ? g.Caption : g.Unit, cx, cy + size * 0.355f, r * 2, smallSize);

        canvas.Font = Microsoft.Maui.Graphics.Font.DefaultBold;
        canvas.FontColor = TickColor;
        canvas.FontSize = Math.Max(7f, size * 0.058f);
        DrawCentered(canvas, g.Title.ToUpperInvariant(), cx, cy + size * 0.44f, r * 1.6f, Math.Max(7f, size * 0.058f));

        // Needle
        var nDeg = Angle(g.HasValue ? g.DisplayValue : g.Minimum);
        var tip = Pt(nDeg, arcR - arcW * 0.2f);
        var tail = Pt(nDeg + 180, r * 0.12f);
        var left = Pt(nDeg - 90, size * 0.022f);
        var right = Pt(nDeg + 90, size * 0.022f);
        var needle = new PathF();
        needle.MoveTo(tip);
        needle.LineTo(left);
        needle.LineTo(tail);
        needle.LineTo(right);
        needle.Close();
        canvas.SetShadow(SizeF.Zero, size * 0.04f, g.HasValue ? NeedleColor : null);
        canvas.FillColor = g.HasValue ? NeedleColor : Dim;
        canvas.FillPath(needle);
        canvas.SetShadow(SizeF.Zero, 0, null);

        // Hub
        canvas.FillColor = Color.FromArgb("#3A4352");
        canvas.FillCircle(cx, cy, size * 0.06f);
        canvas.FillColor = Color.FromArgb("#11151B");
        canvas.FillCircle(cx, cy, size * 0.03f);
    }

    private static void DrawCentered(ICanvas canvas, string text, float centerX, float centerY, float width, float fontSize)
    {
        var h = fontSize * 1.8f;
        canvas.DrawString(text, centerX - width / 2, centerY - h / 2, width, h, HorizontalAlignment.Center, VerticalAlignment.Center);
    }

    private static void StrokeArc(ICanvas canvas, float cx, float cy, float radius, float fromDeg, float toDeg, Color color, float width)
    {
        if (toDeg - fromDeg < 0.5f) return;
        var path = new PathF();
        var steps = Math.Max(2, (int)((toDeg - fromDeg) / 2f));
        for (int i = 0; i <= steps; i++)
        {
            var deg = fromDeg + (toDeg - fromDeg) * i / steps;
            var rad = deg * MathF.PI / 180f;
            var p = new PointF(cx + radius * MathF.Cos(rad), cy + radius * MathF.Sin(rad));
            if (i == 0) path.MoveTo(p); else path.LineTo(p);
        }
        canvas.StrokeColor = color;
        canvas.StrokeSize = width;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.DrawPath(path);
    }
}
