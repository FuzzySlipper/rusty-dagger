using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Interaction;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Handling;
using RustyWorlds.Playing;
using RustyWorlds.Walking;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Interaction;

/// <summary>The named Daggerfall owner selected by an activation query.</summary>
/// <remarks>
/// These are deliberately concrete rather than a string command registry. Door/container/NPC/item
/// policy joins this switch when its real owner lands; an unavailable owner reports that fact and
/// never pretends an action succeeded.
/// </remarks>
internal enum DaggerfallActivationTargetKind { Door, Portal, Container, Npc, Item, Corpse, NoticeBoard }

/// <summary>One live Daggerfall target contributed by its owning domain.</summary>
internal readonly record struct DaggerfallActivationTarget(
    DaggerfallActivationTargetKind Kind,
    DurableIdentityReference Identity,
    EntityId Entity,
    ulong QueryIdentity,
    WorldPoint Position,
    int Precedence,
    string? Label = null,
    double? ReachDistance = null,
    Vector3? SurfaceNormal = null,
    double? SightHeight = null)
{
    /// <summary>The point Engine focus and line of sight use: the position, raised by its sight height and lifted off its surface when it has them.</summary>
    internal Vector3 SightPoint
    {
        get
        {
            Vector3 point = Position.ToVector() + (Vector3.UnitY * (float)(SightHeight ?? 0d));
            return SurfaceNormal is Vector3 normal ? point + (Vector3.Normalize(normal) * DaggerfallActivationModule.SurfaceSeparation) : point;
        }
    }

    /// <summary>Whether an observer stands on the open side of a surface target; a target in open space faces everyone.</summary>
    internal bool FacesObserver(WorldPoint observer) =>
        SurfaceNormal is not Vector3 normal || Vector3.Dot(observer.ToVector() - Position.ToVector(), normal) > 0f;

    internal void Validate()
    {
        Identity.Validate();
        if (QueryIdentity == 0) throw new ArgumentOutOfRangeException(nameof(QueryIdentity));
        if (!float.IsFinite(Position.X) || !float.IsFinite(Position.Y) || !float.IsFinite(Position.Z))
            throw new ArgumentOutOfRangeException(nameof(Position), "An interaction target requires a finite position.");
        if (Precedence < 0) throw new ArgumentOutOfRangeException(nameof(Precedence));
        if (ReachDistance is double reach && (!double.IsFinite(reach) || reach < 0d || reach > float.MaxValue))
            throw new ArgumentOutOfRangeException(nameof(ReachDistance));
        if (SurfaceNormal is Vector3 normal && (!float.IsFinite(normal.X) || !float.IsFinite(normal.Y) || !float.IsFinite(normal.Z)
            || normal.LengthSquared() < 1e-12f))
            throw new ArgumentOutOfRangeException(nameof(SurfaceNormal), "A surface target requires a finite, non-zero surface normal.");
        if (SightHeight is double height && (!double.IsFinite(height) || Math.Abs(height) > float.MaxValue))
            throw new ArgumentOutOfRangeException(nameof(SightHeight), height,
                "A sight height must be finite: a target sighted nowhere would be found visible or hidden by a point it does not stand at.");
    }
}

/// <summary>
/// Where use reaches from, and how far across the ground. A target that only reports its position (a door) cannot be
/// selected beyond it, so an owner with many targets costly to describe (a city's doors) may leave those out.
/// </summary>
internal readonly record struct DaggerfallActivationReach(WorldPoint From, double Distance);

/// <summary>
/// What use would do to a target, as the HUD's prompt words it: the verb, and a line that says more about the target
/// (a lock's difficulty, a shop's hours) where its owner has one.
/// </summary>
internal sealed record DaggerfallUsePrompt(string Action, string? Detail = null);

