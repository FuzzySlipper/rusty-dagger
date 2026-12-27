using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Restored mechanics plus the newly issued removal handles for captured ordinary modifiers.</summary>
internal sealed class DaggerfallRestoredStats(
    StatsComponent component,
    IReadOnlyDictionary<string, IReadOnlyList<StatModifierHandle>> modifierHandles)
{
    internal StatsComponent Component { get; } = component;
    internal IReadOnlyDictionary<string, IReadOnlyList<StatModifierHandle>> ModifierHandles { get; } = modifierHandles;
}

/// <summary>Current-state save boundary for Daggerfall mechanics.</summary>
internal static class DaggerfallStatsSaveBoundary
{
    internal static DaggerfallStatsSave Capture(StatsComponent component, EntityId actor)
    {
        ArgumentNullException.ThrowIfNull(component);
        StatsComponentSnapshot snapshot = StatsComponentCapture.Capture(component);
        List<DaggerfallStatSourceSave> sources = [];
        foreach (StatCapture captured in snapshot.Stats)
        {
            Stat stat = component.GetStat(StatId.Parse(captured.Id));
            foreach (StatSource source in stat.Sources)
            {
                sources.Add(new DaggerfallStatSourceSave(
                    captured.Id,
                    source.Contributions.FirstOrDefault()?.Stat.Value
                        ?? throw new InvalidOperationException($"Daggerfall stat '{captured.Id}' has a source without contributions."),
                    CaptureIdentity(source.Identity, actor, captured.Id),
                    source.Definition.Value,
                    source.Priority,
                    [.. source.Contributions.Select(CaptureContribution)]));
            }
        }

        return new(snapshot, [.. sources]);
    }

    /// <summary>
    /// Whether a capture made now would hold what <paramref name="saved"/> does. A save asks it of every person in reach, so
    /// plain stats are compared where they are; only an actor with sources or shared stats is captured for it.
    /// </summary>
    internal static bool Unchanged(StatsComponent live, EntityId actor, DaggerfallStatsSave saved)
    {
        StatsComponentSnapshot snapshot = saved.Snapshot;
        if (saved.Sources.Length > 0 || snapshot.StatAliases.Count > 0 || snapshot.TrackAliases.Count > 0) return Same(Capture(live, actor), saved);
        if (live.Stats.Count != snapshot.Stats.Count || live.Tracks.Count != snapshot.Tracks.Count) return false;
        foreach (StatCapture was in snapshot.Stats)
        {
            if (!live.TryGetStat(StatId.Parse(was.Id), out Stat? stat) || stat.Sources.Count > 0
                || stat.BaseValue != was.BaseValue || stat.Minimum != was.Minimum || stat.Maximum != was.Maximum || stat.Quantum != was.Quantum
                || stat.Rounding != was.Rounding || stat.IntegerRounding != was.IntegerRounding || !stat.Modifiers.SequenceEqual(was.Modifiers)) return false;
        }
        foreach (TrackCapture was in snapshot.Tracks)
        {
            if (!live.TryGetTrack(TrackId.Parse(was.Id), out Track? track) || !live.TryGetStat(StatId.Parse(was.MaximumId), out Stat? maximum)
                || !ReferenceEquals(track.Maximum, maximum) || track.Value != was.Current || track.Minimum != was.Minimum
                || track.MaximumChangePolicy != was.MaximumChangePolicy || track.Quantum != was.Quantum
                || track.Rounding != was.Rounding || track.IntegerRounding != was.IntegerRounding) return false;
        }
        return true;
    }

