using System.Text.Json.Serialization;
using Rusty.Engine.Entities;
using WorldRpg.Kit.World;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>One durable Daggerfall inventory owner, independent of its transient Engine entity.</summary>
internal sealed record DaggerfallItemOwner(string Scope, long Id)
{
    internal static DaggerfallItemOwner Player { get; } = new("player", DaggerfallActorIdentity.PlayerEntityId);
    internal static DaggerfallItemOwner Actor(long id) => new("actor", id);
    internal static DaggerfallItemOwner Corpse(long actorId) => new("corpse", actorId);
    /// <summary>A persistent dropped-item container in the currently loaded world.</summary>
    internal static DaggerfallItemOwner Ground(long id) => new("ground", id);
    /// <summary>A remote wagon container is intentionally excluded from the player's carried load.</summary>
    internal static DaggerfallItemOwner Wagon(long id) => new("wagon", id);
    /// <summary>A durable property container remains attached to its owned or retained property.</summary>
    internal static DaggerfallItemOwner Property(long id) => new("property", id);
    /// <summary>Persistent stock owned by one admitted merchant provider.</summary>
    internal static DaggerfallItemOwner Merchant(long id) => new("merchant", id);
    /// <summary>Item held by one merchant while a repair request is pending.</summary>
    internal static DaggerfallItemOwner RepairCustody(long id) => new("repair-custody", id);
    internal static DaggerfallItemOwner WorldTreasure(long id) => new("world-treasure", id);
    internal static DaggerfallItemOwner Encounter(long id) => new("encounter", id);
    internal static DaggerfallItemOwner Quest(long id) => new("quest", id);

    internal DaggerfallItemOwner Validate()
    {
        if (Scope is not ("player" or "actor" or "corpse" or "ground" or "wagon" or "property" or "merchant" or "repair-custody" or "world-treasure" or "encounter" or "quest") || Id <= 0)
            throw new ArgumentException("Item ownership must name a known positive durable owner.");
        return this;
    }
}

