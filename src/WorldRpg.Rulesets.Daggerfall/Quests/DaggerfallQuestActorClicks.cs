using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallQuestClickResult(bool Triggered, string? Otherwise = null, int? MessageId = null);

internal sealed partial class DaggerfallQuestInstances
{
    private Func<ulong, bool>? _spendClickGold;
    private readonly HashSet<(string Instance, string Symbol)> _pendingClickRearms = [];
    internal void BindClickGold(Func<ulong, bool> spend) => _spendClickGold = spend;
    internal bool IsClickableActor(long actor) => _instances.Values.Any(instance => instance.Lifecycle == DaggerfallQuestLifecycle.Active
        && instance.Resources.Any(resource => (resource.SelectedFoe is not null || resource.SelectedPerson is not null) && !resource.IsHidden && !resource.IsNpcDestroyed && resource.Binding.ActorIds.Contains(actor)
            && !resource.DefeatedFoeIds.Contains(actor) && !resource.RemovedFoeIds.Contains(actor)));

    /// <summary>The admitted target interaction supplies durable actor identity after live-entity validation.</summary>
    internal bool ActorClicked(long actor)
    {
        bool handled = ObserveAvailableNpcClick(actor);
        bool anyClick = false;
        foreach (var instance in _instances.Values.Where(value => value.Lifecycle == DaggerfallQuestLifecycle.Active))
        {
            DaggerfallWorldsQuestDocument doc = Document(instance.SourceFile);
            var wq = WorldsQuest(instance);
            foreach (var resource in instance.Resources.Where(value => !value.IsHidden && !value.IsNpcDestroyed && value.Binding.ActorIds.Contains(actor)
                && (value.SelectedPerson is not null || value.SelectedFoe is not null)).ToArray())
            {
                SetResource(instance.InstanceId, resource with { HasPlayerClicked = true });
                anyClick = true;
                string canonical = DaggerfallQuestInstanceSave.Canonical(resource.Symbol, "clicked resource");
                if (wq is { IsOpen: true })
                {
                    bool WaitActiveOrPendingBegin(WorldsQuestWaitSpec wait) =>
                        wq.Waits.Contains(wait.Name)
                        || doc.Waits.Any(opening => opening.AtFirst && (opening.When is null || opening.When.Count == 0)
                            && wq.Waits.Contains(opening.Name) && opening.Opens is { Count: > 0 } opens && opens.Contains(wait.Name));
                    bool matchedWait = doc.Waits.Any(wait => WaitActiveOrPendingBegin(wait) && wait.AllConditions().Any(c =>
                        (c.Kind == "clicked-npc" && resource.SelectedPerson is not null && (c.Symbol == canonical || (c.Targets is { Count: > 0 } && c.Targets[0] == canonical)))
                        || (c.Kind == "clicked-foe" && resource.SelectedFoe is not null && (c.Symbol == canonical || (c.Targets is { Count: > 0 } && c.Targets[0] == canonical)))
                        || (c.Kind == "toting-item-clicked-npc" && c.Targets is { Count: >= 2 } && c.Targets[1] == resource.Symbol)));
                    handled |= matchedWait;
                    if (!matchedWait && resource.SelectedPerson is not null
                        && DaggerfallWorldsQuestBinder.FindReminder(doc, wq, canonical, this) is { MessageId: int reminderMsg })
                    {
                        Messages.Popup(instance, reminderMsg);
                        handled = true;
                    }
                }
            }
        }
        if (anyClick) _pendingEvents.Add(DaggerfallWorldsQuestEvents.ClickedNpc);
        return handled;
    }

    private DaggerfallQuestClickResult CheckActorClick(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        var resource = instance.Resources.SingleOrDefault(value => DaggerfallQuestInstanceSave.Canonical(value.Symbol, "clicked resource") == operation.Targets[0]);
        bool correctKind = operation.Kind == DaggerfallQuestTaskOperationKind.ClickedNpc ? resource?.SelectedPerson is not null : resource?.SelectedFoe is not null;
        if (!correctKind || resource is null || resource.IsHidden || resource.IsNpcDestroyed || !resource.HasPlayerClicked) return new(false);
        int? message = null;
        if (operation.MessageId is > 0 || operation.MessageAlias is not null)
        {
            if (!Messages.TryResolveMessage(instance, operation.MessageId, operation.MessageAlias, out int resolved, out var diagnostic))
                throw new ArgumentException($"Quest click at line {operation.SourceLine}: {diagnostic}");
            message = resolved;
        }
        if (operation.Step is > 0 and var gold && !(_spendClickGold ?? throw new InvalidOperationException("Quest click currency owner has not been composed."))(checked((ulong)gold)))
            return new(false, operation.Targets.Length > 1 ? operation.Targets[1] : null);
        _pendingClickRearms.Add((instance.InstanceId, resource.Symbol));
        return new(true, MessageId: message);
    }

    private void FinishTaskInteractions(DaggerfallQuestRuntimeInstance instance)
    {
        foreach (var pending in _pendingClickRearms.Where(value => value.Instance == instance.InstanceId).ToArray())
        {
            instance.Resources = instance.Resources.Select(value => value.Symbol == pending.Symbol ? value with { HasPlayerClicked = false } : value).ToArray();
            _pendingClickRearms.Remove(pending);
        }
    }
}
