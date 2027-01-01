using System.Text.Json;
using Rusty.Engine.Mechanics;
using RustyWorlds.Living;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

internal static class DaggerfallParalysisEffects
{
    internal static DaggerfallEffectDefinition Definition(Action<long, long, string> attacked) => new(
        "paralyze", "paralyze", SecondDose.Beside,
        Apply: effect =>
        {
            Validate(effect);
            if (effect.CasterId is long caster) attacked(caster, effect.TargetId, effect.BundleId ?? effect.Instance.Value);
            return [];
        }, Resume: effect =>
        {
            // Restoring the completed attack's control state must not perform another attack reaction.
            Validate(effect);
            return [];
        },
        Feedback: DaggerfallEffectFeedback.MagicSparkle,
        Spell: new(0, -1, SpellMaker: true, SupportsDuration: true, RollChanceOnCast: true, IsParalysis: true,
            AllowedElements: DaggerfallMagicAllowedElements.Fire | DaggerfallMagicAllowedElements.Cold
                | DaggerfallMagicAllowedElements.Poison | DaggerfallMagicAllowedElements.Shock | DaggerfallMagicAllowedElements.Magic,
            AllowedTargets: DaggerfallMagicAllowedTargets.Other),
        ControlRestrictions: new(Movement: true, PhysicalAttacks: true),
        Every: null);

    internal static int Cure(DaggerfallEffects effects, long targetId) => End(effects, targetId, cure: true);
    internal static int EndOnDeath(DaggerfallEffects effects, long targetId) => End(effects, targetId, cure: false);

    private static int End(DaggerfallEffects effects, long targetId, bool cure)
    {
        var matches = effects.Active.Where(effect => effect.Definition.Key == "paralyze"
            && effect.TargetId == targetId).Select(effect => effect.Instance).ToArray();
        foreach (var instance in matches)
            if (cure) effects.Cure(instance); else effects.Cancel(instance);
        return matches.Length;
    }

    private static void Validate(DaggerfallActiveEffect effect)
    {
        var state = effect.State.Deserialize(DaggerfallMagicJson.Default.DaggerfallCastEffectState);
        if (state?.Settings is not { Type: 0, SubType: -1 } || state.CasterLevel < 1 || state.SavePercent is < 1 or > 100
            || effect.Target.Get<StatsComponent>().GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Current <= 0)
            throw new ArgumentException("Paralysis requires an admitted current cast state and a living target.");
    }
}