/// <summary>
/// Daggerfall meaning carried by one stack or unique item. The Engine retains
/// quantities, containment, and equipment; these fields decide when two
/// Daggerfall instances may share a stack.
/// </summary>
internal sealed record DaggerfallItemInstanceMetadata(
    string ItemId,
    string Material,
    int Variant,
    int CurrentCondition,
    int MaximumCondition,
    bool Identified,
    bool Stolen,
    string? QuestId,
    string? QuestItemSymbol,
    string? Enchantment,
    DaggerfallItemOwner Owner,
    string? Race = null,
    string? Gender = null,
    string? Dye = null,
    int? BookId = null,
    int? PotionRecipeKey = null,
    ulong? CreditValue = null,
    int? PoisonVariant = null, DaggerfallHeldCastState? HeldCast = null, long HealthLeechLastUsedMinute = 0, int? CapturedSoulMobileId = null, DaggerfallConjuredItem? Conjuration = null,
    DaggerfallMadeEnchantment? MadeEnchantment = null, ulong? WeightClassicUnits = null, bool BoundSoulReleased = false, bool BoundSoulReleasePending = false)
{
    internal bool HasEnchantment => Enchantment is not null || MadeEnchantment is not null;
    internal DaggerfallItemInstanceMetadata Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ItemId);
        ArgumentException.ThrowIfNullOrWhiteSpace(Material);
        if (Variant < 0 || CurrentCondition < 0 || MaximumCondition < 0 || CurrentCondition > MaximumCondition)
            throw new ArgumentOutOfRangeException(nameof(CurrentCondition), "Item variant and condition must be within their authored range.");
        if ((QuestId is null) != (QuestItemSymbol is null))
            throw new ArgumentException("Quest item identity requires both quest and symbol.");
        if (Race is { Length: 0 } || Gender is { Length: 0 } || Dye is { Length: 0 })
            throw new ArgumentException("Item appearance metadata cannot contain empty values.");
        if (PoisonVariant is int poison && !Enum.IsDefined((DaggerfallPoisonVariant)poison))
            throw new ArgumentException($"Item poison variant {poison} is not one of the twelve classic poisons.", nameof(PoisonVariant));
        if (HealthLeechLastUsedMinute < 0)
            throw new ArgumentOutOfRangeException(nameof(HealthLeechLastUsedMinute));
        if (BookId < 0)
            throw new ArgumentOutOfRangeException(nameof(BookId), "Book identity cannot be negative.");
        if (PotionRecipeKey <= 0)
            throw new ArgumentOutOfRangeException(nameof(PotionRecipeKey), "Potion recipe identity must be positive.");
        if (ItemId == "template-275" && CreditValue is not > 0)
            throw new ArgumentOutOfRangeException(nameof(CreditValue), "A letter of credit must carry a positive amount.");
        if (ItemId != "template-275" && CreditValue is not null)
            throw new ArgumentException("Only a letter of credit can carry a credit amount.", nameof(CreditValue));
        if (HeldCast is { } held && (held.CasterId <= 0 || held.CasterId != Owner.Id || Owner.Scope is not ("player" or "actor") || held.LastRerollMinute < 0 || !HasEnchantment
            || held.ActiveEffectInstances is null || held.ActiveEffectInstances.Any(string.IsNullOrWhiteSpace)
            || held.ActiveEffectInstances.Distinct().Count() != held.ActiveEffectInstances.Length))
            throw new ArgumentException("Held spell cadence requires a positive caster, nonnegative calendar/cadence, and enchantment.");
        if (CapturedSoulMobileId is < 0 or > 42) throw new ArgumentOutOfRangeException(nameof(CapturedSoulMobileId));
        Conjuration?.Validate();
        if (MadeEnchantment is not null && Enchantment is not null)
            throw new ArgumentException("An item carries either a published enchantment or its made settings.");
        MadeEnchantment?.ValidateShape();
        Owner.Validate();
        return this;
    }

    internal bool IsStackCompatibleWith(DaggerfallItemInstanceMetadata other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return string.Equals(ItemId, other.ItemId, StringComparison.Ordinal)
            && string.Equals(Material, other.Material, StringComparison.Ordinal)
            && Variant == other.Variant
            && CurrentCondition == other.CurrentCondition
            && MaximumCondition == other.MaximumCondition
            && Identified == other.Identified
            && Stolen == other.Stolen
            && string.Equals(QuestId, other.QuestId, StringComparison.Ordinal)
            && string.Equals(QuestItemSymbol, other.QuestItemSymbol, StringComparison.Ordinal)
            && string.Equals(Enchantment, other.Enchantment, StringComparison.Ordinal)
            && string.Equals(Race, other.Race, StringComparison.Ordinal)
            && string.Equals(Gender, other.Gender, StringComparison.Ordinal)
            && string.Equals(Dye, other.Dye, StringComparison.Ordinal)
            && BookId == other.BookId
            && PotionRecipeKey == other.PotionRecipeKey
            && CreditValue == other.CreditValue
            && HealthLeechLastUsedMinute == other.HealthLeechLastUsedMinute
            && CapturedSoulMobileId == other.CapturedSoulMobileId && Conjuration == other.Conjuration
            && Equals(MadeEnchantment, other.MadeEnchantment) && WeightClassicUnits == other.WeightClassicUnits
            && BoundSoulReleased == other.BoundSoulReleased && BoundSoulReleasePending == other.BoundSoulReleasePending
            && HeldCast is null && other.HeldCast is null;
    }

    /// <summary>
    /// Metadata for an authored item, which records no variant: armor takes ApplyArmorSettings' default,
    /// variant 0 clamped into its material's family, so authored plate is never drawn with the leather look.
    /// </summary>
    internal static DaggerfallItemInstanceMetadata Default(DaggerfallItemDefinition definition, DaggerfallItemOwner owner, ulong? creditValue = null) =>
        new DaggerfallItemInstanceMetadata(definition.Id.Value, definition.Weapon?.Material ?? definition.Armor?.Material ?? "none",
            definition is { Template: { } template, Armor.Material: { } material } ? DaggerfallArmorVariantPolicy.Clamp(template.Index, material, template.Variants, 0) : 0, 1, 1,
            Identified: true, Stolen: false, QuestId: null, QuestItemSymbol: null, Enchantment: null, owner, CreditValue: creditValue).Validate();

    internal DaggerfallItemMetadataSave Capture() => new(Material, Variant, CurrentCondition, MaximumCondition,
        Identified, Stolen, QuestId, QuestItemSymbol, Enchantment, new DaggerfallItemOwnerSave(Owner.Scope, Owner.Id), Race, Gender, Dye, BookId, PotionRecipeKey, CreditValue,
        PoisonVariant, HeldCast, HealthLeechLastUsedMinute, CapturedSoulMobileId, Conjuration, MadeEnchantment, WeightClassicUnits, BoundSoulReleased, BoundSoulReleasePending);

    internal static DaggerfallItemInstanceMetadata Restore(string itemId, DaggerfallItemMetadataSave saved) =>
        new DaggerfallItemInstanceMetadata(itemId, saved.Material, saved.Variant, saved.CurrentCondition, saved.MaximumCondition,
            saved.Identified, saved.Stolen, saved.QuestId, saved.QuestItemSymbol, saved.Enchantment,
            new DaggerfallItemOwner(saved.Owner.Scope, saved.Owner.Id), saved.Race, saved.Gender, saved.Dye, saved.BookId, saved.PotionRecipeKey, saved.CreditValue,
            saved.PoisonVariant, saved.HeldCast, saved.HealthLeechLastUsedMinute, saved.CapturedSoulMobileId, saved.Conjuration,
            saved.MadeEnchantment, saved.WeightClassicUnits, saved.BoundSoulReleased, saved.BoundSoulReleasePending).Validate();
}

