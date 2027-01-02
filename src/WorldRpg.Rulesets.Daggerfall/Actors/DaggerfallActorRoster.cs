using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Presentation;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The session's live non-player actor roster beside <see cref="DaggerfallActorFactory"/>: which
/// definition every live actor was registered from, which of them were spawned rather than placed,
/// and the lifetime policy for spawning, retiring and unloading them.
/// </summary>
/// <remarks>
/// The factory constructs entities; this owner decides what a spawn grants and what a retirement or
/// site unload releases (effects, owned items, corpse containers, identities and the actor's
/// appearance). It is the one mutable owner of the two actor maps; every other reader holds the same
/// definition dictionary read-only.
/// </remarks>
internal sealed class DaggerfallActorRoster
{
    /// <summary>
    /// The first identity a spawned actor takes. Dynamic actors share one numeric base with generated unique
    /// items; durable kinds keep them distinct, the way a corpse container already shares its actor's number
    /// under a different kind.
    /// </summary>
    internal const ulong DynamicFirstIdentity = 1_000_000_000_000UL;

    private readonly ActorsState _actors;
    private readonly DaggerfallActorInventories _actorInventories;
    private readonly DaggerfallCharacterState _character;
    private readonly DaggerfallContainers _containers;
    private readonly DaggerfallEffects _effects;
    private readonly InventoryStore _inventoryStore;
    private readonly DaggerfallItemInstances _itemInstances;
    private readonly DaggerfallNpcRegistry _npcs;
    private readonly DaggerfallDefinitions _definitions;
    private readonly IRandomService _random;
    private readonly DaggerfallMechanicsState _mechanics;
    private readonly DurableIdentityAllocator _identities;
    private readonly DaggerfallUniqueItemAllocator _uniqueItems;
    private readonly Dictionary<long, DaggerfallActorDefinition> _definitionsByActor;
    private readonly Dictionary<long, DaggerfallActorId> _dynamicActors;
    private readonly DaggerfallActorGrounding _grounding;
    private readonly Func<DaggerfallSiteProfile> _profile;
    private readonly Func<DaggerfallSiteAppearance> _appearance;
    private readonly Action<long> _closeLoot;
    private readonly DaggerfallCorpseLootModule _corpseLoot;
    private readonly DaggerfallActorLedger _actorLedger;
    private readonly Action<DaggerfallActorInventorySave?, DaggerfallCorpseSave?, DaggerfallActiveEffectSave[]?>? _restoreDetachedState;
    private readonly DaggerfallActorPlacement? _placement;
    private readonly List<(long Id, DaggerfallSiteProfile Profile, Vector3 Translation, float Side, float Along, string? DefinitionId)> _pendingHirePlacements = [];
    private bool _startupSettled;
    private Func<DaggerfallSiteProfile, IReadOnlySet<long>>? _getSuppressedStaticSlots;
    private Func<int, DaggerfallInteriorBuilding, IReadOnlyList<string>> _sellswordsAt = (_, _) => [];

    /// <summary>The slot key prefix of a sellsword a seat's deal sends to a tavern or hall (#11223), beside its own recruit.</summary>
    internal const string DealRecruitSlotPrefix = "party-hire/deal/";

    /// <summary>Binds the schedule lookup returning home-building static slot IDs currently away at a tavern.</summary>
    internal void BindScheduleStaticSuppression(Func<DaggerfallSiteProfile, IReadOnlySet<long>> getSuppressedStaticSlots) =>
        _getSuppressedStaticSlots = getSuppressedStaticSlots ?? throw new ArgumentNullException(nameof(getSuppressedStaticSlots));

    /// <summary>
    /// Binds the party-hire specs of the sellswords the seats' deals send to an interior in a classic region (#11223); each
    /// stands there as a recruit while its deal is in force.
    /// </summary>
    internal void BindSellswords(Func<int, DaggerfallInteriorBuilding, IReadOnlyList<string>> sellswordsAt) =>
        _sellswordsAt = sellswordsAt ?? throw new ArgumentNullException(nameof(sellswordsAt));

    /// <param name="profile">The active site's profile.</param>
    /// <param name="appearance">The active site's appearance.</param>
    /// <param name="closeLoot">Closes an open loot window on an actor that leaves.</param>
    internal DaggerfallActorRoster(ActorsState actors, DaggerfallActorInventories actorInventories, DaggerfallCharacterState character,
        DaggerfallContainers containers, DaggerfallEffects effects, InventoryStore inventoryStore,
        DaggerfallItemInstances itemInstances, DaggerfallNpcRegistry npcs, DaggerfallDefinitions definitions, IRandomService random,
        DaggerfallMechanicsState mechanics, DurableIdentityAllocator identities, DaggerfallUniqueItemAllocator uniqueItems,
        Dictionary<long, DaggerfallActorDefinition> definitionsByActor,
        IEnumerable<DaggerfallDynamicActorSave> restoredDynamicActors, DaggerfallActorGrounding grounding,
        Func<DaggerfallSiteProfile> profile, Func<DaggerfallSiteAppearance> appearance, Action<long> closeLoot, DaggerfallCorpseLootModule corpseLoot,
        DaggerfallActorLedger? actorLedger = null,
        Action<DaggerfallActorInventorySave?, DaggerfallCorpseSave?, DaggerfallActiveEffectSave[]?>? restoreDetachedState = null,
        DaggerfallActorPlacement? placement = null)
    {
        _actors = actors ?? throw new ArgumentNullException(nameof(actors));
        _actorInventories = actorInventories ?? throw new ArgumentNullException(nameof(actorInventories));
        _character = character ?? throw new ArgumentNullException(nameof(character));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _effects = effects ?? throw new ArgumentNullException(nameof(effects));
        _inventoryStore = inventoryStore ?? throw new ArgumentNullException(nameof(inventoryStore));
        _itemInstances = itemInstances ?? throw new ArgumentNullException(nameof(itemInstances));
        _npcs = npcs ?? throw new ArgumentNullException(nameof(npcs));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _mechanics = mechanics ?? throw new ArgumentNullException(nameof(mechanics));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _uniqueItems = uniqueItems ?? throw new ArgumentNullException(nameof(uniqueItems));
        _definitionsByActor = definitionsByActor ?? throw new ArgumentNullException(nameof(definitionsByActor));
        _grounding = grounding ?? throw new ArgumentNullException(nameof(grounding));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _appearance = appearance ?? throw new ArgumentNullException(nameof(appearance));
        _closeLoot = closeLoot ?? throw new ArgumentNullException(nameof(closeLoot));
        _corpseLoot = corpseLoot ?? throw new ArgumentNullException(nameof(corpseLoot));
        _actorLedger = actorLedger ?? new DaggerfallActorLedger();
        _restoreDetachedState = restoreDetachedState;
        _placement = placement;
        _dynamicActors = (restoredDynamicActors ?? throw new ArgumentNullException(nameof(restoredDynamicActors)))
            .ToDictionary(spawned => spawned.EntityId, spawned => new DaggerfallActorId(spawned.Definition));
    }

    /// <summary>Every actor definition by durable identity: authored placements and spawned actors alike.</summary>
    internal IReadOnlyDictionary<long, DaggerfallActorDefinition> Definitions => _definitionsByActor;

    /// <summary>Spawned actors by durable identity to the definition each was registered from.</summary>
    internal IReadOnlyDictionary<long, DaggerfallActorId> Dynamic => _dynamicActors;

    /// <summary>Returns the live spawned identities that are not owned by an already admitted site.</summary>
    internal IReadOnlySet<long> DynamicActorIdsExcluding(IReadOnlySet<long> excluded)
    {
        ArgumentNullException.ThrowIfNull(excluded);
        return _dynamicActors.Keys.Where(id => !excluded.Contains(id)).ToHashSet();
    }

    private DaggerfallSiteAppearance Appearance => _appearance();

    /// <summary>Replaces the runtime entity at one durable actor identity; no hidden original remains.</summary>
    internal DaggerfallWabbajackResult Transform(long durableId, int selectedMobile)
    {
        if (!_actors.TryGet(durableId, out var original) || !_definitionsByActor.TryGetValue(durableId, out var oldDefinition)
            || (!oldDefinition.Capabilities.IsCombatEncounter && (oldDefinition.TemplateId is not null || oldDefinition.Kind is not (DaggerfallActorKinds.Monster or DaggerfallActorKinds.EnemyClass))))
            return new(DaggerfallWabbajackOutcome.InvalidTarget, durableId);
        if (DaggerfallWabbajack.DefinitionOf(original.Actor) is not null)
            return new(DaggerfallWabbajackOutcome.AlreadyTransformed, durableId);
        DaggerfallActorDefinition definition = _definitions.Actors.Values.Single(value => value.MobileId == selectedMobile);
        _ = DaggerfallWabbajack.RequireDefinition(_definitions, definition.Id.Value);
        if (oldDefinition.Team == "player-ally") definition = definition with { Team = "player-ally" };
        if (!_profile().MobileSprites.TryGetValue(selectedMobile, out var sprite))
            return new(DaggerfallWabbajackOutcome.UnavailableAppearance, durableId);
        DaggerfallCorruptionOrigin? origin = original.Actor.TryGet<DaggerfallCorruptionOrigin>(out var copiedFrom) ? copiedFrom : null;
        ActorPose pose = original.Pose;
        Track health = original.Stats.GetTrack(TrackId.Parse(oldDefinition.Combat.Health.Value));
        double wounds = health.Maximum.Value - health.Current;
        int level = definition.Level ?? 1;
        StatsComponent stats = _mechanics.CreateStats(definition, SpawnVitals(definition, level, durableId));
        // The replacement starts with its own maximum and retains the original's missing health.
        stats.GetTrack(TrackId.Parse(definition.Combat.Health.Value)).SetCurrent(
            stats.GetTrack(TrackId.Parse(definition.Combat.Health.Value)).Maximum.Value - wounds, clamp: true);
        _closeLoot(durableId);
        _ = _effects.CancelActorReferences(durableId);
        DestroyOwnedItems(durableId);
        _corpseLoot.Retire(durableId);
        Appearance.RetireActor(durableId);
        _actors.Entities.Destroy(ActorsState.Identity(durableId));
        ActorState replacement = DaggerfallActorFactory.CreateNonPlayerActor(_actors, durableId, definition, stats, pose);
        DaggerfallActorFactory.SetInstanceIdentity(replacement.Actor, DaggerfallActorInstanceResolver.Resolve(_definitions, definition, durableId));
        DaggerfallActorFactory.RegisterActorInventory(replacement, _inventoryStore);
        DaggerfallWabbajack.Restore(replacement.Actor, definition.Id.Value);
        if (origin is not null) replacement.Actor.Add(origin);
        GrantSpawnLoadout(replacement, definition);
        _definitionsByActor[durableId] = definition;
        if (_dynamicActors.ContainsKey(durableId)) _dynamicActors[durableId] = definition.Id;
        Appearance.AddActor(durableId, sprite, definition.MobileId);
        return new(DaggerfallWabbajackOutcome.Transformed, durableId, definition.Id.Value);
    }

    /// <summary>
    /// Promotes a live town guard NPC in place to an active city-watch combatant on the same durable entity:
    /// upgrades stats to levelled watch class stats, updates capability policies, faction, overlay archetype,
    /// Tier-2 render spec (<see cref="ActorVisualKind.DirectionalMobile"/> 146), appearance, and watch gear.
    /// </summary>
    internal long? PromoteToCityWatch(long actorId, bool grantEquipment = true, DaggerfallSiteAppearance? siteAppearance = null, DaggerfallGuardTierProfile? guardTier = null)
    {
        if (!_actors.TryGet(actorId, out ActorState? actor) || actor.IsDefeated)
            return null;
        return ApplyCityWatchPromotion(actor, grantEquipment, swapAppearance: true, _profile(), siteAppearance, guardTier);
    }

    /// <summary>
    /// Equips a live blood-feud kin civilian/static NPC with a usable melee combat action and combatant harm policy
    /// through the canonical roster owner while preserving their durable identity, NPC registry entry, and appearance.
    /// </summary>
    internal bool ArmVendettaKin(long actorId)
    {
        if (!_actors.TryGet(actorId, out ActorState? actor) || actor.IsDefeated)
            return false;
        if (!_definitionsByActor.TryGetValue(actorId, out DaggerfallActorDefinition? currentDef))
            return false;

        if (actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm) && !harm.IsCombatant)
            harm.Set(ActorHarmPolicyKind.Combatant);