/// <summary>The verbs the HUD's prompt promises: what use does to a target, worded by activation.</summary>
internal static class DaggerfallActivationPrompt
{
    /// <summary>
    /// What use does to a target of this kind, as the prompt's verb, where the kind alone decides it. A crouched use
    /// does the ordinary thing to everything but a person and a lock, whose owners word it
    /// (<see cref="IDaggerfallDoorActivationOwner.PromptAction"/>, <see cref="IDaggerfallNpcActivationOwner.PromptAction"/>);
    /// this is their fallback.
    /// </summary>
    internal static string Action(DaggerfallActivationTargetKind kind) => kind switch
    {
        DaggerfallActivationTargetKind.Npc => "Talk to",
        DaggerfallActivationTargetKind.Door => "Open",
        DaggerfallActivationTargetKind.Portal => "Go through",
        DaggerfallActivationTargetKind.Corpse => "Search",
        DaggerfallActivationTargetKind.Item => "Take",
        DaggerfallActivationTargetKind.NoticeBoard => "Read",
        _ => "Open",
    };
}

/// <summary>
/// The target one Engine perception query selected, and whether the player used it crouched: a crouched use picks a
/// locked lock or a person's pocket, where plain use only reports the lock or talks.
/// </summary>
internal sealed record DaggerfallActivationSelection(bool Covert, DaggerfallActivationTarget Target);

/// <summary>Completed or explicitly refused work from the one owner for a selected target kind.</summary>
internal sealed record DaggerfallActivationOutcome(bool Applied, string Message);

// These are deliberately named contracts, rather than registrations in a generic command bus.
// A domain can contribute only the target type it owns and receives only its own activation call.
internal interface IDaggerfallDoorActivationOwner
{
    /// <summary>The resident doors as targets; with <paramref name="reach"/>, only those it could select.</summary>
    IEnumerable<DaggerfallActivationTarget> DoorTargets(DaggerfallActivationReach? reach = null);
    DaggerfallActivationOutcome ActivateDoor(DaggerfallActivationSelection selection);
    /// <summary>
    /// What activating this door would do now, from its own state (open or shut, locked, a building's
    /// entrance), for the HUD's prompt; null when use would do nothing. It changes nothing.
    /// </summary>
    DaggerfallUsePrompt? PromptAction(DaggerfallActivationSelection selection) => new(DaggerfallActivationPrompt.Action(DaggerfallActivationTargetKind.Door));
}

internal interface IDaggerfallPortalActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> PortalTargets();
    DaggerfallActivationOutcome ActivatePortal(DaggerfallActivationSelection selection);
}

internal interface IDaggerfallContainerActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> ContainerTargets();
    DaggerfallActivationOutcome ActivateContainer(DaggerfallActivationSelection selection);
}

internal interface IDaggerfallNpcActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> NpcTargets();
    /// <summary>The people use can reach; a crouched use also reaches those it could rob.</summary>
    IEnumerable<DaggerfallActivationTarget> NpcTargets(bool covert) => NpcTargets();
    DaggerfallActivationOutcome ActivateNpc(DaggerfallActivationSelection selection);
    /// <summary>What activating this person would do (talk, surrender, pickpocket), for the HUD's prompt. It changes nothing.</summary>
    DaggerfallUsePrompt? PromptAction(DaggerfallActivationSelection selection) => new(DaggerfallActivationPrompt.Action(DaggerfallActivationTargetKind.Npc));
}

internal interface IDaggerfallItemActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> ItemTargets();
    DaggerfallActivationOutcome ActivateItem(DaggerfallActivationSelection selection);
}

internal interface IDaggerfallCorpseActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> CorpseTargets();
    DaggerfallActivationOutcome ActivateCorpse(DaggerfallActivationSelection selection);
}

internal interface IDaggerfallNoticeBoardActivationOwner
{
    IEnumerable<DaggerfallActivationTarget> NoticeBoardTargets();
    DaggerfallActivationOutcome ActivateNoticeBoard(DaggerfallActivationSelection selection);
}

