using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>The last admitted static-person interaction observed by this availability action.</summary>
internal sealed record DaggerfallQuestNpcAvailability(long ActorId, bool Accepted);

internal sealed partial class DaggerfallQuestInstances
{
    /// <summary>Quest absence overlays the registry's own schedule and removal state.</summary>
    internal bool IsNpcUnavailable(long id) => AnyActiveNpcResource(id, resource => resource.IsHidden || resource.IsNpcDestroyed);

    private void NpcCommand(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation, string stepName, int index)
    {
        var resource = instance.Resources.SingleOrDefault(value => value.Symbol == operation.Targets[0] && value.SelectedPerson is not null)
            ?? throw new ArgumentException($"Quest NPC action at line {operation.SourceLine} requires Person '{operation.Targets[0]}'.");
        switch (operation.Kind)
        {
            case DaggerfallQuestTaskOperationKind.HideNpc:
                SetResource(instance.InstanceId, resource with { IsHidden = true });
                break;
            case DaggerfallQuestTaskOperationKind.RestoreNpc:
                SetResource(instance.InstanceId, resource with { IsHidden = false });
                break;
            case DaggerfallQuestTaskOperationKind.DestroyNpc:
                SetResource(instance.InstanceId, resource with { IsNpcDestroyed = true, HasPlayerClicked = false });
                DropPlacements(instance, value => value.ResourceSymbol == resource.Symbol);
                foreach (long id in resource.Binding.ActorIds)
                    if (_placementNpcs is not null && _placementNpcs.TryGet(id, out var npc)
                        && npc.Kind == DaggerfallNpcKind.Questor
                        && npc.StableKey == instance.InstanceId + "/" + resource.Symbol)
                        _placementNpcs.SetPresence(id, DaggerfallNpcPresence.Removed);
                _pendingEvents.Add(DaggerfallWorldsQuestEvents.ActorDied);
                break;
            case DaggerfallQuestTaskOperationKind.CreateNpc:
                if (resource.IsNpcDestroyed || resource.SelectedPerson!.Individual || resource.SelectedPerson.QuestorId is not null
                    || resource.SelectedPerson.CastId is not null || resource.SelectedPerson.OfficeActorId is not null) return;
                if (resource.SelectedPerson.Home is null)
                    throw new NotSupportedException($"Person '{resource.Symbol}' has no allocated home for create npc.");
                RequestPlacement(instance.InstanceId, $"task:{stepName}:{index}", resource.Symbol, resource.Symbol + ".home", reapply: true);
                break;
        }
    }

    private int AvailableNpcFaction(DaggerfallQuestTaskOperation operation)
    {
        int faction = _definitions.QuestSources.Tables.ActorItemTables.Factions.Resolve(operation.Targets[0]).P3;
        if (!_definitions.Factions.Factions.TryGetValue(faction, out var definition) || definition.Type != 4)
            throw new ArgumentException($"Quest availability at line {operation.SourceLine} requires an individual NPC.");
        return faction;
    }

    private bool ObserveAvailableNpcClick(long actor)
    {
        if (_placementNpcs?.IsStatic(actor) != true) return false;
        bool handled = false;
        int faction = _placementNpcs.Require(actor).Appearance.FactionId;
        foreach (var instance in _instances.Values.Where(value => value.Lifecycle == DaggerfallQuestLifecycle.Active))
        {
            DaggerfallWorldsQuestDocument doc = Document(instance.SourceFile);
            foreach (WorldsQuestWaitSpec wait in doc.Waits)
            {
                int index = 0;
                foreach (WorldsQuestConditionSpec cond in wait.AllConditions())
                {
                    int currentIndex = index++;
                    if (cond.Kind != "npc-available") continue;
                    DaggerfallQuestTaskOperation op = DaggerfallWorldsQuestOps.FromCondition(cond, currentIndex);
                    handled |= AvailableNpcFaction(op) == faction;
                    string key = ReceiptKey(wait.Name, "cond", currentIndex);
                    var prior = instance.GetReceipt(key);
                    if (prior.NpcAvailability?.ActorId != actor)
                        instance.SetReceipt(key, prior with { NpcAvailability = new(actor, false) });
                }
            }
        }
        return handled;
    }

    private bool NpcAvailable(DaggerfallQuestTaskOperation operation, DaggerfallQuestReceiptHolder holder)
    {
        int faction = AvailableNpcFaction(operation);
        var prior = holder.OperationState[0];
        if (prior.NpcAvailability is not { Accepted: false } click || _placementNpcs is null
            || !_placementNpcs.IsGameplayActive(click.ActorId) || _placementNpcs.Require(click.ActorId).Appearance.FactionId != faction) return false;
        if (_instances.Values.Any(value => value.Lifecycle == DaggerfallQuestLifecycle.Active
            && value.Resources.Any(resource => resource.SelectedPerson?.FactionId == faction))) return false;
        holder.OperationState[0] = prior with { NpcAvailability = click with { Accepted = true } };
        return true;
    }
}
