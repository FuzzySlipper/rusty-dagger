using System.Collections.ObjectModel;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.Policies;

namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>Daggerfall-owned identities. Their string forms cross into Mechanics only at the named Engine edge.</summary>
internal readonly record struct DaggerfallActorId(string Value);
internal readonly record struct DaggerfallItemId(string Value);
internal readonly record struct DaggerfallEquipmentSlotId(string Value);
internal readonly record struct DaggerfallStatId(string Value);
internal readonly record struct DaggerfallTrackId(string Value);
internal readonly record struct DaggerfallActionId(string Value);

internal static class DaggerfallActorIdentity
{
    // The compiled session reserves this identity for the authored player.
    internal const long PlayerEntityId = 1;
}

/// <summary>Published actor kinds plus the explicit runtime civilian binding.</summary>
internal static class DaggerfallActorKinds
{
    internal const string Player = "player";
    internal const string Monster = "monster";
    internal const string EnemyClass = "enemy-class";
    internal const string Civilian = "civilian";
    internal const string StaticNpc = "static-npc";
}

/// <summary>Pack skill keys shared across formulas, in pack vocabulary spelling.</summary>
internal static class DaggerfallSkills
{
    internal const string Lockpicking = "lockpicking";
    internal const string Stealth = "stealth";
    internal const string Etiquette = "etiquette";
    internal const string Streetwise = "streetwise";
    internal const string Orcish = "orcish";
    internal const string Harpy = "harpy";
    internal const string Giantish = "giantish";
    internal const string Dragonish = "dragonish";
    internal const string Nymph = "nymph";
    internal const string Daedric = "daedric";
    internal const string Spriggan = "spriggan";
    internal const string Centaurian = "centaurian";
    internal const string Impish = "impish";
    internal const string ShortBlade = "short-blade";
    internal const string LongBlade = "long-blade";
    internal const string Axe = "axe";
    internal const string BluntWeapon = "blunt-weapon";
    internal const string Archery = "archery";
    internal const string HandToHand = "hand-to-hand";
    internal const string Backstabbing = "backstabbing";
}

internal static class DaggerfallMechanicsIds
{
    internal static readonly DaggerfallStatId Strength = new("strength");
    internal static readonly DaggerfallStatId Intelligence = new("intelligence");
    internal static readonly DaggerfallStatId Willpower = new("willpower");
    internal static readonly DaggerfallStatId Agility = new("agility");
    internal static readonly DaggerfallStatId Endurance = new("endurance");
    internal static readonly DaggerfallStatId Personality = new("personality");
    internal static readonly DaggerfallStatId Speed = new("speed");
    internal static readonly DaggerfallStatId Luck = new("luck");
    internal static readonly DaggerfallStatId[] Attributes =
        [Strength, Intelligence, Willpower, Agility, Endurance, Personality, Speed, Luck];
    internal static readonly DaggerfallStatId Reflexes = new("reflexes");
    internal static readonly DaggerfallStatId ResistanceFire = new("resistance-fire");
    internal static readonly DaggerfallStatId ResistanceFrost = new("resistance-frost");
    internal static readonly DaggerfallStatId ResistanceDiseaseOrPoison = new("resistance-disease-or-poison");
    internal static readonly DaggerfallStatId ResistanceShock = new("resistance-shock");
    internal static readonly DaggerfallStatId ResistanceMagic = new("resistance-magic");
    internal static readonly DaggerfallStatId ImmunityParalysis = new("immunity-paralysis");
    internal static readonly DaggerfallStatId ImmunityDisease = new("immunity-disease");
    internal static readonly DaggerfallStatId Dodging = new("dodging");
    internal static readonly DaggerfallStatId Running = new("running");
    internal static readonly DaggerfallStatId Jumping = new("jumping");
    internal static readonly DaggerfallStatId Climbing = new("climbing");
    internal static readonly DaggerfallStatId LongBlade = new("long-blade");
    internal static readonly DaggerfallStatId HandToHand = new("hand-to-hand");
    internal static readonly DaggerfallStatId HealthMaximum = new("health-maximum");
    internal static readonly DaggerfallStatId FatigueMaximum = new("fatigue-maximum");
    internal static readonly DaggerfallStatId StaminaMaximum = new("stamina-maximum");
    internal static readonly DaggerfallStatId MagickaMaximum = new("magicka-maximum");
    internal static readonly DaggerfallTrackId Health = new("health");
    internal static readonly DaggerfallTrackId Fatigue = new("fatigue");
    internal static readonly DaggerfallTrackId Stamina = new("stamina");
    internal static readonly DaggerfallTrackId Magicka = new("magicka");
    internal static readonly DaggerfallTrackId PhysicalDamage = new("physical");
}

