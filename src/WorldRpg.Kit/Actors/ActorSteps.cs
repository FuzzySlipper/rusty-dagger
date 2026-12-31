using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Walking;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Kit.Actors;

/// <summary>
/// Takes actors' steps. Rusty Worlds' <see cref="Wayfinder"/> says where each one goes: on foot along its grids, past shut
/// doors and around the others. One it sends straight, off every grid or because it flies, swims or walks on water, goes as
/// a body that collides (<see cref="ActorMotor"/>).
/// </summary>
/// <param name="ways">What finds each step on foot.</param>
/// <param name="crowd">The live actors, whom its rule for keeping apart reads too.</param>
/// <param name="motor">What moves the bodies of those that go straight.</param>
/// <param name="grids">The navigation grids a walker's step toward a point tries, in order.</param>
/// <param name="offEveryGrid">Told where a walker stands when no grid has its feet.</param>
public sealed class ActorSteps(Wayfinder ways, ActorCrowd crowd, ActorMotor motor, Func<Walker, Vector3, IReadOnlyList<ulong>> grids, Action<Vector3>? offEveryGrid = null)
{
    /// <summary>How far above and below the way out of a closed cell its floor is looked for, in metres.</summary>
    private const float FloorAbove = .5f, FloorBelow = 1f;

    /// <summary>How far one that rests is moved, in metres, or how many steps pass before its grid is asked again whether it holds it.</summary>
    private const float Moved = .01f;
    private const ulong AskedAgain = 64;

    /// <summary>The slowest that counts as walking, in metres a second; a body that shifts by less stands.</summary>
    public const float LeastWalk = .2f;

    private readonly HashSet<ulong> _asked = [], _aside = [];
    private readonly Dictionary<ulong, (Vector3 Feet, bool Held, ulong Step)> _rests = [];

    /// <summary>Tells of an actor that has left the world, so that nothing is kept of it.</summary>
    public event Action<ulong>? Gone;

    /// <summary>
    /// Tells of an actor that goes nowhere of its own and starts to step aside for somebody or back again (true), and once it
    /// stands or goes its own way (false), so that it is drawn walking meanwhile; with the step it happens in.
    /// </summary>
    public event Action<ActorState, bool, ulong>? StepsAside;

    /// <summary>Whether an actor was stepping aside or back again when the last step ended (<see cref="StepsAside"/>), and hasn't asked for a step of its own since.</summary>
    public bool IsAside(ActorState actor) => _aside.Contains(checked((ulong)actor.DurableId));

    /// <summary>What finds each step on foot.</summary>
    public Wayfinder Ways => ways;

    /// <summary>What moves the bodies of those that go straight.</summary>
    public ActorMotor Motor => motor;

    /// <summary>The grids one that moves in a medium walks on toward a point: none but on foot.</summary>
    public IReadOnlyList<ulong> Grids(ActorNavigationMode mode, in Walker walker, Vector3 toward) => mode == ActorNavigationMode.Ground ? grids(walker, toward) : [];

    /// <summary>
    /// An actor as a walker whose step is found next, everyone about gathered for it first.
    /// </summary>
    public Walker About(ActorState actor, ulong simulationStep)
    {
        Gather(simulationStep);
        Walker walker = crowd.Of(actor);
        _asked.Add(walker.Id);
        Aside(actor, walker.Id, false, simulationStep);
        return walker;
    }

    private void Gather(ulong simulationStep)
    {
        IReadOnlyList<ulong> gone = crowd.Gather(simulationStep);
        for (int i = 0; i < gone.Count; i++)
        {
            ways.Forget(gone[i]);
            _rests.Remove(gone[i]);
            _aside.Remove(gone[i]);
            Gone?.Invoke(gone[i]);
        }
    }

