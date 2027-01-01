using System.Text.Json;
using System.Text.Json.Serialization;
using Rusty.Engine.Mechanics;
using RustyWorlds.Living;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Durable meaning captured by one paid temple blessing.</summary>
internal sealed record DaggerfallTempleBlessingState(
    [property: JsonRequired] int DeityFactionId,
    [property: JsonRequired] DaggerfallTempleBlessingTarget Target,
    [property: JsonRequired] int Region,
    [property: JsonRequired] int Magnitude,
    [property: JsonRequired] int DurationMinutes,
    [property: JsonRequired] double ExpiresAtGameSecond)
{
    internal DaggerfallTempleBlessingState Validate()
    {
        if (!DaggerfallTemplePolicy.TryResolveTarget(DeityFactionId, out DaggerfallTempleBlessingTarget expected)
            || expected != Target
            || Target == DaggerfallTempleBlessingTarget.None
            || Magnitude is < 2 or > 11
            || DurationMinutes is < 1 or > DaggerfallTemplePolicy.MaximumBlessingMinutes
            || !double.IsFinite(ExpiresAtGameSecond)
            || ExpiresAtGameSecond < 0d
            || (Target == DaggerfallTempleBlessingTarget.LegalReputation
                ? Region is < 0 or > 61
                : Region != -1))
            throw new ArgumentException("Temple blessing state is malformed.");
        return this;
    }

    /// <summary>
    /// Validates the remaining lifetime against the one current world clock. A past deadline is
    /// accepted so the canonical lifecycle can retire it; a future deadline must fit inside the
    /// paid duration that this current save carries.
    /// </summary>
    internal DaggerfallTempleBlessingState ValidateAt(double currentGameSecond)
    {
        Validate();
        if (!double.IsFinite(currentGameSecond) || currentGameSecond < 0d)
            throw new ArgumentOutOfRangeException(nameof(currentGameSecond));

        double latestAllowed = currentGameSecond + (DurationMinutes * (double)DaggerfallCalendar.SecondsPerMinute);
        if (!double.IsFinite(latestAllowed)
            || ExpiresAtGameSecond > currentGameSecond && ExpiresAtGameSecond > latestAllowed)
            throw new ArgumentException("Temple blessing expiry exceeds its paid duration from the current world time.");
        return this;
    }
}

/// <summary>
/// The one shared active-effect implementation for all seven paid temple blessings, timed directly
/// by Rusty Worlds' <see cref="Bodies"/> clock with <see cref="SecondDose.Replaces"/>.
/// </summary>
internal static class DaggerfallTempleBlessingEffects
{
    internal const string Key = "temple-blessing";
    private const string SourceDefinition = "daggerfall.temple-blessing";

    /// <summary>
    /// Validates restored blessings against the current world time and retires any already past due.
    /// During ordinary play and elapsed time, Worlds' <see cref="Bodies"/> expires blessings at their exact second.
    /// </summary>
    internal static int ValidateAndExpireDue(DaggerfallEffects effects, DaggerfallWorldTime time)
    {
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(time);
        double now = time.AbsoluteGameSeconds;
        List<EffectInstanceId> due = [];
        foreach (DaggerfallActiveEffect effect in effects.Active.Where(effect => effect.Definition.Key == Key))
        {
            DaggerfallTempleBlessingState state = Read(effect.State).ValidateAt(now);
            if (state.ExpiresAtGameSecond <= now)
                due.Add(effect.Instance);
        }
        int expired = 0;
        foreach (EffectInstanceId instance in due)
            if (effects.Expire(instance)) expired++;
        return expired;
    }

    internal static DaggerfallEffectDefinition Definition(
        DaggerfallSocialState social,
        Func<DaggerfallCareerDefinition> career,
        long playerId)
    {
        ArgumentNullException.ThrowIfNull(social);
        ArgumentNullException.ThrowIfNull(career);
        if (playerId <= 0) throw new ArgumentOutOfRangeException(nameof(playerId));
        return new(
            Key,
            Key,
            SecondDose.Replaces,
            Apply: effect => Apply(effect, social, career, playerId),
            Resume: effect => Apply(effect, social, career, playerId),
            ShowSpellIcon: false,
            ReadStrength: static payload => Read(payload).Magnitude,
            Every: null,
            RunInitialRound: false);
    }

    internal static JsonElement Encode(DaggerfallTempleBlessingState state) =>
        JsonSerializer.SerializeToElement(state.Validate(), DaggerfallTempleBlessingJson.Default.DaggerfallTempleBlessingState);

    internal static DaggerfallTempleBlessingState Read(JsonElement state) =>
        (state.Deserialize(DaggerfallTempleBlessingJson.Default.DaggerfallTempleBlessingState)
            ?? throw new ArgumentException("Temple blessing effect has no state.")).Validate();

    private static IEnumerable<Action> Apply(
        DaggerfallActiveEffect effect,
        DaggerfallSocialState social,
        Func<DaggerfallCareerDefinition> career,
        long playerId)
    {
        DaggerfallTempleBlessingState state = Read(effect.State);
        if (effect.TargetId != playerId)
            throw new ArgumentException("Temple blessing effects target only the player.");

        MechanicsSourceIdentity identity = Identity(effect);
        if (state.Target == DaggerfallTempleBlessingTarget.LegalReputation)
        {
            social.SetRegionalReputationSource(state.Region, identity, state.Magnitude);
            return [() => social.RemoveRegionalReputationSource(state.Region, identity)];
        }

        DaggerfallStatId statId = StatFor(state.Target);
        StatsComponent stats = effect.Target.Get<StatsComponent>();
        Stat stat = stats.GetStat(StatId.Parse(statId.Value));
        StatId id = StatId.Parse(statId.Value);
        stat.SetSources(id, [.. stat.Sources.Where(source => source.Identity != identity),
            new StatSource(identity, SourceDefinitionId.Parse(SourceDefinition), 0,
                [new StatContributionDefinition(id,
                    StackingGroupId.Parse($"daggerfall.temple-blessing.{statId.Value}"),
                    MechanicsStackingPolicy.Sum, new StatContribution.Add(state.Magnitude))])]);
        RefreshMaxima(effect, career, playerId);
        return [() =>
        {
            stat.RemoveSource(identity);
            RefreshMaxima(effect, career, playerId);
        }];
    }

    private static void RefreshMaxima(DaggerfallActiveEffect effect, Func<DaggerfallCareerDefinition> career, long playerId)
    {
        if (effect.TargetId == playerId)
            DaggerfallStatModifiers.RefreshPlayerDerivedMaxima(effect.Target.Get<StatsComponent>(), career());
    }

    private static DaggerfallStatId StatFor(DaggerfallTempleBlessingTarget target) => target switch
    {
        DaggerfallTempleBlessingTarget.Speed => DaggerfallMechanicsIds.Speed,
        DaggerfallTempleBlessingTarget.Luck => DaggerfallMechanicsIds.Luck,
        DaggerfallTempleBlessingTarget.Intelligence => DaggerfallMechanicsIds.Intelligence,
        DaggerfallTempleBlessingTarget.Endurance => DaggerfallMechanicsIds.Endurance,
        DaggerfallTempleBlessingTarget.Personality => DaggerfallMechanicsIds.Personality,
        DaggerfallTempleBlessingTarget.Mercantile => new DaggerfallStatId("mercantile"),
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "This temple target is not an actor stat."),
    };

    private static EffectSourceIdentity Identity(DaggerfallActiveEffect effect) => new(
        effect.Target.Entity,
        effect.Instance,
        1,
        SourceDefinitionId.Parse(SourceDefinition));
}