internal sealed class DaggerfallStatBases(IReadOnlyDictionary<DaggerfallStatId, int> values)
{
    internal IReadOnlyDictionary<DaggerfallStatId, int> Values { get; } = new ReadOnlyDictionary<DaggerfallStatId, int>(values.ToDictionary());
    internal int this[DaggerfallStatId id] => Values.TryGetValue(id, out int value) ? value : 0;
    internal int Strength => this[DaggerfallMechanicsIds.Strength];
    internal int Intelligence => this[DaggerfallMechanicsIds.Intelligence];
    internal int Endurance => this[DaggerfallMechanicsIds.Endurance];
}

/// <summary>Product policy for turning authored Daggerfall bases into track maxima and initial values.</summary>
internal sealed record DaggerfallVitalValues(int HealthMaximum, int FatigueMaximum, int MagickaMaximum);

internal sealed record DaggerfallVitalRange(int Minimum, int Maximum);
internal sealed record DaggerfallCombatProfile(DaggerfallTrackId Health, DaggerfallTrackId? AttackCost);
internal sealed record DaggerfallAttackRange(int MinimumDamage, int MaximumDamage);
internal sealed record DaggerfallAttackDefinition(string Skill, int MinimumDamage, int MaximumDamage, double CooldownSeconds, string? Material = null, int DamageBonus = 0, double? Reach = null);
internal sealed record DaggerfallRewardPolicy(int ExperienceReward);
internal sealed record DaggerfallLoadoutEntry(DaggerfallItemId ItemId, ulong Quantity, ulong? UniqueEntityId, DaggerfallEquipmentSlotId? EquipSlot);
/// <summary>
/// The published locations, their records, and how many dungeons and gaps they carry.
/// </summary>
/// <param name="Keys">Every (region, index) the section carries, which is what a dungeon must name.</param>
/// <param name="Records">Every location the section publishes, in the order it publishes them.</param>
/// <param name="Dungeons">How many dungeons it publishes.</param>
/// <param name="RegionGaps">How many regions it records as having no usable tables.</param>
/// <param name="Regions">How many regions it records table provenance for, which is every region group.</param>
internal sealed record DaggerfallLocationSet(
    IReadOnlyCollection<(int Region, int Index)> Keys,
    IReadOnlyList<DaggerfallSiteRecord> Records,
    int Dungeons,
    int RegionGaps,
    int Regions);

internal sealed record DaggerfallActorDefinition(DaggerfallActorId Id, string Kind, DaggerfallStatBases Stats, DaggerfallVitalRange Health, DaggerfallCombatProfile Combat, DaggerfallRewardPolicy Rewards, int Armor, int? MobileId, int? HitPointsPerLevel, IReadOnlyList<DaggerfallAttackRange> Attacks, string? Team, string? MinimumMaterial, string? LootTableKey, int? Level, int? Weight, string? ActionId, IReadOnlyList<DaggerfallLoadoutEntry> Loadout, DaggerfallActorPresentationDefinition Presentation, string? Race = null, string? Career = null)
{
    internal string? TemplateId { get; init; }
    internal string? SpawnerId { get; init; }
    internal DaggerfallActorCapabilities Capabilities { get; init; } = DaggerfallActorCapabilities.Default;
    internal ActorHarmPolicyKind DefaultHarm { get; init; } = ActorHarmPolicyKind.Combatant;
    internal ActorInteractionPolicyKind DefaultInteraction { get; init; } = ActorInteractionPolicyKind.None;
    internal ActorSpellPolicy SpellPolicy { get; init; } = ActorSpellPolicy.None;
    internal IReadOnlyList<string> Spells { get; init; } = [];
    /// <summary>The art record its spec or template names as its look, or null when content names none.</summary>
    internal DaggerfallActorLook? Look { get; init; }
}