    private static bool Same(DaggerfallStatsSave left, DaggerfallStatsSave right)
    {
        return Lists(left.Snapshot.Stats, right.Snapshot.Stats, static (one, other) => Lists(one.Modifiers, other.Modifiers, Equal) && one with { Modifiers = other.Modifiers } == other)
            && Lists(left.Snapshot.Tracks, right.Snapshot.Tracks, Equal)
            && Lists(left.Snapshot.StatAliases, right.Snapshot.StatAliases, Equal)
            && Lists(left.Snapshot.TrackAliases, right.Snapshot.TrackAliases, Equal)
            && Lists(left.Sources, right.Sources, static (one, other) => Lists(one.Contributions, other.Contributions, Equal) && one with { Contributions = other.Contributions } == other);

        static bool Equal<T>(T one, T other) => EqualityComparer<T>.Default.Equals(one, other);
        static bool Lists<T>(IReadOnlyList<T> one, IReadOnlyList<T> other, Func<T, T, bool> same)
        {
            if (one.Count != other.Count) return false;
            for (int index = 0; index < one.Count; index++) if (!same(one[index], other[index])) return false;
            return true;
        }
    }

    /// <summary>Ends detached effect-owned inputs when their canonical item source changes owner.</summary>
    internal static DaggerfallStatsSave WithoutEffects(DaggerfallStatsSave saved, IReadOnlySet<string> instances)
    {
        if (instances.Count == 0) return saved;
        var sources = saved.Sources.Where(source => source.Identity.Kind != DaggerfallStatSourceIdentityKind.Effect
            || !instances.Contains(source.Identity.InstanceId)).ToArray();
        return saved with
        {
            Sources = sources,
            Snapshot = saved.Snapshot with
            {
                Stats = saved.Snapshot.Stats.Select(stat => stat.Id == DaggerfallMechanicsIds.Strength.Value
                    ? stat with { Maximum = DaggerfallMolagBalEffects.SavedStrengthMaximum(sources) } : stat).ToArray()
            }
        };
    }

    internal static DaggerfallRestoredStats Restore(DaggerfallStatsSave saved, EntityId actor)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(saved.Snapshot);
        ArgumentNullException.ThrowIfNull(saved.Sources);
        Dictionary<string, DaggerfallStatSourceSave[]> sources = saved.Sources
            .GroupBy(source => source.StatId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        Dictionary<string, IReadOnlyList<StatModifierHandle>> handles = new(StringComparer.Ordinal);
        StatsComponent rebuilt = StatsComponentCapture.Rebuild(saved.Snapshot, (captured, stat, restoredHandles) =>
        {
            double maximum = captured.Id == DaggerfallMechanicsIds.Strength.Value
                ? DaggerfallMolagBalEffects.SavedStrengthMaximum(saved.Sources) : DaggerfallFormulaPolicy.MaxStatValue();
            if (DaggerfallMechanicsIds.Attributes.Any(attribute => attribute.Value == captured.Id)
                && (stat.Minimum != 0 || stat.Maximum != maximum))
                throw new ArgumentException($"Saved attribute '{captured.Id}' must use the canonical live bounds and admitted artifact bonuses 0..{maximum}.", nameof(saved));
            handles.Add(captured.Id, restoredHandles);
            if (!sources.TryGetValue(captured.Id, out DaggerfallStatSourceSave[]? statSources)) return;
            string sourceStatId = statSources[0].SourceStatId;
            if (statSources.Any(source => !string.Equals(source.SourceStatId, sourceStatId, StringComparison.Ordinal)))
                throw new ArgumentException($"Daggerfall save carries incompatible source targets for stat '{captured.Id}'.", nameof(saved));
            stat.SetSources(
                StatId.Parse(sourceStatId),
                statSources.Select(source => RestoreSource(source, actor)));
        });

        foreach (string statId in sources.Keys)
        {
            if (!handles.ContainsKey(statId))
                throw new ArgumentException($"Daggerfall save carries an authored source for unknown stat '{statId}'.", nameof(saved));
        }
        return new DaggerfallRestoredStats(rebuilt, handles);
    }

    private static DaggerfallStatSourceIdentitySave CaptureIdentity(MechanicsSourceIdentity identity, EntityId actor, string statId) => identity switch
    {
        IntrinsicSourceIdentity intrinsic when intrinsic.Entity == actor => new(DaggerfallStatSourceIdentityKind.Intrinsic, intrinsic.Instance.Value),
        EffectSourceIdentity effect when effect.Entity == actor => new(DaggerfallStatSourceIdentityKind.Effect, effect.Effect.Value, effect.Source.Value, effect.Stack),
        _ => throw new InvalidOperationException($"Daggerfall stat '{statId}' has a source that is not owned by this actor and cannot be rebound safely."),
    };

