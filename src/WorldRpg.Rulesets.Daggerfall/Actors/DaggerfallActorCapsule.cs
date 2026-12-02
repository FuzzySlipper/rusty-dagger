using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The capsule an actor walks in. One whose template authors a body walks in that body's: as tall as it stands and as thick
/// as it is narrow across its width or its length, never larger than the shared controller's capsule, so a small creature
/// fits its body while a large one still passes every doorway and corridor the navigation grids admit. Any other actor,
/// and one whose body is larger than the shared capsule both ways, walks in the shared one.
/// </summary>
internal static class DaggerfallActorCapsule
{
    /// <summary>The thinnest capsule a body walks in, so a fish or a bat's body still meets the floor and walls.</summary>
    private const float MinimumRadius = .1F;

    internal static CharacterShapeConfig? For(DaggerfallActorBody? body, CharacterShapeConfig shared)
    {
        if (body is not { } size) return null;
        float radius = Math.Clamp(MathF.Min(size.HalfWidth, size.HalfDepth), MinimumRadius, shared.Radius);
        float height = Math.Clamp(size.Height, radius * 2F + MinimumRadius, shared.StandingHeight);
        if (radius >= shared.Radius && height >= shared.StandingHeight) return null;
        // It crouches (it never does) in the share of its height the shared capsule crouches in.
        return new CharacterShapeConfig(height, MathF.Max(height * shared.CrouchedHeight / shared.StandingHeight, radius * 2F),
            radius, shared.ContactSkin, shared.ClearancePadding);
    }
}