    /// <summary>
    /// Ends a step once everyone in it has asked for theirs: those who asked for none and make way are put where they let others
    /// by, and then everyone walks on together (<see cref="WalkRules.Crowd"/>). Without a crowd nothing happens.
    /// </summary>
    /// <param name="makesWay">
    /// Whether one that goes nowhere steps aside for whoever can't get by, and back again. Anyone else holds their ground, and
    /// so does one that no grid holds, whom the crowd would set down on it.
    /// </param>
    public void WalkOn(ulong simulationStep, float seconds, Func<ActorState, bool> makesWay)
    {
        ArgumentNullException.ThrowIfNull(makesWay);
        if (ways.Rules.Crowd is not WalkCrowd together || seconds <= 0f) return;
        Gather(simulationStep);
        for (int i = 0; i < crowd.Count; i++)
        {
            Walker walker = crowd[i];
            if (walker.Down) _aside.Remove(walker.Id);
            if (walker.Down || _asked.Contains(walker.Id)) continue;
            ActorState actor = crowd.At(i);
            bool goes = false;
            if (makesWay(actor) && OnGrid(walker, simulationStep) && ways.Rest(walker, walker.Feet, seconds) is { Kind: not WalkKind.Stay } rest)
            {
                WorldPoint before = actor.Position;
                actor.ApplyPose(new ActorPose(WorldPoint.From(rest.Feet), walker.Yaw));
                goes = actor.Position.HorizontalDistanceTo(before) > LeastWalk * seconds;
            }
            Aside(actor, walker.Id, goes, simulationStep);
        }
        _asked.Clear();
        together.Step(seconds);
    }

    private void Aside(ActorState actor, ulong id, bool goes, ulong step)
    {
        if (goes ? _aside.Add(id) : _aside.Remove(id)) StepsAside?.Invoke(actor, goes, step);
    }

    private bool OnGrid(in Walker walker, ulong step)
    {
        if (_rests.TryGetValue(walker.Id, out (Vector3 Feet, bool Held, ulong Step) last) && step - last.Step < AskedAgain
            && Vector3.DistanceSquared(last.Feet, walker.Feet) <= Moved * Moved) return last.Held;
        bool held = false;
        IReadOnlyList<ulong> on = grids(walker, walker.Feet);
        for (int i = 0; i < on.Count && !held; i++) held = ways.Ground.Admits(on[i], walker.Feet);
        _rests[walker.Id] = (walker.Feet, held, step);
        return held;
    }

    /// <summary>One step of an actor toward its goal.</summary>
    /// <param name="simulationStep">The session's count of steps.</param>
    public ActorStep Step(ActorState actor, ActorNavigationRequest request, ulong simulationStep)
    {
        ArgumentNullException.ThrowIfNull(actor);
        request.Validate();
        // One in the air or in water has no grids: its body makes for the goal itself.
        bool straight = request.Mode != ActorNavigationMode.Ground;
        Walker walker = About(actor, simulationStep);
        return Take(actor, request, ways.Step(walker, new WalkRequest(request.Target.ToVector(), request.MaximumStepUnits,
            request.StepSeconds, straight ? [] : grids(walker, request.Target.ToVector()), request.MaximumVisited, simulationStep) { ToSpot = !request.ToSomeone }), straightToGoal: straight);
    }

    /// <summary>
    /// Moves an actor's body by a step found for it. One that waits because there is no way keeps the way it faces.
    /// </summary>
    /// <param name="straightToGoal">Whether one that goes straight makes for its goal itself rather than for the step's point.</param>
    public ActorStep Take(ActorState actor, ActorNavigationRequest request, in WalkStep walk, bool straightToGoal = false)
    {
        Vector3 before = actor.Position.ToVector();
        if (walk.Kind == WalkKind.Straight)
        {
            if (request.Mode == ActorNavigationMode.Ground) offEveryGrid?.Invoke(before);
            return motor.Step(actor, request, straightToGoal ? null : walk.Feet);
        }
        Vector3 feet = walk.Feet;
        // The way out runs straight for the goal, over or under the floor between where that lies higher or lower.
        if (walk.Kind == WalkKind.WayOut) feet.Y = ways.Ground.FloorUnder(feet with { Y = before.Y }, FloorAbove, FloorBelow) ?? before.Y;
        if (walk.Kind != WalkKind.Stay || walk.Joined) actor.ApplyPose(new ActorPose(WorldPoint.From(feet), walk.Yaw));
        return new(walk.Route, request.Target.ToVector(), walk.Waypoint ?? feet, walk.Grid);
    }

    /// <summary>The world's origin has moved, and everyone with it. The grids have to have moved already.</summary>
    public void MoveOrigin(Vector3 by)
    {
        ways.MoveOrigin(by);
        _rests.Clear();
    }

    /// <summary>Forgets every way found: the ground it was found on has gone.</summary>
    public void ForgetPlaces()
    {
        ways.ForgetPlaces();
        _rests.Clear();
    }
}