/// <summary>
/// The rhythm an actor's melee strikes keep, by its body plan: a person's, a beast's quicker tell, or a large body's slow
/// heave; or the orc's own. Each is timed in the activity tuning's strikes.
/// </summary>
internal enum DaggerfallStrikeRhythm { Person, Beast, Large, Orc }

/// <summary>
/// Classic enemy grouping by career identity, as the donor's pacify/charm eligibility reads it.
/// This is the donor <c>DFCareer.EnemyGroups</c> shape in product vocabulary; the pack's finer
/// <c>Team</c> affinity is separate and stays where it is.
/// </summary>
internal enum DaggerfallEnemyGroup
{
    None,
    Animals,
    Humanoid,
    Undead,
    Daedra,
}

/// <summary>Authored Daggerfall presentation policy layered over normalized imported actor media.</summary>
internal sealed record DaggerfallActorPresentationDefinition(string? PreferredRestState, IReadOnlyDictionary<string, float> EffectiveFramesPerSecond)
{
    internal static DaggerfallActorPresentationDefinition None { get; } = new(null, new ReadOnlyDictionary<string, float>(new Dictionary<string, float>()));
}

internal sealed record DaggerfallWeaponDefinition(int MinimumDamage, int MaximumDamage, string Material, string Skill, string Handedness, int Value, int Weight)
{
    /// <summary>
    /// Whether this weapon is a bow: the one reading of an item that the attack rules (ranged
    /// admission, cooldown and hit frame) and the classic weapon admission (the strike its art must
    /// carry to the bow's hit frame) share.
    /// </summary>
    internal bool IsBow => Skill == DaggerfallSkills.Archery;
}
internal sealed record DaggerfallArmorDefinition(string Material, string Part);
internal sealed record DaggerfallShieldDefinition(int Armor);
internal enum DaggerfallItemKind { Fungible, Unique }
internal sealed record DaggerfallEquipmentDefinition(IReadOnlyList<string> Classifications, ushort RequiredSlots, string? ExclusiveGroup);
internal sealed record DaggerfallEquipmentSlotDefinition(DaggerfallEquipmentSlotId Id, IReadOnlyList<string> AllowedClassifications);
internal sealed record DaggerfallItemDefinition(DaggerfallItemId Id, DaggerfallItemKind Kind, ulong MaximumQuantity, int Weight, int Value, DaggerfallWeaponDefinition? Weapon = null, DaggerfallArmorDefinition? Armor = null, DaggerfallShieldDefinition? Shield = null, DaggerfallEquipmentDefinition? Equipment = null, DaggerfallItemTemplateDefinition? Template = null)
{
    internal bool IsFungible => Kind == DaggerfallItemKind.Fungible;
}
internal sealed record DaggerfallHudResourceDefinition(string Id, string Label, DaggerfallTrackId Track);
/// <summary>Action-owned damage is allowed only for a fixed action without a donor actor range (the thief).</summary>
internal sealed record DaggerfallActionDefinition(string Id, IReadOnlyList<string> Tags, string Interpretation, string Skill, int? AttackRangeIndex, int? MinimumDamage, int? MaximumDamage, int? StaminaCost, double? Reach, double? CooldownSeconds, int DamageBonus = 0);
internal sealed record DaggerfallLootTableDefinition(string Key, int MinimumGold, int MaximumGold, IReadOnlyDictionary<string, int> Categories);
/// <summary>The complete ordered classic encounter tables (spawner spec IDs plus resolved classic mobile IDs).</summary>
internal sealed record DaggerfallEncounterSet(
    IReadOnlyList<IReadOnlyList<int>> Tables,
    IReadOnlyList<IReadOnlyList<string>>? SpawnerTables = null);
internal sealed record DaggerfallVocabulary(IReadOnlyList<DaggerfallStatId> Attributes, IReadOnlyList<DaggerfallStatId> Skills, IReadOnlyList<DaggerfallTrackId> Tracks, IReadOnlyList<string> ArmorParts, IReadOnlyList<DaggerfallStatId> Progression)
{
    internal IReadOnlyList<DaggerfallStatId> ActorStats { get; } = Array.AsReadOnly(Attributes.Concat(Skills).ToArray());
}

