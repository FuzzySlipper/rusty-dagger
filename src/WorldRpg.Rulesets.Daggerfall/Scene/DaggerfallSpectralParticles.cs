using System.Numerics;
using System.Text.Json;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// One layer of the particles a spectre drawn as its splat body is wreathed in: from each of <paramref name="Heights"/>
/// (metres over its feet), <paramref name="Rate"/> billboards a second of linear <paramref name="Color"/> (its alpha their
/// most), each living <paramref name="Lifetime"/> seconds, rising at up to <paramref name="Rise"/> m/s and drifting up to
/// <paramref name="Drift"/> m/s aside, from <paramref name="Size"/>.X to .Y metres across. Each fades in and out, flaring
/// and dimming <paramref name="Flicker"/> times between; an <paramref name="Additive"/> one glows on what is behind it. A
/// <paramref name="Wisp"/> layer draws the art pack's wisp strands, each particle playing them once through its life;
/// the others, and a wisp layer where the pack has none, the soft glow.
/// </summary>
internal sealed record DaggerfallSpectralParticles(Color Color, float Rate, Vector2 Lifetime, float[] Heights, float Rise, float Drift,
    Vector2 Size, int Flicker, bool Additive, bool Wisp)
{
    /// <summary>Thin pale strands curling up the length of the body, gone within a second so the trail a moving spectre leaves stays short
    /// (Patch: "they just linger a bit long so the trail behind him looks a bit weird").</summary>
    internal static DaggerfallSpectralParticles Wisps { get; } = new(new(.7F, .85F, 1F, .5F), 15F, new(.6F, 1F), [.25F, .75F, 1.25F, 1.7F],
        .35F, .12F, new(.16F, .34F), 0, false, true);

    /// <summary>Tiny cold sparks that twinkle as they rise.</summary>
    internal static DaggerfallSpectralParticles Motes { get; } = new(new(.75F, .9F, 1F, .9F), 28F, new(.5F, .9F), [.3F, .9F, 1.5F],
        .3F, .25F, new(.025F, .05F), 3, true, false);

    /// <summary>Most particles one emitter keeps alive: every one its rate starts over its longest life, with room to spare.</summary>
    internal uint MaximumAlive => (uint)MathF.Ceiling(Rate * Lifetime.Y * 1.25F) + 4;

    /// <summary>Its colour over its life: in from nothing, then out to nothing, a steady one dissolving fast from its peak and a flickering
    /// one flaring and dimming <see cref="Flicker"/> times between.</summary>
    internal PresentationParticleColorKey[] ColorCurve()
    {
        Color clear = Color with { A = 0 };
        if (Flicker == 0) return [new(0, clear), new(.15F, Color), new(.45F, Color with { A = Color.A * .3F }), new(1, clear)];
        int beats = (2 * Flicker) + 1;
        Color dim = Color with { A = Color.A * .25F };
        return [new(0, clear), .. Enumerable.Range(1, beats).Select(beat => new PresentationParticleColorKey(beat / (beats + 1F), beat % 2 == 1 ? Color : dim)),
            new(1, clear)];
    }

    internal void Validate()
    {
        if (!(Color.R >= 0 && Color.G >= 0 && Color.B >= 0 && Color.A is >= 0 and <= 1) || !(Rate is >= 0 and <= 120)
            || !(Lifetime.X > 0 && Lifetime.Y >= Lifetime.X && Lifetime.Y <= 10) || Heights.Length is 0 or > 8 || !Heights.All(height => height is >= 0 and <= 3)
            || !(Rise is >= 0 and <= 3) || !(Drift is >= 0 and <= 3) || !(Size.X > 0 && Size.Y > 0 && Size.Y <= 5) || Flicker is < 0 or > 8)
            throw new ArgumentException($"A spectre's particles have a colour with an alpha of 0 to 1, a rate of 0 to 120 a second, lifetimes above 0 " +
                $"up to 10 s, one to eight heights of 0 to 3 m, a rise and drift of 0 to 3, sizes above 0 up to 5 m and 0 to 8 flickers, not {this}.");
    }

    internal static DaggerfallSpectralParticles Read(JsonElement e)
    {
        JsonElement color = e.GetProperty("color"), lifetime = e.GetProperty("lifetimeSeconds"), size = e.GetProperty("sizeMetres");
        if (color.GetArrayLength() != 4 || lifetime.GetArrayLength() != 2 || size.GetArrayLength() != 2)
            throw new ArgumentException($"A spectre's particles have a [red, green, blue, alpha] colour and [least, most] lifetimes and [first, last] sizes, not {e}.");
        return new(new(color[0].GetSingle(), color[1].GetSingle(), color[2].GetSingle(), color[3].GetSingle()), e.GetProperty("rate").GetSingle(),
            new(lifetime[0].GetSingle(), lifetime[1].GetSingle()), [.. e.GetProperty("heightsMetres").EnumerateArray().Select(height => height.GetSingle())],
            e.GetProperty("rise").GetSingle(), e.GetProperty("drift").GetSingle(), new(size[0].GetSingle(), size[1].GetSingle()),
            e.GetProperty("flicker").GetInt32(), e.GetProperty("additive").GetBoolean(), e.GetProperty("wisp").GetBoolean());
    }
}