/// <summary>Explicitly composed activation owners. A missing owner contributes no target and cannot report success.</summary>
internal sealed class DaggerfallActivationContributions(
    IDaggerfallCorpseActivationOwner corpse,
    IDaggerfallDoorActivationOwner? door = null,
    IDaggerfallPortalActivationOwner? portal = null,
    IDaggerfallContainerActivationOwner? container = null,
    IDaggerfallNpcActivationOwner? npc = null,
    IDaggerfallItemActivationOwner? item = null,
    IDaggerfallNoticeBoardActivationOwner? noticeBoard = null)
{
    private readonly IDaggerfallCorpseActivationOwner _corpse = corpse ?? throw new ArgumentNullException(nameof(corpse));
    private readonly IDaggerfallDoorActivationOwner? _door = door;
    private readonly IDaggerfallPortalActivationOwner? _portal = portal;
    private readonly IDaggerfallContainerActivationOwner? _container = container;
    private readonly IDaggerfallNpcActivationOwner? _npc = npc;
    private readonly IDaggerfallItemActivationOwner? _item = item;
    private readonly IDaggerfallNoticeBoardActivationOwner? _noticeBoard = noticeBoard;

    /// <summary>Every owner's targets; with <paramref name="reach"/>, an owner may leave out targets it could not select.</summary>
    internal IEnumerable<DaggerfallActivationTarget> Targets(bool covert = false, DaggerfallActivationReach? reach = null)
    {
        foreach (DaggerfallActivationTarget target in _corpse.CorpseTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.Corpse);
        if (_door is not null) foreach (DaggerfallActivationTarget target in _door.DoorTargets(reach)) yield return RequireKind(target, DaggerfallActivationTargetKind.Door);
        if (_portal is not null) foreach (DaggerfallActivationTarget target in _portal.PortalTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.Portal);
        if (_container is not null) foreach (DaggerfallActivationTarget target in _container.ContainerTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.Container);
        if (_npc is not null) foreach (DaggerfallActivationTarget target in _npc.NpcTargets(covert)) yield return RequireKind(target, DaggerfallActivationTargetKind.Npc);
        if (_item is not null) foreach (DaggerfallActivationTarget target in _item.ItemTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.Item);
        if (_noticeBoard is not null) foreach (DaggerfallActivationTarget target in _noticeBoard.NoticeBoardTargets()) yield return RequireKind(target, DaggerfallActivationTargetKind.NoticeBoard);
    }

    /// <summary>What activating the selected target would do, worded by its owner; null when use would do nothing.</summary>
    internal DaggerfallUsePrompt? PromptAction(DaggerfallActivationSelection selection) => selection.Target.Kind switch
    {
        DaggerfallActivationTargetKind.Door => _door?.PromptAction(selection),
        DaggerfallActivationTargetKind.Npc => _npc?.PromptAction(selection),
        _ => new(DaggerfallActivationPrompt.Action(selection.Target.Kind)),
    };

    internal DaggerfallActivationOutcome Activate(DaggerfallActivationSelection selection) => selection.Target.Kind switch
    {
        DaggerfallActivationTargetKind.Corpse => _corpse.ActivateCorpse(selection),
        DaggerfallActivationTargetKind.Door when _door is not null => _door.ActivateDoor(selection),
        DaggerfallActivationTargetKind.Portal when _portal is not null => _portal.ActivatePortal(selection),
        DaggerfallActivationTargetKind.Container when _container is not null => _container.ActivateContainer(selection),
        DaggerfallActivationTargetKind.Npc when _npc is not null => _npc.ActivateNpc(selection),
        DaggerfallActivationTargetKind.Item when _item is not null => _item.ActivateItem(selection),
        DaggerfallActivationTargetKind.NoticeBoard when _noticeBoard is not null => _noticeBoard.ActivateNoticeBoard(selection),
        _ => new(false, $"{selection.Target.Kind} activation is not available in this session."),
    };

    private static DaggerfallActivationTarget RequireKind(DaggerfallActivationTarget target, DaggerfallActivationTargetKind expected) =>
        target.Kind == expected ? target : throw new InvalidOperationException($"The {expected} activation owner contributed a {target.Kind} target.");
}

/// <summary>
/// Daggerfall activation policy powered by Rusty Worlds <see cref="Uses"/>, <see cref="Pointing"/> and
/// <see cref="UseKey"/>, backed by Engine visibility and focus. It has no domain mutation: each selected door,
/// container, NPC, item, or corpse is dispatched through Worlds <see cref="Uses.Begin(ActorId, string, string?, Portion?)"/>
/// to the concrete owner named by <see cref="DaggerfallActivationTargetKind"/>.
/// </summary>
internal sealed class DaggerfallActivationModule : IUsables, IUseRules, IBarrierRules, IRosterRules, IActorMaker<string, string>
{
    internal const float SurfaceSeparation = .01f;
    private const uint VisibilityPageSize = 64;
    private const string Place = "daggerfall-handling";
    private static readonly Verb UseVerb = new("use", "Use what you point at.");

