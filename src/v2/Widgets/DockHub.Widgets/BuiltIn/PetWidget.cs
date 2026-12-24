using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Pets;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// 1.x's "pet" (pet, named; kind, color, name): an original pixel cat or dog drawn with the view tree's pixels. It
/// blinks, sits now and then, sleeps at night, and a pet gives a heart. Its walk along the dock
/// (setting "walks") is the app's: it needs a window of its own.
/// </summary>
public sealed class PetWidget : Widget
{
    /// <summary>Body, darker shade, eye.</summary>
    public static Dictionary<string, (string Body, string Dark, string Eye)> Colors => PetArt.Colors;

    private int _tick;
    private int _hearts;
    private DateTime _heartUntil;
    private bool _sit;

    private bool Dog => Context.Settings.GetString("kind") == "dog";
    private string Color => Context.Settings.GetString("color") is { } c && Colors.ContainsKey(c) ? c : "ginger";
    private bool Walks => Context.Settings["walks"] is not JsonValue w || !w.TryGetValue(out bool on) || on;
    /// <summary>A little sound when it is petted (off by default). 1.x's "sound".</summary>
    private bool Sound => Context.Settings.GetBool("sound", false);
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
    public static (string[] Rows, Dictionary<char, string> Palette) Sprite(bool dog, string color, bool sit, bool eyesClosed) =>
        PetArt.Sprite(dog, color, sit, eyesClosed);

    public override void OnAction(string action)
    {
        switch (action)
        {
            case "pet":
                _hearts++;
                _heartUntil = DateTime.Now.AddSeconds(3);
                _sit = false;
                Context.SaveData(new JsonObject { ["hearts"] = _hearts }, "pet");
                if (Sound) Context.Report(Dog ? "sound:dog" : "sound:cat", true);
                break;
            case "cat" or "dog":
                Context.Settings["kind"] = action;
                Context.SaveSettings();
                break;
            case "walks":
                Context.Settings["walks"] = !Walks;
                Context.SaveSettings();
                break;
            case "sound":
                Context.Settings["sound"] = !Sound;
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
            Ui.Chips(Colors.Keys.Select(c => Ui.Chip("color:" + c, ColorName(c), c == Color))),
            Ui.Chips([Ui.Chip("walks", T("Walks along the dock", "Dock boyunca yürür"), Walks), Ui.Chip("sound", T("Makes a sound", "Ses çıkarır"), Sound)]));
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
