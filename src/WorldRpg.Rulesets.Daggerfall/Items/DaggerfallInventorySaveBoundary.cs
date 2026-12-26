using Rusty.Engine.Mechanics;
using WorldRpg.Kit.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>Current inventory values shared by save capture and resource unloading.</summary>
internal static class DaggerfallInventorySaveBoundary
{
    internal static (DaggerfallStackSave[] Stacks, DaggerfallUniqueSave[] UniqueItems) CaptureContents(
        InventoryView contents, DaggerfallItemOwner owner, DaggerfallItemInstances instances, EntityDirectory entities) => (
        contents.Stacks.OrderBy(stack => stack.Id.Value, StringComparer.Ordinal)
            .Select(stack => new DaggerfallStackSave(stack.Id.Value, stack.Definition.Value, stack.Quantity,
                instances.RequireStack(owner, stack.Id).Capture())).ToArray(),
        contents.UniqueItems.OrderBy(item => item.Entity.Value)
            .Select(item =>
            {
                ulong identity = entities.IdentityOf(item.Entity).Value;
                return new DaggerfallUniqueSave(item.Definition.Value, identity, instances.RequireUnique(identity).Capture());
            }).ToArray());
}

internal sealed record DaggerfallInventorySave(DaggerfallStackSave[] Stacks, DaggerfallUniqueSave[] UniqueItems, DaggerfallEquipmentSave[] Equipment)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Stacks);
        ArgumentNullException.ThrowIfNull(UniqueItems);
        ArgumentNullException.ThrowIfNull(Equipment);
        HashSet<string> stackIds = [];
        foreach (DaggerfallStackSave stack in Stacks)
            if (stack is null || string.IsNullOrWhiteSpace(stack.StackId) || string.IsNullOrWhiteSpace(stack.ItemId) || stack.Quantity == 0 || !stackIds.Add(stack.StackId))
                throw new ArgumentException("Inventory stacks must have distinct explicit identities, definitions, and positive quantities.");
            else _ = DaggerfallItemInstanceMetadata.Restore(stack.ItemId, stack.Metadata);
        HashSet<ulong> items = [];
        foreach (DaggerfallUniqueSave unique in UniqueItems)
            if (unique is null || string.IsNullOrWhiteSpace(unique.ItemId) || unique.EntityId == 0 || !items.Add(unique.EntityId))
                throw new ArgumentException("Unique inventory entries must be valid and distinct.");
            else _ = DaggerfallItemInstanceMetadata.Restore(unique.ItemId, unique.Metadata);
        if (UniqueItems.Count(unique => unique.Metadata.Lit) > 1) throw new ArgumentException("The player carries one lit light at most.");
        HashSet<string> slots = [];
        foreach (DaggerfallEquipmentSave equipment in Equipment)
            if (equipment is null || string.IsNullOrWhiteSpace(equipment.SlotId) || !slots.Add(equipment.SlotId) || !items.Contains(equipment.ItemEntityId))
                throw new ArgumentException("Equipment must refer to a saved unique item once per slot.");
    }
}

/// <summary>One Engine-backed stack preserved by its product-selected owner-scoped identity.</summary>
internal sealed record DaggerfallStackSave(string StackId, string ItemId, ulong Quantity, DaggerfallItemMetadataSave Metadata);

internal sealed record DaggerfallUniqueSave(string ItemId, ulong EntityId, DaggerfallItemMetadataSave Metadata);

internal sealed record DaggerfallItemOwnerSave(string Scope, long Id);