/// <summary>Completed canonical stack movement; quantities and containment remain in Engine.</summary>
internal sealed record DaggerfallStackChange(DaggerfallItemOwner SourceOwner, InventoryStackId Source,
    DaggerfallItemOwner? DestinationOwner = null, InventoryStackId? Destination = null, bool SourceRetired = true);

/// <summary>
/// Ruleset-owned item-instance metadata indexed by durable owner and explicit
/// Engine stack identity. It deliberately has no quantities or containment
/// mirror; callers first commit the Engine operation, then update this meaning.
/// </summary>
internal sealed class DaggerfallItemInstances
{
    internal event Action<DaggerfallStackChange>? StackChanged;

    /// <summary>Completes admission from a detached site's saved owner after Engine publication.</summary>
    internal void AdmitRetainedStack(DaggerfallItemOwner source, DaggerfallItemOwner destination, InventoryStackId id, DaggerfallItemInstanceMetadata metadata)
    {
        if (ContainsStack(destination, id))
        {
            if (!RequireStack(destination, id).IsStackCompatibleWith(metadata)) throw new InvalidOperationException("Retained stack admission would combine distinct item meanings.");
        }
        else RegisterStack(destination, id, metadata with { Owner = destination });
        StackChanged?.Invoke(new(source, id, destination, id));
    }
    /// <summary>A unique item stopped being usable where it was: it broke, changed owner or was destroyed.</summary>
    internal event Action<ulong, DaggerfallItemSourceChange>? SourceUnavailable;
    internal IEnumerable<KeyValuePair<ulong, DaggerfallItemInstanceMetadata>> UniqueItems =>
        _unique.Select(entry => KeyValuePair.Create(entry.Key, Resolve(entry.Key, entry.Value)));

    private Func<ulong, DaggerfallItemOwner?>? _residentOwner;

    /// <summary>
    /// Lets the Engine's containment answer who holds a resident unique item. The stored owner is
    /// only the record for an item no live container holds (an unloaded site's pile, a retained owner);
    /// an item a container does hold reports that container's owner even when a transfer never
    /// stamped it here, so a missed sync cannot leave a stale owner behind.
    /// </summary>
    internal void AttachContainment(Func<ulong, DaggerfallItemOwner?> residentOwner) =>
        _residentOwner = residentOwner ?? throw new ArgumentNullException(nameof(residentOwner));

