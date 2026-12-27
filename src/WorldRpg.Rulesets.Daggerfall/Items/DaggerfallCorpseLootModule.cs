using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.Progression;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Loot;

/// <summary>
/// Daggerfall death-loot and explicit corpse interaction policy.  Engine
/// Mechanics owns the inventory contents and Engine Perception owns the
/// visibility classification; this module only supplies Daggerfall's loot,
/// eligibility, and deterministic selection meaning. Live actor contents move
/// into the same canonical corpse inventory as generated death loot.
/// </summary>
internal sealed class DaggerfallCorpseLootModule
{
    private readonly IPerceptionService _perception;
    private readonly SpatialMovementSystem _spatial;
    private readonly DaggerfallContainers _containers;
    private readonly DaggerfallItemInstances _itemInstances;
    private readonly EntityId _playerOwner;
    private readonly ActorsState _actors;
    private readonly IReadOnlyDictionary<long, DaggerfallActorDefinition> _definitions;
    private readonly DaggerfallDefinitions _catalog;
    private readonly DaggerfallEncumbrancePolicy? _encumbrance;
    private readonly DaggerfallUniqueItemAllocator _uniqueItems;
    private readonly ProgressionState _progression;
    private readonly DaggerfallLootInteractionTuning _tuning;
    /// <summary>Where the player looks from, standing at the given feet.</summary>
    private readonly Func<WorldPoint, Vector3> _playerEye;
    /// <summary>Where a corpse is sighted and reached: as activation sights it, where its body lies once it has fallen.</summary>
    private readonly Func<ActorState, WorldPoint> _lies;
    /// <summary>The world's clock now, in seconds (<see cref="DaggerfallCalendar.SecondNumber"/>), which a death is stamped with.</summary>
    private readonly Func<long> _worldSecond;

    /// <summary>
    /// How far above where a corpse lies the player sights it, with no body to sight it by: a ray to its floor contact
    /// itself can strike the floor.
    /// </summary>
    private const float CorpseSightLift = .25F;
    private readonly DaggerfallCharacterState _character;
    private readonly DaggerfallLootPopulation _population;
    // A corpse container is a durable product object even though its Engine
    // owner is recreated whenever its actor is materialized again.
    private readonly DaggerfallCorpseIdentityLedger _identityLedger;

    internal DaggerfallCorpseLootModule(
        IPerceptionService perception,
        SpatialMovementSystem spatial,
        DaggerfallContainers containers,
        DaggerfallItemInstances itemInstances,
        EntityId playerOwner,
        ActorsState actors,
        IReadOnlyDictionary<long, DaggerfallActorDefinition> definitions,
        DaggerfallDefinitions catalog,
        DaggerfallEncumbrancePolicy? encumbrance,
        IRandomService random,
        DaggerfallUniqueItemAllocator uniqueItems,
        ProgressionState progression,
        DaggerfallLootInteractionTuning tuning,
        DaggerfallCharacterState character,
        DurableIdentityAllocator? identities = null,
        Func<WorldPoint, Vector3>? playerEye = null,
        Func<ActorState, WorldPoint>? lies = null,
        Func<long>? worldSecond = null)
    {
        _worldSecond = worldSecond ?? (() => 0);
        _playerEye = playerEye ?? (feet => feet.ToVector());
        _lies = lies ?? (actor => WorldPoint.From(actor.Position.ToVector() + (Vector3.UnitY * CorpseSightLift)));
        _perception = perception ?? throw new ArgumentNullException(nameof(perception));
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _itemInstances = itemInstances ?? throw new ArgumentNullException(nameof(itemInstances));
        _playerOwner = playerOwner;
        _actors = actors ?? throw new ArgumentNullException(nameof(actors));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _encumbrance = encumbrance;
        ArgumentNullException.ThrowIfNull(random);
        _uniqueItems = uniqueItems ?? throw new ArgumentNullException(nameof(uniqueItems));
        _progression = progression ?? throw new ArgumentNullException(nameof(progression));
        _tuning = (tuning ?? throw new ArgumentNullException(nameof(tuning))).Validate();
        _character = character ?? throw new ArgumentNullException(nameof(character));
        _population = new DaggerfallLootPopulation(_catalog, random, _uniqueItems);
        _identityLedger = new DaggerfallCorpseIdentityLedger(identities);
    }

