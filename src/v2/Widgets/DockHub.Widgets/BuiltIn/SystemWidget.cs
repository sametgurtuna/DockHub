using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;

namespace DockHub.Widgets.BuiltIn;

/// <summary>CPU and memory use, as numbers, rings or bars (1.x's variants). Updated every two seconds.</summary>
public sealed class SystemWidget : Widget
{
    private readonly SystemSampler _sampler = new();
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
        Render();
    }

    private static string Percent(double? value) => value is double v ? Math.Round(v * 100).ToString(CultureInfo.InvariantCulture) + "%" : "–";

    private static string Tone(double? value, string usual) => value switch { > 0.9 => "bad", _ => usual };

    private void Render()
    {
        (JsonObject view, double width) = Context.Variant switch
        {
            // On a side edge, whatever the variant: the processor as a ring with its number, memory as a bar under it.
            _ when Context.Globals.Compact => (View.Column(3,
                View.Ring(_cpu ?? 0, 32, Tone(_cpu, "magenta"), View.Text(Ui.Points(_cpu ?? 0), "caption")),
                View.Bar(_memory ?? 0, Tone(_memory, "blue"))), 40.0),
            "rings" => (View.Row(16,
                Ui.Gauge(_cpu ?? 0, Tone(_cpu, "magenta"), View.Text(Ui.Points(_cpu ?? 0), "caption"), "CPU"),
                Ui.Gauge(_memory ?? 0, Tone(_memory, "blue"), View.Text(Ui.Points(_memory ?? 0), "caption"), "RAM")), 92.0),
            "bars" => (View.Column(3,
                Ui.Meter("CPU", _cpu ?? 0, Tone(_cpu, "magenta"), Percent(_cpu)),
                Ui.Meter("RAM", _memory ?? 0, Tone(_memory, "blue"), Percent(_memory))), 130.0),
            _ => (View.Row(18,
                Ui.Stat(Percent(_cpu), "CPU", Tone(_cpu, "magenta")),
                Ui.Stat(Percent(_memory), "RAM", Tone(_memory, "blue"))), 104.0),
        };
        Context.Show(view, width);
    }
}