    private readonly IPerceptionService _perception;
    private readonly SpatialMovementSystem _spatial;
    private readonly EntityDirectory _entities;
    private readonly DaggerfallLootInteractionTuning _reach;
    private readonly DaggerfallActivationContributions _contributions;
    private readonly Func<ReadOnlyMemory<SpatialEntityCollider>>? _occluders;
    private readonly float _lookRayEyeOffset;
    private readonly Action<string>? _warn;
    private readonly HashSet<DurableIdentityReference> _sightedBelow = [];

    // Worlds Handling pipeline: Ledger + Roster (for player standing), Barriers, Uses, Pointing, and UseKey.
    private readonly EntityStore _worldsStore = new();
    private readonly EntityStore _usableStore = new();
    private readonly Ledger<string, string> _ledger;
    private readonly Roster _roster;
    private readonly Barriers _barriers;
    private readonly Uses _uses;
    private readonly Pointing _pointing;
    private readonly UseKey _useKey;
    private readonly ActorId _playerId;

    // Frame-local prepared usable table populated from Engine visibility before Pointing.Look / Uses.Begin.
    private readonly List<PreparedTarget> _active = [];
    private readonly Dictionary<string, PreparedTarget> _byId = new(StringComparer.Ordinal);
    private bool _activeCovert;
    private DaggerfallActivationOutcome? _pendingOutcome;

    internal DaggerfallActivationModule(
        IPerceptionService perception,
        SpatialMovementSystem spatial,
        EntityDirectory entities,
        DaggerfallLootInteractionTuning reach,
        DaggerfallActivationContributions contributions,
        Func<ReadOnlyMemory<SpatialEntityCollider>>? occluders = null,
        float lookRayEyeOffset = 0f,
        Action<string>? warn = null)
    {
        _perception = perception ?? throw new ArgumentNullException(nameof(perception));
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _reach = (reach ?? throw new ArgumentNullException(nameof(reach))).Validate();
        _contributions = contributions ?? throw new ArgumentNullException(nameof(contributions));
        _occluders = occluders;
        _lookRayEyeOffset = float.IsFinite(lookRayEyeOffset) && lookRayEyeOffset >= 0f
            ? lookRayEyeOffset
            : throw new ArgumentOutOfRangeException(nameof(lookRayEyeOffset));
        _warn = warn;

        _worldsStore.Register(EngineComponentTypes.Transform);
        _ledger = new Ledger<string, string>(this);
        _roster = new Roster(_worldsStore, _ledger, this, 0d);
        _barriers = new Barriers(spatial.Spatial, spatial.Session, rules: this);
        _uses = new Uses(_ledger, _roster, _barriers, this, this);

        float coneAngle = MathF.Acos((float)_reach.MinimumFacingCosine);
        PointingHelp help = new() { Beside = coneAngle, Slip = coneAngle };
        _playerId = _ledger.Know(WorldsActorOrigin.Seeded(Place, "player"));
        _roster.Belong(Place, [new Placing(WorldsActorOrigin.Seeded(Place, "player"), new Spot(Place, Vector3.Zero))]);
        _roster.Step(0d);

        _pointing = new Pointing(_uses, _playerId, new PointingTuning
        {
            Far = (float)_reach.MaximumDistance,
            Things = help,
            People = help,
            Equal = coneAngle,
        });
        _useKey = new UseKey(_uses, _pointing, _playerId, asked => _uses.Begin(_playerId, asked.Id!, asked.Do));
    }

    internal Uses Uses => _uses;
    internal Pointing Pointing => _pointing;
    internal UseKey UseKey => _useKey;

    /// <summary>The last Worlds <see cref="Used"/> notification fired by an activation, if any.</summary>
    internal Used? LastUsed { get; private set; }

    /// <summary>The last Worlds <see cref="Refusal"/> reason when an activation was refused, if any.</summary>
    internal string? LastRefusal { get; private set; }

    /// <summary>The reach of the most recent visibility/pointing query, in metres.</summary>
    internal double LastQueryReach { get; private set; }

