using System.Numerics;
using System.Reflection;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using RustyWorlds.Between;
using RustyWorlds.Walking;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using Xunit;
using PursuitState = WorldRpg.Kit.Ai.PursuitState;

namespace WorldRpg.Kit.Tests;

/// <summary>
/// What a pursuit is in Dagger: the order of sight, the ruleset's decision and Rusty Worlds' step, its own words for what
/// that comes to, and how its flyers and strikers move. Rusty Worlds tests the pursuing itself.
/// </summary>
public sealed class PursuitTests
{
    /// <summary>Half a turn a second, reached in a quarter of one; a blow begins within 30 degrees.</summary>
    private static readonly StrikeTurning Turning = new(MathF.PI, .25f, MathF.PI / 6f);
    private static readonly WalkTurning Walking = new(MathF.Tau, .15f);

    [Theory]
    [InlineData(20, true)]
    [InlineData(2, false)]
    public void Current_weapon_reach_controls_attack_eligibility(double selectedReach, bool attacks)
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new EntityTypeId("player"), Stats(), "health");
        var actor = actors.CreateActor(42, new EntityTypeId("enemy"), Stats(), new ActorPose(new WorldPoint(0, 0, 0), 0), "health", ActorCapabilities.Attacks);
        var perception = PerceptionDouble.Create();
        perception.Pairs = new[] { new PerceptionPair(42, 1, 8, 1, PerceptionPairKind.Visible, 1) };
        var spatial = SpatialDouble.Create();
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        var action = new RecordingAttacks(1.5);
        var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement,
            Steps(spatial, movement, actors), action);
        var evidence = pursuit.Update(actor, new PursuitMemoryComponent(), new(1, new(0, 0, -8)),
            new(64, 0, 2, 8, Turning, Walking), new(0, 8), 1, 1, .1f, new FactBuffer<TestFact>(),
            new PursuitPolicy(ActorNavigationMode.Ground), selectPolicy: _ => new PursuitPolicy(ActorNavigationMode.Ground) { AttackReach = selectedReach });
        Assert.Equal(attacks, evidence.AttackEligible);
        Assert.Equal(attacks ? PursuitState.Attack : PursuitState.Chase, evidence.Current);
        Assert.Equal(attacks ? 1 : 0, action.Attacks.Count);
    }

    [Fact]
    public void Pursuit_memory_keeps_the_previous_state_for_a_ruleset_transition_fact()
    {
        PursuitMemoryComponent memory = new();

        Assert.Equal(PursuitState.Idle, memory.TransitionTo(PursuitState.Chase));
        Assert.Equal(PursuitState.Chase, memory.TransitionTo(PursuitState.Attack));
        Assert.Equal(PursuitState.Attack, memory.State);
    }

    [Fact]
    public void Pursuit_reports_an_unloaded_target_without_querying_or_chasing_its_stale_pose()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new EntityTypeId("player"), Stats(), "health");
        actors.CreateActor(42, new EntityTypeId("enemy"), Stats(), new ActorPose(new WorldPoint(2, 1, 2), 0), "health", ActorCapabilities.Attacks);
        PerceptionDouble perception = PerceptionDouble.Create();
        SpatialDouble spatial = SpatialDouble.Create();
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        RecordingAttacks attacks = new(1.5d);
        PursuitCoordinator<TestFact> pursuit = new(perception.Service, movement,
            Steps(spatial, movement, actors), attacks);
        PursuitMemoryComponent memory = new();
        memory.TransitionTo(PursuitState.Chase);

        PursuitEvidence evidence = pursuit.Update(
            actors.Get(42), memory, new PursuitTarget(1, new WorldPoint(200, 50, 200), IsLoaded: false),
            new(64, 0, 2, 8, Turning, Walking), new(0, 8), 1, 2, .1f, new FactBuffer<TestFact>(),
            new PursuitPolicy(ActorNavigationMode.Swimming, CanRetreat: true, CanStrafe: true, 1f, 1f, EmitTargetLost: true));

        Assert.Equal(PursuitState.Unloaded, evidence.Current);
        Assert.Empty(perception.Requests);
        Assert.Empty(spatial.NavigationRequests);
        Assert.Empty(attacks.Attacks);
    }

    [Fact]
    public void Approaching_melee_actor_does_not_retreat_merely_because_it_is_outside_reach()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new EntityTypeId("player"), Stats(), "health");
        var actor = actors.CreateActor(42, new EntityTypeId("enemy"), Stats(), new ActorPose(new WorldPoint(0, 0, 0), 0), "health", ActorCapabilities.Attacks);
        var perception = PerceptionDouble.Create();
        perception.Pairs = new[] { new PerceptionPair(42, 1, 2d, 1d, PerceptionPairKind.Visible, 2d) };
        var spatial = SpatialDouble.Create();
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement,
            Steps(spatial, movement, actors), new RecordingAttacks(1.5d));
        var evidence = pursuit.Update(actor, new PursuitMemoryComponent(), new(1, new(0, 0, 2)),
            new(64, 0, 2, 8, Turning, Walking), new(0, 8), 1, 1, .1f, new FactBuffer<TestFact>(),
            new PursuitPolicy(CanRetreat: true, RetreatDistance: 2.5f));
        Assert.Equal(PursuitState.Chase, evidence.Current);
    }

    /// <summary>
    /// A chase along a slope over the real Engine's derived grid (#10953): uphill the target stands 2 m above the walker, so a
    /// goal at the walker's own height lies under the floor there, on no walkable cell, and the walker was blocked; asked at
    /// the floor under the target, it walks up to it. Downhill a goal at the walker's height stands 2 m above the target's
    /// floor, past what the grid takes for standing on it, and is asked at that floor too.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_ground_walker_chases_a_target_along_a_slope_on_a_derived_grid(bool uphill)
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(engine =>
        {
            using SpatialMovementSystem movement = new(engine.Spatial, engine.Content, null, new SpatialTuning(.5d, 8, 8, 1, new CharacterControllerTuning()));
            // A slope rising 1 m for every 10 m toward -z.
            Vector3[] slope = [new(-20, 0, 20), new(20, 0, 20), new(20, 4, -20), new(-20, 4, -20)];
            _ = engine.Spatial.ApplyCollisionResidency(new CollisionResidencyRequest(movement.Session,
                new[] { new StaticMeshAsset(1, 0, 4, 0, 2) }, slope, new Triangle[] { new(0, 2, 1), new(0, 3, 2) },
                new[] { new StaticMeshInstance(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) },
                ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<ulong>.Empty));
            const ulong grid = 2;
            _ = engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(movement.Session,
                new Vector3(-16, -2, -16), new Vector3(16, 8, 16),
                engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = grid, CellSize = 1, Character = movement.CurrentController }));
            using ActorsState actors = new();
            actors.CreatePlayer(1, new EntityTypeId("player"), Stats(), "health");
            (WorldPoint start, WorldPoint target) = uphill ? (new WorldPoint(0, 1, 10), new WorldPoint(0, 3, -10)) : (new WorldPoint(0, 3, -10), new WorldPoint(0, 1, 10));
            ActorState actor = actors.CreateActor(42, new EntityTypeId("enemy"), Stats(), new ActorPose(start, 0), "health", ActorCapabilities.Attacks);
            var perception = PerceptionDouble.Create();
            perception.Pairs = new[] { new PerceptionPair(42, 1, 20d, 1d, PerceptionPairKind.Visible, 20d) };
            var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement,
                Steps(engine.Spatial, movement, actors, grid), new RecordingAttacks(1.5d));
            PursuitMemoryComponent memory = new();
            for (ulong step = 1; step <= 400 && Vector2.Distance(new(actor.Position.X, actor.Position.Z), new(target.X, target.Z)) > 2f; step++)
            {
                PursuitEvidence evidence = pursuit.Update(actor, memory, new(1, target), new(64, -1, 4, 8192, Turning, Walking), new(0, 8), 1, step, .1f,
                    new FactBuffer<TestFact>(), new PursuitPolicy(EmitTargetLost: false));
                Assert.True(evidence.Current != PursuitState.Blocked, $"Blocked at step {step}, at {actor.Position}: {evidence.Navigation?.Outcome}.");
            }
            Assert.True(Vector2.Distance(new(actor.Position.X, actor.Position.Z), new(target.X, target.Z)) <= 2f, $"The walker stopped at {actor.Position}.");
        });
    }

    [Fact]
    public void Search_uses_the_last_observed_position_then_direction_without_reading_a_hidden_target_pose()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new("player"), Stats(), "health");
        var actor = actors.CreateActor(42, new("enemy"), Stats(), new(new(0, 0, 0), 0), "health", ActorCapabilities.Attacks);
        var perception = PerceptionDouble.Create();
        var spatial = SpatialDouble.Create();
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement,
            Steps(spatial, movement, actors), new RecordingAttacks(1.5));
        var memory = new PursuitMemoryComponent();
        var policy = new PursuitPolicy(EmitTargetLost: true) { SearchLastKnownPosition = true, SearchDistance = 10, SearchStep = 1, BlockedFailures = 100 };
        PursuitEvidence Update(WorldPoint position, bool visible, ulong step)
        {
            perception.Pairs = new PerceptionPair[] { new(42, 1, 10, 1, visible ? PerceptionPairKind.Visible : PerceptionPairKind.Occluded, visible ? 1 : 0) };
            return pursuit.Update(actor, memory, new(1, position), new(64, -1, 2, 8, Turning, Walking), new(0, 8), 1, step, .1f, new(), policy);
        }
        Update(new(5, 0, 0), true, 1);
        Update(new(6, 0, 0), true, 2);
        Assert.Equal(PursuitState.Search, Update(new(100, 0, 100), false, 3).Current);
        Assert.Equal(new Vector3(6, 0, 0), spatial.NavigationRequests.Last().Target);
        actor.ApplyPose(new(new(6, 0, 0), 0));
        Update(new(100, 0, 100), false, 4);
        Assert.Equal(new Vector3(7, 0, 0), spatial.NavigationRequests.Last().Target);
        Assert.Equal(new WorldPoint(6, 0, 0), memory.LastKnownPosition);
        for (ulong step = 5; step < 14; step++)
        {
            actor.ApplyPose(new(WorldPoint.From(spatial.NavigationRequests.Last().Target), 0));
            Update(new(100, 0, 100), false, step);
        }
        actor.ApplyPose(new(new(16, 0, 0), 0));
        Assert.Equal(PursuitState.TargetLost, Update(new(100, 0, 100), false, 14).Current);
        Assert.Null(memory.LastKnownPosition);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_flee_navigates_to_its_destination_without_attacking_whether_or_not_the_target_is_seen(bool visible)
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new("player"), Stats(), "health");
        var actor = actors.CreateActor(42, new("enemy"), Stats(), new(new(0, 1, 0), 0), "health", ActorCapabilities.Attacks);
        var perception = PerceptionDouble.Create();
        perception.Pairs = new PerceptionPair[] { new(42, 1, 1, 1, visible ? PerceptionPairKind.Visible : PerceptionPairKind.Occluded, visible ? 1 : 0) };
        var spatial = SpatialDouble.Create();
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        var attacks = new RecordingAttacks(1.5);
        var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement,
            Steps(spatial, movement, actors), attacks);
        WorldPoint away = WorldPoint.From(Fleeing.Refuge(actor.Position.ToVector(), new(0, 1, 1), 12f, 0));

        // The target stands within reach; a flee still runs, and for a target out of sight it neither searches nor idles.
        var evidence = pursuit.Update(actor, new PursuitMemoryComponent(), new(1, new(0, 1, 1)), new(64, -1, 2, 8, Turning, Walking), new(0, 8), 1, 1, .1f, new(),
            new PursuitPolicy(EmitTargetLost: true), selectPolicy: _ => new PursuitPolicy(EmitTargetLost: true) { Maneuver = PursuitState.Flee, Destination = new(away.X, 9, away.Z) });

        Assert.Equal(PursuitState.Flee, evidence.Current);
        Assert.False(evidence.AttackEligible);
        Assert.Empty(attacks.Attacks);
        // Over no floor a walker's goal is at its own height.
        Assert.Equal(new Vector3(0, 1, -12), spatial.NavigationRequests.Single().Target);
    }

    /// <summary>
    /// A hovering flyer (#11348) chases a goal its hover height above the floor under its target, whether the target's
    /// position is its feet or its body's middle (the player's), backs off at that height, and climbs to it in place while
    /// it waits or strikes from the floor; at its height it strikes without moving. Each step here is long enough to end
    /// where it leads.
    /// </summary>
    [Fact]
    public void A_hovering_flyer_pursues_and_strikes_at_its_height_above_the_target()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new("player"), Stats(), "health");
        var actor = actors.CreateActor(42, new("enemy"), Stats(), new(new(0, 0, 0), 0), "health", ActorCapabilities.Attacks);
        var perception = PerceptionDouble.Create();
        var spatial = SpatialDouble.Create();
        spatial.Floor = 0f;
        spatial.LeadsOn = true;
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        var attacks = new RecordingAttacks(1.5);
        var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement, Steps(spatial, movement, actors), attacks);
        PursuitTuning tuning = new(64, 0, 200, 8, Turning, Walking);
        var flyer = new PursuitPolicy(ActorNavigationMode.Flying, CanRetreat: true, RetreatDistance: 2f) { HoverHeight = 1.2f, BlockedFailures = 100 };
        PursuitState Update(WorldPoint target, double distance, PursuitPolicy policy, float from = 0f)
        {
            actor.ApplyPose(new(new(0, from, 0), 0));
            perception.Pairs = new PerceptionPair[] { new(42, 1, distance, 1, PerceptionPairKind.Visible, distance) };
            return pursuit.Update(actor, new PursuitMemoryComponent(), new(1, target), tuning, new(0, 8), 1, 1, .1f, new(), policy).Current;
        }
        void Stands(float x, float y, float z) => Assert.True(Vector3.Distance(new(x, y, z), actor.Position.ToVector()) < 1e-4f, $"It is at {actor.Position}, not {x}, {y}, {z}.");

        Assert.Equal(PursuitState.Chase, Update(new(0, 0, 8), 8, flyer));
        Stands(0, 1.2f, 8);
        Assert.Equal(PursuitState.Chase, Update(new(0, .9f, 8), 8, flyer));
        Stands(0, 1.2f, 8);
        Assert.Equal(PursuitState.Idle, Update(new(0, 0, 8), 8, flyer with { Maneuver = PursuitState.Idle }));
        Stands(0, 1.2f, 0);
        Assert.Equal(PursuitState.Retreat, Update(new(0, 0, 8), 8, flyer with { Maneuver = PursuitState.Retreat, SpeedMultiplier = .1f }));
        Stands(0, 1.2f, -2);
        Assert.InRange(MathF.Abs(actor.HeadingYawRadians), .01f, Turning.RadiansPerSecond * .1f); // It turns to its target, behind it, as it backs off.

        Assert.Equal(PursuitState.Attack, Update(new(0, 0, -1), 1, flyer));
        Stands(0, 1.2f, 0);
        int moved = spatial.BodySteps;
        Assert.Equal(PursuitState.Attack, Update(new(0, 0, -1), 1, flyer, from: 1.2f));
        Assert.Equal(moved, spatial.BodySteps);
        Assert.Equal(2, attacks.Attacks.Count);

        // Perched (#11353), it waits on its floor; striking, it still climbs to its hover.
        Assert.Equal(PursuitState.Idle, Update(new(0, 0, 8), 8, flyer with { Maneuver = PursuitState.Idle, Perched = true }, from: 1.2f));
        Stands(0, 0, 0);
        Assert.Equal(PursuitState.Attack, Update(new(0, 0, -1), 1, flyer with { Perched = true }));
        Stands(0, 1.2f, 0);

        // With no one to pursue it still holds its height, or rests on its floor perched.
        actor.ApplyPose(new(new(0, 0, 0), 0));
        moved = spatial.BodySteps;
        Assert.NotNull(pursuit.Hold(actor, tuning, flyer, .1f));
        Stands(0, 1.2f, 0);
        actor.ApplyPose(new(new(0, 0, 0), 0));
        Assert.Null(pursuit.Hold(actor, tuning, flyer with { Perched = true }, .1f));
        // Landed just short of its floor, as flight leaves it, it stands on the floor itself.
        actor.ApplyPose(new(new(0, .09f, 0), 0));
        Assert.Null(pursuit.Hold(actor, tuning, flyer with { Perched = true }, .1f));
        Assert.Equal(0f, actor.Position.Y);
        Assert.Null(pursuit.Hold(actor, tuning, new PursuitPolicy(ActorNavigationMode.Ground), .1f));
        Assert.Equal(moved + 1, spatial.BodySteps);

        // A flyer with no hover height still flies at its target's own height, over a floor or over none, and backs off at its own.
        PursuitPolicy ghost = flyer with { HoverHeight = 0f };
        foreach (float? floor in new float?[] { 0f, null })
        {
            spatial.Floor = floor;
            Assert.Equal(PursuitState.Chase, Update(new(0, .9f, 8), 8, ghost));
            Stands(0, .9f, 8);
            Assert.Equal(PursuitState.Retreat, Update(new(0, .9f, 8), 8, ghost with { Maneuver = PursuitState.Retreat, SpeedMultiplier = .1f }, from: 2.5f));
            Stands(0, 2.5f, -2);
        }
        Assert.NotEmpty(spatial.NavigationRequests);
        Assert.Throws<ArgumentOutOfRangeException>(() => (flyer with { HoverHeight = -1f }).Validate());
    }

    [Theory]
    [InlineData(ActorNavigationMode.Ground, 0f)]
    [InlineData(ActorNavigationMode.Flying, 1.2f)]
    public void One_that_strikes_turns_to_its_target_between_two_blows_and_never_in_one(ActorNavigationMode mode, float hover)
    {
        const float Second = 60f;
        using ActorsState actors = new();
        actors.CreatePlayer(1, new("player"), Stats(), "health");
        var actor = actors.CreateActor(42, new("enemy"), Stats(), new(new(0, hover, 0), 0f), "health", ActorCapabilities.Attacks);
        var perception = PerceptionDouble.Create();
        perception.Pairs = new PerceptionPair[] { new(42, 1, 1, 1, PerceptionPairKind.Visible, 1) };
        var spatial = SpatialDouble.Create();
        spatial.Floor = 0f;
        spatial.LeadsOn = true;
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        var attacks = new RecordingAttacks(1.5);
        var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement, Steps(spatial, movement, actors), attacks);
        PursuitMemoryComponent memory = new();
        ulong step = 0;
        // The target stands a quarter turn to the right of where the attacker faces.
        WorldPoint aside = new(1, 0, 0);
        PursuitEvidence Update(WorldPoint target)
        {
            PursuitEvidence came = pursuit.Update(actor, memory, new(1, target), new(64, -1, 2, 8, Turning, Walking), new(0, 8), 1, ++step, 1f / Second, new(),
                new PursuitPolicy(mode) { HoverHeight = hover });
            Assert.Equal(PursuitState.Attack, came.Current);
            Assert.True(came.AttackEligible);
            return came;
        }

        // In a blow, its warning and its follow-through included, it keeps its heading and begins no other.
        actor.Activity.Start(ActorActivityKind.Strike, 1, 1, 30);
        for (int i = 0; i < 30; i++) Assert.False(Update(aside).Aimed);
        Assert.Equal(0f, actor.HeadingYawRadians);
        Assert.Empty(attacks.Attacks);

        // After it, it turns there: slowly at first, never faster than it may, and with no blow until it has its target before it.
        float before = 0f, most = 0f, first = 0f;
        for (int i = 0; i < 60; i++)
        {
            PursuitEvidence came = Update(aside);
            float turned = actor.HeadingYawRadians - before, off = MathF.PI / 2f - actor.HeadingYawRadians;
            if (i == 0) first = turned;
            most = MathF.Max(most, turned);
            before = actor.HeadingYawRadians;
            Assert.Equal(off <= .09f, came.Aimed);
            Assert.Equal(came.Aimed, attacks.Attacks.Count > 0);
            Assert.True(off > -.001f, $"It turned {-off} past its target.");
        }
        Assert.InRange(first, .0001f, Turning.RadiansPerSecond / Second / 10f);
        Assert.InRange(most, Turning.RadiansPerSecond / Second * .9f, Turning.RadiansPerSecond / Second * 1.0001f);
        Assert.Equal(MathF.PI / 2f, actor.HeadingYawRadians, 2);

        // The next blow goes that way, wherever its target steps in it.
        float faced = actor.HeadingYawRadians;
        actor.Activity.Start(ActorActivityKind.Strike, 1, step + 1, 30);
        for (int i = 0; i < 30; i++) Update(new(0, 0, 1));
        Assert.Equal(faced, actor.HeadingYawRadians);
        Update(new(0, 0, 1));
        Assert.NotEqual(faced, actor.HeadingYawRadians);
    }

    /// <summary>An orc's next blow is ready as its last one ends, so it turned for one step a blow and struck past one who stood still (#12845).</summary>
    [Fact]
    public void One_that_strikes_without_a_pause_turns_to_its_target_before_its_next_blow()
    {
        using Striker striker = new();
        float aside = Turning.MostOffRadians * .9f;
        WorldPoint target = new(2f * MathF.Sin(aside), 0, -2f * MathF.Cos(aside));
        striker.Actor.Activity.Start(ActorActivityKind.Strike, 1, 1, 30);
        for (int i = 0; i < 30; i++) striker.Update(target);
        int waited = 0;
        while (!striker.Update(target).Aimed) Assert.True(++waited < 40, "It never came round to its target.");
        Assert.InRange(waited, 3, 40);
        Assert.InRange(aside - striker.Actor.HeadingYawRadians, -.001f, .09f);
    }

    /// <summary>One whose target keeps running round it, one way or to and fro, isn't held in turning for good: it strikes again and again.</summary>
    [Theory]
    [InlineData(.5f, 0)]
    [InlineData(.8f, 0)]
    [InlineData(.98f, 0)]
    [InlineData(1.02f, 0)]
    [InlineData(1.5f, 0)]
    [InlineData(2.5f, 0)]
    [InlineData(.5f, 20)]
    [InlineData(1f, 20)]
    [InlineData(1f, 45)]
    [InlineData(2f, 30)]
    public void One_whose_target_keeps_running_round_it_still_strikes(float speed, int turnsBackAfter)
    {
        using Striker striker = new();
        float at = 0f;
        int since = 0, longest = 0;
        for (int step = 0; step < 1800; step++)
        {
            bool back = turnsBackAfter > 0 && step / turnsBackAfter % 2 == 1;
            at += Turning.RadiansPerSecond * speed / 60f * (back ? -1f : 1f);
            bool aimed = striker.Update(new(2f * MathF.Sin(at), 0, -2f * MathF.Cos(at))).Aimed;
            // Further aside than it aims it begins no blow, however it turns.
            since = aimed || MathF.Abs(ActorHeading.Between(striker.Actor.HeadingYawRadians, at)) > Turning.MostOffRadians ? 0 : since + 1;
            longest = Math.Max(longest, since);
        }
        Assert.True(longest <= 20, $"It waited {longest} steps to strike.");
    }

    /// <summary>The heading of one that walks turns to its way, and its steps go where they went.</summary>
    [Fact]
    public void One_that_walks_turns_to_its_way_no_faster_than_it_may()
    {
        using Striker striker = new();
        // A quarter turn to the right, out of reach.
        WorldPoint target = new(40, 0, 0);
        float before = 0f, first = 0f;
        for (int i = 0; i < 60; i++)
        {
            Vector3 stood = striker.Actor.Position.ToVector();
            Assert.Equal(PursuitState.Chase, striker.Update(target).Current);
            float turned = striker.Actor.HeadingYawRadians - before;
            before = striker.Actor.HeadingYawRadians;
            if (i == 0) first = turned;
            Assert.InRange(turned, -.001f, Walking.RadiansPerSecond / 60f * 1.001f);
            Vector3 step = striker.Actor.Position.ToVector() - stood;
            Assert.True(step.X > .01f && MathF.Abs(step.Z) < .001f, $"It stepped {step}.");
        }
        Assert.InRange(first, .0001f, Walking.RadiansPerSecond / 60f / 5f);
        Assert.Equal(MathF.PI / 2f, before, 2);
    }

    /// <summary>One attacker at the origin that faces -Z, whose grid leads straight on, sixty steps a second.</summary>
    private sealed class Striker : IDisposable
    {
        private readonly ActorsState _actors = new();
        private readonly SpatialMovementSystem _movement;
        private readonly PursuitCoordinator<TestFact> _pursuit;
        private readonly PursuitMemoryComponent _memory = new();
        private ulong _step;

        internal Striker()
        {
            _actors.CreatePlayer(1, new("player"), Stats(), "health");
            Actor = _actors.CreateActor(42, new("enemy"), Stats(), new(new(0, 0, 0), 0f), "health", ActorCapabilities.Attacks);
            var perception = PerceptionDouble.Create();
            perception.Pairs = new PerceptionPair[] { new(42, 1, 1, 1, PerceptionPairKind.Visible, 1) };
            _distance = distance => perception.Pairs = new PerceptionPair[] { new(42, 1, distance, 1, PerceptionPairKind.Visible, 1) };
            var spatial = _spatial = SpatialDouble.Create();
            (spatial.Floor, spatial.LeadsOn) = (0f, true);
            _movement = new(spatial.Service, ContentDouble.Create().Service, new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
            _pursuit = new(perception.Service, _movement, Steps(spatial, _movement, _actors), Attacks);
        }

        private readonly Action<double> _distance;
        private readonly SpatialDouble _spatial;
        internal ActorState Actor { get; }
        internal RecordingAttacks Attacks { get; } = new(2.5);
        internal ulong Step => _step;
        internal bool NoWay { set => _spatial.NoWay = value; }

        internal PursuitEvidence Update(WorldPoint target, PursuitPolicy? policy = null)
        {
            _distance(Vector3.Distance(target.ToVector(), Actor.Position.ToVector()));
            return _pursuit.Update(Actor, _memory, new(1, target), new(64, -1, 2, 8, Turning, Walking), new(0, 8), 1, ++_step, 1f / 60f, new(), policy ?? new PursuitPolicy(ActorNavigationMode.Ground));
        }

        public void Dispose()
        {
            _movement.Dispose();
            _actors.Dispose();
        }
    }

    /// <summary>
    /// A blow once begun is carried through where its striker stands, whatever it would do next and wherever its target has
    /// gone. Then it walks on (#12878). Its heading stays the one it began with (#12778).
    /// </summary>
    [Theory]
    [InlineData(PursuitState.Chase, ActorNavigationMode.Ground, false)]
    [InlineData(PursuitState.Chase, ActorNavigationMode.Flying, false)]
    [InlineData(PursuitState.Strafe, ActorNavigationMode.Ground, false)]
    [InlineData(PursuitState.Strafe, ActorNavigationMode.Flying, false)]
    [InlineData(PursuitState.Retreat, ActorNavigationMode.Ground, false)]
    [InlineData(PursuitState.Retreat, ActorNavigationMode.Flying, false)]
    [InlineData(PursuitState.Flee, ActorNavigationMode.Ground, false)]
    // Nothing leads on, so it would be blocked.
    [InlineData(PursuitState.Chase, ActorNavigationMode.Ground, true)]
    public void One_in_a_blow_carries_it_through_on_the_spot_and_then_walks_on(PursuitState next, ActorNavigationMode mode, bool noWay)
    {
        using Striker striker = new();
        ActorState actor = striker.Actor;
        WorldPoint ahead = new(0, 0, -2), gone = new(6, 0, -2);
        PursuitPolicy policy = new(mode, CanRetreat: true, CanStrafe: true, RetreatDistance: 1f, StrafeDistance: 1f) { Maneuver = next, Destination = new(0, 0, 9) };
        Assert.True(striker.Update(ahead).Aimed);
        actor.Activity.Start(ActorActivityKind.Strike, 1, striker.Step + 1, 30);
        striker.NoWay = noWay;
        (int interrupted, WorldPoint stood, float began) = (striker.Attacks.Interrupted, actor.Position, actor.HeadingYawRadians);
        for (int i = 0; i < 30; i++)
        {
            Assert.Equal(PursuitState.Attack, striker.Update(gone, policy).Current);
            Assert.Equal((stood, began), (actor.Position, actor.HeadingYawRadians));
        }
        Assert.Equal(interrupted, striker.Attacks.Interrupted);

        PursuitState after = PursuitState.Attack;
        for (int i = 0; i < 20; i++) after = striker.Update(gone, policy).Current;
        Assert.Equal(noWay ? PursuitState.Blocked : next, after);
        if (!noWay) Assert.NotEqual(stood, actor.Position);
    }

    /// <summary>One that shoots or casts may walk in it, and keeps the heading it began with all the same.</summary>
    [Theory]
    [InlineData(ActorActivityKind.Shoot)]
    [InlineData(ActorActivityKind.Cast)]
    public void One_that_walks_in_its_shot_or_cast_keeps_its_heading(ActorActivityKind kind)
    {
        using Striker striker = new();
        ActorState actor = striker.Actor;
        striker.Update(new(0, 0, -2));
        actor.Activity.Start(kind, 1, striker.Step + 1, 30);
        (WorldPoint stood, float began) = (actor.Position, actor.HeadingYawRadians);
        for (int i = 0; i < 30; i++)
        {
            Assert.Equal(PursuitState.Chase, striker.Update(new(6, 0, 0)).Current);
            Assert.Equal(began, actor.HeadingYawRadians);
        }
        Assert.NotEqual(stood, actor.Position);
        for (int i = 0; i < 10; i++) striker.Update(new(6, 0, 0));
        Assert.NotEqual(began, actor.HeadingYawRadians);
    }

    /// <summary>One that stops in the middle of a fast turn turns to its target at a striker's pace from the first step (#12845).</summary>
    [Fact]
    public void One_that_turned_fast_as_it_walked_turns_no_faster_than_a_striker_once_it_stands()
    {
        using Striker striker = new();
        float before = 0f, fastest = 0f;
        for (int i = 0; i < 12; i++)
        {
            Assert.Equal(PursuitState.Chase, striker.Update(new(40, 0, 0)).Current);
            fastest = MathF.Max(fastest, striker.Actor.HeadingYawRadians - before);
            before = striker.Actor.HeadingYawRadians;
        }
        Assert.True(fastest > Turning.RadiansPerSecond / 60f * 1.2f, $"It turned {fastest} at most.");
        WorldPoint near = WorldPoint.From(striker.Actor.Position.ToVector() + new Vector3(2, 0, 0));
        for (int i = 0; i < 40; i++)
        {
            Assert.Equal(PursuitState.Attack, striker.Update(near).Current);
            Assert.InRange(MathF.Abs(striker.Actor.HeadingYawRadians - before), 0f, Turning.RadiansPerSecond / 60f * 1.001f);
            before = striker.Actor.HeadingYawRadians;
        }
        Assert.Equal(MathF.PI / 2f, before, 2);
    }

    /// <summary>One that comes within reach as it swings the other way brakes and turns back before it strikes: its target stands still, and it hits them (#12845).</summary>
    [Fact]
    public void One_that_was_turning_away_as_it_came_within_reach_turns_to_its_target_before_it_strikes()
    {
        using Striker striker = new();
        // Round to the right at speed, and then its target to its left, a step out of its reach and in it.
        for (int i = 0; i < 9; i++) striker.Update(new(40, 0, 0));
        float to = striker.Actor.HeadingYawRadians - (15f * MathF.PI / 180f);
        WorldPoint near = WorldPoint.From(striker.Actor.Position.ToVector() + (ActorHeading.Forward(to) * 2.52f));
        Assert.Equal(PursuitState.Chase, striker.Update(near).Current);
        int waited = 0;
        while (!striker.Update(near).Aimed) Assert.InRange(++waited, 1, 60);
        Assert.InRange(waited, 5, 60);
        Assert.Equal(to, striker.Actor.HeadingYawRadians, .15f);
    }

    /// <summary>
    /// A creature sees from the front of its body, which beside a doorway sticks through the wall. Its blow goes from its
    /// middle: it strikes nobody from there, and it doesn't lose them either (#12778).
    /// </summary>
    [Fact]
    public void One_with_a_wall_before_its_middle_knows_of_its_target_and_strikes_only_from_where_its_blow_can_go()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new("player"), Stats(), "health");
        var actor = actors.CreateActor(42, new("enemy"), Stats(), new(new(0, 0, 0), MathF.PI / 2f), "health", ActorCapabilities.Attacks);
        var perception = PerceptionDouble.Create();
        perception.Pairs = new PerceptionPair[] { new(42, 1, 1, 1, PerceptionPairKind.Visible, 1) };
        var spatial = SpatialDouble.Create();
        (spatial.Floor, spatial.LeadsOn) = (0f, true);
        // A wall across x = 1, before the front of the creature's body and behind its middle.
        spatial.Walls = ray => ray.Direction.X > .5f && ray.Origin.X < 1f && ray.Origin.X + ray.Direction.X * ray.MaxDistance > 1f;
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        var attacks = new RecordingAttacks(1.5);
        var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement, Steps(spatial, movement, actors), attacks, new FrontSight(1.5f));
        PursuitMemoryComponent memory = new();
        WorldPoint target = new(3, 0, 0);
        PursuitEvidence Update(ulong step) => pursuit.Update(actor, memory, new(1, target), new(64, -1, 2, 8, Turning, Walking), new(0, 8), 1, step, .1f, new(),
            new PursuitPolicy(ActorNavigationMode.Ground));

        PursuitEvidence behind = Update(1);
        Assert.Equal((PursuitState.Chase, false), (behind.Current, behind.AttackEligible));
        Assert.Equal(target, memory.LastKnownPosition);
        Assert.Empty(attacks.Attacks);

        // The wall is no longer before its middle.
        actor.ApplyPose(new(new(1.2f, 0, 0), MathF.PI / 2f));
        PursuitEvidence through = Update(2);
        Assert.Equal((PursuitState.Attack, true), (through.Current, through.AttackEligible));
        Assert.Single(attacks.Attacks);
    }

    /// <summary>Sight from the front of a body, a metre up.</summary>
    private sealed class FrontSight(float front) : IActorSight
    {
        public (Vector3 From, Vector3 To) Line(long observer, WorldPoint from, long target, WorldPoint to)
        {
            Vector3 start = from.ToVector(), end = to.ToVector();
            return (start + Vector3.Normalize(end - start) * front + Vector3.UnitY, end + Vector3.UnitY);
        }
    }

    [Fact]
    public void Where_a_target_was_last_seen_moves_with_the_worlds_origin_and_is_forgotten_with_it()
    {
        using ActorsState actors = new();
        actors.CreatePlayer(1, new("player"), Stats(), "health");
        var actor = actors.CreateActor(42, new("enemy"), Stats(), new(new(0, 0, 0), 0), "health", ActorCapabilities.Attacks);
        var perception = PerceptionDouble.Create();
        perception.Pairs = new PerceptionPair[] { new(42, 1, 10, 1, PerceptionPairKind.Visible, 1) };
        var spatial = SpatialDouble.Create();
        using SpatialMovementSystem movement = new(spatial.Service, ContentDouble.Create().Service,
            new SpatialContentArtifact("spatial/test", new ContentSha256(1, 2, 3, 4), 1), new SpatialTuning(.5, 8, 8, 1));
        var pursuit = new PursuitCoordinator<TestFact>(perception.Service, movement, Steps(spatial, movement, actors), new RecordingAttacks(1.5));
        PursuitMemoryComponent memory = new();
        pursuit.Update(actor, memory, new(1, new(5, 0, 0)), new(64, -1, 2, 8, Turning, Walking), new(0, 8), 1, 1, .1f, new(), new PursuitPolicy(ActorNavigationMode.Ground));
        memory.MoveOrigin(new(-128, 0, 64));
        Assert.Equal(new WorldPoint(-123, 0, 64), memory.LastKnownPosition);
        memory.ForgetTarget();
        memory.MoveOrigin(new(-128, 0, 64));
        Assert.Null(memory.LastKnownPosition);
    }

    [Fact]
    public void A_flee_without_a_destination_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PursuitPolicy(ActorNavigationMode.Ground) { Maneuver = PursuitState.Flee }.Validate());
        new PursuitPolicy(ActorNavigationMode.Ground) { Maneuver = PursuitState.Flee, Destination = new(1, 0, 1) }.Validate();
    }

    /// <summary>What takes the actors' steps over the double, on its one grid.</summary>
    private static ActorSteps Steps(SpatialDouble spatial, SpatialMovementSystem movement, ActorsState actors) => Steps(spatial.Service, movement, actors, 1);

    private static ActorSteps Steps(ISpatialService spatial, SpatialMovementSystem movement, ActorsState actors, ulong grid) => new(
        new Wayfinder(new WalkGround(new Barriers(spatial, movement.Session)), new WalkRules()), new ActorCrowd(actors.Live, _ => new BodySize(.3f, 1.8f)),
        new ActorMotor(spatial, movement.Session, movement.CurrentController, _ => CharacterStepEnvironment.Empty), (_, _) => [grid]);

    private static StatsComponent Stats()
    {
        Stat maximum = new(100);
        StatsComponent stats = new();
        stats.AddTrack(TrackId.Parse("health"), new Track(maximum, 100));
        return stats;
    }

    private sealed record TestFact : IWorldRpgFact;

    private sealed class RecordingAttacks(double reach) : IAttackCapabilities<TestFact>
    {
        internal List<(long Attacker, long Target)> Attacks { get; } = [];
        public double? ReachOf(long actorId) => reach;
        public bool IsReady(long actorId, ulong generation, ulong step) => true;
        public void TryPlayerMelee(PlayerControlState player, LookReceipt look, ulong generation, ulong step, double delta, FactBuffer<TestFact> facts) { }
        public bool TryBeginEnemyAttack(long attacker, long target, ulong generation, ulong step, double delta, FactBuffer<TestFact> facts, string? action = null)
        {
            Attacks.Add((attacker, target));
            return true;
        }
        internal int Interrupted { get; private set; }
        public void InterruptPendingAttack(long attacker, ulong generation) => Interrupted++;
    }

    private class PerceptionDouble : DispatchProxy
    {
        internal IPerceptionService Service { get; private set; } = null!;
        internal List<PerceptionQueryRequest> Requests { get; } = [];
        internal ReadOnlyMemory<PerceptionPair> Pairs { get; set; } = ReadOnlyMemory<PerceptionPair>.Empty;
        internal static PerceptionDouble Create()
        {
            IPerceptionService service = DispatchProxy.Create<IPerceptionService, PerceptionDouble>();
            PerceptionDouble proxy = (PerceptionDouble)(object)service;
            proxy.Service = service;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method?.Name != nameof(IPerceptionService.QueryVisibility)) throw new NotSupportedException(method?.Name);
            Requests.Add((PerceptionQueryRequest)arguments![0]!);
            return new PerceptionReadoutResult(Pairs, ReadOnlyMemory<PerceptionAggregate>.Empty, 0, false, 0, 1, 1, 0, 0, 0, 0, 0, 0);
        }
    }

    private class ContentDouble : DispatchProxy
    {
        internal IContentService Service { get; private set; } = null!;
        internal static ContentDouble Create()
        {
            IContentService service = DispatchProxy.Create<IContentService, ContentDouble>();
            ContentDouble proxy = (ContentDouble)(object)service;
            proxy.Service = service;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name == nameof(IContentService.ResolveReference)
            ? new ContentReference(new ContentReferenceHandle(1), static () => { }) : throw new NotSupportedException(method?.Name);
    }

    private class SpatialDouble : DispatchProxy
    {
        internal ISpatialService Service { get; private set; } = null!;
        internal List<NavigationStepRequest> NavigationRequests { get; } = [];
        /// <summary>How many steps bodies have taken under the character controller.</summary>
        internal int BodySteps { get; private set; }
        /// <summary>The height of a floor under every point, or null for none anywhere.</summary>
        internal float? Floor { get; set; }
        /// <summary>Whether a wall stands in a ray's way; none, no wall anywhere.</summary>
        internal Func<SpatialRaycastRequest, bool>? Walls { get; set; }
        /// <summary>Whether every route leads straight on to its goal; otherwise its next point is the origin.</summary>
        internal bool LeadsOn { get; set; }
        /// <summary>Whether nothing joins any two places.</summary>
        internal bool NoWay { get; set; }
        internal static SpatialDouble Create()
        {
            ISpatialService service = DispatchProxy.Create<ISpatialService, SpatialDouble>();
            SpatialDouble proxy = (SpatialDouble)(object)service;
            proxy.Service = service;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(ISpatialService.DefaultCharacterControllerConfig) => default(CharacterControllerConfig),
            nameof(ISpatialService.ValidateCharacterControllerConfig) => null,
            nameof(ISpatialService.CreateSession) => new SpatialSession(new SpatialSessionHandle(1), static () => { }),
            nameof(ISpatialService.ReplaceContentArtifact) => new SpatialContentArtifactReplaceReceipt(),
            nameof(ISpatialService.EvaluateNavigationWaypoint) => Evaluate((NavigationStepRequest)arguments![0]!),
            nameof(ISpatialService.ProposeCharacterStep) => Move((CharacterStepRequest)arguments![0]!),
            nameof(ISpatialService.CastCapsule) => default(SpatialHit),   // Nothing stands in the way of a clear line.
            // No floor anywhere unless one is set: a ground goal keeps the walker's height.
            nameof(ISpatialService.CastRay) when Walls?.Invoke((SpatialRaycastRequest)arguments![0]!) == true => default(SpatialHit) with { Present = true, Kind = SpatialHitKind.StaticMesh },
            nameof(ISpatialService.CastRay) => Floor is float floor && ((SpatialRaycastRequest)arguments![0]!).Direction.Y < 0f ? FloorHit((SpatialRaycastRequest)arguments![0]!, floor) : default(SpatialHit),
            _ => throw new NotSupportedException(method?.Name),
        };

        private static SpatialHit FloorHit(SpatialRaycastRequest request, float floor) => new(true, SpatialHitKind.StaticMesh, 0, 1, 1, 0, 0, 0,
            default, request.Origin with { Y = floor }, Vector3.UnitY, request.Origin.Y - floor, 0d, 0d, false, true);

        private NavigationWaypointReadout Evaluate(NavigationStepRequest request)
        {
            NavigationRequests.Add(request);
            return default(NavigationWaypointReadout) with { Outcome = NoWay ? NavigationPathOutcome.NoPath : NavigationPathOutcome.Reached, Start = request.From, NextWaypoint = LeadsOn ? request.Target : default };
        }

        /// <summary>A body that nothing stands in the way of goes as far as it was told, up or down as well.</summary>
        private CharacterStepReceipt Move(CharacterStepRequest request)
        {
            BodySteps++;
            CharacterControllerCommand command = request.Command;
            Vector3 way = new Vector3(MathF.Sin(command.HeadingYawRadians), 0f, -MathF.Cos(command.HeadingYawRadians)) * command.PlanarIntent.Y
                + Vector3.UnitY * command.Movement.VerticalIntent, gone = way * command.Movement.Speed * command.StepSeconds;
            return default(CharacterStepReceipt) with { Transform = new(request.Position + gone, Quaternion.Identity, Vector3.One), Displacement = gone, Motion = request.Motion };
        }
    }
}
