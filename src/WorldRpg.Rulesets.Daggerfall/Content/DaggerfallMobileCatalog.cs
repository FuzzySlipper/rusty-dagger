namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>
/// One classic mobile as the published catalog states it: the donor's own parameters, the identity this
/// product publishes for it, the donor's door capability, and the disposition that reconciles the two.
/// </summary>
internal sealed record DaggerfallMobileDefinition(
    int DonorId,
    string DonorName,
    string Identity,
    bool CastsMagic,
    bool CanOpenDoors,
    bool SeesThroughInvisibility,
    string? Actor,
    string Disposition,
    string Behaviour,
    string Affinity,
    int MaleTexture,
    int FemaleTexture,
    int CorpseArchive,
    int CorpseRecord,
    bool HasIdle,
    bool HasRangedAttack1,
    bool HasRangedAttack2,
    string MoveSound,
    string BarkSound,
    string AttackSound,
    string? LootTableKey,
    string MinMetalToHit,
    int MinimumDamage,
    int MaximumDamage,
    int MinimumHealth,
    int MaximumHealth,
    int Level,
    int ArmorValue,
    bool ParrySounds,
    int MapChance,
    int Weight,
    string Team,
    int AttackModifierFlags)
{
    internal int SoulPoints { get; init; }
    internal bool NoShadow { get; init; }
    internal bool PrefersRanged { get; init; }
    internal System.Numerics.Vector3? GlowColor { get; init; }
    internal int ResistanceFlags { get; init; }
    internal int ImmunityFlags { get; init; }
    internal int LowToleranceFlags { get; init; }
    internal int CriticalWeaknessFlags { get; init; }
    /// <summary>The compiled tactic that decides for this mobile in a fight; <see cref="LegacyTactic"/> unless its record names another.</summary>
    internal string Tactic { get; init; } = LegacyTactic;

    /// <summary>How this mobile tends to choose under a tactic that weighs tendencies; null takes the tactic's tuned defaults.</summary>
    internal DaggerfallTacticTendencies? Tendencies { get; init; }

    /// <summary>The spawner spec ID backing this classic mobile binding, when loaded from <c>actors/specs/</c>.</summary>
    internal string? SpawnerId { get; init; }

    /// <summary>The tactic every mobile fights with unless its record names another: the decision enemies made before tactics existed.</summary>
    internal const string LegacyTactic = "legacy";

    /// <summary>Whether this mobile is one the product places as an actor.</summary>
    internal bool IsPublished => Disposition is "published" or "published-variant";

    /// <summary>Whether this mobile walks on the floor: anything but a flyer, a spectre or a swimmer.</summary>
    internal bool Walks => Behaviour is not ("Flying" or "Spectral" or "Aquatic");

    /// <summary>Whether this mobile is a spectre (the ghost, the wraith, King Lysandus): its splat body draws spectral.</summary>
    internal bool Spectral => Behaviour == "Spectral";

    /// <summary>The donor's EnemyBasics caster flag: whether this mobile casts spells when enemy spell behavior runs.</summary>
    internal bool RequiresEnemySpellBehavior => CastsMagic;
    internal bool HasBowAttack => HasRangedAttack1 && (!CastsMagic || HasRangedAttack2);

    /// <summary>The damage range the donor states, or null when the mobile carries none.</summary>
    internal (int Minimum, int Maximum)? DamageRange =>
        MinimumDamage == 0 && MaximumDamage == 0 ? null : (MinimumDamage, MaximumDamage);

    /// <summary>The health range the donor states, or null when the mobile carries none.</summary>
    internal (int Minimum, int Maximum)? HealthRange =>
        MinimumHealth == 0 && MaximumHealth == 0 ? null : (MinimumHealth, MaximumHealth);
}

/// <summary>
/// How a creature tends to choose in a fight, each from 0 to 1, authored on its mobile record for a tactic that weighs
/// them: <paramref name="Courage"/> holds it in the fight as it is hurt (none flees soonest, full never flees), and
/// <paramref name="Discipline"/> makes it hold a blocked shot and look for a lane rather than give up the shot.
/// </summary>
internal sealed record DaggerfallTacticTendencies(double Courage, double Discipline)
{
    internal bool IsValid => double.IsFinite(Courage) && Courage is >= 0d and <= 1d && double.IsFinite(Discipline) && Discipline is >= 0d and <= 1d;
}

/// <summary>
/// The published mobile catalog an actor-construction consumer resolves through. Like the magical
/// catalogs it is read from the pack alone: a consumer resolves a mobile's parameters and the actor it
/// belongs to without opening the donor's source table.
/// </summary>
internal sealed record DaggerfallMobileCatalogSet(
    IReadOnlyDictionary<int, DaggerfallMobileDefinition> Mobiles,
    IReadOnlyDictionary<string, DaggerfallMobileDefinition> ByActor)
{
    /// <summary>
    /// Every mobile the donor defines and nothing in this product carries. A human mobile is not listed
    /// here: the product publishes the humanoid classes through its careers, so only a record the catalog
    /// itself calls unpublished is a coverage gap.
    /// </summary>
    internal IEnumerable<DaggerfallMobileDefinition> Unpublished =>
        Mobiles.Values.Where(mobile => mobile.Disposition == "unpublished");

    /// <summary>The donor's human mobiles, which this product covers through its careers.</summary>
    internal IEnumerable<DaggerfallMobileDefinition> HumanMobiles =>
        Mobiles.Values.Where(mobile => mobile.Disposition == "human-mobile");

    /// <summary>The mobile record for one published actor, or null when the catalog does not name it.</summary>
    internal DaggerfallMobileDefinition? ForActor(string actorId) => ByActor.GetValueOrDefault(actorId);

    /// <summary>
    /// The name a player reads for an actor: its mobile's donor name, by the actor's own mobile or the
    /// mobile that names it. An actor no mobile describes is read by its identity.
    /// </summary>
    internal string DisplayName(DaggerfallActorDefinition actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        DaggerfallMobileDefinition? mobile = actor.MobileId is int id && Mobiles.TryGetValue(id, out DaggerfallMobileDefinition? byId)
            ? byId : ForActor(actor.Id.Value);
        return mobile?.DonorName ?? actor.Id.Value;
    }
}
