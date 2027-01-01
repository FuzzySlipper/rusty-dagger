using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Walking;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Progression;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Crime;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The goods in an interior's property containers (a shop's shelves, a house's chests): stocking them, where the
/// player reaches one from, restocking one as it opens, and the theft of what the player takes from a building they do
/// not own, with ownership and leave policy backed by Rusty Worlds <see cref="Ownership"/>.
/// </summary>
/// <param name="placements">The active site's property container placements.</param>
/// <param name="building">The admitted interior building the player stands in.</param>
/// <param name="owned">Whether the player owns this interior (Economy's holdings).</param>
internal sealed class DaggerfallPropertyLoot : IOwnerRules, IRosterRules, IActorMaker<string, string>
{
    private const string Place = "daggerfall-property";
    private static readonly Verb TakeVerb = new("take", "Take from a property container.");

    private readonly DaggerfallGroundContainers _containers;
    private readonly DaggerfallDefinitions _definitions;
    private readonly IRandomService _random;
    private readonly DaggerfallUniqueItemAllocator _uniqueItems;
    private readonly DaggerfallCrimes _crimes;
    private readonly DaggerfallCrimeState _crime;
    private readonly DaggerfallItemInstances _instances;
    private readonly ActorsState _actors;
    private readonly ProgressionState _progression;
    private readonly DaggerfallCharacterState _character;
    private readonly DaggerfallSkillUseReactions _skillUses;
    private readonly PlayerControlState _player;
    private readonly DaggerfallSiteContext _site;
    private readonly Func<DaggerfallCalendar> _calendar;
    private readonly Func<DaggerfallWorldProfileKey> _activeProfile;
    private readonly Func<IReadOnlyList<DaggerfallPropertyContainerPlacement>> _placements;
    private readonly Func<DaggerfallInteriorBuilding?> _building;
    private readonly Func<DaggerfallInteriorBuilding, bool> _owned;

    private readonly Ledger<string, string> _ledger;
    private readonly ItemMarks _marks = new();
    private readonly Things _things;
    private readonly Ownership _ownership;
    private readonly ActorId _playerId;

    internal DaggerfallPropertyLoot(
        DaggerfallGroundContainers containers,
        DaggerfallDefinitions definitions,
        IRandomService random,
        DaggerfallUniqueItemAllocator uniqueItems,
        DaggerfallCrimes crimes,
        DaggerfallCrimeState crime,
        DaggerfallItemInstances instances,
        ActorsState actors,
        ProgressionState progression,
        DaggerfallCharacterState character,
        DaggerfallSkillUseReactions skillUses,
        PlayerControlState player,
        DaggerfallSiteContext site,
        Func<DaggerfallCalendar> calendar,
        Func<DaggerfallWorldProfileKey> activeProfile,
        Func<IReadOnlyList<DaggerfallPropertyContainerPlacement>> placements,
        Func<DaggerfallInteriorBuilding?> building,
        Func<DaggerfallInteriorBuilding, bool> owned)
    {
        _containers = containers;
        _definitions = definitions;
        _random = random;
        _uniqueItems = uniqueItems;
        _crimes = crimes;
        _crime = crime;
        _instances = instances;
        _actors = actors;
        _progression = progression;
        _character = character;
        _skillUses = skillUses;
        _player = player;
        _site = site;
        _calendar = calendar;
        _activeProfile = activeProfile;
        _placements = placements;
        _building = building;
        _owned = owned;

        _ledger = new Ledger<string, string>(this);
        _things = new Things(new EntityStore(), this, static _ => { });
        _ownership = new Ownership(_things, _ledger, _marks, this);
        _playerId = _ledger.Know(WorldsActorOrigin.Seeded(Place, "player"));
    }

    internal Ownership Ownership => _ownership;

    /// <summary>Places every property container of the active site, unstocked and as the player's own until one opens.</summary>
    internal void Stock()
    {
        foreach (var placement in _placements())
            Ensure(placement, -1, true);
    }

    /// <summary>The point of a property container the player reaches it from: the nearest of its interaction points.</summary>
    internal WorldPoint InteractionPoint(DaggerfallGroundContainer container)
    {
        if (container.PropertyPlacement is null || _player.Position is not { } origin) return container.Position;
        var placement = _placements().Single(value => value.Id == container.PropertyPlacement);
        return placement.InteractionPoints.MinBy(point => Vector3.DistanceSquared(origin.ToVector(), point.ToVector()));
    }

    /// <summary>
    /// Restocks a property container as it opens for today. Returns whether its goods are private (Worlds
    /// <see cref="Ownership"/> says the player does not own the building), false for any other container,
    /// or none when the container is gone.
    /// </summary>
    internal bool? Open(long id)
    {
        if (!_containers.TryGet(id, out var container)) return null;
        bool privateProperty = false;
        if (container.PropertyPlacement is { } source)
        {
            var placement = _placements().Single(value => value.Id == source);
            Owner owner = _ownership.Now(_ownership.Of(source));
            bool playerOwns = owner.IsNobody || _ownership.IsTheirs(_playerId, owner);
            privateProperty = !playerOwns;
            Ensure(placement, _calendar().DayNumber, playerOwns);
        }
        return privateProperty;
    }