internal sealed record DaggerfallItemMetadataSave(
    string Material,
    int Variant,
    int CurrentCondition,
    int MaximumCondition,
    bool Identified,
    bool Stolen,
    string? QuestId,
    string? QuestItemSymbol,
    string? Enchantment,
    DaggerfallItemOwnerSave Owner,
    string? Race = null,
    string? Gender = null,
    string? Dye = null,
    int? BookId = null,
    int? PotionRecipeKey = null,
    ulong? CreditValue = null,
    int? PoisonVariant = null, DaggerfallHeldCastState? HeldCast = null, long HealthLeechLastUsedMinute = 0, int? CapturedSoulMobileId = null, DaggerfallConjuredItem? Conjuration = null,
    DaggerfallMadeEnchantment? MadeEnchantment = null, ulong? WeightClassicUnits = null, bool BoundSoulReleased = false, bool BoundSoulReleasePending = false, bool Lit = false);

internal sealed record DaggerfallEquipmentSave(string SlotId, ulong ItemEntityId);

/// <summary>
/// A corpse: its container and contents; when it died, by the world's clock (<see cref="DaggerfallBodyDeath"/>); for a body
/// drawn as a splat character that came to rest, how it lay; and whether the body rests as a body container, no longer
/// drawn as its character (#11351).
/// </summary>
internal sealed record DaggerfallCorpseSave(long ActorId, ulong ContainerId, ulong OriginatingSequence, bool IsRegistered, bool IsInteractable, DaggerfallStackSave[] Stacks, DaggerfallUniqueSave[] UniqueItems,
    long Died, DaggerfallCorpseLaySave? Lay = null, bool Rested = false)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Stacks);
        ArgumentNullException.ThrowIfNull(UniqueItems);
        Lay?.Validate();
        if (ActorId <= 0 || ContainerId == 0)
            throw new ArgumentOutOfRangeException(nameof(ContainerId), "A saved corpse must name positive actor and container identities.");
        if (Died < 0)
            throw new ArgumentOutOfRangeException(nameof(Died), Died, "A saved corpse died at a world second on or after the calendar's first.");
        if (!IsRegistered && (Stacks.Length != 0 || UniqueItems.Length != 0))
            throw new ArgumentException("An unregistered corpse cannot contain inventory.");
        new DaggerfallInventorySave(Stacks, UniqueItems, []).Validate();
    }
}

/// <summary>
/// How a dead body drawn on a skeleton lay when it came to rest: each joint by name, and its place in the body's model space
/// in <see cref="Places"/>, seven numbers a joint (x, y, z, then its turn x, y, z, w), so a load draws it there again.
/// </summary>
internal sealed record DaggerfallCorpseLaySave(string[] Joints, float[] Places)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Joints);
        ArgumentNullException.ThrowIfNull(Places);
        if (Places.Length != Joints.Length * 7 || Places.Any(value => !float.IsFinite(value)) || Joints.Any(string.IsNullOrEmpty))
            throw new ArgumentException($"A saved corpse's lay names {Joints.Length} joints but places {Places.Length} numbers, or a joint without a name or place.");
    }
}

/// <summary>One persistent dropped-item container at a world position.</summary>
internal sealed record DaggerfallGroundContainerSave(DaggerfallWorldProfileKeySave Profile, long Id, float X, float Y, float Z, DaggerfallInventorySave Inventory, string? PropertyPlacement = null, long StockedDay = 0, string? TreasurePlacement = null)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Profile);
        Profile.Validate();
        if (Id <= 0 || !float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z))
            throw new ArgumentException("Ground containers require a positive identity and finite position.");
        if (TreasurePlacement is not null && (string.IsNullOrWhiteSpace(TreasurePlacement) || PropertyPlacement is not null))
            throw new ArgumentException("Dungeon treasure must name one source marker, separate from property furniture.");
        if (StockedDay < -1 || PropertyPlacement is not null && string.IsNullOrWhiteSpace(PropertyPlacement))
            throw new ArgumentException("Property containers require a valid placement and stock date.");
        ArgumentNullException.ThrowIfNull(Inventory);
        Inventory.Validate();
    }
}

/// <summary>One placed actor's full Engine inventory meaning, including unique instances and equipment.</summary>
internal sealed record DaggerfallActorInventorySave(long EntityId, DaggerfallInventorySave Inventory)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Inventory);
        Inventory.Validate();
    }
}