    // A held cast belongs to the wearer it was admitted for, so a holder the stamp has not caught up
    // with presents the item without it, exactly as a stamped move clears it.
    private DaggerfallItemInstanceMetadata Resolve(ulong itemId, DaggerfallItemInstanceMetadata stored) =>
        _residentOwner?.Invoke(itemId) is { } owner && owner != stored.Owner ? stored with { Owner = owner, HeldCast = null } : stored;

    /// <summary>
    /// Stamps every resident item whose holding container no longer matches its stamp, so a transfer
    /// that skipped its owner still reports the move (which ends a held source) before the update's
    /// equipment sources are rebuilt and before a save is captured.
    /// </summary>
    internal void ReconcileResidentOwners()
    {
        if (_residentOwner is null) return;
        foreach (ulong itemId in _unique.Keys.ToArray())
            if (_residentOwner(itemId) is { } owner && owner != _unique[itemId].Owner)
                MoveUnique(itemId, owner);
    }
    internal IEnumerable<(DaggerfallItemOwner Owner, InventoryStackId Stack, DaggerfallItemInstanceMetadata Metadata)> StackItems =>
        _stacks.Select(value => (value.Key.Owner, InventoryStackId.Parse(value.Key.Stack), value.Value));

    private readonly Dictionary<(DaggerfallItemOwner Owner, string Stack), DaggerfallItemInstanceMetadata> _stacks = [];
    private readonly Dictionary<ulong, DaggerfallItemInstanceMetadata> _unique = [];
    private ulong _revision;
    /// <summary>Changes when persisted item meaning changes, so projections refresh without inventing an inventory mirror.</summary>
    internal ulong Revision => _revision;

    internal void RegisterStack(DaggerfallItemOwner owner, InventoryStackId stack, DaggerfallItemInstanceMetadata metadata)
    {
        owner.Validate();
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(metadata);
        MetadataFor(owner, metadata).Validate();
        if (!_stacks.TryAdd((owner, stack.Value), MetadataFor(owner, metadata)))
            throw new InvalidOperationException($"Item stack '{stack.Value}' is already placed for {owner.Scope} {owner.Id}.");
        _revision++;
    }

    internal void RegisterDefaultStack(DaggerfallItemOwner owner, InventoryStack stack, DaggerfallItemDefinition definition) =>
        RegisterStack(owner, stack.Id, DaggerfallItemInstanceMetadata.Default(definition, owner));

    internal DaggerfallItemInstanceMetadata RequireStack(DaggerfallItemOwner owner, InventoryStackId stack) =>
        _stacks.TryGetValue((owner.Validate(), stack?.Value ?? throw new ArgumentNullException(nameof(stack))), out DaggerfallItemInstanceMetadata? metadata)
            ? metadata
            : throw new InvalidOperationException($"Item stack '{stack.Value}' has no Daggerfall metadata for {owner.Scope} {owner.Id}.");

    internal void ReplaceStack(DaggerfallItemOwner owner, InventoryStackId stack, DaggerfallItemInstanceMetadata metadata)
    {
        _ = RequireStack(owner, stack);
        _stacks[(owner, stack.Value)] = MetadataFor(owner, metadata).Validate();
        _revision++;
    }

    /// <summary>Retires meaning when its Engine-backed stack reaches zero quantity.</summary>
    internal void RemoveStack(DaggerfallItemOwner owner, InventoryStackId stack)
    {
        _ = RequireStack(owner, stack);
        _stacks.Remove((owner, stack.Value));
        _revision++;
        StackChanged?.Invoke(new(owner, stack));
    }

    /// <summary>Splits through Engine first, then assigns the copied compatible metadata.</summary>
    internal void SplitStack(DaggerfallItemOwner owner, MechanicsInventoryCoordinator inventory,
        InventoryStackId source, InventoryStackId split, ulong quantity)
    {
        DaggerfallItemInstanceMetadata metadata = RequireStack(owner, source);
        inventory.Split(source, split, quantity);
        RegisterStack(owner, split, metadata);
        StackChanged?.Invoke(new(owner, source, owner, split, SourceRetired: false));
    }