        if (string.IsNullOrWhiteSpace(currentDef.ActionId))
        {
            _definitionsByActor[actorId] = currentDef with
            {
                ActionId = DaggerfallEncounterActors.ClassEquippedMeleeAction,
                Attacks = currentDef.Attacks.Count > 0 ? currentDef.Attacks : [new DaggerfallAttackRange(2, 6)],
            };
        }
        return true;
    }

    /// <summary>
    /// Restores a blood-feud kin NPC back to non-combatant status (live or persisted in <see cref="DaggerfallActorLedger"/>)
    /// when a truce is mediated or the blood feud is settled.
    /// </summary>
    internal void DisarmVendettaKin(long actorId)
    {
        if (_actors.TryGet(actorId, out ActorState? actor) && !actor.IsDefeated)
        {
            if (actor.Actor.TryGet<DaggerfallEnemyPerceptionMemory>(out DaggerfallEnemyPerceptionMemory? memory))
                memory.SetForcedHostile(false);
            actor.Pursuit.ForgetTarget();

            bool isStatic = _npcs.TryGet(actorId, out DaggerfallNpc? npc) && npc.Kind == DaggerfallNpcKind.Static;
            if (actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm))
                harm.Set(isStatic ? ActorHarmPolicyKind.Protected : ActorHarmPolicyKind.LawProtectedCivilian);

            if (_definitionsByActor.TryGetValue(actorId, out DaggerfallActorDefinition? currentDef)
                && currentDef.MobileId is null
                && string.Equals(currentDef.ActionId, DaggerfallEncounterActors.ClassEquippedMeleeAction, StringComparison.Ordinal))
            {
                _definitionsByActor[actorId] = currentDef with { ActionId = null, Attacks = [] };
            }
        }

        if (_actorLedger.TryGet(actorId, out ActorLedgerEntry? ledgerEntry)
            && ledgerEntry?.Combat is { ForcedHostile: true } combat)
        {
            ActorCombatStateDiff cleared = combat with { ForcedHostile = false };
            bool combatEmpty = cleared == new ActorCombatStateDiff();
            _actorLedger.Upsert(ledgerEntry with { Combat = combatEmpty ? null : cleared });
        }
    }

    private long ApplyCityWatchPromotion(ActorState actor, bool grantEquipment, bool swapAppearance,
        DaggerfallSiteProfile? siteProfile = null, DaggerfallSiteAppearance? siteAppearance = null, DaggerfallGuardTierProfile? guardTier = null)
    {
        long actorId = actor.DurableId;
        if (_definitionsByActor.TryGetValue(actorId, out DaggerfallActorDefinition? currentDef)
            && (currentDef.Capabilities.CityWatchArrest || currentDef.MobileId == 146)
            && actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? existingHarm)
            && existingHarm.IsCombatant)
        {
            return actorId;
        }

        DaggerfallActorDefinition baseWatch = _definitions.Actors.Values.Single(value => value.Capabilities.CityWatchArrest || value.MobileId == 146);
        int baseLevel = baseWatch.Level ?? _actors.Player.Progression.Level;
        int minOffset = guardTier?.MinimumLevelOffset ?? 3;
        int maxOffset = guardTier?.MaximumLevelOffset ?? 6;
        int spawnLevel = checked(baseLevel + (int)_random.DrawKeyed(new KeyedRngRequest(
            DaggerfallRandomKey.Seed, CombatRandomKey.EnemyScope,
            $"class-guard-level:{actorId}", minOffset, maxOffset)).Value);
        DaggerfallActorDefinition watchDef = DaggerfallEncounterActors.AtLevel(baseWatch, _definitions.Vocabulary, spawnLevel);

        StatsComponent watchStats = _mechanics.CreateStats(watchDef, SpawnVitals(watchDef, spawnLevel, actorId, guardTier?.HealthScale ?? 1d));
        actor.Actor.Replace(watchStats);
        if (actor.Actor.Has<DaggerfallRestoredStats>())
            actor.Actor.Remove<DaggerfallRestoredStats>();

        string? npcGender = _npcs.TryGet(actorId, out DaggerfallNpc? npc) ? npc.Appearance.Gender : null;
        DaggerfallSiteProfile activeProfile = siteProfile ?? _profile();
        ActorInstanceIdentity watchIdentity = DaggerfallActorInstanceResolver.Resolve(
            _definitions,
            watchDef,
            actorId,
            explicitGender: npcGender,
            explicitRace: npc?.Appearance.Race,
            explicitFaction: "city-watch",
            regionIndex: activeProfile.Site?.Region);
        DaggerfallActorFactory.SetInstanceIdentity(actor.Actor, watchIdentity);
        string gender = ActorGenderFormat.SpriteKey(watchIdentity.Gender);
        ActorVisualSpec priorSpec = actor.Actor.Get<ActorRenderComponent>().Spec;
        // The guard draws as the watch it becomes, in the watch definition's look, wearing the livery it wore.
        DaggerfallActorFactory.SetGender(actor.Actor, watchDef, gender);

        _definitionsByActor[actorId] = watchDef;
        if (_dynamicActors.ContainsKey(actorId))
            _dynamicActors[actorId] = watchDef.Id;

        ArchetypeProfile guardProfile = _definitions.People.RequireArchetype(DaggerfallArchetypeIds.Guard);
        actor.Actor.Get<ActorHarmPolicy>().Set(guardProfile.DefaultHarm);
        actor.Actor.Get<ActorInteractionPolicy>().Set(guardProfile.DefaultInteraction);
        actor.Actor.Get<FactionComponent>().SetCreatureFaction("city-watch");
        actor.Actor.Get<ActorOverlayComponent>().ArchetypeId = guardProfile.Id;
        if (actor.Actor.TryGet<WanderMemoryComponent>(out WanderMemoryComponent? wander))
            wander.MarkUnloaded();

        if (swapAppearance && watchDef.MobileId is int watchMobile
            && activeProfile.MobileSprites.TryGetValue(watchMobile, out NormalizedActorSprite? mobileSprite))
        {
            DaggerfallSiteAppearance appearance = siteAppearance ?? Appearance;
            appearance.RetireActor(actorId);
            appearance.AddActor(actorId, mobileSprite.ForGender(gender), watchMobile);
            if (priorSpec.Tint is { } preservedTint)
                appearance.SetActorTint(actorId, preservedTint);
        }

        if (grantEquipment && _actorInventories.EquipmentFor(actorId).Read().Assignments.Count == 0)
        {
            GrantSpawnLoadout(actor, watchDef);
            GrantStartingEquipment(actor, watchDef, guardTier);
        }

        return actorId;
    }

    private bool TryAdmitDirectionalMobileAppearance(DaggerfallSiteProfile profile, DaggerfallSiteAppearance appearance, long actorId)
    {
        if (!_actors.TryGet(actorId, out ActorState? actor)
            || !actor.Actor.TryGet<ActorRenderComponent>(out ActorRenderComponent? render)
            || render.Spec.Kind != ActorVisualKind.DirectionalMobile
            || render.Spec.MobileId is not int mobileId)
            return false;
        if (profile.MobileSprites.TryGetValue(mobileId, out NormalizedActorSprite? sprite))
        {
            string gender = actor.Actor.TryGet<DaggerfallActorGender>(out DaggerfallActorGender? resolvedGender)
                ? resolvedGender.Value
                : render.Spec.Gender ?? "unspecified";
            appearance.AddActor(actorId, sprite.ForGender(gender), mobileId);
        }
        return true;
    }

    /// <summary>
    /// Registers one actor from a published definition beyond the authored placements, with the
    /// same Mechanics binding an authored actor is constructed with: catalog stats, pursuit
    /// memory, managed inventory and equipment, definition loadout, and floor grounding.
    /// Returns the allocated durable identity, which the save persists and restore reuses.
    /// </summary>
    internal long Spawn(string definitionId, ActorPose pose, int? level = null, bool playerAllied = false, int spawnDistance = 0, bool passive = false, bool lairTruce = false, bool factionInfighting = false, DaggerfallGuardTierProfile? guardTier = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionId);
        DaggerfallActorDefinition definition = _definitions.RequireActor(new DaggerfallActorId(definitionId));
        if (definition.Capabilities.IsPlayer || definition.Kind == DaggerfallActorKinds.Player)
            throw new InvalidOperationException("The player actor is authored once; it cannot be spawned.");
        if (level is < 1) throw new ArgumentOutOfRangeException(nameof(level));
        if (spawnDistance is < 0 or > 6) throw new ArgumentOutOfRangeException(nameof(spawnDistance));
        // Class enemies level to the player the way the donor levels them; monsters carry their
        // own level. Every enemy skill starts from that level before caster school overrides.
        bool careerLeveled = definition.Capabilities.Scaling == ActorScalingMode.CareerLeveled
            || (definition.TemplateId is null && definition.Kind == DaggerfallActorKinds.EnemyClass);
        int spawnLevel = level ?? definition.Level ?? (careerLeveled ? _actors.Player.Progression.Level : 1);
        DurableIdentityReference identity = _identities.Allocate(DurableIdentityKind.Actor);
        long durableId = checked((long)identity.Value);
        bool isCityWatch = definition.Capabilities.CityWatchArrest || (definition.TemplateId is null && definition.Kind == DaggerfallActorKinds.EnemyClass && definition.MobileId == 146);
        if (isCityWatch)
        {
            int minOffset = guardTier?.MinimumLevelOffset ?? 3;
            int maxOffset = guardTier?.MaximumLevelOffset ?? 6;
            spawnLevel = checked(spawnLevel + (int)_random.DrawKeyed(new KeyedRngRequest(DaggerfallRandomKey.Seed, CombatRandomKey.EnemyScope,
                $"class-guard-level:{durableId}", minOffset, maxOffset)).Value);
        }
        DaggerfallActorDefinition spawnedDefinition = DaggerfallEncounterActors.AtLevel(definition, _definitions.Vocabulary, spawnLevel);
        if (playerAllied) spawnedDefinition = spawnedDefinition with { Team = "player-ally" };
        bool registered = false;
        try
        {
            ActorState actor = DaggerfallActorFactory.CreateNonPlayerActor(_actors, durableId, spawnedDefinition,
                _mechanics.CreateStats(spawnedDefinition, SpawnVitals(spawnedDefinition, spawnLevel, durableId, isCityWatch ? guardTier?.HealthScale ?? 1d : 1d)),
                pose);
            DaggerfallEnemyPerceptionMemory memory = actor.Actor.Get<DaggerfallEnemyPerceptionMemory>();
            memory.SpawnDistance = spawnDistance;
            memory.Passive = passive;
            memory.LairTruce = lairTruce;
            memory.FactionInfighting = factionInfighting;
            DaggerfallActorFactory.RegisterActorInventory(actor, _inventoryStore);
            GrantSpawnLoadout(actor, spawnedDefinition);
            GrantStartingEquipment(actor, spawnedDefinition, isCityWatch ? guardTier : null);
            ActorInstanceIdentity instanceIdentity = DaggerfallActorInstanceResolver.Resolve(
                _definitions,
                spawnedDefinition,
                durableId,
                explicitFaction: playerAllied ? "player-ally" : null,
                regionIndex: _profile().Site?.Region);
            DaggerfallActorFactory.SetInstanceIdentity(actor.Actor, instanceIdentity);
            string resolvedGender = ActorGenderFormat.SpriteKey(instanceIdentity.Gender);
            DaggerfallActorFactory.SetGender(actor.Actor, spawnedDefinition, resolvedGender);
            if (spawnedDefinition.MobileId is int mobileId)
            {
                if (!_profile().MobileSprites.TryGetValue(mobileId, out NormalizedActorSprite? sprite))
                    throw new InvalidOperationException($"Spawned actor '{spawnedDefinition.Id.Value}' has no admitted mobile {mobileId} presentation.");
                Appearance.AddActor(durableId, sprite.ForGender(resolvedGender), mobileId);
            }
            actor.Actor.Add(new ActorOriginComponent(
                ActorOrigin.MintedActor(spawnedDefinition.Id.Value, spawnLevel, gender: resolvedGender),
                pose.Position, pose.HeadingYawRadians));
            _definitionsByActor.Add(durableId, spawnedDefinition);
            _dynamicActors.Add(durableId, spawnedDefinition.Id);
            registered = true;
            Settle(actor, definition);
            return durableId;
        }
        catch
        {
            if (registered)
            {
                _definitionsByActor.Remove(durableId);
                _dynamicActors.Remove(durableId);
            }

            _actors.Entities.Destroy(identity);
            _identities.Remove(identity);
            throw;
        }
    }

    /// <summary>
    /// Retires one spawned actor: definition and appearance references drop, an open loot
    /// container for the actor closes, owned unique items
    /// are destroyed with their identities tombstoned, the corpse container goes with the actor,
    /// and the identity stays tombstoned so removal remains distinguishable from never-loaded.
    /// Authored placement actors belong to the selected content and cannot retire; the player
    /// can never retire. The actor's inventory and equipment registrations, and its corpse
    /// container's, leave the shared inventory store with it.
    /// </summary>
    internal HashSet<long> BanishedActors { get; } = [];
    internal event Action<long>? ActorRetired;

    internal void Banish(long durableId)
    {
        if (!_actors.TryGet(durableId, out var actor) || actor.IsDefeated) return;
        RemoveQuestActor(durableId);
    }

    /// <summary>Banishes every monster and enemy-class actor, as a vampire's awakening leaves none behind.</summary>
    internal void BanishHostiles()
    {
        foreach (long id in _definitionsByActor.Where(pair => pair.Key != DaggerfallActorIdentity.PlayerEntityId
            && (pair.Value.Capabilities.IsCombatEncounter || (pair.Value.TemplateId is null && pair.Value.Kind is DaggerfallActorKinds.Monster or DaggerfallActorKinds.EnemyClass))).Select(pair => pair.Key).ToArray()) Banish(id);
    }

    /// <summary>Explicit quest removal also removes a defeated actor and its corpse, without inventing a death.</summary>
    internal void RemoveQuestActor(long durableId)
    {
        if (_dynamicActors.ContainsKey(durableId)) { Retire(durableId); return; }
        if (durableId == DaggerfallActorIdentity.PlayerEntityId) throw new InvalidOperationException("The player cannot be removed by a quest foe action.");
        if (!_actors.TryGet(durableId, out _)) throw new InvalidOperationException($"Quest actor {durableId} is not materialized.");
        _definitionsByActor.Remove(durableId);
        Appearance.RetireActor(durableId);
        _closeLoot(durableId);
        _effects.CancelActorReferences(durableId);
        DestroyOwnedItems(durableId);
        _corpseLoot.Retire(durableId);
        _actors.Entities.Destroy(ActorsState.Identity(durableId));
        BanishedActors.Add(durableId);
        _actorLedger.MarkRemoved(durableId, ActorOrigin.FixedPlacement(_profile().ProfileKey, durableId));
        _actorLedger.StripDetachedEffectsOf(durableId);
        ActorRetired?.Invoke(durableId);
    }

    internal void Retire(long durableId)
    {
        if (durableId == DaggerfallActorIdentity.PlayerEntityId)
            throw new InvalidOperationException("The player actor cannot be retired.");
        if (durableId <= 0) throw new ArgumentOutOfRangeException(nameof(durableId));
        bool wasDynamic = _dynamicActors.Remove(durableId, out _);
        ActorOriginComponent? detOriginComp = null;
        bool isDeterministic = !wasDynamic
            && _actors.TryGet(durableId, out ActorState? detActor)
            && detActor.Actor.TryGet<ActorOriginComponent>(out detOriginComp)
            && !detOriginComp.Origin.IsFixedPlacement
            && detOriginComp.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual;
        if (!wasDynamic && !isDeterministic)
        {
            if (_actors.TryGet(durableId, out _))
                throw new InvalidOperationException($"Authored actor {durableId} belongs to the selected content and cannot be retired; only spawned actors retire.");
            DurableIdentityClassification classification = _identities.Classify(new DurableIdentityReference(DurableIdentityKind.Actor, checked((ulong)durableId)));
            throw new InvalidOperationException($"Actor {durableId} is {classification}; only a live spawned actor can be retired.");
        }

        ActorOrigin? deterministicOrigin = isDeterministic ? detOriginComp?.Origin : null;
        ActorPersonComponent? retiringPerson = _actors.TryGet(durableId, out ActorState? retiringActor)
            && retiringActor.Actor.TryGet<ActorPersonComponent>(out ActorPersonComponent? pc)
            ? pc
            : null;
        ActorOrigin? personOrigin = deterministicOrigin
            ?? (retiringActor is not null && retiringActor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? anyOc)
                ? anyOc.Origin
                : null);
        _definitionsByActor.Remove(durableId);
        Appearance.RetireActor(durableId);
        _closeLoot(durableId);
        _ = _effects.CancelActorReferences(durableId);
        DestroyOwnedItems(durableId);
        _corpseLoot.Retire(durableId);
        _actors.Entities.Destroy(ActorsState.Identity(durableId));
        if (wasDynamic)
            _identities.Remove(new DurableIdentityReference(DurableIdentityKind.Actor, checked((ulong)durableId)));
        if (retiringPerson is not null)
        {
            _actorLedger.TryGet(durableId, out ActorLedgerEntry? priorPerson);
            ActorOrigin resolvedOrigin = personOrigin
                ?? priorPerson?.Origin
                ?? ActorOrigin.MintedActor(
                    retiringPerson.Snapshot.Kind == DaggerfallNpcKind.Civilian ? DaggerfallActorKinds.Civilian : DaggerfallActorKinds.StaticNpc,
                    gender: retiringPerson.Snapshot.Appearance.Gender);
            ActorSocialDiff removedSocial = ActorSocialDiff.FromNpc(
                retiringPerson.Snapshot with { Presence = DaggerfallNpcPresence.Removed }, priorPerson?.Social);
            _actorLedger.MarkRemoved(durableId, resolvedOrigin, removedSocial);
        }
        else if (isDeterministic && deterministicOrigin is not null)
        {
            _actorLedger.MarkRemoved(durableId, deterministicOrigin);
        }
        else
        {
            _actorLedger.Remove(durableId);
        }
        _actorLedger.StripDetachedEffectsOf(durableId);
        ActorRetired?.Invoke(durableId);
    }

    /// <summary>
    /// Materializes one registered NPC (civilian, static, or questor) at an explicit world pose as a canonical
    /// active-scene actor carrying real stats, faction, capability policies, and Tier-2 render component.
    /// </summary>
    internal long MaterializeCivilian(DaggerfallNpc npc, ActorPose pose)
    {
        ArgumentNullException.ThrowIfNull(npc);
        long npcId = npc.DurableId;
        DurableIdentityReference identity = ActorsState.Identity(npcId);
        if (_identities.Classify(identity) != DurableIdentityClassification.Live)
            throw new InvalidOperationException($"NPC {npcId} does not own a live actor identity.");

        ActorState actor = DaggerfallActorFactory.CreateCivilianActor(_mechanics, _actors, _inventoryStore, npc, pose, _definitions, out DaggerfallActorDefinition definition);
        actor.Actor.Add(new ActorOriginComponent(
            ActorOrigin.MintedActor(definition.Id.Value, gender: npc.Appearance.Gender),
            pose.Position, pose.HeadingYawRadians));
        try
        {
            if (!_definitionsByActor.TryAdd(npcId, definition))
                throw new InvalidOperationException($"NPC {npcId} already has a runtime actor definition.");
            if (!_dynamicActors.TryAdd(npcId, definition.Id))
                throw new InvalidOperationException($"NPC {npcId} already has a runtime actor binding.");
            GrantInitialLoadout(actor, definition);
            return actor.DurableId;
        }
        catch
        {
            _definitionsByActor.Remove(npcId);
            _dynamicActors.Remove(npcId);
            _actors.Entities.Destroy(identity);
            throw;
        }
    }

    /// <summary>
    /// Materializes or moves a questor as a real canonical <see cref="ActorState"/> in <c>EntityStore</c> with its
    /// billboard admitted through <see cref="DaggerfallSiteAppearance"/>, replacing the legacy <c>DaggerfallNpcProjection</c>.
    /// </summary>
    internal long MaterializeQuestor(DaggerfallNpc npc, DaggerfallSiteProfile site, ActorPose pose,
        NormalizedBillboardSprite sprite, DaggerfallSiteAppearance? siteAppearance = null)
    {
        ArgumentNullException.ThrowIfNull(npc);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(sprite);
        DaggerfallSiteAppearance appearance = siteAppearance ?? _appearance();
        long id = npc.DurableId;
        bool created = false;
        try
        {
            if (_actors.TryGet(id, out ActorState? existing))
            {
                existing.ApplyPose(pose);
            }
            else
            {
                MaterializeCivilian(npc, pose);
                created = true;
            }
            appearance.AdmitActor(id, sprite.Standing((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord)));
            return id;
        }
        catch
        {
            if (created) UnloadActor(id, siteAppearance);
            throw;
        }
    }

    /// <summary>
    /// Reconciles active-scene questors against the active profile and escort party status: materializes active
    /// questors for the loaded site as real <see cref="ActorState"/>s and unloads questors that are hidden, removed,
    /// off-site, or currently <see cref="ActorLocationKind.WithParty"/> (HUD escort).
    /// </summary>
    internal void ReconcileQuestActors(DaggerfallSiteProfile active, DaggerfallSiteAppearance appearance, bool locationLoaded,
        Func<WorldPoint, WorldPoint> profileToLocal, Func<long, bool>? isWithParty = null,
        Func<WorldPoint, WorldPoint>? localToProfile = null)
    {
        ArgumentNullException.ThrowIfNull(active);
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(profileToLocal);

        Dictionary<long, DaggerfallNpc> shouldBeLive = _npcs.All
            .Where(npc => locationLoaded
                && npc.Kind == DaggerfallNpcKind.Questor
                && npc.Profile == active.ProfileKey
                && _npcs.IsGameplayActive(npc.DurableId)
                && isWithParty?.Invoke(npc.DurableId) != true)
            .ToDictionary(npc => npc.DurableId);

        foreach (ActorState actor in _actors.All.ToArray())
        {
            if (actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? overlay) && overlay.IsQuestor)
            {
                if (!shouldBeLive.ContainsKey(actor.DurableId))
                {
                    if (_npcs.TryGet(actor.DurableId, out DaggerfallNpc? npc)
                        && npc.Profile is { } npcProfile
                        && npc.Presence != DaggerfallNpcPresence.Removed
                        && isWithParty?.Invoke(actor.DurableId) != true
                        && npc.X is null)
                    {
                        _npcs.Place(npc.DurableId, npcProfile, localToProfile?.Invoke(actor.Position) ?? actor.Position);
                    }
                    UnloadActor(actor.DurableId, appearance);
                }
                continue;
            }
            if (_npcs.TryGet(actor.DurableId, out DaggerfallNpc? worldNpc)
                && (worldNpc.Presence == DaggerfallNpcPresence.Removed || isWithParty?.Invoke(actor.DurableId) == true))
            {
                UnloadActor(actor.DurableId, appearance);
            }
        }

        foreach (DaggerfallNpc npc in shouldBeLive.Values.OrderBy(value => value.DurableId))
        {
            if (_actors.TryGet(npc.DurableId, out _))
            {
                if (!appearance.HasActor(npc.DurableId)
                    && active.BillboardSprites.TryGetValue((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord), out NormalizedBillboardSprite? existingSprite))
                    appearance.AdmitActor(npc.DurableId, existingSprite.Standing((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord)));
                continue;
            }
            if (npc.X is not float x || npc.Y is not float y || npc.Z is not float z)
                throw new InvalidOperationException($"Placed NPC {npc.DurableId} has no profile position.");
            if (!active.BillboardSprites.TryGetValue((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord), out NormalizedBillboardSprite? sprite))
                throw new NotSupportedException($"NPC {npc.DurableId} has no published billboard {npc.Appearance.BillboardArchive}/{npc.Appearance.BillboardRecord} at '{active.ProfileKey.LogicalId}'.");
            MaterializeQuestor(npc, active, new ActorPose(profileToLocal(new(x, y, z)), 0f), sprite, appearance);
            _npcs.ReleasePose(npc.DurableId);
        }
    }

    /// <summary>
    /// Three-step deterministic scene admission for published source people and relocated ledger actors:
    /// Step 1 admits home <see cref="ActorOriginKind.SeededSlot"/> placements unless suppressed in <see cref="DaggerfallActorLedger"/>
    /// (relocated, <c>WithParty</c>, <c>OnOverlandBand</c>, <c>OffStage</c>, or <c>Removed</c>), hydrating any sparse deltas;
    /// Step 2 admits inbound relocated <see cref="ActorOriginKind.SeededSlot"/> / <see cref="ActorOriginKind.CastIndividual"/>
    /// entries whose ledger location names <paramref name="profile"/>.
    /// </summary>
    internal void MaterializeStaticNpcs(DaggerfallSiteProfile profile, DaggerfallSiteAppearance? siteAppearance = null, Vector3 translation = default)
    {
        DaggerfallSiteAppearance appearance = siteAppearance ?? _appearance();
        if (profile.StaticNpcs.Count > 0)
        {
            DaggerfallSiteId site = profile.Site!.Value;
            DaggerfallSiteRecord location = _definitions.Locations.Records.Single(location => location.Id == site);
            DaggerfallNpcSite binding = new(site.Region, location.Name,
                profile.InteriorBuilding is { } building ? $"{building.BlockX}/{building.BlockY}/{building.Building.Index}" : string.Empty,
                profile.ProfileKey.LogicalId);
            IReadOnlySet<long>? scheduledAway = _getSuppressedStaticSlots?.Invoke(profile);
            List<long> batch = [];
            try
            {
                foreach (DaggerfallStaticNpcPlacement placement in profile.StaticNpcs)
                {
                    if (!string.IsNullOrWhiteSpace(placement.CastId)
                        && _definitions.TryGetCastOrNoble(placement.CastId, out DaggerfallCastIndividualDefinition? explicitCast)
                        && explicitCast is not null)
                    {
                        long? castId = MaterializeCastIndividual(explicitCast.Id, profile, placement.Position, appearance, translation, placement);
                        if (castId is long admittedCastId) batch.Add(admittedCastId);
                        continue;
                    }
                    if (placement.Appearance.FactionId > 0
                        && _definitions.TryGetCastOrNobleByFaction(placement.Appearance.FactionId, out DaggerfallCastIndividualDefinition? cast)
                        && cast is not null)
                    {
                        long? castId = MaterializeCastIndividual(cast.Id, profile, placement.Position, appearance, translation, placement);
                        if (castId is long admittedCastId) batch.Add(admittedCastId);
                        continue;
                    }

                    string slotKey = $"{profile.ProfileKey.LogicalId}/{placement.Id}";
                    long id = DaggerfallPeopleSlots.SeededSlotIdentity(site, slotKey);
                    // Step 1: suppress home slot if ledger relocated, WithParty-attached, off-staged, removed,
                    // or currently away at another building on an active schedule (zero duplicate bodies).
                    if (_actorLedger.IsHomeSlotSuppressed(id, profile.ProfileKey)
                        || BanishedActors.Contains(id)
                        || scheduledAway?.Contains(id) == true)
                        continue;

                    _npcs.RegisterDeterministic(id, DaggerfallNpcKind.Static, placement.Id, binding,
                        placement.Appearance, placement.Role, placement.Services, homeProfile: profile.ProfileKey,
                        familyId: placement.FamilyId);
                    DaggerfallNpc npc = _npcs.Require(id);
                    if (npc.Presence != DaggerfallNpcPresence.Active) continue;
                    bool created = false;
                    try
                    {
                        if (!_actors.TryGet(id, out ActorState? actor))
                        {
                            actor = MaterializeDeterministicNpc(npc,
                                ActorOrigin.Seeded(profile.ProfileKey, placement.Id, placement.SpawnerId, placement.Harm, placement.Interaction),
                                placement.Position, translation, _actorLedger.TryGet(id, out ActorLedgerEntry? delta) ? delta : null,
                                siteProfile: profile, staticPlacement: placement, baselineFamilyId: placement.FamilyId);
                            created = true;
                        }
                        if (!TryAdmitDirectionalMobileAppearance(profile, appearance, id))
                            appearance.AdmitActor(id, placement.Sprite);
                        _npcs.Bind(id, profile.ProfileKey);
                        batch.Add(id);
                    }
                    catch
                    {
                        if (created || _actors.TryGet(id, out _) || _dynamicActors.ContainsKey(id))
                            batch.Add(id);
                        throw;
                    }
                }
            }
            catch
            {
                foreach (long id in batch.Distinct().Reverse())
                {
                    _npcs.Unplace(id);
                    UnloadActor(id, siteAppearance);
                }
                throw;
            }
        }

        // Step 1b: materialize deterministic tavern/guildhall party-hire recruit from authored party-hire specs (#11101),
        // and the sellswords the seats' deals send there (#11223): each while its deal lasts, or while one hired here holds
        // their contract.
        if (profile.ProfileKind == DaggerfallWorldProfileKind.Interior && profile.InteriorBuilding is { } hireHall && profile.Site is { } hireSite)
        {
            if (ResolveInteriorPartyHireSpecId(hireHall) is { } ownSpec)
                MaterializeInteriorPartyHireRecruit(profile, appearance, translation, ownSpec, $"party-hire/{ownSpec}", place: 0);
            IReadOnlyList<string> sent = _sellswordsAt(hireSite.Region, hireHall);
            string[] sellswords = [.. _definitions.BoardSeats.All.Select(seat => seat.Sellswords).OfType<string>().Distinct(StringComparer.Ordinal)];
            for (int index = 0; index < sellswords.Length; index++)
            {
                string slot = $"{DealRecruitSlotPrefix}{sellswords[index]}";
                if (sent.Contains(sellswords[index], StringComparer.Ordinal)
                    || _actorLedger.TryGet(DaggerfallPeopleSlots.SeededSlotIdentity(hireSite, $"{profile.ProfileKey.LogicalId}/{slot}"), out ActorLedgerEntry? hired)
                        && hired?.PartyContract is not null)
                    MaterializeInteriorPartyHireRecruit(profile, appearance, translation, sellswords[index], slot, place: index + 1);
            }
        }

        // Step 2: materialize any inbound relocated SeededSlot or CastIndividual ledger entries at this profile.
        MaterializeRelocatedLedgerActors(profile, appearance, translation);
    }

    /// <summary>
    /// Places the recruit of party-hire spec <paramref name="specId"/> in slot <paramref name="recruitSlotId"/> of the active
    /// interior, standing beside its first static person: the hall's own recruit at <paramref name="place"/> 0, and a deal's
    /// sellswords on the other side and further along.
    /// </summary>
    private void MaterializeInteriorPartyHireRecruit(DaggerfallSiteProfile profile, DaggerfallSiteAppearance appearance, Vector3 translation,
        string specId, string recruitSlotId, int place)
    {
        if (profile.InteriorBuilding is not { } interior
            || profile.Site is not { } site
            || profile.BillboardSprites.Count == 0
            || !_definitions.ActorCatalog.Specs.TryGetValue(specId, out DaggerfallActorSpawnerSpec? spec)
            || spec.Family != ActorSpawnerFamily.PartyHire)
            return;

        string slotKey = $"{profile.ProfileKey.LogicalId}/{recruitSlotId}";
        long recruitId = DaggerfallPeopleSlots.SeededSlotIdentity(site, slotKey);
        if (_actorLedger.IsHomeSlotSuppressed(recruitId, profile.ProfileKey)
            || BanishedActors.Contains(recruitId)
            || _actors.TryGet(recruitId, out _))
            return;

        ulong seed = StableHash.NonZeroFnv1a64($"party-hire-recruit:{site.Region}:{site.Index}:{profile.ProfileKey.LogicalId}:{spec.Id}");
        IReadOnlyList<DaggerfallPeoplePoolEntry> pool = spec.DefaultPool ?? [];
        DaggerfallPeoplePoolEntry? chosenPool = null;
        DaggerfallPeoplePoolEntry[] admittedPool = [.. pool.Where(entry => profile.BillboardSprites.ContainsKey((entry.Archive, entry.Record)))];
        if (admittedPool.Length > 0)
            chosenPool = admittedPool[(int)(seed % (ulong)admittedPool.Length)];
        else if (pool.Count > 0)
            chosenPool = pool[(int)(seed % (ulong)pool.Count)];

        (int archive, int record) spriteKey = chosenPool is { } chosen && profile.BillboardSprites.ContainsKey((chosen.Archive, chosen.Record))
            ? (chosen.Archive, chosen.Record)
            : profile.BillboardSprites.Keys.First();
        string gender = chosenPool?.Gender is "Male" or "Female" ? chosenPool.Gender : "Male";
        string race = spec.Race ?? (_definitions.BuildingNames.TryGetNameBank(site.Region, out int bank) && bank != 0 ? "redguard" : "breton");
        int factionId = interior.FactionId != 0
            ? interior.FactionId
            : spec.HireTerms?.GuildFactionId
                ?? DaggerfallPeopleSlots.ResolveRegionalPeopleFaction(_definitions.Factions, site.Region)?.Id
                ?? 0;
        int nameSeed = unchecked((int)(seed & 0x7FFF_FFFFUL));
        if (nameSeed == 0) nameSeed = 1;

        DaggerfallSiteRecord location = _definitions.Locations.Records.Single(record => record.Id == site);
        DaggerfallNpcSite binding = new(site.Region, location.Name,
            $"{interior.BlockX}/{interior.BlockY}/{interior.Building.Index}", profile.ProfileKey.LogicalId);
        DaggerfallNpcAppearance look = new(race, gender, spriteKey.archive, spriteKey.record, nameSeed, factionId);
        _npcs.RegisterDeterministic(recruitId, DaggerfallNpcKind.Static, recruitSlotId, binding,
            look, spec.Role ?? spec.DisplayName, ["talk"], homeProfile: profile.ProfileKey);
        DaggerfallNpc npc = _npcs.Require(recruitId);
        if (npc.Presence != DaggerfallNpcPresence.Active) return;

        float side = place % 2 == 0 ? 1.35f : -1.35f;
        float along = 0.75f * (1 + place / 2);
        WorldPoint basePos = profile.StaticNpcs.Count > 0
            ? new WorldPoint(profile.StaticNpcs[0].Position.X + side, profile.StaticNpcs[0].Position.Y, profile.StaticNpcs[0].Position.Z + along)
            : profile.Project.PlayerPosition is { } pp
                ? new WorldPoint(pp.X + side, pp.Y, pp.Z + along)
                : default;
        ActorLedgerEntry? delta = _actorLedger.TryGet(recruitId, out ActorLedgerEntry? savedDelta) ? savedDelta : null;
        // Interior collision is admitted synchronously before MaterializeStaticNpcs on site transitions, so probe
        // immediately whenever possible; only defer if collision is not yet live (startup or deferred arrival).
        ActorPose? clearPose = delta?.Pose is null
            ? TryFindInteriorPartyHirePose(profile, translation, side, along, recruitId, spec.Id)
            : null;
        WorldPoint placedProfilePos = clearPose is { } resolved
            ? DaggerfallSceneOrigin.Shift(resolved.Position, -translation)
            : basePos;
        ActorOrigin origin = ActorOrigin.Seeded(profile.ProfileKey, recruitSlotId, spec.Id,
            ActorHarmPolicyKind.LawProtectedCivilian, spec.Interaction);
        ActorState materialized = MaterializeDeterministicNpc(npc, origin, placedProfilePos, translation,
            delta, siteProfile: profile);
        if (clearPose is { } settled)
            materialized.ApplyPose(settled);
        else if (delta?.Pose is null && _placement is not null)
        {
            if (_grounding.FloorPending())
                _grounding.PlaceWhenReady(materialized, live => RelocateInteriorPartyHireIfClear(live, profile, translation, side, along, spec.Id));
            else if (!_startupSettled)
                _pendingHirePlacements.Add((recruitId, profile, translation, side, along, spec.Id));
        }
        if (!TryAdmitDirectionalMobileAppearance(profile, appearance, recruitId)
            && profile.BillboardSprites.TryGetValue(spriteKey, out NormalizedBillboardSprite? billboard))
        {
            appearance.AdmitActor(recruitId, billboard.Standing(spriteKey));
        }
        _npcs.Bind(recruitId, profile.ProfileKey);
    }

    private ActorPose? TryFindInteriorPartyHirePose(DaggerfallSiteProfile profile, Vector3 translation,
        float preferredSide, float preferredAlong, long recruitId, string? definitionId)
    {
        if (_placement is null) return null;
        WorldPoint[] primaryAnchors = [.. profile.StaticNpcs.Select(npc => DaggerfallSceneOrigin.Shift(npc.Position, translation))];
        WorldPoint? entranceProfile = profile.Project.PlayerPosition
            ?? (profile.Anchors.TryGetValue(DaggerfallLocationAssembly.StartAnchor, out DaggerfallSiteAnchor? start) ? start.Position : null);
        WorldPoint? entrance = entranceProfile is { } ep ? DaggerfallSceneOrigin.Shift(ep, translation) : null;
        return _placement.FindClearStandingNear(
            primaryAnchors,
            entrance,
            preferredSide,
            preferredAlong,
            moving: new HashSet<long> { recruitId },
            avoidEntrance: entrance,
            definitionId: definitionId);
    }

    private void RelocateInteriorPartyHireIfClear(ActorState actor, DaggerfallSiteProfile profile, Vector3 translation,
        float preferredSide, float preferredAlong, string? definitionId)
    {
        if (TryFindInteriorPartyHirePose(profile, translation, preferredSide, preferredAlong, actor.DurableId, definitionId) is not { } found)
            return;
        actor.ApplyPose(found);
        if (actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? origin))
            origin.SetBaselinePose(DaggerfallSceneOrigin.Shift(found.Position, -translation));
    }

    private string? ResolveInteriorPartyHireSpecId(DaggerfallInteriorBuilding interior)
    {
        if (interior.BuildingType == 15)
            return "hire-road-guard";
        if (interior.BuildingType == 11)
        {
            if (interior.FactionId == 40)
                return "hire-battle-mage";
            if (interior.FactionId == 41)
                return "hire-knight-retainer";
            if (_definitions.Factions.Factions.TryGetValue(interior.FactionId, out DaggerfallFactionDefinition? faction)
                && (faction.GuildGroup == 9 || faction.Type == 10 || StringComparer.Ordinal.Equals(faction.TypeName, "KnightlyGuard")))
                return "hire-knight-retainer";
        }
        return null;
    }

    /// <summary>
    /// Applies a contracted <c>party-hire</c> spawner spec's shared combat template, <c>player-ally</c> team, and
    /// <see cref="ActorHarmPolicyKind.Combatant"/> harm policy to a staged companion so recruits fight and persist
    /// through their authored template without a separate retainer stat table (#11101).
    /// </summary>
    internal void ApplyPartyHireSpec(long actorId, string? spawnerId, bool grantEquipment = true)
    {
        if (!_actors.TryGet(actorId, out ActorState? actor) || actor.IsDefeated)
            return;

        string resolvedSpecId = !string.IsNullOrWhiteSpace(spawnerId)
            && _definitions.ActorCatalog.Specs.ContainsKey(spawnerId)
                ? spawnerId
                : "hire-road-guard";
        if (!_definitions.ActorCatalog.Specs.TryGetValue(resolvedSpecId, out DaggerfallActorSpawnerSpec? spec)
            || spec.Family != ActorSpawnerFamily.PartyHire)
            return;

        DaggerfallActorDefinition specDef = _definitions.RequireActor(new DaggerfallActorId(spec.Id));
        actor.Actor.Get<ActorHarmPolicy>().Set(spec.Harm);
        actor.Actor.Get<FactionComponent>().SetTeamOverride(spec.Team ?? "player-ally");
        if (actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? overlay))
            overlay.ArchetypeId = spec.TemplateId;
        if (actor.Actor.TryGet<DaggerfallEnemyPerceptionMemory>(out DaggerfallEnemyPerceptionMemory? memory))
        {
            memory.SetForcedHostile(false);
            memory.LairTruce = false;
        }

        if (_definitionsByActor.TryGetValue(actorId, out DaggerfallActorDefinition? current))
        {
            _definitionsByActor[actorId] = current with
            {
                Stats = specDef.Stats,
                Health = specDef.Health,
                Armor = specDef.Armor,
                HitPointsPerLevel = specDef.HitPointsPerLevel,
                Attacks = specDef.Attacks,
                Team = specDef.Team ?? "player-ally",
                MinimumMaterial = specDef.MinimumMaterial,
                Level = specDef.Level ?? current.Level,
                Weight = specDef.Weight ?? current.Weight,
                ActionId = specDef.ActionId ?? current.ActionId,
                Loadout = specDef.Loadout.Count > 0 ? specDef.Loadout : current.Loadout,
                Career = specDef.Career ?? current.Career,
                TemplateId = specDef.TemplateId,
                SpawnerId = specDef.SpawnerId,
                Capabilities = specDef.Capabilities,
                DefaultHarm = spec.Harm,
                DefaultInteraction = spec.Interaction,
                SpellPolicy = specDef.SpellPolicy,
                Spells = specDef.Spells,
            };
        }
        else
        {
            _definitionsByActor[actorId] = specDef;
        }

        // Apply the shared combat template's live attributes, skills, and vitals to StatsComponent while preserving any saved wound/depletion delta (#11101).
        foreach ((DaggerfallStatId statKey, int targetValue) in specDef.Stats.Values)
        {
            StatId statId = StatId.Parse(statKey.Value);
            if (actor.Stats.Stats.TryGetValue(statId, out Stat? stat))
                stat.BaseValue = targetValue;
        }
        ArchetypeProfile? templateProfile = _definitions.People.Archetypes.TryGetValue(spec.TemplateId, out ArchetypeProfile? foundProfile)
            ? foundProfile
            : null;
        Track health = actor.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value));
        double wound = Math.Max(0d, health.Maximum.Value - health.Current);
        double targetHealthMax = templateProfile is not null
            ? Math.Max(templateProfile.RollDeterministicHealth(actorId), Math.Max(specDef.Health.Minimum, 25))
            : Math.Max(specDef.Health.Minimum, 25);
        if (Math.Abs(health.Maximum.BaseValue - targetHealthMax) > 1e-6d && health.Maximum.BaseValue < targetHealthMax)
        {
            health.Maximum.BaseValue = targetHealthMax;
            health.SetCurrent(Math.Clamp(health.Maximum.Value - wound, 1d, health.Maximum.Value));
        }
        if (templateProfile is not null)
        {
            ApplyTemplateTrackMaximum(actor.Stats, DaggerfallMechanicsIds.Fatigue.Value, templateProfile.Fatigue);
            ApplyTemplateTrackMaximum(actor.Stats, DaggerfallMechanicsIds.Magicka.Value, templateProfile.Magicka);
        }

        // Equip starting combat gear from the shared class template if the companion has no equipped gear yet (#11105).
        if (!grantEquipment)
            return;
        MechanicsInventoryCoordinator? companionInventory = _actorInventories.InventoryFor(actorId);
        MechanicsEquipmentCoordinator? companionEquipment = _actorInventories.EquipmentFor(actorId);
        if (companionInventory is not null
            && companionEquipment is not null
            && companionEquipment.Read().Assignments.Count == 0
            && ResolveClassEquipmentMobileId(spec.TemplateId) is int classMobileId)
        {
            string gender = actor.Actor.TryGet<DaggerfallActorGender>(out DaggerfallActorGender? resolvedGender)
                && string.Equals(resolvedGender.Value, "female", StringComparison.OrdinalIgnoreCase)
                ? "female"
                : "male";
            DaggerfallClassEnemyEquipmentPolicy.Equip(_definitions, _random, _itemInstances, _uniqueItems,
                companionInventory, companionEquipment, actorId, classMobileId,
                Math.Max(1, _actors.Player.Progression.Level), _character.Identity.RaceId, gender);
            if (specDef.Capabilities.PrefersRanged)
            {
                DaggerfallClassEnemyEquipmentPolicy.GrantRangedLoadout(_definitions, _random, _itemInstances, _uniqueItems,
                    companionInventory, companionEquipment, actorId, classMobileId,
                    Math.Max(1, _actors.Player.Progression.Level), _character.Identity.RaceId, gender);
            }
        }
    }

    private static void ApplyTemplateTrackMaximum(StatsComponent stats, string trackKey, int targetMaximum)
    {
        TrackId id = TrackId.Parse(trackKey);
        if (!stats.Tracks.TryGetValue(id, out Track? track))
            return;
        double spent = Math.Max(0d, track.Maximum.Value - track.Current);
        if (track.Maximum.BaseValue < targetMaximum)
        {
            track.Maximum.BaseValue = targetMaximum;
            track.SetCurrent(Math.Clamp(track.Maximum.Value - spent, 0d, track.Maximum.Value));
        }
    }

    private int? ResolveClassEquipmentMobileId(string templateId)
    {
        foreach (DaggerfallActorSpawnerSpec candidate in _definitions.ActorCatalog.Specs.Values)
        {
            if (string.Equals(candidate.TemplateId, templateId, StringComparison.Ordinal)
                && candidate.ClassicBinding is { } binding)
                return binding.MobileId;
        }
        return null;
    }

    /// <summary>Clears active <c>party-hire</c> combat/team promotion when a hire is dismissed, deserts, or betrays the player.</summary>
    internal void ClearPartyHireSpec(long actorId, bool hostileBetrayal = false)
    {
        if (!_actors.TryGet(actorId, out ActorState? actor) || actor.IsDefeated)
            return;
        if (actor.Actor.TryGet<FactionComponent>(out FactionComponent? faction))
            faction.SetTeamOverride(hostileBetrayal ? "outlaws" : null);
        if (actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm))
            harm.Set(hostileBetrayal ? ActorHarmPolicyKind.Combatant : ActorHarmPolicyKind.LawProtectedCivilian);
        if (hostileBetrayal && actor.Actor.TryGet<DaggerfallEnemyPerceptionMemory>(out DaggerfallEnemyPerceptionMemory? memory))
            memory.SetForcedHostile(true);
        if (!hostileBetrayal && _definitionsByActor.TryGetValue(actorId, out DaggerfallActorDefinition? current))
        {
            _definitionsByActor[actorId] = current with
            {
                Team = null,
                DefaultHarm = ActorHarmPolicyKind.LawProtectedCivilian,
                Capabilities = current.Capabilities with { IsCombatEncounter = false },
            };
        }
    }

    /// <summary>Materializes one unique <c>cast/individuals.json</c> individual at <paramref name="profile"/> under Step 1 suppression.</summary>
    internal long? MaterializeCastIndividual(string castId, DaggerfallSiteProfile profile, WorldPoint position,
        DaggerfallSiteAppearance? siteAppearance = null, Vector3 translation = default,
        DaggerfallStaticNpcPlacement? sourcePlacement = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(castId);
        ArgumentNullException.ThrowIfNull(profile);
        if (!_definitions.TryGetCastOrNoble(castId, out DaggerfallCastIndividualDefinition? cast) || cast is null)
            throw new KeyNotFoundException($"Cast individual '{castId}' is not defined in daggerfall.people.");

        long id = DaggerfallPeopleSlots.CastIndividualIdentity(castId);
        if (_actorLedger.IsHomeSlotSuppressed(id, profile.ProfileKey) || BanishedActors.Contains(id))
            return null;

        DaggerfallSiteId site = profile.Site!.Value;
        DaggerfallSiteRecord location = _definitions.Locations.Records.Single(record => record.Id == site);
        DaggerfallNpcSite binding = new(site.Region, location.Name,
            profile.InteriorBuilding is { } building ? $"{building.BlockX}/{building.BlockY}/{building.Building.Index}" : string.Empty,
            profile.ProfileKey.LogicalId);
        DaggerfallNpcAppearance look = sourcePlacement?.Appearance
            ?? new DaggerfallNpcAppearance(cast.Race ?? "breton", cast.Gender, cast.Archive, cast.Record, 0, cast.FactionId);
        string role = sourcePlacement?.Role ?? "person";
        IReadOnlyList<string> services = sourcePlacement?.Services ?? ["talk"];
        string? castFamilyId = sourcePlacement?.FamilyId ?? cast.FamilyId;
        _npcs.RegisterDeterministic(id, DaggerfallNpcKind.Static, $"cast:{castId}", binding, look, role, services, cast.Name, profile.ProfileKey, familyId: castFamilyId);
        DaggerfallNpc npc = _npcs.Require(id);
        if (npc.Presence != DaggerfallNpcPresence.Active) return null;
        if (!_actors.TryGet(id, out _))
        {
            ActorHarmPolicyKind harm = sourcePlacement?.Harm ?? DaggerfallPeopleSlots.ParseHarmPolicy(cast.Harm);
            ActorInteractionPolicyKind interaction = sourcePlacement?.Interaction ?? DaggerfallPeopleSlots.ParseInteractionPolicy(cast.Interaction);
            _ = MaterializeDeterministicNpc(npc, ActorOrigin.Cast(castId, profile.ProfileKey, harm, interaction), position, translation,
                _actorLedger.TryGet(id, out ActorLedgerEntry? delta) ? delta : null, siteProfile: profile, staticPlacement: sourcePlacement,
                baselineFamilyId: castFamilyId);
        }
        DaggerfallSiteAppearance appearance = siteAppearance ?? _appearance();
        if (sourcePlacement is not null)
            appearance.AdmitActor(id, sourcePlacement.Sprite);
        else if (profile.BillboardSprites.TryGetValue((cast.Archive, cast.Record), out NormalizedBillboardSprite? sprite))
            appearance.AdmitActor(id, sprite.Standing((cast.Archive, cast.Record)));
        _npcs.Bind(id, profile.ProfileKey);
        return id;
    }

    /// <summary>
    /// Relocates or materializes a unique <c>cast/individuals.json</c> individual at <paramref name="profile"/> under
    /// its canonical deterministic identity, recording an <see cref="ActorLocationOverride.AtSite"/> relocation in
    /// <see cref="DaggerfallActorLedger"/> whenever <paramref name="profile"/> differs from its home site so Step 1
    /// suppresses its home slot and no duplicate body can exist.
    /// </summary>
    internal long? RelocateCastIndividual(
        string castId,
        DaggerfallSiteProfile profile,
        WorldPoint localPose,
        DaggerfallNpcAppearance appearance,
        string? displayName,
        DaggerfallWorldProfileKey? homeProfile,
        Vector3 translation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(castId);
        ArgumentNullException.ThrowIfNull(profile);
        if (!_definitions.TryGetCastOrNoble(castId, out DaggerfallCastIndividualDefinition? cast) || cast is null)
            throw new KeyNotFoundException($"Cast individual '{castId}' is not defined in daggerfall.people.");

        long id = DaggerfallPeopleSlots.CastIndividualIdentity(castId);
        if (BanishedActors.Contains(id))
            return null;
        ActorLedgerEntry? priorEntry = _actorLedger.TryGet(id, out ActorLedgerEntry? found) ? found : null;
        if (priorEntry?.Location?.Kind == ActorLocationKind.Dead)
            return null;
        if (_npcs.TryGet(id, out DaggerfallNpc? existingNpc) && existingNpc.Presence == DaggerfallNpcPresence.Removed)
            return null;

        DaggerfallSiteId site = profile.Site!.Value;
        DaggerfallSiteRecord location = _definitions.Locations.Records.Single(record => record.Id == site);
        DaggerfallNpcSite binding = new(site.Region, location.Name,
            profile.InteriorBuilding is { } building ? $"{building.BlockX}/{building.BlockY}/{building.Building.Index}" : string.Empty,
            profile.ProfileKey.LogicalId);
        DaggerfallWorldProfileKey? originHome = priorEntry?.Origin.SiteProfile?.Require() ?? homeProfile;
        bool isHomeSite = originHome == profile.ProfileKey;

        _npcs.RegisterDeterministic(id, DaggerfallNpcKind.Static, $"cast:{castId}", binding, appearance,
            "person", ["talk"], displayName ?? cast.Name, originHome ?? profile.ProfileKey);
        DaggerfallNpc npc = _npcs.Require(id);
        if (npc.Presence == DaggerfallNpcPresence.Removed)
            return null;
        if (npc.Presence != DaggerfallNpcPresence.Active)
            _npcs.SetPresence(id, DaggerfallNpcPresence.Active);

        WorldPoint profilePose = DaggerfallSceneOrigin.Shift(localPose, -translation);
        ActorOrigin origin = priorEntry?.Origin
            ?? ActorOrigin.Cast(castId, originHome, DaggerfallPeopleSlots.ParseHarmPolicy(cast.Harm), DaggerfallPeopleSlots.ParseInteractionPolicy(cast.Interaction));
        ActorLedgerEntry updatedEntry = priorEntry is not null
            ? priorEntry with
            {
                Origin = origin,
                Pose = new ActorPoseOverride(profilePose.X, profilePose.Y, profilePose.Z, 0f),
                Location = isHomeSite ? null : ActorLocationOverride.AtSite(profile.ProfileKey),
                Social = priorEntry.Social is { } s
                    ? s with { DisplayNameOverride = npc.DisplayName, Presence = (int)DaggerfallNpcPresence.Active }
                    : ActorSocialDiff.FromNpc(npc),
            }
            : new ActorLedgerEntry(
                id,
                origin,
                Pose: new ActorPoseOverride(profilePose.X, profilePose.Y, profilePose.Z, 0f),
                Social: ActorSocialDiff.FromNpc(npc),
                Location: isHomeSite ? null : ActorLocationOverride.AtSite(profile.ProfileKey));
        _actorLedger.Upsert(updatedEntry);

        ActorState? materialized = MaterializeLedgerActorAt(updatedEntry, profile, localPose, 0f, translation: translation);
        if (materialized is null)
            return null;
        if (!string.IsNullOrWhiteSpace(displayName))
            _npcs.SetDisplayName(id, displayName);
        _npcs.Bind(id, profile.ProfileKey);
        _npcs.ReleasePose(id);
        return id;
    }

    /// <summary>
    /// Reacts directly to a typed <see cref="DaggerfallOfficeChangedNotification"/> inside the <c>Actors</c> owner:
    /// relocates a non-lethally deposed living holder to their deterministic exile destination (or off-stage when no
    /// exile site exists), and physically seats a promoted successor into the vacated <c>#11090</c> home/office slot
    /// with updated title/role while suppressing their prior home slot so zero duplicate bodies can exist.
    /// </summary>
    internal void ObserveOfficeChanged(DaggerfallOfficeChangedNotification change)
    {
        ArgumentNullException.ThrowIfNull(change);

        // 1. Displaced living incumbent: deterministic exile relocation (replacing OffStage when an exile site exists).
        //    Only runs when DisplacesLivingIncumbent is true so filling an already-vacant office (e.g. a former
        //    CourtFactor post vacated by Great House elevation) never exiles the newly elevated ruler.
        if (change.DisplacesLivingIncumbent
            && change.PreviousHolderActorId is long prevId
            && change.PreviousHolderIsAlive
            && prevId != change.NewHolderActorId)
        {
            ActorOrigin? prevOrigin = ResolveOriginForOfficeActor(
                prevId,
                change.PreviousHolderCastId,
                change.OfficeProfileKey,
                change.OfficeSlotId);
            if (prevOrigin is not null)
            {
                if (change.ExileProfileKey is { } exileProfile)
                {
                    RelocateOfficeActorToSite(
                        prevId,
                        prevOrigin,
                        exileProfile,
                        targetSlotId: null,
                        blueprint: change.PreviousHolderBlueprint,
                        updatedRole: null,
                        updatedDisplayName: null);
                }
                else
                {
                    SuppressOffStage(prevId, prevOrigin);
                }
            }
        }

        // 2. Seated successor: relocate physically into the vacated #11090 office slot with updated office role/title.
        if (change.ChangeKind == DaggerfallOfficeChangeKind.SuccessorSeated
            && change.NewHolderActorId is long newId
            && change.OfficeProfileKey is { } officeProfile)
        {
            ActorOrigin? newOrigin = ResolveOriginForOfficeActor(
                newId,
                change.NewHolderCastId,
                change.NewHolderHomeProfile,
                change.NewHolderHomeSlotId);
            if (newOrigin is not null)
            {
                string officeRole = FormatOfficeRole(change.Kind, change.Title);
                RelocateOfficeActorToSite(
                    newId,
                    newOrigin,
                    officeProfile,
                    targetSlotId: change.OfficeSlotId,
                    blueprint: change.NewHolderBlueprint,
                    updatedRole: officeRole,
                    updatedDisplayName: change.NewHolderName);
            }
        }
    }

    private ActorOrigin? ResolveOriginForOfficeActor(
        long durableId,
        string? castId,
        DaggerfallWorldProfileKey? homeProfile,
        string? homeSlotId)
    {
        if (_actorLedger.TryGet(durableId, out ActorLedgerEntry? existing) && existing is not null)
            return existing.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual ? existing.Origin : null;
        if (!string.IsNullOrWhiteSpace(castId))
            return ActorOrigin.Cast(castId, homeProfile);
        if (homeProfile is { } profile && !string.IsNullOrWhiteSpace(homeSlotId))
            return ActorOrigin.Seeded(profile, homeSlotId);
        return null;
    }

    private void RelocateOfficeActorToSite(
        long durableId,
        ActorOrigin origin,
        DaggerfallWorldProfileKey destinationProfile,
        string? targetSlotId,
        DaggerfallOfficeActorBlueprint? blueprint,
        string? updatedRole,
        string? updatedDisplayName)
    {
        if (durableId <= 0 || durableId == DaggerfallActorIdentity.PlayerEntityId)
            return;

        ActorLedgerEntry? existing = _actorLedger.TryGet(durableId, out ActorLedgerEntry? found) ? found : null;
        if (existing?.Location?.Kind is ActorLocationKind.Dead or ActorLocationKind.Removed)
            return;

        DaggerfallNpc? liveNpc = _npcs.TryGet(durableId, out DaggerfallNpc? reg) ? reg : null;
        ActorSocialDiff? social = BuildRelocatedSocialDiff(
            durableId,
            origin,
            destinationProfile,
            existing?.Social,
            liveNpc,
            blueprint,
            updatedRole,
            updatedDisplayName);

        // Unload any live body first so moving between profiles or switching slots within the same profile never duplicates.
        if (_actors.TryGet(durableId, out _))
            UnloadActor(durableId);
        if (_npcs.TryGet(durableId, out _))
            _npcs.Unplace(durableId);

        ActorLocationOverride location = ActorLocationOverride.AtSite(
            destinationProfile,
            pose: null,
            detached: false,
            trafficVisitor: false,
            targetSlotId: targetSlotId);
        ActorLedgerEntry entry = existing is not null
            ? existing with
            {
                Location = location,
                Pose = null,
                Social = social ?? existing.Social,
            }
            : new ActorLedgerEntry(
                durableId,
                origin,
                Social: social,
                Location: location);
        _actorLedger.Upsert(entry);

        if (liveNpc is not null)
        {
            if (!string.IsNullOrWhiteSpace(updatedDisplayName))
                _npcs.SetDisplayName(durableId, updatedDisplayName);
            if (!string.IsNullOrWhiteSpace(updatedRole))
                _npcs.SetRole(durableId, updatedRole);
        }

        // If the player is currently standing in the destination profile, materialize the relocated actor immediately.
        DaggerfallSiteProfile activeProfile = _profile();
        if (activeProfile.ProfileKey == destinationProfile)
            MaterializeRelocatedLedgerActors(activeProfile, _appearance(), Vector3.Zero);
    }

    private ActorSocialDiff? BuildRelocatedSocialDiff(
        long durableId,
        ActorOrigin origin,
        DaggerfallWorldProfileKey destinationProfile,
        ActorSocialDiff? prior,
        DaggerfallNpc? liveNpc,
        DaggerfallOfficeActorBlueprint? blueprint,
        string? updatedRole,
        string? updatedDisplayName)
    {
        DaggerfallSiteRecord? destSite = _definitions.Locations.Records.FirstOrDefault(r => r.Id == destinationProfile.Site);
        string destLocation = destSite?.Name ?? prior?.Location ?? liveNpc?.Site.Location ?? blueprint?.Location ?? string.Empty;
        string destBuilding = DaggerfallWorldProfileIds.TryParse(destinationProfile.LogicalId, out _, out DaggerfallSiteBuildingId? buildingId)
            && buildingId is { } b
            ? $"{b.BlockX}/{b.BlockY}/{b.Index}"
            : string.Empty;

        ActorSocialDiff? baseSocial = prior;
        if (baseSocial is null && liveNpc is not null)
        {
            baseSocial = ActorSocialDiff.FromNpc(liveNpc);
        }
        else if (baseSocial is null && blueprint is not null)
        {
            baseSocial = new ActorSocialDiff(
                NpcKind: blueprint.NpcKind,
                StableKey: blueprint.StableKey,
                Region: blueprint.Region,
                Location: blueprint.Location,
                Building: blueprint.Building,
                ProfileId: blueprint.ProfileId,
                Race: blueprint.Race,
                Gender: blueprint.Gender,
                BillboardArchive: blueprint.BillboardArchive,
                BillboardRecord: blueprint.BillboardRecord,
                NameSeed: blueprint.NameSeed,
                FactionId: blueprint.FactionId,
                Role: blueprint.Role,
                Services: blueprint.Services,
                DisplayNameOverride: blueprint.DisplayName,
                FamilyId: blueprint.FamilyId);
        }
        else if (baseSocial is null && origin.Kind == ActorOriginKind.CastIndividual
            && origin.CastId is { } castId
            && _definitions.TryGetCastOrNoble(castId, out DaggerfallCastIndividualDefinition? cast) && cast is not null)
        {
            baseSocial = new ActorSocialDiff(
                NpcKind: (int)DaggerfallNpcKind.Static,
                StableKey: $"cast:{castId}",
                Region: destinationProfile.Site.Region,
                Location: destLocation,
                Building: destBuilding,
                ProfileId: destinationProfile.LogicalId,
                Race: cast.Race ?? "breton",
                Gender: cast.Gender,
                BillboardArchive: cast.Archive,
                BillboardRecord: cast.Record,
                NameSeed: 0,
                FactionId: cast.FactionId,
                Role: "person",
                Services: ["talk"],
                DisplayNameOverride: cast.Name,
                FamilyId: cast.FamilyId);
        }

        if (baseSocial is null)
            return null;

        return baseSocial with
        {
            Region = destinationProfile.Site.Region,
            Location = destLocation,
            Building = destBuilding,
            ProfileId = destinationProfile.LogicalId,
            Role = !string.IsNullOrWhiteSpace(updatedRole) ? updatedRole : baseSocial.Role,
            DisplayNameOverride = !string.IsNullOrWhiteSpace(updatedDisplayName) ? updatedDisplayName : baseSocial.DisplayNameOverride,
            Presence = (int)DaggerfallNpcPresence.Active,
        };
    }

    private static string FormatOfficeRole(DaggerfallOfficeKind kind, string title) =>
        !string.IsNullOrWhiteSpace(title)
            ? title
            : kind switch
            {
                DaggerfallOfficeKind.Ruler => "Ruler",
                DaggerfallOfficeKind.MajorSeat => "Seat Head",
                DaggerfallOfficeKind.GuildHallMaster => "Guild Hall Master",
                DaggerfallOfficeKind.TempleHead => "Temple Head",
                DaggerfallOfficeKind.WatchCaptain => "Watch Captain",
                DaggerfallOfficeKind.CourtFactor => "Court Factor",
                _ => "Officer",
            };

    /// <summary>
    /// Suppresses a deposed living actor's home/office slot via <see cref="ActorLocationOverride.OffStage"/> and
    /// immediately unloads any live body in the active scene so the vacated seat stands visibly empty.
    /// </summary>
    internal void SuppressOffStage(long durableId, ActorOrigin fallbackOrigin)
    {
        ArgumentNullException.ThrowIfNull(fallbackOrigin);
        if (durableId <= 0 || durableId == DaggerfallActorIdentity.PlayerEntityId)
            return;
        // Snapshot social metadata into ActorLedger via Unplace BEFORE UnloadActor destroys the live
        // ActorPersonComponent so untouched NPCs keep their name/family/role while off-stage in custody.
        DaggerfallNpc? snapshotBeforeCustody = _npcs.TryGet(durableId, out DaggerfallNpc? reg) ? reg : null;
        if (snapshotBeforeCustody is not null)
            _npcs.Unplace(durableId);
        if (_actors.TryGet(durableId, out _))
            UnloadActor(durableId);
        _actorLedger.SetOffStage(durableId, fallbackOrigin);
        if (snapshotBeforeCustody is { FamilyId: { Length: > 0 } familyId }
            && _actorLedger.TryGet(durableId, out ActorLedgerEntry? custodyEntry)
            && custodyEntry?.Social is { FamilyIdCleared: false, FamilyId: null } custodySocial)
        {
            _actorLedger.Upsert(custodyEntry with { Social = custodySocial with { FamilyId = familyId } });
        }
    }

    /// <summary>
    /// Releases a living actor from <see cref="ActorLocationKind.OffStage"/> jail custody back to their home slot
    /// (or to an explicit inherited/replaced <paramref name="targetSlotId"/> counter slot), immediately re-materializing
    /// them if the player is currently standing in <paramref name="homeProfile"/>.
    /// </summary>
    internal void ReleaseFromCustody(
        long durableId,
        DaggerfallWorldProfileKey homeProfile,
        string? targetSlotId = null,
        string? restoreRole = null,
        string[]? restoreServices = null)
    {
        if (durableId <= 0 || durableId == DaggerfallActorIdentity.PlayerEntityId)
            return;
        if (!_actorLedger.TryGet(durableId, out ActorLedgerEntry? entry) || entry is null
            || entry.Location?.Kind != ActorLocationKind.OffStage)
            return;

        ActorSocialDiff? social = entry.Social;
        if (social is not null && (!string.IsNullOrWhiteSpace(restoreRole) || restoreServices is { Length: > 0 }))
        {
            social = social with
            {
                Role = !string.IsNullOrWhiteSpace(restoreRole) ? restoreRole : social.Role,
                Services = restoreServices is { Length: > 0 } ? [.. restoreServices] : social.Services,
            };
        }

        if (!string.IsNullOrWhiteSpace(targetSlotId))
        {
            ActorLocationOverride counterLocation = ActorLocationOverride.AtSite(
                homeProfile,
                pose: null,
                detached: false,
                trafficVisitor: false,
                targetSlotId: targetSlotId);
            _actorLedger.Upsert(entry with { Location = counterLocation, Pose = null, Social = social });
            DaggerfallSiteProfile activeSuccessorProfile = _profile();
            if (activeSuccessorProfile.ProfileKey == homeProfile)
                MaterializeRelocatedLedgerActors(activeSuccessorProfile, _appearance(), Vector3.Zero);
            return;
        }

        _actorLedger.Upsert(entry with { Location = null, Pose = null, Social = social });
        DaggerfallSiteProfile activeProfile = _profile();
        if (activeProfile.ProfileKey == homeProfile)
            MaterializeStaticNpcs(activeProfile, _appearance());
    }

    /// <summary>
    /// Seats an existing surviving kin member or newly appointed town replacement / arrest cover behind a shop,
    /// tavern, or family counter at <paramref name="targetSlotId"/> inside <paramref name="shopProfile"/> with
    /// the counter's canonical role and services and zero duplicate bodies.
    /// </summary>
    internal void SeatShopReplacement(
        long durableId,
        bool isExistingActor,
        DaggerfallWorldProfileKey shopProfile,
        string targetSlotId,
        string originSlotKey,
        string displayName,
        string role,
        string[] services,
        DaggerfallNpcAppearance appearance,
        string? familyId,
        DaggerfallWorldProfileKey? originHomeProfile = null)
    {
        if (durableId <= 0 || durableId == DaggerfallActorIdentity.PlayerEntityId)
            return;

        ActorLedgerEntry? existing = _actorLedger.TryGet(durableId, out ActorLedgerEntry? found) ? found : null;
        if (existing?.Location?.Kind is ActorLocationKind.Dead or ActorLocationKind.Removed)
            return;

        DaggerfallNpc? liveNpc = _npcs.TryGet(durableId, out DaggerfallNpc? reg) ? reg : null;
        ActorOrigin origin = existing?.Origin
            ?? (isExistingActor && _actors.TryGet(durableId, out ActorState? liveActor)
                && liveActor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? originComp)
                    ? originComp.Origin
                    : ActorOrigin.Seeded(isExistingActor ? (originHomeProfile ?? liveNpc?.Profile ?? shopProfile) : shopProfile, originSlotKey));

        DaggerfallSiteRecord? destSite = _definitions.Locations.Records.FirstOrDefault(r => r.Id == shopProfile.Site);
        string destLocation = destSite?.Name ?? liveNpc?.Site.Location ?? existing?.Social?.Location ?? string.Empty;
        string destBuilding = DaggerfallWorldProfileIds.TryParse(shopProfile.LogicalId, out _, out DaggerfallSiteBuildingId? buildingId)
            && buildingId is { } b
            ? $"{b.BlockX}/{b.BlockY}/{b.Index}"
            : string.Empty;

        ActorSocialDiff? priorSocial = existing?.Social ?? (liveNpc is not null ? ActorSocialDiff.FromNpc(liveNpc) : null);
        ActorSocialDiff updatedSocial = priorSocial is not null
            ? priorSocial with
            {
                NpcKind = (int)DaggerfallNpcKind.Static,
                Region = shopProfile.Site.Region,
                Location = destLocation,
                Building = destBuilding,
                ProfileId = shopProfile.LogicalId,
                Role = role,
                Services = [.. services],
                DisplayNameOverride = displayName,
                Presence = (int)DaggerfallNpcPresence.Active,
                FamilyId = familyId ?? priorSocial.FamilyId,
                FamilyIdCleared = false,
            }
            : new ActorSocialDiff(
                NpcKind: (int)DaggerfallNpcKind.Static,
                StableKey: originSlotKey,
                Region: shopProfile.Site.Region,
                Location: destLocation,
                Building: destBuilding,
                ProfileId: shopProfile.LogicalId,
                Race: appearance.Race,
                Gender: appearance.Gender,
                BillboardArchive: appearance.BillboardArchive,
                BillboardRecord: appearance.BillboardRecord,
                NameSeed: appearance.NameSeed,
                FactionId: appearance.FactionId,
                Role: role,
                Services: [.. services],
                DisplayNameOverride: displayName,
                Presence: (int)DaggerfallNpcPresence.Active,
                FamilyId: familyId);

        if (_actors.TryGet(durableId, out _))
            UnloadActor(durableId);
        if (_npcs.TryGet(durableId, out _))
            _npcs.Unplace(durableId);

        ActorLocationOverride location = ActorLocationOverride.AtSite(
            shopProfile,
            pose: null,
            detached: false,
            trafficVisitor: false,
            targetSlotId: targetSlotId);
        ActorLedgerEntry updatedEntry = existing is not null
            ? existing with { Origin = origin, Location = location, Pose = null, Social = updatedSocial }
            : new ActorLedgerEntry(durableId, origin, Social: updatedSocial, Location: location);
        _actorLedger.Upsert(updatedEntry);

        DaggerfallSiteProfile activeProfile = _profile();
        if (activeProfile.ProfileKey == shopProfile)
            MaterializeRelocatedLedgerActors(activeProfile, _appearance(), Vector3.Zero);
    }

    /// <summary>
    /// Ends temporary arrest cover when the original proprietor returns: returns a kin cover back to their home slot
    /// with their prior role/services restored, or removes a temporary staff cover cleanly so zero duplicate clerks remain.
    /// </summary>
    internal void EndTemporaryShopCover(long coverActorId, bool isKinCover, string? restoreRole, string[]? restoreServices)
    {
        if (coverActorId <= 0 || coverActorId == DaggerfallActorIdentity.PlayerEntityId)
            return;

        if (isKinCover)
        {
            if (_actorLedger.TryGet(coverActorId, out ActorLedgerEntry? entry) && entry?.Social is { } social)
            {
                ActorSocialDiff restoredSocial = social with
                {
                    Role = !string.IsNullOrWhiteSpace(restoreRole) ? restoreRole : social.Role,
                    Services = restoreServices is { Length: > 0 } ? [.. restoreServices] : social.Services,
                };
                _actorLedger.Upsert(entry with { Social = restoredSocial });
            }
            ReturnPlacedPersonHome(coverActorId);
            return;
        }

        if (_actors.TryGet(coverActorId, out _))
            UnloadActor(coverActorId);
        if (_npcs.TryGet(coverActorId, out _))
            _npcs.Unplace(coverActorId);
        _actorLedger.Remove(coverActorId);
    }

    /// <summary>
    /// Sends home a cast individual or a seeded person a quest placed elsewhere, now that no quest places it: its
    /// relocation and placed pose are dropped, so its home admits it again on the next visit, and a body standing at
    /// the placement leaves. One that is dead, with the party, on a band, off stage or removed stays as it is.
    /// </summary>
    internal void ReturnPlacedPersonHome(long id)
    {
        if (!_actorLedger.TryGet(id, out ActorLedgerEntry? entry) || entry is null
            || entry.Origin.Kind is not (ActorOriginKind.CastIndividual or ActorOriginKind.SeededSlot)
            || entry.Location?.Kind != ActorLocationKind.AtSite)
            return;
        if (_actors.TryGet(id, out _)) UnloadActor(id);
        if (_npcs.TryGet(id, out _)) _npcs.Unplace(id);
        ActorLedgerEntry current = _actorLedger.TryGet(id, out ActorLedgerEntry? unplaced) && unplaced is not null ? unplaced : entry;
        _actorLedger.Upsert(current with { Location = null, Pose = null });
    }

    /// <summary>
    /// Materializes a deterministic <see cref="ActorOriginKind.SeededSlot"/> exterior population civilian without adding
    /// it to <c>_dynamicActors</c>, hydrating any sparse <see cref="DaggerfallActorLedger"/> delta.
    /// <paramref name="frameOffset"/> is the profile-to-local translation, independent of <paramref name="localPose"/>,
    /// so a saved profile pose delta is shifted into local coordinates exactly once.
    /// </summary>
    internal long MaterializeDeterministicCivilian(DaggerfallNpc npc, ActorOrigin origin, WorldPoint baselineProfilePose,
        ActorPose localPose, Vector3 frameOffset, string? baselineFamilyId = null)
    {
        ArgumentNullException.ThrowIfNull(npc);
        if (_actors.TryGet(npc.DurableId, out _)) return npc.DurableId;
        ActorLedgerEntry? delta = _actorLedger.TryGet(npc.DurableId, out ActorLedgerEntry? existing) ? existing : null;
        ActorState actor = MaterializeDeterministicNpc(npc, origin, baselineProfilePose, frameOffset, delta,
            baselineFamilyId: baselineFamilyId ?? npc.FamilyId);
        if (delta?.Pose is null)
            actor.ApplyPose(localPose);
        return actor.DurableId;
    }

    /// <summary>
    /// Materializes any active-site deterministic population civilians referenced by saved ledger, inventory, corpse,
    /// or active-effect records so restore can attach their saved state before population reconciliation runs.
    /// </summary>
    internal void MaterializeActiveRestoredPopulation(DaggerfallSiteProfile profile, IReadOnlySet<long> requiredIds,
        DaggerfallSiteAppearance? siteAppearance = null)
    {
        if (profile.Population.Count == 0 || profile.Site is not { } siteId || requiredIds.Count == 0) return;
        DaggerfallSiteRecord site = _definitions.Locations.Records.Single(record => record.Id == siteId);
        DaggerfallNpcSite npcSite = new(site.Id.Region, site.Name, string.Empty);
        DaggerfallSiteAppearance appearance = siteAppearance ?? _appearance();
        string? climateRace = DaggerfallSourcePopulation.TryResolveClimateRace(_definitions, site, out _);

        foreach (DaggerfallPopulationPlacement placement in profile.Population)
        {
            string slotKey = $"{profile.ProfileKey.LogicalId}/{placement.Id}";
            long id = DaggerfallPeopleSlots.SeededSlotIdentity(siteId, slotKey);
            if (!requiredIds.Contains(id) || _actors.TryGet(id, out _)) continue;
            if (_actorLedger.IsHomeSlotSuppressed(id, profile.ProfileKey) || BanishedActors.Contains(id)) continue;

            DaggerfallNpc? npc = _npcs.TryGet(id, out DaggerfallNpc? existing) ? existing : null;
            if (npc is null)
            {
                if (climateRace is null || !DaggerfallSourcePopulation.IsEligiblePlacement(profile, _definitions, placement))
                    continue;
                (DaggerfallNpcAppearance look, string role, IReadOnlyList<string> services) =
                    DaggerfallSourcePopulation.ResolvePlacementIdentity(_definitions, placement, climateRace);
                _npcs.RegisterDeterministic(id, DaggerfallNpcKind.Civilian, placement.Id, npcSite, look, role, services,
                    homeProfile: profile.ProfileKey, familyId: placement.FamilyId);
                npc = _npcs.Require(id);
            }
            if (npc.Presence == DaggerfallNpcPresence.Removed) continue;
            ActorLedgerEntry? delta = _actorLedger.TryGet(id, out ActorLedgerEntry? savedDelta) ? savedDelta : null;
            _ = MaterializeDeterministicNpc(npc, ActorOrigin.Seeded(profile.ProfileKey, placement.Id), placement.Position, Vector3.Zero, delta,
                siteProfile: profile, baselineFamilyId: placement.FamilyId);
            if (npc.Presence == DaggerfallNpcPresence.Active
                && !TryAdmitDirectionalMobileAppearance(profile, appearance, id)
                && profile.BillboardSprites.TryGetValue((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord), out NormalizedBillboardSprite? sprite))
            {
                appearance.AdmitActor(id, sprite.Standing((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord)));
            }
            if (npc.Presence == DaggerfallNpcPresence.Active) _npcs.Bind(id, profile.ProfileKey);
            _npcs.ReleasePose(id);
        }
    }

    private void MaterializeRelocatedLedgerActors(DaggerfallSiteProfile profile, DaggerfallSiteAppearance appearance, Vector3 translation)
    {
        foreach (ActorLedgerEntry entry in _actorLedger.EntriesAtSite(profile.ProfileKey))
        {
            if (entry.Origin.Kind is not (ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual)) continue;
            if (entry.Origin.IsFixedPlacement) continue;
            if (_actors.TryGet(entry.DurableId, out _)) continue;
            if (entry.Location?.Detached == true && entry.Vitals is null && entry.Pose is null && entry.Social is null && entry.Combat is null) continue;

            DaggerfallNpc? npc = _npcs.TryGet(entry.DurableId, out DaggerfallNpc? existing) ? existing : null;
            if (npc is null && entry.Origin.Kind == ActorOriginKind.CastIndividual
                && entry.Origin.CastId is { } cid && _definitions.TryGetCastOrNoble(cid, out DaggerfallCastIndividualDefinition? cast) && cast is not null)
            {
                DaggerfallSiteId site = profile.Site!.Value;
                DaggerfallSiteRecord location = _definitions.Locations.Records.Single(record => record.Id == site);
                string castRole = !string.IsNullOrWhiteSpace(entry.Social?.Role) ? entry.Social.Role : "person";
                string castName = !string.IsNullOrWhiteSpace(entry.Social?.DisplayNameOverride) ? entry.Social.DisplayNameOverride : cast.Name;
                IReadOnlyList<string> castServices = entry.Social?.Services is { Length: > 0 } svcs ? svcs : ["talk"];
                _npcs.RegisterDeterministic(entry.DurableId, DaggerfallNpcKind.Static, $"cast:{cid}",
                    new DaggerfallNpcSite(site.Region, location.Name, string.Empty, profile.ProfileKey.LogicalId),
                    new DaggerfallNpcAppearance(cast.Race ?? "breton", cast.Gender, cast.Archive, cast.Record, 0, cast.FactionId),
                    castRole, castServices, castName, entry.Origin.SiteProfile?.Require() ?? profile.ProfileKey,
                    familyId: entry.Social?.FamilyIdCleared == true ? null : entry.Social?.FamilyId ?? cast.FamilyId);
                npc = _npcs.Require(entry.DurableId);
            }
            else if (npc is null && entry.Social is { } savedSocial)
            {
                _npcs.RegisterDeterministic(
                    entry.DurableId,
                    (DaggerfallNpcKind)savedSocial.NpcKind,
                    savedSocial.StableKey,
                    new DaggerfallNpcSite(savedSocial.Region, savedSocial.Location, savedSocial.Building, savedSocial.ProfileId),
                    new DaggerfallNpcAppearance(
                        savedSocial.Race, savedSocial.Gender, savedSocial.BillboardArchive,
                        savedSocial.BillboardRecord, savedSocial.NameSeed, savedSocial.FactionId),
                    savedSocial.Role,
                    savedSocial.Services,
                    savedSocial.DisplayNameOverride,
                    entry.Origin.SiteProfile?.Require() ?? profile.ProfileKey,
                    familyId: savedSocial.FamilyIdCleared ? null : savedSocial.FamilyId);
                npc = _npcs.Require(entry.DurableId);
            }
            if (npc is null || npc.Presence == DaggerfallNpcPresence.Removed) continue;

            bool atHomeSite = entry.Origin.Kind switch
            {
                ActorOriginKind.SeededSlot => entry.Origin.SiteProfile?.Require() == profile.ProfileKey
                    && (string.IsNullOrWhiteSpace(entry.Location?.TargetSlotId)
                        || StringComparer.Ordinal.Equals(entry.Location.TargetSlotId, entry.Origin.SlotKey)),
                ActorOriginKind.CastIndividual => (entry.Origin.SiteProfile is { } castHome
                    ? castHome.Require() == profile.ProfileKey
                    : entry.Origin.CastId is { } castId
                      && _definitions.TryGetCastOrNoble(castId, out DaggerfallCastIndividualDefinition? castDef) && castDef is not null
                      && TryFindCastPlacement(profile.StaticNpcs, castDef) is not null)
                    && string.IsNullOrWhiteSpace(entry.Location?.TargetSlotId),
                _ => true,
            };
            WorldPoint basePose = ResolveBaselineProfilePose(profile, entry, npc);
            DaggerfallStaticNpcPlacement? homeStatic = atHomeSite && entry.Origin.Kind == ActorOriginKind.SeededSlot && entry.Origin.SlotKey is { } sk
                ? profile.StaticNpcs.FirstOrDefault(s => StringComparer.Ordinal.Equals(s.Id, sk))
                : null;
            string? resolvedBaseFamily = homeStatic?.FamilyId
                ?? (atHomeSite && entry.Origin.Kind == ActorOriginKind.SeededSlot && entry.Origin.SlotKey is { } popSk
                    ? profile.Population.FirstOrDefault(p => StringComparer.Ordinal.Equals(p.Id, popSk))?.FamilyId
                    : null)
                ?? (entry.Origin.Kind == ActorOriginKind.CastIndividual && entry.Origin.CastId is { } rCid
                    && _definitions.TryGetCastOrNoble(rCid, out DaggerfallCastIndividualDefinition? rCast) && rCast is not null
                    ? rCast.FamilyId
                    : null);
            _ = MaterializeDeterministicNpc(npc, entry.Origin, basePose, translation, entry, isRelocated: !atHomeSite,
                siteProfile: profile, staticPlacement: homeStatic, baselineFamilyId: resolvedBaseFamily);
            if (npc.Presence == DaggerfallNpcPresence.Active
                && !TryAdmitDirectionalMobileAppearance(profile, appearance, entry.DurableId)
                && profile.BillboardSprites.TryGetValue((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord), out NormalizedBillboardSprite? sprite))
            {
                appearance.AdmitActor(entry.DurableId, sprite.Standing((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord)));
            }
            if (npc.Presence == DaggerfallNpcPresence.Active) _npcs.Bind(entry.DurableId, profile.ProfileKey);
            _npcs.ReleasePose(entry.DurableId);
        }
    }

    /// <summary>
    /// Settles <paramref name="actor"/>, brought into the scene off the travel map beside the player, onto the floor where
    /// it was placed (#11212), as any placement is (<see cref="Settle"/>); one of no known definition walks. While the
    /// scene's floor is still on its way, it settles once the floor is live.
    /// </summary>
    internal void SettleArrived(ActorState actor)
    {
        if (_definitionsByActor.TryGetValue(actor.DurableId, out DaggerfallActorDefinition? definition)) Settle(actor, definition);
        else _grounding.Ground(actor);
    }

    /// <summary>
    /// Settles the start site's placed actors, built before its collision was, onto it (#11459), each as any placement is
    /// (<see cref="Settle"/>). One restored from a save is not among them: it keeps the pose it was saved at. Where an
    /// authored placement comes to stand is its baseline, so one that never moves from there writes no pose to a save; a
    /// person's baseline is their slot's pose in the site's own coordinates and stays so.
    /// </summary>
    internal void SettlePlaced(IEnumerable<long> placed)
    {
        _startupSettled = true;
        foreach (long id in placed)
            if (_actors.TryGet(id, out ActorState? actor) && _definitionsByActor.TryGetValue(id, out DaggerfallActorDefinition? definition))
            {
                Settle(actor, definition);
                if (actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? placement) && placement.Origin.IsFixedPlacement)
                    placement.SetBaselinePose(actor.Position);
            }
        if (_pendingHirePlacements.Count > 0)
        {
            var pending = _pendingHirePlacements.ToArray();
            _pendingHirePlacements.Clear();
            foreach (var entry in pending)
                if (_actors.TryGet(entry.Id, out ActorState? live))
                    RelocateInteriorPartyHireIfClear(live, entry.Profile, entry.Translation, entry.Side, entry.Along, entry.DefinitionId);
        }
    }

    /// <summary>
    /// Places a new actor over its floor as its movement has it stand (<see cref="DaggerfallDefinitions.StandsAboveFloor"/>):
    /// a walker on it, a hovering flyer at its hover; a swimmer and a flyer with no hover keep the height they were put at.
    /// </summary>
    private void Settle(ActorState actor, DaggerfallActorDefinition definition)
    {
        if (_definitions.StandsAboveFloor(definition) is float above) _grounding.Ground(actor, above);
    }

    /// <summary>
    /// Materializes one <see cref="ActorLedgerEntry"/> (seeded slot, cast individual, or minted actor) into the active
    /// <c>EntityStore</c> at <paramref name="localPose"/> without creating a duplicate body when already live.
    /// Used when intercepting or arriving with a persistent <see cref="ActorLocationKind.OnOverlandBand"/> party or
    /// staging a <see cref="ActorLocationKind.WithParty"/> driver/companion into a 3D scene.
    /// </summary>
    internal ActorState? MaterializeLedgerActorAt(
        ActorLedgerEntry entry,
        DaggerfallSiteProfile profile,
        WorldPoint localPose,
        float headingRadians = 0f,
        DaggerfallSiteAppearance? siteAppearance = null,
        Vector3 translation = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(profile);
        DaggerfallSiteAppearance appearance = siteAppearance ?? _appearance();

        if (_actors.TryGet(entry.DurableId, out ActorState? existing))
        {
            existing.ApplyPose(new ActorPose(localPose, headingRadians));
            if (_npcs.TryGet(entry.DurableId, out DaggerfallNpc? existingNpc) && existingNpc.Presence == DaggerfallNpcPresence.Active)
                _npcs.Bind(entry.DurableId, profile.ProfileKey);
            return existing;
        }

        DaggerfallNpc? npc = _npcs.TryGet(entry.DurableId, out DaggerfallNpc? registered) ? registered : null;
        if (npc is null && entry.Origin.Kind == ActorOriginKind.Minted
            && entry.Origin.DefinitionId is { Length: > 0 } mintedDefId
            && _definitions.Actors.TryGetValue(new DaggerfallActorId(mintedDefId), out DaggerfallActorDefinition? mintedDef)
            && (mintedDef.Capabilities.IsCombatEncounter || (mintedDef.TemplateId is null && mintedDef.Kind is DaggerfallActorKinds.Monster or DaggerfallActorKinds.EnemyClass)))
        {
            return MaterializeMintedCombatant(entry, mintedDef, profile, localPose, headingRadians, appearance, translation);
        }

        if (npc is null && entry.Origin.Kind == ActorOriginKind.CastIndividual
            && entry.Origin.CastId is { } cid && _definitions.TryGetCastOrNoble(cid, out DaggerfallCastIndividualDefinition? cast) && cast is not null)
        {
            DaggerfallSiteId site = profile.Site!.Value;
            DaggerfallSiteRecord location = _definitions.Locations.Records.Single(record => record.Id == site);
            _npcs.RegisterDeterministic(entry.DurableId, DaggerfallNpcKind.Static, $"cast:{cid}",
                new DaggerfallNpcSite(site.Region, location.Name, string.Empty, profile.ProfileKey.LogicalId),
                new DaggerfallNpcAppearance(cast.Race ?? "breton", cast.Gender, cast.Archive, cast.Record, 0, cast.FactionId),
                "person", ["talk"], cast.Name, profile.ProfileKey);
            npc = _npcs.Require(entry.DurableId);
        }

        if (npc is null || npc.Presence == DaggerfallNpcPresence.Removed) return null;
        if (npc.Presence != DaggerfallNpcPresence.Active)
            _npcs.SetPresence(entry.DurableId, DaggerfallNpcPresence.Active);

        WorldPoint profilePose = DaggerfallSceneOrigin.Shift(localPose, -translation);
        ActorState materialized;
        if (entry.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual)
        {
            bool atHomeSite = entry.Origin.SiteProfile?.Require() == profile.ProfileKey;
            WorldPoint baseline = ResolveBaselineProfilePose(profile, entry, npc);
            DaggerfallStaticNpcPlacement? homeStatic = atHomeSite && entry.Origin.Kind == ActorOriginKind.SeededSlot && entry.Origin.SlotKey is { } sk
                ? profile.StaticNpcs.FirstOrDefault(s => StringComparer.Ordinal.Equals(s.Id, sk))
                : null;
            string? ledgerBaseFamily = homeStatic?.FamilyId
                ?? (atHomeSite && entry.Origin.Kind == ActorOriginKind.SeededSlot && entry.Origin.SlotKey is { } lPopSk
                    ? profile.Population.FirstOrDefault(p => StringComparer.Ordinal.Equals(p.Id, lPopSk))?.FamilyId
                    : null)
                ?? (entry.Origin.Kind == ActorOriginKind.CastIndividual && entry.Origin.CastId is { } lCid
                    && _definitions.TryGetCastOrNoble(lCid, out DaggerfallCastIndividualDefinition? lCast) && lCast is not null
                    ? lCast.FamilyId
                    : null);
            materialized = MaterializeDeterministicNpc(npc, entry.Origin, baseline, translation, entry, isRelocated: !atHomeSite,
                siteProfile: profile, staticPlacement: homeStatic, baselineFamilyId: ledgerBaseFamily);
            materialized.ApplyPose(new ActorPose(localPose, headingRadians));
        }
        else
        {
            long id = MaterializeCivilian(npc, new ActorPose(localPose, headingRadians));
            materialized = _actors.Get(id);
            ApplySparseLedgerDelta(materialized, npc, entry with { Pose = new ActorPoseOverride(profilePose.X, profilePose.Y, profilePose.Z, headingRadians) }, translation, profile);
        }

        if (!TryAdmitDirectionalMobileAppearance(profile, appearance, entry.DurableId)
            && profile.BillboardSprites.TryGetValue((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord), out NormalizedBillboardSprite? sprite))
        {
            appearance.AdmitActor(entry.DurableId, sprite.Standing((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord)));
        }
        _npcs.Bind(entry.DurableId, profile.ProfileKey);
        _npcs.ReleasePose(entry.DurableId);
        return materialized;
    }

    private ActorState MaterializeMintedCombatant(
        ActorLedgerEntry entry,
        DaggerfallActorDefinition baseDefinition,
        DaggerfallSiteProfile profile,
        WorldPoint localPose,
        float headingRadians,
        DaggerfallSiteAppearance appearance,
        Vector3 translation)
    {
        long durableId = entry.DurableId;
        bool careerLeveled = baseDefinition.Capabilities.Scaling == ActorScalingMode.CareerLeveled
            || (baseDefinition.TemplateId is null && baseDefinition.Kind == DaggerfallActorKinds.EnemyClass);
        int spawnLevel = entry.Origin.Level
            ?? baseDefinition.Level
            ?? (careerLeveled ? _actors.Player.Progression.Level : 1);
        DaggerfallActorDefinition spawnedDefinition = DaggerfallEncounterActors.AtLevel(baseDefinition, _definitions.Vocabulary, spawnLevel);
        if (entry.Combat?.PlayerAllied == true)
            spawnedDefinition = spawnedDefinition with { Team = "player-ally" };

        ActorPose pose = new(localPose, headingRadians);
        StatsComponent stats = _mechanics.CreateStats(spawnedDefinition, SpawnVitals(spawnedDefinition, spawnLevel, durableId));
        ActorState actor = DaggerfallActorFactory.CreateNonPlayerActor(_actors, durableId, spawnedDefinition, stats, pose);
        DaggerfallActorFactory.RegisterActorInventory(actor, _inventoryStore);

        if (entry.Vitals is { } vitals)
        {
            DaggerfallActorFactory.RestoreStats(actor.Actor, vitals.Stats);
        }
        if (entry.Location?.Kind == ActorLocationKind.Dead)
        {
            actor.Stats.GetTrack(TrackId.Parse(spawnedDefinition.Combat.Health.Value)).SetCurrent(0, clamp: true);
        }

        DaggerfallEnemyPerceptionMemory memory = actor.Actor.Get<DaggerfallEnemyPerceptionMemory>();
        if (entry.Combat is { } combat)
        {
            memory.SpawnDistance = combat.SpawnDistance;
            memory.Passive = combat.Passive;
            memory.SetForcedHostile(combat.ForcedHostile);
            memory.LanguagePacified = combat.LanguagePacified;
            memory.MagicallyPacified = combat.MagicallyPacified;
            memory.LairTruce = combat.LairTruce ?? false;
            memory.FactionInfighting = combat.InfightingOverride ?? false;
            if (combat.TeamOverride is not null && actor.Actor.TryGet<FactionComponent>(out FactionComponent? fc))
                fc.SetTeamOverride(combat.TeamOverride);
            if (combat.DetachedInventory is not null || combat.DetachedCorpse is not null || combat.DetachedEffects is not null)
                _restoreDetachedState?.Invoke(combat.DetachedInventory, combat.DetachedCorpse, combat.DetachedEffects);
        }

        if ((_actorInventories.EquipmentFor(durableId)?.Read().Assignments.Count ?? 0) == 0
            && (_actorInventories.InventoryFor(durableId)?.Read().Stacks.Count ?? 0) == 0
            && (_actorInventories.InventoryFor(durableId)?.Read().UniqueItems.Count ?? 0) == 0)
        {
            GrantSpawnLoadout(actor, spawnedDefinition);
            GrantStartingEquipment(actor, spawnedDefinition);
        }

        ActorInstanceIdentity mintedIdentity = DaggerfallActorInstanceResolver.Resolve(
            _definitions,
            spawnedDefinition,
            durableId,
            explicitGender: entry.Origin.Gender is not null and not "unspecified" ? entry.Origin.Gender : null,
            explicitFaction: entry.Combat?.TeamOverride ?? (entry.Combat?.PlayerAllied == true ? "player-ally" : null),
            regionIndex: profile.Site?.Region);
        DaggerfallActorFactory.SetInstanceIdentity(actor.Actor, mintedIdentity);
        string resolvedMintedGender = ActorGenderFormat.SpriteKey(mintedIdentity.Gender);
        DaggerfallActorFactory.SetGender(actor.Actor, spawnedDefinition, resolvedMintedGender);
        if (spawnedDefinition.MobileId is int mobileId
            && profile.MobileSprites.TryGetValue(mobileId, out NormalizedActorSprite? sprite))
        {
            appearance.AddActor(durableId, sprite.ForGender(resolvedMintedGender), mobileId);
        }

        WorldPoint profilePose = DaggerfallSceneOrigin.Shift(localPose, -translation);
        actor.Actor.Add(new ActorOriginComponent(entry.Origin, profilePose, headingRadians));
        _definitionsByActor[durableId] = spawnedDefinition;
        _dynamicActors[durableId] = spawnedDefinition.Id;
        Settle(actor, baseDefinition);
        return actor;
    }

    private DaggerfallStaticNpcPlacement? TryFindCastPlacement(
        IReadOnlyList<DaggerfallStaticNpcPlacement> placements,
        DaggerfallCastIndividualDefinition cast)
    {
        foreach (DaggerfallStaticNpcPlacement placement in placements)
        {
            if (string.Equals(placement.CastId, cast.Id, StringComparison.Ordinal))
                return placement;
        }
        string slotSuffix = $"cast-{cast.Id}";
        foreach (DaggerfallStaticNpcPlacement placement in placements)
        {
            if (string.IsNullOrWhiteSpace(placement.CastId)
                && placement.Id.Contains(slotSuffix, StringComparison.Ordinal))
            {
                return placement;
            }
        }
        // Only fall back to FactionId when the faction uniquely identifies a classic Individual (type 4),
        // never when multiple provincial nobles share a province faction (type 7).
        if (cast.FactionId > 0
            && _definitions.Factions.Factions.TryGetValue(cast.FactionId, out DaggerfallFactionDefinition? faction)
            && faction.Type == 4)
        {
            foreach (DaggerfallStaticNpcPlacement placement in placements)
            {
                if (string.IsNullOrWhiteSpace(placement.CastId) && placement.Appearance.FactionId == cast.FactionId)
                    return placement;
            }
        }
        return null;
    }

    private WorldPoint ResolveBaselineProfilePose(DaggerfallSiteProfile profile, ActorLedgerEntry entry, DaggerfallNpc npc)
    {
        if (entry.Location?.TargetSlotId is { Length: > 0 } targetSlot)
        {
            if (profile.StaticNpcs.FirstOrDefault(s => StringComparer.Ordinal.Equals(s.Id, targetSlot)) is { } targetStatic)
                return targetStatic.Position;
            if (profile.Population.FirstOrDefault(p => StringComparer.Ordinal.Equals(p.Id, targetSlot)) is { } targetPop)
                return targetPop.Position;
            if (targetSlot.StartsWith("cast:", StringComparison.Ordinal))
            {
                string targetCastId = targetSlot["cast:".Length..];
                if (_definitions.TryGetCastOrNoble(targetCastId, out DaggerfallCastIndividualDefinition? targetCast) && targetCast is not null
                    && TryFindCastPlacement(profile.StaticNpcs, targetCast) is { } castPlacement)
                {
                    return castPlacement.Position;
                }
            }
        }
        if (entry.Origin.Kind == ActorOriginKind.SeededSlot
            && entry.Origin.SiteProfile?.Require() == profile.ProfileKey
            && entry.Origin.SlotKey is { } slotKey)
        {
            if (profile.Population.FirstOrDefault(p => StringComparer.Ordinal.Equals(p.Id, slotKey)) is { } pop)
                return pop.Position;
            if (profile.StaticNpcs.FirstOrDefault(p => StringComparer.Ordinal.Equals(p.Id, slotKey)) is { } stat)
                return stat.Position;
        }
        if (entry.Origin.Kind == ActorOriginKind.CastIndividual
            && entry.Origin.CastId is { Length: > 0 } homeCastId
            && _definitions.TryGetCastOrNoble(homeCastId, out DaggerfallCastIndividualDefinition? homeCast) && homeCast is not null
            && TryFindCastPlacement(profile.StaticNpcs, homeCast) is { } ownCastPlacement)
        {
            return ownCastPlacement.Position;
        }
        if (entry.Pose is { } p)
            return new WorldPoint(p.X, p.Y, p.Z);
        if (entry.Location?.Pose is { } lp)
            return new WorldPoint(lp.X, lp.Y, lp.Z);
        if (profile.StaticNpcs.Count > 0)
        {
            // Place relocated visitors/exiles cleanly beside an interior host NPC rather than on top of the entrance door,
            // using a deterministic per-actor offset so multiple exiles in the same refuge never overlap.
            ulong slotHash = unchecked((ulong)entry.DurableId);
            int anchorIndex = checked((int)(slotHash % (ulong)profile.StaticNpcs.Count));
            WorldPoint anchor = profile.StaticNpcs[anchorIndex].Position;
            float angle = ((slotHash >> 4) % 8UL) * (MathF.PI / 4f);
            float offsetX = MathF.Cos(angle) * 1.15f;
            float offsetZ = MathF.Sin(angle) * 1.15f;
            return new WorldPoint(anchor.X + offsetX, anchor.Y, anchor.Z + offsetZ);
        }
        if (profile.Population.Count > 0)
        {
            WorldPoint anchor = profile.Population[0].Position;
            return new WorldPoint(anchor.X + 1.0f, anchor.Y, anchor.Z + 0.6f);
        }
        if (profile.Project.PlayerPosition is { } playerPos)
            return playerPos;
        return default;
    }

    /// <summary>
    /// Materializes one deterministic exterior walker or off-hours closed-building static NPC inside a tavern,
    /// temple, or residential interior under its exact home <see cref="ActorOrigin"/> and <paramref name="durableId"/>.
    /// Hydrates any sparse <see cref="DaggerfallActorLedger"/> social/vitals/combat state while tagging the actor
    /// as a transient scheduled visitor so untouched visitors write zero save bytes and touched visitors never
    /// acquire a permanent <c>AtSite</c> lock or overwrite their home pose.
    /// </summary>
    internal long? MaterializeScheduledInteriorVisitor(
        DaggerfallSiteProfile destination,
        DaggerfallSiteAppearance appearance,
        long durableId,
        ActorOrigin homeOrigin,
        DaggerfallNpcKind kind,
        string homeSlotId,
        DaggerfallNpcAppearance look,
        string role,
        IReadOnlyList<string> services,
        WorldPoint standPosition,
        float headingRadians = 0f,
        string? familyId = null,
        string? displayName = null,
        ActorHarmPolicyKind? harm = null,
        ActorInteractionPolicyKind? interaction = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(homeOrigin);
        ArgumentNullException.ThrowIfNull(services);
        if (destination.Site is not { } site || BanishedActors.Contains(durableId) || _actors.TryGet(durableId, out _))
            return null;

        ActorLedgerEntry? delta = _actorLedger.TryGet(durableId, out ActorLedgerEntry? existingDelta) ? existingDelta : null;
        if (delta?.Location?.Kind is ActorLocationKind.Dead or ActorLocationKind.Removed
            or ActorLocationKind.WithParty or ActorLocationKind.OnOverlandBand or ActorLocationKind.OffStage)
            return null;
        if (delta?.Location is { Kind: ActorLocationKind.AtSite, Profile: { } relocatedProfile }
            && relocatedProfile.Require() != destination.ProfileKey
            && relocatedProfile.Require() != homeOrigin.SiteProfile?.Require())
            return null;

        DaggerfallWorldProfileKey homeProfile = homeOrigin.SiteProfile?.Require() ?? destination.ProfileKey;
        DaggerfallSiteRecord homeLocation = _definitions.Locations.Records.Single(record => record.Id == homeProfile.Site);
        DaggerfallNpcSite homeBinding = ResolveHomeSocialBinding(homeProfile, homeLocation);

        if (!_npcs.TryGet(durableId, out DaggerfallNpc? npc))
        {
            _npcs.RegisterDeterministic(durableId, kind, homeSlotId, homeBinding, look, role, services,
                displayName, homeProfile: homeProfile, familyId: familyId);
            npc = _npcs.Require(durableId);
        }
        else if (npc.Presence == DaggerfallNpcPresence.Removed)
        {
            return null;
        }
        else if (npc.Presence != DaggerfallNpcPresence.Active)
        {
            _npcs.SetPresence(durableId, DaggerfallNpcPresence.Active);
            npc = _npcs.Require(durableId);
        }

        ActorOrigin resolvedOrigin = homeOrigin with
        {
            HarmPolicy = harm ?? homeOrigin.HarmPolicy,
            InteractionPolicy = interaction ?? homeOrigin.InteractionPolicy,
        };
        ActorState actor = MaterializeDeterministicNpc(
            npc,
            resolvedOrigin,
            standPosition,
            Vector3.Zero,
            delta,
            isRelocated: false,
            siteProfile: destination,
            staticPlacement: null,
            baselineFamilyId: familyId ?? npc.FamilyId,
            isScheduledVisitor: true);
        // Always stand the visitor at their interior stand slot even if their sparse ledger carries a home-site pose.
        actor.ApplyPose(new ActorPose(standPosition, headingRadians));
        if (actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? originComp))
            originComp.SetBaselinePose(standPosition);

        if (!TryAdmitDirectionalMobileAppearance(destination, appearance, durableId)
            && destination.BillboardSprites.TryGetValue((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord), out NormalizedBillboardSprite? sprite))
        {
            appearance.AdmitActor(durableId, sprite.Standing((npc.Appearance.BillboardArchive, npc.Appearance.BillboardRecord)));
        }
        _npcs.Bind(durableId, destination.ProfileKey);
        _npcs.ReleasePose(durableId);
        return durableId;
    }


    private static DaggerfallNpcSite ResolveHomeSocialBinding(DaggerfallWorldProfileKey homeProfile, DaggerfallSiteRecord homeLocation)
    {
        if (homeProfile.Kind == DaggerfallWorldProfileKind.Exterior)
            return new DaggerfallNpcSite(homeProfile.Site.Region, homeLocation.Name, string.Empty);
        if (homeProfile.Kind == DaggerfallWorldProfileKind.Interior
            && DaggerfallWorldProfileIds.TryParse(homeProfile.LogicalId, out _, out DaggerfallSiteBuildingId? homeBuilding)
            && homeBuilding is { } hb)
            return new DaggerfallNpcSite(homeProfile.Site.Region, homeLocation.Name, $"{hb.BlockX}/{hb.BlockY}/{hb.Index}", homeProfile.LogicalId);
        return new DaggerfallNpcSite(homeProfile.Site.Region, homeLocation.Name, string.Empty, homeProfile.LogicalId);
    }

    private ActorState MaterializeDeterministicNpc(DaggerfallNpc npc, ActorOrigin origin, WorldPoint baselineProfilePose,
        Vector3 translation, ActorLedgerEntry? delta, bool isRelocated = false, DaggerfallSiteProfile? siteProfile = null,
        DaggerfallStaticNpcPlacement? staticPlacement = null, string? baselineFamilyId = null,
        bool isScheduledVisitor = false)
    {
        WorldPoint worldPose = DaggerfallSceneOrigin.Shift(baselineProfilePose, translation);
        string? spawnerId = delta?.PartyContract is { } activePartyContract
            && (activePartyContract.HostileBetrayal || delta.Social?.StagedPartyRole == ActorPartyRole.Companion)
                ? activePartyContract.SpawnerId
                : staticPlacement?.SpawnerId ?? origin.SpawnerId;
        string? resolvedFamily = baselineFamilyId ?? staticPlacement?.FamilyId ?? npc.FamilyId;
        DaggerfallNpc npcWithFamily = resolvedFamily is not null && !StringComparer.Ordinal.Equals(npc.FamilyId, resolvedFamily)
            ? npc with { FamilyId = resolvedFamily }
            : npc;
        ActorState actor = DaggerfallActorFactory.CreateCivilianActor(_mechanics, _actors, _inventoryStore, npcWithFamily,
            new ActorPose(worldPose, 0f), _definitions, out DaggerfallActorDefinition definition,
            spawnerId: spawnerId);
        if ((staticPlacement?.Harm ?? origin.HarmPolicy) is { } resolvedHarm)
            actor.Actor.Get<ActorHarmPolicy>().Set(resolvedHarm);
        if ((staticPlacement?.Interaction ?? origin.InteractionPolicy) is { } resolvedInteraction)
            actor.Actor.Get<ActorInteractionPolicy>().Set(resolvedInteraction);
        DaggerfallStatsSave baselineStats = DaggerfallStatsSaveBoundary.Capture(actor.Stats, actor.Actor.Entity);
        actor.Actor.Add(new ActorOriginComponent(origin, baselineProfilePose, 0f, baselineStats, npcWithFamily, isRelocated, isScheduledVisitor));
        try
        {
            if (!_definitionsByActor.TryAdd(npc.DurableId, definition))
                throw new InvalidOperationException($"Deterministic NPC {npc.DurableId} already has a runtime actor definition.");
            if (delta?.Combat?.DetachedInventory is null)
                GrantInitialLoadout(actor, definition);
            if (delta is not null) ApplySparseLedgerDelta(actor, npc, delta, translation, siteProfile);
            return actor;
        }
        catch
        {
            _definitionsByActor.Remove(npc.DurableId);
            _actors.Entities.Destroy(ActorsState.Identity(npc.DurableId));
            throw;
        }
    }

    private void ApplySparseLedgerDelta(ActorState actor, DaggerfallNpc npc, ActorLedgerEntry delta, Vector3 translation,
        DaggerfallSiteProfile? siteProfile = null)
    {
        if (string.Equals(delta.Combat?.PromotedArchetype, DaggerfallArchetypeIds.Guard, StringComparison.Ordinal))
            _ = ApplyCityWatchPromotion(actor, grantEquipment: false, swapAppearance: false, siteProfile);
        if (delta.Vitals is { } vitals)
            DaggerfallActorFactory.RestoreStats(actor.Actor, vitals.Stats);
        if (delta.Location?.Kind == ActorLocationKind.Dead)
            actor.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).SetCurrent(0, clamp: true);
        if (delta.Pose is { } pose)
            actor.ApplyPose(new ActorPose(DaggerfallSceneOrigin.Shift(new WorldPoint(pose.X, pose.Y, pose.Z), translation), pose.HeadingRadians));
        if (delta.Combat is { } combat)
        {
            DaggerfallEnemyPerceptionMemory memory = actor.Actor.Get<DaggerfallEnemyPerceptionMemory>();
            memory.SetForcedHostile(combat.ForcedHostile);
            memory.LanguagePacified = combat.LanguagePacified;
            memory.MagicallyPacified = combat.MagicallyPacified;
            if (combat.LairTruce is bool lairTruce) memory.LairTruce = lairTruce;
            if (combat.InfightingOverride is bool infighting) memory.FactionInfighting = infighting;
            if (combat.TeamOverride is { } teamOverride)
                actor.Actor.Get<FactionComponent>().SetTeamOverride(teamOverride);
            if (combat.DetachedInventory is not null || combat.DetachedCorpse is not null || combat.DetachedEffects is { Length: > 0 })
            {
                _restoreDetachedState?.Invoke(combat.DetachedInventory, combat.DetachedCorpse, combat.DetachedEffects);
                ActorCombatStateDiff? clearedCombat = combat with
                {
                    DetachedInventory = null,
                    DetachedCorpse = null,
                    DetachedEffects = null,
                };
                if (!clearedCombat.ForcedHostile && !clearedCombat.LanguagePacified && !clearedCombat.MagicallyPacified
                    && clearedCombat.TeamOverride is null && clearedCombat.WabbajackDefinition is null
                    && !clearedCombat.WabbajackActive && !clearedCombat.Passive && clearedCombat.SpawnDistance == 0
                    && !clearedCombat.PlayerAllied && clearedCombat.CorruptionOrigin is null
                    && clearedCombat.EncounterBandId is null && clearedCombat.PromotedArchetype is null
                    && clearedCombat.InfightingOverride is null && clearedCombat.LairTruce is null)
                {
                    clearedCombat = null;
                }
                ActorLocationOverride? clearedLocation = delta.Location switch
                {
                    { Kind: ActorLocationKind.AtSite, Detached: true, Profile: { } locProfile } =>
                        delta.Origin.SiteProfile?.Require() == locProfile.Require()
                            && string.IsNullOrWhiteSpace(delta.Location.TargetSlotId)
                            ? null
                            : delta.Location with { Detached = false },
                    { Kind: ActorLocationKind.Dead, Detached: true } => delta.Location with { Detached = false },
                    _ => delta.Location,
                };
                _actorLedger.Upsert(delta with { Combat = clearedCombat, Location = clearedLocation });
            }
            else if (delta.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Detached: true })
            {
                ActorLocationOverride? clearedLocation = delta.Location is { Kind: ActorLocationKind.AtSite, Profile: { } detProfile }
                    && delta.Origin.SiteProfile?.Require() == detProfile.Require()
                    && string.IsNullOrWhiteSpace(delta.Location.TargetSlotId)
                    ? null
                    : delta.Location with { Detached = false };
                _actorLedger.Upsert(delta with { Location = clearedLocation });
            }
        }
        else if (delta.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Detached: true })
        {
            ActorLocationOverride? clearedLocation = delta.Location is { Kind: ActorLocationKind.AtSite, Profile: { } detProfile }
                && delta.Origin.SiteProfile?.Require() == detProfile.Require()
                && string.IsNullOrWhiteSpace(delta.Location.TargetSlotId)
                ? null
                : delta.Location with { Detached = false };
            _actorLedger.Upsert(delta with { Location = clearedLocation });
        }
        if (delta.Referral is { } referral)
        {
            if (!string.IsNullOrWhiteSpace(referral.DisplayNameOverride))
                _npcs.SetDisplayName(npc.DurableId, referral.DisplayNameOverride);
            if (actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? refOverlay))
            {
                if (referral.Tags is { Length: > 0 })
                    foreach (string tag in referral.Tags)
                        refOverlay.RecordReferralTag(tag);
                if (referral.Vouches is { Length: > 0 })
                    foreach (ActorVouchRecord vouch in referral.Vouches)
                        refOverlay.RecordVouch(vouch);
            }
        }
        if (delta.Social is { } social)
        {
            if (!string.IsNullOrWhiteSpace(social.DisplayNameOverride))
                _npcs.SetDisplayName(npc.DurableId, social.DisplayNameOverride);
            if (!string.IsNullOrWhiteSpace(social.Role) && !string.Equals(npc.Role, social.Role, StringComparison.Ordinal))
                _npcs.SetRole(npc.DurableId, social.Role);
            if (actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? overlay))
            {
                if (social.FamilyIdCleared)
                    overlay.FamilyId = null;
                else if (!string.IsNullOrWhiteSpace(social.FamilyId))
                    overlay.FamilyId = social.FamilyId;
                if ((social.FamilyIdCleared || !string.IsNullOrWhiteSpace(social.FamilyId))
                    && actor.Actor.TryGet<ActorPersonComponent>(out ActorPersonComponent? personComp))
                    personComp.Snapshot = personComp.Snapshot with { FamilyId = overlay.FamilyId };
                overlay.Met = social.Met;
                overlay.LastFavourDay = social.LastFavourDay;
                overlay.IsMuted = social.Muted;
                overlay.EscortPortraitMedia = social.EscortPortrait;
                overlay.EscortOrder = social.EscortOrder;
                overlay.StagedPartyRole = social.StagedPartyRole?.ToString();
                if (social.WitnessedCrimes is { Length: > 0 })
                    foreach (string operationId in social.WitnessedCrimes)
                        overlay.RecordWitnessedCrime(operationId);
                if (social.ReferralTags is { Length: > 0 })
                    foreach (string tag in social.ReferralTags)
                        overlay.RecordReferralTag(tag);
                if (social.Vouches is { Length: > 0 })
                    foreach (ActorVouchRecord vouch in social.Vouches)
                        overlay.RecordVouch(vouch);
            }
        }
        if (!actor.IsDefeated && delta.PartyContract is { } partyContract)
        {
            if (partyContract.HostileBetrayal)
            {
                ApplyPartyHireSpec(actor.DurableId, partyContract.SpawnerId, grantEquipment: false);
                ClearPartyHireSpec(actor.DurableId, hostileBetrayal: true);
            }
            else if (delta.Social?.StagedPartyRole == ActorPartyRole.Companion)
            {
                ApplyPartyHireSpec(actor.DurableId, partyContract.SpawnerId, grantEquipment: false);
            }
        }
    }

    /// <summary>
    /// Releases a departing site's actors after their delta was captured: target-bound effects are
    /// suspended, owned item entities released with their durable identities kept for the delta,
    /// and the actor, its corpse container and its appearance retired.
    /// </summary>
    internal void UnloadSite(DaggerfallSiteProfile source, IReadOnlyList<DaggerfallDynamicActorSave>? retained,
        DaggerfallSiteAppearance? siteAppearance = null, IReadOnlySet<long>? actorIds = null)
    {
        IEnumerable<long> authored = source.Project.Actors.Keys;
        IEnumerable<long> dynamic = retained?.Select(actor => actor.EntityId) ?? [];
        IEnumerable<long> deterministic = _actors.All
            .Where(actor => actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? originComp)
                && originComp.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual
                && !originComp.Origin.IsFixedPlacement
                && (_npcs.TryGet(actor.DurableId, out DaggerfallNpc? npc) && npc.Profile == source.ProfileKey
                    || originComp.Origin.SiteProfile?.Require() == source.ProfileKey))
            .Select(actor => actor.DurableId);
        long[] ids = actorIds is null
            ? [.. authored.Concat(dynamic).Concat(deterministic).Distinct().Order()]
            : [.. actorIds.Order()];
        // The delta was captured while these actors and their target-bound contributions were live.
        // Detach every target lifecycle before destroying Engine entities; effects on a live player
        // with one of these actors as caster remain active by durable caster identity.
        _ = _effects.SuspendTargets(ids);
        foreach (long id in ids) UnloadActor(id, siteAppearance);
    }

    /// <summary>
    /// Retires a dynamic actor an inactive site keeps, from what its site's delta holds of it. The detached representation
    /// has no Engine entities left to destroy, so retirement removes every durable relationship directly and keeps the
    /// allocator tombstones: the items it and its corpse hold (with Magic's references to them), their stacks, its
    /// effects, its corpse container and its identity. The deltas that held it are the site crossing's to let go, and
    /// the item owners go after the delta that kept it (<see cref="ReleaseDetachedOwners"/>).
    /// </summary>
    /// <param name="inventories">The delta's actor inventories; this actor's are read from them.</param>
    /// <param name="corpses">The delta's corpses; this actor's is read from them.</param>
    /// <param name="requiredDefinition">The definition the caller expects the actor to carry, or null for any.</param>
    /// <param name="cancelCastingItemReferences">Magic's casting lets go of a retired item (it is composed after the roster).</param>
    internal void RetireDetached(DaggerfallDynamicActorSave actor, IReadOnlyList<DaggerfallActorInventorySave> inventories,
        IReadOnlyList<DaggerfallCorpseSave> corpses, string? requiredDefinition, Action<ulong> cancelCastingItemReferences)
    {
        long npcId = actor.EntityId;
        if (requiredDefinition is not null && !StringComparer.Ordinal.Equals(actor.Definition, requiredDefinition))
            throw new InvalidOperationException($"Detached NPC actor {npcId} does not carry the required runtime definition.");

        foreach (ulong itemId in inventories
            .Where(inventory => inventory.EntityId == npcId)
            .SelectMany(inventory => inventory.Inventory.UniqueItems.Select(item => item.EntityId))
            .Concat(corpses.Where(corpse => corpse.ActorId == npcId)
                .SelectMany(corpse => corpse.UniqueItems.Select(item => item.EntityId)))
            .Distinct())
        {
            _itemInstances.RemoveUnique(itemId);
            _effects.CancelItemReferences(itemId);
            cancelCastingItemReferences(itemId);
            DurableIdentityReference identity = new(DurableIdentityKind.Item, itemId);
            if (_identities.Classify(identity) == DurableIdentityClassification.Live)
                _uniqueItems.Remove(identity);
        }

        foreach (var inventory in inventories.Where(value => value.EntityId == npcId))
            foreach (var stack in inventory.Inventory.Stacks)
                _itemInstances.RetireRetainedStack(DaggerfallItemOwner.Actor(npcId), InventoryStackId.Parse(stack.StackId));
        foreach (var corpse in corpses.Where(value => value.ActorId == npcId))
            foreach (var stack in corpse.Stacks)
                _itemInstances.RetireRetainedStack(DaggerfallItemOwner.Corpse(npcId), InventoryStackId.Parse(stack.StackId));
        _effects.CancelActorReferences(npcId);

        DaggerfallCorpseSave? corpseSave = corpses.SingleOrDefault(value => value.ActorId == npcId);
        if (corpseSave is not null)
        {
            DurableIdentityReference persisted = new(DurableIdentityKind.Container, corpseSave.ContainerId);
            if (_corpseLoot.TryGetContainerIdentity(npcId, out DurableIdentityReference mapped)
                && mapped != persisted)
                throw new InvalidOperationException($"Detached actor {npcId} has changed its corpse container identity.");
            if (!_corpseLoot.Retire(npcId)
                && _identities.Classify(persisted) == DurableIdentityClassification.Live)
                _identities.Remove(persisted);
        }

        DurableIdentityReference actorIdentity = ActorsState.Identity(npcId);
        if (_identities.Classify(actorIdentity) == DurableIdentityClassification.Live)
            _identities.Remove(actorIdentity);
        if (_actorLedger.TryGet(npcId, out ActorLedgerEntry? detachedPerson) && detachedPerson is { Social: not null })
            _actorLedger.MarkRemoved(npcId, detachedPerson.Origin, detachedPerson.Social);
        else
            _actorLedger.Remove(npcId);
        _actorLedger.StripDetachedEffectsOf(npcId);
    }

    /// <summary>A retired detached actor's item owners, its own and its corpse's, let go.</summary>
    internal void ReleaseDetachedOwners(long actorId)
    {
        _itemInstances.RemoveOwner(DaggerfallItemOwner.Actor(actorId));
        _itemInstances.RemoveOwner(DaggerfallItemOwner.Corpse(actorId));
    }

    /// <summary>Detaches one canonical actor while its values and identities remain in a site delta.</summary>
    internal void UnloadActor(long id, DaggerfallSiteAppearance? siteAppearance = null)
    {
        _ = _effects.SuspendTargets([id]);
        if (!_actors.TryGet(id, out ActorState? actor)) return;
        _closeLoot(actor.DurableId);
        DestroySiteOwnedUniqueItems(actor);
        _definitionsByActor.Remove(actor.DurableId);
        _dynamicActors.Remove(actor.DurableId);
        // Authored and spawned placements share the same appearance owner. A cell unload must
        // retire both kinds so no sprite/animation wrapper outlives its admitted location.
        (siteAppearance ?? Appearance).RetireActor(actor.DurableId);
        _corpseLoot.Unload(actor.DurableId);
        _actors.Entities.Destroy(ActorsState.Identity(actor.DurableId));
    }

    /// <summary>
    /// Creates a destination site's authored placements and its retained spawned actors. The
    /// caller restores the delta's inventories, corpses and effects onto them afterwards.
    /// </summary>
    internal void MaterializeSite(DaggerfallSiteProfile destination, IReadOnlyList<DaggerfallActorSave>? saves,
        IReadOnlyList<DaggerfallDynamicActorSave>? retained, IEnumerable<long>? banished,
        bool restoreAuthoredAppearance = false, DaggerfallSiteProfile? siteProfile = null, DaggerfallSiteAppearance? siteAppearance = null)
    {
        // Banishment is a session-wide durable identity fact. A second resident profile must not
        // clear an earlier profile's tombstones while it is being admitted.
        if (banished is not null) BanishedActors.UnionWith(banished);
        DaggerfallSiteAppearance appearance = siteAppearance ?? _appearance();
        Dictionary<long, DaggerfallActorSave> saved = saves?.ToDictionary(value => value.EntityId) ?? [];
        foreach (AuthoredActor placement in destination.Project.Actors.Values.OrderBy(value => value.EntityId))
        {
            if (BanishedActors.Contains(placement.EntityId) || _actorLedger.IsHomeSlotSuppressed(placement.EntityId, destination.ProfileKey)) continue;
            saved.TryGetValue(placement.EntityId, out DaggerfallActorSave? prior);
            DaggerfallActorDefinition definition = prior?.WabbajackDefinition is { } transformed
                ? DaggerfallWabbajack.RequireDefinition(_definitions, transformed) : _definitions.RequireActor(placement.ActorId);
            ActorState actor = DaggerfallActorFactory.CreateAuthoredActor(_random, _mechanics, _definitions, _actors, _inventoryStore,
                _actorInventories.ItemDefinitions, _itemInstances, placement, prior, destination.ProfileKey);
            if (prior is not null) actor.ApplyPose(new ActorPose(new WorldPoint(prior.X, prior.Y, prior.Z), prior.HeadingRadians));
            else Settle(actor, definition);
            _definitionsByActor.Add(actor.DurableId, definition);
            if (restoreAuthoredAppearance && definition.MobileId is int authoredMobile)
            {
                if (!destination.MobileSprites.TryGetValue(authoredMobile, out NormalizedActorSprite? sprite))
                    throw new InvalidOperationException($"Restored authored actor '{placement.EntityId}' has no admitted mobile {authoredMobile} presentation.");
                string authoredGender = actor.Actor.TryGet<ActorInstanceIdentity>(out ActorInstanceIdentity? authoredIdentity)
                    ? ActorGenderFormat.SpriteKey(authoredIdentity.Gender)
                    : placement.Gender;
                appearance.AddActor(actor.DurableId, sprite.ForGender(authoredGender), authoredMobile);
            }
            if (prior is null) GrantStartingEquipment(actor, definition);
            if (prior?.WabbajackDefinition is not null && definition.MobileId is int changedMobile)
            {
                appearance.RetireActor(actor.DurableId);
                appearance.AddActor(actor.DurableId, destination.MobileSprites[changedMobile], changedMobile);
            }
        }
        if (retained is null) return;
        foreach (DaggerfallDynamicActorSave savedDynamic in retained.OrderBy(actor => actor.EntityId))
            MaterializeRetainedActor(savedDynamic, projectAppearance: true, siteProfile: siteProfile, siteAppearance: siteAppearance);
    }

    /// <summary>Rebuilds a retained actor through the same factory and presentation owner as site re-entry.</summary>
    internal ActorState MaterializeRetainedActor(DaggerfallDynamicActorSave saved, bool projectAppearance = true,
        DaggerfallSiteProfile? siteProfile = null, DaggerfallSiteAppearance? siteAppearance = null)
    {
        try
        {
            var actor = DaggerfallActorFactory.CreateDynamicActor(_random, _mechanics, _definitions, _actors, _inventoryStore,
                _definitionsByActor, saved, _npcs);
            _dynamicActors.Add(saved.EntityId, new DaggerfallActorId(saved.Definition));
            if (_actorLedger.TryGet(saved.EntityId, out ActorLedgerEntry? retainedLedger)
                && retainedLedger?.Social is { } retainedSocial
                && actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? retainedOverlay))
            {
                retainedOverlay.FamilyId = retainedSocial.FamilyId;
                retainedOverlay.Met = retainedSocial.Met;
                retainedOverlay.LastFavourDay = retainedSocial.LastFavourDay;
                retainedOverlay.IsMuted = retainedSocial.Muted;
                retainedOverlay.EscortPortraitMedia = retainedSocial.EscortPortrait;
                retainedOverlay.EscortOrder = retainedSocial.EscortOrder;
                retainedOverlay.StagedPartyRole = retainedSocial.StagedPartyRole?.ToString();
                if (retainedSocial.WitnessedCrimes is { Length: > 0 })
                    foreach (string operationId in retainedSocial.WitnessedCrimes)
                        retainedOverlay.RecordWitnessedCrime(operationId);
                if (retainedSocial.ReferralTags is { Length: > 0 })
                    foreach (string tag in retainedSocial.ReferralTags)
                        retainedOverlay.RecordReferralTag(tag);
                if (retainedSocial.Vouches is { Length: > 0 })
                    foreach (ActorVouchRecord vouch in retainedSocial.Vouches)
                        retainedOverlay.RecordVouch(vouch);
            }
            if (projectAppearance && _definitionsByActor[saved.EntityId].MobileId is int mobileId)
            {
                DaggerfallSiteProfile presentation = siteProfile ?? _profile();
                if (!presentation.MobileSprites.TryGetValue(mobileId, out NormalizedActorSprite? sprite))
                    throw new InvalidOperationException($"Restored dynamic actor '{saved.Definition}' has no admitted mobile {mobileId} presentation.");
                (siteAppearance ?? Appearance).AddActor(saved.EntityId, sprite.ForGender(saved.Gender ?? "unspecified"), mobileId);
            }
            // A corpse that died while its site was unloaded (e.g. a flyer killed mid-air off-stage, #12419)
            // settles onto its own loaded place's floor on return rather than taking another scene's floor height.
            if (projectAppearance && actor.IsDefeated)
                actor.ApplyPose(new ActorPose(_grounding.RestingPosition(actor.Position), actor.HeadingYawRadians));
            // A retained NPC actor owns its pose again; the registry keeps identity and binding only.
            _npcs.ReleasePose(saved.EntityId);
            return actor;
        }
        catch { UnloadActor(saved.EntityId, siteAppearance); throw; }
    }

    /// <summary>
    /// The living creatures a worn enchantment's near-creature condition can see: the group the
    /// ruleset's own enemy-group policy gives them, and where they stand now. The donor flags a
    /// civilian NPC as a humanoid outright, so a civilian definition answers humanoid here too
    /// rather than falling through the enemy-group policy's monster and class arms.
    /// </summary>
    /// <remarks>
    /// Static over the shared definition map because held enchantments first read it while the
    /// session is still composing, before the roster's own presentation dependencies exist.
    /// </remarks>
    internal static IReadOnlyList<DaggerfallNearbyCreature> NearbyCreatures(ActorsState actors,
        IReadOnlyDictionary<long, DaggerfallActorDefinition> definitionsByActor,
        Func<long, bool>? actorGameplayActive = null)
    {
        actorGameplayActive ??= _ => true;
        List<DaggerfallNearbyCreature> nearby = [];
        foreach (ActorState actor in actors.All)
        {
            if (actor.IsDefeated) continue;
            if (!actorGameplayActive(actor.DurableId)) continue;
            if (!definitionsByActor.TryGetValue(actor.DurableId, out DaggerfallActorDefinition? definition)) continue;
            DaggerfallEnemyGroup group = actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm) && !harm.IsCombatant
                ? DaggerfallEnemyGroup.Humanoid
                : DaggerfallFormulaPolicy.EnemyGroupFor(definition);
            nearby.Add(new DaggerfallNearbyCreature(group, actor.Position));
        }
        return nearby;
    }

    /// <summary>Releases live Engine item entities while preserving their durable identities for an inactive-site restore.</summary>
    private void DestroySiteOwnedUniqueItems(ActorState actor)
    {
        _ = RetireInventoryOwners(actor, itemsEnd: false);
    }

    private DaggerfallVitalValues SpawnVitals(DaggerfallActorDefinition definition, int level, long durableId, double healthScale = 1d)
    {
        if ((definition.Capabilities.Scaling == ActorScalingMode.CareerLeveled
                || (definition.TemplateId is null && definition.Kind == DaggerfallActorKinds.EnemyClass))
            && definition.HitPointsPerLevel is int hitPointsPerLevel)
        {
            // Each level roll draws under its own key: a keyed draw is deterministic per key, so
            // reusing one key would repeat the same roll for every level.
            int rollIndex = 0;
            int health = DaggerfallFormulaPolicy.RollEnemyClassMaxHealth(level, hitPointsPerLevel, (minimum, maximum) =>
                checked((int)_random.DrawKeyed(new KeyedRngRequest(
                    DaggerfallRandomKey.Seed,
                    CombatRandomKey.EnemyScope,
                    CombatRandomKey.ClassHealth(durableId, definition.Id.Value, rollIndex++),
                    minimum,
                    maximum)).Value));
            if (Math.Abs(healthScale - 1d) > 1e-6d)
                health = Math.Max(1, checked((int)Math.Round(health * healthScale, MidpointRounding.AwayFromZero)));
            return new DaggerfallVitalValues(health, 0, 0);
        }

        return DaggerfallActorFactory.InitialVitals(_random, definition, durableId);
    }

    /// <summary>Initial site construction uses the same starting items as later actor admission.</summary>
    internal void GrantInitialAuthoredEquipment()
    {
        foreach (var entry in _definitionsByActor.OrderBy(entry => entry.Key))
            if (!_dynamicActors.ContainsKey(entry.Key))
                GrantStartingEquipment(_actors.Get(entry.Key), entry.Value);
    }

    private void GrantStartingEquipment(ActorState actor, DaggerfallActorDefinition definition, DaggerfallGuardTierProfile? guardTier = null)
    {
        bool generatedClassGear = definition.Capabilities.GearPolicy == ActorGearPolicy.GeneratedClassGear
            || (definition.TemplateId is null && definition.Kind == DaggerfallActorKinds.EnemyClass);
        int? fixedVariant = definition.Capabilities.GearPolicy == ActorGearPolicy.FixedVariantGear
            ? definition.Capabilities.FixedEquipmentVariant
            : definition.TemplateId is null ? definition.MobileId switch { 7 or 21 => 0, 8 or 12 => 1, 24 => 2, _ => null } : null;
        if (!generatedClassGear && fixedVariant is null) return;
        if (definition.MobileId is not int mobileId) throw new InvalidOperationException($"Class actor '{definition.Id.Value}' has no equipment mobile id.");
        MechanicsInventoryCoordinator inventory = _actorInventories.InventoryFor(actor.DurableId)
            ?? throw new InvalidOperationException($"Spawned actor {actor.DurableId} has no registered inventory.");
        string gender = _character.Identity.Gender == DaggerfallCharacterGender.Female ? "female" : "male";
        if (guardTier is not null && (definition.Capabilities.CityWatchArrest || mobileId == 146))
        {
            DaggerfallClassEnemyEquipmentPolicy.EquipWatchGuard(_definitions, _random, _itemInstances, _uniqueItems, inventory, _actorInventories.EquipmentFor(actor.DurableId),
                actor.DurableId, _character.Identity.RaceId, gender, guardTier);
            return;
        }
        DaggerfallClassEnemyEquipmentPolicy.Equip(_definitions, _random, _itemInstances, _uniqueItems, inventory, _actorInventories.EquipmentFor(actor.DurableId),
            actor.DurableId, mobileId, _actors.Player.Progression.Level,
            _character.Identity.RaceId,
            gender,
            fixedVariant: fixedVariant);
        if (generatedClassGear)
            DaggerfallClassEnemyEquipmentPolicy.GrantRangedLoadout(_definitions, _random, _itemInstances, _uniqueItems,
                inventory, _actorInventories.EquipmentFor(actor.DurableId), actor.DurableId, mobileId, _actors.Player.Progression.Level,
                _character.Identity.RaceId, gender);
        DaggerfallClassEnemyEquipmentPolicy.CoatStartingWeapon(_random, _itemInstances,
            _actorInventories.EquipmentFor(actor.DurableId), actor.DurableId, mobileId, _actors.Player.Progression.Level);
    }

    private void GrantSpawnLoadout(ActorState actor, DaggerfallActorDefinition definition)
    {
        if (definition.Loadout.Count == 0) return;
        foreach (DaggerfallLoadoutEntry entry in definition.Loadout)
        {
            if (!_definitions.Items.TryGetValue(entry.ItemId, out DaggerfallItemDefinition? item) || !item.IsFungible)
                throw new InvalidOperationException($"Spawned actor '{definition.Id.Value}' loadout carries a unique or missing item, which spawned actors do not equip yet.");
        }

        MechanicsInventoryCoordinator actorInventory = _actorInventories.InventoryFor(actor.DurableId)
            ?? throw new InvalidOperationException($"Spawned actor {actor.DurableId} has no registered inventory.");
        int ordinal = 0;
        foreach (DaggerfallLoadoutEntry entry in definition.Loadout)
        {
            InventoryStackId stackId = DaggerfallInventoryStackIds.ForSpawnLoadout(actor.DurableId, ordinal++);
            actorInventory.Grant(new InventoryGrant(new InventoryItemId(entry.ItemId.Value), stackId, entry.Quantity));
            _itemInstances.RegisterDefaultStack(DaggerfallItemOwner.Actor(actor.DurableId),
                new InventoryStack(stackId, ItemDefinitionId.Parse(entry.ItemId.Value), entry.Quantity), _definitions.Items[entry.ItemId]);
        }
    }

    private void GrantInitialLoadout(ActorState actor, DaggerfallActorDefinition definition)
    {
        if (definition.Loadout.Count == 0) return;
        MechanicsInventoryCoordinator? actorInventory = _actorInventories.InventoryFor(actor.DurableId);
        if (actorInventory is null) return;
        int ordinal = 0;
        foreach (DaggerfallLoadoutEntry entry in definition.Loadout)
        {
            if (!_definitions.Items.TryGetValue(entry.ItemId, out DaggerfallItemDefinition? item) || !item.IsFungible)
                continue;
            InventoryStackId stackId = DaggerfallInventoryStackIds.ForInitialLoadout(actor.DurableId, ordinal++);
            actorInventory.Grant(new InventoryGrant(new InventoryItemId(entry.ItemId.Value), stackId, entry.Quantity));
            _itemInstances.RegisterDefaultStack(DaggerfallItemOwner.Actor(actor.DurableId),
                new InventoryStack(stackId, ItemDefinitionId.Parse(entry.ItemId.Value), entry.Quantity), item);
        }
    }

    /// <summary>
    /// Empties the retiring actor's inventory, equipment and corpse container and retires those owners
    /// from the shared inventory store in one edit, so the store keeps no registration for an actor that
    /// no longer exists. Returns the unique items they held, whose identities the caller retires when the items end.
    /// </summary>
    /// <param name="itemsEnd">Whether the items end with the actor, or stay in what its unloaded site keeps.</param>
    private IReadOnlyList<DurableIdentityReference> RetireInventoryOwners(ActorState actor, bool itemsEnd)
    {
        List<DurableIdentityReference> unique = [];
        using DaggerfallContainerEdit edit = _containers.Edit();
        if (actor.Actor.Has<InventoryComponent>())
        {
            edit.TakeOffAll(actor.Actor.Entity);
            unique.AddRange(edit.Retire(new DaggerfallContainer(actor.Actor.Entity), itemsEnd));
        }
        if (actor.Actor.TryGet<CorpseLootComponent>(out CorpseLootComponent? corpse) && corpse.HasRegisteredInventory)
            unique.AddRange(edit.Retire(new DaggerfallContainer(corpse.Owner), itemsEnd));
        if (!edit.Publish()) throw new InvalidOperationException($"The items of actor {actor.DurableId} could not be retired: {edit.Refusal}.");
        return unique;
    }

    /// <summary>
    /// Destroys the items one retiring actor owns — carried, equipped, and in its corpse — and tombstones
    /// the unique ones' identities so the save never reissues them.
    /// </summary>
    private void DestroyOwnedItems(long durableId)
    {
        if (!_actors.TryGet(durableId, out ActorState? actor)) return;
        foreach (DurableIdentityReference item in RetireInventoryOwners(actor, itemsEnd: true))
        {
            _ = _effects.CancelItemReferences(item.Value);
            _uniqueItems.Remove(item);
        }
    }
}

