using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallQuestFoeSpell(string Key, int SourceLine, long[] DeliveredActors);

internal sealed partial class DaggerfallQuestInstances
{
    private DaggerfallCasting? _casting;
    private DaggerfallEffectCatalog? _effectCatalog;
    internal void BindCasting(DaggerfallCasting casting, DaggerfallEffectCatalog effects) { _casting = casting; _effectCatalog = effects; }

    private string QuestSpell(DaggerfallQuestTaskOperation operation)
    {
        string name = operation.Targets[0];
        DaggerfallSpellDefinition? spell;
        if (operation.Targets.Length > 2 && operation.Targets[2] == "custom")
            spell = _definitions.Magic.Spells.GetValueOrDefault(name) is { IsCustom: true } custom ? custom : null;
        else
        {
            if (!_definitions.QuestSources.Tables.Spells.Lookup.TryGetValue(name, out int id))
                throw new NotSupportedException($"Unknown quest spell '{name}'.");
            spell = _definitions.Magic.Spells.Values.FirstOrDefault(value => !value.IsCustom && value.Identity == id);
        }
        if (spell is null || _casting?.CanCastQuestSpell(spell.Key) != true)
            throw new NotSupportedException($"Quest spell '{name}' has no admitted casting/effect owner.");
        return spell.Key;
    }

    private string QuestEffect(string name)
    {
        static string Normalize(string key) => new(key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var matches = _effectCatalog?.SpellDefinitions.Where(value => Normalize(value.Key) == Normalize(name)).ToArray() ?? [];
        if (matches.Length != 1) throw new NotSupportedException($"Quest effect '{name}' has no admitted effect identity.");
        return matches[0].Key;
    }

    internal void ObserveQuestCast(DaggerfallCastResult result)
    {
        if (result.Outcome != DaggerfallCastOutcome.DeliveryCompleted || result.Bundle is not { CasterId: DaggerfallActorIdentity.PlayerEntityId, Source: DaggerfallCastSource.Spell } bundle) return;
        bool Applied(DaggerfallCastEffectResult effect) => effect.Outcome is DaggerfallCastOutcome.Applied or DaggerfallCastOutcome.Refreshed or DaggerfallCastOutcome.Replaced;
        if (!bundle.Results.Any(Applied)) return;
        bool matchedAny = false;
        foreach (var instance in _instances.Values.Where(value => value.Lifecycle == DaggerfallQuestLifecycle.Active))
        {
            var wq = WorldsQuest(instance);
            if (wq is not { IsOpen: true }) continue;
            DaggerfallWorldsQuestDocument doc = Document(instance.SourceFile);
            foreach (WorldsQuestWaitSpec wait in doc.Waits)
            {
                if (!wq.Waits.Contains(wait.Name)) continue;
                int index = 0;
                foreach (WorldsQuestConditionSpec cond in wait.AllConditions())
                {
                    int currentIndex = index++;
                    if (cond.Kind is not ("cast-spell-do" or "cast-effect-do")) continue;
                    DaggerfallQuestTaskOperation operation = DaggerfallWorldsQuestOps.FromCondition(cond, currentIndex);
                    bool match;
                    try
                    {
                        match = operation.Kind switch
                        {
                            DaggerfallQuestTaskOperationKind.CastSpellDo => QuestSpell(operation) == bundle.Spell.Key,
                            DaggerfallQuestTaskOperationKind.CastEffectDo => bundle.Results.Any(effect => Applied(effect)
                                && bundle.Definitions[effect.EffectIndex].Key == QuestEffect(operation.Targets[0])),
                            _ => false,
                        };
                    }
                    catch (NotSupportedException) { continue; }
                    if (match)
                    {
                        string key = ReceiptKey(wait.Name, "cond", currentIndex);
                        instance.SetReceipt(key, instance.GetReceipt(key) with { ObservedCastSequence = bundle.Sequence });
                        matchedAny = true;
                    }
                }
            }
        }
        if (matchedAny) _pendingEvents.Add(DaggerfallWorldsQuestEvents.SpellCast);
    }

    private bool MagicAction(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation, DaggerfallQuestReceiptHolder holder)
    {
        if (operation.Kind == DaggerfallQuestTaskOperationKind.CastEffectDo) _ = QuestEffect(operation.Targets[0]);
        else _ = QuestSpell(operation);
        if (operation.Kind != DaggerfallQuestTaskOperationKind.CastSpellOnFoe) return holder.OperationState[0].ObservedCastSequence is not null;
        var resource = instance.Resources.SingleOrDefault(value => value.Symbol == operation.Targets[1] && value.SelectedFoe is not null)
            ?? throw new NotSupportedException($"Quest spell target '{operation.Targets[1]}' is not a bound Foe resource.");
        int queued = holder.OperationState[0].FoeSpellIndex ?? resource.FoeSpells.Length;
        if (holder.OperationState[0].FoeSpellIndex is null)
        {
            resource = resource with { FoeSpells = [.. resource.FoeSpells, new(QuestSpell(operation), operation.SourceLine, [])] };
            SetResource(instance.InstanceId, resource);
            holder.OperationState[0] = holder.OperationState[0] with { FoeSpellIndex = queued };
        }
        AdmitQueuedFoeSpells(instance);
        resource = instance.Resources.Single(value => value.Symbol == resource.Symbol);
        return resource.FoeSpells[queued].DeliveredActors.Length > 0
            && resource.Binding.ActorIds.Where(id => !resource.DefeatedFoeIds.Contains(id) && !resource.RemovedFoeIds.Contains(id))
                .All(resource.FoeSpells[queued].DeliveredActors.Contains);
    }

    private void AdmitQueuedFoeSpells(DaggerfallQuestRuntimeInstance instance)
    {
        foreach (var original in instance.Resources.Where(value => value.FoeSpells.Length > 0).ToArray())
        {
            var resource = original;
            for (int i = 0; i < resource.FoeSpells.Length; i++)
            {
                var queued = resource.FoeSpells[i];
                foreach (long actor in resource.Binding.ActorIds.Where(id => !queued.DeliveredActors.Contains(id)
                    && !resource.DefeatedFoeIds.Contains(id) && !resource.RemovedFoeIds.Contains(id)))
                {
                    var result = _casting?.TriggerQuestSpell(actor, queued.Key);
                    if (result?.Outcome != DaggerfallCastOutcome.DeliveryCompleted) continue;
                    queued = queued with { DeliveredActors = [.. queued.DeliveredActors, actor] };
                    var spells = resource.FoeSpells.ToArray(); spells[i] = queued;
                    resource = resource with { FoeSpells = spells };
                    SetResource(instance.InstanceId, resource);
                }
            }
        }
    }
}