    /// <summary>Whether the player uses things covertly now: crouched, use picks locks and pockets.</summary>
    internal static bool Covert(PlayerControlState control) => control.Motion.Stance == CharacterStance.Crouched;

    /// <summary>The targets plain use reaches, for inspection.</summary>
    internal IEnumerable<DaggerfallActivationTarget> InspectTargets() => _contributions.Targets();

    internal WorldInteractionReadout? Inspect(EntityId player, PlayerControlState control, LookReceipt look) =>
        control.Position is WorldPoint ? CreateInspection(player, control, look).Inspect() : null;

    /// <summary>
    /// The target ordinary use would act on now, selected by Rusty Worlds <see cref="Pointing.Look(in Gaze)"/>
    /// over Engine visibility and focus. Changes no game state.
    /// </summary>
    internal DaggerfallActivationTarget? FocusedTarget(EntityId player, PlayerControlState control, LookReceipt look)
    {
        if (control.Position is not WorldPoint position) return null;
        bool covert = Covert(control);
        DaggerfallActivationTarget[] targets = [.. _contributions.Targets(covert, new(position, _reach.MaximumDistance))];
        PrepareTargets(player, position, look.Forward, covert, targets);
        if (_active.Count == 0) return null;
        _pointing.Forget();
        _pointing.Look(new Gaze(position.ToVector(), look.Forward));
        return _pointing.At is Usable at && _byId.TryGetValue(at.Id, out PreparedTarget found)
            ? found.Target
            : null;
    }

    /// <summary>What use would do to the target, worded by the owner of its kind, crouched or not.</summary>
    internal DaggerfallUsePrompt? PromptAction(DaggerfallActivationTarget target, PlayerControlState control) =>
        _contributions.PromptAction(new(Covert(control), target));

    internal WorldInteraction CreateInspection(EntityId player, PlayerControlState control, LookReceipt look) =>
        CreateInspection(player, control, look, _contributions.Targets(Covert(control)));

    private WorldInteraction CreateInspection(EntityId player, PlayerControlState control, LookReceipt look, IEnumerable<DaggerfallActivationTarget> targets)
    {
        WorldPoint origin = control.Position ?? throw new InvalidOperationException("Interaction inspection requires a player position.");
        DaggerfallActivationTarget[] declared = [.. targets.Select(Admitted)];
        InspectionScene scene = new(_perception, _spatial, _entities, player, origin, look.Forward,
            (float)_reach.MaximumDistance, (float)_reach.MinimumFacingCosine, declared, _occluders, _lookRayEyeOffset);
        return new WorldInteraction(scene, targetedUseEnabled: false);
    }

    /// <summary>
    /// Uses what the player points at through Rusty Worlds <see cref="Pointing"/> and <see cref="Uses.Begin(ActorId, string, string?, Portion?)"/>.
    /// </summary>
    internal DaggerfallActivationOutcome Activate(
        EntityId player,
        PlayerControlState control,
        LookReceipt look)
    {
        ArgumentNullException.ThrowIfNull(control);
        LastRefusal = null;
        LastUsed = null;
        if (control.Position is not WorldPoint origin)
        {
            LastRefusal = "NoCandidate";
            return new(false, "No eligible target within reach.");
        }

        bool covert = Covert(control);
        DaggerfallActivationTarget[] declared = [.. _contributions.Targets(covert)];
        PrepareTargets(player, origin, look.Forward, covert, declared);
        if (_active.Count == 0)
        {
            LastRefusal = "NoCandidate";
            return new(false, "No eligible target within reach.");
        }

        _pointing.Forget();
        _pointing.Look(new Gaze(origin.ToVector(), look.Forward));
        if (_pointing.At is not Usable at)
        {
            LastRefusal = "NoCandidate";
            return new(false, "No eligible target within reach.");
        }

        _pendingOutcome = null;
        Refusal? refusal = _uses.Begin(_playerId, at.Id, UseVerb.Name);
        if (_pendingOutcome is { } outcome)
        {
            LastRefusal = outcome.Applied ? null : refusal?.Kind.ToString() ?? "AgainstTheRules";
            return outcome;
        }
        LastRefusal = refusal?.Kind.ToString() ?? "NoCandidate";
        return new(false, refusal?.Why ?? "No eligible target within reach.");
    }

