using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using KitUniqueInventoryItem = WorldRpg.Kit.Inventory.UniqueInventoryItem;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Named deferred use owners; the inventory does not pretend their effects succeeded.</summary>
internal enum DaggerfallInventoryUseReceiver { BookReading, PotionConsumption, UsedEnchantment }

/// <summary>What a map's use revealed: the location's name, or why it revealed nothing.</summary>
internal readonly record struct DaggerfallMapReveal(string? Revealed, string? Refusal);

internal sealed record DaggerfallInventoryUseResult(bool Applied, string Message, DaggerfallInventoryUseReceiver? DeferredTo = null,
    DaggerfallReadableBook? OpenedBook = null);

/// <summary>
/// Daggerfall item-use policy over the existing Engine inventory. A map's reveal is Travel's, handed in;
/// book, potion, and enchantment payloads delegate to their named session owners.
/// </summary>
internal sealed class DaggerfallInventoryUseService(
    MechanicsInventoryCoordinator inventory,
    DaggerfallDefinitions definitions,
    DaggerfallItemInstances instances,
    DaggerfallUniqueItemAllocator uniqueItems,
    Func<string, DaggerfallMapReveal> revealMap,
    DaggerfallItemConditionService? condition = null,
    DaggerfallBookNotebook? notebook = null,
    Func<int, bool>? useDrug = null,
    Func<bool>? useOghma = null,
    Func<KitUniqueInventoryItem, DaggerfallInventoryUseResult>? useSanguineRose = null,
    Func<KitUniqueInventoryItem, DaggerfallInventoryUseResult>? useSkullCorruption = null,
    Func<KitUniqueInventoryItem, DaggerfallInventoryUseResult>? useItemSpell = null,
    Func<KitUniqueInventoryItem, DaggerfallInventoryUseResult>? useAzurasStar = null,
    Func<int, DaggerfallInventoryUseResult>? usePotion = null,
    Func<DaggerfallItemInstanceMetadata, DaggerfallInventoryUseResult?>? useQuestItem = null,
    Func<DaggerfallItemInstanceMetadata, bool>? isAzurasStar = null,
    Func<DaggerfallMagicEnchantmentDefinition, bool>? castsOnUse = null,
    DaggerfallCarriedLight? carriedLight = null)
{
    private const int FirstDrugTemplate = 78;
    private const int LastDrugTemplate = 81;
    private const int MapTemplate = 287;
    private const int OilTemplate = 252;

    internal DaggerfallInventoryUseResult Use(string key, ulong expectedWorldRevision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        InventoryView current = inventory.Read();
        if (current.StoreRevision != expectedWorldRevision)
            return new(false, "Inventory changed. Choose the item again.");

        if (key.StartsWith("unique:", StringComparison.Ordinal)
            && ulong.TryParse(key.AsSpan("unique:".Length), out ulong entity))
            return UseUnique(current, entity);
        if (key.StartsWith("stack:", StringComparison.Ordinal))
            return UseStack(current, InventoryStackId.Parse(key["stack:".Length..]));
        return new(false, "That item is no longer in your inventory.");
    }

    /// <summary>
    /// Whether the item has a use at all, by the same routes <see cref="Use"/> takes: a usable
    /// enchantment, a book, a potion, a drug, a map, a light, lamp oil, or a quest item whose quest observes
    /// its use. A use that can still be refused by the moment (a full lantern, a discovered region)
    /// is still a use; its refusal is the result's to state.
    /// </summary>
    internal bool CanUse(string itemId, DaggerfallItemInstanceMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.QuestId is not null && useQuestItem is not null) return true;
        if (DaggerfallLightSources.Contains(Template(itemId))) return true;
        if (metadata.HasEnchantment)
        {
            if (isAzurasStar?.Invoke(metadata) == true) return true;
            if (definitions.Magic.TryEnchantments(metadata, out var payloads) && payloads.Any(effect => effect.Type == 26 && effect.Param is 4 or 8
                || castsOnUse?.Invoke(effect) == true)) return true;
            return metadata.Enchantment is { } enchantment && definitions.Magic.MagicItems.TryGetValue(enchantment, out DaggerfallMagicItemDefinition? magic)
                && magic.Enchantments.Any(effect => effect.ParamMeaning == "artifact-effect" && effect.Param == 5);
        }
        if (metadata.BookId is not null) return true;
        int? template = Template(itemId);
        if (metadata.PotionRecipeKey is not null) return template == 83;
        return template is (>= FirstDrugTemplate and <= LastDrugTemplate) or MapTemplate or OilTemplate;
    }

    private DaggerfallInventoryUseResult UseStack(InventoryView current, InventoryStackId stack)
    {
        InventoryStack? entry = current.Stacks.Where(candidate => candidate.Id == stack)
            .Select(candidate => (InventoryStack?)candidate).SingleOrDefault();
        if (entry is not InventoryStack found) return new(false, "That item is no longer in your inventory.");
        DaggerfallItemInstanceMetadata metadata = instances.RequireStack(DaggerfallItemOwner.Player, stack);
        if (Template(found.Definition.Value) == OilTemplate)
            return ObserveQuestUse(metadata, RefuelLantern(current, stack, metadata));
        return ObserveQuestUse(metadata, Route(found.Definition.Value, metadata, () =>
        {
            InventoryMutationReceipt receipt = inventory.Consume(new InventoryConsume(stack, 1));
            if (receipt.AfterQuantity == 0) instances.RemoveStack(DaggerfallItemOwner.Player, stack);
        }, $"stack:{stack.Value}"));
    }

    private DaggerfallInventoryUseResult UseUnique(InventoryView current, ulong entity)
    {
        Rusty.Engine.Mechanics.UniqueInventoryItem? entry = current.UniqueItems.Where(candidate => candidate.Entity.Value == entity)
            .Select(candidate => (Rusty.Engine.Mechanics.UniqueInventoryItem?)candidate).SingleOrDefault();
        if (entry is not { } found) return new(false, "That item is no longer in your inventory.");
        DurableIdentityReference identity = inventory.GetDurableItemId(found.Entity);
        DaggerfallItemInstanceMetadata metadata = instances.RequireUnique(identity.Value);
        return ObserveQuestUse(metadata, Route(found.Definition.Value, metadata, () =>
        {
            _ = inventory.Destroy(new KitUniqueInventoryItem(found.Entity.Value, new InventoryItemId(found.Definition.Value)));
            inventory.Entities.Destroy(identity);
            instances.RemoveUnique(identity.Value);
            uniqueItems.Remove(identity);
        }, $"unique:{identity.Value}", new KitUniqueInventoryItem(found.Entity.Value, new InventoryItemId(found.Definition.Value))));
    }

    private DaggerfallInventoryUseResult ObserveQuestUse(DaggerfallItemInstanceMetadata metadata, DaggerfallInventoryUseResult result)
    {
        // Observe the real selected item after its ordinary effect and consumption. Retain the
        // captured identity even when use consumed the last dose and removed its metadata.
        var quest = useQuestItem?.Invoke(metadata);
        return result.Applied || quest is null ? result : quest;
    }

    private DaggerfallInventoryUseResult Route(string itemId, DaggerfallItemInstanceMetadata metadata, Action consume, string useKey, KitUniqueInventoryItem? unique = null)
    {
        if (metadata.HasEnchantment)
        {
            if (isAzurasStar?.Invoke(metadata) == true)
            {
                if (metadata.CurrentCondition <= 0) return new(false, "Azura's Star is broken.");
                if (unique is not { } star) return new(false, "Azura's Star requires a unique item source.");
                return useAzurasStar?.Invoke(star) ?? new(false, "Azura's Star soul release is unavailable.");
            }
            if (definitions.Magic.TryEnchantments(metadata, out var payloads)
                && payloads.Any(effect => effect.Type == 26 && effect.Param == 4))
            {
                if (metadata.CurrentCondition <= 0) return new(false, "The Sanguine Rose is broken.");
                if (unique is not { } source) return new(false, "Sanguine Rose requires a unique item source.");
                return useSanguineRose?.Invoke(source) ?? new(false, "Sanguine Rose summoning is unavailable.");
            }
            if (definitions.Magic.TryEnchantments(metadata, out var skullPayloads)
                && skullPayloads.Any(effect => effect.Type == 26 && effect.Param == 8))
            {
                if (metadata.CurrentCondition <= 0) return new(false, "The Skull of Corruption is broken.");
                if (unique is not { } source) return new(false, "Skull of Corruption requires a unique item source.");
                return useSkullCorruption?.Invoke(source) ?? new(false, "Skull of Corruption copying is unavailable.");
            }
            if (metadata.Enchantment is { } enchantment && definitions.Magic.MagicItems.TryGetValue(enchantment, out DaggerfallMagicItemDefinition? magic)
                && magic.Enchantments.Any(effect => effect.ParamMeaning == "artifact-effect" && effect.Param == 5))
            {
                if (useOghma is null) return new(false, "Oghma Infinium allocation is unavailable.", DaggerfallInventoryUseReceiver.UsedEnchantment);
                if (!useOghma()) return new(false, "Finish your current attribute allocation before using Oghma Infinium.");
                consume();
                return new(true, "Oghma Infinium grants 30 attribute points. Allocate them on your character sheet.");
            }
            if (definitions.Magic.TryEnchantments(metadata, out var spellPayloads) && spellPayloads.Any(effect => castsOnUse?.Invoke(effect) == true))
                return unique is { } spellSource && useItemSpell is not null ? useItemSpell(spellSource)
                    : new(false, "Item casting requires an available unique source.");
            if (!DaggerfallLightSources.Contains(Template(itemId))) return new(false, "This enchantment has no use effect.");
        }
        if (DaggerfallLightSources.Contains(Template(itemId)))
            return unique is { } light && carriedLight is not null ? carriedLight.Use(inventory.GetDurableItemId(new(light.EntityId)).Value)
                : new(false, "Lighting this is not available yet.");
        if (metadata.BookId is int bookId)
        {
            if (notebook is null) return new(false, "Reading this book is not available yet.", DaggerfallInventoryUseReceiver.BookReading);
            DaggerfallReadableBook book = notebook.Open(bookId);
            return new(true, $"Reading {book.Title}.", OpenedBook: book);
        }
        if (metadata.PotionRecipeKey is int recipe)
        {
            if (Template(itemId) != 83) return new(false, "Read the recipe to see its ingredients; it cannot be drunk.");
            var result = usePotion?.Invoke(recipe) ?? new(false, "Potion consumption is unavailable.", DaggerfallInventoryUseReceiver.PotionConsumption);
            if (result.Applied) consume(); // The source delivers the complete self-targeted payload before removing one dose.
            return result;
        }
        if (Template(itemId) is int template and (>= FirstDrugTemplate and <= LastDrugTemplate))
        {
            // A drug is taken, not applied: the dose is consumed whatever it does to the taker, and what it
            // does is the poison owner's decision, not this rule's. The owner is handed the drug's template and
            // names its poison itself.
            if (useDrug is null) return new(false, "Drug effects are not available yet.");
            bool took = useDrug(template);
            consume();
            return new(true, took ? "The drug takes hold." : "The drug has no effect on you.");
        }

        if (Template(itemId) != MapTemplate)
            return new(false, "This item cannot be used.");
        // Which location the map reveals is Travel's rule; using it up is this one.
        DaggerfallMapReveal reveal = revealMap(useKey);
        if (reveal.Refusal is { } refusal) return new(false, refusal);
        consume();
        return new(true, $"Map reveals {reveal.Revealed}.");
    }

    private DaggerfallInventoryUseResult RefuelLantern(InventoryView current, InventoryStackId oil, DaggerfallItemInstanceMetadata oilMetadata)
    {
        if (condition is null) return new(false, "Lantern refuelling is not available yet.");
        Rusty.Engine.Mechanics.UniqueInventoryItem? found = current.UniqueItems
            .Where(item => Template(item.Definition.Value) == DaggerfallLightSources.Lantern)
            .Select(item => (Item: item, Metadata: instances.RequireUnique(inventory.GetDurableItemId(item.Entity).Value)))
            .OrderBy(item => item.Metadata.CurrentCondition == item.Metadata.MaximumCondition).ThenByDescending(item => item.Metadata.Lit)
            .ThenBy(item => item.Item.Entity.Value)
            .Select(item => (Rusty.Engine.Mechanics.UniqueInventoryItem?)item.Item)
            .FirstOrDefault();
        if (found is not { } lantern) return new(false, "You need a lantern to use this oil.");
        DaggerfallItemConditionResult result = condition.Refuel(
            new KitUniqueInventoryItem(lantern.Entity.Value, new InventoryItemId(lantern.Definition.Value)), oilMetadata.CurrentCondition);
        if (result.Outcome == DaggerfallItemConditionOutcome.AlreadyRepaired)
            return new(false, "Your lantern is already full.");
        InventoryMutationReceipt receipt = inventory.Consume(new InventoryConsume(oil, 1));
        if (receipt.AfterQuantity == 0) instances.RemoveStack(DaggerfallItemOwner.Player, oil);
        return new(true, "Lantern refuelled.");
    }

    private int? Template(string itemId) => definitions.RequireItem(new DaggerfallItemId(itemId)).Template?.Index;
}
