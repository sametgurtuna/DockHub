namespace DockHub.Core.Settings;

/// <summary>
/// The first start of 2.0 over 1.x's settings. config.json itself needs no change: 2.0 reads 1.x's names and keeps
/// what it doesn't use. Only 2.0's own settings are made, from the closest 1.x ones.
/// </summary>
public static class Migration1x
{
    public static V2Settings CreateV2(SharedConfig shared) => new()
    {
        Glass = GlassFor(shared.Backdrop),
        // 1.x had no Start menu of its own; 2.0's is the default for everyone, and Windows' stays one click away.
        StartMenu = StartMenuChoice.DockHub,
        // The tour shows what is new, so people coming from 1.x see it too.
        TourDone = false,
    };

    /// <summary>1.x's glass to 2.0's: blur becomes the shaped glass; no-blur kinds become the plain color.</summary>
    public static GlassKind GlassFor(BackdropKind backdrop) => backdrop switch
    {
        BackdropKind.Acrylic => GlassKind.Acrylic,
        BackdropKind.Solid or BackdropKind.Transparent => GlassKind.Color,
        _ => GlassKind.Shaped,
    };
}
