using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using RustyWorlds.Living;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Recovery and defensive policy over active effects, canonical tracks and cast admission.</summary>
internal static class DaggerfallRestorationEffects
{
    private static readonly SecondDose ExtendTimeKeepStrength = new(Keeps.Sum, Keeps.Had);

    internal static IEnumerable<DaggerfallEffectDefinition> Definitions(IRandomService random, Func<long, int> level, DaggerfallVitalityConsequences vitality)
    {
        yield return new("free-action", "free-action", ExtendTimeKeepStrength,
            Apply: effect => ValidateCast(effect, 26), Resume: effect => ValidateCast(effect, 26),
            Spell: new(26, -1, SpellMaker: true, SupportsDuration: true),
            MagicDefense: _ => new(0, 0, [], PreventsParalysis: true),
            IncumbentSettingsMatch: (_, _) => true, SourceScopedIncumbent: true, Every: null);
        yield return new("spell-absorption", "spell-absorption", ExtendTimeKeepStrength,
            Apply: effect => ValidateCast(effect, 20), Resume: effect => ValidateCast(effect, 20),
            Spell: new(20, -1, SpellMaker: true, SupportsDuration: true),
            MagicDefense: effect => new(Math.Clamp(DaggerfallMagicAdmissionPolicy.CalculateEffectChance(
                ReadCast(effect.State).Settings, level(effect.TargetId)), 0, 100), 0, []),
            IncumbentSettingsMatch: (_, _) => true, SourceScopedIncumbent: true, Every: null);
        // Different settings coexist; equivalent settings extend one incumbent without an extra heal.
        yield return new("regenerate", "regenerate", ExtendTimeKeepStrength,
            Apply: ValidateRegeneration, Resume: ValidateRegeneration,
            MagicRound: effect =>
            {
                _ = ReadRegeneration(effect.State);
                Track health = effect.Target.Get<StatsComponent>().GetTrack(TrackId.Parse("health"));
                if (health.Current <= 0) { effect.ExpireAfterCurrentRound = true; return; }
                int amount = DaggerfallPeriodicCast.RollMagnitude(effect, random, 18, -1, "daggerfall.regenerate.v1", "");
                vitality.RestoreSpellTrack(effect.Target, TrackId.Parse("health"), amount);
            },
            Spell: new(18, -1, SpellMaker: true, SupportsDuration: true, SupportsMagnitude: true,
                CreateState: state => RegenerationState(new(state, 0)), MagnitudePerRound: true),
            IncumbentSettingsMatch: (prior, incoming) => SameSettings(ReadRegeneration(prior).Cast, ReadRegeneration(incoming).Cast),
            SourceScopedIncumbent: true);
    }

    private static bool SameSettings(DaggerfallCastEffectState prior, DaggerfallCastEffectState incoming) =>
        prior.Settings with { Key = "settings" } == incoming.Settings with { Key = "settings" };

    internal static JsonElement RegenerationState(DaggerfallPeriodicCastState state) => DaggerfallPeriodicCast.Encode(state);
    internal static DaggerfallPeriodicCastState ReadRegeneration(JsonElement state) => DaggerfallPeriodicCast.Read(state, 18, -1);
    private static IEnumerable<Action> ValidateRegeneration(DaggerfallActiveEffect effect)
    { ReadRegeneration(effect.State); return []; }
    private static IEnumerable<Action> ValidateCast(DaggerfallActiveEffect effect, int type)
    { Validate(ReadCast(effect.State), type); return []; }
    private static DaggerfallCastEffectState ReadCast(JsonElement state) =>
        state.Deserialize(DaggerfallMagicJson.Default.DaggerfallCastEffectState)
            ?? throw new ArgumentException("Recovery/defense cast state is missing.");
    private static void Validate(DaggerfallCastEffectState state, int type)
    {
        if (state.Settings is not { SubType: -1 } || state.Settings.Type != type || state.CasterLevel < 1
            || state.SavePercent is < 1 or > 100 || state.Amount < 0)
            throw new ArgumentException("Recovery/defense state does not match its admitted compiled variant.");
    }
}
