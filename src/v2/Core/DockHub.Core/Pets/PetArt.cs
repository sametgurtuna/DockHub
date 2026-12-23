namespace DockHub.Core.Pets;

/// <summary>1.x's pixel cat and dog: standing, a step, sitting, in five colors. The widget and the walk along the dock draw them.</summary>
public static class PetArt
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

    private static readonly string[] CatStep =
    [
        "..........D...D.", "..........DD.DD.", "..........DBBBD.", ".D........BEBEB.", "D.........BBPBB.", "D....BBBBBBBBBD.",
        ".DBBBBBBBBBBBD..", "..BBBBWWWBBBB...", "..BBBBWWWBBBB...", "...BB.BB.BB.BB..", "...DD.DD.DD.DD..",
    ];

    private static readonly string[] DogStep =
    [
        "..........BBB...", ".........BBBBB..", ".D......DBEBBB..", "D.......DBBBBBD.", "D.......DBBBBBBD", ".DBBBBBBBBBBBBP.",
        "..BBBBBBBBBBBB..", "..BBBWWWWBBBB...", "..BBBBBBBBBBB...", "...BB.BB.BB.BB..", "...DD.DD.DD.DD..",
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

    /// <summary>The picture: its rows, looking right unless <paramref name="left"/>, and its colors (the eyes closed when it blinks or sleeps).</summary>
    public static (string[] Rows, Dictionary<char, string> Palette) Sprite(bool dog, string color, bool sit, bool eyesClosed, bool step = false, bool left = false)
    {
        var rows = dog ? sit ? DogSit : step ? DogStep : DogStand : sit ? CatSit : step ? CatStep : CatStand;
        if (left) rows = rows.Select(r => new string(r.Reverse().ToArray())).ToArray();
        var (body, dark, eye) = Colors.GetValueOrDefault(color, Colors["ginger"]);
        var palette = new Dictionary<char, string> { ['B'] = body, ['D'] = dark, ['E'] = eyesClosed ? dark : eye, ['P'] = "#F29AA8", ['W'] = "#F6EEE0" };
        return (rows, palette);
    }
}