    // Focused module tests can exercise corpse ownership with no player inventory/stat fixture.
    // Session composition always supplies the live capacity policy above.
    internal DaggerfallCorpseLootModule(
        IPerceptionService perception, SpatialMovementSystem spatial, DaggerfallContainers containers,
        DaggerfallItemInstances itemInstances, EntityId playerOwner, ActorsState actors,
        IReadOnlyDictionary<long, DaggerfallActorDefinition> definitions, DaggerfallDefinitions catalog,
        IRandomService random, DaggerfallUniqueItemAllocator uniqueItems, ProgressionState progression,
        DaggerfallLootInteractionTuning tuning, DaggerfallCharacterState character)
        : this(perception, spatial, containers, itemInstances, playerOwner, actors, definitions, catalog,
            null, random, uniqueItems, progression, tuning, character) { }

    internal IReadOnlyDictionary<long, CorpseContainer> Corpses => _actors.All
        .Select(actor => actor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? corpse) && corpse is not null
            ? new CorpseContainer(actor.DurableId, corpse.Owner, corpse.OriginatingSequence, corpse.HasRegisteredInventory, corpse.IsInteractable,
                _identityLedger.IdentityOf(actor.DurableId, corpse.Owner, _actors.Entities),
                actor.Actor.TryGet<DaggerfallBodyDeath>(out DaggerfallBodyDeath? death) && death is not null ? death.WorldSecond : 0)
            : null)
        .Where(corpse => corpse is not null)
        .Cast<CorpseContainer>()
        .ToDictionary(corpse => corpse.ActorId);
    /// <summary>Whether this actor's body holds its things.</summary>
    internal bool HasCorpse(long actorId) => _actors.TryGet(actorId, out ActorState? actor) && actor.Actor.Has<CorpseLootComponent>();

    internal CorpseLootEvidence? LastEvidence { get; private set; }
    internal CorpseLootCommitEvidence? LastCommit { get; private set; }

    /// <summary>
    /// Recreates durable corpse ownership and current Engine contents without re-running loot policy,
    /// using the container identities the save owner captured so an identity never changes across
    /// save/load.
    /// </summary>
    internal void Restore(IReadOnlyList<DaggerfallCorpseSave> saved,
        IReadOnlyDictionary<long, DurableIdentityReference> savedIdentities)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(savedIdentities);
        foreach (DaggerfallCorpseSave value in saved.OrderBy(corpse => corpse.ActorId))
        {
            value.Validate();
            if (!_actors.TryGet(value.ActorId, out ActorState? actor) || !actor.IsDefeated)
                throw new ArgumentException($"Saved corpse '{value.ActorId}' does not correspond to a defeated registered actor.", nameof(saved));
            if (actor.Actor.TryGet<CorpseLootComponent>(out _))
                throw new InvalidOperationException("Corpse state can only be restored into a fresh session.");
            DurableIdentityReference identity = RestoreContainerIdentity(value.ActorId, savedIdentities);
            CorpseLootComponent corpse = NewCorpse(actor, identity, value.OriginatingSequence);
            corpse.IsInteractable = value.IsInteractable;
            if (value.IsRegistered)
            {
                Register(corpse);
                _containers.Add(corpse.Owner, DaggerfallNewItem.Of(value.Stacks, value.UniqueItems));
            }
            actor.Actor.Add(new DaggerfallBodyDeath(value.Died));
        }
    }

    /// <summary>
    /// Creates and fills a corpse exactly once after actor mechanics has applied a death: with what the actor had, taken
    /// off it in the same edit, and with its generated loot. Repeated death notifications keep the same actor-attached
    /// component and never duplicate its contents.
    /// </summary>
    internal void Create(ActorDiedFact fact)
    {
        if (!_actors.TryGet(fact.ActorId, out ActorState? state)
            || fact.ActorId <= 0
            || fact.ActorId == DaggerfallActorIdentity.PlayerEntityId
            || !state.IsDefeated
            || !_definitions.TryGetValue(fact.ActorId, out DaggerfallActorDefinition? actor)
            || actor.Capabilities.IsPlayer || actor.Kind == DaggerfallActorKinds.Player) return;

        if (state.Actor.TryGet<CorpseLootComponent>(out _)) return;

        DurableIdentityReference corpseIdentity = _identityLedger.Allocate(fact.ActorId, _actors.Entities);

        DaggerfallLootPopulationResult? generated;
        try
        {
            // An actor with a mobile is the donor's EnemyEntity, which rolls its mobile's map chance
            // whether or not the mobile names a loot table; potion and recipe chances follow the key.
            int? mapChance = actor.MobileId is int mobileId ? RequireMobile(actor, mobileId).MapChance : null;
            generated = actor.LootTableKey is not null || mapChance is not null
                ? _population.Generate(new DaggerfallLootPopulationRequest(
                    new DaggerfallLootPopulationId("corpse", checked((ulong)fact.ActorId)),
                    DaggerfallItemOwner.Corpse(fact.ActorId),
                    actor.LootTableKey,
                    _progression.Level,
                    fact.OriginatingGeneration,
                    fact.OriginatingSequence,
                    _character.Identity.RaceId,
                    _character.Identity.Gender == DaggerfallCharacterGender.Male ? "male" : "female",
                    EnemyMapChance: mapChance))
                : null;
        }
        catch
        {
            // The identity is already allocated, and nothing will ever hold it: never let its number be handed out again.
            _identityLedger.Abort(corpseIdentity, fact.ActorId);
            throw;
        }
        // Donor RemoveLootContainer disables interaction but preserves the
        // corpse marker. Even an empty generated corpse is targetable once so
        // the player receives a truthful semantic result.
        CorpseLootComponent corpse = NewCorpse(state, corpseIdentity, fact.OriginatingSequence);
        corpse.IsInteractable = true;
        state.Actor.Add(new DaggerfallBodyDeath(_worldSecond()));

        // Real carried items (including quest gifts) outlive their actor in its corpse.
        bool carries = state.Actor.TryGet<InventoryComponent>(out InventoryComponent? carried) && !IsEmpty(carried.View());
        if (!carries && generated is not { Items.Count: > 0 }) return;
        Register(corpse);
        using DaggerfallContainerEdit edit = _containers.Edit();
        if (carries)
        {
            edit.TakeOffAll(state.Actor.Entity);
            edit.MoveAll(new DaggerfallContainer(state.Actor.Entity), new DaggerfallContainer(corpse.Owner));
        }
        foreach (DaggerfallNewItem item in generated?.Items ?? []) edit.Add(corpse.Owner, item);
        if (!edit.Publish()) throw new InvalidOperationException($"What actor {fact.ActorId} had could not go into its corpse: {edit.Refusal}.");
    }

    /// <summary>
    /// Admits items into a corpse. Like the donor's loot container, a corpse that holds anything is
    /// offered for interaction again, and one left empty is not.
    /// </summary>
    internal void ReceiveItems(long actorId, Action admit)
    {
        CorpseLootComponent corpse = _actors.Get(actorId).Actor.Get<CorpseLootComponent>();
        if (!corpse.HasRegisteredInventory) Register(corpse);
        admit();
        corpse.IsInteractable = !IsEmpty(_containers.Read(corpse.Owner));
    }

    /// <summary>Gives a defeated actor its corpse container, which gets an inventory only once it has something to hold.</summary>
    private CorpseLootComponent NewCorpse(ActorState actor, DurableIdentityReference identity, ulong originatingSequence)
    {
        EntityId container = _actors.Entities.Create(identity, DaggerfallItemContainers.Corpse);
        _actors.Entities.Store.Add(container, new DaggerfallCorpseOf(actor.DurableId));
        CorpseLootComponent corpse = new(container, originatingSequence);
        actor.Actor.Add(corpse);
        return corpse;
    }

    private void Register(CorpseLootComponent corpse)
    {
        _containers.Register(corpse.Owner);
        corpse.HasRegisteredInventory = true;
    }

    private static bool IsEmpty(InventoryView contents) => contents.Stacks.Count == 0 && contents.UniqueItems.Count == 0;

    /// <summary>Reads Engine visibility and prepares, but does not publish, an explicit loot action.</summary>
    internal PendingCorpseLoot? PrepareLoot(PlayerControlState player, LookReceipt look, long? targetActorId = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (player.Position is not WorldPoint position)
        {
            LastEvidence = null;
            return null;
        }

        (ActorState Actor, CorpseLootComponent Corpse)[] eligible = _actors.All
            .Where(actor => actor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? corpse)
                && corpse is { IsInteractable: true } && (targetActorId is null || actor.DurableId == targetActorId))
            .Select(actor =>
            {
                if (!actor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? corpse) || corpse is null)
                    throw new InvalidOperationException("Eligible corpse lost its component before the query was assembled.");
                return (Actor: actor, Corpse: corpse);
            })
            .OrderBy(value => value.Actor.DurableId)
            .ToArray();
        if (eligible.Length == 0)
        {
            LastEvidence = null;
            return null;
        }

        PerceptionQueryRequest request = new(
            _spatial.Session,
            new PerceptionObserver[] { new((ulong)DaggerfallActorIdentity.PlayerEntityId, _playerEye(position), look.Forward, _tuning.MaximumDistance, _tuning.MinimumFacingCosine, 1d) },
            eligible.Select(value => new PerceptionTarget((ulong)value.Actor.DurableId, _lies(value.Actor).ToVector())).ToArray(),
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            DaggerfallPerceptionPaging.FirstPairCursor,
            DaggerfallPerceptionPaging.CompleteQueryPageSize);
        PerceptionReadoutResult receipt = _perception.QueryVisibility(request);
        long? selected = receipt.Pairs.ToArray()
            .Where(pair => pair.Observer == (ulong)DaggerfallActorIdentity.PlayerEntityId
                && pair.Kind == PerceptionPairKind.Visible
                && pair.Target <= long.MaxValue
                && _actors.TryGet((long)pair.Target, out ActorState actor)
                && actor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? corpse)
                && corpse is { IsInteractable: true })
            .OrderBy(pair => pair.Distance)
            .ThenBy(pair => pair.Target)
            .Select(pair => (long?)pair.Target)
            .FirstOrDefault();
        LastEvidence = new CorpseLootEvidence(request, receipt, selected);
        if (selected is not long actorId || !_actors.TryGet(actorId, out ActorState selectedActor)
            || !selectedActor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? corpse)
            || corpse is null) return null;

        if (!corpse.HasRegisteredInventory)
            return new PendingCorpseLoot(actorId, corpse, [], IsEmpty: true);

        // All fallible fact shaping happens before the later Engine publish.
        InventoryView contents = _containers.Read(corpse.Owner);
        LootAwardedFact[] facts = contents.Stacks
            .OrderBy(stack => stack.Definition.Value, StringComparer.Ordinal)
            .Select(stack => new LootAwardedFact(actorId, stack.Definition.Value, stack.Quantity, corpse.OriginatingSequence))
            .Concat(contents.UniqueItems
                .OrderBy(item => item.Entity.Value)
                .Select(item => new LootAwardedFact(actorId, item.Definition.Value, 1, corpse.OriginatingSequence)))
            .ToArray();
        return facts.Length == 0
            ? new PendingCorpseLoot(actorId, corpse, [], IsEmpty: true)
            : new PendingCorpseLoot(actorId, corpse, facts, IsEmpty: false);
    }

    /// <summary>
    /// The loot of a corpse already open, for a take: the corpse must still be there and the player still within
    /// reach of it, with no fresh look, so a slight turn or a rise of the floor between them does not close it. Reach is
    /// measured as activation measures it, from the player's eye to where the body lies, which a fall may have carried
    /// far from where its actor died.
    /// </summary>
    internal PendingCorpseLoot? PrepareOpenLoot(PlayerControlState player, long actorId)
    {
        ArgumentNullException.ThrowIfNull(player);
        return player.Position is WorldPoint position && _actors.TryGet(actorId, out ActorState corpse)
            && Vector3.Distance(_playerEye(position), _lies(corpse).ToVector()) <= _tuning.MaximumDistance
                ? PrepareResolvedLoot(actorId) : null;
    }

    /// <summary>
    /// Shapes loot for a corpse that the contextual activation owner already selected through an
    /// Engine visibility query. This preserves that target instead of issuing a second broad query
    /// which could choose an overlapping corpse, while still refusing an unloaded or no-longer
    /// interactable component.
    /// </summary>
    internal PendingCorpseLoot? PrepareResolvedLoot(long actorId)
    {
        if (!_actors.TryGet(actorId, out ActorState selectedActor)
            || !selectedActor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? corpse)
            || corpse is not { IsInteractable: true }) return null;

        if (!corpse.HasRegisteredInventory)
            return new PendingCorpseLoot(actorId, corpse, [], IsEmpty: true);

        InventoryView contents = _containers.Read(corpse.Owner);
        LootAwardedFact[] facts = contents.Stacks
            .OrderBy(stack => stack.Definition.Value, StringComparer.Ordinal)
            .Select(stack => new LootAwardedFact(actorId, stack.Definition.Value, stack.Quantity, corpse.OriginatingSequence))
            .Concat(contents.UniqueItems
                .OrderBy(item => item.Entity.Value)
                .Select(item => new LootAwardedFact(actorId, item.Definition.Value, 1, corpse.OriginatingSequence)))
            .ToArray();
        return facts.Length == 0
            ? new PendingCorpseLoot(actorId, corpse, [], IsEmpty: true)
            : new PendingCorpseLoot(actorId, corpse, facts, IsEmpty: false);
    }

    /// <summary>
    /// Applies one validated take request during the admitted update: the move commits first, and only
    /// then do its completed-change facts append. A refused move leaves this corpse untouched for a
    /// later explicit retry; programming errors still escape.
    /// </summary>
    internal CorpseLootCommitResult TryCommitLoot(PendingCorpseLoot pending, FactBuffer<IProductFact> facts)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(facts);
        if (!_actors.TryGet(pending.ActorId, out ActorState actor)
            || !actor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? current)
            || current is null
            || !ReferenceEquals(current, pending.Corpse)
            || !current.IsInteractable)
        {
            LastCommit = new CorpseLootCommitEvidence(pending.ActorId, false, "The prepared loot action is no longer current.");
            return CorpseLootCommitResult.Rejected;
        }

        if (pending.IsEmpty)
        {
            // Donor RemoveLootContainer: a searched corpse that is left empty stops being interactable.
            current.IsInteractable = false;
            facts.Append(new CorpseSearchedEmptyFact(pending.ActorId));
            LastCommit = new CorpseLootCommitEvidence(pending.ActorId, true, null);
            return CorpseLootCommitResult.Committed;
        }
        DaggerfallContainer body = new(current.Owner);
        using DaggerfallContainerEdit edit = _containers.Edit();
        // One chosen item counts against what the player can carry; a whole corpse taken at once does not.
        ContainerMove taken = pending.Selection is { } selection
            ? edit.Move(body, _encumbrance is null ? new DaggerfallContainer(_playerOwner) : new DaggerfallPack(_playerOwner, _encumbrance), selection)
            : edit.MoveAll(body, new DaggerfallContainer(_playerOwner));
        string? refusal = taken.Stop is ContainerStop.Limit or ContainerStop.NotTaken ? "You cannot carry any more."
            // The player chose from an earlier view; refuse the selection if the store moved since.
            : pending.ExpectedWorldRevision is { } expected && _containers.Read(current.Owner).StoreRevision != expected ? "Inventory changed. Choose the item again."
            : edit.Publish() ? null : $"The loot could not be moved: {edit.Refusal}.";
        if (refusal is not null)
        {
            LastCommit = new CorpseLootCommitEvidence(pending.ActorId, false, refusal);
            return CorpseLootCommitResult.Rejected;
        }
        current.IsInteractable = !IsEmpty(_containers.Read(current.Owner));
        bool emptied = !current.IsInteractable;
        foreach (LootAwardedFact fact in pending.Facts) facts.Append(fact);
        if (emptied) facts.Append(new CorpseLootedFact(pending.ActorId));
        LastCommit = new CorpseLootCommitEvidence(pending.ActorId, true, null);
        return CorpseLootCommitResult.Committed;
    }

    internal InventoryView? ReadContents(long actorId) =>
        _actors.TryGet(actorId, out ActorState actor) && actor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? corpse) && corpse is not null
            && corpse.HasRegisteredInventory ? _containers.Read(corpse.Owner) : null;

    internal string ContainerName(long actorId) => _definitions[actorId].Id.Value;

    /// <summary>Selects a stable compatible player stack before the Engine transfer is prepared.</summary>
    internal InventoryStackId ResolveTakeDestination(long corpseActorId, InventoryStackId source, InventoryStackId freshDestination)
    {
        DaggerfallItemInstanceMetadata sourceMetadata = _itemInstances.RequireStack(DaggerfallItemOwner.Corpse(corpseActorId), source);
        return _containers.Read(_playerOwner).Stacks
            .OrderBy(stack => stack.Id.Value, StringComparer.Ordinal)
            .Select(stack => (Stack: stack.Id, Metadata: _itemInstances.RequireStack(DaggerfallItemOwner.Player, stack.Id)))
            .Where(candidate => sourceMetadata.IsStackCompatibleWith(candidate.Metadata))
            .Select(candidate => candidate.Stack)
            .FirstOrDefault() ?? freshDestination;
    }

    // Content admission already rejects an actor naming a mobile the catalog lacks; reaching this
    // throw means the corpse would silently lose its donor map chance.
    private DaggerfallMobileDefinition RequireMobile(DaggerfallActorDefinition actor, int mobileId) =>
        _catalog.Mobiles.Mobiles.TryGetValue(mobileId, out DaggerfallMobileDefinition? mobile)
            ? mobile
            : throw new InvalidOperationException($"Actor '{actor.Id.Value}' names mobile {mobileId}, which the mobile catalog does not carry, so its corpse map chance is unknown.");

    /// <summary>
    /// Releases the live Engine owner for a site unload while retaining the
    /// product identity and corpse state for a later restore.
    /// </summary>
    internal bool Unload(long actorId)
        => _identityLedger.Unload(actorId, _actors.Entities);

    /// <summary>
    /// Removes a corpse owner when its actor is actually retired.  Unloading
    /// calls <see cref="Unload"/> instead, so only this path tombstones the
    /// container identity.
    /// </summary>
    internal bool Retire(long actorId)
        => _identityLedger.Retire(actorId, _actors.Entities);

    /// <summary>Returns the stable container identity for a live or unloaded corpse.</summary>
    internal bool TryGetContainerIdentity(long actorId, out DurableIdentityReference identity) =>
        _identityLedger.TryGet(actorId, out identity);

    private DurableIdentityReference RestoreContainerIdentity(long actorId,
        IReadOnlyDictionary<long, DurableIdentityReference>? savedIdentities)
        => _identityLedger.Restore(actorId, savedIdentities, _actors.Entities);
}

