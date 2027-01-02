using System.Text.Json;
using System.Text.Json.Serialization;
using Rusty.Engine;
using RustyWorlds.Actors;
using WorldRpg.Kit;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.Modules.Encounters;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;
using WorldRpg.Rulesets.Daggerfall.Banking;
using WorldRpg.Rulesets.Daggerfall.Property;
using WorldRpg.Rulesets.Daggerfall.Travel;
using WorldRpg.Rulesets.Daggerfall.Crime;
using WorldRpg.Rulesets.Daggerfall.Guilds;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// A current save resolved against the admitted content: every relationship the restore relies on has
/// been checked, and the persisted identity ledger was rebuilt once and is handed to the session as its
/// live allocator.
/// </summary>
/// <param name="Payload">The validated payload.</param>
/// <param name="Identities">The persisted durable identity ledger, rebuilt once for validation and play.</param>
/// <param name="TombstonedActors">Actor identities the ledger had already retired when the save was made.</param>
internal sealed record DaggerfallResolvedRestore(DaggerfallSavePayload Payload, DurableIdentityAllocator Identities, IReadOnlySet<long> TombstonedActors, DaggerfallDefinitions Definitions);

/// <summary>Daggerfall's complete current state. The Host stores its encoded bytes without interpreting them.</summary>
internal sealed record DaggerfallSavePayload(
    DaggerfallPlayerSave Player,
    ActorLedgerEntry[] ActorLedger,
    int Experience,
    int Level,
    DaggerfallInventorySave Inventory,
    DaggerfallCorpseSave[] Corpses,
    DurableIdentityState Identities,
    DaggerfallCombatCooldownSave[] CombatCooldowns,
    DaggerfallCalendarSave Calendar,
    DaggerfallSiteSave Site,
    DaggerfallActorInventorySave[] ActorInventories,
    DaggerfallVariablesSave Variables,
    DaggerfallActiveEffectSave[] ActiveEffects,
    DaggerfallSkillProgressionSave SkillUses,
    DaggerfallSocialSave Social,
    [property: JsonRequired] DaggerfallCharacterSave? Character = null,
    DaggerfallLevelUpSave? LevelUp = null)
{
    /// <summary>The cell of every item in the player's pack grid, as the player left them.</summary>
    [JsonRequired] public DaggerfallPackLayoutSave Pack { get; init; } = null!;
    [JsonRequired]
    public DaggerfallWorldVariantSave[] WorldVariants { get; init; } = [];
    [JsonRequired]
    public DaggerfallSpellDefinition[] CustomSpells { get; init; } = [];
    [JsonRequired]
    public long MagicRounds { get; init; }
    [JsonRequired]
    public double EffectClockMinutes { get; init; }
    [JsonRequired]
    public long NextEffectNumber { get; init; }
    [JsonRequired] public DaggerfallInfectionsSave Infections { get; init; } = DaggerfallInfectionsSave.Empty;
    [JsonRequired] public DaggerfallSummoningSave Summoning { get; init; } = DaggerfallSummoningSave.Empty;
    public long NextCastSequence { get; init; } = 1;
    /// <summary>How many poison rolls the player's admissions have drawn, so later draws continue the keyed sequence.</summary>
    [JsonRequired] public long PoisonDraws { get; init; }
    /// <summary>The player's guard as it was; the keys that held it are not kept. Null, in a save from before it was, is a fresh one.</summary>
    public GuardState? Guard { get; init; }
    [JsonRequired]
    public DaggerfallReadySpell? ReadySpell {get;init;}
    [JsonRequired]
    public DaggerfallDispelRequest? PendingDispel { get; init; }
    [JsonRequired] public string? PendingTeleport { get; init; }
    /// <summary>The real seconds the player has spent in play, which the save slot list shows.</summary>
    [JsonRequired] public double PlaySeconds { get; init; }
    /// <summary>The game's seed for its keyed draws (<see cref="DaggerfallGameRandom"/>), so a load draws as the game did.</summary>
    [JsonRequired] public ulong GameSeed { get; init; }
    /// <summary>The world social seed snapshotted from <see cref="DaggerfallSocialTuning.WorldSocialSeed"/>, separate from <see cref="GameSeed"/>.</summary>
    [JsonRequired] public ulong WorldSocialSeed { get; init; }
    [JsonRequired] public DaggerfallTeleportAnchor? TeleportAnchor { get; init; }
    [JsonRequired] public DaggerfallIdentifyRequest? PendingIdentify { get; init; }
    [JsonRequired] public DaggerfallCreateItemRequest? PendingCreateItem { get; init; }
    /// <summary>How far the player is through the tutorial Help offers, or null when none is under way.</summary>
    [JsonRequired] public DaggerfallTutorialProgress? Tutorial { get; init; }

    /// <summary>Every current quest instance; an empty collection is meaningful current state.</summary>
    [JsonRequired]
    public DaggerfallQuestInstancesSave Quests { get; init; } = new([]);
    /// <summary>Sparse office overrides (office -> holder, previous holder, cause); empty when untouched.</summary>
    [JsonRequired]
    public DaggerfallOfficeLedgerSave OfficeLedger { get; init; } = DaggerfallOfficeLedgerSave.Empty;
    /// <summary>Sparse authored/stubbed world-condition tokens driving visible political surfaces; empty when untouched.</summary>
    [JsonRequired]
    public DaggerfallWorldConditionsSave WorldConditions { get; init; } = DaggerfallWorldConditionsSave.Empty;
    /// <summary>Sparse elapsed-time news and standing wavefronts; empty when untouched.</summary>
    [JsonRequired]
    public DaggerfallWordSpreadSave WordSpread { get; init; } = DaggerfallWordSpreadSave.Empty;
    /// <summary>Sparse settlement-local household grudge/goodwill standings; empty when untouched.</summary>
    public DaggerfallLocalHouseholdsSave LocalHouseholds { get; init; } = DaggerfallLocalHouseholdsSave.Empty;
    /// <summary>Sparse shop bereavement closures, kin inheritances, town replacements, and arrest covers; empty when untouched.</summary>
    public DaggerfallShopContinuitySave ShopContinuity { get; init; } = DaggerfallShopContinuitySave.Empty;
    /// <summary>Sparse active blood-feud vendetta retaliation tracking (hired hunter waves and live aggressors); empty when untouched or settled.</summary>
    public DaggerfallFeudVendettaSave FeudVendetta { get; init; } = DaggerfallFeudVendettaSave.Empty;
    /// <summary>Sparse sealed couriers carrying pending board-game actions or warrants; empty when untouched.</summary>
    [JsonRequired]
    public DaggerfallCourierDispatchesSave CourierDispatches { get; init; } = DaggerfallCourierDispatchesSave.Empty;
    /// <summary>Sparse dungeon/band counter-play progress and unconsumed World-&gt;Board events; empty when untouched.</summary>
    [JsonRequired]
    public DaggerfallConditionCounterplaySave ConditionCounterplay { get; init; } = DaggerfallConditionCounterplaySave.Empty;
    /// <summary>The notice-board bounties the player holds, taken or earned; empty when none.</summary>
    [JsonRequired]
    public DaggerfallNoticeBountiesSave NoticeBounties { get; init; } = DaggerfallNoticeBountiesSave.Empty;
    /// <summary>The political board in play; null when the base pack carries no board (or the save was made before it ran).</summary>
    public DaggerfallPoliticalBoardSave? PoliticalBoard { get; init; }
    /// <summary>The board's rations on the road as convoys (#11180); empty when none is.</summary>
    public DaggerfallRationConvoySave[] RationConvoys { get; init; } = [];
    public DaggerfallConvoyGuardSave? ConvoyGuard { get; init; }
    /// <summary>Every selected RDB door's current state, including a partially completed motion.</summary>
    [JsonRequired]
    public DaggerfallDoorSave[] Doors { get; init; } = [];
    /// <summary>Active profile's motion phases and endpoint intent for admitted action models.</summary>
    [JsonRequired]
    public DaggerfallDungeonMotionSnapshot DungeonMotion { get; init; } = null!;
    /// <summary>Durable map-pixel center and local origin for the active exterior window.</summary>
    [JsonRequired]
    public DaggerfallExteriorCellResidencySave? ExteriorResidency { get; init; }
    /// <summary>Whether the active exterior location cell still owns admitted geometry and actors.</summary>
    public DaggerfallExteriorLocationResidencySave? ExteriorLocationResidency { get; init; }
    /// <summary>Structural detached state (doors and motion) for admitted sites that are currently unloaded.</summary>
    [JsonRequired]
    public DaggerfallSiteDeltaSave[] SiteDeltas { get; init; } = [];
    /// <summary>The current bank balance and generated-gold stack sequence; coins and letters remain inventory entries.</summary>
    [JsonRequired]
    public DaggerfallCurrencySave Currency { get; init; } = new(0, 1);
    /// <summary>The current regional account partition; carried coins and letters stay in inventory state.</summary>
    [JsonRequired]
    public DaggerfallRegionalBankSave Bank { get; init; } = DaggerfallRegionalBankSave.Empty;
    [JsonRequired]
    public DaggerfallLoansSave Loans { get; init; } = DaggerfallLoansSave.Empty;
    [JsonRequired]
    public DaggerfallPropertySave Property { get; init; } = DaggerfallPropertySave.Empty;
    [JsonRequired]
    public long? LastTavernMealMinute { get; init; }
    [JsonRequired]
    public DaggerfallLodgingSave Lodging { get; init; } = DaggerfallLodgingSave.Empty;
    [JsonRequired]
    public DaggerfallExpeditionSave Expedition { get; init; } = DaggerfallExpeditionSave.Closed;
    [JsonRequired]
    public DaggerfallCrimeSave Crime { get; init; } = new([], [], [], 0, 0, 0, 0);
    [JsonRequired]
    public DaggerfallKnightlyOrderClaimStateSave KnightlyClaims { get; init; } = DaggerfallKnightlyOrderClaimStateSave.Empty;
    /// <summary>Movement work accumulated before its next calendar-minute fatigue charge.</summary>
    [JsonRequired]
    public DaggerfallLocomotionSave Locomotion { get; init; } = new(0d);
    /// <summary>Current wall attachment and the donor check timers, independent of transient physical keys.</summary>
    [JsonRequired]
    public DaggerfallClimbingSave Climbing { get; init; } = new(false);
    /// <summary>Remaining equip delay for each hand after an ordinary equipment change.</summary>
    [JsonRequired]
    public DaggerfallHandEquipCountdown EquipCountdown { get; init; } = new(0, 0);
    /// <summary>Accepted water mode and breath continuation, including an admitted submersion timer.</summary>
    [JsonRequired]
    public DaggerfallSwimmingSave Swimming { get; init; } = DaggerfallSwimmingSave.Empty;
    /// <summary>Profile-scoped dungeon exploration, independent of active geometry or door motion.</summary>
    [JsonRequired]
    public DaggerfallDungeonDiscoverySnapshot[] DungeonDiscovery { get; init; } = [];
    /// <summary>Profile-scoped normalized dungeon action state, including activation counts and cooldowns.</summary>
    [JsonRequired]
    public DaggerfallDungeonActionGraphSnapshot[] DungeonActions { get; init; } = [];
    /// <summary>One pending dungeon answer and its stale-submission revision.</summary>
    [JsonRequired]
    public DaggerfallDungeonTextSnapshot DungeonText { get; init; } = new(0, null);
    /// <summary>Resolved encounter outcomes, including outcomes selected before an actor materializes.</summary>
    [JsonRequired]
    public DaggerfallEncounterRuntimeSave Encounters { get; init; } = new([]);
    /// <summary>Persistent player-dropped containers and their current Engine-backed contents.</summary>
    [JsonRequired]
    public DaggerfallGroundContainerSave[] GroundContainers { get; init; } = [];
    /// <summary>Ground container IDs whose loose-item bodies had not come to rest when saved.</summary>
    public long[] UnsettledLooseItems { get; init; } = [];
    /// <summary>Actual inventory owners retaining canonical taken quest items for reoffer.</summary>
    [JsonRequired]
    public DaggerfallQuestCustodySave[] QuestCustody { get; init; } = [];
    /// <summary>Accepted service work that has not reached its concrete service-specific completion.</summary>
    [JsonRequired]
    public DaggerfallServiceStateSave Services { get; init; } = new([]);
    /// <summary>Materialized merchant stock and repair custody keyed by the live provider site.</summary>
    [JsonRequired]
    public DaggerfallMerchantSave[] Merchants { get; init; } = [];
    /// <summary>The last donor quest-provided free skill training time, when one has occurred.</summary>
    [JsonRequired]
    public DaggerfallQuestTrainingSave QuestTraining { get; init; } = new(null);
    /// <summary>Resolved market factors at the last applied calendar day.</summary>
    [JsonRequired]
    public DaggerfallRegionalPriceSave RegionalPrices { get; init; } = null!;
    /// <summary>Resolved climate weather and its next admitted calendar boundary.</summary>
    [JsonRequired]
    public DaggerfallWeatherSave Weather { get; init; } = null!;
    /// <summary>Current mount or ship choice and its return pose.</summary>
    [JsonRequired]
    public DaggerfallTransportSave Transport { get; init; } = DaggerfallTransportSave.Foot;
    /// <summary>The persistent wagon owner and its Engine-backed inventory, if one exists.</summary>
    [JsonRequired]
    public DaggerfallWagonSave? Wagon { get; init; }
    /// <summary>Generated spoken-world events, including their current expiry markers.</summary>
    [JsonRequired]
    public DaggerfallDialogueWorldSave DialogueWorld { get; init; } = DaggerfallDialogueWorldSave.Empty;
    [JsonRequired]
    public DaggerfallNotebookSave Notebook { get; init; } = new([], [], null, 0, 0);
    /// <summary>The dynamic identity kinds owned by the current Daggerfall ruleset.</summary>
    internal static readonly DurableIdentityKind[] PersistedKinds = [DurableIdentityKind.Actor, DurableIdentityKind.Item, DurableIdentityKind.Container];

    /// <summary>Active-site authored placements with full snapshots projected from <see cref="ActorLedger"/>.</summary>
    internal DaggerfallActorSave[] ActiveAuthoredActors(DaggerfallWorldProfileKey activeProfile) =>
        [.. ActorLedger
            .Where(entry => entry.Origin.IsFixedPlacement
                && (entry.Location is null
                    ? entry.Origin.SiteProfile?.Require() == activeProfile
                    : entry.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Detached: false, Profile: { } p } && p.Require() == activeProfile)
                && entry.Vitals is not null && entry.Pose is not null)
            .OrderBy(entry => entry.DurableId)
            .Select(ToActorSave)];

    /// <summary>Active-site dynamically minted actors projected from <see cref="ActorLedger"/>.</summary>
    internal DaggerfallDynamicActorSave[] ActiveDynamicActors(DaggerfallWorldProfileKey activeProfile) =>
        [.. ActorLedger
            .Where(entry => entry.Origin.Kind == ActorOriginKind.Minted
                && entry.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Detached: false, Profile: { } p }
                && p.Require() == activeProfile
                && entry.Vitals is not null && entry.Pose is not null)
            .OrderBy(entry => entry.DurableId)
            .Select(ToDynamicActorSave)];

    /// <summary>Banished authored actor IDs for <paramref name="activeProfile"/> projected from <see cref="ActorLedger"/>.</summary>
    internal long[] ActiveBanishedActors(DaggerfallWorldProfileKey activeProfile) =>
        [.. ActorLedger
            .Where(entry => entry.Origin.IsFixedPlacement
                && entry.Location?.Kind == ActorLocationKind.Removed
                && entry.Origin.SiteProfile?.Require() == activeProfile)
            .Select(entry => entry.DurableId)
            .Order()];

    /// <summary>All banished authored actor IDs across all sites projected from <see cref="ActorLedger"/>.</summary>
    internal long[] AllBanishedActors() =>
        [.. ActorLedger
            .Where(entry => entry.Origin.IsFixedPlacement && entry.Location?.Kind == ActorLocationKind.Removed)
            .Select(entry => entry.DurableId)
            .Order()];

    /// <summary>All NPC registry entries projected from <see cref="ActorLedger"/>.</summary>
    internal DaggerfallNpcSave RestoredNpcs() =>
        new([.. ActorLedger
            .Where(entry => entry.Social is not null)
            .OrderBy(entry => entry.DurableId)
            .Select(ToNpcEntry)]);

    /// <summary>Constructs the factory restore bundle from the single <see cref="ActorLedger"/>.</summary>
    internal DaggerfallActorSaves ToActorSaves(DaggerfallWorldProfileKey activeProfile) =>
        new(Player, ActiveAuthoredActors(activeProfile), ActiveBanishedActors(activeProfile),
            ActiveDynamicActors(activeProfile), Character, ActorLedger,
            ActorInventories.Select(inv => inv.EntityId).ToHashSet());

    private static DaggerfallActorSave ToActorSave(ActorLedgerEntry entry) =>
        new(entry.DurableId, entry.Pose!.X, entry.Pose.Y, entry.Pose.Z, entry.Pose.HeadingRadians, entry.Vitals!.Stats)
        {
            WabbajackDefinition = entry.Combat?.WabbajackDefinition,
            ForcedHostile = entry.Combat?.ForcedHostile ?? false,
            LanguagePacified = entry.Combat?.LanguagePacified ?? false,
            MagicallyPacified = entry.Combat?.MagicallyPacified ?? false,
            LairTruce = entry.Combat?.LairTruce,
        };

    private static DaggerfallDynamicActorSave ToDynamicActorSave(ActorLedgerEntry entry) =>
        new(entry.DurableId, entry.Origin.DefinitionId!, entry.Pose!.X, entry.Pose.Y, entry.Pose.Z,
            entry.Pose.HeadingRadians, entry.Vitals!.Stats)
        {
            Level = entry.Origin.Level ?? 1,
            SpawnDistance = entry.Combat?.SpawnDistance ?? 0,
            Passive = entry.Combat?.Passive ?? false,
            WabbajackActive = entry.Combat?.WabbajackActive ?? false,
            ForcedHostile = entry.Combat?.ForcedHostile ?? false,
            LanguagePacified = entry.Combat?.LanguagePacified ?? false,
            MagicallyPacified = entry.Combat?.MagicallyPacified ?? false,
            PlayerAllied = entry.Combat?.PlayerAllied ?? false,
            CorruptionOrigin = entry.Combat?.CorruptionOrigin,
            Gender = entry.Origin.Gender,
            TeamOverride = entry.Combat?.TeamOverride,
            PromotedArchetype = entry.Combat?.PromotedArchetype,
            EncounterBandId = entry.Combat?.EncounterBandId,
            EncounterGeneration = entry.Combat?.EncounterGeneration,
            EncounterConditionTokenId = entry.Combat?.EncounterConditionTokenId,
            LairTruce = entry.Combat?.LairTruce ?? false,
            FactionInfighting = entry.Combat?.InfightingOverride ?? false,
        };

    private static DaggerfallNpcEntry ToNpcEntry(ActorLedgerEntry entry)
    {
        ActorSocialDiff s = entry.Social!;
        DaggerfallWorldProfileKeySave? profile = entry.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Profile: { } p }
            ? p
            : entry.Origin.Kind == ActorOriginKind.SeededSlot && entry.Location is null
                ? entry.Origin.SiteProfile
                : null;
        ActorPoseOverride? detachedPose = entry.Vitals is null ? entry.Location?.Pose : null;
        int presence = entry.Location?.Kind == ActorLocationKind.Removed ? (int)DaggerfallNpcPresence.Removed : s.Presence;
        return new DaggerfallNpcEntry(
            entry.DurableId, s.NpcKind, s.StableKey, s.Region, s.Location, s.Building,
            s.Race, s.Gender, s.BillboardArchive, s.BillboardRecord, s.NameSeed, s.FactionId,
            s.Role, s.Services, presence, detachedPose?.X, detachedPose?.Y, detachedPose?.Z)
        {
            Profile = profile,
            DisplayName = s.DisplayNameOverride,
            ProfileId = s.ProfileId,
        };
    }

    internal static RulesetSavePayload Encode(DaggerfallSavePayload value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.NextCastSequence < 1) throw new ArgumentException("Saved next cast sequence must be positive.");
        value.Validate();
        return new RulesetSavePayload(
            DaggerfallRuleset.Identity,
            JsonSerializer.SerializeToUtf8Bytes(value, DaggerfallSaveJsonContext.Default.DaggerfallSavePayload));
    }

    internal static DaggerfallSavePayload Read(RulesetSavePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Ruleset != DaggerfallRuleset.Identity)
            throw new ArgumentException("The save payload does not belong to the Daggerfall ruleset.", nameof(payload));
        try
        {
            return (JsonSerializer.Deserialize(payload.Bytes.Span, DaggerfallSaveJsonContext.Default.DaggerfallSavePayload)
                ?? throw new ArgumentException("The Daggerfall save payload is empty.", nameof(payload))).Validate();
        }
        catch (JsonException exception)
        {
            throw new ArgumentException($"The Daggerfall save payload is malformed: {exception.Message}", nameof(payload), exception);
        }
    }

    /// <summary>
    /// Verifies every current-state relationship against the selected definitions before session construction.
    /// Missing or incompatible meaning is a rejected load, never a partially restored world.
    /// </summary>
    /// <summary>
    /// Checks every current-state relationship against the admitted content before any session is
    /// composed from the save, so a malformed or mismatched save fails here with its reason.
    /// </summary>
    internal DaggerfallResolvedRestore ResolveRestore(DaggerfallDefinitions definitions, DaggerfallSiteProfile inputs, DaggerfallSiteProfiles? profiles = null, DaggerfallTuning? tuning = null)
    {
        Summoning.Last?.PreparedQuest?.Validate(definitions);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(inputs);
        if (ExteriorResidency is { } savedExterior)
        {
            DaggerfallExteriorWorldOrigin origin = savedExterior.WorldOrigin;
            DaggerfallExteriorCellId playerCell = DaggerfallExteriorSessionOrigin.CellForLocalPosition(
                new(Player.X, Player.Y, Player.Z), origin, new(definitions.Terrain.Width, definitions.Terrain.Height));
            if (savedExterior.Center != playerCell)
                throw new ArgumentException("Saved exterior window is not centered on the saved player; restoring it would admit the wrong terrain cells.");
        }
        if (ExteriorLocationResidency is { } savedLocation)
        {
            savedLocation.Validate();
            DaggerfallWorldProfileKey active = Site.ActiveProfile?.Require()
                ?? throw new ArgumentException("Saved exterior location residency requires an active profile.");
            if (savedLocation.Profile.Require() != active)
                throw new ArgumentException("Saved exterior location residency names a different active profile.");
            DaggerfallExteriorWorldBounds.Daggerfall.Require(savedLocation.Cell, nameof(ExteriorLocationResidency));
        }
        ArgumentNullException.ThrowIfNull(CustomSpells);
        if (CustomSpells.Any(spell => spell is null || !spell.IsPlayerCreated))
            throw new ArgumentException("Saved custom spells must be actual player-created definitions.");
        definitions = definitions.ForSession(CustomSpells, DaggerfallSpellConstruction.ValidateDefinition);
        TeleportAnchor?.Resolve(definitions, inputs, profiles,
            ship => DaggerfallPropertyPolicy.ShipArrival(ship, (tuning ?? DaggerfallTuning.Defaults).Property) is var arrival ? (arrival.MapPixelX, arrival.MapPixelY) : default);
        Notebook.Validate(definitions, definitions.TextPresentation);
        if (LastTavernMealMinute < 0) throw new ArgumentOutOfRangeException(nameof(LastTavernMealMinute));
        Lodging.Validate(definitions.Locations);
        HashSet<string> savedPersistentBandIds = new(
            (Expedition.PersistentBands ?? []).SelectMany(b => b.ActiveClash?.RivalBandId is { Length: > 0 } rivalId
                ? new[] { b.BandId, rivalId }
                : new[] { b.BandId }),
            StringComparer.Ordinal);
        foreach (ActorLedgerEntry bandMember in ActorLedger)
        {
            if (bandMember.Location is { Kind: ActorLocationKind.OnOverlandBand, BandId: { } memberBandId }
                && !savedPersistentBandIds.Contains(memberBandId))
            {
                throw new ArgumentException($"Saved actor {bandMember.DurableId} references missing persistent overland band '{memberBandId}'.");
            }
        }
        foreach (DaggerfallSiteId place in new[] { Expedition.Leg?.Destination.Place, Expedition.Pin?.Place, Expedition.Lodging?.Place }
            .Concat((Expedition.PersistentBands ?? []).Select(b => b.Destination?.Place))
            .Concat((Expedition.PendingTransientClashes ?? []).Select(c => (DaggerfallSiteId?)c.ProfileKey.Require().Site))
            .OfType<DaggerfallSiteId>())
            if (!definitions.Locations.Keys.Contains((place.Region, place.Index)))
                throw new ArgumentException($"Saved expedition names missing place {place}.");
        if (Expedition.PendingTransientClashes is { Length: > 0 } savedPendingClashes)
        {
            foreach (DaggerfallPendingTransientClashSave clash in savedPendingClashes)
            {
                if (!definitions.Actors.Values.Any(actor => actor.MobileId == clash.RivalMobileId))
                    throw new ArgumentException($"Saved pending transient clash '{clash.BandId}' names unknown mobile {clash.RivalMobileId}.");
            }
        }
        if (Transport.OnShip || Transport.Mode is DaggerfallTransportMode.Horse or DaggerfallTransportMode.Cart)
        {
            DaggerfallWorldProfileKey activeProfile = Site.ActiveProfile?.Require()
                ?? throw new ArgumentException("Saved transport state requires an active world profile.");
            if (!Transport.OnShip && activeProfile.Kind != DaggerfallWorldProfileKind.Exterior)
                throw new ArgumentException("Saved riding or ship state cannot be active inside a building or dungeon.");
            if (Transport.Mode is DaggerfallTransportMode.Horse or DaggerfallTransportMode.Cart)
            {
                string requiredItem = Transport.Mode == DaggerfallTransportMode.Horse
                    ? DaggerfallTransportPolicy.HorseItemId : DaggerfallTransportPolicy.CartItemId;
                if (!Inventory.UniqueItems.Any(item => StringComparer.Ordinal.Equals(item.ItemId, requiredItem)))
                    throw new ArgumentException($"Saved {Transport.Mode} transport requires its owned item in player inventory.");
            }
        }
        foreach (DaggerfallHouseOwnershipSave savedHouse in Property.Houses.Concat(Property.RetainedHouses))
        {
            DaggerfallHouseIdentity house = savedHouse.Identity;
            DaggerfallSiteRecord? site = definitions.Locations.Records.SingleOrDefault(record => record.Id == house.Site);
            if (site?.Exterior is not { } exterior
                || !exterior.Buildings.TryGetValue(new(house.BlockX, house.BlockY, house.Building.Index), out var building)
                || building.Source.Id != house.Building
                || !DaggerfallPropertyPolicy.IsEligibleHouse(new(house.Site, house.Building,
                    building.Source.BuildingType, site.Kind, building.ModelRadius ?? 0f,
                    false, house.BlockX, house.BlockY)))
                throw new ArgumentException($"Saved property house '{house}' does not resolve to an admitted house building.");
        }
        if (Transport.OnShip)
        {
            DaggerfallWorldProfileKey land = Transport.ShipReturnProfile!.Require();
            if (Property.Ship is null) throw new ArgumentException("Saved boarding requires owned ship state.");
            if (profiles is not null) _ = profiles.Require(land);
            // Transport owns the detached land return. A doorway inside the ship only
            // returns to its deck; the exterior carries no duplicate land entrance relation.
            DaggerfallWorldProfileKey active = Site.ActiveProfile!.Require();
            if (active.Kind == DaggerfallWorldProfileKind.Exterior)
            {
                if (Site.ReturnProfile is not null || Site.ReturnAnchor is not null || Site.ReturnPose is not null)
                    throw new ArgumentException("Saved ship exterior must not duplicate the transport land return destination.");
            }
            else if (active.Kind != DaggerfallWorldProfileKind.Interior
                || Site.ReturnProfile?.Require() is not { Kind: DaggerfallWorldProfileKind.Exterior } deck || deck.Site != active.Site)
                throw new ArgumentException("Saved ship interior must return to its owned ship exterior.");
            DaggerfallShipArrivalAnchor anchor = DaggerfallPropertyPolicy.ShipArrival(Property.Ship.Ship, (tuning ?? DaggerfallTuning.Defaults).Property);
            DaggerfallSiteRecord activeShip = definitions.Locations.Records.Single(record => record.Id == Site.ActiveProfile!.Require().Site);
            if (activeShip.Kind != DaggerfallSiteKind.HomeYourShips || activeShip.MapPixelX != anchor.MapPixelX || activeShip.MapPixelY != anchor.MapPixelY)
                throw new ArgumentException("Saved boarding must be at the owned ship's actual world site.");
        }
        // A saved profile resolves through the catalog, which assembles the location it names.
        bool Admitted(DaggerfallWorldProfileKey profile) => profile == inputs.ProfileKey || profiles?.TryGet(profile, out _) == true;
        static bool IsValidCatalogProfile(DaggerfallDefinitions defs, DaggerfallWorldProfileKey profile)
        {
            DaggerfallSiteRecord? site = defs.Locations.Records.FirstOrDefault(r => r.Id == profile.Site);
            if (site is null) return false;
            return profile.Kind switch
            {
                DaggerfallWorldProfileKind.Exterior => site.Exterior is not null,
                DaggerfallWorldProfileKind.Dungeon => site.DungeonBlocks.Count > 0,
                DaggerfallWorldProfileKind.Interior => DaggerfallWorldProfileIds.TryParse(profile.LogicalId, out _, out DaggerfallSiteBuildingId? building)
                    && building is { } b && site.Exterior?.Buildings.ContainsKey(b) == true,
                _ => false,
            };
        }
        foreach (DaggerfallGroundContainerSave ground in GroundContainers)
        {
            DaggerfallWorldProfileKey profile = ground.Profile.Require();
            if (!Admitted(profile))
                throw new ArgumentException($"Saved ground container {ground.Id} names an unadmitted world profile '{profile.LogicalId}'.");
            if (ground.TreasurePlacement is { } treasure)
            {
                var source = profile == inputs.ProfileKey ? inputs : profiles!.Require(profile);
                if (profile.Kind != DaggerfallWorldProfileKind.Dungeon
                    || !source.DungeonPopulation.Treasures.Any(marker => marker.Id == treasure)
                    || GroundContainers.Count(value => value.Profile.Require() == profile && value.TreasurePlacement == treasure) != 1)
                    throw new ArgumentException($"Saved dungeon treasure '{treasure}' is absent or repeated in its profile.");
            }
            if (ground.PropertyPlacement is { } placement)
            {
                var source = profile == inputs.ProfileKey ? inputs : profiles!.Require(profile);
                if (!source.PropertyContainers.Any(value => value.Id == placement)
                    || GroundContainers.Count(value => value.Profile.Require() == profile && value.PropertyPlacement == placement) != 1)
                    throw new ArgumentException($"Saved property container {ground.Id} names a missing or repeated source placement '{placement}'.");
            }
        }
        HashSet<DaggerfallRdbDoorId> selectedDoors = [.. inputs.Doors.Select(door => door.Id)];
        ValidateDungeonMotion(inputs, DungeonMotion);
        HashSet<DaggerfallWorldProfileKey> discoveryProfiles = [];
        foreach (DaggerfallDungeonDiscoverySnapshot snapshot in DungeonDiscovery)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            if (!discoveryProfiles.Add(snapshot.Profile))
                throw new ArgumentException($"Saved dungeon discovery repeats profile '{snapshot.Profile.LogicalId}'.");
            DaggerfallSiteProfile selected = snapshot.Profile == inputs.ProfileKey
                ? inputs
                : (profiles ?? throw new ArgumentException("Saved dungeon discovery requires admitted site profiles.")).Require(snapshot.Profile);
            DaggerfallDungeonMapContent map = selected.DungeonMap
                ?? throw new ArgumentException($"Saved dungeon discovery names non-dungeon profile '{snapshot.Profile.LogicalId}'.");
            _ = new DaggerfallDungeonDiscovery(snapshot.Profile, map, snapshot);
        }
        HashSet<string> actionProfiles = new(StringComparer.Ordinal);
        foreach (DaggerfallDungeonActionGraphSnapshot snapshot in DungeonActions)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            snapshot.Validate();
            if (!actionProfiles.Add(snapshot.ProfileId))
                throw new ArgumentException($"Saved dungeon action state repeats profile '{snapshot.ProfileId}'.");

            DaggerfallSiteProfile selected;
            if (StringComparer.Ordinal.Equals(inputs.ProfileKey.LogicalId, snapshot.ProfileId))
            {
                selected = inputs;
            }
            else if (profiles is null)
            {
                throw new ArgumentException($"Saved dungeon action state names an unadmitted world profile '{snapshot.ProfileId}'.");
            }
            else if (!profiles.TryGetLogicalProfile(snapshot.ProfileId, out selected!))
            {
                throw new ArgumentException($"Saved dungeon action state names an unadmitted or ambiguous world profile '{snapshot.ProfileId}'.");
            }
            if (!StringComparer.Ordinal.Equals(selected.ProfileKey.LogicalId, snapshot.ProfileId))
                throw new ArgumentException($"Saved dungeon action state names an unadmitted world profile '{snapshot.ProfileId}'.");

            // Constructing a graph validates every saved node against the selected normalized
            // action closure. Variables are validated separately by the payload; this temporary
            // store keeps restore validation free of runtime session state.
            _ = new DaggerfallDungeonActionGraph(
                snapshot.ProfileId,
                selected.DungeonActions,
                new DaggerfallVariableStore(definitions.QuestSources.Tables.Globals.Lookup).Write,
                snapshot);
        }
        if (profiles is null && DungeonActions.Any(snapshot =>
                !StringComparer.Ordinal.Equals(snapshot.ProfileId, inputs.ProfileKey.LogicalId)))
            throw new ArgumentException("Saved dungeon action state names a world profile not admitted by the selected content.");
        // Action snapshots are sparse by design. A save can be captured before an admitted
        // destination has ever been visited; that profile is reconstructed from its authored
        // normalized actions on the next admission. Snapshots that are present still have to pass
        // the exact graph/node validation above, and an unadmitted profile is rejected above.
        HashSet<DaggerfallRdbDoorId> savedDoors = [];
        foreach (DaggerfallDoorSave door in Doors)
        {
            ArgumentNullException.ThrowIfNull(door);
            door.Validate();
            if (!selectedDoors.Contains(door.Id) || !savedDoors.Add(door.Id))
                throw new ArgumentException($"Saved RDB door '{door.Id}' is not a distinct door in the selected world.");
        }
        if (!savedDoors.SetEquals(selectedDoors))
            throw new ArgumentException("Current save must carry one state for every selected RDB door.");
        HashSet<long> knownAuthoredActorIds = [.. inputs.Project.Actors.Keys];
        HashSet<long> inactiveAuthoredActorIds = [];
        HashSet<long> inactiveDynamicActorIds = [];
        List<DaggerfallSiteRuntimeDelta> inactiveRuntimeDeltas = [];
        HashSet<DaggerfallWorldProfileKey> detachedProfiles = [];
        bool activeLocationUnloaded = ExteriorLocationResidency?.Loaded == false;
        if (profiles is null)
        {
            foreach (DaggerfallSiteDeltaSave delta in SiteDeltas)
            {
                DaggerfallWorldProfileKey key = delta.Profile.Require();
                if (!detachedProfiles.Add(key))
                    throw new ArgumentException($"Saved site state repeats inactive site '{key}'.");
                inactiveRuntimeDeltas.Add(DaggerfallSiteCrossing.BuildRuntimeDelta(delta, key, ActorLedger));
            }
        }
        else
        {
            foreach (DaggerfallSiteDeltaSave delta in SiteDeltas)
            {
                DaggerfallWorldProfileKey key = delta.Profile.Require();
                DaggerfallSiteId site = key.Site;
                if ((key == inputs.ProfileKey && !activeLocationUnloaded) || !detachedProfiles.Add(key))
                    throw new ArgumentException("Saved inactive site state must name each non-active profile once.");
                DaggerfallSiteProfile profile = profiles.Require(key);
                DaggerfallSiteRuntimeDelta runtimeDelta = DaggerfallSiteCrossing.BuildRuntimeDelta(delta, key, ActorLedger);
                inactiveRuntimeDeltas.Add(runtimeDelta);
                HashSet<long> selectedActors = [.. profile.Project.Actors.Keys];
                knownAuthoredActorIds.UnionWith(selectedActors);
                ValidateBanished(runtimeDelta.BanishedActors, selectedActors, runtimeDelta.Actors.Select(actor => actor.EntityId));
                HashSet<long> savedSiteActors = [.. runtimeDelta.Actors.Select(actor => actor.EntityId), .. runtimeDelta.BanishedActors];
                if (!savedSiteActors.SetEquals(selectedActors))
                    throw new ArgumentException($"Saved inactive site '{site}' does not carry exactly its authored actors.");
                foreach (DaggerfallActorSave actor in runtimeDelta.Actors)
                {
                    if (!inactiveAuthoredActorIds.Add(actor.EntityId))
                        throw new ArgumentException($"Saved inactive site '{site}' repeats authored actor {actor.EntityId}.");
                    ValidateStats(actor.Stats, $"inactive actor {actor.EntityId}");
                    if (actor.WabbajackDefinition is { } transformation) _ = DaggerfallWabbajack.RequireDefinition(definitions, transformation);
                }
                foreach (DaggerfallDynamicActorSave actor in runtimeDelta.DynamicActors)
                {
                    if (actor.EntityId <= 0 || selectedActors.Contains(actor.EntityId) || !inactiveDynamicActorIds.Add(actor.EntityId))
                        throw new ArgumentException($"Saved inactive site '{site}' has an invalid or repeated dynamic actor identity.");
                    if (!IsAdmittedDynamicDefinition(definitions, actor.Definition))
                        throw new ArgumentException($"Saved inactive dynamic actor {actor.EntityId} refers to missing definition '{actor.Definition}'.");
                    ValidateStats(actor.Stats, $"inactive dynamic actor {actor.EntityId}");
                    if (actor.WabbajackActive) _ = DaggerfallWabbajack.RequireDefinition(definitions, actor.Definition);
                }
                HashSet<long> inventoryOwners = [.. runtimeDelta.ActorInventories.Select(inventory => inventory.EntityId)];
                HashSet<long> selectedSiteActors = [.. selectedActors.Except(runtimeDelta.BanishedActors), .. runtimeDelta.DynamicActors.Select(actor => actor.EntityId)];
                if (!inventoryOwners.SetEquals(selectedSiteActors))
                    throw new ArgumentException($"Saved inactive site '{site}' does not carry exactly its actor inventories.");
                if (runtimeDelta.Corpses.Any(corpse => !selectedSiteActors.Contains(corpse.ActorId)))
                    throw new ArgumentException($"Saved inactive site '{site}' carries a corpse for a non-site actor.");
                if (runtimeDelta.Effects.Any(effect => !selectedSiteActors.Contains(effect.TargetId)))
                    throw new ArgumentException($"Saved inactive site '{site}' carries an effect for a non-site actor.");
                HashSet<DaggerfallRdbDoorId> profileDoors = [.. profile.Doors.Select(door => door.Id)];
                HashSet<DaggerfallRdbDoorId> deltaDoors = [.. delta.Doors.Select(door => door.Id)];
                if (!deltaDoors.SetEquals(profileDoors) || deltaDoors.Count != delta.Doors.Length)
                    throw new ArgumentException($"Saved inactive site '{site}' does not carry exactly its selected doors.");
                ValidateDungeonMotion(profile, delta.Motion);
            }
        }
        // Every detached materialized actor in the ledger must belong to an admitted SiteDelta,
        // and every live (non-detached) Minted AtSite actor must belong to the active profile.
        DaggerfallActorLedger restoredLedgerView = new();
        restoredLedgerView.Restore(ActorLedger);
        foreach (ActorLedgerEntry entry in ActorLedger)
        {
            if (entry.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Profile: { } entryProfile })
            {
                DaggerfallWorldProfileKey key = entryProfile.Require();
                if (entry.Origin.Kind == ActorOriginKind.Minted && entry.Vitals is not null)
                {
                    if (entry.Location.Detached && !detachedProfiles.Contains(key))
                        throw new ArgumentException($"Saved detached actor {entry.DurableId} names profile '{key.LogicalId}' with no matching site delta.");
                    if (!entry.Location.Detached && key != inputs.ProfileKey)
                        throw new ArgumentException($"Saved live actor {entry.DurableId} names non-active profile '{key.LogicalId}'.");
                }
                else if (entry.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual && !entry.Origin.IsFixedPlacement)
                {
                    if (!Admitted(key) && !IsValidCatalogProfile(definitions, key))
                        throw new ArgumentException($"Saved relocated deterministic actor {entry.DurableId} names unadmitted profile '{key.LogicalId}'.");
                }
            }
        }
        _ = definitions.RequireActor(new DaggerfallActorId("player"));
        DaggerfallDynamicActorSave[] activeDynamic = ActiveDynamicActors(inputs.ProfileKey);
        long[] activeBanished = ActiveBanishedActors(inputs.ProfileKey);
        long[] allBanished = AllBanishedActors();
        HashSet<long> activeAuthoredIds = activeLocationUnloaded
            ? []
            : [.. inputs.Project.Actors.Keys.Where(id => !activeBanished.Contains(id) && !restoredLedgerView.IsHomeSlotSuppressed(id, inputs.ProfileKey))];
        HashSet<long> savedActorIds = [.. activeAuthoredIds];
        foreach (ActorLedgerEntry entry in ActorLedger.Where(e => e.Origin.IsFixedPlacement && e.Location is null or { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Detached: false }))
        {
            if (entry.Location is { Profile: { } lp } && lp.Require() != inputs.ProfileKey)
                throw new ArgumentException($"Saved live authored actor {entry.DurableId} names non-active profile '{lp.Require().LogicalId}'.");
            if (entry.Location is null && entry.Origin.SiteProfile?.Require() != inputs.ProfileKey)
                continue;
            if (!inputs.Project.Actors.TryGetValue(entry.DurableId, out AuthoredActor? placement))
                throw new ArgumentException($"Saved actor {entry.DurableId} is not placed by the selected content.");
            if (!definitions.Actors.ContainsKey(placement.ActorId))
                throw new ArgumentException($"Saved actor {entry.DurableId} refers to missing definition '{placement.ActorId.Value}'.");
            if (entry.Combat?.WabbajackDefinition is { } transformation) _ = DaggerfallWabbajack.RequireDefinition(definitions, transformation);
            if (entry.Vitals is { } vitals) ValidateStats(vitals.Stats, $"actor {entry.DurableId}");
        }
        ValidateBanished(allBanished, knownAuthoredActorIds, activeAuthoredIds.Concat(inactiveAuthoredActorIds));
        HashSet<long> activeDeterministicIds = [];
        if (!activeLocationUnloaded && inputs.Site is { } activeSiteId)
        {
            foreach (DaggerfallStaticNpcPlacement staticNpc in inputs.StaticNpcs)
            {
                long id = !string.IsNullOrWhiteSpace(staticNpc.CastId)
                    && definitions.TryGetCastOrNoble(staticNpc.CastId, out DaggerfallCastIndividualDefinition? explicitCast)
                    && explicitCast is not null
                    ? DaggerfallPeopleSlots.CastIndividualIdentity(explicitCast.Id)
                    : staticNpc.Appearance.FactionId > 0
                        && definitions.TryGetCastOrNobleByFaction(staticNpc.Appearance.FactionId, out DaggerfallCastIndividualDefinition? cast)
                        && cast is not null
                        ? DaggerfallPeopleSlots.CastIndividualIdentity(cast.Id)
                        : DaggerfallPeopleSlots.SeededSlotIdentity(activeSiteId, $"{inputs.ProfileKey.LogicalId}/{staticNpc.Id}");
                if (!restoredLedgerView.IsHomeSlotSuppressed(id, inputs.ProfileKey))
                    activeDeterministicIds.Add(id);
            }
            foreach (DaggerfallPopulationPlacement pop in inputs.Population)
            {
                long id = DaggerfallPeopleSlots.SeededSlotIdentity(activeSiteId, $"{inputs.ProfileKey.LogicalId}/{pop.Id}");
                if (!restoredLedgerView.IsHomeSlotSuppressed(id, inputs.ProfileKey))
                    activeDeterministicIds.Add(id);
            }
        }
        HashSet<long> inactiveDeterministicIds = [];
        foreach (ActorLedgerEntry entry in ActorLedger)
        {
            if (entry.Origin.IsFixedPlacement) continue;
            if (entry.Origin.Kind == ActorOriginKind.Minted)
            {
                if (entry.Location?.Kind is ActorLocationKind.OnOverlandBand or ActorLocationKind.WithParty or ActorLocationKind.OffStage)
                {
                    if (entry.DurableId <= 0 || !inactiveDynamicActorIds.Add(entry.DurableId))
                        throw new ArgumentException($"Saved travelling dynamic actor {entry.DurableId} has an invalid or repeated identity.");
                    if (entry.Vitals is { } travellingVitals)
                        ValidateStats(travellingVitals.Stats, $"travelling dynamic actor {entry.DurableId}");
                }
                continue;
            }
            if (entry.Origin.Kind is not (ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual))
                continue;
            if (!DaggerfallPeopleSlots.IsDeterministicId(entry.DurableId))
                throw new ArgumentException($"Saved deterministic actor {entry.DurableId} does not sit in the deterministic identity band.");
            if (entry.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Detached: true, Profile: { } detP })
            {
                if (detP.Require() != inputs.ProfileKey || activeLocationUnloaded)
                    inactiveDeterministicIds.Add(entry.DurableId);
                else
                    activeDeterministicIds.Add(entry.DurableId);
            }
            else if (entry.Location?.Kind is ActorLocationKind.OnOverlandBand or ActorLocationKind.WithParty or ActorLocationKind.OffStage)
            {
                inactiveDeterministicIds.Add(entry.DurableId);
            }
            else if (entry.Location is null && entry.Origin.SiteProfile?.Require() == inputs.ProfileKey
                || entry.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Profile: { } p } && p.Require() == inputs.ProfileKey)
            {
                activeDeterministicIds.Add(entry.DurableId);
            }
            else if (entry.Location is null && entry.Origin.SiteProfile is { } remoteHome && remoteHome.Require() != inputs.ProfileKey
                || entry.Location is { Kind: ActorLocationKind.AtSite or ActorLocationKind.Dead, Profile: { } remoteP } && remoteP.Require() != inputs.ProfileKey)
            {
                inactiveDeterministicIds.Add(entry.DurableId);
            }
        }
        // Dynamic actors are spawn-time registrations, not content placements: each one names
        // the definition it was spawned from, and a definition the selected content cannot
        // explain is reported rather than silently materialized.
        HashSet<long> dynamicActorIds = [];
        foreach (DaggerfallDynamicActorSave actor in activeDynamic)
        {
            ArgumentNullException.ThrowIfNull(actor);
            if (actor.EntityId <= 0 || !dynamicActorIds.Add(actor.EntityId))
                throw new ArgumentException("Saved dynamic actor identities must be positive and unique.");
            if (actor.WabbajackActive) _ = DaggerfallWabbajack.RequireDefinition(definitions, actor.Definition);
            if (inactiveDynamicActorIds.Contains(actor.EntityId))
                throw new ArgumentException($"Saved dynamic actor {actor.EntityId} is active and inactive at once.");
            if (savedActorIds.Contains(actor.EntityId) || allBanished.Contains(actor.EntityId))
                throw new ArgumentException($"Saved dynamic actor {actor.EntityId} collides with an authored actor.");
            if (!IsAdmittedDynamicDefinition(definitions, actor.Definition))
                throw new ArgumentException($"Saved dynamic actor {actor.EntityId} refers to missing definition '{actor.Definition}'.");
            ValidateStats(actor.Stats, $"dynamic actor {actor.EntityId}");
        }
        // A dynamic actor the ledger does not call live is either tombstoned or forged: restoring
        // it would reissue an identity the save already retired.
        DurableIdentityAllocator savedLedger = DurableIdentityAllocator.Restore(RestoredIdentities());
        foreach (long actorId in dynamicActorIds.Concat(inactiveDynamicActorIds))
        {
            if (savedLedger.Classify(new DurableIdentityReference(DurableIdentityKind.Actor, checked((ulong)actorId))) != DurableIdentityClassification.Live)
                throw new ArgumentException($"Saved dynamic actor {actorId} is not live in the persisted identity ledger.");
        }
        DaggerfallNpcSave restoredNpcs = RestoredNpcs();
        restoredNpcs.Validate();
        Dictionary<long, DaggerfallNpcEntry> savedNpcs = restoredNpcs.Entries.ToDictionary(entry => entry.DurableId);
        DaggerfallDynamicActorSave[] allDynamicActors = [.. activeDynamic, .. inactiveRuntimeDeltas.SelectMany(delta => delta.DynamicActors)];
        foreach (DaggerfallDynamicActorSave actor in allDynamicActors)
        {
            if (actor.Definition is not (DaggerfallActorKinds.Civilian or DaggerfallActorKinds.StaticNpc)) continue;
            if (!savedNpcs.TryGetValue(actor.EntityId, out DaggerfallNpcEntry? npc))
                throw new ArgumentException($"Saved civilian actor {actor.EntityId} has no matching NPC identity record.");
            bool kindMatches = actor.Definition == DaggerfallActorKinds.StaticNpc
                ? (DaggerfallNpcKind)npc.Kind is DaggerfallNpcKind.Static or DaggerfallNpcKind.Questor
                : (DaggerfallNpcKind)npc.Kind == DaggerfallNpcKind.Civilian;
            if (!kindMatches || (DaggerfallNpcPresence)npc.Presence == DaggerfallNpcPresence.Removed)
                throw new ArgumentException($"Saved civilian actor {actor.EntityId} does not name a live civilian NPC identity.");
        }

        var dynamicDefinitions = allDynamicActors
            .ToDictionary(actor => actor.EntityId, actor => actor.Definition);
        HashSet<long> deterministicNpcIds = [.. ActorLedger
            .Where(e => e.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual && !e.Origin.IsFixedPlacement)
            .Select(e => e.DurableId)];
        foreach (var npc in savedNpcs.Values)
        {
            // One pose owner: a placed minted NPC is posed either by its saved actor or by a detached
            // registry pose, never both and never neither. Deterministic slots own their baseline pose.
            if (npc.Profile is null || npc.Presence == (int)DaggerfallNpcPresence.Removed || deterministicNpcIds.Contains(npc.DurableId)) continue;
            bool actorOwned = dynamicDefinitions.ContainsKey(npc.DurableId);
            if (actorOwned && npc.X is not null)
                throw new ArgumentException($"Saved NPC {npc.DurableId} carries a second pose beside its saved actor.");
            if (!actorOwned && npc.X is null)
                throw new ArgumentException($"Saved NPC {npc.DurableId} is placed with neither a saved actor nor a pose.");
        }
        HashSet<long> promotedNpcIds = [.. ActorLedger
            .Where(e => e.Combat?.PromotedArchetype is not null)
            .Select(e => e.DurableId)];
        foreach (var npc in savedNpcs.Values)
        {
            bool aliasesDynamic = dynamicDefinitions.TryGetValue(npc.DurableId, out var definition)
                && !promotedNpcIds.Contains(npc.DurableId)
                && !((npc.Kind == (int)DaggerfallNpcKind.Civilian && definition == DaggerfallActorKinds.Civilian)
                    || (npc.Kind is (int)DaggerfallNpcKind.Static or (int)DaggerfallNpcKind.Questor && definition == DaggerfallActorKinds.StaticNpc));
            if (npc.DurableId == DaggerfallActorIdentity.PlayerEntityId || savedActorIds.Contains(npc.DurableId)
                || inactiveAuthoredActorIds.Contains(npc.DurableId) || allBanished.Contains(npc.DurableId)
                || aliasesDynamic)
                throw new ArgumentException($"Saved NPC {npc.DurableId} aliases an unrelated actor identity.");
            if (deterministicNpcIds.Contains(npc.DurableId)) continue;
            var classification = savedLedger.Classify(new(DurableIdentityKind.Actor, checked((ulong)npc.DurableId)));
            if (classification != DurableIdentityClassification.Live
                && !(npc.Presence == (int)DaggerfallNpcPresence.Removed && classification == DurableIdentityClassification.Removed))
                throw new ArgumentException($"Saved NPC {npc.DurableId} has no issued identity for its presence.");
        }
        foreach (var npc in savedNpcs.Values.Where(value => value.Profile is not null))
        {
            bool isDeterministic = deterministicNpcIds.Contains(npc.DurableId);
            if (!isDeterministic
                && savedLedger.Classify(new(DurableIdentityKind.Actor, checked((ulong)npc.DurableId))) != DurableIdentityClassification.Live)
                throw new ArgumentException($"Saved placed NPC {npc.DurableId} is not live in the identity ledger.");
            var profile = npc.Profile!.Require();
            if (isDeterministic && profile != inputs.ProfileKey && !Admitted(profile))
            {
                if (!IsValidCatalogProfile(definitions, profile))
                    throw new ArgumentException($"Saved placed NPC {npc.DurableId} names an unknown world profile '{profile.LogicalId}'.");
                continue;
            }
            DaggerfallSiteProfile owner = profiles is null ? inputs : profiles.Require(profile);
            bool needsBillboard = npc.Kind != (int)DaggerfallNpcKind.Civilian || npc.BillboardArchive != 0 || npc.BillboardRecord != 0;
            if (owner.ProfileKey != profile || (needsBillboard && !owner.BillboardSprites.ContainsKey((npc.BillboardArchive, npc.BillboardRecord))))
                throw new ArgumentException($"Saved placed NPC {npc.DurableId} has no admitted profile or billboard.");
        }
        Dictionary<ulong, DaggerfallItemMetadataSave> uniqueItems = [];
        ValidateInventory(Inventory, definitions, uniqueItems, DaggerfallItemOwner.Player, requireEquipment: true);
        HashSet<ulong> containerIdentities = [];
        HashSet<long> corpseActors = [];
        foreach (DaggerfallCorpseSave corpse in Corpses)
        {
            if (!savedActorIds.Contains(corpse.ActorId) && !dynamicActorIds.Contains(corpse.ActorId) && !activeDeterministicIds.Contains(corpse.ActorId))
                throw new ArgumentException($"Saved corpse refers to missing actor {corpse.ActorId}.");
            corpse.Validate();
            if (!corpseActors.Add(corpse.ActorId))
                throw new ArgumentException($"Saved corpse actor {corpse.ActorId} appears more than once.");
            if (!containerIdentities.Add(corpse.ContainerId))
                throw new ArgumentException($"Saved corpse container identity {corpse.ContainerId} appears more than once.");
            RequireLiveCorpseContainer(savedLedger, corpse);
            ValidateInventory(new DaggerfallInventorySave(corpse.Stacks, corpse.UniqueItems, []), definitions, uniqueItems, DaggerfallItemOwner.Corpse(corpse.ActorId), requireEquipment: false);
        }
        HashSet<long> groundIds = [];
        foreach (DaggerfallGroundContainerSave ground in GroundContainers)
        {
            ground.Validate();
            if (!groundIds.Add(ground.Id)) throw new ArgumentException("Saved ground containers must have distinct identities.");
            if (!containerIdentities.Add(checked((ulong)ground.Id)))
                throw new ArgumentException($"Saved container identity {ground.Id} collides with a corpse container.");
            if (savedLedger.Classify(new DurableIdentityReference(DurableIdentityKind.Container, checked((ulong)ground.Id))) != DurableIdentityClassification.Live)
                throw new ArgumentException($"Saved ground container {ground.Id} is not live in the persisted identity ledger.");
            ValidateInventory(ground.Inventory, definitions, uniqueItems, DaggerfallItemOwner.Ground(ground.Id), requireEquipment: false);
        }
        foreach (var custody in QuestCustody)
        {
            if (!containerIdentities.Add(checked((ulong)custody.Id))) throw new ArgumentException("Quest custody container collides with another owner.");
            if (savedLedger.Classify(new(DurableIdentityKind.Container, checked((ulong)custody.Id))) != DurableIdentityClassification.Live)
                throw new ArgumentException("Quest custody container is not live in the identity ledger.");
            ValidateInventory(custody.Inventory, definitions, uniqueItems, DaggerfallItemOwner.Quest(custody.Id), requireEquipment: false);
        }
        HashSet<string> merchantKeys = new(StringComparer.Ordinal);
        HashSet<string> repairRequests = new(StringComparer.Ordinal);
        Dictionary<string, DaggerfallServiceQueuedWork> pendingServices = Services.Pending.ToDictionary(value => value.Id, StringComparer.Ordinal);
        foreach (DaggerfallMerchantSave merchant in Merchants)
        {
            merchant.Validate();
            if (!merchantKeys.Add(merchant.Key))
                throw new ArgumentException($"Saved merchant provider '{merchant.Key}' appears more than once.");
            foreach (long containerId in new[] { merchant.MerchantContainerId, merchant.CustodyContainerId })
            {
                if (!containerIdentities.Add(checked((ulong)containerId)))
                    throw new ArgumentException($"Saved merchant container identity {containerId} collides with another container.");
                if (savedLedger.Classify(new DurableIdentityReference(DurableIdentityKind.Container, checked((ulong)containerId)))
                    != DurableIdentityClassification.Live)
                    throw new ArgumentException($"Saved merchant container {containerId} is not live in the persisted identity ledger.");
            }
            ValidateInventory(merchant.Inventory, definitions, uniqueItems,
                DaggerfallItemOwner.Merchant(merchant.MerchantContainerId), requireEquipment: false);
            ValidateInventory(merchant.Custody, definitions, uniqueItems,
                DaggerfallItemOwner.RepairCustody(merchant.CustodyContainerId), requireEquipment: false);
            if (!savedNpcs.TryGetValue(merchant.ProviderNpcId, out DaggerfallNpcEntry? providerNpc)
                || providerNpc.Presence != (int)DaggerfallNpcPresence.Active
                || providerNpc.Region != merchant.ProviderRegion
                || !StringComparer.Ordinal.Equals(providerNpc.Location, merchant.ProviderLocation)
                || !StringComparer.Ordinal.Equals(providerNpc.Building, merchant.ProviderBuilding))
                throw new ArgumentException($"Saved merchant '{merchant.Key}' has no matching active provider NPC site.");
            DaggerfallServiceProvider provider = new(merchant.ProviderNpcId,
                new(merchant.ProviderRegion, merchant.ProviderLocation, merchant.ProviderBuilding, providerNpc.ProfileId), merchant.Service);
            foreach (DaggerfallMerchantRepairSave repair in merchant.Repairs)
            {
                if (!repairRequests.Add(repair.RequestId)
                    || !pendingServices.TryGetValue(repair.RequestId, out DaggerfallServiceQueuedWork? pending)
                    || pending.Provider.NpcId != provider.NpcId || pending.Provider.Site != provider.Site
                    || pending.Provider.Service != "repair" || pending.CompletesAtMinute != repair.DueMinute)
                    throw new ArgumentException($"Saved repair '{repair.RequestId}' has no matching pending provider work.");
            }
        }
        if (Wagon is { } wagon)
        {
            wagon.Validate();
            if (groundIds.Contains(wagon.Id))
                throw new ArgumentException($"Saved wagon {wagon.Id} collides with a ground container.");
            if (!containerIdentities.Add(checked((ulong)wagon.Id)))
                throw new ArgumentException($"Saved wagon identity {wagon.Id} collides with another container.");
            if (savedLedger.Classify(new DurableIdentityReference(DurableIdentityKind.Container, checked((ulong)wagon.Id))) != DurableIdentityClassification.Live)
                throw new ArgumentException($"Saved wagon {wagon.Id} is not live in the persisted identity ledger.");
            ValidateInventory(wagon.Inventory, definitions, uniqueItems, DaggerfallItemOwner.Wagon(wagon.Id), requireEquipment: false);
        }
        foreach (DaggerfallPropertyStorageSave storage in Property.Storage)
        {
            ulong containerId = checked((ulong)storage.ContainerId);
            if (!containerIdentities.Add(containerId))
                throw new ArgumentException($"Saved property storage container {containerId} collides with another container.");
            if (savedLedger.Classify(new DurableIdentityReference(DurableIdentityKind.Container, containerId)) != DurableIdentityClassification.Live)
                throw new ArgumentException($"Saved property storage container {containerId} is not live in the persisted identity ledger.");
            ValidateInventory(storage.Inventory, definitions, uniqueItems,
                DaggerfallItemOwner.Property(storage.ContainerId), requireEquipment: false);
        }
        HashSet<long> actorInventories = [];
        HashSet<long> allActors = [.. savedActorIds, .. dynamicActorIds, .. activeDeterministicIds];
        foreach (DaggerfallActorInventorySave inventory in ActorInventories)
        {
            inventory.Validate();
            if (!allActors.Contains(inventory.EntityId) || !actorInventories.Add(inventory.EntityId))
                throw new ArgumentException($"Saved actor inventory {inventory.EntityId} has no distinct saved actor.");
            ValidateInventory(inventory.Inventory, definitions, uniqueItems, DaggerfallItemOwner.Actor(inventory.EntityId), requireEquipment: true);
        }
        foreach (DaggerfallSiteRuntimeDelta delta in inactiveRuntimeDeltas)
        {
            foreach (DaggerfallCorpseSave corpse in delta.Corpses)
            {
                corpse.Validate();
                if (!corpseActors.Add(corpse.ActorId))
                    throw new ArgumentException($"Saved corpse actor {corpse.ActorId} appears in more than one active or inactive site.");
                if (!containerIdentities.Add(corpse.ContainerId))
                    throw new ArgumentException($"Saved inactive corpse container identity {corpse.ContainerId} appears more than once.");
                RequireLiveCorpseContainer(savedLedger, corpse);
                ValidateInventory(new DaggerfallInventorySave(corpse.Stacks, corpse.UniqueItems, []), definitions, uniqueItems, DaggerfallItemOwner.Corpse(corpse.ActorId), requireEquipment: false);
            }
            foreach (DaggerfallActorInventorySave inventory in delta.ActorInventories)
                ValidateInventory(inventory.Inventory, definitions, uniqueItems, DaggerfallItemOwner.Actor(inventory.EntityId), requireEquipment: true);
        }
        foreach (ActorLedgerEntry entry in ActorLedger)
        {
            if (!HasLedgerOwnedDetachedState(entry))
                continue;
            if (entry.Combat?.DetachedCorpse is { } detCorpse)
            {
                detCorpse.Validate();
                if (!corpseActors.Add(detCorpse.ActorId))
                    throw new ArgumentException($"Saved corpse actor {detCorpse.ActorId} appears in more than one active or inactive site.");
                if (!containerIdentities.Add(detCorpse.ContainerId))
                    throw new ArgumentException($"Saved inactive corpse container identity {detCorpse.ContainerId} appears more than once.");
                RequireLiveCorpseContainer(savedLedger, detCorpse);
                ValidateInventory(new DaggerfallInventorySave(detCorpse.Stacks, detCorpse.UniqueItems, []), definitions, uniqueItems, DaggerfallItemOwner.Corpse(detCorpse.ActorId), requireEquipment: false);
            }
            if (entry.Combat?.DetachedInventory is { } detInv)
            {
                detInv.Validate();
                ValidateInventory(detInv.Inventory, definitions, uniqueItems, DaggerfallItemOwner.Actor(detInv.EntityId), requireEquipment: true);
            }
        }
        if (allActors.Overlaps(inactiveAuthoredActorIds) || allActors.Overlaps(inactiveDynamicActorIds)
            || inactiveAuthoredActorIds.Overlaps(inactiveDynamicActorIds))
            throw new ArgumentException("Saved active and inactive site actors must not share durable identities.");
        if (!dynamicActorIds.IsSubsetOf(actorInventories))
            throw new ArgumentException("Current save must carry one actor inventory section for every dynamically spawned actor.");
        foreach (var response in Crime.LegalResponses)
        {
            var profile = response.Profile.Require();
            if (!Admitted(profile) || profile.Site.Region != response.Region)
                throw new ArgumentException($"Saved legal response '{response.Id}' names an unadmitted or mismatched regional profile.");
            foreach (long guard in response.Guards)
                if (guard == DaggerfallActorIdentity.PlayerEntityId ||
                    !allActors.Contains(guard) && !inactiveAuthoredActorIds.Contains(guard) && !inactiveDynamicActorIds.Contains(guard)
                    && !inactiveDeterministicIds.Contains(guard)
                    && savedLedger.Classify(new(DurableIdentityKind.Actor, checked((ulong)guard))) != DurableIdentityClassification.Removed)
                    throw new ArgumentException($"Saved legal response '{response.Id}' names guard {guard} without an actor or removed identity.");
        }
        if (PendingIdentify?.SourceItem is ulong identifySource
            && (!Inventory.UniqueItems.Any(item => item.EntityId == identifySource)
                || !uniqueItems.TryGetValue(identifySource, out var identifyMetadata)
                || (identifyMetadata.MaximumCondition > 0 && identifyMetadata.CurrentCondition == 0)))
            throw new ArgumentException("Pending identify requires an available item source in the player inventory.");
        // A used item's readied spell is the caster's and may outlive its source breaking or changing
        // hands, but the source it names must still be a saved item somewhere.
        if (ReadySpell?.ItemId is ulong readySource && !uniqueItems.ContainsKey(readySource))
            throw new ArgumentException($"Saved ready spell '{ReadySpell.SpellKey}' names missing item {readySource}.");
        RequireLiveUniqueItems(savedLedger, uniqueItems.Keys);
        (Pack ?? throw new ArgumentException("The save has no pack layout.")).Validate(Inventory);
        Encounters.Validate();
        if (Encounters.Pending.Any(encounter => !StringComparer.Ordinal.Equals(encounter.ProfileId, inputs.ProfileKey.LogicalId)
                && profiles?.TryGetLogicalProfile(encounter.ProfileId, out _) != true))
            throw new ArgumentException("Saved encounter references a world profile not admitted by the current bundle.");
        foreach (string populated in Encounters.PopulatedDungeons)
        {
            var source = populated == inputs.ProfileKey.LogicalId ? inputs
                : profiles?.TryGetLogicalProfile(populated, out var found) == true ? found : null;
            if (source is null || source.ProfileKind != DaggerfallWorldProfileKind.Dungeon)
                throw new ArgumentException($"Saved dungeon population '{populated}' is not an admitted dungeon.");
        }
        foreach (DaggerfallEncounterResolution encounter in Encounters.Pending)
        {
            if (encounter.ActorDefinition is { } definition && !definitions.Actors.ContainsKey(new DaggerfallActorId(definition)))
                throw new ArgumentException($"Saved encounter refers to missing actor definition '{definition}'.");
        }
        Quests.Validate(definitions);
        foreach (var operation in Quests.Instances.SelectMany(instance => instance.Receipts).Select(entry => entry.State))
            foreach (var profile in new DaggerfallWorldProfileKey?[] { operation.FoeSpawn?.PendingProfile, operation.GuardSpawn?.Profile })
                if (profile is { } required && required != inputs.ProfileKey && profiles?.TryGet(required, out _) != true)
                    throw new ArgumentException($"Quest spawn request names unavailable admitted profile '{required.LogicalId}'.");
        foreach (var instance in Quests.Instances)
            foreach (var operation in instance.Placements.Where(value => value.Applied is not null))
            {
                var applied = operation.Applied!;
                var projected = applied.Profile == inputs.ProfileKey ? inputs
                    : (profiles ?? throw new ArgumentException("Saved quest placements require their admitted site catalog.")).Require(applied.Profile);
                var destination = DaggerfallQuestPlacements.Destination(instance.Resources, operation.PlaceSymbol);
                if (!DaggerfallQuestPlacements.Matches(destination, projected)
                    || !projected.QuestMarkers.Any(marker => marker.Id == applied.MarkerId))
                    throw new ArgumentException($"Saved quest placement '{operation.Id}' names an unavailable profile or marker.");
            }

        HashSet<(int Region, int Index)> locations = [.. definitions.Locations.Records.Select(value => (value.Region, value.Index))];
        RequireSite(Site.Active, locations, "active site");
        RequireSite(Site.ReturnAnchor, locations, "return anchor");
        foreach (DaggerfallSiteIdSave discovered in Site.Discovered)
            RequireSite(discovered, locations, "discovered site");
        foreach (var building in Site.Buildings.Concat(Site.FailedBuildingPicks.Select(value => new DaggerfallBuildingDiscovery(value.Site, value.Building))))
        {
            var location = definitions.Locations.Records.SingleOrDefault(value => value.Id == building.Site);
            if (location?.Exterior?.Buildings.ContainsKey(building.Building) != true)
                throw new ArgumentException($"Saved building discovery names an unavailable building '{building.Building}' at '{building.Site}'.");
        }
        HashSet<long> combatants = [DaggerfallActorIdentity.PlayerEntityId, .. allActors, .. inactiveAuthoredActorIds, .. inactiveDynamicActorIds, .. inactiveDeterministicIds];
        foreach (DaggerfallCombatCooldownSave cooldown in CombatCooldowns)
            if (!combatants.Contains(cooldown.AttackerId))
                throw new ArgumentException($"Saved attack cooldown refers to missing actor {cooldown.AttackerId}.");
        Dictionary<(string Scope, long OwnerId, string StackId), DaggerfallStackSave> questStacks = [];
        foreach (var custody in QuestCustody) AddQuestStacks(questStacks, DaggerfallItemOwner.Quest(custody.Id), custody.Inventory.Stacks);
        AddQuestStacks(questStacks, DaggerfallItemOwner.Player, Inventory.Stacks);
        foreach (DaggerfallCorpseSave corpse in Corpses)
            AddQuestStacks(questStacks, DaggerfallItemOwner.Corpse(corpse.ActorId), corpse.Stacks);
        foreach (DaggerfallGroundContainerSave ground in GroundContainers)
            AddQuestStacks(questStacks, DaggerfallItemOwner.Ground(ground.Id), ground.Inventory.Stacks);
        foreach (DaggerfallMerchantSave merchant in Merchants)
        {
            AddQuestStacks(questStacks, DaggerfallItemOwner.Merchant(merchant.MerchantContainerId), merchant.Inventory.Stacks);
            AddQuestStacks(questStacks, DaggerfallItemOwner.RepairCustody(merchant.CustodyContainerId), merchant.Custody.Stacks);
        }
        if (Wagon is { } questWagon)
            AddQuestStacks(questStacks, DaggerfallItemOwner.Wagon(questWagon.Id), questWagon.Inventory.Stacks);
        foreach (DaggerfallActorInventorySave inventory in ActorInventories)
            AddQuestStacks(questStacks, DaggerfallItemOwner.Actor(inventory.EntityId), inventory.Inventory.Stacks);
        foreach (var delta in inactiveRuntimeDeltas)
        {
            foreach (var inventory in delta.ActorInventories)
                AddQuestStacks(questStacks, DaggerfallItemOwner.Actor(inventory.EntityId), inventory.Inventory.Stacks);
            foreach (var corpse in delta.Corpses)
                AddQuestStacks(questStacks, DaggerfallItemOwner.Corpse(corpse.ActorId), corpse.Stacks);
        }
        List<DaggerfallUniqueSave> detachedDeterministicUniques = [];
        foreach (ActorLedgerEntry entry in ActorLedger)
        {
            if (!HasLedgerOwnedDetachedState(entry))
                continue;
            if (entry.Combat?.DetachedInventory is { } detInv)
            {
                AddQuestStacks(questStacks, DaggerfallItemOwner.Actor(detInv.EntityId), detInv.Inventory.Stacks);
                detachedDeterministicUniques.AddRange(detInv.Inventory.UniqueItems);
            }
            if (entry.Combat?.DetachedCorpse is { } detCorpse)
            {
                AddQuestStacks(questStacks, DaggerfallItemOwner.Corpse(detCorpse.ActorId), detCorpse.Stacks);
                detachedDeterministicUniques.AddRange(detCorpse.UniqueItems);
            }
        }
        foreach (var storage in Property.Storage)
            AddQuestStacks(questStacks, DaggerfallItemOwner.Property(storage.ContainerId), storage.Inventory.Stacks);
        DaggerfallUniqueSave[] questUnique = [.. Inventory.UniqueItems, .. ActorInventories.SelectMany(value => value.Inventory.UniqueItems),
            .. Corpses.SelectMany(value => value.UniqueItems), .. GroundContainers.SelectMany(value => value.Inventory.UniqueItems),
            .. QuestCustody.SelectMany(value => value.Inventory.UniqueItems), .. (Wagon?.Inventory.UniqueItems ?? []),
            .. Merchants.SelectMany(value => value.Inventory.UniqueItems), .. Merchants.SelectMany(value => value.Custody.UniqueItems),
            .. Property.Storage.SelectMany(value => value.Inventory.UniqueItems), .. inactiveRuntimeDeltas.SelectMany(value => value.ActorInventories).SelectMany(value => value.Inventory.UniqueItems),
            .. inactiveRuntimeDeltas.SelectMany(value => value.Corpses).SelectMany(value => value.UniqueItems), .. detachedDeterministicUniques];
        if (Quests.PendingOffer is { } pendingOffer && (pendingOffer.Quest.QuestorId is not long giver
            || !savedNpcs.TryGetValue(giver, out var offerNpc) || new DaggerfallNpcSite(offerNpc.Region, offerNpc.Location, offerNpc.Building, offerNpc.ProfileId) != pendingOffer.Site))
            throw new ArgumentException("Saved quest offer has no matching provider.");
        Quests.ValidateBindings(combatants, savedLedger, locations, questStacks, questUnique.ToDictionary(value => value.EntityId),
            QuestCustody.ToDictionary(value => value.Id, value => value.InstanceId), savedNpcs, definitions, allBanished.ToHashSet());
        foreach (var reward in Quests.Instances.SelectMany(instance => instance.Receipts).Select(entry => entry.State)
            .Select(operation => operation.Reward).OfType<DaggerfallQuestRewardState>())
            if (reward is { LootOpened: false, GroundContainer: { } rewardContainer } && !GroundContainers.Any(ground => ground.Id == rewardContainer))
                throw new ArgumentException("Pending quest reward refers to an unavailable loot container.");
        DaggerfallActiveEffectSave[] allEffects =
        [
            .. ActiveEffects,
            .. inactiveRuntimeDeltas.SelectMany(delta => delta.Effects),
            .. ActorLedger.Where(entry => HasLedgerOwnedDetachedState(entry) && entry.Combat?.DetachedEffects is { Length: > 0 })
                .SelectMany(entry => entry.Combat!.DetachedEffects!),
        ];
        if (uniqueItems.Values.Any(item => item.HealthLeechLastUsedMinute > new World.DaggerfallCalendar(Calendar.Year, Calendar.Month, Calendar.Day, Calendar.Hour, Calendar.Minute, Calendar.Second).ToAbsoluteSeconds() / 60))
            throw new ArgumentException("Saved health-leech last use is later than the current calendar.");
        ValidateActiveEffects(allEffects, combatants, uniqueItems, definitions.Magic);
        var racialEffects = allEffects.Where(effect => effect.EffectKey == DaggerfallRacialOverrides.EffectKey).ToArray();
        if (racialEffects.Length > 1) throw new ArgumentException("Saved player has multiple racial overrides.");
        foreach (var racial in racialEffects)
        {
            if (racial.TargetId != DaggerfallActorIdentity.PlayerEntityId || racial.Lasts is not null || racial.ItemId is not null)
                throw new ArgumentException("Saved racial override must be a permanent player effect.");
            var state = DaggerfallRacialOverrides.Read(racial.State);
            string[] required = state.Vampire is { } vampire
                ? Policies.DaggerfallVampirismPolicy.GrantedSpells(definitions.Magic, vampire.Clan) : ["spell.085"];
            var kind = state.Vampire is null ? DaggerfallSpellGrantKind.Lycanthropy : DaggerfallSpellGrantKind.Vampirism;
            var grants = Character?.SpellGrants?.Where(grant => grant.Source == racial.Instance).ToArray() ?? [];
            if (grants.Length != required.Length || required.Any(spell => grants.Count(grant => grant.Spell == spell && grant.Kind == kind) != 1))
                throw new ArgumentException("Saved racial override is missing or has unexpected protected curse spells.");
            long currentMinute = new World.DaggerfallCalendar(Calendar.Year, Calendar.Month, Calendar.Day, Calendar.Hour, Calendar.Minute, Calendar.Second).ToAbsoluteSeconds() / 60;
            if (state.AcquiredMinute > currentMinute || state.Vampire?.LastFedMinute > currentMinute)
                throw new ArgumentException("Saved racial override contains future transition or feeding time.");
        }
        foreach (var grant in Character?.SpellGrants ?? [])
            if (!Enum.IsDefined(grant.Kind) || !racialEffects.Any(effect => effect.Instance == grant.Source))
                throw new ArgumentException($"Saved spell grant '{grant.Spell}' has no matching active racial source '{grant.Source}'.");
        Social.Validate(definitions.Factions);
        Character?.Validate(definitions);
        if (ReadySpell is { } ready && (!Enum.IsDefined(ready.Source) || ready.Cost < 0 || ready.ItemId is not null && ready.Cost != 0
            || ready.Source is DaggerfallCastSource.ItemHeld or DaggerfallCastSource.ItemStrike
            || (ready.ItemId is null) != (ready.Source is DaggerfallCastSource.Spell or DaggerfallCastSource.DungeonAction)
            || !definitions.Magic.Spells.ContainsKey(ready.SpellKey)
            || ready.Source == DaggerfallCastSource.DungeonAction
                && DaggerfallMagicCostPolicy.TargetForRangeType(definitions.Magic.Spells[ready.SpellKey].RangeType) != DaggerfallSpellTarget.CasterOnly
            || ready.Source == DaggerfallCastSource.DungeonAction && ready.Cost != 0
            || ready.Source != DaggerfallCastSource.DungeonAction && ready.ItemId is null && Character?.KnownSpells?.Contains(ready.SpellKey) != true))
            throw new ArgumentException($"Saved ready spell '{ready.SpellKey}' has an invalid spell or item source.");

        ValidateEffectSourceReferences(
        [
            (DaggerfallActorIdentity.PlayerEntityId, Player.Stats),
            .. ActorLedger.Where(entry => entry.Vitals is not null).Select(entry => (entry.DurableId, entry.Vitals!.Stats)),
        ],
        allEffects, Inventory, definitions.Magic);
        IReadOnlySet<long> tombstonedActors = savedLedger.RemovedIdentities(DurableIdentityKind.Actor)
            .Select(value => checked((long)value))
            .ToHashSet();
        return new DaggerfallResolvedRestore(this, savedLedger, tombstonedActors, definitions);
    }

    internal DurableIdentityState RestoredIdentities() => Identities.Validate().RequireKinds(PersistedKinds);

    private static bool HasLedgerOwnedDetachedState(ActorLedgerEntry entry) =>
        !entry.Origin.IsFixedPlacement
        && (entry.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual
            || entry.Location?.Kind is ActorLocationKind.OnOverlandBand or ActorLocationKind.WithParty or ActorLocationKind.OffStage);

    private static void ValidateBanished(long[] removed, IEnumerable<long> placements, IEnumerable<long> live)
    {
        ArgumentNullException.ThrowIfNull(removed);
        HashSet<long> admitted = [.. placements], active = [.. live];
        if (removed.Distinct().Count() != removed.Length || removed.Any(id => !admitted.Contains(id) || active.Contains(id)))
            throw new ArgumentException("Banished actors must name unique admitted placements absent from the live actor state.");
    }

    internal DaggerfallSavePayload Validate()
    {
        if (MagicRounds < 0) throw new ArgumentException("Saved magic-round cadence cannot be negative.");
        if (NextCastSequence < 1) throw new ArgumentException("Saved next cast sequence must be positive.");
        if (PoisonDraws < 0) throw new ArgumentException("Saved poison draw count cannot be negative.");
        ArgumentNullException.ThrowIfNull(Player);
        if (Guard is { } guard) DaggerfallContactGuard.Validate(guard);
        PendingDispel?.Validate();
        if (PendingTeleport is not null && string.IsNullOrWhiteSpace(PendingTeleport)) throw new ArgumentException("Saved teleport choice requires its paid cast identity.");
        if (!double.IsFinite(PlaySeconds) || PlaySeconds < 0) throw new ArgumentException("Saved play time must be a finite, non-negative number of seconds.");
        TeleportAnchor?.Validate();
        PendingIdentify?.Validate();
        PendingCreateItem?.Validate();
        ArgumentNullException.ThrowIfNull(ActorLedger);
        ArgumentNullException.ThrowIfNull(Inventory);
        ArgumentNullException.ThrowIfNull(Corpses);
        ArgumentNullException.ThrowIfNull(GroundContainers);
        ArgumentNullException.ThrowIfNull(UnsettledLooseItems);
        if (UnsettledLooseItems.Length > 0)
        {
            HashSet<long> groundIds = [.. GroundContainers.Select(ground => ground.Id)];
            HashSet<long> seenUnsettled = [];
            foreach (long id in UnsettledLooseItems)
            {
                if (id <= 0 || !groundIds.Contains(id) || !seenUnsettled.Add(id))
                    throw new ArgumentException($"Saved unsettled loose item '{id}' must uniquely reference a saved ground container.");
            }
        }
        ArgumentNullException.ThrowIfNull(QuestCustody);
        ArgumentNullException.ThrowIfNull(Services);
        Services.Validate();
        ArgumentNullException.ThrowIfNull(Merchants);
        foreach (DaggerfallMerchantSave merchant in Merchants)
        {
            ArgumentNullException.ThrowIfNull(merchant);
            merchant.Validate();
        }
        ArgumentNullException.ThrowIfNull(QuestTraining);
        QuestTraining.Validate();
        ArgumentNullException.ThrowIfNull(RegionalPrices);
        RegionalPrices.Validate();
        ArgumentNullException.ThrowIfNull(Transport);
        Transport.Validate();
        Wagon?.Validate();
        ArgumentNullException.ThrowIfNull(DialogueWorld);
        DialogueWorld.Validate();
        ArgumentNullException.ThrowIfNull(Notebook);
        Notebook.Validate();
        ArgumentNullException.ThrowIfNull(Identities);
        ArgumentNullException.ThrowIfNull(CombatCooldowns);
        ArgumentNullException.ThrowIfNull(Calendar);
        ArgumentNullException.ThrowIfNull(Weather);
        Weather.Validate();
        ArgumentNullException.ThrowIfNull(Summoning);
        Summoning.Validate();
        ArgumentNullException.ThrowIfNull(Site);
        ArgumentNullException.ThrowIfNull(ActorInventories);
        ArgumentNullException.ThrowIfNull(Variables);
        Variables.Validate();
        if (!double.IsFinite(EffectClockMinutes) || EffectClockMinutes < 0d)
            throw new ArgumentOutOfRangeException(nameof(EffectClockMinutes), "Saved effect clock minutes must be finite and non-negative.");
        if (NextEffectNumber < 0)
            throw new ArgumentOutOfRangeException(nameof(NextEffectNumber), "Saved next effect number cannot be negative.");
        ArgumentNullException.ThrowIfNull(ActiveEffects);
        ArgumentNullException.ThrowIfNull(Infections);
        Infections.Validate();
        long infectionDay = new DaggerfallCalendar(Calendar.Year, Calendar.Month, Calendar.Day, Calendar.Hour, Calendar.Minute, Calendar.Second).DayNumber;
        if (Infections.LastOutcomes.Any(value => value.Day > infectionDay))
            throw new ArgumentException("Saved infection cleanup is later than the calendar.");
        foreach (var effect in ActiveEffects) DaggerfallTransformationInfectionPolicy.ValidateSaved(effect, infectionDay);
        ArgumentNullException.ThrowIfNull(SkillUses);
        SkillUses.Validate();
        ArgumentNullException.ThrowIfNull(Social);
        Social.Validate();
        ArgumentNullException.ThrowIfNull(OfficeLedger);
        OfficeLedger.Validate();
        ArgumentNullException.ThrowIfNull(WorldConditions);
        WorldConditions.Validate();
        ArgumentNullException.ThrowIfNull(WordSpread);
        WordSpread.Validate();
        ArgumentNullException.ThrowIfNull(LocalHouseholds);
        LocalHouseholds.Validate();
        ArgumentNullException.ThrowIfNull(ShopContinuity);
        ShopContinuity.Validate();
        ArgumentNullException.ThrowIfNull(FeudVendetta);
        FeudVendetta.Validate();
        ArgumentNullException.ThrowIfNull(CourierDispatches);
        CourierDispatches.Validate();
        ArgumentNullException.ThrowIfNull(ConditionCounterplay);
        ConditionCounterplay.Validate();
        ArgumentNullException.ThrowIfNull(NoticeBounties);
        NoticeBounties.Validate();
        PoliticalBoard?.Validate();
        ArgumentNullException.ThrowIfNull(Quests);
        Quests.Validate();
        ArgumentNullException.ThrowIfNull(Doors);
        foreach (DaggerfallDoorSave door in Doors) { ArgumentNullException.ThrowIfNull(door); door.Validate(); }
        ArgumentNullException.ThrowIfNull(DungeonMotion);
        DungeonMotion.Validate();
        if (ExteriorResidency is { } exterior)
        {
            DaggerfallExteriorWorldBounds.Daggerfall.Require(exterior.Center, nameof(ExteriorResidency));
            DaggerfallExteriorWorldBounds.Daggerfall.Require(exterior.Origin, nameof(ExteriorResidency));
            if (Site.ActiveProfile?.Require().Kind != DaggerfallWorldProfileKind.Exterior)
                throw new ArgumentException("Saved exterior residency requires an active exterior profile.", nameof(ExteriorResidency));
        }
        if (ExteriorLocationResidency is { } location)
        {
            location.Validate();
            if (Site.ActiveProfile?.Require() != location.Profile.Require())
                throw new ArgumentException("Saved exterior location residency must name the active profile.", nameof(ExteriorLocationResidency));
            DaggerfallExteriorWorldBounds.Daggerfall.Require(location.Cell, nameof(ExteriorLocationResidency));
            if (Site.ActiveProfile?.Require().Kind != DaggerfallWorldProfileKind.Exterior)
                throw new ArgumentException("Saved exterior location residency requires an active exterior profile.", nameof(ExteriorLocationResidency));
        }
        ArgumentNullException.ThrowIfNull(WorldVariants);
        var variantSites = new HashSet<(int, int)>();
        foreach (var variant in WorldVariants)
        {
            ArgumentNullException.ThrowIfNull(variant);
            variant.Validate();
            if (!variantSites.Add((variant.Region, variant.Location)))
                throw new ArgumentException("Saved world variants repeat a location selection.");
        }
        ArgumentNullException.ThrowIfNull(SiteDeltas);
        foreach (DaggerfallSiteDeltaSave delta in SiteDeltas) delta.Validate();
        ArgumentNullException.ThrowIfNull(Currency);
        Currency.Validate();
        ArgumentNullException.ThrowIfNull(Bank);
        Bank.Validate();
        ArgumentNullException.ThrowIfNull(Loans);
        Loans.Validate();
        ArgumentNullException.ThrowIfNull(Property);
        Property.Validate();
        ArgumentNullException.ThrowIfNull(Lodging);
        Lodging.Validate();
        ArgumentNullException.ThrowIfNull(Expedition);
        Expedition.Validate();
        ArgumentNullException.ThrowIfNull(Crime);
        Crime.Validate();
        ArgumentNullException.ThrowIfNull(KnightlyClaims);
        KnightlyClaims.Validate();
        ulong regionalBankTotal = 0;
        foreach (DaggerfallBankAccountSave account in Bank.Accounts)
            regionalBankTotal = checked(regionalBankTotal + account.Gold);
        if (regionalBankTotal != Currency.AccountGold)
            throw new ArgumentException("Saved regional bank accounts must sum to the currency settlement account.", nameof(Bank));
        ArgumentNullException.ThrowIfNull(Locomotion);
        Locomotion.Validate();
        ArgumentNullException.ThrowIfNull(Climbing);
        Climbing.Validate();
        ArgumentNullException.ThrowIfNull(Swimming);
        Swimming.Validate();
        ArgumentNullException.ThrowIfNull(EquipCountdown);
        EquipCountdown.Validate();
        ArgumentNullException.ThrowIfNull(DungeonDiscovery);
        foreach (DaggerfallDungeonDiscoverySnapshot snapshot in DungeonDiscovery) ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(DungeonActions);
        foreach (DaggerfallDungeonActionGraphSnapshot snapshot in DungeonActions)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            snapshot.Validate();
        }
        ArgumentNullException.ThrowIfNull(DungeonText);
        DungeonText.Validate();
        ArgumentNullException.ThrowIfNull(Encounters);
        Encounters.Validate();
        ArgumentNullException.ThrowIfNull(Character);
        LevelUp?.Validate();
        if (LevelUp is not null && !LevelUp.MatchesProgressionLevel(Level))
            throw new ArgumentException("Saved Daggerfall attribute allocation does not match its progression level.", nameof(LevelUp));
        if (Experience < 0 || Level < 1)
            throw new ArgumentOutOfRangeException(nameof(Experience), "Saved progression must be non-negative and begin at level one.");
        if (!double.IsFinite(Calendar.RemainderSeconds) || Calendar.RemainderSeconds < 0d || Calendar.RemainderSeconds >= 1d)
            throw new ArgumentException("Saved calendar remainder must be a fraction of one second.");
        Player.Validate();
        ValidateStats(Player.Stats, "player");
        HashSet<long> actorIds = [];
        foreach (ActorLedgerEntry entry in ActorLedger)
        {
            ArgumentNullException.ThrowIfNull(entry);
            entry.Validate();
            if (!actorIds.Add(entry.DurableId))
                throw new ArgumentException($"Saved actor ledger identity {entry.DurableId} appears more than once.");
            if (entry.Vitals is { } vitals)
                ValidateStats(vitals.Stats, $"actor {entry.DurableId}");
        }
        RestoredNpcs().Validate();
        Inventory.Validate();
        HashSet<long> corpseActors = [];
        HashSet<ulong> containerIdentities = [];
        foreach (DaggerfallCorpseSave corpse in Corpses)
        {
            ArgumentNullException.ThrowIfNull(corpse);
            if (corpse.ActorId <= 0 || !corpseActors.Add(corpse.ActorId))
                throw new ArgumentException("Saved corpse actor identities must be positive and unique.");
            corpse.Validate();
            if (!containerIdentities.Add(corpse.ContainerId))
                throw new ArgumentException("Saved corpse container identities must be positive and unique.");
        }
        foreach (DaggerfallGroundContainerSave ground in GroundContainers)
        {
            ArgumentNullException.ThrowIfNull(ground);
            ground.Validate();
            if (!containerIdentities.Add(checked((ulong)ground.Id)))
                throw new ArgumentException("Saved container identities must be distinct across corpses and ground drops.");
        }
        if (Wagon is { } savedWagon && !containerIdentities.Add(checked((ulong)savedWagon.Id)))
            throw new ArgumentException("Saved wagon identity must be distinct from corpse and ground containers.");
        foreach (DaggerfallPropertyStorageSave storage in Property.Storage)
            if (!containerIdentities.Add(checked((ulong)storage.ContainerId)))
                throw new ArgumentException($"Saved property storage container {storage.ContainerId} collides with another container.");
        foreach (ActorLedgerEntry entry in ActorLedger)
            if (entry.Combat?.DetachedCorpse is { } corpse && !containerIdentities.Add(corpse.ContainerId))
                throw new ArgumentException("Saved inactive corpse container identities must be distinct from active containers and each other.");
        HashSet<string> custodyQuests = new(StringComparer.Ordinal);
        foreach (var custody in QuestCustody)
        {
            if (custody.Id <= 0 || string.IsNullOrWhiteSpace(custody.InstanceId) || !custodyQuests.Add(custody.InstanceId)
                || !Quests.Instances.Any(value => value.InstanceId == custody.InstanceId && value.Lifecycle == DaggerfallQuestLifecycle.Active)) throw new ArgumentException("Quest custody requires a distinct known quest and positive owner identity.");
            ArgumentNullException.ThrowIfNull(custody.Inventory);
            custody.Inventory.Validate();
            if (custody.Inventory.Equipment.Length != 0) throw new ArgumentException("Quest custody cannot equip items.");
            if (!containerIdentities.Add(checked((ulong)custody.Id))) throw new ArgumentException("Quest custody identity collides with another container.");
        }
        HashSet<string> merchantKeys = new(StringComparer.Ordinal);
        foreach (DaggerfallMerchantSave merchant in Merchants)
        {
            if (!merchantKeys.Add(merchant.Key)) throw new ArgumentException("Saved merchant providers must have distinct keys.");
            if (!containerIdentities.Add(checked((ulong)merchant.MerchantContainerId)
                ) || !containerIdentities.Add(checked((ulong)merchant.CustodyContainerId)))
                throw new ArgumentException("Saved merchant container identities must be distinct from every other container.");
        }
        HashSet<long> inventoryActors = [];
        foreach (DaggerfallActorInventorySave inventory in ActorInventories)
        {
            ArgumentNullException.ThrowIfNull(inventory);
            if (inventory.EntityId <= 0 || !inventoryActors.Add(inventory.EntityId))
                throw new ArgumentException("Saved actor inventories must name distinct positive actors.");
            inventory.Validate();
        }
        HashSet<long> cooldownActors = [];
        foreach (DaggerfallCombatCooldownSave cooldown in CombatCooldowns)
        {
            ArgumentNullException.ThrowIfNull(cooldown);
            if (cooldown.AttackerId <= 0 || cooldown.RemainingSteps == 0 || !cooldownActors.Add(cooldown.AttackerId))
                throw new ArgumentException("Saved attack cooldowns must name distinct actors and positive remaining steps.");
        }
        foreach (DaggerfallActiveEffectSave effect in ActiveEffects)
        {
            ArgumentNullException.ThrowIfNull(effect);
            effect.Validate();
        }
        Identities.Validate().RequireKinds(PersistedKinds);
        Site.Validate();
        return this;
    }

    private static void ValidateStats(DaggerfallStatsSave stats, string owner)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(stats.Snapshot);
        ArgumentNullException.ThrowIfNull(stats.Sources);
        _ = DaggerfallStatsSaveBoundary.Restore(stats, default);
    }

    private static void ValidateDungeonMotion(DaggerfallSiteProfile profile, DaggerfallDungeonMotionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(snapshot);
        Dictionary<string, DaggerfallDungeonActionDefinition> actions = profile.DungeonActions
            .ToDictionary(action => action.Id, StringComparer.Ordinal);
        List<(string ActionId, double DurationSeconds)> expected = [];
        foreach (DaggerfallDungeonActionModelDefinition model in profile.DungeonActionModels)
        {
            if (model.DoorIdentity is not null) continue;
            if (!actions.TryGetValue(model.ActionId, out DaggerfallDungeonActionDefinition? action))
                throw new ArgumentException($"Selected action model '{model.ActionId}' has no world action definition.");
            if (action.Motion is { } specification)
                expected.Add((action.Id, specification.DurationSeconds));
        }
        DaggerfallDungeonMotionRuntime.ValidateSnapshot(profile.ProfileKey.LogicalId, expected, snapshot);
    }

    private static void RequireSite(DaggerfallSiteIdSave? id, HashSet<(int Region, int Index)> locations, string owner)
    {
        if (id is null) return;
        DaggerfallSiteId site = id.Require();
        if (!locations.Contains((site.Region, site.Index)))
            throw new ArgumentException($"Saved {owner} {site} is not defined by the selected content.");
    }

    /// <summary>Every materialized unique item must already be live in the persisted item ledger.</summary>
    private static void RequireLiveUniqueItems(DurableIdentityAllocator identities, IEnumerable<ulong> uniqueItems)
    {
        foreach (ulong itemId in uniqueItems)
        {
            DurableIdentityClassification classification = identities.Classify(new DurableIdentityReference(DurableIdentityKind.Item, itemId));
            if (classification != DurableIdentityClassification.Live)
                throw new ArgumentException($"Saved unique item '{itemId}' is {classification} in the persisted item identity ledger.");
        }
    }

    private static void RequireLiveCorpseContainer(DurableIdentityAllocator identities, DaggerfallCorpseSave corpse)
    {
        DurableIdentityReference identity = new(DurableIdentityKind.Container, corpse.ContainerId);
        if (identities.Classify(identity) != DurableIdentityClassification.Live)
            throw new ArgumentException($"Saved corpse {corpse.ActorId} container {corpse.ContainerId} is not live in the persisted identity ledger.");
    }

    private static bool IsAdmittedDynamicDefinition(DaggerfallDefinitions definitions, string definition) =>
        !string.IsNullOrWhiteSpace(definition)
        && (definition is DaggerfallActorKinds.Civilian or DaggerfallActorKinds.StaticNpc
            || definitions.Actors.ContainsKey(new DaggerfallActorId(definition)));

    private static void ValidateInventory(DaggerfallInventorySave inventory, DaggerfallDefinitions definitions, Dictionary<ulong, DaggerfallItemMetadataSave> allUnique, DaggerfallItemOwner owner, bool requireEquipment)
    {
        inventory.Validate();
        foreach (var item in inventory.UniqueItems.Where(value => value.Metadata.HeldCast is not null))
        {
            var held = item.Metadata.HeldCast!;
            if (held.CasterId != owner.Id || !requireEquipment || item.Metadata.CurrentCondition <= 0
                || !inventory.Equipment.Any(slot => slot.ItemEntityId == item.EntityId)
                || !definitions.Magic.TryEnchantments(item.Metadata, out var payloads)
                || !payloads.Any(effect => effect.Type == 1))
                throw new ArgumentException($"Saved held spell cadence on item {item.EntityId} has no equipped cast source.");
        }
        foreach (DaggerfallStackSave stack in inventory.Stacks) RequireFungible(definitions, stack, owner);
        Dictionary<ulong, DaggerfallItemDefinition> unique = [];
        foreach (DaggerfallUniqueSave saved in inventory.UniqueItems)
        {
            if (!definitions.TryResolveItem(new DaggerfallItemId(saved.ItemId), out DaggerfallItemDefinition definition) || definition.IsFungible || !allUnique.TryAdd(saved.EntityId, saved.Metadata))
                throw new ArgumentException($"Saved {owner.Scope} {owner.Id} unique item '{saved.EntityId}' is missing, incompatible, or duplicated.");
            RequireMetadata(definitions, saved.ItemId, saved.Metadata, owner);
            unique.Add(saved.EntityId, definition);
        }
        if (!requireEquipment && inventory.Equipment.Length != 0)
            throw new ArgumentException($"Saved {owner.Scope} {owner.Id} cannot equip items.");
        foreach (IGrouping<ulong, DaggerfallEquipmentSave> group in inventory.Equipment.GroupBy(value => value.ItemEntityId))
        {
            if (!unique.TryGetValue(group.Key, out DaggerfallItemDefinition? item) || item.Equipment is null)
                throw new ArgumentException($"Saved {owner} equipment refers to unknown unique item {group.Key}.");
            DaggerfallItemMetadataSave metadata = inventory.UniqueItems.Single(value => value.EntityId == group.Key).Metadata;
            if (metadata.MaximumCondition > 0 && metadata.CurrentCondition == 0)
                throw new ArgumentException($"Saved equipment refers to broken unique item {group.Key}.");
            foreach (DaggerfallEquipmentSave equipped in group)
            {
                if (!definitions.EquipmentSlots.TryGetValue(new DaggerfallEquipmentSlotId(equipped.SlotId), out DaggerfallEquipmentSlotDefinition? slot)
                    || !item.Equipment.Classifications.Any(classification => slot.AllowedClassifications.Contains(classification)))
                    throw new ArgumentException($"Saved equipment slot '{equipped.SlotId}' is incompatible with unique item {group.Key}.");
            }
        }
    }

    private static void RequireFungible(DaggerfallDefinitions definitions, DaggerfallStackSave stack, DaggerfallItemOwner owner)
    {
        if (!definitions.TryResolveItem(new DaggerfallItemId(stack.ItemId), out DaggerfallItemDefinition definition) || !definition.IsFungible)
            throw new ArgumentException($"Saved {owner.Scope} {owner.Id} stack '{stack.ItemId}' is not a selected fungible item.");
        if (stack.Quantity > definition.MaximumQuantity)
            throw new ArgumentException($"Saved {owner.Scope} {owner.Id} stack '{stack.ItemId}' exceeds its authored maximum quantity.");
        DaggerfallItemInstanceMetadata metadata = RequireMetadata(definitions, stack.ItemId, stack.Metadata, owner);
        if (metadata.Enchantment is not null || metadata.MadeEnchantment is not null)
            throw new ArgumentException($"Saved {owner.Scope} {owner.Id} stack '{stack.ItemId}' cannot carry an enchantment.");
    }

    private static void AddQuestStacks(Dictionary<(string Scope, long OwnerId, string StackId), DaggerfallStackSave> target, DaggerfallItemOwner owner, IEnumerable<DaggerfallStackSave> stacks)
    {
        foreach (DaggerfallStackSave stack in stacks)
            if (!target.TryAdd((owner.Scope, owner.Id, stack.StackId), stack))
                throw new ArgumentException($"Saved stack '{stack.StackId}' appears more than once for {owner.Scope} {owner.Id}.");
    }

    private static DaggerfallItemInstanceMetadata RequireMetadata(DaggerfallDefinitions definitions, string itemId, DaggerfallItemMetadataSave metadata, DaggerfallItemOwner owner)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        DaggerfallItemInstanceMetadata restored = DaggerfallItemInstanceMetadata.Restore(itemId, metadata);
        if (restored.Owner != owner)
            throw new ArgumentException($"Saved item '{itemId}' has metadata ownership {restored.Owner.Scope} {restored.Owner.Id}, not {owner.Scope} {owner.Id}.");
        bool isBook = definitions.TryResolveItem(new DaggerfallItemId(itemId), out DaggerfallItemDefinition definition)
            && definition.Template?.Groups.Contains("Books", StringComparer.Ordinal) == true;
        if (restored.BookId is int bookId)
        {
            if (!isBook)
                throw new ArgumentException($"Saved item '{itemId}' carries book identity {bookId}, but is not a book item.");
            if (!definitions.Books.Books.TryGetValue(bookId, out DaggerfallBookDefinition? book))
                throw new ArgumentException($"Saved book item '{itemId}' names unpublished book {bookId}.");
            if (book.Disposition != DaggerfallBookDisposition.Read)
                throw new ArgumentException($"Saved book item '{itemId}' names unreadable book {bookId}.");
        }
        else if (isBook)
        {
            throw new ArgumentException($"Book item '{itemId}' has no selected book identity.");
        }
        bool potionItem = definitions.RequireItem(new(itemId)).Template?.Index is 83 or 278;
        if (potionItem != (restored.PotionRecipeKey is not null)
            || restored.PotionRecipeKey is int recipe && !definitions.Magic.PotionRecipes.ContainsKey(recipe))
            throw new ArgumentException($"Saved item '{itemId}' requires its published potion recipe identity.");
        if (restored.CapturedSoulMobileId is int soul && !definitions.Actors.Values.Any(actor => actor.Kind == DaggerfallActorKinds.Monster && actor.MobileId == soul))
            throw new ArgumentException($"Saved item {itemId} names unpublished creature soul {soul}.");
        if (restored.CapturedSoulMobileId is not null && !DaggerfallSoulGems.IsTrap(restored, definitions.Magic))
            throw new ArgumentException($"Saved item {itemId} cannot hold a soul.");
        if (restored.MadeEnchantment is { } made)
        {
            DaggerfallEnchantmentConstruction.Validate(definitions.Magic, made);
            var plain = restored with { MadeEnchantment = null, WeightClassicUnits = null };
            var canonical = DaggerfallEnchantmentConstruction.Quote(definitions, plain, made.Name,
                made.Settings.Where(value => value.Parent is null).Select(value => value.Key));
            if (made.Value != canonical.Enchantment.Value || !made.Settings.SequenceEqual(canonical.Enchantment.Settings)
                || restored.WeightClassicUnits != DaggerfallEnchantmentConstruction.EnchantedWeight(definitions, plain, canonical.Enchantment))
                throw new ArgumentException($"Saved made item '{itemId}' differs from its canonical enchantment value, weight, or forced settings.");
        }
        definitions.Magic.TryEnchantments(restored, out var currentPayloads);
        bool hasBoundSoul = currentPayloads.Any(value => value.Type == 15);
        if ((restored.BoundSoulReleased || restored.BoundSoulReleasePending) && !hasBoundSoul
            || restored.BoundSoulReleased && restored.BoundSoulReleasePending)
            throw new ArgumentException($"Saved item '{itemId}' has invalid bound-soul release state.");
        if (currentPayloads.Where(value => value.Type == 15).Any(value => !definitions.Actors.Values.Any(actor => actor.Kind == DaggerfallActorKinds.Monster && actor.MobileId == value.Param)))
            throw new ArgumentException($"Saved item '{itemId}' binds an unavailable creature soul.");

        if (restored.Enchantment is not { } enchantment) return restored;
        if (!definitions.Magic.MagicItems.ContainsKey(enchantment))
            throw new ArgumentException($"Saved item '{itemId}' names unpublished magic metadata '{enchantment}'.");
        string suffix = $"-magic-{enchantment.Replace('.', '-')}";
        bool factoryMagic = itemId.EndsWith(suffix, StringComparison.Ordinal)
            && definitions.TryResolveItem(new DaggerfallItemId(itemId[..^suffix.Length]), out _);
        bool plainEnchanted = definitions.TryResolveItem(new DaggerfallItemId(DaggerfallMagicItemIds.For(itemId, enchantment)), out _);
        if (!factoryMagic && !plainEnchanted)
            throw new ArgumentException($"Saved enchantment '{enchantment}' is incompatible with item definition '{itemId}'.");
        return restored;
    }

    /// <summary>Every effect-backed stat source must have the active effect or equipped item that owns its cleanup.</summary>
    private static void ValidateEffectSourceReferences(
        IEnumerable<(long ActorId, DaggerfallStatsSave Stats)> actors,
        IEnumerable<DaggerfallActiveEffectSave> activeEffects,
        DaggerfallInventorySave playerInventory,
        DaggerfallMagicCatalogSet magic)
    {
        HashSet<(string Instance, long Target)> active = activeEffects
            .Select(effect => (effect.Instance, effect.TargetId))
            .ToHashSet();
        foreach ((long actorId, DaggerfallStatsSave stats) in actors)
        foreach (DaggerfallStatSourceSave source in stats.Sources)
        {
            if (source.Identity.Kind != DaggerfallStatSourceIdentityKind.Effect) continue;
            if (actorId == DaggerfallActorIdentity.PlayerEntityId
                && DaggerfallHeldEnchantments.OwnsSavedSource(source, playerInventory, magic)) continue;
            if (!active.Contains((source.Identity.InstanceId, actorId)))
                throw new ArgumentException($"Saved effect source '{source.Identity.InstanceId}' on actor {actorId} has no matching active effect cleanup owner.");
        }
    }

    private static void ValidateActiveEffects(IEnumerable<DaggerfallActiveEffectSave> effects, ISet<long> actors, IReadOnlyDictionary<ulong, DaggerfallItemMetadataSave> uniqueItems, DaggerfallMagicCatalogSet magic)
    {
        DaggerfallActiveEffectSave[] savedEffects = effects.ToArray();
        foreach (var item in uniqueItems.Where(value => value.Value.HeldCast is not null))
        foreach (string instance in item.Value.HeldCast!.ActiveEffectInstances)
            if (!savedEffects.Any(effect => effect.Instance == instance && effect.ItemId == item.Key
                && effect.BundleKind == DaggerfallEffectBundleKind.HeldMagicItem && effect.CasterId == item.Value.HeldCast.CasterId))
                throw new ArgumentException($"Saved held source {item.Key} names missing active effect '{instance}'.");
        HashSet<string> instances = new(StringComparer.Ordinal);
        foreach (DaggerfallActiveEffectSave effect in savedEffects)
        {
            effect.Validate();
            if (!instances.Add(effect.Instance)) throw new ArgumentException($"Saved effect instance '{effect.Instance}' appears more than once.");
            if (!actors.Contains(effect.TargetId)) throw new ArgumentException($"Saved effect instance '{effect.Instance}' targets missing actor {effect.TargetId}.");
            if (effect.CasterId is long caster && !actors.Contains(caster)) throw new ArgumentException($"Saved effect instance '{effect.Instance}' names missing caster {caster}.");
            if (effect.BundleKind == DaggerfallEffectBundleKind.HeldMagicItem && effect.ItemId is null)
                throw new ArgumentException($"Saved held effect '{effect.Instance}' has no item source.");
            if (effect.ItemId is ulong item)
            {
                if (!uniqueItems.TryGetValue(item, out var metadata)) throw new ArgumentException($"Saved effect instance '{effect.Instance}' names missing item {item}.");
                if (effect.BundleKind == DaggerfallEffectBundleKind.HeldMagicItem
                    && (effect.CasterId is null || effect.TargetId != effect.CasterId || effect.Lasts is not null
                        || metadata.HeldCast is null && magic.TryEnchantments(metadata, out var payloads) && payloads.Any(value => value.Type == 1)
                        || metadata.HeldCast is { } held && (effect.CasterId != held.CasterId || !held.ActiveEffectInstances.Contains(effect.Instance))))
                    throw new ArgumentException($"Saved held effect '{effect.Instance}' has no matching held source or lifetime.");
                // A held bundle ends with its item's break; a used or striking item's effect outlives it.
                if (effect.BundleKind == DaggerfallEffectBundleKind.HeldMagicItem && metadata.MaximumCondition > 0 && metadata.CurrentCondition == 0)
                    throw new ArgumentException($"Saved held effect '{effect.Instance}' names broken item {item}.");
            }
        }
    }
}