    private static DaggerfallStatContributionSave CaptureContribution(StatContributionDefinition value) =>
        value.Contribution switch
        {
            StatContribution.Add add => new(value.Stat.Value, value.Group.Value, value.Stacking, add.Kind, add.Amount),
            StatContribution.Multiply multiply => new(value.Stat.Value, value.Group.Value, value.Stacking, multiply.Kind, multiply.Factor),
            StatContribution.Minimum minimum => new(value.Stat.Value, value.Group.Value, value.Stacking, minimum.Kind, minimum.Value),
            StatContribution.Maximum maximum => new(value.Stat.Value, value.Group.Value, value.Stacking, maximum.Kind, maximum.Value),
            _ => throw new InvalidOperationException($"Daggerfall cannot save unknown stat contribution '{value.Contribution.GetType().Name}'."),
        };

    private static StatSource RestoreSource(DaggerfallStatSourceSave saved, EntityId actor)
    {
        if (string.IsNullOrWhiteSpace(saved.StatId)
            || string.IsNullOrWhiteSpace(saved.SourceStatId)
            || saved.Identity is null
            || string.IsNullOrWhiteSpace(saved.DefinitionId)
            || saved.Contributions is null
            || saved.Contributions.Length == 0)
        {
            throw new ArgumentException("Daggerfall authored stat sources must be complete.", nameof(saved));
        }

        return new StatSource(
            RestoreIdentity(saved.Identity, actor),
            SourceDefinitionId.Parse(saved.DefinitionId),
            saved.Priority,
            saved.Contributions.Select(RestoreContribution));
    }

    private static MechanicsSourceIdentity RestoreIdentity(DaggerfallStatSourceIdentitySave saved, EntityId actor)
    {
        if (string.IsNullOrWhiteSpace(saved.InstanceId))
            throw new ArgumentException("Daggerfall authored stat source identity must include an instance.", nameof(saved));
        return saved.Kind switch
        {
            DaggerfallStatSourceIdentityKind.Intrinsic when saved.SourceId is null && saved.Stack is null =>
                new IntrinsicSourceIdentity(actor, SourceInstanceId.Parse(saved.InstanceId)),
            DaggerfallStatSourceIdentityKind.Effect when !string.IsNullOrWhiteSpace(saved.SourceId) && saved.Stack is ushort stack =>
                new EffectSourceIdentity(actor, EffectInstanceId.Parse(saved.InstanceId), stack, SourceDefinitionId.Parse(saved.SourceId)),
            _ => throw new ArgumentException("Daggerfall authored stat source identity is invalid.", nameof(saved)),
        };
    }

    private static StatContributionDefinition RestoreContribution(DaggerfallStatContributionSave saved)
    {
        if (string.IsNullOrWhiteSpace(saved.StatId) || string.IsNullOrWhiteSpace(saved.StackingGroupId) || !double.IsFinite(saved.Value))
            throw new ArgumentException("Daggerfall authored stat contributions must be complete and finite.", nameof(saved));
        StatContribution contribution = saved.Kind switch
        {
            StatModifierKind.Add => new StatContribution.Add(saved.Value),
            StatModifierKind.Multiply => new StatContribution.Multiply(saved.Value),
            StatModifierKind.Minimum => new StatContribution.Minimum(saved.Value),
            StatModifierKind.Maximum => new StatContribution.Maximum(saved.Value),
            _ => throw new ArgumentOutOfRangeException(nameof(saved), saved.Kind, "Daggerfall authored stat contribution kind is invalid."),
        };
        return new StatContributionDefinition(
            StatId.Parse(saved.StatId),
            StackingGroupId.Parse(saved.StackingGroupId),
            saved.Stacking,
            contribution);
    }
}