    /// <summary>Checks Daggerfall meaning before asking Engine to merge the selected stacks.</summary>
    internal void MergeStacks(DaggerfallItemOwner owner, MechanicsInventoryCoordinator inventory,
        InventoryStackId source, InventoryStackId destination)
    {
        DaggerfallItemInstanceMetadata sourceMetadata = RequireStack(owner, source);
        DaggerfallItemInstanceMetadata destinationMetadata = RequireStack(owner, destination);
        if (!sourceMetadata.IsStackCompatibleWith(destinationMetadata))
            throw new InvalidOperationException("Only Daggerfall-compatible item instances may merge.");
        inventory.Merge(source, destination);
        _stacks.Remove((owner, source.Value));
        _revision++;
        StackChanged?.Invoke(new(owner, source, owner, destination));
    }

    /// <summary>Checks whether an Engine transfer may merge into its selected destination.</summary>
    internal void EnsureTransferCompatible(DaggerfallItemOwner sourceOwner, DaggerfallItemOwner destinationOwner,
        InventoryStackId source, InventoryStackId destination)
    {
        DaggerfallItemInstanceMetadata sourceMetadata = RequireStack(sourceOwner, source);
        if (_stacks.TryGetValue((destinationOwner.Validate(), destination.Value), out DaggerfallItemInstanceMetadata? destinationMetadata)
            && !sourceMetadata.IsStackCompatibleWith(destinationMetadata))
            throw new InvalidOperationException("Only Daggerfall-compatible item instances may transfer into an existing stack.");
    }

    /// <summary>Moves or copies metadata after its corresponding Engine transfer has committed.</summary>
    internal void TransferStack(DaggerfallItemOwner sourceOwner, DaggerfallItemOwner destinationOwner,
        InventoryStackId source, InventoryStackId destination, bool sourceWasExhausted)
    {
        EnsureTransferCompatible(sourceOwner, destinationOwner, source, destination);
        DaggerfallItemInstanceMetadata sourceMetadata = RequireStack(sourceOwner, source);
        if (!_stacks.ContainsKey((destinationOwner.Validate(), destination.Value)))
            RegisterStack(destinationOwner, destination, sourceMetadata);

        if (sourceWasExhausted)
        {
            _stacks.Remove((sourceOwner.Validate(), source.Value));
            _revision++;
        }
        StackChanged?.Invoke(new(sourceOwner, source, destinationOwner, destination, sourceWasExhausted));
    }

    internal void RegisterUnique(ulong itemId, DaggerfallItemInstanceMetadata metadata)
    {
        if (itemId == 0) throw new ArgumentOutOfRangeException(nameof(itemId));
        ArgumentNullException.ThrowIfNull(metadata);
        if (!_unique.TryAdd(itemId, metadata.Validate()))
            throw new InvalidOperationException($"Unique item '{itemId}' is already placed.");
        _revision++;
    }

    internal void RegisterDefaultUnique(ulong itemId, DaggerfallItemDefinition definition, DaggerfallItemOwner owner) =>
        RegisterUnique(itemId, DaggerfallItemInstanceMetadata.Default(definition, owner));

    internal DaggerfallItemInstanceMetadata RequireUnique(ulong itemId) =>
        _unique.TryGetValue(itemId, out DaggerfallItemInstanceMetadata? metadata)
            ? Resolve(itemId, metadata)
            : throw new InvalidOperationException($"Unique item '{itemId}' has no Daggerfall metadata.");

    /// <summary>Whether a durable item already has product metadata before a grouped grant commits.</summary>
    internal bool ContainsUnique(ulong itemId) => _unique.ContainsKey(itemId);

    /// <summary>Whether a stack identity already has product meaning for one durable owner.</summary>
    internal bool ContainsStack(DaggerfallItemOwner owner, InventoryStackId stack)
    {
        owner.Validate();
        ArgumentNullException.ThrowIfNull(stack);
        return _stacks.ContainsKey((owner, stack.Value));
    }