internal sealed record DaggerfallCombatCooldownSave(long AttackerId, ulong RemainingSteps);

internal sealed record DaggerfallCalendarSave(int Year, int Month, int Day, int Hour, int Minute, int Second, double RemainderSeconds);

/// <summary>One persisted variable: its scope, owner, key and value.</summary>
internal sealed record DaggerfallVariableSave(int Scope, int Owner, int Key, bool Value)
{
    internal DaggerfallVariableAddress Require()
    {
        DaggerfallVariableScope scope = Scope switch
        {
            0 => DaggerfallVariableScope.Global,
            1 => DaggerfallVariableScope.Region,
            2 => DaggerfallVariableScope.Faction,
            _ => throw new InvalidOperationException($"Saved variable names scope {Scope}, which the contract does not declare."),
        };
        return new DaggerfallVariableAddress(scope, Owner, Key);
    }
}

/// <summary>The session's written variables in a stable order.</summary>
internal sealed record DaggerfallVariablesSave(DaggerfallVariableSave[] Entries)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Entries);
        foreach (DaggerfallVariableSave entry in Entries)
        {
            ArgumentNullException.ThrowIfNull(entry);
            entry.Require();
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(DaggerfallDispelRequest))]
[JsonSerializable(typeof(DaggerfallTutorialProgress))]
[JsonSerializable(typeof(DaggerfallTeleportAnchor))]
[JsonSerializable(typeof(DaggerfallIdentifyRequest))]
[JsonSerializable(typeof(DaggerfallInfectionsSave))]
[JsonSerializable(typeof(DaggerfallSavePayload))]
[JsonSerializable(typeof(RustyWorlds.Questing.QuestsState))]
[JsonSerializable(typeof(DaggerfallStatsSave))]
[JsonSerializable(typeof(DaggerfallNotebookSave))]
[JsonSerializable(typeof(DaggerfallCharacterSave))]
[JsonSerializable(typeof(DurableIdentityState))]
[JsonSerializable(typeof(KindAllocatorState))]
internal partial class DaggerfallSaveJsonContext : JsonSerializerContext;