    /// <summary>
    /// What taking <paramref name="quantity"/> of <paramref name="definition"/> from a property container does: when
    /// Worlds <see cref="Ownership"/> marks the building private, the goods are stolen, the theft is rolled against the
    /// shop's quality and the player's pickpocketing, recorded with its witnesses and reported, and an unnoticed theft
    /// practises pickpocketing.
    /// </summary>
    internal void ObserveTake(DaggerfallGroundContainer source, ContainerMove taken, string definition, ulong quantity)
    {
        if (source.PropertyPlacement is null || _building() is not { } interior) return;
        Owner owner = _ownership.Now(_ownership.Of(source.PropertyPlacement));
        if (owner.IsNobody || _ownership.IsTheirs(_playerId, owner)) return;

        foreach (StackMove stack in taken.Stacks)
            _instances.ReplaceStack(DaggerfallItemOwner.Player, stack.To, _instances.RequireStack(DaggerfallItemOwner.Player, stack.To) with { Stolen = true });
        foreach (var item in taken.UniqueItems)
        {
            ulong id = _actors.Entities.IdentityOf(item.Entity).Value;
            _instances.ReplaceUnique(id, _instances.RequireUnique(id) with { Stolen = true });
        }
        var goods = _definitions.RequireItem(new(definition));
        DaggerfallWorldProfileKey profile = _activeProfile();
        int quality = _site.RequireBuildingSource(profile.Site, new(interior.BlockX, interior.BlockY, interior.Building.Index)).Quality;
        int skill = _actors.Player.Stats.GetStat(StatId.Parse("pickpocket")).ValueInt;
        int chance = DaggerfallCrimePolicy.CalculateShopliftingChance(skill, quality,
            DaggerfallCrimePolicy.TheftWeight(goods) * quantity, 1);
        string operation = $"property:{_crime.OperationCount + 1}";
        bool caught = _crimes.Roll(operation, "noticed", 0, 99) < chance;
        var witnesses = _crimes.QueryWitnesses();
        long minute = _calendar().MinuteNumber;
        _crime.RecordAttempt(new(operation, DaggerfallCrimeAction.Theft, DaggerfallActorIdentity.PlayerEntityId,
            source.Id, profile.Site.Region, minute, DaggerfallCrimeAttemptOutcome.PropertyTransferred, witnesses));
        string? buildingFamilyId = DaggerfallHouseholds.IsResidenceOrFamilyShop(interior.BuildingType)
            || DaggerfallHouseholds.IsTavern(interior.BuildingType)
                ? DaggerfallHouseholds.BuildingHouseholdId(profile.Site, interior.BlockX, interior.BlockY, interior.Building.Index)
                : null;
        DaggerfallCrimeVictimContext victim = new(
            FactionId: interior.FactionId > 0 ? interior.FactionId : null,
            BuildingKey: $"{interior.BlockX}/{interior.BlockY}/{interior.Building.Index}",
            FamilyId: buildingFamilyId,
            Region: profile.Site.Region,
            Location: _site.TryFind(profile.Site, out DaggerfallSiteRecord? loc) ? loc.Name : null,
            BuildingType: interior.BuildingType);
        DaggerfallCrimeWitnessEvidence reportingWitnesses = _crimes.EvaluateWitnesses(
            operation, DaggerfallCrimeKind.Theft, victim, witnesses).ReportingEvidence;
        _crimes.Report(new(operation, DaggerfallCrimeKind.Theft, DaggerfallCrimeStage.Completed,
            DaggerfallActorIdentity.PlayerEntityId, source.Id, profile.Site.Region, minute,
            DaggerfallCrimeTargetKind.Other, reportingWitnesses, DaggerfallCrimeGuildCredit.Thieving, Reported: caught));
        if (!caught) _skillUses.Record(new("pickpocket", DaggerfallSkillUseReason.ShopliftingAttempt, DaggerfallSkillUseOutcome.Attempted));
    }

    private void Ensure(DaggerfallPropertyContainerPlacement placement, long day, bool playerOwned) =>
        _containers.EnsureProperty(placement, day, playerOwned, new(_definitions, _random), _uniqueItems,
            (key, min, max) => _crimes.Roll(key, "property-stock", min, max), _progression.Level, _character.Identity.RaceId,
            _character.Identity.Gender.ToString().ToLowerInvariant());

    // --- RustyWorlds Handling.Ownership contracts ---

    private Owner CurrentBuildingOwner()
    {
        if (_building() is not { } interior) return Owner.Of("building:unowned");
        return Owner.Of($"building:{interior.BlockX}/{interior.BlockY}/{interior.Building.Index}");
    }

    Owner IOwnerRules.Around(string thing, in Spot began) => CurrentBuildingOwner();
    Owner IOwnerRules.Away(string thing) => CurrentBuildingOwner();

    Leave IOwnerRules.May(in Asking asking, Verb verb, in Owner owner) =>
        verb.Name == TakeVerb.Name ? Leave.No : Leave.Free;

    bool IOwnerRules.IsOf(ActorId who, string group) =>
        who == _playerId && _building() is { } interior && _owned(interior);

    Owner? IOwnerRules.After(in Owner gone) => Owner.Nobody;
    string IOwnerRules.Says(in Owner owner) => "the proprietor's";
    string IOwnerRules.Say(Verb verb, string words, string whose, bool minded) => Ownership.StealWords(verb, words, whose, minded);

    void IActorMaker<string, string>.Make(ActorId who, Actor actor, WorldsActorOrigin origin, string? kept, string? notes) { }
    string? IActorMaker<string, string>.Read(ActorId who, Actor actor, WorldsActorOrigin origin) => null;

    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;
    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;
    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
}