    private void PrepareTargets(EntityId observer, WorldPoint origin, Vector3 forward, bool covert, DaggerfallActivationTarget[] declared)
    {
        ClearActive();
        _activeCovert = covert;
        if (declared.Length == 0 || forward.LengthSquared() < 1e-6f) return;

        DaggerfallActivationTarget[] admitted = [.. declared.Select(Admitted)];
        if (admitted.GroupBy(t => t.QueryIdentity).Any(g => g.Skip(1).Any()))
            throw new InvalidOperationException("One Engine interaction identity cannot be registered as multiple targets.");

        DaggerfallActivationTarget[] loaded = [.. admitted.Where(IsCurrent)];
        if (loaded.Length == 0) return;

        float defaultReach = (float)_reach.MaximumDistance;
        float queryReach = Math.Max(defaultReach,
            loaded.Select(t => (float)(t.ReachDistance ?? defaultReach)).DefaultIfEmpty(defaultReach).Max());
        LastQueryReach = queryReach;
        float coneAngle = MathF.Acos((float)_reach.MinimumFacingCosine);

        // Update player standing to the exact observer origin with a point body so Worlds Uses/Pointing measures from origin.
        _roster.Walk(_playerId, origin.ToVector(), 0f);
        PointingHelp help = new() { Beside = coneAngle, Slip = coneAngle };
        _pointing.Tuning = new PointingTuning
        {
            Far = queryReach + .01f,
            Things = help,
            People = help,
            Equal = coneAngle,
        };

        // Evaluate Engine visibility + front-actor ray occlusion (#11203).
        ReadOnlyMemory<SpatialEntityCollider> blockers = _occluders?.Invoke() ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        PerceptionQueryRequest request = new(
            _spatial.Session,
            new PerceptionObserver[] { new(observer.Value, origin.ToVector(), forward, queryReach, _reach.MinimumFacingCosine, 1d) },
            loaded.Select(t => new PerceptionTarget(t.QueryIdentity, t.SightPoint)).ToArray(),
            blockers,
            0,
            VisibilityPageSize);
        PerceptionReadoutResult receipt = _perception.QueryVisibility(request);
        Dictionary<ulong, bool> visible = receipt.Pairs.ToArray()
            .Where(pair => pair.Observer == observer.Value)
            .GroupBy(pair => pair.Target)
            .ToDictionary(group => group.Key, group => group.Any(pair => pair.Kind == PerceptionPairKind.Visible));

        // When the look ray strikes a nearer actor body, targets behind it cannot be activated past it (#11203).
        if (!blockers.IsEmpty)
        {
            Vector3 lookOrigin = origin.ToVector() + (Vector3.UnitY * _lookRayEyeOffset);
            SpatialHit front = _spatial.CastRay(lookOrigin, Vector3.Normalize(forward), queryReach, blockers);
            if (front.Present && front.Kind == SpatialHitKind.Entity && ContainsEntity(blockers.Span, front.Entity))
            {
                foreach (DaggerfallActivationTarget target in loaded)
                    if (target.QueryIdentity != front.Entity
                        && visible.TryGetValue(target.QueryIdentity, out bool isVisible) && isVisible
                        && Vector3.Distance(lookOrigin, target.SightPoint) > front.Distance)
                        visible[target.QueryIdentity] = false;
            }
        }

        foreach (DaggerfallActivationTarget target in loaded)
        {
            if (!visible.TryGetValue(target.QueryIdentity, out bool isVisible) || !isVisible) continue;
            if (!target.FacesObserver(origin)) continue;
            float targetReach = (float)(target.ReachDistance ?? defaultReach);
            if (Vector3.Distance(origin.ToVector(), target.SightPoint) > targetReach + 1e-4f) continue;

            string id = target.QueryIdentity.ToString(CultureInfo.InvariantCulture);
            EntityId usableEntity = _usableStore.Create(new EntityTypeId("daggerfall.usable"));
            Actor actor = new(_usableStore, usableEntity);
            DaggerfallUsePrompt? prompt = _contributions.PromptAction(new(covert, target));
            string words = prompt?.Action ?? DaggerfallActivationPrompt.Action(target.Kind);
            actor.Give(new TargetUsePart(this, target, words));

            Shape shape = new(new Extent(Vector3.Zero, Vector3.Zero))
            {
                Facing = target.SurfaceNormal ?? Vector3.Zero,
                Reach = targetReach + .01f,
            };
            Usable usable = new(id, actor, new Placed(target.SightPoint, 0f, shape));
            PreparedTarget entry = new(id, target, usable, usableEntity);
            _active.Add(entry);
            _byId[id] = entry;
        }
    }

