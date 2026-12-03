namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>
/// The room an actor's body takes standing, in metres: half its width across, half its length from front to back, and its
/// height. It is the actor's gameplay body, authored with its template (#11354): where it stops short of whom it closes
/// on, where its blows reach from, and the capsule a small one walks in. However it is drawn, it fights at this size.
/// </summary>
internal readonly record struct DaggerfallActorBody(float HalfWidth, float HalfDepth, float Height)
{
    /// <summary>The most a body spans, in metres from its middle, which the template reader admits.</summary>
    internal const float MaximumSpan = 5F;
    internal const float MaximumHeight = 10F;

    /// <summary>
    /// How far its body reaches ahead of its middle, along its facing: its length, not the wings or arms spread across it,
    /// which come no nearer whom it faces (#11375).
    /// </summary>
    internal float Front => HalfDepth;

    internal bool IsValid => HalfWidth is > 0F and <= MaximumSpan && HalfDepth is > 0F and <= MaximumSpan
        && Height is > 0F and <= MaximumHeight;
}
