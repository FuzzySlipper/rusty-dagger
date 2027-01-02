using System.Text.Json;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <param name="FoeCurseChance">The percent chance a hit from the foes of a quest that names a curse for them lays it (<see cref="DaggerfallQuestFoeCurses"/>).</param>
internal sealed record DaggerfallQuestSpawningTuning(float MinimumFoeDistance, float MaximumFoeDistance,
    float MinimumWildernessDistance, float MaximumWildernessDistance, int MaximumActiveGuards,
    float GuardWitnessDistance, float GuardWitnessAngleDegrees, float GuardConversionAngleDegrees, int GuardConversionChance,
    int FoeCurseChance)
{
    internal DaggerfallQuestSpawningTuning Validate() => float.IsFinite(MinimumFoeDistance) && MinimumFoeDistance > 0
        && float.IsFinite(MaximumFoeDistance) && MaximumFoeDistance >= MinimumFoeDistance
        && float.IsFinite(MinimumWildernessDistance) && MinimumWildernessDistance > 0
        && float.IsFinite(MaximumWildernessDistance) && MaximumWildernessDistance >= MinimumWildernessDistance
        && MaximumActiveGuards >= 0 && float.IsFinite(GuardWitnessDistance) && GuardWitnessDistance > 0
        && float.IsFinite(GuardWitnessAngleDegrees) && GuardWitnessAngleDegrees is >= 0 and <= 180
        && float.IsFinite(GuardConversionAngleDegrees) && GuardConversionAngleDegrees is >= 0 and <= 180
        && GuardConversionChance is >= 0 and <= 100 && FoeCurseChance is >= 0 and <= 100
            ? this : throw new ArgumentException("Quest spawn tuning has invalid ranges, angles, count, or chance.");

    internal static DaggerfallQuestSpawningTuning Read(JsonElement section) => new DaggerfallQuestSpawningTuning(
        section.GetProperty("minimumFoeDistance").GetSingle(),
        section.GetProperty("maximumFoeDistance").GetSingle(),
        section.GetProperty("minimumWildernessDistance").GetSingle(),
        section.GetProperty("maximumWildernessDistance").GetSingle(),
        section.GetProperty("maximumActiveGuards").GetInt32(),
        section.GetProperty("guardWitnessDistance").GetSingle(),
        section.GetProperty("guardWitnessAngleDegrees").GetSingle(),
        section.GetProperty("guardConversionAngleDegrees").GetSingle(),
        section.GetProperty("guardConversionChance").GetInt32(),
        section.GetProperty("foeCurseChance").GetInt32()).Validate();
}

internal sealed record DaggerfallQuestFoeSpawn(int IntervalSeconds, int? MaximumGroups, int Chance, bool Send);
internal sealed record DaggerfallQuestFoeSpawnState(long? LastAttemptSeconds, int Attempts, int CompletedGroups,
    int PendingRemaining, DaggerfallWorldProfileKey? PendingProfile, bool MessageSent);

internal sealed partial class DaggerfallQuestInstances
{
    private Func<string, DaggerfallQuestFoeSelection, bool, long?>? _spawnQuestFoe;
    internal void BindFoeSpawning(Func<string, DaggerfallQuestFoeSelection, bool, long?> spawn) => _spawnQuestFoe = spawn;

    private void SpawnFoes(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation,
        DaggerfallQuestReceiptHolder holder, int ordinal, DaggerfallCalendar calendar)
    {
        var specification = operation.FoeSpawn!;
        var resource = FoeResource(instance, operation);
        long now = calendar.ToAbsoluteSeconds();
        string key = instance.InstanceId + "/" + holder.Symbol + "/" + ordinal;
        var retained = holder.OperationState[0].FoeSpawn;
        var state = retained is { LastAttemptSeconds: not null } ? retained : new(now - _random.DrawKeyed(new(0, "daggerfall.quest.spawn",
            key + "/initial-delay", 0, Math.Max(0, specification.IntervalSeconds - 1))).Value, 0, 0, 0, null, retained?.MessageSent ?? false);
        var location = (_worldRead ?? throw new InvalidOperationException("Quest spawning requires the current admitted location."))();
        if (state.PendingProfile is { } prior && prior != location.Profile.ProfileKey)
            state = state with { PendingRemaining = 0, PendingProfile = null };
        if (specification.MaximumGroups is { } maximum && state.CompletedGroups >= maximum)
        { holder.OperationState[0] = holder.OperationState[0] with { FoeSpawn = state }; return; }
        if (state.PendingRemaining == 0 && now >= state.LastAttemptSeconds + specification.IntervalSeconds)
        {
            state = state with { LastAttemptSeconds = now, Attempts = checked(state.Attempts + 1) };
            int roll = checked((int)_random.DrawKeyed(new(0, "daggerfall.quest.spawn", key + "/chance/" + state.Attempts, 1, 100)).Value);
            if (roll <= specification.Chance && !resource.IsHidden)
                state = state with { PendingRemaining = resource.SelectedFoe!.Count, PendingProfile = location.Profile.ProfileKey };
        }
        holder.OperationState[0] = holder.OperationState[0] with { FoeSpawn = state };
        if (state.PendingRemaining == 0 || resource.IsHidden || specification.Send && location.ExteriorLocation is null) return;
        if (!state.MessageSent && operation.MessageId is { } message
            && !Messages.TryResolveMessage(instance, message, null, out _, out var diagnostic))
            throw new ArgumentException($"Quest spawn at line {operation.SourceLine}: {diagnostic}");
        long? actor = (_spawnQuestFoe ?? throw new InvalidOperationException("No canonical quest foe admission owner is composed."))(
            key + "/" + state.Attempts + "/" + (resource.SelectedFoe!.Count - state.PendingRemaining), resource.SelectedFoe, specification.Send);
        if (actor is not { } id) return;
        SetResource(instance.InstanceId, resource with { Binding = DaggerfallQuestResourceBinding.Actors([.. resource.Binding.ActorIds, id]) });
        int remaining = state.PendingRemaining - 1;
        bool notify = !state.MessageSent && operation.MessageId is not null;
        state = state with { PendingRemaining = remaining, PendingProfile = remaining == 0 ? null : state.PendingProfile,
            CompletedGroups = state.CompletedGroups + (remaining == 0 ? 1 : 0), MessageSent = state.MessageSent || notify };
        holder.OperationState[0] = holder.OperationState[0] with { FoeSpawn = state };
        if (notify) Messages.Popup(instance, operation.MessageId!.Value);
    }
}
