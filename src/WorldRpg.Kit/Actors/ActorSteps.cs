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
/// <param name="grids">The navigation grids a walker's step tries, in order.</param>
/// <param name="offEveryGrid">Told where a walker stands when no grid has its feet.</param>
/// <param name="footing">The footing among the walking's rules, told before each step whether the walker goes to someone, and after it where it ended.</param>
public sealed class ActorSteps(Wayfinder ways, ActorCrowd crowd, ActorMotor motor, Func<IReadOnlyList<ulong>> grids, Action<Vector3>? offEveryGrid = null,
    ActorFooting? footing = null)
{
    /// <summary>How far above and below the way out of a closed cell its floor is looked for, in metres.</summary>
    private const float FloorAbove = .5f, FloorBelow = 1f;

    /// <summary>What finds each step on foot.</summary>
    public Wayfinder Ways => ways;

    /// <summary>What moves the bodies of those that go straight.</summary>
    public ActorMotor Motor => motor;

    /// <summary>The grids one that moves in a medium walks on: none but on foot.</summary>
    public IReadOnlyList<ulong> Grids(ActorNavigationMode mode) => mode == ActorNavigationMode.Ground ? grids() : [];

    /// <summary>
    /// An actor as a walker whose step is found next, everyone about gathered for it first.
    /// </summary>
    /// <param name="toSomeone">Whether it goes to someone rather than to a spot (<see cref="ActorNavigationRequest.ToSomeone"/>).</param>
    public Walker About(ActorState actor, ulong simulationStep, bool toSomeone)
    {
        if (footing is not null) footing.ToSomeone = toSomeone;
        IReadOnlyList<ulong> gone = crowd.Gather(simulationStep);
        for (int i = 0; i < gone.Count; i++) ways.Forget(gone[i]);
        return crowd.Of(actor);
    }

    /// <summary>One step of an actor toward its goal.</summary>
    /// <param name="simulationStep">The session's count of steps.</param>
    public ActorStep Step(ActorState actor, ActorNavigationRequest request, ulong simulationStep)
    {
        ArgumentNullException.ThrowIfNull(actor);
        request.Validate();
        // One in the air or in water has no grids, and one told to go straight is given none: its body makes for the goal itself.
        bool straight = request.Straight || request.Mode != ActorNavigationMode.Ground;
        return Take(actor, request, ways.Step(About(actor, simulationStep, request.ToSomeone), new WalkRequest(request.Target.ToVector(), request.MaximumStepUnits,
            request.StepSeconds, straight ? [] : grids(), request.MaximumVisited, simulationStep)), straightToGoal: straight);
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
            if (request.Mode == ActorNavigationMode.Ground && !request.Straight) offEveryGrid?.Invoke(before);
            ActorStep pushed = motor.Step(actor, request, straightToGoal ? null : walk.Feet);
            footing?.Ended((ulong)actor.DurableId, actor.Position.ToVector(), onGrid: false);
            return pushed;
        }
        Vector3 feet = walk.Feet;
        // The way out runs straight for the goal, over or under the floor between where that lies higher or lower.
        if (walk.Kind == WalkKind.WayOut) feet.Y = ways.Ground.FloorUnder(feet with { Y = before.Y }, FloorAbove, FloorBelow) ?? before.Y;
        if (walk.Kind != WalkKind.Stay || walk.Joined) actor.ApplyPose(new ActorPose(WorldPoint.From(feet), walk.Yaw));
        footing?.Ended((ulong)actor.DurableId, actor.Position.ToVector(), onGrid: true);
        return new(walk.Route, request.Target.ToVector(), walk.Waypoint ?? feet, walk.Grid) { Stands = walk.Kind == WalkKind.Stay };
    }

    /// <summary>The world's origin has moved, and everyone with it. The grids have to have moved already.</summary>
    public void MoveOrigin(Vector3 by)
    {
        ways.MoveOrigin(by);
        footing?.MoveOrigin(by);
    }

    /// <summary>Forgets every way found: the ground it was found on has gone.</summary>
    public void ForgetPlaces() => ways.ForgetPlaces();
}
