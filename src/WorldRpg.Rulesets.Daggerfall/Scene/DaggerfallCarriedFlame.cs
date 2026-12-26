using System.Numerics;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>The light a carried flame gives now, for the site it is in to draw.</summary>
/// <param name="Flicker">The share it rises and falls by, or null for the lamps' own.</param>
internal readonly record struct DaggerfallCarriedFlame(Vector3 Position, Vector3 Color, float Intensity, float Range, float Decay,
    float? Flicker, bool CastsShadow);
