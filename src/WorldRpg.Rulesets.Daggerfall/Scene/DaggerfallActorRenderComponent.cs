using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>An actor's classic sprite, which it draws as when its look has no refreshed depiction; decoupled from gameplay kind.</summary>
internal enum ActorVisualKind
{
    Billboard,
    DirectionalMobile,
    PortraitOnly,
    None,
}

/// <summary>
/// Decoupled visual specification for a live actor in <c>EntityStore</c>: the classic sprite it draws as (a billboard's
/// archive and record, or a classic mobile), and its <see cref="LookId"/>, the art record content names as its look,
/// which the appearance resolves to that record's refreshed depiction (a splat character, a refreshed sprite).
/// </summary>
internal sealed record ActorVisualSpec(
    ActorVisualKind Kind,
    string AssetKey,
    int? Archive = null,
    int? Record = null,
    int? MobileId = null,
    string? Gender = null,
    bool OnBase = true,
    string? LookId = null,
    Color? Tint = null,
    string? LiveryKey = null)
{
    internal static ActorVisualSpec NoneSpec { get; } = new(ActorVisualKind.None, string.Empty, OnBase: true);

    internal static ActorVisualSpec Billboard(int archive, int record, string? lookId = null, string? gender = null) =>
        new(ActorVisualKind.Billboard, $"sprite/texture-{archive}-{record}", Archive: archive, Record: record, Gender: gender, OnBase: true, LookId: lookId);

    internal static ActorVisualSpec DirectionalMobile(int mobileId, string? gender = null, bool onBase = true) =>
        new(ActorVisualKind.DirectionalMobile, $"actor/mobile-{mobileId}", MobileId: mobileId, Gender: gender, OnBase: onBase);

    internal static ActorVisualSpec PortraitOnly(string assetKey) =>
        new(ActorVisualKind.PortraitOnly, assetKey, OnBase: false);
}

/// <summary>
/// Tier-2 rendering component attached to every live actor in <c>EntityStore</c> (<c>Scene/</c>).
/// <see cref="DaggerfallSiteAppearance"/> reads this directly instead of branching on gameplay kind
/// or holding a parallel <c>npcVisuals</c> dictionary; mutating <see cref="Spec"/> supports in-place
/// visual swaps (such as guard promotion) on the same entity and durable ID.
/// </summary>
internal sealed class ActorRenderComponent(ActorVisualSpec spec)
{
    internal ActorVisualSpec Spec { get; private set; } = spec ?? throw new ArgumentNullException(nameof(spec));

    internal void SetVisual(ActorVisualSpec spec) => Spec = spec ?? throw new ArgumentNullException(nameof(spec));
}