/// <summary>
/// Settles a placed or spawned actor onto the floor below its marker through the Engine's own spatial ray query, raised
/// by how far above it the actor stands (<see cref="DaggerfallDefinitions.StandsAboveFloor"/>: a walker on it, a
/// hovering flyer at its hover); a marker stands about a metre over a dungeon's floor, and an idle actor is never stepped,
/// so one left there floats (#11459). A placement with no floor within reach below stays where it was put and is
/// reported. A point placed under the open ground of an exterior (a height guessed before the ground streamed in) is
/// looked down from that ground, so the ray finds it; should it not, the actor stands on that ground, never under it.
/// </summary>
/// <param name="unplaced">Told of each placement no floor was found under, in words.</param>
internal sealed class DaggerfallActorGrounding(ISpatialService spatialService, SpatialMovementSystem spatial, float probeLift, double probeDistance,
    Action<string>? unplaced = null)
{
    private readonly List<(long Id, ActorState Actor, float Above)> _awaitingFloor = [];
    private readonly List<(long Id, ActorState Actor, Action<ActorState> Place)> _awaitingPlacement = [];

    /// <summary>
    /// Whether the floor under newly placed actors may still be on its way: a staged site change has collision held or
    /// being prepared. Such actors are settled by <see cref="GroundAwaiting"/> once it is live.
    /// </summary>
    internal Func<bool> FloorPending { get; set; } = static () => false;

    /// <summary>Runs <paramref name="place"/> for <paramref name="actor"/> immediately, or once deferred site collision is live.</summary>
    internal void PlaceWhenReady(ActorState actor, Action<ActorState> place)
    {
        if (FloorPending())
        {
            _awaitingPlacement.Add((actor.DurableId, actor, place));
            return;
        }
        place(actor);
    }

    /// <summary>The height of the active exterior's open ground under a point, or null where there is none (#11212).</summary>
    internal Func<WorldPoint, float?> TerrainHeight { get; set; } = static _ => null;

    /// <summary>Places <paramref name="actor"/> <paramref name="above"/> metres over the floor under it, once that floor is live.</summary>
    internal void Ground(ActorState actor, float above = 0F)
    {
        if (FloorPending())
        {
            _awaitingFloor.Add((actor.DurableId, actor, above));
            return;
        }
        // RDB marker heights are probe origins, not floor contacts. Unlike DFU's centered
        // capsule, our navigation pose is the sprite's base.
        if (FloorUnder(actor.Position, probeDistance) is { } floor)
            actor.ApplyPose(new ActorPose(floor with { Y = floor.Y + above }, actor.HeadingYawRadians));
        else
        {
            WorldPoint placed = actor.Position, open = Above(placed);
            if (open != placed) actor.ApplyPose(new ActorPose(open with { Y = open.Y + above }, actor.HeadingYawRadians));
            unplaced?.Invoke($"Actor {actor.DurableId} placed at {placed} has no floor within {probeDistance} m below it and {(open != placed ? "stands on the open ground over it" : "stays there")}.");
        }
    }

    /// <summary>
    /// Settles the actors placed while their floor was pending, those of them still live: still in the store under their
    /// identity, and as the same entity, not one retired and spawned again under it meanwhile. The identity is the one
    /// taken when it began waiting: a retired actor's entity is gone, and nothing can be read from it (#11372).
    /// </summary>
    internal void GroundAwaiting(ActorsState actors)
    {
        (long Id, ActorState Actor, float Above)[] awaiting = [.. _awaitingFloor];
        _awaitingFloor.Clear();
        foreach ((long id, ActorState actor, float above) in awaiting)
            if (actors.TryGet(id, out ActorState live) && live.Actor.Entity == actor.Actor.Entity) Ground(actor, above);
        (long Id, ActorState Actor, Action<ActorState> Place)[] placements = [.. _awaitingPlacement];
        _awaitingPlacement.Clear();
        foreach ((long id, ActorState actor, Action<ActorState> place) in placements)
            if (actors.TryGet(id, out ActorState live) && live.Actor.Entity == actor.Actor.Entity) place(live);
    }

    /// <summary>
    /// How far below a falling thing's point the floor is looked for: a corpse of a flyer killed in the air or a
    /// pile dropped from the player's body centre. Beyond it nothing lies, and the thing stays where it was.
    /// </summary>
    internal const double FallDistance = 64d;

    /// <summary>The floor under a thing that falls to rest: a dropped pile, a treasure marker, or a corpse.</summary>
    internal WorldPoint RestingPosition(WorldPoint position) => GroundPosition(position, FallDistance);

    internal WorldPoint GroundPosition(WorldPoint position, double? maximumDistance = null) =>
        FloorUnder(position, maximumDistance ?? probeDistance) ?? Above(position);

    /// <summary>The floor within <paramref name="distance"/> below a point, looked for from the open ground over it if any; null with none.</summary>
    private WorldPoint? FloorUnder(WorldPoint position, double distance)
    {
        SpatialHit floor = spatialService.CastRay(new SpatialRaycastRequest(
            spatial.Session,
            Above(position).ToVector() + Vector3.UnitY * probeLift,
            -Vector3.UnitY,
            distance,
            new SpatialQueryFilter(uint.MaxValue, uint.MaxValue), default, default, default));
        return floor.Present && !floor.StartSolid && floor.Normal.Y > 0f ? WorldPoint.From(floor.Point) : null;
    }

    /// <summary>A point, or the open ground over it where an exterior's ground stands above it.</summary>
    private WorldPoint Above(WorldPoint position) =>
        TerrainHeight(position) is float ground && ground > position.Y ? position with { Y = ground } : position;
}
