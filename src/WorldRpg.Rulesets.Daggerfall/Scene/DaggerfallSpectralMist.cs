using System.Text.Json;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The mist a spectre drawn as its splat body trails: <paramref name="Rate"/> soft billboards a second of linear
/// <paramref name="Color"/> (its alpha their most), each living <paramref name="Lifetime"/> seconds, rising from
/// <paramref name="Height"/> metres over its feet at up to <paramref name="Rise"/> m/s and drifting up to
/// <paramref name="Drift"/> m/s aside, swelling from <paramref name="Size"/>.X to .Y metres across as it fades in and out.
/// </summary>
internal sealed record DaggerfallSpectralMist(Color Color, float Rate, System.Numerics.Vector2 Lifetime, float Height, float Rise, float Drift,
    System.Numerics.Vector2 Size)
{
    internal static DaggerfallSpectralMist Default { get; } = new(new(.55F, .72F, 1F, .22F), 14F, new(1.6F, 2.8F), .35F, .25F, .18F, new(.35F, 1.1F));

    internal void Validate()
    {
        if (!(Color.R >= 0 && Color.G >= 0 && Color.B >= 0 && Color.A is >= 0 and <= 1) || !(Rate is >= 0 and <= 120)
            || !(Lifetime.X > 0 && Lifetime.Y >= Lifetime.X && Lifetime.Y <= 10) || !(Height is >= 0 and <= 3) || !(Rise is >= 0 and <= 3)
            || !(Drift is >= 0 and <= 3) || !(Size.X > 0 && Size.Y > 0 && Size.Y <= 5))
            throw new ArgumentException($"A spectre's mist has a colour with an alpha of 0 to 1, a rate of 0 to 120 a second, lifetimes above 0 " +
                $"up to 10 s, a height, rise and drift of 0 to 3 and sizes above 0 up to 5 m, not {this}.");
    }

    internal static DaggerfallSpectralMist Read(JsonElement e)
    {
        JsonElement color = e.GetProperty("color"), lifetime = e.GetProperty("lifetimeSeconds"), size = e.GetProperty("sizeMetres");
        if (color.GetArrayLength() != 4 || lifetime.GetArrayLength() != 2 || size.GetArrayLength() != 2)
            throw new ArgumentException($"A spectre's mist has a [red, green, blue, alpha] colour and [least, most] lifetimes and [first, last] sizes, not {e}.");
        return new(new(color[0].GetSingle(), color[1].GetSingle(), color[2].GetSingle(), color[3].GetSingle()), e.GetProperty("rate").GetSingle(),
            new(lifetime[0].GetSingle(), lifetime[1].GetSingle()), e.GetProperty("heightMetres").GetSingle(), e.GetProperty("rise").GetSingle(),
            e.GetProperty("drift").GetSingle(), new(size[0].GetSingle(), size[1].GetSingle()));
    }
}