/// <summary>Entity-local link from a defeated actor to its corpse container.</summary>
internal sealed class CorpseLootComponent(EntityId owner, ulong originatingSequence)
{
    internal EntityId Owner { get; } = owner;
    internal ulong OriginatingSequence { get; } = originatingSequence;
    /// <summary>Whether the container has an inventory, which it gets once it has something to hold and then keeps.</summary>
    internal bool HasRegisteredInventory { get; set; }
    /// <summary>Whether the corpse is still offered for interaction.</summary>
    internal bool IsInteractable { get; set; }
}

/// <summary>Ruleset-owned durable mapping from a defeated actor to its Engine inventory owner.</summary>
internal sealed record CorpseContainer(long ActorId, EntityId Owner, ulong OriginatingSequence, bool IsRegistered, bool IsInteractable,
    DurableIdentityReference ContainerIdentity, long Died);

/// <summary>One validated take request: the selection and revision a take applies, if it commits.</summary>
internal sealed record PendingCorpseLoot(long ActorId, CorpseLootComponent Corpse, IReadOnlyList<LootAwardedFact> Facts, bool IsEmpty,
    DaggerfallContainerSelection? Selection = null, ulong? ExpectedWorldRevision = null);

internal enum CorpseLootCommitResult { Committed, Rejected }
internal sealed record CorpseLootCommitEvidence(long ActorId, bool Committed, string? Rejection);

