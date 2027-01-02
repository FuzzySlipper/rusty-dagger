using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallQuestItemTransfer(string Item, string Recipient, DaggerfallCreatedItem? Prototype, long[] Recipients)
{
    internal DaggerfallQuestItemTransfer Copy() => this with { Recipients = [.. Recipients] };
}

internal sealed partial class DaggerfallQuestInstances
{
    private Func<ulong, bool, bool>? _payQuestMoney;
    private Func<DaggerfallQuestRuntimeInstance, string, string, string, DaggerfallQuestItemTransfer?, DaggerfallQuestItemTransfer?>? _giveQuestItem;
    internal void BindItemInteractions(Func<ulong, bool, bool> pay, Func<DaggerfallQuestRuntimeInstance, string, string, string, DaggerfallQuestItemTransfer?, DaggerfallQuestItemTransfer?> give)
    { _payQuestMoney = pay; _giveQuestItem = give; }

    internal bool ItemClicked(DaggerfallItemInstanceMetadata metadata)
    {
        if (metadata.QuestId is not { } quest || metadata.QuestItemSymbol is not { } symbol || !_instances.TryGetValue(quest, out var instance)
            || instance.Lifecycle != DaggerfallQuestLifecycle.Active) return false;
        var item = instance.Resources.SingleOrDefault(resource => resource.Symbol == symbol && resource.SelectedItem is not null);
        if (item is null) return false;
        SetResource(quest, item with { HasPlayerClicked = true });
        _pendingEvents.Add(DaggerfallWorldsQuestEvents.ClickedItem);
        return true;
    }

    internal DaggerfallInventoryUseResult? UseItem(DaggerfallItemInstanceMetadata metadata)
    {
        if (metadata.Owner != DaggerfallItemOwner.Player || metadata.QuestId is not { } quest || metadata.QuestItemSymbol is not { } symbol
            || !_instances.TryGetValue(quest, out var instance) || instance.Lifecycle != DaggerfallQuestLifecycle.Active) return null;
        var item = instance.Resources.SingleOrDefault(resource => resource.Symbol == symbol && resource.SelectedItem is not null);
        if (item is null) return null;
        DaggerfallWorldsQuestDocument doc = Document(instance.SourceFile);
        var wq = WorldsQuest(instance);
        bool watched = wq is { IsOpen: true } && doc.Waits.Any(wait =>
            wq.Waits.Contains(wait.Name) && wait.AllConditions().Any(c => c.Kind == "item-used"
                && (c.Symbol == symbol || (c.Targets is { Count: > 0 } && c.Targets[0] == symbol))));
        if (watched)
        {
            SetResource(quest, item with { UseClicked = true });
            _pendingEvents.Add(DaggerfallWorldsQuestEvents.UsedItem);
        }
        if (ItemUsedMessage(instance, symbol) is not { } message) return watched ? new(true, "Quest item used.") : null;
        if (!Messages.Deliveries.Any(delivery => delivery.InstanceId == quest && delivery.MessageId == message && delivery.Delivery == DaggerfallQuestMessageDelivery.Letter))
            Messages.Letter(instance, message);
        return new(true, "Quest letter read.");
    }

    private bool CheckItemClick(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        var item = instance.Resources.SingleOrDefault(resource => resource.Symbol == operation.Targets[0] && resource.SelectedItem is not null);
        if (item is null) return false;
        if (operation.Kind == DaggerfallQuestTaskOperationKind.TotingItem)
        {
            var npc = instance.Resources.SingleOrDefault(resource => resource.Symbol == operation.Targets[1] && resource.SelectedPerson is not null);
            return npc is not null && npc.HasPlayerClicked && !npc.IsHidden && !npc.IsNpcDestroyed && Items.Have(instance, item.Symbol);
        }
        return item.HasPlayerClicked;
    }

    private void CommitItemClick(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        var item = instance.Resources.SingleOrDefault(resource => resource.Symbol == operation.Targets[0] && resource.SelectedItem is not null);
        if (item is null) return;
        int? message = ResolveInteractionMessage(instance, operation);
        if (operation.Kind == DaggerfallQuestTaskOperationKind.TotingItem)
        {
            var npc = instance.Resources.SingleOrDefault(resource => resource.Symbol == operation.Targets[1] && resource.SelectedPerson is not null);
            if (npc is not null)
            {
                _ = Items.Take(instance, item.Symbol);
                _pendingClickRearms.Add((instance.InstanceId, npc.Symbol));
            }
        }
        if (message is { } id) Messages.Popup(instance, id);
    }

    private bool CheckItemUsed(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        var item = instance.Resources.SingleOrDefault(resource => resource.Symbol == operation.Targets[0] && resource.SelectedItem is not null);
        return item?.UseClicked == true;
    }

    private void CommitItemUsed(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        if (ResolveInteractionMessage(instance, operation) is { } message) Messages.Popup(instance, message);
    }

    private string? PayMoney(DaggerfallQuestTaskOperation operation)
    {
        ulong amount = checked((ulong)operation.Step!.Value);
        if (amount == 0) return null;
        bool paid = (_payQuestMoney ?? throw new InvalidOperationException("No quest payment owner is composed."))(amount, operation.Targets[2] == "gold");
        return operation.Targets[paid ? 0 : 1];
    }

    private bool GiveItem(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation, DaggerfallQuestReceiptHolder holder, int ordinal)
    {
        string key = holder.Symbol + "/" + ordinal;
        var transfer = (_giveQuestItem ?? throw new InvalidOperationException("No quest item transfer owner is composed."))
            (instance, operation.Targets[0], operation.Targets[1], key, holder.OperationState[0].ItemTransfer);
        if (transfer is null) return false;
        holder.OperationState[0] = holder.OperationState[0] with { ItemTransfer = transfer };
        return true;
    }

    private void AdmitQueuedFoeItems(DaggerfallQuestRuntimeInstance instance)
    {
        foreach (string key in instance.Receipts.Keys.ToArray())
        {
            var receipt = instance.Receipts[key];
            if (receipt.ItemTransfer is { Prototype: not null } queued)
            {
                var updated = (_giveQuestItem ?? throw new InvalidOperationException("No quest item transfer owner is composed."))
                    (instance, queued.Item, queued.Recipient, key, queued);
                if (updated is not null) instance.SetReceipt(key, receipt with { ItemTransfer = updated });
            }
        }
    }

    private int? ResolveInteractionMessage(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        if (operation.MessageId is null or 0 && operation.MessageAlias is null) return null;
        if (!Messages.TryResolveMessage(instance, operation.MessageId, operation.MessageAlias, out int message, out var diagnostic)) throw new NotSupportedException(diagnostic);
        return message;
    }
}
