using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;

namespace DockHub.Widgets.BuiltIn;

/// <summary>CPU and memory use, as numbers, rings or bars (1.x's variants). Updated every two seconds.</summary>
public sealed class SystemWidget : Widget
{
    private readonly SystemSampler _sampler = new();
    private readonly Queue<double> _history = new();
    private double? _cpu;
    private double? _memory;

    public override void Start()
    {
        Sample();
        Context.Every(TimeSpan.FromSeconds(2), Sample);
    }

    private void Sample()
    {
        _cpu = _sampler.Cpu() ?? _cpu;
        _memory = SystemSampler.Memory();
        if (_cpu is double c)
        {
            _history.Enqueue(c);
            while (_history.Count > 30) _history.Dequeue();
        }
        Render();
    }

    private static string Percent(double? value) => value is double v ? Math.Round(v * 100).ToString(CultureInfo.InvariantCulture) + "%" : "–";

    private static string Tone(double? value) => value switch { > 0.9 => "bad", > 0.75 => "warn", _ => "accent" };

    private void Render()
    {
        (JsonObject view, double width) = Context.Variant switch
        {
            // On a side edge, whatever the variant: the processor as a ring with its number, memory as a bar under it.
            _ when Context.Globals.Compact => (View.Column(3,
                View.Ring(_cpu ?? 0, 32, Tone(_cpu), View.Text(Percent(_cpu), "caption")),
                View.Bar(_memory ?? 0, Tone(_memory))), 40.0),
            "rings" => (View.Row(8,
                View.Ring(_cpu ?? 0, 32, Tone(_cpu), View.Text(Percent(_cpu), "caption")),
                View.Ring(_memory ?? 0, 32, Tone(_memory), View.Text(Percent(_memory), "caption"))), 92.0),
            "bars" => (View.Column(3,
                View.Row(6, View.Text("CPU", "caption", "dim"), View.Text(Percent(_cpu), "caption")),
                View.Spark(_history, Tone(_cpu)),
                View.Row(6, View.Text("RAM", "caption", "dim"), View.Text(Percent(_memory), "caption")),
                View.Bar(_memory ?? 0, Tone(_memory))), 96.0),
            _ => (View.Column(1,
                View.Row(6, View.Text("CPU", "caption", "dim"), View.Text(Percent(_cpu), "body")),
                View.Row(6, View.Text("RAM", "caption", "dim"), View.Text(Percent(_memory), "body"))), 80.0),
        };
        Context.Show(view, width);
    }
}