    internal void ReplaceUnique(ulong itemId, DaggerfallItemInstanceMetadata metadata)
    {
        var previous = StoredUnique(itemId);
        _unique[itemId] = metadata.Validate();
        _revision++;
        if (previous.CurrentCondition > 0 && metadata.MaximumCondition > 0 && metadata.CurrentCondition == 0)
            SourceUnavailable?.Invoke(itemId, DaggerfallItemSourceChange.Broken);
        // A replacement read through the Engine's answer can carry a holder the stamp never saw; it is
        // that move's report.
        if (previous.Owner != metadata.Owner) SourceUnavailable?.Invoke(itemId, DaggerfallItemSourceChange.Moved);
    }

    /// <summary>Rejoins retained meaning before applying the canonical source-owner change.</summary>
    internal void AdmitRetainedUnique(ulong itemId, DaggerfallItemInstanceMetadata metadata, DaggerfallItemOwner destination)
    {
        RegisterUnique(itemId, metadata);
        MoveUnique(itemId, destination);
    }

    /// <summary>
    /// Records what a completed Engine container transfer means for item meaning: each moved stack's
    /// metadata follows it (a source stack the transfer emptied is retired) and each moved unique item
    /// takes the destination owner. Every container transfer between durable owners comes through here.
    /// </summary>
    internal void ApplyTransfer(InventoryContainerTransferReceipt transfer, InventoryView sourceAfter, EntityDirectory entities,
        DaggerfallItemOwner source, DaggerfallItemOwner destination)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(sourceAfter);
        ArgumentNullException.ThrowIfNull(entities);
        foreach (InventoryContainerStackTransfer stack in transfer.Stacks)
        {
            TransferStack(source, destination, stack.SourceStack, stack.DestinationStack,
                !sourceAfter.Stacks.Any(value => value.Id == stack.SourceStack));
            Transferred?.Invoke(RequireStack(destination, stack.DestinationStack), source, destination);
        }
        foreach (InventoryContainerUniqueTransfer unique in transfer.UniqueItems)
        {
            DurableIdentityReference identity = entities.IdentityOf(new EntityId(unique.EntityId));
            if (identity.Kind != DurableIdentityKind.Item)
                throw new InvalidOperationException($"Transferred entity {unique.EntityId} is not a durable item.");
            MoveUnique(identity.Value, destination);
            Transferred?.Invoke(RequireUnique(identity.Value), source, destination);
        }
    }

    /// <summary>
    /// Gives each new stack the details of the stack it comes from, and forgets the used-up ones, for an edit that is about
    /// to happen. It tells nobody: <see cref="Moved"/> and <see cref="Ended"/> do, once it has.
    /// </summary>
    internal void Carry(IReadOnlyList<((DaggerfallItemOwner Owner, InventoryStackId Stack) From, (DaggerfallItemOwner Owner, InventoryStackId Stack) To)> made,
        IReadOnlyList<(DaggerfallItemOwner Owner, InventoryStackId Stack)> gone)
    {
        if (made.Count == 0 && gone.Count == 0) return;
        // Read them all first: a stack that is used up may also be where another's details come from.
        var arriving = made.Select(stack => (stack.To, Metadata: MetadataFor(stack.To.Owner, RequireStack(stack.From.Owner, stack.From.Stack)))).ToArray();
        foreach (var (owner, stack) in gone) _stacks.Remove((owner, stack.Value));
        foreach (var ((owner, stack), metadata) in arriving) _stacks[(owner, stack.Value)] = metadata;
        _revision++;
    }

    /// <summary>Reports a move that has happened: each stack's to whatever is bound to it, and each unique item takes its new owner.</summary>
    internal void Moved(ContainerMove move, DaggerfallItemOwner source, DaggerfallItemOwner destination, EntityDirectory entities)
    {
        foreach (StackMove stack in move.Stacks)
        {
            StackChanged?.Invoke(new(source, stack.From, destination, stack.To, SourceRetired: !ContainsStack(source, stack.From)));
            Transferred?.Invoke(RequireStack(destination, stack.To), source, destination);
        }
        foreach (Rusty.Engine.Mechanics.UniqueInventoryItem item in move.UniqueItems)
        {
            ulong identity = entities.IdentityOf(item.Entity).Value;
            MoveUnique(identity, destination);
            Transferred?.Invoke(RequireUnique(identity), source, destination);
        }
    }

    /// <summary>Reports a stack that ended where it was, whose details are already forgotten.</summary>
    internal void Ended(DaggerfallItemOwner owner, InventoryStackId stack) => StackChanged?.Invoke(new(owner, stack));

    /// <summary>An item a container transfer moved, with the owner it left and the owner it reached.</summary>
    internal event Action<DaggerfallItemInstanceMetadata, DaggerfallItemOwner, DaggerfallItemOwner>? Transferred;

    /// <summary>
    /// Stamps the owner a transfer gave the item and reports the move. The stamp is compared with the
    /// last stamp, not the Engine's answer, because the Engine has already moved a transferred item.
    /// </summary>
    internal void MoveUnique(ulong itemId, DaggerfallItemOwner owner)
    {
        var previous = StoredUnique(itemId);
        _unique[itemId] = MetadataFor(owner, previous) with { HeldCast = previous.Owner == owner ? previous.HeldCast : null };
        _revision++;
        if (previous.Owner != owner) SourceUnavailable?.Invoke(itemId, DaggerfallItemSourceChange.Moved);
    }

    /// <summary>Retires all stack meaning whose Engine owner has been removed.</summary>
    internal void RemoveOwner(DaggerfallItemOwner owner, bool retireBindings = true)
    {
        owner.Validate();
        int removed = 0;
        foreach ((DaggerfallItemOwner current, string stack) in _stacks.Keys.Where(key => key.Owner == owner).ToArray())
        {
            _stacks.Remove((current, stack));
            removed++;
            if (retireBindings) StackChanged?.Invoke(new(current, InventoryStackId.Parse(stack)));
        }
        if (removed != 0) _revision++;
    }

    /// <summary>Retained site contents have already unloaded their metadata; actual retirement still notifies canonical quest bindings.</summary>
    internal void RetireRetainedStack(DaggerfallItemOwner owner, InventoryStackId id)
    {
        if (_stacks.Remove((owner, id.Value))) _revision++;
        StackChanged?.Invoke(new(owner, id));
    }

    internal void RemoveUnique(ulong itemId)
    {
        if (_unique.Remove(itemId)) { _revision++; SourceUnavailable?.Invoke(itemId, DaggerfallItemSourceChange.Removed); }
    }

    private DaggerfallItemInstanceMetadata StoredUnique(ulong itemId) =>
        _unique.TryGetValue(itemId, out DaggerfallItemInstanceMetadata? metadata)
            ? metadata
            : throw new InvalidOperationException($"Unique item '{itemId}' has no Daggerfall metadata.");

    private static DaggerfallItemInstanceMetadata MetadataFor(DaggerfallItemOwner owner, DaggerfallItemInstanceMetadata metadata) =>
        metadata with { Owner = owner.Validate() };
}

/// <summary>Why a unique item stopped being available as an effect source.</summary>
internal enum DaggerfallItemSourceChange { Broken, Moved, Removed }

internal sealed record DaggerfallHeldCastState(long CasterId, long LastRerollMinute, string[] ActiveEffectInstances, bool RerollPending = false);

internal sealed record DaggerfallConjuredItem([property: JsonRequired] string Source, [property: JsonRequired] long ExpiresAtMinute)
{
    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Source);
        if (ExpiresAtMinute < 0) throw new ArgumentOutOfRangeException(nameof(ExpiresAtMinute));
    }
}

/// <summary>
/// The twelve classic poison types, in the donor's own order and with its classic values. The donor
/// starts them at 128 and builds each variant's effect key as <c>Poison-{name}</c>; the names here are
/// the pack's spelling of the same identities.
/// </summary>
internal enum DaggerfallPoisonVariant
{
    NuxVomica = 128,
    Arsenic = 129,
    Moonseed = 130,
    Drothweed = 131,
    Somnalius = 132,
    PyrrhicAcid = 133,
    Magebane = 134,
    Thyrwort = 135,
    Indulcet = 136,
    Sursum = 137,
    QuaestoVil = 138,
    Aegrotat = 139,
}
