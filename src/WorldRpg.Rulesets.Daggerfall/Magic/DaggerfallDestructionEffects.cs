using System.Text.Json;
using Rusty.Engine.Mechanics;
using RustyWorlds.Living;
using WorldRpg.Kit.Combat;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Facts;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>The health an effect's damage took, as the harm pipeline applied it.</summary>
internal sealed record DaggerfallEffectDamage(DamageResult Result);

/// <summary>Immediate destruction consumes the casting owner's admitted magnitude/chance exactly once.</summary>
internal static class DaggerfallDestructionEffects
{
    internal static IEnumerable<DaggerfallEffectDefinition> Definitions(DaggerfallVitalityConsequences vitality,
        Action<DaggerfallEffectDamage> healthApplied, Action<DaggerfallSpellTrackResult> trackApplied,
        Func<long, bool> hostile, Action<long, long, string> attacked)
    {
        foreach (var (key, type, subtype) in new[] { ("damage-health", 4, 0), ("damage-fatigue", 4, 1),
            ("damage-spell-points", 4, 2), ("disintegrate", 5, -1) })
        {
            string selected = key;
            yield return new(key, key, SecondDose.Beside,
                Apply: effect => Validate(effect, type, subtype),
                Resume: _ => throw new ArgumentException("Immediate destruction cannot be saved as an active effect."),
                MagicRound: effect =>
                {
                    effect.ExpireAfterCurrentRound = true;
                    var state = Read(effect);
                    long target = effect.TargetId;
                    // The donor protects peaceful non-player quest actors from fatigue drain.
                    if (selected == "damage-fatigue" && target != DaggerfallActorIdentity.PlayerEntityId && !hostile(target)) return;
                    if (selected is "damage-health" or "disintegrate")
                        healthApplied(new(vitality.ResolveSpellHealth(effect.SourceActor, effect.Target, state.Amount, selected == "disintegrate")));
                    else
                    {
                        bool fatigue = selected == "damage-fatigue";
                        int amount = fatigue ? DaggerfallFormulaPolicy.SpellFatigueDamage(state.Amount) : state.Amount;
                        trackApplied(vitality.ResolveSpellTrack(effect.SourceActor, effect.Target,
                            TrackId.Parse(fatigue ? DaggerfallMechanicsIds.Fatigue.Value : DaggerfallMechanicsIds.Magicka.Value), amount));
                    }
                    // A DFU dungeon CastSpell bundle has no entity caster. Its admitted action
                    // source supplies the player-level power, while the target fallback above
                    // supplies the ordinary consequence owner; there is no actor to notify as an
                    // attacker or to use as an aggro identity.
                    if (effect.CasterId is long liveCaster)
                        attacked(liveCaster, target, effect.BundleId ?? effect.Instance.Value);
                },
                // DamageHealth/Fatigue/SpellPoints and Disintegrate are TargetFlags_Other in the donor.
                Spell: new(type, subtype, SpellMaker: true, SupportsMagnitude: type == 4, RollChanceOnCast: type == 5,
                    AllowedTargets: DaggerfallMagicAllowedTargets.Other,
                    AllowedElements: DaggerfallMagicAllowedElements.Fire | DaggerfallMagicAllowedElements.Cold
                        | DaggerfallMagicAllowedElements.Poison | DaggerfallMagicAllowedElements.Shock | DaggerfallMagicAllowedElements.Magic));
        }
    }

    private static DaggerfallCastEffectState Read(DaggerfallActiveEffect effect) =>
        effect.State.Deserialize(DaggerfallMagicJson.Default.DaggerfallCastEffectState)
            ?? throw new ArgumentException("Immediate destruction cast state is missing.");

    private static IEnumerable<Action> Validate(DaggerfallActiveEffect effect, int type, int subtype)
    {
        var state = Read(effect);
        bool actorlessDungeonAction = effect.CasterId is null
            && state.Origin is { Source: DaggerfallCastSource.DungeonAction, ActionSource: { IsValid: true } };
        if ((!actorlessDungeonAction && effect.CasterId is null) || state.Settings.Type != type || state.Settings.SubType != subtype
            || state.CasterLevel < 1 || state.Amount < 0 || state.SavePercent is < 1 or > 100)
            throw new ArgumentException("Immediate destruction state does not match its admitted compiled variant.");
        return [];
    }
}
