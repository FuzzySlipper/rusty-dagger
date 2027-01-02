using RustyWorlds.Between;
using RustyWorlds.Walking;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Targeting;
using Rusty.Engine;
using Rusty.Engine.Input;
using Rusty.Engine.Interaction;
using Rusty.Engine.Debugging;
using System.Numerics;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.Modules.Encounters;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.Guilds;
using WorldRpg.Rulesets.Daggerfall.Banking;
using WorldRpg.Rulesets.Daggerfall.Travel;
using WorldRpg.Rulesets.Daggerfall.Property;
using WorldRpg.Rulesets.Daggerfall.Crime;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.Presentation;
using WorldRpg.Kit.Progression;
using WorldRpg.Kit.World;
using KitEquipmentSlotId = WorldRpg.Kit.Inventory.EquipmentSlotId;
using KitUniqueInventoryItem = WorldRpg.Kit.Inventory.UniqueInventoryItem;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>The session's two start paths and the one constructor they share.</summary>
internal sealed partial class DaggerfallSession
{
    /// <summary>Starts a new game at the composition's start site: the one construction path for a new session.</summary>
    /// <param name="variants">
    /// The location variants a new game's opening quests selected as they started (<see cref="CreateNewGame"/>): the
    /// session's view of the catalog starts with them, and the start site is built with its own, as a restored game's is.
    /// </param>
    internal static DaggerfallSession StartNew(IEngineContext engine, DaggerfallSessionComposition composition, DaggerfallWorldVariantSave[]? variants = null)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ulong worldSocialSeed = composition.Tuning.Social.WorldSocialSeed;
        composition = composition with { Profiles = composition.Profiles?.ForSession(variants, worldSocialSeed) };
        DaggerfallSiteProfile start = composition.Profiles is { } profiles
            && (variants is { Length: > 0 } || profiles.HasCustomWorldSocialSeed)
            ? profiles.Require(composition.StartSite.ProfileKey)
            : composition.StartSite;
        return new DaggerfallSession(engine, composition, start, restore: null).AdmitComposition(engine, composition);
    }

    /// <summary>
    /// Resumes a current save: the one construction path for a restored session. The save is resolved
    /// against the admitted content before any session state or Engine resource exists.
    /// </summary>
    internal static DaggerfallSession Restore(IEngineContext engine, DaggerfallSessionComposition composition, RulesetSavePayload saved)
    {
        ArgumentNullException.ThrowIfNull(composition);
        DaggerfallSavePayload raw = DaggerfallSavePayload.Read(saved);
        if (raw.WorldVariants is null) throw new ArgumentException("Saved world variants must contain the current selection, including an empty list.");
        ulong worldSocialSeed = raw.WorldSocialSeed;
        composition = composition with { Profiles = composition.Profiles?.ForSession(raw.WorldVariants, worldSocialSeed) };
        if (composition.Profiles is null && raw.WorldVariants.Length != 0) throw new ArgumentException("Saved world variants require an admitted site catalog.");
        DaggerfallSiteProfiles? profiles = composition.Profiles;
        DaggerfallSiteProfile activeInputs = profiles is null
            ? composition.StartSite
            : raw.Site.ActiveProfile is { } profile
                ? profiles.Require(profile.Require())
                : throw new ArgumentException("A restored Daggerfall session must name its active world profile.", nameof(saved));
        DaggerfallResolvedRestore restore = raw.ResolveRestore(composition.Definitions, activeInputs, profiles, composition.Tuning);
        return new DaggerfallSession(engine, composition, activeInputs, restore).AdmitComposition(engine, composition);
    }

    /// <summary>Admits the composition's site catalog and building names onto a composed session.</summary>
    private DaggerfallSession AdmitComposition(IEngineContext engine, DaggerfallSessionComposition composition)
    {
        if (composition.Profiles is { } profiles) AdmitSiteProfiles(profiles);
        if (composition.Blocks is { } blocks) Site.AdmitBuildingNames(_random, composition.Definitions, blocks, State.Quests.LearnedBuildingName);
        return this;
    }

    /// <summary>
    /// Composes one session. A new game passes no restore; a resolved restore supplies the saved
    /// sections owners are constructed from and then the relational sections
    /// <see cref="DaggerfallSessionPersistence.Restore"/> applies in its one order.
    /// </summary>
    private DaggerfallSession(IEngineContext engine, DaggerfallSessionComposition composition, DaggerfallSiteProfile inputs,
        DaggerfallResolvedRestore? restore)
    {
        DaggerfallSavePayload? saved = restore?.Payload;
        DaggerfallDefinitions definitions = restore?.Definitions ?? composition.Definitions.ForSession([], DaggerfallSpellConstruction.ValidateDefinition);
        DaggerfallTuning tuning = composition.Tuning;
        DaggerfallSiteAudioBundles? audioBundles = composition.Audio;
        DaggerfallMusicBundle? music = composition.Music;
        // A restore resolves its saved profiles against the catalog while composing; a new game admits
        // the catalog once composed (AdmitComposition), so its action graphs and triggers grow there.
        DaggerfallSiteProfiles? profiles = restore is null ? null : composition.Profiles;
        List<IDisposable> partiallyConstructed = [];
        try
        {
            _engine = engine;
            _playerTime = new World.DaggerfallPlayerTime(engine.GameplayTime);
            _composition = composition;
            _loading = composition.Loading;
            _picture = new RustyWorlds.Loading.FirstPicture(engine.Graphics.ReadResourcePreparation, stands =>
                engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                    "worldrpg.daggerfall", "loading.picture.standstill",
                    stands.InWords(_site?.ActiveSite?.Name ?? _activeProfileKey.LogicalId), string.Empty)));
            _newGameInitialized = saved is not null;
            _tuning = tuning;
            _viewLight = new(tuning.SiteLighting);
            Music = new DaggerfallMusic(engine, music,
                DaggerfallConcreteGuildCatalog.MagesFactionId, DaggerfallConcreteGuildCatalog.FightersTrainerFactionId);
            // A 3D viewmodel without its art draws the classic sprites; say why once rather than silently.
            if (tuning.Viewmodel.Style != DaggerfallViewmodelStyle.Classic && composition.HeldArt is null)
                engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                    "daggerfall.viewmodel", "art.missing",
                    $"viewmodel.style is {tuning.Viewmodel.Style} but {DaggerfallHeldArt.ContainerName} is not installed, so the classic weapon sprites are drawn.",
                    string.Empty));
            _random = new DaggerfallGameRandom(engine.Random, saved?.GameSeed ?? composition.GameSeed);
            _worldSocialSeed = saved?.WorldSocialSeed ?? tuning.Social.WorldSocialSeed;
            _definitions = definitions;
            _buildingGreeting = new DaggerfallBuildingGreeting(definitions, _random);
            DungeonText = new DaggerfallDungeonText(new DaggerfallTextResolver(definitions.Text));
            _encounters = new DaggerfallEncounterRuntime(definitions, _random);
            Cinematics = composition.Data is null ? null : new DaggerfallCinematicPresentation(engine, composition.Data, definitions.Cinematics);
            if (Cinematics is not null) partiallyConstructed.Add(Cinematics);
            _openingCinematics = new DaggerfallOpeningCinematics(Cinematics, composition.VideosEnabled);
            // Owners are built in dependency order, each from the owners it reads; the named state is
            // constructed once every service it names exists, so nothing reads a service before it is built.
            bool materializeActiveSite = saved?.ExteriorLocationResidency?.Loaded != false;
            DaggerfallActorSaves? actorSaves = saved?.ToActorSaves(inputs.ProfileKey);
            DaggerfallActorAssembly assembled = DaggerfallActorFactory.Create(_random, definitions, inputs, actorSaves,
                materializeActiveSite, composition.StartPose);
            ActorsState actors = _lookedActors = assembled.Actors;
            partiallyConstructed.Add(actors);
            DaggerfallCharacterState character = assembled.Character;
            DaggerfallVariableStore variables = new(definitions.QuestSources.Tables.Globals.Lookup);
            if (saved?.Variables is { } restoredVariables)
                variables.Restore(restoredVariables.Entries.Select(entry => (entry.Require(), entry.Value)));
            DaggerfallSocialState social = new(definitions.Factions, new DaggerfallRegionLiege(definitions.Factions, definitions.BoardSeats));
            if (saved?.Social is { } restoredSocial) social.Restore(restoredSocial);
            social.BindActorFactions(id => actors.TryGet(id, out ActorState? actor)
                && actor.Actor.TryGet<FactionComponent>(out FactionComponent? fc) ? fc : null);
            social.BindActorDisposition(id => assembled.ActorLedger.TryGet(id, out ActorLedgerEntry? entry)
                && entry?.Social is { } s ? s.DispositionDelta : 0);
            DaggerfallQuestInstances quests = new(definitions, _random, composition.QuestAdmission, composition.DisabledQuestSelection);
            DaggerfallQuestTrainingState questTraining = new(saved?.QuestTraining);
            DaggerfallItemInstances itemInstances = assembled.ItemInstances;
            DaggerfallQuestItemExits questItemExits = new(itemInstances, quests);
            DaggerfallNpcRegistry npcs = assembled.Npcs;
            social.SetBiographyReactionModifier(character.Background?.Modifiers.Reaction ?? 0);
            Dictionary<long, DaggerfallActorDefinition> authored = assembled.Definitions;
            DaggerfallActorDefinition playerDefinition = assembled.PlayerDefinition;
            EntityId playerEntity = actors.Player.Actor.Entity;
            StatsComponent playerStats = actors.Player.Stats;
            ProgressionState progression = actors.Player.Progression;
            MechanicsInventoryCoordinator inventory = assembled.Inventory;
            MechanicsEquipmentCoordinator equipmentCoordinator = assembled.Equipment;
            Presentation = new PresentationState("Ready", DaggerfallOutcomePresentation.MessageLifetimeSeconds,
                DaggerfallOutcomePresentation.MaximumMessages, DaggerfallOutcomePresentation.SubsequentMessageLifetimeSeconds);
            _deathScreen = new DaggerfallDeathScreen(Presentation, ReportPlayerDefeatOutcome, tuning.DeathScreen);
            _bundleChoice = new DaggerfallBundleChoice(Presentation);
            _quit = new DaggerfallQuit(Presentation);                                                // UiProjection
            _autosave = new DaggerfallAutosave(tuning.Autosave, () => Options!.Autosave, () => (CaptureSave(), DescribeSave()),
                BadMomentsToSave(), Presentation.SetOutcome);
            _modeLine = new DaggerfallModeLine(Presentation);
            _time = new DaggerfallWorldTime(
                saved?.Calendar is { } restored
                    ? new DaggerfallCalendar(restored.Year, restored.Month, restored.Day, restored.Hour, restored.Minute, restored.Second)
                    : DaggerfallCalendar.Start with { Hour = definitions.NewGame.StartHour },
                saved?.Calendar?.RemainderSeconds ?? 0d,
                tuning.Time.GameSecondsPerRealSecond,
                saved?.PlaySeconds ?? 0d);
            DaggerfallWeatherState weather = new(_random, tuning.Weather, _time.Calendar, saved?.Weather,
                engine.Weather, (worldX, worldZ) =>
                {
                    int px = Math.Clamp((int)Math.Floor(worldX / DaggerfallWorldGrid.HorizontalSize), 0, definitions.Grids.Climate.Width - 1);
                    int py = Math.Clamp((int)Math.Floor(worldZ / DaggerfallWorldGrid.HorizontalSize), 0, definitions.Grids.Climate.Height - 1);
                    int value = definitions.Grids.ClimateAtWorldPixel(px, py).Value;
                    return value is >= 223 and <= 232 ? value : 223;
                });
            // New games use the bundle site; current saves carry their explicit site state.
            _site = saved?.Site is { } restoredSite
                ? new World.DaggerfallSiteContext(
                    definitions.Locations,
                    ToSiteId(restoredSite.Active),
                    ToSiteId(restoredSite.ReturnAnchor),
                    restoredSite.ReturnPose?.Restore(),
                    restoredSite.Discovered.Select(id => id.Require()), restoredSite.Buildings, restoredSite.FailedBuildingPicks)
                : new World.DaggerfallSiteContext(definitions.Locations, inputs.Site, null, []);
            LocalWeather = new DaggerfallWeather(weather, (x, y) => definitions.Grids.ClimateAtWorldPixel(x, y).Value,
                () => _sites?.Exterior is { ExteriorResidencyInitialized: true } exterior ? exterior.CurrentExteriorCell() : null,
                () => _site.ActiveSite is { } site ? new(site.MapPixelX, site.MapPixelY) : null);
            DaggerfallTravelPolicy travelPolicy = new(_site, definitions.Grids, tuning.Transport);
            DaggerfallWorldProfileKey activeProfile = saved?.Site.ActiveProfile?.Require() ?? inputs.ProfileKey;
            if (DaggerfallWorldProfileIds.TryParse(activeProfile.LogicalId, out _, out var arrivedBuilding) && arrivedBuilding is { } building)
                _site.DiscoverBuilding(activeProfile.Site, building);
            _look = DaggerfallInput.Create(engine, tuning.PlayerControl, tuning.ControllerInput);
            partiallyConstructed.Add(_look);
            Options = new DaggerfallPlayerOptions(engine, composition.ArtReplacements is not null);
            partiallyConstructed.Add(Options);
            _input = new PlayerInputSystem(_look, DaggerfallInput.Movement);
            _locomotion = new DaggerfallLocomotionPolicy(tuning.Locomotion);
            // Location artifacts are admitted by the exterior's collision placement so an exterior map-pixel
            // transition can remove and re-admit one profile without replacing the whole session.
            _spatial = new SpatialMovementSystem(engine.Spatial, engine.Content, null, tuning.Spatial);
            _climbing = new DaggerfallClimbingPolicy(tuning.Climbing, new RustyWorlds.Moving.RayClimbHoldQuery(engine.Spatial, _spatial.Session));
            _soundCover = new DaggerfallSoundCover(_spatial, _tuning.Camera.EyeHeight);
            _dungeonVisibility = new DaggerfallDungeonVisibility(_spatial, tuning.Spatial.CollisionVoxelSize);
            _grounding = new DaggerfallActorGrounding(engine.Spatial, _spatial,
                tuning.EnemyBehavior.SpawnGroundProbeLift, tuning.EnemyBehavior.SpawnGroundProbeDistance,
                message => engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                    "daggerfall.actors", "placement.no-floor", message, string.Empty)));
            partiallyConstructed.Add(_spatial);
            _contact = new ActorContact(actors, _spatial, () => assembled.PlayerControl, DaggerfallContactBody.Envelope, id => SpellTargets.IsEligible(id), this);
            Dictionary<DaggerfallWorldProfileKey, DaggerfallDungeonActionGraph> dungeonActions = [];
            IReadOnlyList<(DaggerfallWorldProfileKey Key, DaggerfallSiteProfile Inputs)> actionProfiles =
                DaggerfallInteriors.ActionProfiles(inputs, profiles, saved?.DungeonActions.Select(snapshot => snapshot.ProfileId));
            foreach ((DaggerfallWorldProfileKey key, DaggerfallSiteProfile admitted) in actionProfiles)
            {
                DaggerfallDungeonActionGraphSnapshot? snapshot = saved?.DungeonActions
                    .SingleOrDefault(value => StringComparer.Ordinal.Equals(value.ProfileId, key.LogicalId));
                dungeonActions.Add(key, new DaggerfallDungeonActionGraph(
                    key.LogicalId,
                    admitted.DungeonActions,
                    variables.Write,
                    snapshot,
                    action => DungeonActions.Execute(action)));
            }
            // ResolveRestore admitted every saved discovery against a dungeon profile of the catalog.
            Dictionary<DaggerfallWorldProfileKey, DaggerfallDungeonDiscovery> dungeonDiscoveries = [];
            foreach (DaggerfallDungeonDiscoverySnapshot snapshot in saved?.DungeonDiscovery ?? [])
            {
                DaggerfallSiteProfile admitted = snapshot.Profile == inputs.ProfileKey ? inputs : profiles!.Require(snapshot.Profile);
                dungeonDiscoveries.Add(snapshot.Profile, new DaggerfallDungeonDiscovery(snapshot.Profile, admitted.DungeonMap!, snapshot));
            }
            if (inputs.DungeonMap is { } initialMap && !dungeonDiscoveries.ContainsKey(activeProfile))
                dungeonDiscoveries.Add(activeProfile, new DaggerfallDungeonDiscovery(activeProfile, initialMap));
            // The selected site's normalized RDB doors restore their Engine pose/collider projection
            // before activation can query them and before the first character step consumes them.
            DaggerfallSiteProjection projection = DaggerfallSiteProjection.Create(engine, actors.Entities, _random, tuning.Site, _time.Calendar,
                inputs, audioBundles?.Require(inputs), _spatial, ConfigureSiteAppearance, saved?.Doors, saved?.DungeonMotion,
                sessionPresentation: composition.StartSite.ClassicPresentation, definitions: _definitions);
            partiallyConstructed.Add(projection);
            DaggerfallDungeonActionTriggerRuntime actionTriggers = new(
                actors.Entities, engine.Spatial, _spatial, actionProfiles, activeProfile);
            partiallyConstructed.Add(actionTriggers);
            // Dynamic actors restore before the site projection, while authored placements are
            // already in ActorSprites.  Admit their mobile media here without replaying any item
            // creation or combat rolls.
            foreach (ActorState actor in actors.All.Where(actor => !inputs.ActorSprites.ContainsKey(actor.DurableId)
                || DaggerfallWabbajack.DefinitionOf(actor.Actor) is not null))
            {
                if (!authored.TryGetValue(actor.DurableId, out DaggerfallActorDefinition? definition) || definition.MobileId is not int mobileId) continue;
                if (!inputs.MobileSprites.TryGetValue(mobileId, out NormalizedActorSprite? sprite))
                    throw new InvalidOperationException($"Restored dynamic actor '{definition.Id.Value}' has no admitted mobile {mobileId} presentation.");
                projection.Appearance.RetireActor(actor.DurableId);
                projection.Appearance.AddActor(actor.DurableId, sprite.ForGender(actor.Actor.TryGet<DaggerfallActorGender>(out var gender) ? gender.Value : "unspecified"), mobileId);
            }
            _camera = new FirstPersonCameraSystem(engine.CameraView, assembled.PlayerControl, tuning.Camera);
            partiallyConstructed.Add(_camera);
            DaggerfallActorSight sight = new(authored, definitions, () => _sites.Projection.Inputs, (float)tuning.Camera.EyeHeight,
                _spatial.CurrentController.Shape.StandingHeight * .5F, id => _sight.PersonHeight(id), this,
                actor => authored.GetValueOrDefault(actor)?.Capabilities.Body);
            TargetingService targeting = new(engine.Perception, _spatial, actors,
                new DaggerfallTargetingPolicy(authored, tuning.MeleeTargeting, sight, npcs.IsGameplayActive));
            CombatResolution combatRules = new();
            _combatResolution = combatRules;
            _vitality = new DaggerfallVitalityConsequences(combatRules);
            // One catalog answers every effect family this ruleset compiles, so a saved effect names the
            // definition that has to interpret it rather than the family that happened to start it.
            DaggerfallEffects effects = null!;
            double initialEffectClock = saved?.EffectClockMinutes ?? (_time.AbsoluteGameSeconds / DaggerfallCalendar.SecondsPerMinute);
            effects = new(actors, composition.Effects ?? new DaggerfallEffectCatalog(
            [
                .. DaggerfallAlterationEffects.Definitions(effect => effects.Cancel(effect.Instance),
                    (effect, strength) => effects.Strengthen(effect.Instance, strength)),
                .. DaggerfallThaumaturgyEffects.Definitions(),
                DaggerfallParalysisEffects.Definition(ReactToSpellAttack),
                .. DaggerfallCureEffects.Definitions(
                    target => DaggerfallDiseasePolicy.CureAllDiseases(effects, target),
                    actor => _poisoning!.Runtime.Cure(actor), target => DaggerfallParalysisEffects.Cure(effects, target)),
                .. DaggerfallMysticismEffects.Definitions(id => id == actors.Player.DurableId ? actors.Player.Progression.Level : authored[id].Level ?? 1,
                    request => DispelChoice.Request(request),
                    (effect, daedra) => DispelChoice.BanishNearby(effect, daedra, assembled.PlayerControl.Position!.Value,
                        (center, radius) => SpellTargets.Area(DaggerfallActorIdentity.PlayerEntityId, center.ToVector(), true, radius, exclusive: true),
                        id => actors.TryGet(id, out var actor) && !actor.IsDefeated && DefinitionsByActor.TryGetValue(id, out var definition) ? definition : null, BanishActor),
                    ReactToSpellAttack, request => TeleportChoice.Request(request)),
                .. DaggerfallItemSoulEffects.Definitions(request => CreateItemChoice.Request(request),
                    id => authored.TryGetValue(id, out var actorDefinition) && actorDefinition.Kind == DaggerfallActorKinds.Monster ? actorDefinition.MobileId : null,
                    mobile => ItemSouls.Gems.Capture(mobile), _random, (target, message, dies) => _facts.Append(new SoulTrapResolvedFact(target, message, dies))),
                .. DaggerfallSocialMagicEffects.Definitions(
                    (effect, group) => DaggerfallSocialMagicEffects.Pacify(effect, group, id => actors.TryGet(id, out var actor) && !actor.IsDefeated && DefinitionsByActor.TryGetValue(id, out var definition) ? definition : null, target => _enemyBehavior!.Pacify(target)),
                    (effect, state) => IdentifyChoice.Request(effect, state)),
                DaggerfallIllusionEffects.MorphSelf(() => _lycanthropy!.Morph()),
                DaggerfallIllusionEffects.NormalLight(),
                .. DaggerfallConcealmentEffects.Definitions(),
                .. DaggerfallDetectionEffects.Definitions(),
                .. DaggerfallDoorMagicEffects.Definitions(),
                .. DaggerfallFortifyEffects.Definitions(() => character.Career),
                DaggerfallMolagBalEffects.Definition(() => _time.Calendar, () => character.Career, (owner, item) => _artifacts!.MolagBalEquipped(owner, item)),
                .. DaggerfallHealingEffects.Definitions(() => effects, () => character.Career, _vitality),
                .. DaggerfallAttributeDrainEffects.Definitions(() => character.Career, ReactToSpellAttack),
                .. DaggerfallAttributeDrainEffects.TransferDefinitions(() => character.Career, ReactToSpellAttack,
                    id => id == actors.Player.DurableId ? actors.Player.Actor : actors.TryGet(id, out var actor) ? actor.Actor : null,
                    () => effects),
                .. DaggerfallRestorationEffects.Definitions(_random,
                    id => id == actors.Player.DurableId ? actors.Player.Progression.Level : authored[id].Level ?? 1, _vitality),
                .. DaggerfallContinuousDestructionEffects.Definitions(_random, _vitality, AppendEffectDamage, AppendSpellTrackLoss,
                    id => authored.TryGetValue(id, out var definition) && _senses!.IsHostile(id, definition), ReactToSpellAttack),
                .. DaggerfallTransferEffects.Definitions(_vitality, AppendSpellTransfer,
                    id => authored.TryGetValue(id, out var definition) && _senses!.IsHostile(id, definition), ReactToSpellAttack),
                .. DaggerfallDestructionEffects.Definitions(_vitality, AppendEffectDamage, AppendSpellTrackLoss,
                    id => authored.TryGetValue(id, out var definition) && _senses!.IsHostile(id, definition),
                    ReactToSpellAttack),
                DaggerfallRacialOverrides.Definition(character, tuning.Lycanthropy, tuning.Vampirism),
                .. DaggerfallTransformationInfectionPolicy.Definitions(effect => Infections!.Advance(effect)),
                .. DaggerfallDiseasePolicy.Definitions(
                    _random,
                    () => effects.CurrentDayNumber ?? _time.Calendar.DayNumber,
                    () => character.Career,
                    combatRules,
                    AppendEffectDamage, (effect,track,amount)=>_vitality.AdjustConditionTrack(effect.SourceActor,effect.Target,track,amount), target => _diseases!.SymptomsActed(target)),
                .. DaggerfallPoisonEffects.Definitions(() => effects, _random, _vitality, () => character.Career, target => _diseases!.SymptomsActed(target)),
                DaggerfallTempleBlessingEffects.Definition(social, () => character.Career, actors.Player.DurableId),
            ]), initialEffectClock);
            DaggerfallRacialOverrides racialOverrides = new(effects, character, definitions, previous => _vampirism!.Ended(previous));
            character.UseRaceOverride(racialOverrides.ApplyToBirthRace);
            effects.RestoreClock(initialEffectClock, saved?.MagicRounds ?? 0, saved?.NextEffectNumber ?? 0);
            Infections = new(effects, () => _time.Calendar.DayNumber, Cinematics, composition.VideosEnabled,
                message => Presentation.SetOutcome(message), saved?.Infections);
            partiallyConstructed.Add(Infections);
            Infections.BindConsumer(this);
            _diseases = new DaggerfallDiseases(effects, actors, _random, _time, character, combatRules, Presentation, definitions);
            partiallyConstructed.Add(effects);
            if (composition.Effects is null)
                foreach (var recipe in definitions.Magic.PotionRecipes.Values) recipe.ValidateEffects(effects.Catalog);
            _rewards = new DaggerfallRewardReactions(
                progression,
                playerStats,
                playerEntity,
                () => character.Career,
                _random,
                authored,
                tuning.Progression);
            DaggerfallSkillUseReactions skillUses = new(progression, playerStats, definitions, () => character.Career);
            DaggerfallGuildMembershipPolicy guildMembership = new(social,
                skillUses.PermanentSkillValue, DaggerfallConcreteGuildCatalog.AllMembershipPolicies);
            DaggerfallConcreteGuildMembershipRuntime concreteGuildMembership = new(guildMembership);
            DaggerfallQuestDiseases questDiseases = new(definitions, _diseases, effects, actors.Player.DurableId);
            DaggerfallQuestEnvironment questEnvironment = new(definitions, _time, questDiseases, Music.Director, Music.Bundle, composition.VideosEnabled,
                Cinematics, () => _sites.Projection.Inputs.Audio, () => LocalWeather.Current, () => LocalWeather.Climate,
                (clip, quest, line, count) => _appearance.PlayQuestSound(clip, quest, line, count));
            quests.BindEnvironmentActions(questEnvironment.Condition, questEnvironment.Media);
            quests.BindOfferCapabilities(questEnvironment.OfferCapability);
            quests.BindDiseaseActions(questDiseases.Apply);
            quests.BindLycanthropyCure(() => _lycanthropy!.Cure(fromQuest: true));
            quests.BindVampirismCure(() => _vampirism!.Cure(fromQuest: true));
            quests.BindRuntime(new DaggerfallQuestRuntime(progression, playerStats, definitions,
                questTraining, tuning.Locomotion, _random, () => _time.Calendar,
                // Training spends its own source fatigue cost, so its minutes charge no idle loss.
                seconds => AdvanceQuestTime(seconds, idleFatigue: false)));
            quests.BindTravelMinutes(site => MapPosition.QuestLegMinutes(site));
            character.BindCareerCommitted(skillUses.RebaseForCareerSelection);
            DaggerfallLevelUpState levelUps = new(progression, skillUses, playerStats,
                definitions, () => character.Career, _random, _rewards);
            // A rest slice passes through the elapsed interval's list; skills raise once, when the whole rest ends.
            _rest = new DaggerfallRest(_time, tuning.Rest, skillUses, levelUps,
                seconds => AdvanceElapsedTime(seconds, deferSkillAdvancement: true, resting: true));
            _equipmentMoves = new DaggerfallEquipmentMoves(inventory, equipmentCoordinator, definitions,
                () => character.Career.ForbiddenEquipment, itemInstances, () => racialOverrides.Current?.State.BeastForm == true);
            _itemCondition = new DaggerfallItemConditionService(definitions, itemInstances, _equipmentMoves);
            _itemEnchanting = new DaggerfallItemEnchanting(definitions, itemInstances, _equipmentMoves, _itemCondition, inventory, () => ItemSouls.Gems);
            _itemCondition.Broken += item => ItemSouls.ReleaseBoundSoul(item);
            string? EffectiveTeamOverride(long actorId) =>
                QuestFoes.TeamOverride(actorId)
                ?? (actors.TryGet(actorId, out ActorState? teamActor)
                    && teamActor.Actor.TryGet<FactionComponent>(out FactionComponent? faction)
                    ? faction.TeamOverride
                    : null);
            string? EffectiveActorTeam(long actorId) =>
                EffectiveTeamOverride(actorId)
                ?? (actors.TryGet(actorId, out ActorState? teamActor)
                    && teamActor.Actor.TryGet<FactionComponent>(out FactionComponent? faction)
                    ? faction.EffectiveTeam
                    : null)
                ?? QuestFoes.Team(actorId);
            DaggerfallWorldsActors worldsActors = new(definitions.CreatureFactions);
            partiallyConstructed.Add(worldsActors);
            bool IsPlayerAllied(long actorId) => EffectiveActorTeam(actorId) == "player-ally";
            _placement = new DaggerfallActorPlacement(actors, assembled.PlayerControl, npcs.IsGameplayActive, authored, EffectiveTeamOverride,
                id => _enemyBehavior!.IsPacified(id), id => quests.AllowsFoeInfighting(id), id => quests.IsFoeRestrained(id),
                id => quests.FoeRelationsFor(id)?.Infighting == true, () => quests.HasInfightingFoes, _spatial, engine.Perception, _random,
                () => _exterior.CharacterEnvironment(assembled.PlayerControl.Motion), _tuning.EnemyBehavior.DetectionDistance,
                (float)_tuning.Camera.FieldOfViewYDegrees, sight, definitions.CreatureFactions,
                isUnderLairTruce: id => _enemyBehavior!.IsUnderLairTruce(id, assembled.PlayerControl.Position, _time.Calendar.MinuteNumber),
                liftLairTruce: id => _enemyBehavior!.LiftLairTruce(id),
                joinsFactionInfighting: id => _enemyBehavior!.JoinsFactionInfighting(id),
                hasFactionInfightingPotential: () =>
                {
                    if (_enemyBehavior!.HasFactionInfightingActors())
                        return true;
                    return _site.Region is int r
                        && WorldConditions is not null
                        && DaggerfallCreatureFactionPolicy.HasClashDrivingCondition(
                            WorldConditions.ActiveForRegion(r, checked((int)_time.Calendar.DayNumber)));
                },
                boardConditionDrivesClash: (teamA, teamB) =>
                    _site.Region is int r
                    && WorldConditions is not null
                    && DaggerfallCreatureFactionPolicy.IsConditionDrivingClash(
                        definitions.CreatureFactions,
                        WorldConditions.ActiveForRegion(r, checked((int)_time.Calendar.DayNumber)),
                        teamA,
                        teamB),
                isProvoked: id => _enemyBehavior!.IsProvoked(id, _time.Calendar.MinuteNumber),
                isForcedHostile: id => _enemyBehavior!.IsForcedHostile(id),
                bodies: id => BodyCapsule(definitions.Actors.GetValueOrDefault(new DaggerfallActorId(id))),
                worldsActors: worldsActors);  // Actors: a body places where its capsule fits
            _senses = new DaggerfallEnemySenses(actors, assembled.PlayerControl, definitions, authored, EffectiveTeamOverride,
                id => _enemyBehavior!.IsPacified(id), () => _enemyBehavior!.LastPerception, effects, _locomotion,
                () => State!.WeaponDrawn, () => _combat!.PlayerHoldsBow(), () => _time.Calendar.MinuteNumber, _random,
                () => _activeProfileKey, _encounters, (from, to, metres) => IndoorNavigation.SoundReaches(from, to, metres),
                worldsActors: worldsActors,
                ambientLight: () =>
                {
                    if (effects.Active.Any(effect => effect.Definition.Key == DaggerfallIllusionEffects.LightKey)) return 1f;
                    if (_activeProfileKey.Kind is DaggerfallWorldProfileKind.Dungeon or DaggerfallWorldProfileKind.Interior) return 0.75f;
                    return Math.Clamp((float)_tuning.Weather.Daylight(_time.Calendar, LocalWeather?.Current ?? DaggerfallWeatherKind.Sunny), 0.15f, 1f);
                },
                weather: () => LocalWeather?.Current ?? DaggerfallWeatherKind.Sunny);
            WorldEncounters = new DaggerfallWorldEncounters(_encounters, _placement, definitions, assembled.PlayerControl,
                () => actors.Player.Progression.Level, () => State!.Swimming.IsSwimming, () => State!.Transport.OnShip, () => _activeProfileKey,
                () => _site.TryFind(_activeProfileKey.Site, out DaggerfallSiteRecord site) ? site : null,
                () => { DaggerfallExteriorCellId cell = _exterior.CurrentExteriorCell(); return (cell.X, cell.Y); },
                () => _exterior.LocationAtPlayer() is not null, () => _latestUpdateGeneration, (definition, pose, level) => SpawnActor(definition, pose, level),
                id => actors.TryGet(id, out var actor) && actor is not null ? actor.Pose : null, id => _enemyBehavior!.Provoke(id, _time.Calendar.MinuteNumber),
                findBandLeader: (bandId, gen) =>
                {
                    foreach (ActorState candidate in actors.All)
                        if (candidate.Actor.TryGet<DaggerfallEncounterBandMember>(out var member) && member.BandId == bandId && member.Generation == gen)
                            return candidate.Pose;
                    return null;
                },
                tagBandMember: (actorId, bandId, gen, condTokenId) =>
                {
                    if (actors.TryGet(actorId, out ActorState? spawned))
                    {
                        spawned.Actor.Add(new DaggerfallEncounterBandMember(bandId, gen, condTokenId));
                        DaggerfallEnemyPerceptionMemory mem = spawned.Actor.Get<DaggerfallEnemyPerceptionMemory>();
                        mem.LairTruce = false;
                        mem.FactionInfighting = true;
                    }
                });
            _nearbySpawn = new DaggerfallNearbySpawn(definitions.Actors, mobile => _sites.Projection.Inputs.MobileSprites.ContainsKey(mobile), _placement,
                assembled.PlayerControl, (actor, pose) => SpawnActor(actor, pose),
                id => { _enemyBehavior!.MakeHostile(id); _enemyBehavior.Provoke(id, _time.Calendar.MinuteNumber); }, line => Presentation.SetOutcome(line));
            CreatureClashes = new DaggerfallCreatureFactionClashes(
                definitions,
                _placement,
                mobile => _sites.Projection.Inputs.MobileSprites.ContainsKey(mobile),
                (actor, pose, lairTruce, factionInfighting) => SpawnActor(actor, pose, lairTruce: lairTruce, factionInfighting: factionInfighting));
            SpellTargets = new DaggerfallSpellTargets(definitions, actors, character, effects, _spatial, npcs.IsGameplayActive,
                id => DefinitionsByActor.TryGetValue(id, out var definition) ? definition : null, _placement.CurrentPositions,
                request => _engine.Perception.QueryVisibility(request));
            _heldEnchantments = new DaggerfallHeldEnchantments(equipmentCoordinator, itemInstances, definitions.Magic,
                playerStats, actors.Entities, playerEntity, () => _time.Calendar,
                () => assembled.PlayerControl.Position, () => DaggerfallActorRoster.NearbyCreatures(actors, authored, npcs.IsGameplayActive), InSunlight, _itemCondition, InHolyPlace,
                amount => AppendEffectDamage(new(_vitality.ResolveHeldEnchantmentDamage(actors.Player.Actor, amount))), social, () => DaggerfallHeldEnchantments.DrainNearby(assembled.PlayerControl.Position, _tuning.StrikeEnchantments.VampiricRange,
                    (center, radius) => SpellTargets.Area(actors.Player.DurableId, center.ToVector(), excludeCaster: true, radius: radius),
                    id => actors.TryGet(id, out var actor) && !actor.IsDefeated && DefinitionsByActor.TryGetValue(id, out var definition) ? definition : null, EffectiveActorTeam,
                    id => AppendSpellTransfer(_vitality.ResolveSpellTransfer(actors.Player.Actor, actors.Get(id).Actor, 1, fatigue: false, permitsFatigueLoss: true))));
            effects.UseHeldDefense(actors.Player.DurableId, _heldEnchantments);
            _passives = new DaggerfallCareerPassives(character, definitions, authored, actors.Player.DurableId);
            effects.UseCareerDefense(CareerMagicDefense);
            partiallyConstructed.Add(_heldEnchantments);
            _equipmentMoves.Changed += _ =>
            {
                _heldEnchantments.Refresh();
                _itemCastTriggers?.Refresh();
                DaggerfallMolagBalEffects.Reconcile(effects, _artifacts!.MolagBalEquipped);
            };
            DaggerfallActorInventories actorInventories = assembled.ActorInventories;
            Actor EffectActor(long id) => id == actors.Player.DurableId ? actors.Player.Actor : actors.Get(id).Actor;
            _artifacts = new DaggerfallArtifactPowers(definitions, itemInstances, inventory, _itemCondition, effects, actors, _random,
                () => _time.Calendar, () => assembled.PlayerControl.Position, equipmentCoordinator, actorInventories,
                id => id == actors.Player.DurableId ? actors.Player.Actor : actors.TryGet(id, out var actor) ? actor.Actor : null,
                id => DefinitionsByActor.TryGetValue(id, out var definition) ? definition : null,
                (origin, radius, eligible) => _placement.QueryEnemies(DaggerfallActorIdentity.PlayerEntityId, origin, Vector3.UnitZ, radius, -1d, eligible),
                mobile => _sites.Projection.Inputs.MobileSprites.ContainsKey(mobile),
                (operation, scope, summoned, origin, minimum, maximum) => _placement.TrySpawnPose(operation, scope, summoned, origin, minimum, maximum, out var pose) ? pose : null,
                (definition, pose, allied) => _roster!.Spawn(definition, pose, playerAllied: allied),
                id => quests.ProtectsActor(id), (id, mobile) => _roster!.Transform(id, mobile));
            DaggerfallContactInputs contactInputs = new(definitions, () => character, _random,
                id => id == actors.Player.DurableId ? equipmentCoordinator.Read() : actorInventories.EquipmentFor(id).Read(),
                id => id == actors.Player.DurableId ? actors.Player.Stats : actors.TryGet(id, out ActorState actor) ? actor.Stats : null,
                () => _heldEnchantments.ArmorValueModifier)
            {
                PlayerAvoidHit = () => character.Background?.Modifiers.AvoidHit ?? 0,
                PlayerCurse = () => racialOverrides.Current,
                CanDeflect = id => id == actors.Player.DurableId
                    || !actors.TryGet(id, out ActorState target)
                    || !target.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm)
                    || harm.CanDeflectAttacks,
            };
            _guard = new DaggerfallContactGuard(contactInputs, _tuning.Contact);
            if (saved is not null) _guard.Restore(saved.Guard);
            _condition = new DaggerfallPlayerCondition(_vitality, _tuning.Attacks.Stamina, _tuning.Rest, _random, DaggerfallRandomKey.Seed);
            _condition.Stamina.Refresh(actors.Player.Stats);
            _touch = new DaggerfallContactTouch(new(_contact, _spatial, () => _sites?.Exterior.CharacterEnvironment(assembled.PlayerControl.Motion)), _tuning.Contact);
            DaggerfallWalkDoors walkDoors = new(() => _sites.Projection.Doors);
            ShutDoors shut = new(walkDoors);
            DaggerfallOpenDoorLeaves openLeaves = new(() => _sites.Projection.Doors);
            WildNavigation = new DaggerfallWildNavigation(engine.Spatial, _spatial, tuning.WildNavigation, shut);
            IndoorNavigation = new DaggerfallIndoorNavigation(engine.Spatial, _spatial, tuning.IndoorNavigation, shut, openLeaves, () => walkDoors.ShutCount);
            ActorMotor motor = new(engine.Spatial, _spatial.Session, _spatial.CurrentController,
                actor => _exterior.CharacterEnvironment(actor.Actor.Store.Get(actor.Actor.Entity, EngineComponentTypes.CharacterMotion)),
                actor => BodyCapsule(authored.GetValueOrDefault(actor.DurableId)));                    // Actors: a small body walks in its own capsule
            _reactions = new ActorReactions(motor);
            // Those who have gone indoors still stand where they went in, but out of the world.
            ActorCrowd crowd = new(actors.Live, actor => WalkBody(authored.GetValueOrDefault(actor.DurableId)), actor => npcs.IsGameplayActive(actor.DurableId));
            Barriers worldBarriers = new(engine.Spatial, _spatial.Session, shut);
            WalkGround walkGround = new(worldBarriers);
            // One off its grid that didn't walk there, or after someone who is off it, makes for the nearest ground the grid covers
            // on its own side of every wall. It walks there: nobody is ever set down.
            Footing footing = new(walkGround, [WildNavigation.Grid, IndoorNavigation.Grid], new(Rings: 6, Level: 1F), within: 0F, againAfter: 0);
            IReadOnlyList<ulong> Grids(Walker walker, Vector3 toward) =>
                IndoorNavigation.Grids(WildNavigation.Grids(_sites.Projection.Inputs.Geometry.NavigationGridId), walker, toward, walkGround, footing);
            _walkTogether = new WalkCrowd(engine.Crowd, _spatial.Session, new CrowdWithPlayer(crowd, PlayerWalker), new(Narrows: .9F, Restless: .5F));
            Steps = new ActorSteps(new Wayfinder(walkGround, new WalkRules
            {
                Crowd = _walkTogether,                                                                // Actors: everyone on foot walks together
                KeepApart = new BodiesApart(crowd, new()),                                            // Actors: flyers keep their bodies apart
                Footing = footing,
                WayOut = new NearestOut(walkGround, [WildNavigation.Grid, IndoorNavigation.Grid], new(Rings: 6, Level: 1F)),
                // One nothing joins to its goal asks again after 8 steps, then 16, up to about a second.
                Backoff = new(First: 8, Most: 64),
            }), crowd, motor, Grids, WildNavigation.WalkerOffEveryGrid);
            Steps.StepsAside += (actor, goes, step) => actor.Activity.Rest(goes ? ActorActivityKind.Move : ActorActivityKind.Idle, _latestUpdateGeneration ?? 1UL, step);
            Traps = new DaggerfallTraps(_tuning.Hazards, actors, _reactions, () => assembled.PlayerControl.Position,
                () => _sites.Projection.Inputs.DungeonActions, point => _sites.Interiors.ActionTriggers.ContactActionsAt(point),
                () => actors.Player.Progression.Level, _combatResolution, _random, damage => AppendDamage(damage, DaggerfallDamageCause.Hazard, 0));
            _hazards = new DaggerfallHazards(_tuning.Hazards, actors, _reactions, () => assembled.PlayerControl.Position,
                point => _exterior.LocalToProfile(point), () => _sites.Projection.Inputs, _vitality, Presentation,
                damage => AppendDamage(damage, DaggerfallDamageCause.Hazard, 0), Traps.ForgetLanded, Traps.SpringOn);
            _monsterHits = new DaggerfallMonsterHits(_diseases, Infections, effects,
                (attacker, target) => Casting.TriggerMonsterParalysis(attacker, target), () => _activeProfileKey.Site.Region);
            StrikeAim = new DaggerfallStrikeAim(actors, () => assembled.PlayerControl.Position, () => _input.ResolveCurrentLook(assembled.PlayerControl).Forward,
                _tuning.Camera.EyeHeight, _contact, () => _sites?.Exterior.CharacterEnvironment(assembled.PlayerControl.Motion), _tuning.Attacks.AimRange,
                IsPlayerAllied,
                actor => actors.TryGet(actor, out ActorState target) && target.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm) && harm.IsLawProtectedCivilian,
                (attacker, target) => definitions.CreatureFactions.AreAllies(EffectiveActorTeam(attacker), EffectiveActorTeam(target)),
                actor => authored.GetValueOrDefault(actor)?.Capabilities.Body);                    // Combat: a body strikes from its front
            StrikeFeel = new DaggerfallStrikeFeel(_tuning.Attacks, _camera, assembled.PlayerControl, () => _engine.GameplayTime.Read().Rate,
                () => (_combat!.PlayerWeaponSkill(), _combat.PlayerWeaponTemplate()),
                actor => actors.TryGet(actor, out ActorState stood) ? stood.Pose.Position.ToVector() : null, () => _look.CameraMotion,
                () => (_locomotion.LastMoveStep, _locomotion.LastWalkSpeed, _locomotion.LastSprintSpeed));
            _notice = new DaggerfallStationedNotice(_tuning.Notice, (from, direction, most) =>
                _spatial.CastRay(from, direction, most, _exterior.CharacterEnvironment(assembled.PlayerControl.Motion)) is { Present: true } wall
                    ? wall.StartSolid ? 0F : (float)wall.Distance : most);                    // Actors: which way open floor runs, through Scene's collision
            _activities = new DaggerfallActorActivities(_tuning.Activity, actors, _random,
                id => _sites?.Appearances.Select(appearance => appearance.ClassicSprite(id)).FirstOrDefault(sprite => sprite is not null),
                id => authored.GetValueOrDefault(id)?.Capabilities.StrikeRhythm ?? DaggerfallStrikeRhythm.Person,   // Combat: each body plan strikes in its rhythm
                id => authored.GetValueOrDefault(id)?.Id.Value);
            _combat = new DaggerfallCombatRules(_random, actors, equipmentCoordinator, actorInventories.InventoryFor, itemInstances, definitions, authored, targeting, use => skillUses.Record(use),
                actorInventories.EquipmentFor, _itemCondition, combatRules,
                () => assembled.PlayerControl.Position, () => character, (target, coating) => _poisoning!.DeliverWeaponPoison(target, coating), () => _heldEnchantments.AttackChanceModifier, _artifacts.TransformWithWabbajack, effects.MagicDefenseFor,
                actorId => effects.ControlsFor(actorId).PhysicalAttacks, _artifacts.TransferMolagBal, (caster, target, item, damage) => _itemCastTriggers.Strike(caster, target, item, damage), _monsterHits.Deliver,
                npcs.IsGameplayActive, EffectiveActorTeam,
                new DaggerfallContactMitigation(contactInputs, _tuning.Contact, _guard),
                _tuning.Contact,
                _tuning.Attacks,
                targetUnaware: id => EnemyBehavior.Unaware(id),
                alertTarget: id => EnemyBehavior.Provoke(id, _time.Calendar.MinuteNumber),
                playerRush: () => _passives.SpecialsFor(actors.Player.DurableId).AdrenalineRush
                    ? new DaggerfallAdrenalineRush(_heldEnchantments.Talents.AdrenalineRush) : null,
                _contact, StrikeAim.StrikePose, () => _sites?.Exterior.CharacterEnvironment(assembled.PlayerControl.Motion),
                // Only the player's own controller reports a velocity; site actors step between poses.
                actor => actor == actors.Player.DurableId ? assembled.PlayerControl.Motion.ControlledVelocity : Vector3.Zero,
                new DaggerfallStrikes(_tuning.Attacks.Strike, actors, _reactions, _activities, () => assembled.PlayerControl.Position,
                    id => DefinitionsByActor.TryGetValue(id, out DaggerfallActorDefinition? struck) ? struck.Weight : null, id => EnemyBehavior.NavigationMode(id),
                    (id, generation) => _combat!.Execution.Interrupt(id, generation)),
                StrikeAim.PassesThrough, _activities) { PlayerCurse = () => racialOverrides.Current };
            _equipmentMoves.Changed += _combat.EquipmentChanged;
            GameplayServices<IProductFact> kit = new(actors, _combat.Targeting, _combat.Attacks, _combat.Execution, inventory, equipmentCoordinator);
            DaggerfallFlyerPerches perches = new(id => authored.TryGetValue(id, out DaggerfallActorDefinition? flyer) && flyer.Capabilities.Perches,
                tuning.Flight);
            _enemyBehavior = new DaggerfallEnemyBehaviorModule(
                engine.Perception,
                _spatial,
                Steps,
                actors,
                kit.Attacks,
                tuning.EnemyBehavior,
                contextProvider: _senses.PerceptionContext,
                recordSkillUse: use => skillUses.Record(use),
                motorContext: _senses.MotorContext, selectTarget: _placement.SelectTarget,
                isPlayerAllied: IsPlayerAllied,
                controlRestrictions: effects.ControlsFor, reactions: _reactions,
                movementPolicy: id => DaggerfallEnemyBehaviorModule.PolicyFor(
                    id,
                    authored,
                    definitions,
                    tuning.EnemyBehavior.Maneuvers,
                    effects.GrantsWaterWalking(id),
                    effects.GrantsLevitation(id),
                    perches.Perched(id)),
                canOpenDoors: id => DaggerfallEnemyBehaviorModule.CanOpenDoors(id, authored, definitions),
                openBlockedDoor: actor => _doors.TryOpenForEnemy(actor.Position), questRestrained: id => QuestFoes.Restrained(id), attackAtDistance: _combat.EnemyAttackAtDistance,
                gameMinute: () => _time.Calendar.MinuteNumber, sight: sight, perches: perches, occluders: () => _doors.ShutOccluders(),
                bodyRadius: id => BodyRadius(authored.GetValueOrDefault(id)),                      // Actors: each melee body's room in the circle
                drift: new DaggerfallSpectreDrift(Steps, tuning.SpectreDrift, id => authored.TryGetValue(id, out DaggerfallActorDefinition? drifter)
                    && drifter.Capabilities.Movement == ActorMovementMedium.Spectral && drifter.DefaultHarm == ActorHarmPolicyKind.Protected),
                noticing: new DaggerfallEnemyNoticing(worldBarriers),
                worldsActors: worldsActors,
                effectiveTeam: EffectiveActorTeam);
            HashSet<ulong> authoredEntityIds = DaggerfallActorFactory.AdmittedAuthoredEntityIds(inputs, playerDefinition.Loadout);
            if (restore is null)
            {
                ulong[] actorReservations = [DaggerfallActorIdentity.PlayerEntityId, .. inputs.Project.Actors.Values.Select(placement => checked((ulong)placement.EntityId))];
                _actorIdentities = DurableIdentityAllocator.Restore(new DurableIdentityState(
                [
                    new KindAllocatorState(DurableIdentityKind.Actor, DaggerfallActorRoster.DynamicFirstIdentity, actorReservations, []),
                    new KindAllocatorState(DurableIdentityKind.Item, DaggerfallUniqueItemAllocator.DefaultFirstEntityId, [.. authoredEntityIds], []),
                    new KindAllocatorState(DurableIdentityKind.Container, DaggerfallGroundContainers.FirstIdentity, [], []),
                ]));
            }
            else
            {
                // The ledger ResolveRestore rebuilt to validate the save is the session's live allocator.
                _actorIdentities = restore.Identities;
            }

            _uniqueItems = DaggerfallUniqueItemAllocator.Sharing(_actorIdentities, authoredEntityIds);
            npcs.Identities = _actorIdentities;
            // Poisons are active effects, so restoring them is the effect lifecycle's own restore; the
            // admission keeps only its draw ordinal.
            _poisoning = new DaggerfallPoisoning(effects, _random, actors, character, itemInstances, authored, definitions,
                combatRules, saved?.PoisonDraws ?? 0);
            DaggerfallPoisonRuntime poisons = _poisoning.Runtime;
            // The curses an infection becomes; a curse's cure passes an hour, through quest time when a quest cures it.
            DaggerfallTransformationHealing transformationHealing = new(_diseases, _poisoning, effects, actors, character);
            DaggerfallAfflictionQuests afflictionQuests = new(quests, definitions, actors, social, character);
            // Quests: the foes of a quest that names a curse for them curse the player rather than harm them.
            actors.Player.Actor.Get<CombatContributions>().Rules.Add(new DaggerfallQuestFoeCurses(quests, definitions, _diseases, _random,
                actors.Player.DurableId, () => _time.AbsoluteGameSeconds, tuning.QuestSpawning.FoeCurseChance));
            _lycanthropy = new DaggerfallLycanthropy(racialOverrides, _time, tuning.Lycanthropy,
                () => _heldEnchantments.HircinesRingEquipped, _equipmentMoves.UnequipHands, actors, _random, Presentation, afflictionQuests, transformationHealing,
                seconds => AdvanceElapsedTime(seconds), seconds => AdvanceQuestTime(seconds));
            _vampirism = new DaggerfallVampirism(racialOverrides, _time, tuning.Vampirism, definitions.Factions,
                _random, Presentation, afflictionQuests, transformationHealing,
                seconds => AdvanceElapsedTime(seconds), seconds => AdvanceQuestTime(seconds));
            DaggerfallEncumbrancePolicy encumbrance = new(inventory, playerStats,
                () => _heldEnchantments.CarryMultiplier);
            // A new game wears its loadout now; a restore refreshes once, after its equipment is restored.
            if (restore is null) _heldEnchantments.Refresh();
            DaggerfallCurrencyService currency = new(definitions, inventory, itemInstances, encumbrance, _uniqueItems, assembled.Containers, saved?.Currency);
            DaggerfallRegionalBankState bank = new(currency, inventory, itemInstances, saved?.Bank);
            DaggerfallLoanState loans = new(saved?.Loans);
            DaggerfallPropertyState property = new(tuning.Property, saved?.Property);
            DaggerfallPropertyStorage propertyStorage = new(assembled.Containers, _actorIdentities, property, playerEntity, questItemExits);
            if (saved?.Property is { } savedProperty) propertyStorage.Restore(savedProperty);
            DaggerfallCrimeState crime = new(saved?.Crime, () => racialOverrides.Current?.SuppressCrime == true);
            WorldConditions = new DaggerfallWorldConditions();
            CrackdownGuards = new DaggerfallCrackdownGuards(WorldConditions, () => checked((int)_time.Calendar.DayNumber), _tuning.Law);
            if (saved is not null)
                WorldConditions.Restore(saved.WorldConditions);
            else
                WorldConditions.SeedAuthored(definitions.NewGame.WorldConditions);
            WordSpread = new DaggerfallWordSpread(tuning.Social, WorldConditions, travelPolicy);
            if (saved is not null)
                WordSpread.Restore(saved.WordSpread);
            WorldConditions.BeforeMutation += () => WordSpread.CheckpointAll(_time.Calendar.MinuteNumber);
            WorldConditions.AfterMutation += () => WordSpread.ReconcileRegionalSuppressions(_time.Calendar.MinuteNumber, checked((int)_time.Calendar.DayNumber));
            social.GuildRankChanged += (factionId, newRank) =>
            {
                if (_site.ActiveSite is not { } origin) return;
                string? factionName = definitions.Factions.Factions.TryGetValue(factionId, out DaggerfallFactionDefinition? fDef)
                    ? fDef.Name
                    : null;
                string? rankTitle = newRank > 0
                    ? DaggerfallGuildRankTitles.Title(factionId, newRank, character.Identity.Gender == DaggerfallCharacterGender.Female)
                    : null;
                string? headline = newRank > 0 && !string.IsNullOrWhiteSpace(rankTitle)
                    ? $"{factionName ?? "Guild"} Promotion: {rankTitle}"
                    : null;
                string? body = newRank > 0 && !string.IsNullOrWhiteSpace(rankTitle)
                    ? $"Word from {origin.Name}: {character.Identity.Name} now holds the rank of {rankTitle} in {factionName ?? "the guild"}."
                    : null;
                WordSpread.RecordFactionStanding(factionId, delta: 0, guildRank: newRank, origin, _time.Calendar.MinuteNumber, headline, body);
            };
            social.FactionStandingChanged += (factionId, amount) =>
            {
                if (_site.ActiveSite is not { } origin) return;
                WordSpread.RecordFactionStanding(factionId, delta: amount, guildRank: null, origin, _time.Calendar.MinuteNumber);
            };
            LegalServices = new DaggerfallLegalServicePolicy(social, crime, assembled.ActorLedger, definitions,
                id => actors.TryGet(id, out ActorState? actor) && actor.Actor.TryGet<FactionComponent>(out FactionComponent? fc) ? fc : null,
                CurrentInteriorBuilding,
                building => _site.TryFind(_activeProfileKey.Site, out _)
                    ? _site.RequireBuildingSource(_activeProfileKey.Site, new(building.BlockX, building.BlockY, building.Building.Index)).Quality
                    : 10);
            Scrutiny = new DaggerfallScrutinyPolicy(
                social, crime, LegalServices, assembled.ActorLedger, WorldConditions, definitions,
                () => checked((int)_time.Calendar.DayNumber),
                id => actors.TryGet(id, out ActorState? actor) && actor.Actor.TryGet<FactionComponent>(out FactionComponent? fc) ? fc : null,
                CurrentInteriorBuilding,
                HasWatchOrRulerVouch,
                wordSpread: WordSpread,
                currentMinute: () => _time.Calendar.MinuteNumber,
                activeSite: () => _site.ActiveSite,
                hasUsableVouchFor: id => Introductions?.HasUsableVouch(id, _site.ActiveSite) == true,
                watchAgainstPlayer: site => OfficeAllegiance?.Watch(site) == DaggerfallOfficeStanding.Enemy);
            DaggerfallServiceTransactions services = new(npcs, social, inventory, itemInstances,
                currency, _uniqueItems, () => _time.Calendar, () => _site.ActiveSite is { } active
                    ? new DaggerfallNpcSite(active.Id.Region, active.Name, string.Empty, _sites.ActiveProfile.LogicalId)
                    : null, saved?.Services);
            services.BindServiceScrutinyPolicy(npc => Scrutiny.EvaluateServiceScrutiny(npc).Denial);
            DaggerfallConcreteGuildServiceRuntime concreteGuildServices = new(guildMembership, npcs, services.ProviderAvailable);
            DaggerfallTempleServiceRuntime templeServices = new(concreteGuildServices, services, npcs, social,
                effects, poisons, actors, _random, () => _time);
            DaggerfallKnightlyOrderClaimState knightlyClaims = new(saved?.KnightlyClaims);
            DaggerfallKnightlyOrderClaimRuntime knightlyClaimActions = new(concreteGuildServices, knightlyClaims, _random);
            DaggerfallSkillTrainingService skillTraining = new(services, npcs, social,
                progression, skillUses, questTraining, playerStats,
                tuning.Locomotion, () => _time.Calendar.ToAbsoluteSeconds(), seconds => { _ = AdvanceElapsedTime(seconds, idleFatigue: false); });
            DaggerfallRegionalPriceState regionalPrices = new(definitions.Factions, _random,
                _time.Calendar.DayNumber, saved?.RegionalPrices);
            regionalPrices.AdvanceToDay(_time.Calendar.DayNumber);
            DaggerfallConditionPrices conditionPrices = new(WorldConditions, () => checked((int)_time.Calendar.DayNumber), _tuning.ConditionPrices,
                definitions.BuildingNames.RegionName);
            DaggerfallTradeQuoteService tradeQuotes = new(definitions, new DaggerfallItemValuation(definitions), regionalPrices,
                regionalConditionFactors: conditionPrices.DescribeGoodsAdjustments);
            DaggerfallMerchantService merchants = new(definitions, _random, npcs, social, playerStats, character, progression,
                inventory, assembled.Containers, itemInstances, _uniqueItems, _actorIdentities, currency, services, concreteGuildServices, tradeQuotes,
                regionalPrices, _itemCondition, skillUses, crime, questItemExits, () => _time.Calendar,
                () => _dialogue?.CurrentNpc()?.Site,
                saved?.Merchants, () => Crimes.QueryWitnesses(),
                (op, kind, victim, raw) => Crimes.EvaluateWitnesses(op, kind, victim, raw).ReportingEvidence,
                conditionPrices.MagicService,
                conditionPrices.QuoteMagicService);
            DaggerfallTransportPolicy transport = new(tuning.Transport);
            DaggerfallWagonStorage wagon = new(assembled.Containers, definitions,
                playerEntity, _actorIdentities, tuning.Transport, questItemExits);
            DaggerfallSwimmingPolicy swimming = new(tuning.Swimming);
            State = new DaggerfallState(
                assembled,
                variables: variables,
                social: social,
                quests: quests,
                questTraining: questTraining,
                kit: kit,
                rules: _combat.Rules,
                effects: effects,
                racialOverrides: racialOverrides,
                skillUses: skillUses,
                levelUps: levelUps,
                heldEnchantments: _heldEnchantments,
                poisons: poisons,
                crime: crime,
                guildMembership: guildMembership,
                concreteGuildMembership: concreteGuildMembership,
                concreteGuildServices: concreteGuildServices,
                knightlyClaims: knightlyClaims,
                knightlyClaimActions: knightlyClaimActions,
                encumbrance: encumbrance,
                currency: currency,
                bank: bank,
                loans: loans,
                property: property,
                lodging: new DaggerfallLodgingState(saved?.Lodging),
                services: services,
                templeServices: templeServices,
                skillTraining: skillTraining,
                tavern: new DaggerfallTavernService(services, playerStats, () => _time.Calendar, saved?.LastTavernMealMinute),
                regionalPrices: regionalPrices,
                tradeQuotes: tradeQuotes,
                merchants: merchants,
                transport: transport,
                wagon: wagon,
                swimming: swimming,
                dungeonDiscoveries: dungeonDiscoveries,
                dungeonActions: dungeonActions,
                dialogueWorld: new DaggerfallDialogueWorldState(saved?.DialogueWorld));
            _restPlaces = new DaggerfallRestPlaces(State.Lodging, State.Property, State.GuildMembership);
            _movement = new DaggerfallPlayerMovement(_input, _spatial, _locomotion, _climbing, _levitation, State.Swimming, State.PlayerControl,
                State.Actors, State.Character, State.SkillUses, State.Effects, State.Transport, _random, _tuning.Locomotion, _tuning.Time.GameSecondsPerRealSecond,
                Presentation);
            // An enemy hit on the player is in flight while its strike has yet to reach its damage frame or Combat holds its impact.
            _actTiming = new DaggerfallPlayerActTiming(() => _activities.HoldsStrikeAt(DaggerfallActorIdentity.PlayerEntityId), InputRefusals);
            _creation = new DaggerfallCharacterCreation(State.Character, definitions, _random);
            _atlasTiles = composition.Data is { } atlasData && DaggerfallAtlas.Read(atlasData) is { } atlas ? new(atlas, atlasData, engine.Ui) : null;
            MapPosition = new DaggerfallMapPosition(travelPolicy, State.Transport, _site, _random,
                new DaggerfallExteriorWorldBounds(definitions.Terrain.Width, definitions.Terrain.Height),
                activeProfile: () => _activeProfileKey,
                exteriorCell: () => _exterior.CurrentExteriorCell());
            Expedition = new DaggerfallExpedition(travelPolicy, _site, tuning.Expedition, this, saved?.Expedition, definitions.Encounters,
                definitions.Mobiles, definitions.CreatureFactions);
            Banking = new DaggerfallBanking(State.Bank, State.Currency, State.Loans, State.Services, State.Social, definitions.Factions,
                State.Progression, definitions.BuildingNames.RegionName,
                inventorySuppressed: () => State.RacialOverrides.Current?.SuppressInventory == true,
                calendar: () => _time.Calendar,
                provider: () => _sites.BankProvider,
                hold: provider => _sites.BankProvider = provider);
            MerchantTrade = new DaggerfallMerchantTrade(State.Merchants, _site,
                currentNpc: revision => _dialogue?.CurrentNpc(revision),
                building: CurrentInteriorBuilding,
                activeProfile: () => _activeProfileKey,
                dialogueRevision: () => _activationPresentation.View.Dialogue?.Revision,
                actorLedger: State.ActorLedger);
            RoomRental = new DaggerfallRoomRental(State.Lodging, _site, State.GuildMembership, State.Actors.Player.Stats, State.Currency,
                calendar: () => _time.Calendar,
                activeProfile: () => _activeProfileKey,
                building: CurrentInteriorBuilding,
                isLegallyDenied: (region, building) => Scrutiny.IsRoomRentalDenied(region, building, _dialogue?.CurrentNpc()),
                tradeReaction: (region, building) =>
                {
                    if (_dialogue?.CurrentNpc() is { } keeper)
                        return State.Social.TradeReactionForNpc(keeper);
                    if (building.FactionId > 0 && definitions.Factions.Factions.ContainsKey(building.FactionId))
                        return Math.Clamp(State.Social.ReactionForFaction(building.FactionId).Value,
                            DaggerfallRegionalEconomyPolicy.MinimumReaction, DaggerfallRegionalEconomyPolicy.MaximumReaction);
                    if (DaggerfallPeopleSlots.ResolveRegionalPeopleFaction(definitions.Factions, region) is { } people)
                        return Math.Clamp(State.Social.ReactionForFaction(people.Id).Value,
                            DaggerfallRegionalEconomyPolicy.MinimumReaction, DaggerfallRegionalEconomyPolicy.MaximumReaction);
                    return 0;
                });
            Holdings = new DaggerfallPropertyHoldings(State.Property, propertyStorage, State.Bank, State.Currency, State.Transport,
                State.KnightlyClaimActions, _site, _random, State.PlayerControl,
                calendar: () => _time.Calendar,
                activeProfile: () => _activeProfileKey,
                profiles: () => _sites.Profiles,
                building: CurrentInteriorBuilding,
                questBuilding: State.Quests.ClaimsBuilding,
                atEntrance: (profile, building) => State.PlayerControl.Position is { } position
                    && (_sites.Projection.Portals.All.Any(value => value.Portal.DestinationLogicalProfile == profile.LogicalId
                            && Vector3.Distance(position.ToVector(), value.Portal.Position.ToVector()) <= value.Portal.Radius)
                        || _doors.All.Any(door => _doors.ExteriorBuildingOf(door.Id) == building
                            && Vector3.Distance(position.ToVector(), door.Pose.Translation) <= _tuning.LootInteraction.MaximumDistance)));
            ItemSouls = new DaggerfallItemSouls(new(State.Inventory, State.ItemInstances, definitions.Magic, _uniqueItems), definitions,
                State.ItemInstances, _heldEnchantments, State.Effects, _facts, Presentation,
                id => DefinitionsByActor.TryGetValue(id, out var actor) ? actor : null,
                owner => owner == DaggerfallItemOwner.Player ? State.PlayerControl.Position
                    : owner.Scope == "actor" && State.Actors.TryGet(owner.Id, out var holder) ? holder.Position : null,
                spawn =>
                {
                    if (!_sites.Projection.Inputs.MobileSprites.ContainsKey(spawn.Mobile)
                        || !_placement.TrySpawnPose(spawn.Operation, spawn.RandomScope, spawn.Definition.Id.Value, spawn.Origin, spawn.MinimumDistance,
                            spawn.MaximumDistance, out var pose)) return false;
                    _enemyBehavior.MakeHostile(_roster!.Spawn(spawn.Definition.Id.Value, pose, playerAllied: false));
                    return true;
                });
            _itemMaker = new DaggerfallItemMaker(definitions, State.Npcs, State.ConcreteGuildServices, State.Services,
                State.Inventory, State.ItemInstances, _itemEnchanting, ItemSouls.Gems, _uniqueItems, () => _time.Calendar,
                conditionPrices.MagicService, conditionPrices.QuoteMagicService);
            _potionMaker = new DaggerfallPotionMaking(definitions, State.Npcs, State.ConcreteGuildServices, State.Inventory,
                State.Containers, State.Wagon, State.ItemInstances, _random, () => _time.Calendar);
            SpellSales = new DaggerfallSpellSales(definitions, State.Npcs, State.ConcreteGuildServices, State.Services,
                State.Character, State.Inventory, State.Actors.Player.Stats,
                key => Casting.AvailableSpellCost(State.Actors.Player.DurableId, key), () => _time.Calendar,
                npc => State.Social.TradeReactionForNpc(npc), conditionPrices.MagicService,
                npc => State.Social.DescribeTradeReactionForNpc(npc), conditionPrices.QuoteMagicService);
            SpellMaker = new DaggerfallSpellMaker(definitions, State.Effects.Catalog, State.Npcs, State.ConcreteGuildServices,
                State.Services, State.Character, State.Inventory, State.Actors.Player.Stats, () => _time.Calendar,
                conditionPrices.MagicService, conditionPrices.QuoteMagicService);
            OfficeHolders = new DaggerfallOfficeHolders(definitions, _site, State.ActorLedger, State.Npcs);
            OfficeLedger = new DaggerfallOfficeLedger(
                definitions, OfficeHolders, State.ActorLedger, State.Npcs,
                () => _worldSocialSeed, new DaggerfallNames(definitions, _random).NpcName,
                () => _time.Calendar.MinuteNumber, _site);
            OfficeLedger.Restore(saved?.OfficeLedger);
            OfficeHolders.BindOverrideLookup(OfficeLedger.TryGetFactionOverride);
            OfficeHolders.BindExiledRegionalRulerLookup(OfficeLedger.ResolveExiledRegionalRuler);
            OfficeLedger.OfficeChanged += change => WordSpread.ObserveOfficeChanged(
                change,
                n => OfficeLedger.ResolveOfficeOriginSite(n, _site.ActiveSite),
                definitions.BuildingNames.RegionName);
            OfficeLedger.OfficeChanged += change => WorldConditions.ObserveOfficeChanged(
                change,
                definitions.BuildingNames.RegionName);
            OfficeLedger.OfficeOverrideCleared += WorldConditions.ObserveOfficeOverrideCleared;
            RealmArms = new DaggerfallRealmArms(State.Social.Liege, definitions.Heraldry);
            GuardPosts = new DaggerfallGuardPosts(definitions, State.Social.Liege, OfficeLedger, _tuning.Law.GuardTiers, RealmArms);
            CourierDispatches = new DaggerfallCourierDispatches(
                definitions, WordSpread, WorldConditions, State.Social, State.ActorLedger,
                amount => amount <= 0 || State.Currency.TrySpendCarried((ulong)amount),
                amount => { if (amount > 0) _ = State.Currency.ReceiveGold((ulong)amount); },
                () => _worldSocialSeed,
                new DaggerfallNames(definitions, _random).NpcName,
                () => OverlandParties,
                () => Expedition);
            if (saved is not null)
                CourierDispatches.Restore(saved.CourierDispatches);
            RationConvoys = new DaggerfallRationConvoys(definitions, State.ActorLedger, () => _worldSocialSeed,
                new DaggerfallNames(definitions, _random).NpcName, () => OverlandParties,
                seat => RealmArms.OfSeat(seat) is { } arms ? DaggerfallHeraldry.Hex(definitions.Heraldry.Colour(arms.Livery)) : null,
                () => _time.Calendar.ToAbsoluteSeconds() + _tuning.Politics.ConvoyMusterHours * 3600L);
            RationConvoys.Restore(saved?.RationConvoys);
            RationConvoys.BindLossNews(RecordConvoyLost);
            ConvoyGuard = new DaggerfallConvoyGuardJob(_tuning.Politics, () => _time.Calendar.DayNumber, PayConvoyGuard, ChangeSeatStanding);
            ConvoyGuard.Restore(saved?.ConvoyGuard);
            RationConvoys.BindGuard(ConvoyGuard, bandId => Expedition.Open && StringComparer.Ordinal.Equals(Expedition.RidingWith, bandId));
            NoticeBoard = new DaggerfallNoticeBoard(
                definitions, WorldConditions, OfficeHolders, OfficeLedger, State.Crime, State.Social,
                () => checked((int)_time.Calendar.DayNumber), CurrentTextContext, () => State.Character.Identity,
                wordSpread: WordSpread,
                courierDispatches: CourierDispatches,
                officeAllegiance: site => OfficeAllegiance?.All(site) ?? []);
            TownDressing = new DaggerfallTownDressing(WorldConditions, () => checked((int)_time.Calendar.DayNumber));
            // Decrees, bounties and office news can change between one game minute and the next: post them at once.
            WorldConditions.AfterMutation += ForgetTownShows;
            OfficeLedger.OfficeChanged += _ => ForgetTownShows();
            OfficeLedger.OfficeOverrideCleared += _ => ForgetTownShows();
            Introductions = new DaggerfallIntroductions(
                definitions, State.Social, OfficeHolders, State.Actors, State.Npcs, State.ActorLedger,
                State.SkillUses, _random, () => _site.ActiveSite, () => checked((int)_time.Calendar.DayNumber), InsideCastleZone,
                officeLedger: OfficeLedger,
                findSite: id => _site.TryFind(id, out DaggerfallSiteRecord record) ? record : null,
                worldConditions: WorldConditions);
            OfficeLedger.OfficeChanged += Introductions.ObserveOfficeChanged;
            State.Social.BindActorVouchBonus(Introductions.TrustedVouchReactionBonus);
            State.Quests.BindQuestorDisposition((actorId, delta) => Introductions.AdjustActorDisposition(actorId, delta));
            // A quest for a seat's faction moves the board a little, in the questor's region (or the player's).
            State.Quests.BindFactionQuestSettled((factionId, succeeded, questorId) => PoliticalBoard?.ObserveQuestSettled(factionId, succeeded,
                questorId is long questor && State.Npcs.TryGet(questor, out DaggerfallNpc? npc) ? npc.Site.Region : _site.Region));
            _questTexts = new DaggerfallQuestTextContext(definitions, _site, State.Npcs, State.ItemInstances,
                item => DaggerfallInventoryPresentation.DescribeCreatedItem(definitions, item), CurrentTextContext, CurrentInteriorBuilding, _random,
                faction => State.Social.GuildEligibility(faction) is { IsMember: true } membership
                    ? DaggerfallGuildRankTitles.Title(faction, membership.Rank, State.Character.Identity.Gender == DaggerfallCharacterGender.Female) : null,
                (place, building) => DialogueDirections.QuestPlace(place, building), OfficeHolders,
                play => PoliticalQuests?.Names(play) ?? throw new NotSupportedException("A political quest needs the political board."));
            State.Quests.BindTextContext(_questTexts.For);
            State.Quests.BindCalendar(() => _time.Calendar);
            DaggerfallNames questNames = new(definitions, _random);
            npcs.BindNames(npc => questNames.NpcName(npc.Appearance, npc.Site.Region, npc.FamilyId, _worldSocialSeed));
            var questPlaces = new DaggerfallQuestPlaceAllocator(definitions, _site, _random,
                (site, building) => State.Property.OwnsHouse(new(site, building.Source.Id, building.Id.BlockX, building.Id.BlockY)),
                region => region >= 0 && region < definitions.BuildingNames.RegionNames.Count ? definitions.BuildingNames.RegionNames[region] : null,
                questNames.Residence);
            State.Quests.BindPlaceAllocator(questPlaces);

            _corpseLoot = new DaggerfallCorpseLootModule(
                engine.Perception,
                _spatial,
                State.Containers,
                State.ItemInstances,
                playerEntity,
                State.Actors,
                authored,
                definitions,
                State.Encumbrance,
                _random,
                _uniqueItems,
                State.Progression,
                tuning.LootInteraction,
                State.Character,
                _actorIdentities,
                feet => sight.Eye(DaggerfallActorIdentity.PlayerEntityId, feet),
                actor => _sight.Corpse(actor),
                () => _time.Calendar.SecondNumber);
            _itemOwnership = new DaggerfallItemOwnership(State.Actors, State.InventoryStore, actor => _corpseLoot.Corpses[actor].Owner);
            _itemLifetime = new DaggerfallItemLifetime(State.Actors.Entities, State.InventoryStore, State.ItemInstances, _uniqueItems, _itemOwnership);
            _groundContainers = new DaggerfallGroundContainers(State.Containers, State.ItemInstances, new DaggerfallPack(playerEntity, State.Encumbrance), _actorIdentities, activeProfile, questItemExits);
            LooseItems = new DaggerfallLooseItems(engine.Dynamics, engine.Spatial, _tuning.LooseItems);
            Detectors = new DaggerfallDetectors(State.Effects, actors, State.Containers, _tuning.Detection.MaximumDistance,
                () => assembled.PlayerControl.Position, npcs.IsGameplayActive, id => DefinitionsByActor.TryGetValue(id, out var definition) ? definition : null,
                () => _groundContainers.All.Values.Select(ground => (ground.Id, ground.Owner, ground.Position))
                    .Concat(_corpseLoot.Corpses.Values.Where(value => value.IsRegistered && value.IsInteractable)
                        .Select(corpse => (checked((long)corpse.ContainerIdentity.Value), corpse.Owner, actors.Get(corpse.ActorId).Position))),
                (origin, positions, radius) => SpellTargets.Nearby(DaggerfallActorIdentity.PlayerEntityId, origin.ToVector(), positions, radius, true),
                id => DaggerfallActorDisplayName.For(id, State.Npcs, DefinitionsByActor, definitions.Mobiles, definitions.ActorCatalog));
            _doorSpells = new DaggerfallDoorSpells(State.Effects, State.ItemInstances, () => State.Progression.Level);
            State.ItemInstances.AttachContainment(_itemOwnership.ResidentOwner);
            _outcomes = new DaggerfallOutcomePresentation(Presentation, authored, definitions.Mobiles, definitions.Text, State.Npcs, definitions.ActorCatalog);
            _inventoryUi = new DaggerfallInventoryPresentation(_equipmentMoves, definitions, composition.StartSite.ClassicPresentation.InventoryIcons,
                State.Encumbrance, State.Currency);
            _inventoryUi.BindItemExits(questItemExits);
            State.Quests.BindResourceAllocator(new(definitions, _random, new DaggerfallItemFactory(definitions, _random), questNames,
                () => new(State.Progression.Level, State.Character.Identity.RaceId,
                    State.Character.Identity.Gender.ToString().ToLowerInvariant(), _site.ActiveSite?.Region
                        ?? throw new NotSupportedException("Quest resource generation requires the current region.")),
                State.Social.GuildEligibility, State.RegionalPrices.AdjustmentForRegion, _inventoryUi.DescribeCreatedItem));
            State.Quests.BindPersonAllocator(new(definitions, _random, questNames,
                instance => new(_site.ActiveSite ?? throw new NotSupportedException("Quest Person selection requires the current site."),
                    instance.QuestorId is long giver ? State.Npcs.Require(giver) : null,
                    PermanentPlayerClanFactionId: State.RacialOverrides.Current?.State.Vampire?.Clan, CurrentProfile: _sites.ActiveProfile,
                    Interior: _sites.Projection.Inputs.InteriorBuilding),
                State.Npcs.SetDisplayName, questPlaces, OfficeHolders, play => PoliticalQuests?.Official(play)));
            _inventoryUi.UseBank(State.Bank, () => Banking.ActiveRegion, () => State.Bank.DepositableGold(State.Wagon, TransportAccess()));
            _inventoryUi.UseLoans(State.Loans, () => _time.Calendar, () => State.Progression.Level);
            _inventoryUi.UseItemValuation(new DaggerfallItemValuation(definitions), State.ItemInstances, DaggerfallItemOwner.Player,
                entity => State.Actors.Entities.IdentityOf(new Rusty.Engine.Entities.EntityId(entity)).Value);
            _inventoryUi.UseItemCondition(_itemCondition);
            // A dropped item is let go above the floor under the player and tossed ahead, so it falls before the player and settles.
            _inventoryUi.UseGroundDrops(_groundContainers, () => State.PlayerControl.Position is WorldPoint at
                    ? WorldPoint.From(_grounding.RestingPosition(at).ToVector() + Vector3.UnitY * _tuning.LooseItems.DropHeight) : null,
                id => LooseItems.Drop(id, Toss()));
            _notebook = new DaggerfallBookNotebook(definitions, new DaggerfallTextResolver(definitions.Text));
            NoticeBounties = new DaggerfallNoticeBounties(WorldConditions, _notebook, State.Social, definitions, _tuning.Law,
                () => checked((int)_time.Calendar.DayNumber), gold => { if (gold > 0) _ = State.Currency.ReceiveGold((ulong)gold); });
            NoticeBounties.Restore(saved?.NoticeBounties);
            NoticeBoardPanel = new DaggerfallNoticeBoardPanel(
                NoticeBoard, CourierDispatches, _notebook, NoticeBounties, () => _site.ActiveSite, () => _time.Calendar.MinuteNumber, Presentation);
            quests.BindNotebook(_notebook.AddQuestNote);
            quests.BindItemCleanup(RemoveCarriedQuestItems);
            State.QuestItems = new(State.Quests, State.Containers, State.Equipment, State.ItemInstances,
                State.Currency.ReceiveGold, State.HeldEnchantments.Refresh, _actorIdentities, _uniqueItems, _itemOwnership.Entity, _equipmentMoves);
            State.Quests.BindItems(State.QuestItems);
            State.Quests.BindPlacementNpcs(State.Npcs);
            State.Quests.BindActorLossQuery(id => State.ActorLedger.TryGet(id, out ActorLedgerEntry? entry) && entry?.Location?.Kind == ActorLocationKind.Dead);
            State.Npcs.BindQuestPresence(State.Quests.IsNpcUnavailable);
            State.Quests.BindItemInteractions((amount, goldOnly) => goldOnly ? State.Currency.TrySpendGold(amount) : State.Currency.TrySpendCarried(amount),
                (instance, symbol, recipient, operation, queued) => _questItemPlacement.Give(instance, symbol, recipient, operation, queued));
            _equipmentMoves.Changed += change =>
            {
                if (change.Equipped is { } item)
                    State.Quests.UseItem(State.ItemInstances.RequireUnique(State.Inventory.GetDurableItemId(new(item.EntityId)).Value));
            };
            State.Quests.BindClickGold(amount => State.Currency.TrySpendGold(amount));
            State.Quests.BindSocial(State.Social, State.Crime, () => _site.Region);
            State.Quests.BindOfficeOfferEligibility(CanOfferOfficeQuest);
            State.Quests.BindOfficeActions(action =>
            {
                int day = checked((int)_time.Calendar.DayNumber);
                long minute = _time.Calendar.MinuteNumber;
                return action.Kind switch
                {
                    DaggerfallQuestOfficeActionKind.Depose => OfficeLedger.DeposeActorOrFactionOffice(
                        action.TargetActorId, action.TargetFactionId, DaggerfallOfficeChangeCause.Quest,
                        day, "was deposed by intrigue", _site.ActiveSite, minute).Count > 0,
                    DaggerfallQuestOfficeActionKind.DeclareRegency => OfficeLedger.DeclareRegencyForActorOrFaction(
                        action.TargetActorId, action.TargetFactionId, action.RegentActorId, action.RegentFactionId,
                        DaggerfallOfficeChangeCause.Quest, day, "holds interim regency by quest decree", minute, exileIncumbent: true) is not null,
                    DaggerfallQuestOfficeActionKind.Restore => ResolveQuestExileRestore(action, day, minute),
                    _ => false,
                };
            });
            State.Quests.BindGuildInvitationAdmission(factionId =>
                State.ConcreteGuildMembership.AdmitByInvitation(factionId, checked((int)_time.Calendar.DayNumber)));
            State.Quests.BindWorldRead(() => _sites.ReadQuestLocation());
            State.Quests.BindWorldActions((instance, operation) => _questWorldActions.Apply(instance, operation));
            State.Quests.BindFoeCommands((id, remove) => QuestFoes.Command(id, remove));
            State.Quests.BindFoeSpawning((operation, foe, send) => QuestFoes.Spawn(operation, foe, send));
            State.Quests.BindEnemyRelations(clear => QuestFoes.CommandAllEnemies(clear), id => actors.TryGet(id, out var actor) && !actor.IsDefeated);
            State.Quests.BindGuardSpawning((operation, immediate, elapsed, state) => _questGuards.Spawn(operation, immediate, elapsed, state));
            State.Quests.BindRewards((instance, symbol) => _questItemPlacement.OfferReward(instance, symbol), pile => _lootActions.PresentQuestReward(pile), tuning.QuestRewards);
            CarriedLight = new DaggerfallCarriedLight(definitions, State.ItemInstances, _itemCondition, State.Actors.Entities, tuning.CarriedLight,
                _itemLifetime.DestroyUnique, message => Presentation.SetOutcome(message));
            _inventoryUi.UseItemActions(new DaggerfallInventoryUseService(State.Inventory, definitions, State.ItemInstances, _uniqueItems, MapPosition.RevealFromMap, _itemCondition, _notebook,
                useDrug: template => _poisoning.UseDrug(template) == DaggerfallPoisonAdmission.Admitted,
                useOghma: () =>
                {
                    if (!State.LevelUps.BeginOghma()) return false;
                    RequestPanel(DaggerfallPanel.Character);
                    return true;
                }, useSanguineRose: _artifacts.UseSanguineRose, useSkullCorruption: _artifacts.UseSkullCorruption, useItemSpell: item => _itemCastTriggers.Use(item),
                useAzurasStar: item => ItemSouls.UseAzurasStar(State.Inventory.GetDurableItemId(new(item.EntityId)).Value), usePotion: key => Casting.UsePotion(actors.Player.DurableId, key), useQuestItem: State.Quests.UseItem,
                isAzurasStar: metadata => DaggerfallSoulGems.IsStar(metadata, definitions.Magic), castsOnUse: DaggerfallItemCastTriggers.CastsOnUse, carriedLight: CarriedLight));
            _inventoryUi.BookOpened += book => _ = WorldsUi?.OpenBook(book.BookId);
            _lootUi = new DaggerfallLootPresentation(_corpseLoot, _inventoryUi, _groundContainers,
                id => DaggerfallActorDisplayName.For(id, State.Npcs, DefinitionsByActor, definitions.Mobiles, definitions.ActorCatalog));
            _interactions = new DaggerfallOpenInteractions(
                () => _lootUi.Read(),
                () => _lootUi.Message,
                dungeonTextOpen: () => DungeonText.Projection is not null,
                dialogueOpen: () => _activationPresentation.View.Dialogue is not null,
                characterCreationOpen: () => State.Character.Pending is not null,
                levelUpOpen: () => State.LevelUps.Pending is not null,
                bankOpen: () => Banking.ActiveRegion is not null, dispelOpen: () => DispelChoice.Pending is not null, identifyOpen: () => IdentifyChoice.Open, teleportOpen: () => TeleportChoice.Pending is not null, createItemOpen: () => CreateItemChoice.Pending is not null, legalOpen: () => Law.ModalOpen,
                tutorialOpen: () => _tutorial.Shown, expeditionOpen: () => Expedition.Open, worldMapOpen: () => _travelPanel?.WorldMapOpen == true,
                noticeBoardOpen: () => NoticeBoardPanel.IsOpen,
                closeBank: () => Banking.Close(),
                worldsShellOpen: () => WorldsUi?.IsAnyOpen == true);
            itemInstances.StackChanged += State.Quests.ObserveStackChange;
            itemInstances.Transferred += questItemExits.Moved;
            // Only a held bundle lives as long as its item is worn and whole. A used or striking item's
            // cast, its readied spell and its missile outlive the item breaking or changing hands, as in
            // the donor; a destroyed item ends them, since no effect may name an item that no longer exists.
            itemInstances.SourceUnavailable += (item, change) =>
            {
                if (change != DaggerfallItemSourceChange.Removed) { effects.CancelHeldItem(item); return; }
                effects.CancelItemReferences(item); Casting?.CancelItemReferences(item);
                IdentifyChoice?.ItemRemoved(item);
            };
            Casting = new(definitions.Magic, effects, SpellTargets.CastActor, SpellTargets.MagicProfile, item => itemInstances.ContainsUnique(item)
                    && (itemInstances.RequireUnique(item).MaximumCondition == 0 || itemInstances.RequireUnique(item).CurrentCondition > 0),
                use => State.SkillUses.Record(use), result => { State.Quests.ObserveQuestCast(result); _facts.Append(new SpellCastFact(result.Outcome, result.Bundle?.Sequence, result.Bundle?.CasterId,
                    result.Bundle?.Spell.Key, result.Bundle?.Cost ?? 0, result.Bundle?.Results.ToArray() ?? [], result.Bundle?.Absorptions.ToArray() ?? [],
                    result.Bundle?.Spell.Name, result.Bundle?.Spell.Element ?? 0, result.Bundle?.ItemId)); },
                _random, actors.Player.DurableId, saved?.NextCastSequence ?? 1, State.Character.KnownSpells.Contains,
                id => id == actors.Player.DurableId ? actors.Player.Progression.Level : authored[id].Level ?? 1,
                (caster, item) => itemInstances.RequireUnique(item).Owner == (caster == actors.Player.DurableId ? DaggerfallItemOwner.Player : DaggerfallItemOwner.Actor(caster)),
                () => _latestUpdateGeneration, () => _latestSimulationStep, State.Character.IsGrantedSpell, combatRules);
            State.Quests.BindCasting(Casting, effects.Catalog);
            SpellRelease = new DaggerfallSpellRelease(Casting, SpellTargets, definitions, actors, State.Character, State.Inventory, Presentation,
                _tuning.Camera.EyeHeight, _placement.CurrentPositions, cast => _touch.Reach(cast), _contact,
                () => _exterior.CharacterEnvironment(State.PlayerControl.Motion), StrikeAim.PassesThrough,
                (sequence, element, point) => _appearance.PlaySpellImpact(sequence, element, point));
            SpellFlights = new DaggerfallSpellFlights(Casting, SpellRelease);
            PlayerAttack = new DaggerfallPlayerAttack(_tuning.Attacks, _combat, actors, State.PlayerControl, () => _input.ResolveCurrentLook(State.PlayerControl),
                () => State.WeaponDrawn, effects, State.Kit.Attacks, _guard, StrikeAim, _contact,
                () => _sites?.Exterior.CharacterEnvironment(State.PlayerControl.Motion), Casting, SpellRelease, definitions, _facts, outcome => Spellbook.ReportCast(outcome),
                look =>
                {
                    // WeaponManager sends Attack to an action on the environment after the ordinary hit query. The safe
                    // Engine hit reports a static surface rather than a source id, so the normalized placement resolver
                    // is the product-side identity join.
                    _ = DungeonActions.TriggerRay(look.Forward, _tuning.MeleeTargeting.MaximumDistance, DaggerfallDungeonActionEvent.Attack);
                    TryBashDoorWithSwing(look);
                }, InputRefusals);
            DaggerfallEnemySpellRelease enemySpells = new(Casting, SpellTargets, cast => _touch.Reach(cast), _contact, _spatial,
                () => _exterior.CharacterEnvironment(State.PlayerControl.Motion),
                (caster, target) => StrikeAim.PassesThrough(caster, target, harmsCivilians: false));
            _enemyMagic = new(definitions.EnemySpells, definitions.Magic, Casting,
                id => authored.GetValueOrDefault(id),
                id => definitions.Mobiles.Mobiles.GetValueOrDefault(id), enemySpells.LaneClear, enemySpells.Execute, _activities);
            // Every mobile fights with the scored tactic its record names (intelligent by default, beast for animals),
            // backed by Rusty Worlds' Chooser and Courage (DEC-14).
            DaggerfallContactEngagement engagement = new(_tuning.Contact);
            DaggerfallScoredEnemyTactic Scored(DaggerfallScoredPreset preset) => new(preset, _combat.EnemyAttackOptions, _combat.LineOfFireClear, _enemyMagic.SpellOptions, _enemyMagic.Aim,
                id => authored.GetValueOrDefault(id)?.MobileId is int mobile && definitions.Mobiles.Mobiles.TryGetValue(mobile, out var record) ? record.Tendencies : null,
                engagement, _tuning.EnemyBehavior.Maneuvers, _tuning.EnemyBehavior.Tactics, _random);
            DaggerfallEnemyTactics tactics = new(new Dictionary<string, IDaggerfallEnemyTactic>(StringComparer.Ordinal)
            {
                [DaggerfallScoredEnemyTactic.IntelligentName] = Scored(DaggerfallScoredPreset.Intelligent),
                [DaggerfallScoredEnemyTactic.BeastName] = Scored(DaggerfallScoredPreset.Beast),
            }, definitions.Mobiles, id => authored.GetValueOrDefault(id));
            _enemyBehavior.BindDecisions(tactics, _enemyMagic.Cast, _enemyMagic.LaneClear);
            _itemCastTriggers = new(definitions.Magic, itemInstances, Casting, effects, actors.Entities,
                id => id == actors.Player.DurableId ? equipmentCoordinator : actors.TryGet(id, out var actor) && !actor.IsDefeated ? actorInventories.EquipmentFor(id) : null,
                _itemCondition, () => _time.Calendar.MinuteNumber, (owner, result) =>
                {
                    var definition = definitions.RequireItem(new DaggerfallItemId(result.Metadata.ItemId));
                    int? template = DaggerfallTemplateItemDefinitions.TemplateIndexForAuthoredItem(definition.Id) ?? definition.Template?.Index;
                    _facts.Append(new EquipmentWornFact(owner, result.DurableItemId, result.Metadata.ItemId,
                        DaggerfallTemplateItemDefinitions.BreaksInPlural(template), result.PreviousCondition, result.Metadata.CurrentCondition,
                        result.Outcome == DaggerfallItemConditionOutcome.Broken, _latestUpdateGeneration ?? 0, _latestSimulationStep ?? 0));
                }, enemyGroup: id => authored.TryGetValue(id, out var enemy) && enemy.Kind is DaggerfallActorKinds.Monster or DaggerfallActorKinds.EnemyClass
                    ? DaggerfallFormulaPolicy.EnemyGroupFor(enemy) : null,
                damageSource: (id, amount) => AppendEffectDamage(new(_vitality.ResolveHeldEnchantmentDamage(EffectActor(id), amount))),
                restoreSource: (id, amount) => _vitality.RestoreSpellTrack(EffectActor(id), TrackId.Parse("health"), amount),
                strikeTuning: tuning.StrikeEnchantments);
            _itemEnchanting.Enchanted += _itemCastTriggers.Enchanted;
            effects.Completed += _itemCastTriggers.EffectCompleted;
            _persistence = new(State, _corpseLoot, _groundContainers, _equipmentMoves, _notebook, _uniqueItems, _camera, _time, _site, State.Effects, () => _doors, _locomotion, _climbing, State.Swimming, DungeonText, propertyStorage.Capture, () => Expedition.Capture() with { PendingTransientClashes = OverlandParties.CapturePendingTransientClashes() }, authored, () => Casting.NextSequence);
            _persistence.EquipCountdown = () => _combat.EquipCountdown;
            if (saved is not null) _combat.EquipCountdown = saved.EquipCountdown;
            _roster = new DaggerfallActorRoster(actors, State.ActorInventories, State.Character, State.Containers, State.Effects, State.InventoryStore,
                State.ItemInstances, State.Npcs, definitions, _random, assembled.Mechanics, _actorIdentities, _uniqueItems,
                authored, saved?.ActiveDynamicActors(inputs.ProfileKey) ?? [], _grounding, () => _sites.Projection.Inputs, () => _sites.Projection.Appearance,
                _lootUi.CloseActor, _corpseLoot, State.ActorLedger, _persistence.RestoreDetachedActorState, _placement);
            _roster.ActorRetired += State.Quests.ObserveFoeRemoval;
            OfficeLedger.OfficeChanged += _roster.ObserveOfficeChanged;
            Crimes = new DaggerfallCrimes(State.Crime, State.Actors, State.Npcs, State.PlayerControl, _site, _roster.Definitions, definitions,
                State.SkillUses, State.RacialOverrides, _random, engine.Perception, () => _spatial.Session,
                calendar: () => _time.Calendar,
                grantGold: gold => assembled.Containers.Add(playerEntity, [gold]),
                provoke: target =>
                {
                    if (_enemyBehavior.IsPacified(target)) _enemyBehavior.MakeActiveEnemiesHostile();
                    _enemyBehavior.MakeHostile(target);
                },
                actorLedger: State.ActorLedger);
            PropertyLoot = new DaggerfallPropertyLoot(_groundContainers, definitions, _random, _uniqueItems, Crimes, State.Crime,
                State.ItemInstances, State.Actors, State.Progression, State.Character, State.SkillUses, State.PlayerControl, _site,
                calendar: () => _time.Calendar,
                activeProfile: () => _activeProfileKey,
                placements: () => _sites.Projection.Inputs.PropertyContainers,
                building: CurrentInteriorBuilding,
                owned: Holdings.OwnsInterior);
            _dungeonPopulation = new DaggerfallDungeonPopulation(definitions, _random, _uniqueItems, _groundContainers, _grounding.RestingPosition, _encounters,
                (definition, pose, spawnDistance, passive) => _roster.Spawn(definition, pose, spawnDistance: spawnDistance, passive: passive, lairTruce: true),
                State.Character, () => State.Progression.Level);
            Civilians = new DaggerfallCivilians(State.Npcs, actors, () => _sites.Projection.Inputs, () => _appearance, _site.Require,
                point => _exterior.ProfileToLocal(point), (npc, pose) => _roster.MaterializeCivilian(npc, pose), id => _roster.UnloadActor(id),
                RetireActor, id => RetireDetachedActor(id, DaggerfallActorKinds.Civilian),
                (npc, origin, baseline, pose, frameOffset, baselineFamilyId) => _roster.MaterializeDeterministicCivilian(npc, origin, baseline, pose, frameOffset, baselineFamilyId),
                id => State.Quests.IsEscortWithParty(id)
                    || State.ActorLedger.IsHomeSlotSuppressed(id, _activeProfileKey));
            OverlandParties = new DaggerfallOverlandPartyCoordinator(
                Expedition, State.ActorLedger, actors, State.Npcs, _roster,
                () => _sites.Projection.Inputs, () => _appearance,
                point => WorldPoint.From(_exterior.LocalToProfile(point.ToVector())),
                () => _exterior.ProfileToLocal(default).ToVector(),
                DaggerfallSessionPersistence.ToSocialDiff,
                id => _persistence.CaptureLiveActorForCustody(
                    id, _activeProfileKey, point => WorldPoint.From(_exterior.LocalToProfile(point.ToVector()))),
                siteCoordinates: siteId => _site.TryFind(siteId, out DaggerfallSiteRecord rec) ? (rec.MapPixelX, rec.MapPixelY) : null,
                provokeHostile: id => { _enemyBehavior.MakeHostile(id); _enemyBehavior.Provoke(id, _time.Calendar.MinuteNumber); },
                spawnClashMobile: (mobileId, pose) => ClashRival(mobileId) is { } rival
                    ? SpawnActor(rival, pose, lairTruce: false, factionInfighting: true) : null,
                tryResolveSpawnPose: (operation, placed, origin, minimum, maximum, direction) =>
                    _placement.TrySpawnPose(operation, "daggerfall.overland-clash", placed, origin, minimum, maximum, out ActorPose pose, direction)
                        ? pose
                        : null,
                clashRival: ClashRival,
                onTrafficMemberReturned: id => _ = State.Merchants.RetireProvider(id));
            if (saved?.Expedition.PendingTransientClashes is { Length: > 0 } pendingClashes)
                OverlandParties.RestorePendingTransientClashes(pendingClashes);
            OverlandParties.SidesStaged += RationConvoys.Staged;                                     // Society: a met convoy's sides (#11181)
            RationConvoys.BindFight(this);
            Expedition.BindEscort(() => ConvoyGuard.Hire?.BandId);                                   // Travel: the party rides with the convoy it guards (#11182)
            OverlandTraffic = new DaggerfallOverlandTraffic(
                definitions, State.ActorLedger, actors, State.Npcs, Expedition, OverlandParties,
                questNames.NpcName, () => _worldSocialSeed, () => _site.ActiveSite?.Id);
            HostileOverlandBands = new DaggerfallHostileOverlandBands(
                definitions, State.ActorLedger, _actorIdentities, Expedition, OverlandParties,
                ReadHostileStanding, () => State.Progression.Level, () => _worldSocialSeed, () => _site.ActiveSite?.Id);
            SocialConsequences = new DaggerfallSocialConsequences(
                State.Social, definitions, State.Actors, State.Npcs, State.ActorLedger,
                () => Crimes.QueryWitnesses(), Crimes.IsCityWatch, () => _site.Region,
                WordSpread, () => _site.ActiveSite, () => _time.Calendar.MinuteNumber,
                () => checked((int)_time.Calendar.DayNumber), _tuning.Social);
            if (saved is not null)
                SocialConsequences.Restore(saved.LocalHouseholds);
            State.Social.BindActorDisposition(id => SocialConsequences.EffectiveDispositionDelta(id));
            Introductions.BindEffectiveDisposition(
                (actorId, atSite) => SocialConsequences.EffectiveDispositionDelta(actorId, atSite),
                (familyId, atSite) => SocialConsequences.HouseholdStandingDelta(familyId, atSite),
                (familyId, atSite) => SocialConsequences.IsFeudActiveAt(familyId, atSite));
            Introductions.BindMourningLookup(familyId =>
                SocialConsequences.IsHouseholdMourning(familyId, checked((int)_time.Calendar.DayNumber)));
            ShopContinuity = new DaggerfallShopContinuity(
                State.Npcs,
                State.ActorLedger,
                State.Actors,
                id => _roster.BanishedActors.Contains(id),
                id => OfficeLedger.TryGetExile(id) is not null,
                () => _worldSocialSeed,
                (look, region, familyId) => questNames.NpcName(look, region, familyId, _worldSocialSeed),
                req => _roster.SeatShopReplacement(
                    req.ActorId,
                    req.IsExistingActor,
                    req.ShopProfile,
                    req.TargetSlotId,
                    req.OriginSlotKey,
                    req.DisplayName,
                    req.Role,
                    req.Services,
                    new DaggerfallNpcAppearance(req.Race, req.Gender, req.BillboardArchive, req.BillboardRecord, req.NameSeed, req.FactionId),
                    req.FamilyId,
                    req.OriginHomeProfile),
                (actorId, homeProfile, targetSlotId, restoreRole, restoreServices) =>
                    _roster.ReleaseFromCustody(actorId, homeProfile, targetSlotId, restoreRole, restoreServices),
                (coverId, isKinCover, restoreRole, restoreServices) => _roster.EndTemporaryShopCover(coverId, isKinCover, restoreRole, restoreServices),
                _tuning.Social);
            if (saved is not null)
                ShopContinuity.Restore(saved.ShopContinuity);
            FeudSettlement = new DaggerfallFeudSettlement(
                SocialConsequences,
                State.Social,
                Introductions,
                OfficeHolders,
                OfficeLedger,
                State.Crime,
                definitions,
                questNames,
                () => _worldSocialSeed,
                () => State.Currency.Read().Gold,
                cost => State.Currency.TrySpendGold(cost),
                () => checked((int)_time.Calendar.DayNumber),
                () => _time.Calendar.MinuteNumber,
                seconds => _ = AdvanceElapsedTime(seconds, idleFatigue: false));
            FeudVendetta = new DaggerfallFeudVendetta(
                definitions,
                SocialConsequences,
                State.Actors,
                State.Npcs,
                questNames,
                () => _worldSocialSeed,
                () => State.Progression.Level,
                (opKey, hunter, origin, minDist, maxDist) => _placement.TrySpawnPose(
                    opKey, "daggerfall.vendetta-hunter.v1", hunter, origin, minDist, maxDist,
                    out ActorPose pose, SpawnDirection.Any) ? pose : null,
                (definitionId, pose, level) => SpawnActor(definitionId, pose, level),
                id => _roster.ArmVendettaKin(id),
                id =>
                {
                    _roster.DisarmVendettaKin(id);
                    _enemyBehavior.CalmHostile(id);
                    State.Kit.AttackExecution.Interrupt(id, _latestUpdateGeneration ?? 0UL);
                    _sites?.ClearDetachedForcedHostile(id);
                },
                id =>
                {
                    if (State.Actors.TryGet(id, out _))
                    {
                        State.Kit.AttackExecution.Interrupt(id, _latestUpdateGeneration ?? 0UL);
                        _roster.RemoveQuestActor(id);
                    }
                    else
                    {
                        _ = RetireDetachedActor(id);
                        if (State.ActorLedger.TryGet(id, out ActorLedgerEntry? entry) && entry is not null)
                            State.ActorLedger.MarkRemoved(id, entry.Origin);
                    }
                },
                id => _enemyBehavior.MakeHostile(id),
                bandId =>
                {
                    OverlandParties.RetireBandOffScreen(bandId);
                    _ = Expedition.RemovePersistentBand(bandId);
                },
                () => Expedition.PersistentBands,
                line => Presentation?.SetOutcome(line),
                _tuning.Social);
            if (saved is not null)
                FeudVendetta.Restore(saved.FeudVendetta);
            HostilityAudioBarks = new DaggerfallHostilityAudioBarks(engine.Content, engine.Audio, definitions.People.HostilityBarks);
            FeudVendetta.HostilitySignaled += HandleHostilitySignal;
            Crimes.BindSelfDefenseLookup(FeudVendetta.IsVendettaAggressor);
            SocialConsequences.FeudPausedOrSettled += FeudVendetta.OnFeudPausedOrSettled;
            HostileOverlandBands.VendettaBandDispatched += FeudVendetta.RegisterDispatchedHunters;
            OverlandParties.HostileBandMaterialized += (_, actorIds) => FeudVendetta.OnHuntersMaterialized(actorIds);
            Introductions.BindHostilityLookup(id =>
                State.Actors.TryGet(id, out ActorState? live)
                && live.Actor.TryGet<Modules.Behavior.DaggerfallEnemyPerceptionMemory>(out var memory)
                && memory.ForcedHostile);
            _enemyBehavior.ActorMadeHostile += id => Introductions.ObserveActorHostile(id);
            Introductions.BindDispositionAdjusted((actorId, delta) =>
            {
                if (delta > 0)
                    SocialConsequences.ReactToKinGoodwill(actorId, delta);
            });
            ConditionCounterplay = new DaggerfallConditionCounterplay(
                definitions, WorldConditions, WordSpread, State.Actors, _roster.Definitions,
                () => _activeProfileKey, () => _site.ActiveSite, () => State.Character.Identity.Name,
                IsPlayerAllied,
                hasPendingBandMembers: (bandId, gen) => _encounters.Pending.Any(p => p.Band is { Id: int id } && id == bandId && p.Generation == gen));
            if (saved is not null)
                ConditionCounterplay.Restore(saved.ConditionCounterplay);
            ConditionCounterplay.Countered += NoticeBounties.ObserveCounterplay;
            if (definitions.PoliticalCanon is { } politicalCanon)
                PoliticalBoard = new DaggerfallPoliticalBoard(politicalCanon, definitions.BoardSeats, State.Social.Liege,
                    OfficeLedger.ResolveBoardSeatPersona, WorldConditions, definitions.Locations.Records, CourierDispatches,
                    _time.Calendar.DayNumber, saved?.PoliticalBoard, OfficeLedger, RationConvoys,
                    bandId => Expedition.PersistentBands.Any(band => StringComparer.Ordinal.Equals(band.BandId, bandId)),
                    rider => State.ActorLedger.TryGet(rider, out ActorLedgerEntry? entry) && entry?.Location?.Kind == ActorLocationKind.Dead);
            if (PoliticalBoard is not null)
            {
                OfficeAllegiance = new DaggerfallOfficeAllegiance(PoliticalBoard, State.Social, definitions.BoardSeats, OfficeLedger, _tuning.Politics);
                State.Social.BindOfficeStanding(OfficeAllegiance.DescribeReactionShifts);
                StandingRipple = new DaggerfallBoardStandingRipple(PoliticalBoard, State.Social, definitions.BoardSeats, _tuning.Politics);
                State.Social.StandingGained += StandingRipple.ObserveGain;
                PoliticalQuests = new DaggerfallPoliticalQuests(PoliticalBoard, StandingRipple, OfficeLedger, _random, _tuning.Politics);
                State.Quests.BindPoliticalQuestSucceeded(PoliticalQuests.Succeeded);
            }
            OfficeLedger.OfficeChanged += change => PoliticalBoard?.ObserveOfficeChanged(change);
            PartyHire = new DaggerfallPartyHireService(
                definitions, actors, State.ActorLedger, OverlandParties,
                () => _sites.Projection.Inputs, CurrentInteriorBuilding,
                () => State.Transport.HasCart(State.Inventory.Read()),
                () => State.Currency.Read().Gold,
                amount => State.Currency.TrySpendGold(amount),
                id => State.Quests.IsNpcMuted(id) || State.Quests.IsEscortWithParty(id),
                hasDepositWaiver: Introductions.HasDepositWaiverVouch,
                hireFee: conditionPrices.HireFee,
                worldConditions: WorldConditions,
                currentDay: () => checked((int)_time.Calendar.DayNumber),
                readPlayerSkill: skillId => State.Actors.Player.Stats.GetStat(StatId.Parse(skillId)).ValueInt,
                readGuildRank: guildFactionId => State.Social.ReadAffiliations().FirstOrDefault(m => m.FactionId == guildFactionId)?.Rank,
                consumeHealingDraught: () => TryConsumePlayerHealingDraught(definitions),
                sellswordDeals: () => PoliticalBoard?.SellswordDeals() ?? [],
                sellswordDealPercent: _tuning.Politics.SellswordDealPercent);
            _roster.BindSellswords(PartyHire.SellswordSpecsAt);
            Crimes.BindContractedHireLookup(PartyHire.IsContractedHire);
            _enemyBehavior.BindFollowPlayerLookup(PartyHire.ShouldFollowPlayer);
            _enemyBehavior.BindDungeonCatchUp(
                () => _activeProfileKey.Kind == DaggerfallWorldProfileKind.Dungeon,
                TryResolveRetainerCatchUpPose);
            Introductions.BindHireableContactLookup(PartyHire.IsHireable);
            HomeNightRoutine = new DaggerfallHomeNightRoutine(
                actors,
                State.Npcs,
                State.PlayerControl,
                Crimes,
                interior => Holdings.OwnsInterior(interior),
                () => State.Effects.Active.Any(e =>
                    e.TargetId == DaggerfallActorIdentity.PlayerEntityId
                    && e.Definition.Perception.Concealment != DaggerfallConcealment.None),
                () => CarriedLight.Burning || State.Effects.Active.Any(e => e.Definition.Key == DaggerfallIllusionEffects.LightKey),
                message => Presentation.SetOutcome(message));
            Population = new DaggerfallSourcePopulation(State.Npcs, actors, State.PlayerControl, definitions, _tuning.CivilianWander, Civilians,
                () => _sites.Projection.Inputs, () => _sites.ActiveProfile, () => _appearance, () => _exterior.ActiveLocationLoaded,
                () => _exterior.ExteriorResidencyInitialized, point => _exterior.SiteToLocal(point), point => _exterior.SiteFromLocal(point),
                _site.Require, () => _time.Calendar.IsDay, () => State.RacialOverrides.Current?.SuppressPopulationSpawns == true,
                id => _reactions.Holds(id), (actor, policy, step, deltaSeconds) => _ = _enemyBehavior.UpdateCivilian(actor, policy, step, deltaSeconds),
                message => engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                    "daggerfall.people", "population", message, string.Empty)),
                State.ActorLedger, id => State.Quests.IsEscortWithParty(id),
                (siteId, placement, actorId, totalCount) =>
                    EvaluateExteriorPlacementSchedule(siteId, placement, actorId, totalCount).Placement == DaggerfallSchedulePlacement.ExteriorStreet,
                (siteId, placement, totalCount) =>
                    !placement.IsGuard
                    && DaggerfallNpcSchedulePolicy.ResolveExteriorScheduleId(_worldSocialSeed, siteId, placement.Id, placement.IsGuard, totalCount)
                        == DaggerfallNpcSchedulePolicy.UnderworldNightScheduleId,
                resolveShelterBuilding: ResolveScheduledShelterBuildingForWalker,
                resolveHomeBuilding: ResolveHomeResidenceForWalker,
                openResidentDoor: (pos, building) => _sites?.Projection?.Doors.TryOpenForResident(pos, building) == true,
                resolveGuardAppearance: GuardPosts.ResolvePlacementAppearance,
                wayTo: (from, to) => WildNavigation.WayTo(from, to),
                ownShare: id => _random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.shut-in", id.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, 1000)).Value / 1000F,
                residentDoorway: (pos, building) => _sites?.Projection?.Doors.ResidentDoorway(pos, building) ?? DaggerfallResidentDoorway.Shut,
                today: () => _time.Calendar.DayNumber,
                floorAt: at => _spatial.CurrentController.Surface.MaximumStepHeight is var step
                    && _spatial.CastRay(at.ToVector() + (Vector3.UnitY * step), -Vector3.UnitY, step * 2F).Present);
            State.Quests.BindEscortOverlay((actorId, media, order) =>
            {
                if (media is not null)
                {
                    // HUD-only escorts travel WithParty through the unified overland party coordinator and leave EntityStore.
                    if (State.Npcs.TryGet(actorId, out _) || State.ActorLedger.TryGet(actorId, out _))
                        OverlandParties.JoinParty(actorId, ActorPartyRole.Escort, media, explicitOrder: order);
                    else
                        _roster.UnloadActor(actorId);
                }
                else
                {
                    if (State.Quests.IsEscortWithParty(actorId)) return;
                    DaggerfallWorldProfileKey? returnProfile = null;
                    ActorPoseOverride? returnPose = null;
                    ActorLedgerEntry? priorEntry = null;
                    if (State.ActorLedger.TryGet(actorId, out ActorLedgerEntry? existing) && existing is not null)
                    {
                        priorEntry = existing;
                        returnProfile = existing.Origin.SiteProfile?.Require();
                        returnPose = existing.Pose;
                    }
                    bool hasReturnTarget = false;
                    if (!State.Actors.TryGet(actorId, out _)
                        && State.Npcs.TryGet(actorId, out DaggerfallNpc? returningNpc)
                        && returningNpc.Presence != DaggerfallNpcPresence.Removed)
                    {
                        DaggerfallWorldProfileKey? profileKey = returningNpc.Profile ?? returnProfile;
                        WorldPoint? profilePoint = returnPose is { } rp
                            ? new WorldPoint(rp.X, rp.Y, rp.Z)
                            : returningNpc.X is float rx && returningNpc.Y is float ry && returningNpc.Z is float rz
                                ? new WorldPoint(rx, ry, rz)
                                : null;
                        if (profileKey is { } pk && profilePoint is { } pt)
                        {
                            hasReturnTarget = true;
                            if (priorEntry is not null)
                            {
                                bool isHomeSite = priorEntry.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual
                                    && priorEntry.Origin.SiteProfile?.Require() == pk;
                                State.ActorLedger.Upsert(priorEntry with
                                {
                                    Location = isHomeSite ? null : ActorLocationOverride.AtSite(pk),
                                    Social = priorEntry.Social is { } s ? s with { EscortPortrait = null, EscortOrder = 0 } : null,
                                });
                            }
                            State.Npcs.Place(actorId, pk, pt);
                            if (pk == _activeProfileKey && _exterior.ActiveLocationLoaded)
                            {
                                if (returningNpc.Kind == DaggerfallNpcKind.Civilian)
                                {
                                    if (DaggerfallPeopleSlots.IsDeterministicId(actorId) && priorEntry is not null)
                                    {
                                        WorldPoint baseline = _sites.Projection.Inputs.Population
                                            .FirstOrDefault(p => StringComparer.Ordinal.Equals(p.Id, priorEntry.Origin.SlotKey))?.Position ?? pt;
                                        Civilians.MaterializeDeterministic(actorId, priorEntry.Origin, baseline,
                                            new ActorPose(_exterior.ProfileToLocal(pt), returnPose?.HeadingRadians ?? 0f),
                                            _exterior.ProfileToLocal(default).ToVector());
                                    }
                                    else
                                    {
                                        Civilians.Materialize(actorId, new ActorPose(_exterior.ProfileToLocal(pt), returnPose?.HeadingRadians ?? 0f));
                                    }
                                    State.Npcs.Bind(actorId, pk);
                                    State.Npcs.ReleasePose(actorId);
                                }
                                else
                                {
                                    ReconcileNpcProjection();
                                }
                            }
                        }
                    }
                    if (!hasReturnTarget && priorEntry is not null)
                    {
                        State.ActorLedger.Upsert(priorEntry with
                        {
                            Location = priorEntry.Location?.Kind == ActorLocationKind.WithParty ? ActorLocationOverride.OffStage : priorEntry.Location,
                            Social = priorEntry.Social is { } s ? s with { EscortPortrait = null, EscortOrder = 0 } : null,
                        });
                    }
                }
            });
            if (saved is null) _roster.GrantInitialAuthoredEquipment();
            CreateItemChoice = new DaggerfallCreateItem(definitions, _random, State.Inventory, State.ItemInstances, State.Encumbrance,
                _uniqueItems, State.Character, () => _time.Calendar, Presentation, saved?.PendingCreateItem);
            DispelChoice = new DaggerfallDispel(State.Effects, _random, Presentation, saved?.PendingDispel);
            IdentifyChoice = new DaggerfallIdentify(State.Inventory, State.ItemInstances, _itemCondition, definitions.Magic,
                State.Actors.Player.Stats, State.Actors.Player.Actor, _vitality, _random, _facts, Presentation,
                item => _inventoryUi.DescribeItem($"unique:{item.Entity.Value}", item.Definition.Value, 1, owner: DaggerfallItemOwner.Player).Label,
                saved?.PendingIdentify);
            _tutorial = new(definitions.Tutorial, saved?.Tutorial);
            State.Character.SpellForgotten+=key=>
            { if(Casting.ReadyFor(actors.Player.DurableId)?.SpellKey==key) Casting.Cancel(actors.Player.DurableId); };
            _persistence.Infections = Infections.Capture;
            _persistence.Weather = LocalWeather.State.Capture;
            _persistence.WorldVariants = () => _sites.Profiles?.CaptureVariants() ?? [];
            Summoning = new(definitions, State.Npcs, State.ConcreteGuildServices, State.Services, State.Social, _random,
                composition.DisabledQuestSelection ?? DaggerfallDisabledQuestSelection.None, () => _time.Calendar,
                () => (LocalWeather.IsRaining, LocalWeather.IsStorming), () => _activeProfileKey,
                result => DaggerfallDaedricSummoning.PrepareQuest(definitions, State.Quests, result), saved?.Summoning);
            _persistence.Summoning = Summoning.Capture;
            _persistence.PoisonDraws = () => _poisoning.Draws;
            _persistence.Guard = _guard.Capture;
            _persistence.ReadySpell=()=>Casting.ReadyFor(actors.Player.DurableId);
            _persistence.PendingCreateItem = () => CreateItemChoice.Pending;
            _persistence.PendingDispel = () => DispelChoice.Pending;
            _persistence.PendingTeleport = () => TeleportChoice.Pending;
            _persistence.PlaySeconds = () => _time.Played;
            _persistence.GameSeed = () => _random.Seed;
            _persistence.WorldSocialSeed = () => _worldSocialSeed;
            _persistence.OfficeLedger = OfficeLedger.Capture;
            _persistence.WorldConditions = WorldConditions.Capture;
            _persistence.WordSpread = WordSpread.Capture;
            _persistence.LocalHouseholds = SocialConsequences.Capture;
            _persistence.ShopContinuity = ShopContinuity.Capture;
            _persistence.FeudVendetta = FeudVendetta.Capture;
            _persistence.CourierDispatches = CourierDispatches.Capture;
            _persistence.ConditionCounterplay = ConditionCounterplay.Capture;
            _persistence.NoticeBounties = NoticeBounties.Capture;
            _persistence.PoliticalBoard = () => PoliticalBoard?.Capture();
            _persistence.RationConvoys = RationConvoys.Capture;
            _persistence.ConvoyGuard = ConvoyGuard.Capture;
            _persistence.TeleportAnchor = () => TeleportChoice.Anchor;
            _persistence.PendingIdentify = () => IdentifyChoice.Pending;
            _persistence.Tutorial = () => _tutorial.Progress;
            _roster.BanishedActors.UnionWith(saved?.ActiveBanishedActors(inputs.ProfileKey) ?? []);
            _persistence.BanishedActors = () => _roster.BanishedActors;
            DaggerfallInteriors interiors = new(actionTriggers, State.DungeonActions, State.DungeonDiscoveries,
                (key, admitted) => new DaggerfallDungeonActionGraph(key.LogicalId, admitted.DungeonActions, State.Variables.Write,
                    executeFamilyAction: action => DungeonActions.Execute(action)), _site);
            _sites = new DaggerfallSiteCrossing(engine, _random, State.Actors, State.Npcs, State.PlayerControl, State.Effects, State.Transport.ForceFootOnInteriorTransition,
                definitions, tuning.Site, _time, _site, _spatial, _camera, audioBundles,
                _roster, _persistence, (id, definition, offset) => _persistence.CaptureDynamicActorDelta(id, definition, offset),
                _groundContainers, _enemyBehavior, interiors, this,
                projection, profiles, activeProfile, saved?.Site.ReturnProfile?.Require(),
                composition.StartSite.ClassicPresentation);
            // The quests' foes, placements and items reach the roster, the site crossing and the persistence boundary; the
            // foes answer the teams the actor owners composed above ask of them from here on.
            _questItemPlacement = new DaggerfallQuestItemPlacement(State.Quests, State.QuestItems, State.ItemInstances, State.Actors, State.PlayerControl,
                _groundContainers, _uniqueItems, () => _sites.Deltas, _sites.ReplaceDelta, id => _corpseLoot.Corpses.ContainsKey(id), _corpseLoot.ReceiveItems);
            QuestPlacement = new DaggerfallQuestPlacement(State.Actors, State.Npcs, _site, point => _exterior.ProfileToLocal(point),
                point => _exterior.LocalToProfile(point), (point, distance) => _grounding.GroundPosition(point, distance),
                (definition, pose) => _roster.Spawn(definition, pose),
                (item, position) => _groundContainers.CreateQuestItem(item, position, _uniqueItems), _questItemPlacement.PlaceBound,
                (npc, profile, pose, sprite) =>
                {
                    if (State.ActorLedger.TryGet(npc.DurableId, out ActorLedgerEntry? entry) && entry is not null
                        && entry.Location?.Kind == ActorLocationKind.WithParty)
                    {
                        State.ActorLedger.Upsert(entry with { Location = ActorLocationOverride.AtSite(profile.ProfileKey) });
                    }
                    _roster.MaterializeQuestor(npc, profile, new ActorPose(pose, 0f), sprite);
                }, BringOutRetainedQuestActor,
                (castId, profile, floor, appearance, displayName) =>
                {
                    DaggerfallCastHomeLocation? home = definitions.TryGetCastOrNoble(castId, out DaggerfallCastIndividualDefinition? castDef) && castDef is not null
                        && DaggerfallCastHomes.TryResolve(_site, castDef, profile.Site?.Region, out DaggerfallCastHomeLocation? resolvedHome)
                            ? resolvedHome
                            : null;
                    return _roster.RelocateCastIndividual(castId, profile, floor, appearance, displayName,
                        DaggerfallCastHomes.ResolveProfileKey(home), _exterior.ProfileToLocal(default).ToVector());
                }, OfficeHolders.IsActorDead);
            // A quest placement holds a person only while the quest lasts: once it ends the person goes home.
            State.Quests.BindPlacementRelease(people => { foreach (long id in people) _roster.ReturnPlacedPersonHome(id); });
            QuestFoes = new DaggerfallQuestFoes(State.Quests, State.Actors, State.PlayerControl, () => Expedition.Open, _roster.Definitions, _placement, _vitality,
                tuning.QuestSpawning, () => _sites.ReadQuestLocation(), (definition, pose) => _roster.Spawn(definition, pose),
                _roster.RemoveQuestActor, (id, allies) => _enemyBehavior.MakeHostile(id, includePlayerAllies: allies),
                result => AppendDamage(result, DaggerfallDamageCause.Quest, 0), id => RetireDetachedActor(id), KillRetainedQuestFoe);
            TeleportChoice = new DaggerfallTeleport(this, State.PlayerControl, State.Transport, () => State.Property.OwnedShip,
                Presentation, saved?.PendingTeleport, saved?.TeleportAnchor);
            _grounding.FloorPending = () => _exterior.CollisionPending;
            _grounding.TerrainHeight = point => _exterior.TryExteriorTerrainHeight(point, out float ground) ? ground : null;
            if (composition.ArtReplacements is { } groundArt) _exterior.UseGroundArt(groundArt, () => DrawnArt is not null);
            State.LevelUps.Began += () => _appearance.PlayGameplaySound(96, "level-up");
            _equipmentMoves.Changed += change =>
            {
                if (change.Equipped is { } equipped)
                    _appearance.PlayEquip(definitions.RequireItem(new(equipped.Definition.Value)),
                        State.ItemInstances.RequireUnique(State.Inventory.GetDurableItemId(new(equipped.EntityId)).Value).Material);
            };
            // Painted art wants its values untouched: this operator leaves everything below a highlight exact, so only
            // what emits above 1 rolls off, and it is what bloom spreads.
            engine.CameraView.SetToneMapping(new(ToneMappingOperator.Rolloff, 1));
            engine.CameraView.SetBloom(new(1, tuning.SiteLighting.Bloom));
            _weatherPresentation = new DaggerfallWeatherPresentation(engine, _random, composition.Sky, tuning.Ambient, tuning.Horizon, tuning.PresentationAudio,
                (profile, clip) => audioBundles?.Require(profile).OpenClip(engine.Audio, clip), LocalWeather.State.Lightning);
            partiallyConstructed.Add(_weatherPresentation);
            _interiorLook = new DaggerfallInteriorLook(engine, composition.Data, tuning.SiteLighting);
            partiallyConstructed.Add(_interiorLook);
            Func<int, int, int> climateAtPixel = (x, y) => definitions.Grids.ClimateAtWorldPixel(x, y).Value;
            DaggerfallOverlandRoads overlandRoads = new(definitions.Terrain, climateAtPixel, definitions.Locations.Records);
            DaggerfallHorizonGround ground = new(definitions.Terrain,
                climateAtPixel, tuning.Horizon, tuning.Ground, _exterior.Locations, overlandRoads);
            _exterior.UseGround(ground, GroundWalkers);
            DaggerfallArtFile? mapLandShader = composition.Data is not null
                && composition.Data.TryReadFile(DaggerfallOverlandTerrain.LandShaderPath, out ReadOnlyMemory<byte> landShaderBytes)
                ? new(DaggerfallOverlandTerrain.LandShaderPath,
                    DaggerfallContentHash.Parse(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(landShaderBytes.Span)), "The travel map's land shader"))
                : null;
            _horizon = new DaggerfallHorizon(engine, ground, tuning.Horizon, tuning.Water, tuning.Ground.RepeatMetres, definitions.Terrain.Rivers,
                new DaggerfallFloraField(engine, ground, tuning.Flora, tuning.Sprites, tuning.Flora.ArchiveDensity(definitions.Grids.Climate.Values)),
                new DaggerfallFarForest(engine, ground, tuning.Flora, tuning.Sprites, tuning.Flora.ArchiveDensity(definitions.Grids.Climate.Values)),
                composition.ArtReplacements?.Sea, tuning.Expedition.Map.Relief, tuning.Expedition.Map.Ground, composition.ArtReplacements?.TravelMap,
                mapLandShader);
            partiallyConstructed.Add(_horizon);
            _overland = new DaggerfallOverlandMap(engine, _horizon.Map, tuning.Expedition.Map, Expedition.Policy.AllDestinations(), _camera.Activate,
                mobile => _sites.Projection.Inputs.MobileSprites.GetValueOrDefault(mobile), PartyMobile, tuning.Sprites.Actors,
                composition.ArtReplacements?.TravelMap, definitions.BuildingNames.RegionNames, definitions.WorldNames);
            partiallyConstructed.Add(_overland);
            _exterior.DrawSeaWith(_horizon.AppendFacts, _horizon.CompleteSnapshot, _horizon.ReleaseSea);
            _exterior.SampleSeaWith(_horizon.SampleSea);
            if (composition.ArtReplacements?.GroundCover is { } cover)
                _horizon.UseGroundCover(cover, tuning.GroundCover, DaggerfallGroundCover.TuftGrounds(definitions.Grids.Climate.Values),
                    new DaggerfallFloraField(engine, ground, tuning.Flora, tuning.Sprites, new Dictionary<int, float>(),
                        (tuning.GroundCover.TownShare, tuning.GroundCover.TownRamp)));
            effects.Completed += outcome => _facts.Append(new MagicEffectFact(outcome));
            Law = new DaggerfallLaw(crime, State.Social, definitions, _tuning.Law, Crimes, State.Actors, State.Npcs, State.PlayerControl, _site,
                _placement, State.SkillUses, State.RacialOverrides,
                activeProfile: () => _activeProfileKey,
                calendar: () => _time.Calendar,
                passTime: seconds => AdvanceElapsedTime(seconds, idleFatigue: false),
                gold: () => State.Currency.Read().Gold,
                locationLoaded: () => _exterior.ActiveLocationLoaded,
                activeInputs: () => _sites.Projection.Inputs,
                profiles: () => _sites.Profiles,
                returnProfile: () => _sites.ReturnProfile,
                spawn: (definition, pose) => { long id = _roster.Spawn(definition, pose); SyncActiveGuardLivery(); return id; },
                makeHostile: id => _enemyBehavior.MakeHostile(id),
                promoteGuard: id => { long? promoted = _roster.PromoteToCityWatch(id); if (promoted is not null) SyncActiveGuardLivery(); return promoted; },
                spawnTiered: (definition, pose, tier) => { long id = _roster.Spawn(definition, pose, guardTier: tier); SyncActiveGuardLivery(); return id; },
                promoteGuardTiered: (id, tier) => { long? promoted = _roster.PromoteToCityWatch(id, guardTier: tier); if (promoted is not null) SyncActiveGuardLivery(); return promoted; });
            Law.BindGateScrutiny(region => Scrutiny.EvaluateGateScrutiny(region, _site.ActiveSite));
            Law.BindNpcArrested((actorId, region, crimeKind, banished, detail) =>
            {
                int currentDay = checked((int)_time.Calendar.DayNumber);
                long currentMinute = _time.Calendar.MinuteNumber;
                string? holderFamilyId = _site.ActiveSite is { } activeSiteNow
                    ? OfficeLedger.ResolveLocalOffices(activeSiteNow)
                        .FirstOrDefault(o => o.HolderActorId == actorId && !string.IsNullOrWhiteSpace(o.FamilyId))?.FamilyId
                    : null;
                if (string.IsNullOrWhiteSpace(holderFamilyId)
                    && OfficeHolders.ResolveRegionalRuler(region) is { ActorId: long rulerId, FamilyId: { Length: > 0 } rulerFamily }
                    && rulerId == actorId)
                {
                    holderFamilyId = rulerFamily;
                }
                DaggerfallNpc? arrestedNpcSnapshot = State.Npcs.TryGet(actorId, out DaggerfallNpc? npcBeforeCustody)
                    ? npcBeforeCustody
                    : null;
                if (string.IsNullOrWhiteSpace(holderFamilyId)
                    && arrestedNpcSnapshot is not null
                    && !string.IsNullOrWhiteSpace(arrestedNpcSnapshot.FamilyId))
                {
                    holderFamilyId = arrestedNpcSnapshot.FamilyId;
                }
                int vacatedOffices = OfficeLedger.ReactToHolderCrimeOrBanishment(
                    actorId, region, crimeKind, banished, currentDay,
                    detail, _site.ActiveSite, currentMinute).Count;
                bool isHead = SocialConsequences.IsHouseholdHead(actorId, region, vacatedOffices, OfficeHolders);
                bool imprisoned = false;
                if (vacatedOffices == 0)
                {
                    // Ordinary household member or untitled household/noble head: take them into custody off-stage
                    // so their live body leaves the scene and jail custody persists across save/load.
                    ActorOrigin? custodyOrigin = State.ActorLedger.TryGet(actorId, out ActorLedgerEntry? priorLedger) && priorLedger is not null
                        ? priorLedger.Origin
                        : State.Actors.TryGet(actorId, out ActorState? liveCustodyActor)
                            && liveCustodyActor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? originComp)
                                ? originComp.Origin
                                : arrestedNpcSnapshot is not null
                                    ? ActorOrigin.Seeded(arrestedNpcSnapshot.Profile ?? _activeProfileKey, arrestedNpcSnapshot.StableKey)
                                    : null;
                    if (custodyOrigin is not null)
                    {
                        _roster.SuppressOffStage(actorId, custodyOrigin);
                        imprisoned = true;
                    }
                }
                ShopContinuity.ReactToProprietorArrest(
                    actorId,
                    arrestedNpcSnapshot,
                    banished,
                    imprisoned,
                    _activeProfileKey,
                    _sites.Projection.Inputs,
                    currentDay);
                int appliedDelta = SocialConsequences.ReactToHouseholdArrest(
                    actorId,
                    isHouseholdHead: isHead,
                    _site.ActiveSite,
                    currentMinute,
                    dayOverride: currentDay,
                    familyIdOverride: holderFamilyId,
                    reason: detail);
                return new DaggerfallNpcArrestOutcome(actorId, region, vacatedOffices, isHead, appliedDelta, imprisoned);
            });
            Law.BindCrimeSpread((incident, loss) =>
            {
                DaggerfallSiteRecord? origin = _site.ActiveSite;
                if (origin is not null)
                    WordSpread.RecordCrime(incident.OperationId, incident.Region, loss, origin, _time.Calendar.MinuteNumber);
                SocialConsequences.ReactToAttributedCrime(
                    incident,
                    origin,
                    _time.Calendar.MinuteNumber,
                    Crimes.TryGetVictimFamilyId(incident.OperationId));
            });
            crime.AttemptRecorded += attempt => Introductions.ObserveCrimeAttempt(attempt);
            crime.IncidentRecorded += incident => Introductions.ObserveAttributedCrime(incident);
            crime.IncidentRecorded += Law.Admit;
            GuildProviders = new DaggerfallGuildProviders(State.ConcreteGuildServices, State.ConcreteGuildMembership, State.KnightlyClaimActions,
                new DaggerfallGuildAdmission(State.ConcreteGuildMembership, State.Social, State.SkillUses, State.Crime,
                    dialogueRevision: () => _activationPresentation.View.Dialogue?.Revision),
                State.Actors, State.Effects, State.Character, definitions, _random, _uniqueItems, State.Inventory, State.ItemInstances,
                calendar: () => _time.Calendar,
                noRegeneration: () => _rest.CharacterTraits(_passives.PlayerSpecials, _activeProfileKey.Kind).NoRegeneration,
                providerAvailable: State.Services.ProviderAvailable,
                openTeleport: OpenGuildTeleport,
                knightlyHouse: Holdings.AwardKnightlyHouse);
            _questWorldActions = new DaggerfallQuestWorldActions(_site, definitions, _notebook, () => _sites.Profiles, () => _sites.Projection.Inputs,
                _sites.TryRelocatePlayer, _sites.ClearReturnDestination);
            _questGuards = new DaggerfallQuestGuards(State.Actors, State.Npcs, State.PlayerControl, State.Crime, _roster.Definitions, _time,
                Crimes, Law, tuning.QuestSpawning, tuning.Law, () => _sites.ReadQuestLocation(), () => _activeProfileKey,
                () => _sites.Projection.Inputs);
            QuestWork = new DaggerfallQuestWork(State.Quests, State.Npcs, State.Services, State.Social, State.Crime,
                (npc, building) => GuildProviders.TryResolve(npc, building, DaggerfallConcreteGuildService.Quests, out var guild, out _, out _) ? guild : null,
                definitions,
                State.Progression, _time, _site, tuning.QuestOffers, CurrentInteriorBuilding, () => _sites.ActiveProfile.Kind, InsideCastleZone,
                assessIntroductionAccess: (npc, castle) => Introductions.AssessAccess(npc, castle),
                politicalQuests: () => PoliticalQuests);
            _vitality.PoisonDamageApplied += result=>AppendEffectDamage(new(result));
            _vitality.ConditionTrackLost += AppendSpellTrackLoss;
            _vitality.SpellTrackRestored += (target, track, requested, restored) =>
                _facts.Append(new SpellTrackRestoredFact(checked((long)actors.Entities.IdentityOf(target.Entity).Value),
                    track.Value, requested, restored));
            DialogueDirections = new DaggerfallDialogueDirections(_site, State.Npcs, definitions, State.PlayerControl,
                dialogue: () => _dialogue,
                activeProfile: () => _activeProfileKey,
                exteriorSitePosition: point => _exterior.ExteriorSitePosition(point),
                questSubjects: State.Quests.DialogueSubjects,
                questClaimsBuilding: State.Quests.ClaimsBuilding,
                questContacts: State.Quests.QuestContacts);
            Entrance = new DaggerfallBuildingEntrance(_site, definitions, _time, tuning.HouseDoors, _buildingGreeting, CurrentTextContext,
                hallStanding: (faction, region) => State.GuildMembership.HallStanding(faction, _time.Calendar, region),
                ownsHouse: (site, building) => State.Property.OwnsHouse(new(site, building.Source.Id, building.Id.BlockX, building.Id.BlockY)),
                ownsShip: () => State.Property.OwnsShip,
                ownsInterior: interior => Holdings.OwnsInterior(interior),
                questClaims: State.Quests.ClaimsBuilding,
                shopClosedNotice: (siteId, building) => ShopContinuity.GetClosedNotice(siteId, building.Id, checked((int)_time.Calendar.DayNumber)));
            Locks = new DaggerfallLocks(State.Actors, State.SkillUses, State.Equipment, _site, definitions, _random);
            _sight = new DaggerfallActivationSight(() => _sites.Projection.Inputs, State.Npcs, State.Actors, _roster.Definitions, this);
            DungeonActions = new DaggerfallDungeonActions(State.DungeonActions, () => _activeProfileKey,
                () => _sites.Projection.Inputs, () => _doors, () => _sites.Projection.Motion,
                _sites.Interiors.ActionTriggers, _spatial, () => _exterior.CharacterEnvironment(State.PlayerControl.Motion),
                _exterior.LocalToProfile, _sites.TryRelocatePlayer, State.PlayerControl, State.Actors,
                tuning.Camera.EyeHeight, tuning.Spatial.CollisionVoxelSize, Traps.SpreadHurt, combatRules, _random,
                (source, spell, target) => Casting.TriggerDungeonAction(source, spell, target), _facts,
                damage => AppendDamage(damage, DaggerfallDamageCause.Hazard, 0),
                () => _latestUpdateGeneration, () => _latestSimulationStep, ExecuteDungeonTextAction, DungeonText.ShowsDoorText,
                message => Presentation.SetOutcome(message));
            Activation = new DaggerfallActivation(DungeonActions, State.Actors, State.PlayerControl, () => _doors,
                tuning.LootInteraction.MaximumDistance, tuning.MeleeTargeting.MaximumDistance);
            ComposeActivation(engine, tuning.LootInteraction);
            _characterUi = new DaggerfallCharacterPresentation(definitions, State.Character, playerDefinition, equipmentCoordinator, State.LevelUps, State.Social, State.SkillUses);
            _characterUi.UseGuildMembership(State.GuildMembership, () => checked((int)_time.Calendar.DayNumber));
            _characterUi.UseLegalStanding(() => _site.Region, region => State.Crime.BanishedRegions.Contains(region));
            _characterUi.UseItemPresentation(_inventoryUi);
            _characterUi.UseArt(() => DrawnArt);
            _characterUi.UseRacialOverrides(State.RacialOverrides);
            _inventoryUi.UseArt(() => DrawnArt);
            NormalizedClassicPresentation classicPresentation = composition.StartSite.ClassicPresentation;
            if (classicPresentation.TryEffect("magicGlint", out NormalizedClassicEffect? magicGlint) && classicPresentation.TryEffect("coinGlint", out NormalizedClassicEffect? coinGlint))
                _inventoryUi.UseGlints(magicGlint!, coinGlint!);
            // The item lists draw both glints in either art set, so both are delivered up front.
            string[] glintMedia = [.. classicPresentation.Effects.Where(effect => effect.Name is "magicGlint" or "coinGlint").Select(effect => effect.MediaId)];
            _inventoryUi.UseWearer(() => State.Character.Identity);
            // The DOM's art comes from the derived content by media identity, so a session reads the
            // published group once and publishes it to the UI that draws it.
            // The refreshed icons go up front; the classic images the art set draws anew are read when a developer switches to
            // classic art.
            _uiArt = composition.Data is not { } data ? DaggerfallUiArt.Empty(engine.Random) : DaggerfallUiArt.Read(data, composition.StartSite.ClassicPresentation.InventoryIcons.Values
                    .Concat(composition.ArtReplacements is { } refreshed ? composition.StartSite.ClassicPresentation.InventoryIcons.Values
                        .Concat(DaggerfallSpellConstruction.RefreshableMedia())
                        .Select(refreshed.For).OfType<DaggerfallArtReplacement>().Select(replacement => replacement.MediaId) : []),
                    _definitions.CharacterPresentation.Races.Values.SelectMany(race => race.Layers.Where(layer => layer.Kind == DaggerfallCharacterLayerKind.Head)).Select(layer => layer.MediaId)
                    // The race's background is the inventory's paper-doll backdrop.
                    .Concat(_definitions.CharacterPresentation.Races.Values.Select(race => race.Background.MediaId))
                    .Concat(_definitions.CharacterPresentation.FactionFaces.Select(face => face.MediaId))
                    .Concat(_definitions.CharacterPresentation.ChildFaces.Select(face => face.MediaId))
                    .Concat(_definitions.CharacterPresentation.RacialForms.Values.SelectMany(form => new[] { form.HeadMediaId, form.BodyMediaId })),
                    DaggerfallTravelMap.MediaIds.Concat(glintMedia).Concat(composition.ArtReplacements is { } art
                        ? glintMedia.Where(art.Effects.ContainsKey).Select(DaggerfallArtReplacements.EffectMediaId) : []),
                    composition.ArtReplacements, composition.ArtReplacements is { } drawn ? DaggerfallUiArtChoice.DrawnAnew(drawn) : null, engine.Random);
            _hud = new DaggerfallHudProjection(engine.Ui, definitions.HudResources, composition.Identity, _uiArt)
            {
                Help = definitions.Help,
            };
            partiallyConstructed.Add(_hud);
            Radial = new DaggerfallRadialCommands(State.Transport, State.RacialOverrides, () => State.WeaponDrawn);
            RestPanel = new DaggerfallRestPanel(_rest, State.Actors.Player.Stats, this, _passives, () => _sites.ActiveProfile.Kind, ApplyRest, RequestPanel,
                () => { _input.Neutralize(); _locomotion.Neutralize(); NeutralizeGuard(); });
            LocalMap = new DaggerfallLocalMap(State.PlayerControl, _site, State.DungeonDiscoveries, () => _sites.Projection.Inputs,
                () => _sites.ActiveProfile, point => _exterior.ExteriorSitePosition(point), Presentation);
            DaggerfallCharacterActions characterActions = _characterActions = new(_creation, State.Character, State.LevelUps, definitions.NewGame.QuickEntry,
                () => _mode == ProductMode.Title && !_newGameInitialized, Presentation);
            _lootActions = new DaggerfallLootActions(_lootUi, _corpseLoot, _groundContainers, _facts,
                State.ItemInstances, State.Inventory, State.PlayerControl, State.Quests.ItemClicked, PropertyLoot.Open, PropertyLoot.ObserveTake,
                Presentation);
            RetainerExchange = new DaggerfallRetainerExchange(
                State.Actors, State.ActorInventories, State.Containers, State.Inventory, State.Equipment,
                State.ItemInstances, questItemExits, State.Encumbrance, definitions, PartyHire, () => _dialogue);
            EconomyPanels = new DaggerfallEconomyPanels(Banking, State.Bank, MerchantTrade, RoomRental, State.Tavern, State.SkillTraining, Holdings,
                State.Inventory, State.Wagon, _inventoryUi, definitions, () => _dialogue, CurrentInteriorBuilding, TransportAccess, RequestPanel,
                destination => TryTransitionTo(destination), Presentation, RetainerExchange);
            DaggerfallExpeditionPanel travelPanel = _travelPanel = new(Expedition, travelPolicy, this, State.Actors, definitions.BuildingNames.RegionNames,
                definitions.WorldNames, _atlasTiles, () => _classicArt, State.Transport, State.Wagon, State.Inventory, _inventoryUi,
                _hud.RequestTravelPlaces, TransportAccess, OpenExpedition, EnterExpedition, BoardPropertyShip, LeavePropertyShip,
                ApplyTransportChange, Presentation, _overland, MapPosition.Position, DescribePersistentExpeditionBand,
                new DaggerfallRealmsMap(definitions, RealmArms), RationConvoys, ConvoyGuard);
            DaggerfallServiceCounter counter = new(() => _dialogue, CurrentInteriorBuilding, _site, () => _sites.ActiveProfile, _activationPresentation);
            DaggerfallMakerPanels makers = new(_itemMaker, _potionMaker, definitions, counter, Presentation);
            SummoningPanel = new DaggerfallSummoningPanel(Summoning, State.Quests, Cinematics, composition.VideosEnabled, counter,
                ReconcileSummoningFoes, Presentation);
            Spellbook = new DaggerfallSpellbookPanel(State.Character, State.Actors, Casting, SpellRelease, definitions, SpellSales, SpellMaker,
                counter, makers, SummoningPanel, () => DrawnArt, Presentation);
            ActivationPanel = new DaggerfallActivationPanel(_activationPresentation, () => _dialogue, Banking, State.Effects,
                State.SkillTraining, State.Tavern, CurrentInteriorBuilding, EconomyPanels, Spellbook, counter);
            DaggerfallTextActions textActions = new(DungeonText, _notebook, DungeonActions.ContinueAcceptedAnswer, Presentation, ContinueBuildingEntry);
            _dispatch = new DaggerfallUiDispatch(State.Character, definitions.NewGame.QuickEntry, State.RacialOverrides, Law, _playerTime,
                CreateItemChoice, IdentifyChoice, TeleportChoice, DispelChoice, _openingCinematics, Cinematics, _tutorial, PlayerAttack, State.Quests,
                State.Variables, _input, _hud, _inventoryUi, _lootUi, characterActions, LocalMap, ActivationPanel, Spellbook, makers, SummoningPanel,
                EconomyPanels, travelPanel, RestPanel, textActions, _lootActions, _deathScreen,
                new DaggerfallUiDispatch.SessionCalls(ChooseLegal, AnswerQuestOffer, ToggleWeapon, RequestPanel,
                    request => _saveSlotRequest = request, key => _bundleChoice.Choose(key, _mode, _newGameInitialized), _bundleChoice.StartUnderChoice, open => _interactions.SetMenuOpen(open), _quit.Request, _quit.Applied, () => _interactions.HoldsWorldOpen,
                    OpenJournal: () => WorldsUi?.OpenJournal(),
                    ReturnToTalk: () => _ = WorldsUi?.ReturnToTalk(),
                    SyncTalk: message => WorldsUi?.SyncDialogueOutcome(message),
                    OpenWagon: () => WorldsUi?.OpenWagon(),
                    CloseWagon: () => WorldsUi?.CloseWagon()),
                Presentation, InputRefusals, NoticeBoardPanel);
            InputReadout = new DaggerfallInputReadout(PlayerAttack, State.Actors, _guard, Casting, definitions, () => _appearance.DrawnHeld,
                () => State.WeaponDrawn, InputRefusals);                                                  // UiProjection
            SocialJournal = new DaggerfallSocialJournalProjection(
                definitions,
                State.Social,
                SocialConsequences,
                FeudSettlement,
                Introductions,
                State.Crime,
                State.Actors,
                State.Npcs,
                State.ActorLedger,
                questNames,
                () => _site.ActiveSite,
                () => _worldSocialSeed,
                () => checked((int)_time.Calendar.DayNumber),
                OfficeHolders,
                OfficeLedger,
                FeudVendetta.DescribeActiveVendetta);
            WorldsUi = new DaggerfallWorldsUiShells(_notebook, ActivationPanel, () => _dialogue, State.Containers, State.Inventory,
                definitions, State.ItemInstances, State.Encumbrance, State.Actors.Player, engine.Spatial, () => _spatial.Session,
                State.Quests, _questTexts, _time, SocialJournal,
                openBank: revision => EconomyPanels.OpenCurrentBank(revision),
                inventoryUi: _inventoryUi,
                lootUi: _lootUi,
                lootActions: _lootActions,
                currency: State.Currency,
                suppressInventory: () => State.RacialOverrides.Current?.SuppressInventory == true,
                equipmentMoves: _equipmentMoves,
                wagon: State.Wagon,
                transportAccess: TransportAccess);
            _persistence.SyncPackLayoutToDurable = () => WorldsUi.SyncPackLayoutToDurable();
            _persistence.ReloadPackLayout = () => WorldsUi.ReloadPackLayout();
            HudFrames = new DaggerfallHudFrames(_hud, State.Actors, Presentation, State.PlayerControl, Slots, _inventoryUi, EconomyPanels, _lootUi,
                _characterUi, definitions, CurrentTextContext, Options, _input.Controls, ActivationPanel, State.Swimming, State.Effects, State.Quests, _questTexts, _time,
                _notebook, State.Transport, State.Inventory, TransportAccess, State.Property, State.Wagon, DungeonText, _deathScreen, RestPanel,
                RoomRental, travelPanel, _site, EffectItemName, Cinematics, LocalMap, Law, CreateItemChoice, TeleportChoice, DispelChoice,
                IdentifyChoice, Spellbook, Detectors, _playerTime, _loading, _tutorial, Radial, Activation, () => DrawnArt,
                () => State.WeaponDrawn, () => _interactions.HoldsWorldOpen,
                InputReadout,
                () => OverlandParties.PartyPortraits(),
                NoticeBoardPanel,
                SocialJournal,
                SpeechBubbles,
                _tuning.Camera,
                WorldsUi);
            DaggerfallHeldWorkbench heldWorkbench = new(composition.HeldArt, tuning.Attacks, tuning.Viewmodel.Style, () => _appearance, () =>
            {
                if (!_inAdmittedUpdate && !_disposed) PublishPresentation();
            });                                                                                   // Developer
            _overlays = new DaggerfallDebugOverlays(engine, State.PlayerControl, _camera, _input, State.Actors, State.Npcs, State.Kit.Targeting,
                _roster, _senses, _enemyBehavior, _combat, PlayerAttack, _spatial, _sites, Activation, Entrance, () => _dialogue,
                tuning.LootInteraction.MaximumDistance, this);                                    // Developer
            DaggerfallSpatialInspection spatialInspection = new(engine, _spatial, _sites, State.PlayerControl, _input, State.Actors, Activation,
                () => _latestUpdateGeneration, () => _latestSimulationStep, _overlays, WildNavigation, IndoorNavigation);    // Developer
            _playtest = new DaggerfallPlaytestState(() => _mode, State.Actors, State.Effects, _combat, () => State.WeaponDrawn, PlayerAttack, _guard,
                State.Kit.AttackExecution, State.Kit.Targeting, () => _latestUpdateGeneration, () => _latestSimulationStep, State.Encumbrance,
                State.PlayerControl, _input, _camera, Presentation, Activation, ActivationPanel, _lootUi, _roster, _senses, _enemyBehavior, _reactions,
                tuning.LootInteraction.MaximumDistance, spatialInspection.PlayerFloorY);                // Developer
            DaggerfallDeveloperHold hold = new(() => _mode, State.Actors, State.PlayerControl,
                () => Enum.GetValues<DaggerfallInteractionScreen>().Where(screen => screen != DaggerfallInteractionScreen.Menu && _interactions.IsOpen(screen))
                    .Select(screen => screen.ToString()),
                Summoning, State.Quests, Law, DispelChoice, IdentifyChoice, CreateItemChoice, _openingCinematics, Cinematics);   // Developer
            DaggerfallDeveloperPlacement placement = new(hold, engine, _spatial, _sites, _site, State.PlayerControl, State.Actors, State.Npcs,
                definitions, Expedition, MapPosition, Activation, Entrance, _horizon, _time, () => _mode, Presentation, _nearbySpawn.Bring,
                local => _exterior.ProfilePosition(local), BuildingLanding);                                                    // Developer
            DaggerfallDeveloperScene scene = new(_time, seconds => { _ = AdvanceElapsedTime(seconds, idleFatigue: false); }, _horizon, _sites,
                LocalWeather, _weatherPresentation, State.PlayerControl, definitions, UseClassicArt, () => _hanging, LooseItems,
                _interiorLook, () => SyncWeatherContext());   // Developer
            DaggerfallDeveloperGrants grants = new(hold, definitions, _random, State.Actors, State.PlayerControl, EquipmentMoves,
                () => State.WeaponDrawn = true, State.Currency, State.SkillUses, State.LevelUps, State.Character, State.Transport, State.Inventory,
                State.Encumbrance, State.ItemInstances, _uniqueItems, State.RacialOverrides, _lycanthropy, _time, TransportAccess,
                ApplyTransportChange, _guard);                                                              // Developer
            DaggerfallPeopleStage peopleStage = new(State.Actors, id => Population.Walks(id), State.PlayerControl, (at, moving) => _placement.StandingAt(at, moving));   // Developer
            Action<string> warnPeople = message => engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                "daggerfall.people", "people.splat", message, string.Empty));   // Developer
            // The gsplat townspeople's clips ship in their own container; without it walkers draw their sprites, said once.
            if (composition.ArtReplacements?.SplatPeople is not null && composition.Animations is null)
                warnPeople($"{DaggerfallAnimations.ContainerName} is not installed, so the gsplat townspeople have no clips and walkers draw their sprites.");   // Developer
            // A look content names that the art set does not depict draws its wearers' sprites, said once.
            if (composition.ArtReplacements is { } lookArt
                && definitions.ActorCatalog.Looks.Where(look => !lookArt.Depicts(look)).Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } undepicted)
                warnPeople($"The art set does not depict look {string.Join(", ", undepicted)}, so actors wearing it draw their sprites.");   // Scene
            // One for both: an object passes from one to the other when a place's people get the numbers of a gone one's animals.
            SplatObjects splatObjects = new(() => _engine.Animation);                              // Developer
            RustyWorlds.Presentation.MotionBank? peopleMotionBank = composition.ArtReplacements?.MotionBank is { } motionBankFile
                ? RustyWorlds.Presentation.MotionBank.Open(engine, motionBankFile.Path)
                : null;                                                                            // Developer
            _people = new DaggerfallPeopleSwitch(composition.ArtReplacements?.SplatPeople, composition.Animations,
                splatObjects, () => _engine.Content, () => _engine.Graphics, _tuning.CivilianWander.MovementSpeedUnitsPerSecond, _tuning.SplatPeople,
                State.Actors, peopleStage, [.. definitions.Catalogs.Races.SelectMany(race => race.Townspeople.Values.SelectMany(archives => archives))],
                ActorLook,
                id => Population.Seed(id), () => DrawnArt is not null, warnPeople, peopleMotionBank);   // Developer
            _enemySplats = new DaggerfallEnemySplatSwitch(composition.ArtReplacements?.SplatEnemies, composition.Animations,
                splatObjects, () => _engine.Content, () => _engine.Graphics, _tuning.SplatPeople, _tuning.EnemyBehavior.ChaseSpeedUnitsPerSecond, () => DrawnArt is not null, warnPeople,
                new SplatFalls(() => _engine.Dynamics, () => _spatial.Session, _tuning.DeathFalls.Ragdoll,
                    _tuning.DeathFalls.StepsPerSecond, _tuning.DeathFalls.LongestFallSeconds, warnPeople),
                actor => State.Actors.TryGet(actor, out ActorState? body) && body.Actor.Has<DaggerfallRestedBody>(), _tuning.HitReactions,
                () => Options.Modesty,
                mobile => definitions.Mobiles.Mobiles.TryGetValue(mobile, out DaggerfallMobileDefinition? spectre) && spectre.Spectral,
                actor => State.Actors.TryGet(actor, out ActorState? standing) ? standing.Position.ToVector() : null);   // Developer
            _persistence.CorpseLay = _enemySplats.LaySave;                                       // Developer: a corpse keeps how its body lay
            _persistence.LayCorpse = _enemySplats.Lie;                                           // Developer
            _persistence.UnsettledLooseItems = LooseItems.CaptureUnsettled;                      // Items: falling piles resume falling after load
            _persistence.RestoreUnsettledLooseItems = LooseItems.RestoreUnsettled;               // Items
            DaggerfallActorInspection actorInspection = new(State.Actors, State.PlayerControl, _roster, _senses, _enemyBehavior, _enemyMagic,
                Casting, _combat, State.Effects, id => State.Actors.TryGet(id, out _) ? actorInventories.EquipmentFor(id).Read() : null, EffectiveActorTeam,
                () => _latestSimulationStep, _activities, definitions, State.Npcs, questNames, () => _worldSocialSeed,
                State.Social, SocialConsequences, Introductions, State.ActorLedger, () => _site.ActiveSite,
                GuardPosts, () => _sites.Projection.Inputs, ExteriorPlacementsFor, this,
                actor => AppendDamage(_vitality.ResolveQuestDeath(actor), DaggerfallDamageCause.Quest, 0));                // Developer
            // One object per module type: the Engine's catalogue binds an instance to the first type it matches.
            DebugCommands =
            [
                new PlaytestDebugModule(_playtest.ReadObservation, _playtest.InspectAction, _playtest.Actions, _playtest.InspectLook),
                new PlaytestTargetsDebugModule(_playtest.ReadTargets),
                new InteractionDebugModule(new WorldInteraction(new CurrentInteractionInspectionScene(spatialInspection.CreateInteractionInspection),
                    targetedUseEnabled: false)),
                new SpatialInspectionDebugModule(spatialInspection.ReadGrid, spatialInspection.ReadProbe, spatialInspection.ReadJumpPlan),
                new SpatialClearanceDebugModule(spatialInspection.ReadClearance),
                spatialInspection,
                _overlays,
                new InspectionTargetsDebugModule(engine.Graphics, _overlays.InspectionTargets),
                placement,
                scene,
                grants,
                _people,
                _enemySplats,
                peopleStage,
                actorInspection,
                InputReadout,
                heldWorkbench,
                new TunablesDebugModule(engine.ContentSource, heldWorkbench.Page, heldWorkbench.Choose),
                new DaggerfallExpeditionBandReadout(Expedition, OverlandParties, State.Actors, State.Npcs),
                new DaggerfallOverlandViewCommands(_overland),
                new DaggerfallWorldConditionCommands(WorldConditions, Scrutiny, NoticeBoard, WordSpread, CourierDispatches, CreatureClashes, State.PlayerControl, definitions, _site, () => _time.Calendar),
                new DaggerfallSocialInspection(definitions, _site, State.Actors, State.Npcs, State.ActorLedger, State.Social, SocialConsequences, Introductions, OfficeHolders, OfficeLedger, State.Crime, questNames, () => _worldSocialSeed, () => _time.Calendar,
                    resolveTownShelter: siteId => ResolveTownShelterAssignment(siteId),
                    evaluateExteriorSchedule: EvaluateExteriorPlacementSchedule,
                    exteriorPlacements: ExteriorPlacementsFor,
                    scheduleWeather: () => (LocalWeather.Current, ObserveScheduleWeatherElapsed()),
                    feudSettlement: FeudSettlement,
                    shopContinuity: ShopContinuity,
                    guardPosts: GuardPosts,
                    activeSiteProfile: () => _sites.Projection.Inputs,
                    activeCityGates: () => _sites.Projection.Inputs.CityGates,
                    handleHostilitySignal: HandleHostilitySignalCommand),
                new DaggerfallBoardInspection(() => PoliticalBoard, () => _time.Calendar, () => Expedition),
                new DaggerfallDeveloperQuests(QuestWork, State.Quests, State.Npcs, State.Actors, State.PlayerControl),
            ];                                                                                     // Developer
            ComposePlayerTime();
            _roster.BindScheduleStaticSuppression(SuppressedStaticSlotsFor);
            if (restore is not null)
                _persistence.Restore(restore, _sites, _roster, _encounters, _heldEnchantments,
                    snapshot => DungeonText.Restore(snapshot, () => DungeonActions.ActiveActions, CurrentTextContext),
                    activeProfile => ReconcileInteriorScheduledVisitors(activeProfile, _appearance));
            CarriedLight.Restore();
            foreach (var spell in definitions.Magic.Spells.Values.Where(spell => spell.IsCustom))
                if (Casting.AvailableSpellCost(actors.Player.DurableId, spell.Key) is null)
                    throw new ArgumentException($"Custom spell '{spell.Key}' contains an unavailable compiled construction effect or combination.");
            if (saved?.ReadySpell is { } readyKey) Casting.RestoreReadySpell(readyKey);
            ExpireConjuredItems();
            if (restore is null)
            {
                _roster.MaterializeStaticNpcs(inputs);
                ReconcileInteriorScheduledVisitors(inputs, _appearance);
            }
            _sites.Load(saved?.ExteriorResidency, saved?.ExteriorLocationResidency);
            // Treasure and dungeon enemies are placed on the floor under their markers, so the site's
            // collision must be admitted first: before it, a ground probe meets nothing and they float.
            // The start site's actors were built before it; those not restored to a saved pose settle on it now (#11459). A
            // saved actor, authored or spawned, alive or defeated, keeps the pose it was saved in.
            HashSet<long> restoredPoses = [.. actorSaves?.Actors.Select(save => save.EntityId) ?? [],
                .. actorSaves?.DynamicActors.Select(save => save.EntityId) ?? []];
            _roster.SettlePlaced(assembled.Definitions.Keys.Where(id => !restoredPoses.Contains(id)));
            ReconcilePropertyContainers();
            // A new game arrives at its start site's start like any other arrival; a restore resumes its saved pose.
            if (restore is null) _exterior.StandArrivingPlayer();
            // Registry positions are profile coordinates; project NPCs and the civilian population
            // only once the save is restored and the saved origin admitted, so dialogue and the
            // first snapshot share its frame and no restored presence is decided from the start pose.
            ReconcileNpcProjection(immediate: true);
            _itemCastTriggers.Refresh();
            ApplyOptions();
            _interiorLook.WarmSite(
                _sites.Projection.Inputs,
                _sites.Projection.Appearance,
                State.PlayerControl.Position?.ToVector() ?? Vector3.Zero,
                _site.ActiveSite?.DungeonType,
                Options.InteriorExtrude,
                Options.InteriorExtrudeTuning,
                Options.ExteriorExtrude);
        }
        catch (Exception constructionFailure)
        {
            List<Exception> failures = [constructionFailure];
            try { DisposeAll(partiallyConstructed); }
            catch (Exception cleanupFailure) { failures.Add(cleanupFailure); }
            try { _sites?.Exterior.RetireExteriorAppearance(); }
            catch (Exception cleanupFailure) { failures.Add(cleanupFailure); }
            if (failures.Count == 1) throw;
            throw new AggregateException(failures);
        }
    }

    /// <summary>
    /// Builds the conversation for the active site with what it asks of the other domains, synchronizes its world news,
    /// and answers the owner of activating a person over it. Activation rebuilds it with each site.
    /// </summary>
    private IDaggerfallNpcActivationOwner ComposeDialogue()
    {
        _dialogue = new DaggerfallDialogueService(
            State.Npcs,
            State.Actors,
            State.Social,
            State.SkillUses,
            State.Actors.Player.Stats,
            _definitions,
            _random,
            () => _site.ActiveSite,
            () => State.Character.Identity,
            view => _activationPresentation.SetDialogue(view),
            message => Presentation.SetOutcome(message), DialogueDirections.SelectedBuilding, State.Quests.IsNpcMuted, State.Quests.QuestContacts,
            resolveDirection: DialogueDirections.Resolve,
            directionDirectory: DialogueDirections.Directory,
            questTopics: npcId => [.. State.Quests.DialogueTopics(npcId).Select(topic => new DaggerfallDialogueTopicOption(topic.Id, topic.Label))],
            questRumorCount: () => State.Quests.DialogueRumors().Count,
            resolveQuestRumor: index => State.Quests.ResolveDialogueRumor(State.Quests.DialogueRumors()[index]),
            resolveQuestTopic: ResolveQuestTopic,
            calendar: () => _time.Calendar,
            workAvailable: npc => QuestWork.HasWork(npc), offerWork: provider => QuestWork.Offer(provider),
            readVariable: address => State.Variables.Read(address),
            templeService: (npc, topic, amount) => State.TempleServices.Resolve(npc, CurrentInteriorBuilding(), topic switch
            {
                DaggerfallDialogueTopic.Donate => true,
                DaggerfallDialogueTopic.Cure => false,
                _ => throw new ArgumentOutOfRangeException(nameof(topic), topic, "This dialogue topic is not a temple service."),
            }, amount),
            guildService: (npc, topic, key) => GuildProviders.Resolve(npc, CurrentInteriorBuilding(), topic, key),
            guildWelcome: npc => GuildProviders.Benefits(npc, CurrentInteriorBuilding()),
            currentText: CurrentTextContext,
            activeProfile: () => _sites.ActiveProfile,
            discloseDirection: DialogueDirections.Disclose,
            dialogueWorld: State.DialogueWorld, suppressTalk: () => State.RacialOverrides.Current?.SuppressTalk == true,
            issueReferral: (site, npc) => new DaggerfallSlotReferralPolicy(_definitions, State.ActorLedger)
                .TryIssuePreVisitReferral(site, npc, State.Social.ResolveNpcReactionFactionId(npc), checked((int)_time.Calendar.DayNumber))?.Message,
            partyHireTopics: npc => PartyHire.TopicsFor(npc),
            partyHireService: (npc, topic) => PartyHire.Resolve(npc, topic),
            introductionAccess: npc => Introductions.AssessAccess(npc),
            introductionTargets: (npc, site) => Introductions.ListIntroductionTargets(npc, site),
            requestIntroduction: (npc, targetId, site) => Introductions.TryIssueIntroduction(npc, targetId, site),
            canCurryFavour: npc => Introductions.CanCurryFavourToday(npc),
            curryFavour: (npc, polite, blunt) => Introductions.TryCurryFavour(npc, polite, blunt),
            worldConditions: WorldConditions,
            readNoticeBoard: site => DaggerfallNoticeBoard.FormatBoardText(NoticeBoard.BuildForSite(site, _time.Calendar.MinuteNumber)),
            evaluateGateScrutiny: Scrutiny.EvaluateGateScrutiny,
            wordSpread: WordSpread,
            courierDispatches: CourierDispatches,
            officeHolders: OfficeHolders,
            officeLedger: OfficeLedger,
            actorLedger: State.ActorLedger,
            findSite: id => _site.TryFind(id, out DaggerfallSiteRecord rec) ? rec : null,
            restoreExile: (npc, exile) => DaggerfallExileDialogue.EvaluateAndRestore(
                npc, exile, OfficeLedger, State.Social, State.Crime, _definitions,
                () => State.Currency.Read().Gold,
                cost => State.Currency.TrySpendGold(cost),
                (actorId, delta) => Introductions.AdjustActorDisposition(actorId, delta),
                State.Character.Identity.Name,
                checked((int)_time.Calendar.DayNumber),
                _time.Calendar.MinuteNumber),
            denounceTargets: (speaker, site) => DaggerfallExileDialogue.ListDenounceTargets(
                speaker, site, OfficeLedger, OfficeHolders, WorldConditions, State.Crime, _definitions,
                checked((int)_time.Calendar.DayNumber), State.Npcs, State.Actors, State.ActorLedger),
            denounceOfficeHolder: (speaker, targetId, site) => DaggerfallExileDialogue.EvaluateAndDenounce(
                speaker, targetId, site, OfficeLedger, OfficeHolders, WorldConditions, State.Social, State.Crime, Law, _definitions,
                checked((int)_time.Calendar.DayNumber), State.Npcs, State.Actors, State.ActorLedger),
            convoyGuardOffers: ConvoyGuardOffers,
            takeConvoyGuard: TakeConvoyGuard,
            isVouchUsable: vouch => Introductions.IsVouchUsable(vouch),
            noticeBounties: NoticeBounties,
            officeAllegiance: OfficeAllegiance,
            wakeSleepingResident: actorId => HomeNightRoutine.WakeForInteraction(
                actorId, _sites.Projection.Inputs, _sites.Projection.Lighting, _appearance, _time.Calendar.Sky),
            feudSettlement: FeudSettlement,
            socialConsequences: SocialConsequences,
            shopContinuity: ShopContinuity);
        _dialogue.SynchronizeWorldState();
        return new DaggerfallPersonActivationOwner(_dialogue, State.Actors, Crimes.IsPickpocketTarget, Crimes.Pickpocket, Law.IsGuard, SurrenderToGuard, id => State.Npcs.IsGameplayActive(id) && State.Quests.IsClickableActor(id),
            id => State.RacialOverrides.Current?.SuppressTalk != true && State.Quests.ActorClicked(id), _sight.PersonHeight, FaceSpeaker,
            id => DaggerfallActorDisplayName.For(id, State.Npcs, DefinitionsByActor, _definitions.Mobiles, _definitions.ActorCatalog));
    }

    private (string Text, IReadOnlyList<string> Diagnostics)? ResolveQuestTopic(long npcId, string topicId)
    {
        return State.Quests.TryResolveDialogueTopic(npcId, topicId,
            out string? text, out IReadOnlyList<string> diagnostics)
            ? (text!, diagnostics) : null;
    }

    private bool CanOfferOfficeQuest(DaggerfallQuestSourceDefinition source)
    {
        if (_site.Region is not int region)
            return true;
        foreach (DaggerfallQuestResourceDefinition resource in _definitions.QuestSources.Resources)
        {
            if (resource.SourceFile != source.SourceFile || resource.Kind != "person" || resource.Person?.Office is not { Length: > 0 } office)
                continue;
            if (office.Equals("Province", StringComparison.OrdinalIgnoreCase))
            {
                if (OfficeHolders.ResolveRegionalRuler(region) is not { HasLivingHolder: true })
                    return false;
            }
            else if (office.Equals("ExiledProvince", StringComparison.OrdinalIgnoreCase))
            {
                if (!OfficeHolders.TryResolveExiledRegionalRuler(region, out _))
                    return false;
            }
        }
        return true;
    }

    private bool ResolveQuestExileRestore(DaggerfallQuestOfficeAction action, int day, long minute)
    {
        if (action.TargetActorId is long actorId && actorId > 0)
            return OfficeLedger.RestoreExile(actorId, DaggerfallOfficeChangeCause.Quest, day, "was restored to office", minute) is not null;
        if (action.TargetFactionId is int factionId && factionId > 0)
        {
            DaggerfallOfficeExileSave? matched = OfficeLedger.Exiles.FirstOrDefault(e =>
                e.OfficeFactionId == factionId
                || (e.CastId is { Length: > 0 } cid
                    && _definitions.TryGetCastOrNoble(cid, out DaggerfallCastIndividualDefinition? c)
                    && c is not null
                    && c.FactionId == factionId));
            if (matched is not null)
                return OfficeLedger.RestoreExile(matched.ActorId, DaggerfallOfficeChangeCause.Quest, day, "was restored to office", minute) is not null;
        }
        return false;
    }

    // A wielded item's template and metal, which choose how the 3D first-person art draws it.
    private (int? Template, string Metal, bool Enchanted) HeldItem(KitUniqueInventoryItem item)
    {
        DaggerfallItemDefinition definition = _definitions.RequireItem(new DaggerfallItemId(item.Definition.Value));
        var metadata = _inventoryUi.EquippedMetadata(item.EntityId);
        return (_definitions.SourceTemplateFor(definition)?.Index, metadata?.Material ?? definition.Weapon?.Material ?? DaggerfallHeldDrawing.Steel, metadata?.HasEnchantment == true);
    }

    // The shield worn on the off arm: its template and metal, which the 3D first-person art draws it by.
    private (int Template, string Metal)? HeldShield(EquipmentRead equipment)
    {
        foreach (WorldRpg.Kit.Inventory.EquipmentAssignment assignment in equipment.Assignments)
        {
            if (assignment.Slot.Value != "left-hand") continue;
            DaggerfallItemDefinition definition = _definitions.RequireItem(new DaggerfallItemId(assignment.Item.Definition.Value));
            if (definition.Shield is not null && _definitions.SourceTemplateFor(definition) is { } template)
                return (template.Index, _inventoryUi.EquippedMetadata(assignment.Item.EntityId)?.Material ?? definition.Armor?.Material ?? DaggerfallHeldDrawing.Steel);
        }
        return null;
    }

    // The arm set the 3D first-person art draws: the player's gender, and the heaviest armour on the arms.
    private string HeldArms(DaggerfallHeldArt art, EquipmentRead equipment)
    {
        if (State.RacialOverrides.Current is { State.BeastForm: true } form) return art.Arms(form.State.Kind);
        List<string> worn = [];
        foreach (WorldRpg.Kit.Inventory.EquipmentAssignment assignment in equipment.Assignments)
        {
            if (!DaggerfallArmWearPolicy.Slots.Contains(assignment.Slot.Value)) continue;
            DaggerfallItemDefinition definition = _definitions.RequireItem(new DaggerfallItemId(assignment.Item.Definition.Value));
            if ((_inventoryUi.EquippedMetadata(assignment.Item.EntityId)?.Material ?? definition.Armor?.Material) is { } material) worn.Add(material);
        }
        return art.Arms(State.Character.Identity.Gender, DaggerfallArmWearPolicy.Heaviest(worn));
    }

    private readonly Dictionary<DaggerfallSiteId, IReadOnlyList<DaggerfallNoticeSheet>> _noticeSheets = [];
    private readonly Dictionary<int, IReadOnlyList<(DaggerfallTownDressingKind Kind, int Severity)>> _townDressingOut = [];
    private long _townShowsMinute = -1;

    /// <summary>Forgets what the towns' notice boards and street dressing show, to read again at the next draw.</summary>
    private void ForgetTownShows()
    {
        _noticeSheets.Clear();
        _townDressingOut.Clear();
    }

    /// <summary>Forgets what the towns show once a game minute has passed since it was read.</summary>
    private void ForgetStaleTownShows()
    {
        long minute = _time.Calendar.MinuteNumber;
        if (minute == _townShowsMinute) return;
        ForgetTownShows();
        _townShowsMinute = minute;
    }

    /// <summary>
    /// The street dressing <paramref name="region"/>'s towns put out (#11169), read with the notice boards' sheets: each
    /// game minute, and at once when the world's conditions change. The same answer is handed back until then.
    /// </summary>
    private IReadOnlyList<(DaggerfallTownDressingKind Kind, int Severity)> TownDressingOut(int region)
    {
        ForgetStaleTownShows();
        if (!_townDressingOut.TryGetValue(region, out IReadOnlyList<(DaggerfallTownDressingKind Kind, int Severity)>? dressing))
            _townDressingOut[region] = dressing = TownDressing.For(region);
        return dressing;
    }

    /// <summary>
    /// The sheets <paramref name="site"/>'s notice boards show: one for each posting, a wanted poster for a bounty, a
    /// decree for a decree or an office's news, a plain notice for the rest. A board's postings take milliseconds to
    /// assemble, too long for every frame, so they are read again each game minute, which brings in arriving word, the
    /// law and the couriers, and at once when the world's conditions or an office change.
    /// </summary>
    private IReadOnlyList<DaggerfallNoticeSheet> NoticeSheets(DaggerfallSiteId site)
    {
        ForgetStaleTownShows();
        if (_noticeSheets.TryGetValue(site, out IReadOnlyList<DaggerfallNoticeSheet>? cached)) return cached;
        IReadOnlyList<DaggerfallNoticeSheet> sheets = NoticeBoard is not null && _site.TryFind(site, out DaggerfallSiteRecord record)
            ? [.. NoticeBoard.BuildForSite(record, _time.Calendar.MinuteNumber).Entries.Select(entry => entry.Kind switch
            {
                DaggerfallNoticeEntryKind.Bounty => DaggerfallNoticeSheet.Bounty,
                DaggerfallNoticeEntryKind.Decree or DaggerfallNoticeEntryKind.OfficeNotice => DaggerfallNoticeSheet.Decree,
                _ => DaggerfallNoticeSheet.Notice,
            })]
            : [];
        _noticeSheets[site] = sheets;
        return sheets;
    }

    /// <summary>The session's actors from construction on: the first site appearance draws them before <see cref="State"/> holds them.</summary>
    private readonly ActorsState _lookedActors;

    /// <summary>An actor's look: the art record its render component names, or null.</summary>
    private string? ActorLook(long id) =>
        _lookedActors.TryGet(id, out ActorState? actor) && actor.Actor.TryGet<ActorRenderComponent>(out ActorRenderComponent? render) ? render.Spec.LookId : null;

    /// <summary>Binds live session policy once whenever a site appearance is created.</summary>
    private void ConfigureSiteAppearance(DaggerfallSiteAppearance appearance)
    {
        appearance.UseEnemyAudibleRange(() => EnemyAudibleRange);
        appearance.UsePlayerVampireGender(() => State.RacialOverrides.Current?.IsVampire == true ? State.Character.Identity.Gender == DaggerfallCharacterGender.Female : null);
        appearance.UsePlayerRide(() => (State.Transport.Mode, new Vector2(State.PlayerControl.Motion.ControlledVelocity.X, State.PlayerControl.Motion.ControlledVelocity.Z).Length(), State.PlayerControl.PitchRadians, State.Transport.Ride.TurnFrom(State.PlayerControl.YawRadians)));
        appearance.UseHeldDoing(() => PlayerAttack?.Clock.Doing);
        appearance.UseViewLight(_engine.Tween, _viewLight);
        appearance.UsePlayerBeastForm(() => State.RacialOverrides.Current is { State.BeastForm: true } form ? form.State.Kind : null);
        appearance.UsePeopleRigs(() => _people);
        appearance.UseEnemySplats(() => _enemySplats, _tuning.SplatPeople.Spectral!.Wreath);
        appearance.UseLooks(ActorLook);
        appearance.UseNatureField(record => _horizon.GrowsPlaced(record));
        appearance.UseOpenGround(point => _grounding.TerrainHeight(WorldPoint.From(point)));
        if (_tuning.Viewmodel.Style != DaggerfallViewmodelStyle.Classic && _composition.HeldArt is { } art)
            appearance.UseHeldArt(_engine, art, _tuning.Viewmodel.Style, _composition.ArtReplacements?.Tints ?? new Dictionary<string, DaggerfallDyeTint>(), HeldItem, HeldShield, equipment => HeldArms(art, equipment));
        appearance.UseSurfaceRelief(_tuning.SurfaceRelief, () => Options.SurfaceRelief);
        // A town's notice boards show a sheet for each posting it has now, in the art pack's wood and parchment (#11138).
        appearance.UseNoticeBoards(_composition.ArtReplacements?.NoticeBoard, _composition.ArtReplacements?.Surfaces
            ?? new Dictionary<(int Archive, int Record), DaggerfallArtSurface>(), NoticeSheets);
        // A town's streets are dressed for its region's festival, prosperity, unrest or witch hunt (#11169).
        appearance.UseTownDressing(_composition.ArtReplacements?.TownDressing ?? [], TownDressingOut);
        // A town's banners show the arms its region shows now: its liege's, or its own (#11144).
        if (_composition.ArtReplacements is { } heraldry)
            appearance.UseBanners(heraldry.Heraldry, region => RealmArms.Of(region)?.Id);
        if (_composition.ArtReplacements is { } refreshed)
            appearance.UseEffectArt(_engine.Presentation, _engine.Animation, refreshed, () => DrawnArt is not null,
                message => _engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                    "daggerfall.hanging", "hanging.rig", message, string.Empty)));
    }

    /// <summary>
    /// Composes activation over the site now active: Dialogue's people first, then the corpse, door, portal and pile
    /// owners in a new module handed to <see cref="Activation"/>, so each site starts in Grab. Composition calls it
    /// once and every site change again.
    /// </summary>
    private void ComposeActivation(IEngineContext engine, DaggerfallLootInteractionTuning reach)
    {
        ArgumentNullException.ThrowIfNull(engine);
        NoticeBoardPanel.Close();
        IDaggerfallNpcActivationOwner people = ComposeDialogue();
        DaggerfallDoorActivationOwner door;
        DaggerfallActivationModule module = new(
            engine.Perception,
            _spatial,
            State.Actors.Entities,
            reach,
            new DaggerfallActivationContributions(
                new DaggerfallCorpseActivationOwner(() => _corpseLoot.Corpses.Keys,
                    id => DaggerfallActorDisplayName.For(id, State.Npcs, DefinitionsByActor, _definitions.Mobiles, _definitions.ActorCatalog),
                    State.Actors, _sight.Corpse, actor => _lootActions.OpenCorpse(actor)),
                door = new DaggerfallDoorActivationOwner(_doors, DungeonActions.TriggerDoor, ForceLock, id => _doorSpells.Activate(_doors, id),
                    (door, force) => EnterExteriorBuilding(door, force, skipGreeting: false),
                    door => Entrance.Door(_doors, door, _activeProfileKey.Site), door => Entrance.Name(_doors, door, _activeProfileKey.Site),
                    Locks.DescribeDifficulty, door => Entrance.Discover(_doors, door, _activeProfileKey.Site), door => Entrance.IsOpening(door)),
                new DaggerfallPortalActivationOwner(_sites.Projection.Portals,
                    logicalProfile => (_sites.Profiles ?? throw new InvalidOperationException("Site profiles have not been admitted."))
                        .RequireLogicalKey(logicalProfile),
                    EnterPortal),
                new DaggerfallGroundActivationOwner(() => _groundContainers.All.Values, PropertyLoot.InteractionPoint, id => _lootActions.OpenGround(id)),
                npc: people,
                noticeBoard: new DaggerfallNoticeBoardActivationOwner(_sites.Projection.NoticeBoards, label => NoticeBoardPanel.Open(label))),
            _sight.ActorOccluders,
            (float)_tuning.Camera.EyeHeight,
            message => engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                "daggerfall.activation", "activation.sight", message, string.Empty)));
        Activation.Use(module, door);
    }

    /// <summary>Who needs exterior ground beside the player: active combatants who have its ground plane.</summary>
    private IEnumerable<Vector3> GroundWalkers() => State.Actors.All
        .Where(actor => actor.DurableId != DaggerfallActorIdentity.PlayerEntityId && !actor.IsDefeated
            && actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm) && harm.IsCombatant)
        .Select(actor => actor.Position.ToVector());

    /// <summary>
    /// The capsule an actor of this definition stands and walks in: its template's body, shrunk only
    /// (DaggerfallActorCapsule), or the shared controller's for one with no body of its own.
    /// </summary>
    /// <summary>The actor definition an overland clash's rival of this mobile spawns as, or null for none.</summary>
    private string? ClashRival(int mobileId) => _definitions.Actors.Values
        .Where(actor => actor.MobileId == mobileId)
        .OrderBy(actor => actor.Id.Value, StringComparer.Ordinal)
        .FirstOrDefault()?.Id.Value;

    /// <summary>How far an actor's body reaches about its feet across the floor: its authored body's, else the shared capsule's.</summary>
    private float BodyRadius(DaggerfallActorDefinition? actor) => actor?.Capabilities.Body is { } body
        ? MathF.Min(body.HalfWidth, body.HalfDepth) : _spatial.CurrentController.Shape.Radius;

    /// <summary>
    /// An actor's body as Rusty Worlds' walking knows it: others keep clear of all of the authored body, walls and doorways stop
    /// the capsule it walks in, and it is as tall as that capsule, so a giant isn't stopped at every lintel.
    /// </summary>
    private BodySize WalkBody(DaggerfallActorDefinition? actor)
    {
        CharacterShapeConfig capsule = BodyCapsule(actor) ?? _spatial.CurrentController.Shape;
        float radius = BodyRadius(actor);
        return new(radius, capsule.StandingHeight) { WalksIn = capsule.Radius < radius ? capsule.Radius : null };
    }

    /// <summary>The player as others walk round them: their capsule as it stands or crouches, its feet under the centre their position names.</summary>
    private Walker PlayerWalker()
    {
        CharacterShapeConfig shape = _spatial.CurrentController.Shape;
        float height = State.PlayerControl.Motion.Stance == CharacterStance.Crouched ? shape.CrouchedHeight : shape.StandingHeight;
        return new(checked((ulong)State.Actors.Player.DurableId), State.PlayerControl.Position!.Value.ToVector() - Vector3.UnitY * (height * .5F + shape.ContactSkin),
            0F, new(shape.Radius, height));
    }

    private CharacterShapeConfig? BodyCapsule(DaggerfallActorDefinition? actor) =>
        DaggerfallActorCapsule.For(actor?.Capabilities.Body, _spatial.CurrentController.Shape);

    private DaggerfallHostileStandingSnapshot ReadHostileStanding(int region)
    {
        bool wantedOrBanished = LegalServices.IsWantedOrBanished(region);
        List<DaggerfallHostileFactionStanding> hostileGuilds = [];
        foreach (DaggerfallConcreteGuildDefinition guild in DaggerfallConcreteGuildCatalog.All)
        {
            int rep = State.Social.FactionReputation(guild.FactionId);
            if (rep > DaggerfallHostileOverlandBands.GuildHitSquadThreshold) continue;
            int mobile = guild.Kind switch
            {
                DaggerfallConcreteGuildKind.DarkBrotherhood => 139,
                DaggerfallConcreteGuildKind.Thieves => 138,
                DaggerfallConcreteGuildKind.Mages => 130,
                DaggerfallConcreteGuildKind.KnightlyOrder => 145,
                DaggerfallConcreteGuildKind.Fighters => 144,
                _ => 129,
            };
            hostileGuilds.Add(new(guild.FactionId, guild.DisplayName, rep, mobile));
        }
        List<DaggerfallHostileFactionStanding> hostileCourts = [];
        foreach (DaggerfallFactionDefinition faction in _definitions.Factions.Factions.Values)
        {
            if (faction.Region != region || faction.Type is not (1 or 14)) continue;
            int rep = State.Social.FactionReputation(faction.Id);
            if (rep <= DaggerfallHostileOverlandBands.RivalPatrolThreshold)
                hostileCourts.Add(new(faction.Id, faction.Name, rep, 145));
        }
        IReadOnlyList<DaggerfallHostileVendettaStanding>? hostileVendettas =
            FeudVendetta?.ResolveOverlandVendettas(region, _site.ActiveSite);
        return new(wantedOrBanished, hostileGuilds, hostileCourts, hostileVendettas);
    }

    private bool HasWatchOrRulerVouch(DaggerfallSiteRecord? site)
    {
        if (site is null || OfficeHolders is null || OfficeLedger is null)
            return false;
        // A watch answering to the player's own seat lets them through as if vouched for (#11127).
        if (OfficeAllegiance?.Watch(site) == DaggerfallOfficeStanding.Member)
            return true;
        long? rulerId = OfficeHolders.ResolveRegionalRuler(site.Id.Region)?.ActorId;
        long? captainId = OfficeLedger.ResolveWatchCaptain(site).HolderActorId;
        if (rulerId is null && captainId is null)
            return false;
        foreach (ActorLedgerEntry entry in State.ActorLedger.All)
        {
            if (entry.Social?.Vouches is not { Length: > 0 } vouches)
                continue;
            foreach (ActorVouchRecord vouch in vouches)
            {
                if (Introductions is not null && !Introductions.IsVouchUsable(vouch, site))
                    continue;
                if ((rulerId is long r && entry.DurableId == r) || (captainId is long c && entry.DurableId == c))
                    return true;
                if ((rulerId is long r2 && vouch.ReferrerDurableId == r2)
                    || (captainId is long c2 && vouch.ReferrerDurableId == c2))
                    return true;
            }
        }
        return false;
    }

    private bool TryConsumePlayerHealingDraught(DaggerfallDefinitions definitions)
    {
        InventoryView view = State.Inventory.Read();
        foreach (InventoryStack stack in view.Stacks)
        {
            if (definitions.RequireItem(new DaggerfallItemId(stack.Definition.Value)).Template?.Index != 83)
                continue;
            if (!State.ItemInstances.ContainsStack(DaggerfallItemOwner.Player, stack.Id))
                continue;
            DaggerfallItemInstanceMetadata meta = State.ItemInstances.RequireStack(DaggerfallItemOwner.Player, stack.Id);
            if (!IsHealingPotionMetadata(definitions, meta))
                continue;
            InventoryMutationReceipt receipt = State.Inventory.Consume(new InventoryConsume(stack.Id, 1));
            if (receipt.AfterQuantity == 0)
                State.ItemInstances.RemoveStack(DaggerfallItemOwner.Player, stack.Id);
            return true;
        }
        foreach (Rusty.Engine.Mechanics.UniqueInventoryItem item in view.UniqueItems)
        {
            if (definitions.RequireItem(new DaggerfallItemId(item.Definition.Value)).Template?.Index != 83)
                continue;
            DurableIdentityReference identity = State.Inventory.Entities.IdentityOf(item.Entity);
            if (!State.ItemInstances.ContainsUnique(identity.Value))
                continue;
            DaggerfallItemInstanceMetadata meta = State.ItemInstances.RequireUnique(identity.Value);
            if (!IsHealingPotionMetadata(definitions, meta))
                continue;
            _ = State.Inventory.Destroy(new WorldRpg.Kit.Inventory.UniqueInventoryItem(item.Entity.Value, new InventoryItemId(item.Definition.Value)));
            State.Inventory.Entities.Destroy(identity);
            State.ItemInstances.RemoveUnique(identity.Value);
            UniqueItemAllocator.Remove(identity);
            return true;
        }
        return false;
    }

    private static bool IsHealingPotionMetadata(DaggerfallDefinitions definitions, DaggerfallItemInstanceMetadata? metadata) =>
        metadata?.PotionRecipeKey is int recipeKey
        && definitions.Magic.PotionRecipes.TryGetValue(recipeKey, out DaggerfallPotionRecipeDefinition? recipe)
        && recipe.Effects.Any(effect => string.Equals(effect.Key, "heal-health", StringComparison.Ordinal));

    private static DaggerfallSiteId? ToSiteId(DaggerfallSiteIdSave? id) => id?.Require();
}