/// <summary>Immutable typed definitions loaded from the ordered daggerfall.base payload.</summary>
internal sealed class DaggerfallDefinitions(DaggerfallCatalogSet catalogs, DaggerfallVocabulary vocabulary, IReadOnlyDictionary<DaggerfallActorId, DaggerfallActorDefinition> actors, IReadOnlyDictionary<DaggerfallItemId, DaggerfallItemDefinition> items, IReadOnlyDictionary<DaggerfallEquipmentSlotId, DaggerfallEquipmentSlotDefinition> equipmentSlots, IReadOnlyDictionary<string, int> armorValuesByMaterial, IReadOnlyDictionary<string, DaggerfallActionDefinition> actions, IReadOnlyDictionary<string, DaggerfallLootTableDefinition> lootTables, IReadOnlyList<DaggerfallHudResourceDefinition> hudResources,
    DaggerfallCharacterPresentationSet characterPresentation,
    DaggerfallLocationSet locations,
    DaggerfallTextSet text,
    DaggerfallMagicCatalogSet magic,
    DaggerfallMobileCatalogSet mobiles,
    DaggerfallNameTablesSet names,
    DaggerfallRumorCatalogSet rumors,
    DaggerfallBiographiesSet biographies,
    DaggerfallWorldGridsSet grids,
    DaggerfallBooksSet books,
    DaggerfallFactionsSet factions,
    DaggerfallTerrainSet terrain,
    DaggerfallItemTemplateSet itemTemplateCatalog,
    DaggerfallQuestSourceSet questSources,
    DaggerfallCinematicSet cinematics,
    DaggerfallEncounterSet? encounters = null)
{
    /// <summary>The normalized reference catalogs a consumer resolves keys through.</summary>
    internal DaggerfallCatalogSet Catalogs { get; } = catalogs;

    /// <summary>The resolved actor templates and spawner specs loaded from <c>daggerfall.base/actors/</c>.</summary>
    internal DaggerfallActorCatalog ActorCatalog { get; init; } = DaggerfallActorCatalog.Empty;

    internal DaggerfallEnemyRangedDefinition EnemyRanged { get; init; } = null!;

    internal DaggerfallEnemySpells EnemySpells { get; init; } = DaggerfallEnemySpells.Empty;

    /// <summary>
    /// The published spells and magic-item templates, loaded from the pack alone: a spell resolves by key
    /// to its source identity and effects, and an item enchantment resolves to the spell it names.
    /// </summary>
    internal DaggerfallMagicCatalogSet Magic { get; private set; } = magic;

    /// <summary>
    /// Session-owned spell rows over immutable admitted content; every consumer keeps this same catalog.
    /// <paramref name="admitSpell"/> is the rule each session spell must pass (<see cref="DaggerfallMagicCatalogSet.ForSession"/>).
    /// </summary>
    internal DaggerfallDefinitions ForSession(IReadOnlyList<DaggerfallSpellDefinition> constructed, Action<DaggerfallMagicCatalogSet, DaggerfallSpellDefinition> admitSpell)
    {
        // Loaded catalogs remain immutable and shared. Only the current spell rows are session state.
        var session = (DaggerfallDefinitions)MemberwiseClone();
        session.Magic = Magic.ForSession(constructed, admitSpell);
        return session;
    }

    /// <summary>
    /// The published donor mobile parameters, loaded from the pack alone: each record resolves to the
    /// actor this product places and to the behaviour, damage, health and media the donor states for it.
    /// </summary>
    internal DaggerfallMobileCatalogSet Mobiles { get; } = mobiles;

    /// <summary>Retained source encounter tables consumed by the random encounter policy.</summary>
    internal DaggerfallEncounterSet Encounters { get; } = encounters ?? new DaggerfallEncounterSet([]);

    /// <summary>
    /// The published name tables, loaded from the pack alone: each bank resolves to its donor
    /// identity, its composition, and the text keys its fragments read through.
    /// </summary>
    internal DaggerfallNameTablesSet Names { get; private set; } = names;

    /// <summary>
    /// The published rumor catalog, loaded from the pack alone: each record resolves to the
    /// region, type, faction and quest references its consumers match on, and the text key it reads.
    /// </summary>
    internal DaggerfallRumorCatalogSet Rumors { get; private set; } = rumors;

    /// <summary>
    /// The authored links between live region variables and donor non-quest news resources. The
    /// values are policy data; the session variable store remains the sole source of live state.
    /// </summary>
    internal DaggerfallDialogueWorldRules DialogueWorldRules { get => dialogueWorldRules; init => dialogueWorldRules = value; }
    private DaggerfallDialogueWorldRules dialogueWorldRules = DaggerfallDialogueWorldRules.Empty;

    /// <summary>
    /// The published biographies, loaded from the pack alone: each questionnaire resolves to its
    /// questions, answers and effect references with the text keys and link states they carry.
    /// </summary>
    internal DaggerfallBiographiesSet Biographies { get; private set; } = biographies;

    /// <summary>
    /// The published climate and politic grids, loaded from the pack alone: each stored cell resolves
    /// to the climate and the region or ocean the source states for it. Cells name stored columns
    /// directly; a consumer porting a donor map-file lookup adds one to the world-pixel X.
    /// </summary>
    internal DaggerfallWorldGridsSet Grids { get; } = grids;

    /// <summary>
    /// The published book catalog, loaded from the pack alone: a classic message resolves to the
    /// book it names with the text keys its pages read through.
    /// </summary>
    internal DaggerfallBooksSet Books { get; private set; } = books;

    /// <summary>The published faction catalog, loaded from the pack alone.</summary>
    internal DaggerfallFactionsSet Factions { get; } = factions;

    /// <summary>The 22 authored creature-family factions mapping 1:1 to classic foe teams.</summary>
    internal DaggerfallCreatureFactionSet CreatureFactions { get; init; } = DaggerfallCreatureFactionSet.ClassicDefault;

    /// <summary>
    /// The published wilderness terrain, loaded from the pack alone: each map pixel resolves to
    /// its height with the cell samples behind it.
    /// </summary>
    internal DaggerfallTerrainSet Terrain { get; } = terrain;

    /// <summary>
    /// The normalized item template catalog, loaded from the pack alone: each native index
    /// resolves to its substitute record with group, stack and reference facts.
    /// </summary>
    internal DaggerfallItemTemplateSet ItemTemplateCatalog { get; } = itemTemplateCatalog;

    /// <summary>
    /// The quests the selected quests packs carry (<see cref="DaggerfallQuestContent"/>): each source file resolves
    /// to its messages, blocks and whether it may run. The base payloads carry none, so it is empty until joined.
    /// </summary>
    internal DaggerfallQuestSourceSet QuestSources { get; private set; } = questSources;

    /// <summary>These definitions joined with the quests read from the selected quests packs, every other section shared.</summary>
    internal DaggerfallDefinitions WithQuestSources(DaggerfallQuestSourceSet questSources)
    {
        var replaced = (DaggerfallDefinitions)MemberwiseClone();
        replaced.QuestSources = questSources;
        return replaced;
    }

    /// <summary>The owned <c>daggerfall.people</c> pack (block placements and ambient barks, joined with base actor templates/spawners/cast).</summary>
    internal DaggerfallPeopleSet People { get; private set; } = DaggerfallPeopleSet.Empty;

    /// <summary>Canonical political board-game seat bindings (<c>seatId -&gt; faction/region/title</c>, no holder).</summary>
    internal DaggerfallBoardSeatSet BoardSeats { get; init; } = DaggerfallBoardSeatSet.Empty;
    /// <summary>The arms of the board's seats and regions (#11144).</summary>
    internal DaggerfallHeraldry Heraldry { get; init; } = DaggerfallHeraldry.Empty;
    /// <summary>Each province's capital seat, by region (<c>world/provincial-seats.json</c>).</summary>
    internal IReadOnlyDictionary<int, DaggerfallProvincialSeat> ProvincialSeats { get; init; } = new Dictionary<int, DaggerfallProvincialSeat>();

    /// <summary>The political board's canon start and cards; null when the base pack carries no board.</summary>
    internal DaggerfallPoliticalCanon? PoliticalCanon { get; init; }

    /// <summary>These definitions joined with the owned people pack, every other section shared.</summary>
    internal DaggerfallDefinitions WithPeople(DaggerfallPeopleSet people)
    {
        ArgumentNullException.ThrowIfNull(people);
        var replaced = (DaggerfallDefinitions)MemberwiseClone();
        replaced.People = people;
        return replaced;
    }

    /// <summary>
    /// The cinematic identities, loaded from the pack alone: each file resolves to its digest
    /// and whether a donor caller binds it.
    /// </summary>
    internal DaggerfallCinematicSet Cinematics { get; } = cinematics;

    internal DaggerfallVocabulary Vocabulary { get; } = vocabulary;
    private DaggerfallNewGameDefinition _newGame = null!;
    internal DaggerfallNewGameDefinition NewGame { get => _newGame; init => _newGame = value; }

    /// <summary>These definitions with another new-game definition and every other section shared.</summary>
    internal DaggerfallDefinitions WithNewGame(DaggerfallNewGameDefinition newGame)
    {
        var replaced = (DaggerfallDefinitions)MemberwiseClone();
        replaced._newGame = newGame;
        return replaced;
    }

    /// <summary>
    /// Journal titles authored over a quest source's own display name, keyed by quest name, where the
    /// donor's name is an internal label (the main story's backbone quest calls itself a backbone).
    /// </summary>
    internal IReadOnlyDictionary<string, string> QuestJournalTitles { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The game's help pages, read from the Help entry of the game menu.</summary>
    internal IReadOnlyList<DaggerfallHelpPage> Help { get; init; } = [];
    /// <summary>The tutorial the Help page offers, or none.</summary>
    internal DaggerfallTutorialDefinition? Tutorial { get; init; }
    /// <summary>The names of the land and sea's features, which the atlas writes and any other system may read.</summary>
    internal DaggerfallWorldNames WorldNames { get; init; } = DaggerfallWorldNames.None;

    /// <summary>The authored presentation locations assembled from their blocks share, when the payload carries it.</summary>
    internal DaggerfallAssembledSiteDefinition? AssembledSites { get; init; }

    /// <summary>The session's classic held-item presentation, when the payload carries it; a session without one is refused at admission.</summary>
    internal DaggerfallClassicSelection? ClassicSelection { get; init; }

    internal DaggerfallBuildingNameInputs BuildingNames { get; init; } = new([]);
    internal IReadOnlyDictionary<DaggerfallActorId, DaggerfallActorDefinition> Actors { get; } = new ReadOnlyDictionary<DaggerfallActorId, DaggerfallActorDefinition>(actors.ToDictionary());
    internal IReadOnlyDictionary<DaggerfallItemId, DaggerfallItemDefinition> Items { get; } = new ReadOnlyDictionary<DaggerfallItemId, DaggerfallItemDefinition>(items.ToDictionary());
    /// <summary>
    /// Engine and save definitions for every normalized native template. They are separate from
    /// authored catalog items so the latter retain their explicit content identity and count.
    /// </summary>
    internal IReadOnlyDictionary<DaggerfallItemId, DaggerfallItemDefinition> TemplateItems { get; } =
        DaggerfallTemplateItemDefinitions.Create(itemTemplateCatalog, items, magic);

    /// <summary>
    /// The item a classic template index materializes as, asked of the published template catalogue. The
    /// index is what a classic record names (a drug is 78-81, an arrow 131), so a caller holding one — an
    /// item-use rule, a delivery — asks here rather than inventing an identity from a name.
    /// </summary>
    internal bool TryItemForTemplate(int index, out DaggerfallItemDefinition definition)
    {
        foreach (DaggerfallItemDefinition candidate in TemplateItems.Values)
        {
            if (candidate.Template?.Index != index) continue;
            definition = candidate;
            return true;
        }

        definition = null!;
        return false;
    }

    internal bool TryResolveItem(DaggerfallItemId id, out DaggerfallItemDefinition definition)
    {
        if (Items.TryGetValue(id, out DaggerfallItemDefinition? authored) && authored is not null)
        {
            definition = authored;
            return true;
        }
        if (TemplateItems.TryGetValue(id, out DaggerfallItemDefinition? template) && template is not null)
        {
            definition = template;
            return true;
        }
        definition = null!;
        return false;
    }

    internal DaggerfallItemDefinition RequireItem(DaggerfallItemId id) =>
        TryResolveItem(id, out DaggerfallItemDefinition definition)
            ? definition
            : throw new KeyNotFoundException($"Daggerfall item '{id.Value}' is not defined by the selected content.");
    internal IReadOnlyDictionary<DaggerfallEquipmentSlotId, DaggerfallEquipmentSlotDefinition> EquipmentSlots { get; } = new ReadOnlyDictionary<DaggerfallEquipmentSlotId, DaggerfallEquipmentSlotDefinition>(equipmentSlots.ToDictionary());
    internal IReadOnlyDictionary<string, int> ArmorValuesByMaterial { get; } = new ReadOnlyDictionary<string, int>(armorValuesByMaterial.ToDictionary());
    internal IReadOnlyDictionary<string, DaggerfallActionDefinition> Actions { get; } = new ReadOnlyDictionary<string, DaggerfallActionDefinition>(actions.ToDictionary());
    internal IReadOnlyDictionary<string, DaggerfallLootTableDefinition> LootTables { get; } = new ReadOnlyDictionary<string, DaggerfallLootTableDefinition>(lootTables.ToDictionary());
    internal IReadOnlyList<DaggerfallHudResourceDefinition> HudResources { get; } = Array.AsReadOnly(hudResources.ToArray());

    /// <summary>
    /// The published character presentation references a character sheet or social view resolves a
    /// race's background, bodies and heads through.
    /// </summary>
    internal DaggerfallCharacterPresentationSet CharacterPresentation { get; } = characterPresentation;

    /// <summary>
    /// The published locations the site consumers resolve their identity, name and kind through. The
    /// records are retained rather than only counted: a site lookup asks what a location is, and a
    /// section that kept nothing but its shape would leave every caller re-reading the payload.
    /// </summary>
    internal DaggerfallLocationSet Locations { get; private set; } = locations;

    /// <summary>These definitions with the locations a pack lays out anew in place of the imported ones (<see cref="DaggerfallLocationOverrides"/>).</summary>
    internal DaggerfallDefinitions WithLocationOverrides(DaggerfallLocationOverrides overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var replaced = (DaggerfallDefinitions)MemberwiseClone();
        replaced.Locations = Locations with { Records = overrides.Apply(Locations.Records) };
        return replaced;
    }

    /// <summary>
    /// The published text a caller resolves a value through. A key the pack does not carry answers as a
    /// miss and a value it carries but could not read answers with the reason, so neither is confused
    /// with text that is legitimately empty.
    /// </summary>
    internal DaggerfallTextSet Text { get; private set; } = text;

    /// <summary>
    /// These definitions with other text, the sections whose keys resolve through it, and every other
    /// section shared. Only <see cref="DaggerfallBaseContent.ReadTextSections"/> calls it, after reading
    /// the replacements through the same readers and key checks the full payload uses.
    /// </summary>
    internal DaggerfallDefinitions WithText(DaggerfallTextSet text, DaggerfallNameTablesSet names, DaggerfallRumorCatalogSet rumors, DaggerfallDialogueWorldRules dialogueWorldRules, DaggerfallBiographiesSet biographies, DaggerfallBooksSet books)
    {
        var replaced = (DaggerfallDefinitions)MemberwiseClone();
        replaced.Text = text;
        replaced.Names = names;
        replaced.Rumors = rumors;
        replaced.dialogueWorldRules = dialogueWorldRules;
        replaced.Biographies = biographies;
        replaced.Books = books;
        replaced._provincialNobility = null;
        return replaced;
    }

    private DaggerfallProvincialNobilitySet? _provincialNobility;

    /// <summary>Canon-seeded provincial ruling lords and noble houses (#11156), built lazily from immutable definitions.</summary>
    internal DaggerfallProvincialNobilitySet ProvincialNobility => _provincialNobility ??= DaggerfallProvincialNobility.Build(this);

    /// <summary>Resolves either an authored classic cast individual or a canon-seeded provincial noble by cast ID.</summary>
    internal bool TryGetCastOrNoble(string? castId, out DaggerfallCastIndividualDefinition? cast)
    {
        cast = null;
        if (string.IsNullOrWhiteSpace(castId))
            return false;
        return People.Individuals.TryGetValue(castId, out cast)
            || ProvincialNobility.TryGetMember(castId, out cast);
    }

    /// <summary>Resolves either an authored classic cast individual or a canon-seeded provincial noble by individual faction ID.</summary>
    internal bool TryGetCastOrNobleByFaction(int factionId, out DaggerfallCastIndividualDefinition? cast) =>
        People.TryGetIndividualByFaction(factionId, out cast)
        || ProvincialNobility.TryGetMemberByFaction(factionId, out cast);

    /// <summary>All classic cast individuals followed by all canon-seeded provincial nobles.</summary>
    internal IEnumerable<DaggerfallCastIndividualDefinition> AllCastAndNobles() =>
        People.Individuals.Values.Concat(ProvincialNobility.AllMembers);
    /// <summary>
    /// How far above its floor an actor stands where it is placed or spawned: a walker on it, a flyer or spectre at its
    /// hover over it; null for one its floor does not place, a swimmer or a flyer with no hover. A template names its
    /// movement, else its mobile does; an actor with neither is a person, who walks.
    /// </summary>
    internal float? StandsAboveFloor(DaggerfallActorDefinition actor)
    {
        ActorMovementMedium? movement = actor.TemplateId is not null ? actor.Capabilities.Movement
            : actor.MobileId is not int mobile ? ActorMovementMedium.Ground
            : Mobiles.Mobiles.TryGetValue(mobile, out DaggerfallMobileDefinition? definition) ? definition.Behaviour switch
            {
                "Flying" => ActorMovementMedium.Flying,
                "Spectral" => ActorMovementMedium.Spectral,
                "Aquatic" => ActorMovementMedium.Aquatic,
                _ => ActorMovementMedium.Ground,
            }
            : null;
        return movement switch
        {
            ActorMovementMedium.Ground => 0F,
            ActorMovementMedium.Flying or ActorMovementMedium.Spectral when actor.Capabilities.Hover > 0F => actor.Capabilities.Hover,
            _ => null,
        };
    }

    /// <summary>Whether an actor walks on the floor, as its mobile does; one with no mobile does not.</summary>
    internal bool Walks(DaggerfallActorDefinition actor) =>
        actor.MobileId is int mobile && Mobiles.Mobiles.TryGetValue(mobile, out DaggerfallMobileDefinition? definition) && definition.Walks;

    internal DaggerfallActorDefinition RequireActor(DaggerfallActorId id) => Actors.TryGetValue(id, out DaggerfallActorDefinition? actor) ? actor : throw new InvalidOperationException($"Daggerfall definitions do not contain actor '{id.Value}'.");

    /// <summary>The native template behind an authored or template-backed item.</summary>
    internal DaggerfallItemTemplateDefinition? SourceTemplateFor(DaggerfallItemDefinition item) => item.Template
        ?? (DaggerfallTemplateItemDefinitions.TemplateIndexForAuthoredItem(item.Id) is int index
            ? ItemTemplateCatalog.Templates.GetValueOrDefault(index) : null);
}

/// <summary>The authored world appearance and navigation grid every location assembled from its blocks shares.</summary>
/// <param name="DoorReach">How near a transition door a player must stand to use it.</param>
/// <param name="BuildingExitLanding">
/// How far in front of a building's door a player lands on leaving it: the donor's
/// <c>BuildingTransitionExteriorLogic</c> places the controller three of its radii out along the door normal.
/// </param>
/// <param name="DungeonExitLanding">
/// How far in front of a dungeon entrance a player lands on leaving the dungeon: the donor's
/// <c>PositionPlayerToDungeonExit</c> places the controller its radius and a tenth of a metre out.
/// </param>
internal sealed record DaggerfallAssembledSiteDefinition(AuthoredWorldAppearance Appearance, ulong NavigationGridId,
    float DoorReach, float BuildingExitLanding, float DungeonExitLanding);

internal sealed record DaggerfallEnemyRangedDefinition(int BowTemplate, DaggerfallItemId ArrowItem, int StartingArrows, double MinimumDistance);
