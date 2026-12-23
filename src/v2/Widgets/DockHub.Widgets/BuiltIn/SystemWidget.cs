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
    private readonly List<double> _cpuPast = [], _memoryPast = [];

    /// <summary>The last minute, a value every two seconds.</summary>
    private static void Remember(List<double> past, double? value)
    {
        past.Add(Math.Round(value ?? 0, 2));
        if (past.Count > 30) past.RemoveAt(0);
    }

    public override void Start()
    {
        Sample();
        Context.Every(TimeSpan.FromSeconds(2), Sample);
    }

    private void Sample()
    {
        _cpu = _sampler.Cpu() ?? _cpu;
        _memory = SystemSampler.Memory();
        Remember(_cpuPast, _cpu);
        Remember(_memoryPast, _memory);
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
        Context.Show(view, width, Panel());
    }

    /// <summary>Both as big rings, and the last minute of each while the widget runs.</summary>
    private JsonObject Panel()
    {
        JsonObject Part(string name, double? value, IEnumerable<double> past, string tone) => View.Column(8,
            View.Ring(value ?? 0, 60, Tone(value, tone), View.Text(Percent(value), "body")),
            View.Text(name, "caption", "dim"),
            View.Spark(past, tone));
        return Ui.Panel(14, Ui.Header(T("System", "Sistem")),
            View.Row(28, Part(T("Processor", "İşlemci"), _cpu, _cpuPast, "magenta"), Part(T("Memory", "Bellek"), _memory, _memoryPast, "blue")));
    }
}