/// <summary>Copied Engine visibility receipt and the deterministic corpse choice for one explicit interaction.</summary>
internal sealed record CorpseLootEvidence(PerceptionQueryRequest Request, PerceptionReadoutResult Receipt, long? SelectedActorId);

/// <summary>
/// Durable actor-to-corpse ownership.  Runtime Engine entities are deliberately
/// outside this ledger: unloading destroys only the current owner, while actual
/// retirement tombstones the container identity.
/// </summary>
internal sealed class DaggerfallCorpseIdentityLedger
{
    private readonly DurableIdentityAllocator? _identities;
    private readonly Dictionary<long, DurableIdentityReference> _values = [];

    internal DaggerfallCorpseIdentityLedger(DurableIdentityAllocator? identities) => _identities = identities;

    internal DurableIdentityReference Allocate(long actorId, EntityDirectory entities)
    {
        if (actorId <= 0) throw new ArgumentOutOfRangeException(nameof(actorId));
        ArgumentNullException.ThrowIfNull(entities);
        if (_values.TryGetValue(actorId, out DurableIdentityReference existing))
        {
            if (entities.TryResolve(existing, out _))
                throw new InvalidOperationException($"Actor {actorId} already has a live corpse container.");
            if (_identities is not null && _identities.Classify(existing) != DurableIdentityClassification.Live)
                throw new InvalidOperationException($"Actor {actorId} already owns a corpse container identity that is no longer live.");
            return existing;
        }

        DurableIdentityReference identity = _identities?.Allocate(DurableIdentityKind.Container)
            ?? new DurableIdentityReference(DurableIdentityKind.Container, checked((ulong)actorId));
        _values.Add(actorId, identity);
        return identity;
    }