    private void ClearActive()
    {
        foreach (PreparedTarget entry in _active)
            _usableStore.Destroy(entry.UsableEntity);
        _active.Clear();
        _byId.Clear();
    }

    private DaggerfallActivationTarget Admitted(DaggerfallActivationTarget target)
    {
        if (target.SightHeight is double height && height < 0d)
        {
            if (_sightedBelow.Add(target.Identity))
                _warn?.Invoke($"Interaction target '{target.Label ?? target.Kind.ToString()}' ({target.Identity}) reports a sight height of {height:0.###} m, below where it stands; it is sighted at its position.");
            target = target with { SightHeight = null };
        }
        target.Validate();
        return target;
    }

    private bool IsCurrent(DaggerfallActivationTarget target) =>
        _entities.TryResolve(target.Identity, out EntityId current) && current == target.Entity;

    private static bool ContainsEntity(ReadOnlySpan<SpatialEntityCollider> colliders, ulong entity)
    {
        foreach (SpatialEntityCollider collider in colliders)
            if (collider.Entity == entity) return true;
        return false;
    }

    // --- RustyWorlds Handling contracts (IUsables, IUseRules, IRosterRules, IActorMaker) ---

    void IUsables.Near(ActorId who, Vector3 at, float reach, List<Usable> into)
    {
        foreach (PreparedTarget entry in _active)
            into.Add(entry.Usable);
    }

    bool IUsables.TryGet(string id, out Usable usable)
    {
        if (_byId.TryGetValue(id, out PreparedTarget entry))
        {
            usable = entry.Usable;
            return true;
        }
        usable = default;
        return false;
    }

    float IUseRules.Reach(ActorId who, Actor actor) => (float)_reach.MaximumDistance;
    float IUseRules.Order(in Usable thing) => _byId.TryGetValue(thing.Id, out PreparedTarget entry) ? -entry.Target.Precedence : 0f;
    void IUseRules.Told(in Used used) => LastUsed = used;
    void IUseRules.Warn(string what) => _warn?.Invoke(what);

    // Visibility and occlusion (walls, doors, actor bodies) are already enforced by Engine Perception + look-ray checks
    // before admitting targets into _active; let Worlds Barriers accept those verified sight lines and hand reaches.
    bool IBarrierRules.Lets(Reaching what, in SpatialHit met) => what is Reaching.Look or Reaching.Hand;

