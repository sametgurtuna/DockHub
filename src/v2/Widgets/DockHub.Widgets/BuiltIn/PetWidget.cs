using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// 1.x's "pet" (pet, named; kind, color, name): an original pixel cat or dog drawn with the view tree's pixels. It
/// blinks, sits now and then, sleeps at night, and a pet gives a heart. 1.x's walk along the dock needs a window of
/// the dock's own and is not here yet.
/// </summary>
public sealed class PetWidget : Widget
{
    // . empty, B body, D darker body, E eye, P pink, W light belly. The same cells as 1.x's PetSprite.
    private static readonly string[] CatStand =
    [
        "..........D...D.", "..........DD.DD.", "..........DBBBD.", "D.........BEBEB.", "D.........BBPBB.", ".D...BBBBBBBBBD.",
        ".DBBBBBBBBBBBD..", "..BBBBWWWBBBB...", "..BBBBWWWBBBB...", "..BB.BB...BB.BB.", "..DD.DD...DD.DD.",
    ];

    private static readonly string[] DogStand =
    [
        "..........BBB...", ".........BBBBB..", "D.......DBEBBB..", "D.......DBBBBBD.", ".D......DBBBBBBD", ".DBBBBBBBBBBBBP.",
        "..BBBBBBBBBBBB..", "..BBBWWWWBBBB...", "..BBBBBBBBBBB...", "..BB.BB...BB.BB.", "..DD.DD...DD.DD.",
    ];

    private static readonly string[] CatSit =
    [
        "..........D...D.", "..........DD.DD.", "..........DBBBD.", "..........BEBEB.", "..........BBPBB.", "........BBBBBBD.",
        ".......BBBBWWB..", "......BBBBBWWB..", "..DD..BBBBBWWB..", "...DDDBBBBBBBB..", "......DD.DD.DD..",
    ];

    private static readonly string[] DogSit =
    [
        "..........BBB...", ".........BBBBB..", "........DBEBBB..", "........DBBBBBD.", "........DBBBBBBD", "........BBBBBBP.",
        ".......BBBBWWB..", "......BBBBBWWB..", "..D...BBBBBWWB..", "...DDDBBBBBBBB..", "......DD.DD.DD..",
    ];

    /// <summary>Body, darker shade, eye.</summary>
    public static readonly Dictionary<string, (string Body, string Dark, string Eye)> Colors = new()
    {
        ["ginger"] = ("#E8954A", "#B06224", "#2A221C"),
        ["gray"] = ("#9AA3AD", "#636B75", "#222A30"),
        ["black"] = ("#3A3A42", "#1E1E24", "#F2D04A"),
        ["cream"] = ("#EBD9B4", "#C2A678", "#2E2620"),
        ["brown"] = ("#8B5A3C", "#5E3A24", "#1E1610"),
    };

    private int _tick;
    private int _hearts;
    private DateTime _heartUntil;
    private bool _sit;

    private bool Dog => Context.Settings.GetString("kind") == "dog";
    private string Color => Context.Settings.GetString("color") is { } c && Colors.ContainsKey(c) ? c : "ginger";
    private string Name => (Context.Settings.GetString("name") ?? "").Trim();
    private string DisplayName => Name.Length > 0 ? Name : Dog ? T("Your dog", "Köpeğiniz") : T("Your cat", "Kediniz");

    /// <summary>Asleep from 23:00 to 07:00.</summary>
    public static bool Asleep(DateTime now) => now.Hour is >= 23 or < 7;

    public override void Start()
    {
        _hearts = Context.LoadData("pet")["hearts"] is JsonValue h && h.TryGetValue(out int n) ? n : 0;
        Render();
        Context.Every(TimeSpan.FromSeconds(2), () =>
        {
            _tick++;
            // Sits down or gets up about once a minute.
            if (_tick % 30 == 0) _sit = !_sit;
            Render();
        });
    }

    /// <summary>The picture: its rows with the eyes closed when it blinks or sleeps, and its colors.</summary>
    public static (string[] Rows, Dictionary<char, string> Palette) Sprite(bool dog, string color, bool sit, bool eyesClosed)
    {
        var rows = dog ? sit ? DogSit : DogStand : sit ? CatSit : CatStand;
        var (body, dark, eye) = Colors.GetValueOrDefault(color, Colors["ginger"]);
        var palette = new Dictionary<char, string> { ['B'] = body, ['D'] = dark, ['E'] = eyesClosed ? dark : eye, ['P'] = "#F29AA8", ['W'] = "#F6EEE0" };
        return (rows, palette);
    }

    public override void OnAction(string action)
    {
        switch (action)
        {
            case "pet":
                _hearts++;
                _heartUntil = DateTime.Now.AddSeconds(3);
                _sit = false;
                Context.SaveData(new JsonObject { ["hearts"] = _hearts }, "pet");
                break;
            case "cat" or "dog":
                Context.Settings["kind"] = action;
                Context.SaveSettings();
                break;
            default:
                if (action.StartsWith("color:", StringComparison.Ordinal) && Colors.ContainsKey(action[6..]))
                {
                    Context.Settings["color"] = action[6..];
                    Context.SaveSettings();
                }
                break;
        }
        Render();
    }

    public override void OnInput(string action, string text)
    {
        if (action != "name") return;
        Context.Settings["name"] = text.Trim().Length > 20 ? text.Trim()[..20] : text.Trim();
        Context.SaveSettings();
        Render();
    }

    private void Render()
    {
        var now = DateTime.Now;
        bool asleep = Asleep(now) && now >= _heartUntil;
        bool blink = asleep || _tick % 4 == 3;
        var (rows, palette) = Sprite(Dog, Color, asleep || _sit, blink);
        bool heart = now < _heartUntil;
        var picture = View.Pixels(rows, palette, Context.Globals.Compact ? 2 : 2.5);
        var mark = heart ? View.Text("♥", "caption", "bad") : asleep ? View.Text("z", "caption", "dim") : View.Spacer(8);
        var body = View.Row(0, picture, mark);
        var root = Context.Variant == "named" && !Context.Globals.Compact
            ? View.Button("pet", View.Column(0, body, View.Text(Ui.Short(DisplayName, 10), "caption", "dim")))
            : View.Button("pet", body);
        var panel = Ui.Panel(8,
            Ui.Header(DisplayName, asleep ? T("Asleep, it's night", "Uyuyor, gece oldu") : T($"Petted {_hearts} times", $"{_hearts} kez sevildi")),
            View.Button("pet", View.Pixels(rows, palette, 4)),
            View.Input("name", Name, T("Its name", "Adı")),
            Ui.Chips([Ui.Chip("cat", T("Cat", "Kedi"), !Dog), Ui.Chip("dog", T("Dog", "Köpek"), Dog)]),
            Ui.Chips(Colors.Keys.Select(c => Ui.Chip("color:" + c, ColorName(c), c == Color))));
        Context.Show(root, Context.Globals.Compact ? 48 : 64, panel);
    }

    private string ColorName(string color) => color switch
    {
        "ginger" => T("Ginger", "Sarman"),
        "gray" => T("Gray", "Gri"),
        "black" => T("Black", "Siyah"),
        "cream" => T("Cream", "Krem"),
        _ => T("Brown", "Kahverengi"),
    };
}