    internal DurableIdentityReference IdentityOf(long actorId, EntityId owner, EntityDirectory entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (_values.TryGetValue(actorId, out DurableIdentityReference identity)) return identity;
        // Compatibility for a pre-ledger focused fixture that attached a corpse
        // directly. Production creation and restore paths always record first.
        identity = _identities is null
            ? new DurableIdentityReference(DurableIdentityKind.Container, checked((ulong)actorId))
            : entities.IdentityOf(owner);
        _values.Add(actorId, identity);
        return identity;
    }

    internal DurableIdentityReference Restore(long actorId,
        IReadOnlyDictionary<long, DurableIdentityReference>? saved,
        EntityDirectory entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (actorId <= 0) throw new ArgumentOutOfRangeException(nameof(actorId));
        if (_values.TryGetValue(actorId, out DurableIdentityReference existing))
        {
            if (saved is not null && saved.TryGetValue(actorId, out DurableIdentityReference savedExisting)
                && savedExisting != existing)
                throw new ArgumentException($"Saved corpse {actorId} changed its durable container identity.", nameof(saved));
            return existing;
        }

        DurableIdentityReference identity;
        if (saved is not null && saved.TryGetValue(actorId, out DurableIdentityReference savedIdentity))
        {
            identity = savedIdentity.Validate();
            if (identity.Kind != DurableIdentityKind.Container)
                throw new ArgumentException($"Saved corpse {actorId} names a non-container identity.", nameof(saved));
            if (_identities is not null && _identities.Classify(identity) != DurableIdentityClassification.Live)
                throw new ArgumentException($"Saved corpse {actorId} container identity {identity.Value} is not live in the durable ledger.", nameof(saved));
        }
        else
        {
            // Allocate records the mapping itself. Returning here avoids adding
            // the same actor a second time below on the compatibility path.
            return Allocate(actorId, entities);
        }

        _values.Add(actorId, identity);
        return identity;
    }

    internal bool TryGet(long actorId, out DurableIdentityReference identity) => _values.TryGetValue(actorId, out identity);

    internal bool TryRemove(long actorId, out DurableIdentityReference identity) => _values.Remove(actorId, out identity);

    internal bool Unload(long actorId, EntityDirectory entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return _values.TryGetValue(actorId, out DurableIdentityReference identity)
            && entities.Destroy(identity);
    }

    internal bool Retire(long actorId, EntityDirectory entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!TryRemove(actorId, out DurableIdentityReference identity)) return false;
        entities.Destroy(identity);
        Tombstone(identity);
        return true;
    }

    internal void Abort(DurableIdentityReference identity, long actorId)
    {
        _values.Remove(actorId);
        Tombstone(identity);
    }

    internal void Tombstone(DurableIdentityReference identity)
    {
        if (_identities is not null && _identities.Classify(identity) == DurableIdentityClassification.Live)
            _identities.Remove(identity);
    }
}