    void IActorMaker<string, string>.Make(ActorId who, Actor actor, WorldsActorOrigin origin, string? kept, string? notes) { }
    string? IActorMaker<string, string>.Read(ActorId who, Actor actor, WorldsActorOrigin origin) => null;

    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;
    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;
    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse) { }

    private readonly record struct PreparedTarget(string Id, DaggerfallActivationTarget Target, Usable Usable, EntityId UsableEntity);

    private sealed class TargetUsePart(DaggerfallActivationModule owner, DaggerfallActivationTarget target, string words) : IOffersUses
    {
        public IReadOnlyList<Verb> Verbs { get; } = [UseVerb];

        public void Offer(in Asking asking, List<Use> uses) => uses.Add(new Use(UseVerb, words));

        public string? Do(in Asking asking, Verb verb)
        {
            DaggerfallActivationOutcome outcome = owner._contributions.Activate(new DaggerfallActivationSelection(owner._activeCovert, target));
            owner._pendingOutcome = outcome;
            return outcome.Applied ? null : outcome.Message;
        }
    }

    /// <summary>Read-only Engine <see cref="IWorldInteractionScene"/> adapter for <c>interaction.*</c> inspection commands.</summary>
    private sealed class InspectionScene(
        IPerceptionService perception,
        SpatialMovementSystem spatial,
        EntityDirectory entities,
        EntityId observer,
        WorldPoint origin,
        Vector3 forward,
        float maximumDistance,
        float minimumFacingCosine,
        DaggerfallActivationTarget[] declared,
        Func<ReadOnlyMemory<SpatialEntityCollider>>? occluders,
        float lookRayEyeOffset) : IWorldInteractionScene
    {
        private readonly InteractionQuery _query = BuildQuery(origin, forward, maximumDistance, minimumFacingCosine, declared);

        private static InteractionQuery BuildQuery(WorldPoint origin, Vector3 forward, float defaultReach,
            float minimumFacingCosine, DaggerfallActivationTarget[] candidates)
        {
            float queryReach = Math.Max(defaultReach,
                candidates.Select(c => (float)(c.ReachDistance ?? defaultReach)).DefaultIfEmpty(defaultReach).Max());
            float angle = MathF.Acos(minimumFacingCosine);
            return new(origin.ToVector(), forward, angle, angle, queryReach, queryReach, AngularWeight: 1, DistanceWeight: 1);
        }

        public InteractionSceneSnapshot ReadInteraction()
        {
            DaggerfallActivationTarget[] loaded = [.. declared.Where(c => entities.TryResolve(c.Identity, out EntityId current) && current == c.Entity)];
            ReadOnlyMemory<SpatialEntityCollider> blockers = occluders?.Invoke() ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
            PerceptionQueryRequest request = new(
                spatial.Session,
                new PerceptionObserver[] { new(observer.Value, origin.ToVector(), _query.Direction, _query.MaximumDistance, minimumFacingCosine, 1d) },
                loaded.Select(c => new PerceptionTarget(c.QueryIdentity, c.SightPoint)).ToArray(),
                blockers,
                0,
                VisibilityPageSize);
            PerceptionReadoutResult receipt = perception.QueryVisibility(request);
            Dictionary<ulong, InteractionVisibility> visibility = receipt.Pairs.ToArray()
                .Where(pair => pair.Observer == observer.Value)
                .GroupBy(pair => pair.Target)
                .ToDictionary(
                    group => group.Key,
                    group => group.Any(pair => pair.Kind == PerceptionPairKind.Visible)
                        ? InteractionVisibility.Visible
                        : InteractionVisibility.Occluded);
            foreach (DaggerfallActivationTarget candidate in loaded)
                if (!candidate.FacesObserver(origin) && visibility.ContainsKey(candidate.QueryIdentity))
                    visibility[candidate.QueryIdentity] = InteractionVisibility.Occluded;
            if (!blockers.IsEmpty && _query.Direction.LengthSquared() > 1e-6f)
            {
                Vector3 lookOrigin = origin.ToVector() + (Vector3.UnitY * lookRayEyeOffset);
                SpatialHit front = spatial.CastRay(lookOrigin, Vector3.Normalize(_query.Direction), _query.MaximumDistance, blockers);
                if (front.Present && front.Kind == SpatialHitKind.Entity && ContainsEntity(blockers.Span, front.Entity))
                {
                    foreach (DaggerfallActivationTarget candidate in loaded)
                        if (candidate.QueryIdentity != front.Entity
                            && visibility.TryGetValue(candidate.QueryIdentity, out InteractionVisibility current)
                            && current == InteractionVisibility.Visible
                            && Vector3.Distance(lookOrigin, candidate.SightPoint) > front.Distance)
                            visibility[candidate.QueryIdentity] = InteractionVisibility.Occluded;
                }
            }
            InteractionCandidate[] candidates = loaded.Select(candidate => new InteractionCandidate(
                new InteractionTarget(candidate.QueryIdentity, candidate.Entity.Value),
                candidate.Label ?? candidate.Kind.ToString(),
                candidate.SightPoint,
                candidate.ReachDistance is double r ? (float)r : maximumDistance,
                visibility.TryGetValue(candidate.QueryIdentity, out InteractionVisibility v) ? v : InteractionVisibility.Unknown,
                InteractionAvailability.Available,
                Priority: -candidate.Precedence)).ToArray();
            return new(_query, candidates, "contextual-activation", "activate");
        }

        public InteractionActionResult UseInteraction(InteractionTarget target) =>
            throw new InvalidOperationException("Inspection cannot activate a target.");
    }
}
