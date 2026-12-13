using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DepotDownloader.Gui;

// No external charting dependency. Samples are rates reported by the CLI,
// with actual elapsed-time spacing and a shared scale for both series.
public sealed class ThroughputChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<SpeedSample>?> SamplesProperty =
        AvaloniaProperty.Register<ThroughputChart, IReadOnlyList<SpeedSample>?>(nameof(Samples));

    static ThroughputChart() => AffectsRender<ThroughputChart>(SamplesProperty);

    public IReadOnlyList<SpeedSample>? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width < 12 || height < 12) return;
        var area = new Rect(4, 4, width - 8, height - 8);
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(65, 128, 128, 128)), 1);
        for (var i = 0; i <= 4; i++)
        {
            var y = area.Y + area.Height * i / 4;
            context.DrawLine(grid, new Point(area.X, y), new Point(area.Right, y));
        }
        var samples = Samples;
        if (samples == null || samples.Count == 0) return;

        var end = samples[^1].Seconds;
        var start = Math.Max(0, end - 120);
        // Initially use the same two-minute domain, with the newest point at the right.
        var span = Math.Max(120, end - start);
        var scale = Math.Max(1, samples.Max(s => Math.Max(s.Cdn, s.Write)));
        Point Map(SpeedSample sample, double rate) =>
            new(area.Right - Math.Clamp((end - sample.Seconds) / span, 0, 1) * area.Width,
                area.Bottom - Math.Clamp(rate / scale, 0, 1) * area.Height);

        var cdn = new Pen(new SolidColorBrush(Color.Parse("#478BE6")), 2);
        var write = new Pen(new SolidColorBrush(Color.Parse("#21A67A")), 2);
        for (var i = 1; i < samples.Count; i++)
        {
            var a = samples[i - 1];
            var b = samples[i];
            context.DrawLine(cdn, Map(a, a.Cdn), Map(b, b.Cdn));
            context.DrawLine(write, Map(a, a.Write), Map(b, b.Write));
        }
        if (samples.Count == 1)
        {
            var sample = samples[0];
            var p = Map(sample, sample.Cdn);
            context.DrawLine(cdn, new Point(p.X - 3, p.Y), p);
            p = Map(sample, sample.Write);
            context.DrawLine(write, new Point(p.X - 3, p.Y), p);
        }
    }
}
