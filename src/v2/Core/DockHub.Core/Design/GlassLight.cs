namespace DockHub.Core.Design;

/// <summary>A color (ARGB) at a place (0 to 1) of a gradient.</summary>
public readonly record struct LightStop(uint Color, float Offset);

/// <summary>The light on the dock's glass, 1.x's gradients: the sheen inside it and the rim around it.</summary>
public sealed record GlassLight(IReadOnlyList<LightStop> Sheen, IReadOnlyList<LightStop> Rim, float Slant)
{
    private static readonly GlassLight
        Dark = new([new(0x12FFFFFF, 0), new(0x00FFFFFF, 0.55f)], [new(0x3DFFFFFF, 0), new(0x14FFFFFF, 0.5f), new(0x0AFFFFFF, 1)], 0),
        Light = new([new(0x40FFFFFF, 0), new(0x00FFFFFF, 0.55f)], [new(0xE6FFFFFF, 0), new(0x66FFFFFF, 0.5f), new(0x14000000, 1)], 0),
        LiquidDark = new([new(0x24FFFFFF, 0), new(0x0AFFFFFF, 0.4f), new(0x00FFFFFF, 0.6f), new(0x00000000, 0.6f), new(0x1F000000, 1)],
            [new(0x8CFFFFFF, 0), new(0x26FFFFFF, 0.45f), new(0x14FFFFFF, 0.8f), new(0x4DFFFFFF, 1)], 0.35f),
        LiquidLight = new([new(0x66FFFFFF, 0), new(0x1FFFFFFF, 0.4f), new(0x00FFFFFF, 0.6f), new(0x00000000, 0.6f), new(0x14000000, 1)],
            [new(0xF2FFFFFF, 0), new(0x80FFFFFF, 0.45f), new(0x33FFFFFF, 0.8f), new(0xB3FFFFFF, 1)], 0.35f);

    public static GlassLight For(bool dark, bool liquid) => liquid ? (dark ? LiquidDark : LiquidLight) : dark ? Dark : Light;
}
