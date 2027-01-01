using Rusty.Engine;
using Rusty.Engine.Mechanics;
using RustyWorlds.Living;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

internal static class DaggerfallContinuousDestructionEffects
{
    private static readonly SecondDose ExtendTimeKeepStrength = new(Keeps.Sum, Keeps.Had);

    internal static IEnumerable<DaggerfallEffectDefinition> Definitions(IRandomService random, DaggerfallVitalityConsequences vitality,
        Action<DaggerfallEffectDamage> healthApplied, Action<DaggerfallSpellTrackResult> trackApplied,
        Func<long, bool> hostile, Action<long, long, string> attacked)
    {
        foreach (var (key, subtype) in new[] { ("continuous-damage-health", 0), ("continuous-damage-fatigue", 1), ("continuous-damage-spell-points", 2) })
        {
            int selected = subtype;
            yield return new(key, key, ExtendTimeKeepStrength,
                Apply: effect => Validate(effect, selected), Resume: effect => Validate(effect, selected),
                MagicRound: effect =>
                {
                    Track health = effect.Target.Get<StatsComponent>().GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value));
                    if (health.Current <= 0) { effect.ExpireAfterCurrentRound = true; return; }
                    long target = effect.TargetId;
                    int amount = vitality.MitigatePeriodicHarm(effect.SourceActor, effect.Target, DaggerfallHarmChannels.ForBundleElement(effect.Element),
                        DaggerfallPeriodicCast.RollMagnitude(effect, random, 1, selected, "daggerfall.continuous-damage.v1", $"{key}:"));
                    // The donor protects peaceful non-player actors from Sleep/fatigue damage and aggression.
                    if (selected == 1 && target != DaggerfallActorIdentity.PlayerEntityId && !hostile(target)) return;
                    if (selected == 0) healthApplied(new(vitality.ResolveSpellHealth(effect.SourceActor, effect.Target, amount, terminal:false)));
                    else trackApplied(vitality.ResolveSpellTrack(effect.SourceActor, effect.Target,
                        TrackId.Parse(selected == 1 ? DaggerfallMechanicsIds.Fatigue.Value : DaggerfallMechanicsIds.Magicka.Value),
                        selected == 1 ? DaggerfallFormulaPolicy.SpellFatigueDamage(amount) : amount));
                    if (effect.CasterId is long caster) attacked(caster, target, effect.BundleId ?? effect.Instance.Value);
                    if (health.Current <= 0) effect.ExpireAfterCurrentRound = true;
                },
                Spell: new(1, selected, SpellMaker: true, SupportsDuration:true, SupportsMagnitude:true,
                    AllowedElements:DaggerfallMagicAllowedElements.Fire | DaggerfallMagicAllowedElements.Cold
                        | DaggerfallMagicAllowedElements.Poison | DaggerfallMagicAllowedElements.Shock | DaggerfallMagicAllowedElements.Magic,
                    AllowedTargets:DaggerfallMagicAllowedTargets.Other,
                    CreateState: state => DaggerfallPeriodicCast.Encode(new(state,0)), MagnitudePerRound:true),
                IncumbentSettingsMatch:(_,_) => true, SourceScopedIncumbent:true);
        }
    }

    private static IEnumerable<Action> Validate(DaggerfallActiveEffect effect, int subtype)
    { DaggerfallPeriodicCast.Read(effect.State,1,subtype); return []; }

    internal static void EndOnDeath(DaggerfallEffects effects, long target)
    {
        foreach (var instance in effects.Active.Where(effect => effect.Definition.Spell is { Type:1, SubType:>=0 and <=2 }
            && effect.TargetId == target).Select(effect => effect.Instance).ToArray())
            effects.Cancel(instance);
    }
}
